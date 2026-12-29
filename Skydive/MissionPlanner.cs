using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DeskDiveTray
{
    internal enum MissionSubgoalStatus
    {
        Pending,
        Active,
        AwaitingUser,
        Done,
        Blocked
    }

    internal sealed class MissionSubgoal
    {
        public string Id;        // "S1", "S2", ...
        public string Title;     // <= 72 chars concise Russian/original clause
        public string FullTitle; // Full untruncated Russian/original clause for HUD context summary
        public MissionSubgoalStatus Status;
        public string Evidence;  // <= 140 chars verified evidence
        public string AppHint;   // optional app/domain hint (e.g. "Chrome", "Antigravity", "Opera")
        public ulong UpdatedTickMs;
    }

    internal sealed class ActiveMissionState
    {
        public string MissionId;
        public string OriginalGoal;
        public List<MissionSubgoal> Subgoals;
        public Dictionary<string, string> Artifacts;
        public List<string> GuidanceHints;
        public string CheckpointReason;
        public bool AwaitingUserAction;
        public ulong CreatedTickMs;
        public ulong UpdatedTickMs;
        public int TotalStepsExecuted;
    }

    internal sealed class MissionPlanner
    {
        public const ulong DefaultMissionTtlMs = 900000UL; // 15 minutes

        private const int DefaultPromptMaxChars = 700;
        private const int MaxOriginalGoalChars = 1400;
        private const int MaxDecomposeInputChars = 2000;
        private const int MaxSubgoals = 6;
        private const int MaxSubgoalTitleChars = 72;
        private const int MaxSubgoalEvidenceChars = 140;
        private const int MaxGuidanceHints = 8;
        private const int MaxArtifacts = 12;
        private const string MissionBlockStartTag = "[MISSION_STATE]";
        private const string MissionBlockEndTag = "[/MISSION_STATE]";
        private static readonly TimeSpan RegexMatchTimeout = TimeSpan.FromMilliseconds(250);

        private readonly object _lock = new object();
        private ActiveMissionState _active;
        private int _missionSeq;

        // Sentence split on newlines, semicolons, exclamation/question marks, or sentence-ending periods
        // (avoids splitting domains like google.com, versions like v15.0.0, or abbreviations like т.д.).
        private static readonly Regex SentenceSplitRegex = new Regex(
            @"(?:\r\n|\n|\r)+|\s*;\s*|(?<=[!?])\s+|(?<=[\p{L}\p{N}\)\]])(?<!\b[а-яёa-z])\.(?=\s+(?:[А-ЯЁA-Z]|если\b|потом\b|затем\b|далее\b|дальше\b|после\b|сначала\b|в\s+конце\b|открой|зайди|войди|перейди|настрой|скопируй|вставь|отправь|напиши|дождись|проверь|найди|создай|получи|скачай|сохрани|нажми|if\b|then\b|next\b|after\b|finally\b|open\b|copy\b|paste\b|send\b))",
            RegexOptions.CultureInvariant,
            RegexMatchTimeout);

        // Trailing mid-sentence conditional fallback clause detector
        private static readonly Regex MidSentenceConditionalRegex = new Regex(
            @"(?:,\s*|\s+[\u2013\u2014\-]\s+|\s+)(?:(?:а|и|но)\s+)?(?=(?:если(?:\s+вдруг|\s+что|\s+что-то|\s+непонятно|\s+попросит|\s+не\s+|\s+там|\b)|в\s+случае,?\s+если\b|на\s+крайний\s+случай\b|в\s+крайнем\s+случае\b|на\s+всякий\s+случай\b|if\s+(?:anything|it\s+asks|you\s+can'?t|unclear|needed|not)\b|in\s+case\b|just\s+in\s+case\b))",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            RegexMatchTimeout);

        // Strong sequential step separators
        private static readonly Regex SequenceSeparatorRegex = new Regex(
            @"(?:\s*,\s*|\s+)(?:(?:а|и)\s+(?:потом|затем|далее|дальше)|и\s+в\s+конце|после\s+чего|после\s+этого|после\s+того,?\s+как|потом|затем|далее|в\s+конце|and\s+then|after\s+that|afterwards|finally)(?=\s+[^\s])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            RegexMatchTimeout);

        // Secondary "дальше" separator (only when followed by a meaningful clause, not "иди дальше")
        private static readonly Regex DalsheSeparatorRegex = new Regex(
            @"(?:\s*,\s*|\s+)дальше(?=\s+[^\s]{2,})",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            RegexMatchTimeout);

        // Leading connector cleanup for subgoal titles
        private static readonly Regex LeadingConnectorRegex = new Regex(
            @"^(?:сначала|во-первых|во-вторых|в-третьих|первым\s+делом|шаг\s*\d+[:.)]?|потом|затем|после\s+чего|после\s+этого|после\s+того,?\s+как|далее|дальше|и\s+в\s+конце|в\s+конце|а\s+также|также|еще|ещё|короче|в\s+общем|смотри|давай|и|а|но|first|second|third|step\s*\d+[:.)]?|then|next|after\s+that|afterwards|finally|and)\s*[,:\-\u2013\u2014]?\s*",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            RegexMatchTimeout);

        // Neutralize nested [MISSION_STATE] tags inside untrusted/user content
        private static readonly Regex MissionTagEscapeRegex = new Regex(
            @"\[(\/?)MISSION_STATE\]",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            RegexMatchTimeout);

        // Strong sequential multi-stage markers (excludes spatial/ambiguous bare "дальше" or "в конце")
        private static readonly string[] StrongSequenceMarkers = new string[]
        {
            "потом",
            "затем",
            "после чего",
            "после этого",
            "после того как",
            "далее",
            "и в конце",
            "во-вторых",
            "в-третьих",
            "шаг 2",
            "after that",
            "afterwards",
            "and then",
            "finally",
            "step 2"
        };

        // Sequence opener markers that qualify when paired with a tail marker ("сначала ... дальше/в конце")
        private static readonly string[] SequenceLeadMarkers = new string[]
        {
            "сначала",
            "во-первых",
            "первым делом",
            "шаг 1",
            "first",
            "step 1"
        };

        // Secondary tail markers valid only when paired with a SequenceLeadMarker
        private static readonly string[] WeakSequenceTailMarkers = new string[]
        {
            "дальше",
            "в конце",
            "then"
        };

        // Spoken leading fillers stripped before question/complaint or dictation opener checks (normalized ё -> е)
        private static readonly string[] SpokenLeadingFillers = new string[]
        {
            "пожалуйста",
            "плиз",
            "слушай",
            "смотри",
            "короче",
            "ладно",
            "давай",
            "окей",
            "ок",
            "о'кей",
            "ну",
            "а",
            "но",
            "и",
            "да",
            "эй",
            "блин",
            "погоди",
            "подожди",
            "стой",
            "кстати",
            "теперь",
            "сейчас",
            "скажи",
            "объясни",
            "подскажи",
            "уточни",
            "скайдайв",
            "skydive",
            "hey",
            "please",
            "wait",
            "okay",
            "ok"
        };

        // User questions / complaints that must NEVER start a long-horizon mission (normalized ё -> е, flattened punctuation)
        private static readonly string[] QuestionOrComplaintStarters = new string[]
        {
            "почему ",
            "отчего ",
            "из-за чего ",
            "из за чего ",
            "зачем ",
            "нафига ",
            "для чего ",
            "что ты ",
            "что вы ",
            "что это ",
            "что такое ",
            "что значит ",
            "что происходит",
            "что случилось",
            "что пошло не так",
            "что не так",
            "что за ",
            "как это ",
            "как оно ",
            "как работает",
            "как устроен",
            "как мне ",
            "куда ты ",
            "где ты ",
            "откуда ты ",
            "откуда ",
            "кто ты ",
            "кто это ",
            "когда ты ",
            "ты почему ",
            "ты зачем ",
            "ты что ",
            "ты куда ",
            "ты где ",
            "ты же ",
            "ты мне не ",
            "ты ему ",
            "ты не ",
            "вы почему ",
            "вы зачем ",
            "вы что ",
            "why ",
            "what are you ",
            "what did you ",
            "what is ",
            "what happened",
            "how does ",
            "how do ",
            "how is ",
            "where did you "
        };

        // Polite execution request starters that may end with '?' yet still express a workflow command
        private static readonly string[] PoliteRequestStarters = new string[]
        {
            "можешь",
            "сможешь",
            "не мог бы",
            "не могла бы",
            "мог бы",
            "could you",
            "can you",
            "would you"
        };

        // Direct single-chat prompt dictation / prompt-writing openers (normalized ё -> е, flattened punctuation)
        private static readonly string[] DirectChatDictationOpeners = new string[]
        {
            "напиши агенту",
            "напиши этому агенту",
            "напиши в чат",
            "напиши в этот чат",
            "напиши в чате",
            "напиши ему в чат",
            "напиши ей в чат",
            "напиши им в чат",
            "напиши туда в чат",
            "напиши сюда в чат",
            "напиши промпт",
            "напиши в промпт",
            "напиши в промпте",
            "напиши ему промпт",
            "напиши сообщение в чат",
            "напиши сообщение агенту",
            "напиши ему сообщение",
            "напиши ему",
            "напиши ей",
            "напиши им",
            "напиши туда",
            "в промпте",
            "в промпт",
            "в этом промпте",
            "к этому промпту",
            "в чат агенту",
            "в чате агенту",
            "в чат напиши",
            "в чате напиши",
            "в сообщении агенту",
            "отправь промпт",
            "отправь этот промпт",
            "отправь агенту",
            "отправь этому агенту",
            "отправь в чат",
            "отправь в этот чат",
            "отправь ему в чат",
            "отправь сообщение в чат",
            "отправь сообщение агенту",
            "отправь ему сообщение",
            "отправь ему",
            "допиши к этому промпту",
            "допиши к промпту",
            "допиши в промпт",
            "допиши в промпте",
            "допиши в чат",
            "допиши в этот чат",
            "допиши агенту",
            "допиши ему",
            "добавь к этому промпту",
            "добавь к промпту",
            "добавь в промпт",
            "добавь в промпте",
            "добавь в чат",
            "передай агенту",
            "передай этому агенту",
            "передай в чат",
            "передай ему в чат",
            "передай ему",
            "продиктуй",
            "диктую",
            "запиши в чат",
            "введи в чат",
            "вставь в промпт",
            "спроси агента",
            "спроси у агента",
            "попроси агента",
            "скажи агенту",
            "ответь агенту",
            "ответь в чат",
            "ответь ему в чат",
            "write a prompt",
            "write prompt",
            "send a prompt",
            "send prompt",
            "write to the agent",
            "write to agent",
            "add to the prompt",
            "add to prompt",
            "in the prompt",
            "type in chat"
        };

        // Mid-sentence chat/prompt dictation cues (checked after single-app open prefix)
        private static readonly string[] MidSentenceChatDictationCues = new string[]
        {
            "напиши агенту",
            "напиши этому агенту",
            "напиши в чат",
            "напиши в этот чат",
            "напиши ему в чат",
            "напиши туда в чат",
            "напиши промпт",
            "напиши в промпт",
            "напиши в промпте",
            "напиши сообщение в чат",
            "напиши ему сообщение",
            "в промпте",
            "к этому промпту",
            "в этом промпте",
            "отправь промпт",
            "отправь этот промпт",
            "отправь агенту",
            "отправь в чат",
            "отправь ему в чат",
            "отправь сообщение в чат",
            "отправь ему сообщение",
            "допиши к этому промпту",
            "допиши к промпту",
            "допиши в промпт",
            "допиши в промпте",
            "допиши в чат",
            "добавь к этому промпту",
            "добавь к промпту",
            "добавь в промпт",
            "добавь в промпте",
            "передай агенту",
            "передай в чат",
            "продиктуй",
            "диктую"
        };

        // Cues that unconditionally edit/dictate prompt content rather than trigger a post-send cross-app transfer
        private static readonly string[] PromptBodyEditCues = new string[]
        {
            "в промпте",
            "к этому промпту",
            "в этом промпте",
            "допиши к этому промпту",
            "допиши к промпту",
            "допиши в промпт",
            "допиши в промпте",
            "допиши в чат",
            "добавь к этому промпту",
            "добавь к промпту",
            "добавь в промпт",
            "добавь в промпте",
            "продиктуй",
            "диктую"
        };

        // Words introducing dictated message/prompt content after a chat dictation cue
        private static readonly string[] DictatedContentIntroducers = new string[]
        {
            "что",
            "чтобы",
            "пусть",
            "мол",
            "о том",
            "про то",
            "обязательно напиши",
            "текст",
            "следующее",
            "that"
        };

        // Browser & web-domain app labels used to distinguish 1 browser + 1 site from genuine multi-app workflows
        private static readonly HashSet<string> BrowserAppLabels = new HashSet<string>(
            new string[] { "Chrome", "Opera", "Edge", "Firefox", "Yandex" },
            StringComparer.Ordinal);

        private static readonly HashSet<string> WebDomainAppLabels = new HashSet<string>(
            new string[] { "Google", "Gmail", "YouTube", "GitHub", "Vektor", "ChatGPT", "OpenAI", "Claude", "Gemini" },
            StringComparer.Ordinal);

        // Cross-target / transfer markers (normalized lowercase, ё -> е)
        private static readonly string[] CrossTargetTransferMarkers = new string[]
        {
            "вставь в",
            "вставить в",
            "вставь его в",
            "вставь ее в",
            "вставь их в",
            "вставь туда",
            "скопируй и вставь",
            "скопируй в",
            "перенеси в",
            "передай в",
            "отправь в",
            "перешли в",
            "пропиши в",
            "вбей в",
            "сохрани в",
            "paste into",
            "paste it into",
            "copy and paste",
            "copy into",
            "send it to"
        };

        // Conditional clause starters (normalized lowercase, ё -> е)
        private static readonly string[] ConditionalStarters = new string[]
        {
            "если ",
            "а если ",
            "и если ",
            "но если ",
            "в случае если ",
            "в случае, если ",
            "на крайний случай",
            "в крайнем случае",
            "на всякий случай",
            "if ",
            "and if ",
            "but if ",
            "in case ",
            "just in case",
            "otherwise,"
        };

        // Short fillers allowed between clause separator and action verb
        private static readonly HashSet<string> ClauseLeadFillers = new HashSet<string>(
            new string[]
            {
                "там", "тут", "туда", "сюда", "его", "ее", "их", "это", "мне", "нам",
                "сразу", "уже", "еще", "также", "тоже", "пожалуйста", "попробуй", "можешь",
                "нужно", "надо", "чтобы", "ты", "просто", "аккуратно", "быстро",
                "сначала", "во-первых", "первым", "делом", "давай", "короче", "ладно",
                "please", "then", "also", "just", "there", "it", "first"
            },
            StringComparer.Ordinal);

        // Past-tense verbs that appear in Russian spoken requests ("чтобы ты зашел") AND narrative backstories ("я уже открыл")
        private static readonly HashSet<string> PastTenseActionVerbs = new HashSet<string>(
            new string[]
            {
                "открыл", "запустил", "перешел", "зашел", "вошел", "нашел",
                "проверил", "скачал", "создал", "сделал", "настроил", "установил",
                "добавил", "прописал", "скопировал", "вставил", "ввел",
                "написал", "отправил", "сохранил", "получил"
            },
            StringComparer.Ordinal);

        // Past-tense / narrative context preamble cues (normalized lowercase, ё -> е)
        private static readonly string[] NarrativePreambleCues = new string[]
        {
            "мы вчера",
            "я вчера",
            "вчера мы",
            "вчера я",
            "я уже",
            "мы уже",
            "я раньше",
            "раньше я",
            "у меня сейчас",
            "сейчас у меня",
            "у нас сейчас",
            "у меня там",
            "у меня открыт",
            "у меня открыто",
            "у меня открыта",
            "у меня стоит",
            "у меня не получилось",
            "помнишь",
            "короче у меня",
            "в общем у меня",
            "короче говоря",
            "дело в том",
            "суть в том",
            "ситуация такая",
            "такая ситуация",
            "он сказал",
            "она сказала",
            "они сказали",
            "мне сказали",
            "агент сказал",
            "там был",
            "там было",
            "там была",
            "там были",
            "там написано",
            "было написано",
            "я входил",
            "я входила",
            "я заходил",
            "я заходила",
            "я в него входил",
            "я в него входила",
            "я в него заходил",
            "я в него заходила",
            "я в нее входил",
            "я в нее входила",
            "я в нее заходил",
            "я в нее заходила",
            "я туда входил",
            "я туда входила",
            "я туда заходил",
            "я туда заходила",
            "мы только что с тобой общались",
            "мы только что общались",
            "мы с тобой общались",
            "в котором мы общались",
            "в котором мы только что общались",
            "в которой мы общались",
            "в которой мы только что общались",
            "где мы общались",
            "где мы только что общались",
            "я пробовал",
            "я пробовала",
            "мы пробовали",
            "не сгенерировался",
            "не сгенерировалась",
            "не сгенерировалось"
        };

        // Generic help-request preambles that should be dropped when no concrete app/imperative follows
        private static readonly string[] GenericHelpPreambles = new string[]
        {
            "мне нужно чтобы ты помог",
            "мне надо чтобы ты помог",
            "хочу чтобы ты помог",
            "нужно чтобы ты мне помог",
            "надо чтобы ты мне помог",
            "помоги мне пожалуйста"
        };

        // Imperative / infinitive / spoken-task action verbs (normalized lowercase, ё -> е)
        private static readonly HashSet<string> ActionVerbs = new HashSet<string>(
            new string[]
            {
                // Russian navigation / launch
                "открой", "открыть", "открывай", "открыл",
                "запусти", "запустить", "запустил",
                "перейди", "перейти", "перешел",
                "зайди", "зайти", "заходи", "зашел",
                "войди", "войти", "вошел",
                "переключись", "переключиться", "переключи", "переключить",
                "вернись", "вернуться",
                "закрой", "закрыть", "сверни", "разверни",

                // Russian search / inspect / read / download
                "найди", "найти", "нашел",
                "поищи", "поискать",
                "проверь", "проверить", "проверил",
                "посмотри", "посмотреть",
                "прочитай", "прочитать",
                "узнай", "узнать",
                "прокрути", "пролистай",
                "скачай", "скачать", "скачал",
                "загрузи", "загрузить",
                "выгрузи", "выгрузить",

                // Russian configure / create / modify
                "создай", "создать", "создал",
                "сделай", "сделать", "сделал",
                "настрой", "настроить", "настроил",
                "установи", "установить", "установил",
                "включи", "включить", "выключи", "выключить", "отключи", "отключить",
                "измени", "изменить", "поменяй", "поменять",
                "обнови", "обновить",
                "удали", "удалить",
                "добавь", "добавить", "добавил",
                "пропиши", "прописать", "прописал",
                "укажи", "указать",
                "выбери", "выбрать",
                "заполни", "заполнить",
                "подключи", "подключить",
                "авторизуйся", "авторизоваться",
                "залогинься", "залогиниться",
                "подтверди", "подтвердить",

                // Russian copy / paste / type / send
                "скопируй", "скопировать", "скопировал",
                "вырежи", "вырезать",
                "вставь", "вставить", "вставил",
                "вбей", "вбить",
                "введи", "ввести", "ввел",
                "напиши", "написать", "написал",
                "напечатай", "напечатать",
                "отправь", "отправить", "отправил",
                "перешли", "переслать",
                "передай", "передать",
                "перенеси", "перенести",
                "сохрани", "сохранить", "сохранил",
                "экспортируй", "импортируй",
                "спроси", "спросить", "попроси", "попросить",
                "задай", "задать",
                "ответь", "ответить",
                "прикрепи", "прикрепить",
                "поделись",
                "уточни", "уточнить",
                "поставь", "поставить",
                "перетащи", "перетащить",

                // Russian execute / obtain / wait / click
                "дождись", "дождаться",
                "подожди", "подождать",
                "нажми", "нажать",
                "кликни", "кликнуть",
                "выполни", "выполнить",
                "заверши", "завершить", "доделай", "доведи", "продолжи",
                "протестируй", "собери", "перезапусти",
                "получи", "получить", "получил",
                "возьми", "взять", "забери", "достань",
                "сгенерируй", "сформируй", "подготовь", "оформи",
                "запиши", "записать", "покажи", "выведи",

                // English desktop / workflow verbs
                "open", "launch", "start", "go", "navigate", "switch",
                "log", "login", "sign", "signin",
                "find", "search", "check", "read", "look",
                "download", "upload",
                "create", "make", "configure", "setup", "set", "install",
                "enable", "disable", "change", "update", "delete", "add",
                "select", "fill", "connect",
                "copy", "paste", "type", "write", "send", "transfer", "move", "save",
                "ask", "wait", "click", "press", "run", "build", "test",
                "get", "generate", "prepare", "show", "close"
            },
            StringComparer.Ordinal);

        // Cancellation / negative guards for checkpoint resume detection (normalized ё -> е)
        private static readonly string[] ResumeNegativeGuards = new string[]
        {
            "стоп",
            "стой",
            "отмена",
            "отмени",
            "отменить",
            "хватит",
            "отбой",
            "забей",
            "не надо",
            "не нужно",
            "не подтвердил",
            "не подтвердила",
            "не вошел",
            "не вошла",
            "не зашел",
            "не зашла",
            "не ввел",
            "не ввела",
            "не готово",
            "не сделал",
            "не сделала",
            "не прошел",
            "не прошла",
            "не продолжай",
            "подожди",
            "cancel",
            "abort",
            "stop",
            "not done",
            "not ready",
            "didn't confirm",
            "did not confirm"
        };

        // Strong explicit auth/checkpoint confirmation phrases (normalized ё -> е)
        private static readonly string[] StrongAuthConfirmPhrases = new string[]
        {
            "я подтвердил",
            "я подтвердила",
            "подтвердил вход",
            "подтвердила вход",
            "вход подтвердил",
            "вход подтвердила",
            "вход подтвержден",
            "все подтвердил",
            "все подтвердила",
            "подтвердил на телефоне",
            "подтвердила на телефоне",
            "на телефоне подтвердил",
            "на телефоне подтвердила",
            "на телефоне нажал",
            "на телефоне нажала",
            "подтвердил",
            "подтвердила",
            "подтверждено",
            "я вошел",
            "я вошла",
            "я зашел",
            "я зашла",
            "вошел в аккаунт",
            "вошла в аккаунт",
            "авторизовался",
            "авторизовалась",
            "залогинился",
            "залогинилась",
            "ввел код",
            "ввела код",
            "код ввел",
            "код ввела",
            "ввел пароль",
            "ввела пароль",
            "пароль ввел",
            "пароль ввела",
            "прошел капчу",
            "прошла капчу",
            "капчу прошел",
            "капчу прошла",
            "капча пройдена",
            "i confirmed",
            "confirmed",
            "approved",
            "i approved",
            "i logged in",
            "logged in",
            "i signed in",
            "signed in",
            "entered the code",
            "entered code",
            "solved captcha",
            "solved the captcha"
        };

        // Explicit handoff / continuation phrases (normalized ё -> е)
        private static readonly string[] StrongResumePhrases = new string[]
        {
            "дальше сам",
            "дальше сама",
            "дальше как-то сам",
            "дальше как то сам",
            "дальше давай сам",
            "дальше уже сам",
            "дальше без меня",
            "давай дальше",
            "иди дальше",
            "работай дальше",
            "делай дальше",
            "поехали дальше",
            "погнали дальше",
            "продолжай",
            "продолжаем",
            "продолжить",
            "можешь продолжать",
            "можно продолжать",
            "доделывай",
            "готово продолжай",
            "все готово продолжай",
            "ок продолжай",
            "давай продолжай",
            "take it from here",
            "keep going",
            "carry on",
            "go ahead",
            "continue",
            "resume"
        };

        // Short completion cues (valid when utterance is short <= 8 words)
        private static readonly string[] ShortReadyWords = new string[]
        {
            "готово",
            "все готово",
            "сделано",
            "я сделал",
            "я сделала",
            "все сделал",
            "все сделала",
            "все я сделал",
            "все я сделала",
            "я готов",
            "я готова",
            "выполнил",
            "выполнила",
            "вошел",
            "вошла",
            "прошел",
            "прошла",
            "all set",
            "i'm done",
            "im done",
            "done"
        };

        // Human checkpoint reply cues (normalized ё -> е)
        private static readonly string[] HumanCheckpointReplyCues = new string[]
        {
            "подтвердите вход",
            "подтверди вход",
            "подтверждения входа",
            "подтверждение входа",
            "подтвердить вход",
            "завершите вход",
            "заверши вход",
            "завершить вход",
            "подтвердите личность",
            "подтверди личность",
            "подтвердить личность",
            "подтвердите, что это вы",
            "подтвердите что это вы",
            "на телефоне",
            "на смартфоне",
            "на вашем устройстве",
            "проверьте телефон",
            "проверь телефон",
            "введите код",
            "введи код",
            "ввести код",
            "код из смс",
            "смс-код",
            "смс код",
            "sms-код",
            "sms код",
            "одноразовый код",
            "код подтверждения",
            "проверочный код",
            "код безопасности",
            "2fa",
            "2фа",
            "двухэтапн",
            "двухфакторн",
            "двухшагов",
            "passkey",
            "ключ доступа",
            "капч",
            "captcha",
            "recaptcha",
            "я не робот",
            "пройдите проверку",
            "проверка безопасности",
            "проверку безопасности",
            "qr-код",
            "qr код",
            "отсканируйте qr",
            "отсканируй qr",
            "авторизуйтесь",
            "авторизуйся",
            "войдите сами",
            "войди сам",
            "войдите в аккаунт",
            "войди в аккаунт",
            "залогиньтесь",
            "залогинься",
            "просит пароль",
            "просит ввести пароль",
            "запрашивает пароль",
            "требуется пароль",
            "требует пароль",
            "нужен пароль",
            "пароль от аккаунта",
            "введите пароль",
            "введи пароль",
            "ввести пароль",
            "напишите готово",
            "напиши готово",
            "скажите готово",
            "скажи готово",
            "жду подтверждения",
            "ожидаю подтверждения",
            "когда подтвердите",
            "когда подтвердишь",
            "когда войдете",
            "когда войдешь",
            "как только подтвердите",
            "как только войдете",
            "после подтверждения",
            "после авторизации",
            "verify it's you",
            "verify it is you",
            "confirm sign-in",
            "confirm sign in",
            "approve sign-in",
            "approve sign in",
            "approve the login",
            "complete sign-in",
            "complete sign in",
            "sign in to continue",
            "log in to continue",
            "check your phone",
            "enter the code",
            "enter code",
            "enter your password",
            "enter password",
            "verification code",
            "2-step verification",
            "two-factor",
            "two-step",
            "i'm not a robot",
            "solve the captcha",
            "complete the captcha",
            "scan the qr",
            "please sign in",
            "please log in",
            "log in manually",
            "sign in manually",
            "waiting for you to"
        };

        // App / domain hint map (ordered specific-first)
        private static readonly KeyValuePair<string, string>[] AppHintMatchers = new KeyValuePair<string, string>[]
        {
            new KeyValuePair<string, string>("antigravity", "Antigravity"),
            new KeyValuePair<string, string>("антигравити", "Antigravity"),
            new KeyValuePair<string, string>("vector crm", "Vektor"),
            new KeyValuePair<string, string>("vektor crm", "Vektor"),
            new KeyValuePair<string, string>("вектор crm", "Vektor"),
            new KeyValuePair<string, string>("вектор срм", "Vektor"),
            new KeyValuePair<string, string>("вектор црм", "Vektor"),
            new KeyValuePair<string, string>("opera gx", "Opera"),
            new KeyValuePair<string, string>("опера gx", "Opera"),
            new KeyValuePair<string, string>("оперу gx", "Opera"),
            new KeyValuePair<string, string>("опере gx", "Opera"),
            new KeyValuePair<string, string>("опера джи", "Opera"),
            new KeyValuePair<string, string>("console.cloud.google", "Google"),
            new KeyValuePair<string, string>("accounts.google", "Google"),
            new KeyValuePair<string, string>("google cloud", "Google"),
            new KeyValuePair<string, string>("гугл клауд", "Google"),
            new KeyValuePair<string, string>("gmail", "Gmail"),
            new KeyValuePair<string, string>("youtube", "YouTube"),
            new KeyValuePair<string, string>("ютуб", "YouTube"),
            new KeyValuePair<string, string>("chrome", "Chrome"),
            new KeyValuePair<string, string>("хром", "Chrome"),
            new KeyValuePair<string, string>("opera", "Opera"),
            new KeyValuePair<string, string>("опер", "Opera"),
            new KeyValuePair<string, string>("vektor", "Vektor"),
            new KeyValuePair<string, string>("vector", "Vektor"),
            new KeyValuePair<string, string>("вектор", "Vektor"),
            new KeyValuePair<string, string>("edge", "Edge"),
            new KeyValuePair<string, string>("firefox", "Firefox"),
            new KeyValuePair<string, string>("файрфокс", "Firefox"),
            new KeyValuePair<string, string>("yandex", "Yandex"),
            new KeyValuePair<string, string>("яндекс", "Yandex"),
            new KeyValuePair<string, string>("telegram", "Telegram"),
            new KeyValuePair<string, string>("телеграм", "Telegram"),
            new KeyValuePair<string, string>("visual studio code", "VS Code"),
            new KeyValuePair<string, string>("vs code", "VS Code"),
            new KeyValuePair<string, string>("vscode", "VS Code"),
            new KeyValuePair<string, string>("cursor", "Cursor"),
            new KeyValuePair<string, string>("windsurf", "Windsurf"),
            new KeyValuePair<string, string>("github", "GitHub"),
            new KeyValuePair<string, string>("гитхаб", "GitHub"),
            new KeyValuePair<string, string>("chatgpt", "ChatGPT"),
            new KeyValuePair<string, string>("чатгпт", "ChatGPT"),
            new KeyValuePair<string, string>("openai", "OpenAI"),
            new KeyValuePair<string, string>("claude", "Claude"),
            new KeyValuePair<string, string>("клод", "Claude"),
            new KeyValuePair<string, string>("gemini", "Gemini"),
            new KeyValuePair<string, string>("джемини", "Gemini"),
            new KeyValuePair<string, string>("skydive", "Skydive"),
            new KeyValuePair<string, string>("скайдайв", "Skydive"),
            new KeyValuePair<string, string>("google", "Google"),
            new KeyValuePair<string, string>("гугл", "Google"),
            new KeyValuePair<string, string>("spotify", "Spotify"),
            new KeyValuePair<string, string>("спотифай", "Spotify"),
            new KeyValuePair<string, string>("discord", "Discord"),
            new KeyValuePair<string, string>("дискорд", "Discord"),
            new KeyValuePair<string, string>("whatsapp", "WhatsApp"),
            new KeyValuePair<string, string>("ватсап", "WhatsApp"),
            new KeyValuePair<string, string>("вотсап", "WhatsApp"),
            new KeyValuePair<string, string>("notepad", "Notepad"),
            new KeyValuePair<string, string>("блокнот", "Notepad"),
            new KeyValuePair<string, string>("проводник", "Explorer"),
            new KeyValuePair<string, string>("explorer", "Explorer"),
            new KeyValuePair<string, string>("powershell", "Terminal"),
            new KeyValuePair<string, string>("терминал", "Terminal"),
            new KeyValuePair<string, string>("консол", "Terminal")
        };

        public MissionPlanner()
        {
        }

        public bool HasActiveOrPausedMission
        {
            get
            {
                lock (_lock)
                {
                    ExpireIfStaleLocked(GetNowTickMs());
                    return _active != null && (_active.AwaitingUserAction || HasUnfinishedSubgoalsLocked(_active));
                }
            }
        }

        public bool HasRemainingUnfinishedSubgoals
        {
            get
            {
                lock (_lock)
                {
                    ExpireIfStaleLocked(GetNowTickMs());
                    return _active != null && HasUnfinishedSubgoalsLocked(_active);
                }
            }
        }

        public bool IsAwaitingUserCheckpoint
        {
            get
            {
                lock (_lock)
                {
                    ExpireIfStaleLocked(GetNowTickMs());
                    return _active != null && _active.AwaitingUserAction;
                }
            }
        }

        public string ActiveMissionGoal
        {
            get
            {
                lock (_lock)
                {
                    ExpireIfStaleLocked(GetNowTickMs());
                    return _active != null ? (_active.OriginalGoal ?? string.Empty) : string.Empty;
                }
            }
        }

        public static bool IsLongHorizonMissionCommand(string command)
        {
            if (string.IsNullOrWhiteSpace(command))
            {
                return false;
            }

            string trimmed = command.Trim();
            if (trimmed.Length < 12)
            {
                return false;
            }
            if (trimmed.Length > MaxDecomposeInputChars)
            {
                trimmed = SafeTruncateUtf16(trimmed, MaxDecomposeInputChars);
            }

            int wordCount = CountWordsFast(trimmed);
            if (wordCount <= 3)
            {
                return false;
            }

            string norm = NormalizeForMatch(trimmed);
            if (norm.Length == 0)
            {
                return false;
            }

            // Short checkpoint resume utterances (e.g. "Всё, я подтвердил вход, дальше как-то сам")
            // must resume an existing mission instead of starting a new one.
            if (wordCount <= 10 && IsCheckpointResumePhrase(trimmed))
            {
                return false;
            }

            // Strip conditional fallback sentences and narrative backstory sentences for workflow analysis.
            string mainText = ExtractNonConditionalMainText(trimmed);
            string mainNorm = NormalizeForMatch(mainText);
            if (mainNorm.Length == 0)
            {
                return false;
            }

            // v16 S3: Questions and complaints ("Почему ты ему написал...", "Что ты делаешь...", "Как это работает...")
            // are NEVER long-horizon missions.
            if (IsUserQuestionOrComplaint(trimmed, norm, mainNorm))
            {
                return false;
            }

            // v16 S3: Single-chat dictation and prompt-writing requests ("напиши агенту в чат...",
            // "в промпте обязательно напиши...", "отправь промпт...", "допиши к этому промпту...")
            // are NEVER long-horizon missions.
            if (IsSingleChatDictationCommand(mainText, mainNorm))
            {
                return false;
            }

            // Pure conditional hints are steering guidance, NOT new standalone missions.
            if (StartsWithConditionalStarter(norm))
            {
                List<string> condHints;
                List<MissionSubgoal> condSubgoals = DecomposeDeterministic(trimmed, out condHints);
                if (condSubgoals.Count < 2)
                {
                    return false;
                }
            }

            bool hasStrongSeqMarker = HasExplicitSequenceWorkflow(mainNorm);
            bool hasTransferMarker = ContainsAnyWordBounded(mainNorm, CrossTargetTransferMarkers);

            // Fast exit for short single-step commands (<= 6 words without explicit sequential or transfer markers):
            // zero decomposition overhead.
            if (wordCount <= 6 && !hasStrongSeqMarker && !hasTransferMarker)
            {
                return false;
            }

            List<string> hints;
            List<MissionSubgoal> subgoals = DecomposeDeterministic(trimmed, out hints);
            int subgoalCount = subgoals.Count;

            string subgoalsNorm = BuildSubgoalsNormalizedText(subgoals);
            int distinctTargets = CountDistinctWorkflowTargets(subgoalsNorm.Length > 0 ? subgoalsNorm : mainNorm);

            if (subgoalCount < 2)
            {
                // Long >= 14-word spoken commands spanning >= 2 distinct target apps/domains and >= 2 action verbs
                if (wordCount >= 14 && distinctTargets >= 2)
                {
                    int verbCount = CountDistinctActionVerbs(subgoalsNorm.Length > 0 ? subgoalsNorm : mainNorm);
                    if (verbCount >= 2)
                    {
                        return true;
                    }
                }
                return false;
            }

            // v16 S3: Return TRUE ONLY for genuine multi-stage / multi-app workflows:
            // 1) >= 2 distinct target apps/domains with >= 2 subgoals (e.g. Chrome -> Antigravity, Antigravity -> Telegram)
            if (distinctTargets >= 2)
            {
                return true;
            }

            // 2) >= 2 explicit sequential distinct actions separated by "сначала ... потом ... затем ..."
            //    (single-chat prompt dictations were already excluded above).
            if (hasStrongSeqMarker)
            {
                return true;
            }

            return false;
        }

        public static bool IsCheckpointResumePhrase(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string norm = NormalizeForMatch(text);
            if (norm.Length == 0)
            {
                return false;
            }

            int wordCount = CountWordsFast(norm);
            if (wordCount == 0 || wordCount > 18)
            {
                return false;
            }

            if (ContainsAnyWordBounded(norm, ResumeNegativeGuards))
            {
                return false;
            }

            // Strip punctuation into single spaces for phrase matching ("готово, продолжай" -> "готово продолжай")
            string flat = FlattenPunctuationToSpaces(norm);

            if (ContainsAnyWordBounded(flat, StrongAuthConfirmPhrases))
            {
                return true;
            }

            if (ContainsAnyWordBounded(flat, StrongResumePhrases))
            {
                return true;
            }

            if (wordCount <= 8 && ContainsAnyWordBounded(flat, ShortReadyWords))
            {
                return true;
            }

            return false;
        }

        public static bool IsHumanCheckpointReply(string replyText)
        {
            if (string.IsNullOrWhiteSpace(replyText))
            {
                return false;
            }

            string norm = NormalizeForMatch(replyText);
            if (norm.Length < 4)
            {
                return false;
            }

            string flat = FlattenPunctuationToSpaces(norm);

            for (int i = 0; i < HumanCheckpointReplyCues.Length; i++)
            {
                string cue = HumanCheckpointReplyCues[i];
                if (cue.Length <= 4)
                {
                    if (ContainsWordBounded(norm, cue) || ContainsWordBounded(flat, cue))
                    {
                        return true;
                    }
                }
                else if (norm.IndexOf(cue, StringComparison.Ordinal) >= 0
                    || flat.IndexOf(cue, StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        public static List<MissionSubgoal> DecomposeDeterministic(string goal, out List<string> extractedConditionalHints)
        {
            extractedConditionalHints = new List<string>();
            var result = new List<MissionSubgoal>();

            if (string.IsNullOrWhiteSpace(goal))
            {
                return result;
            }

            string boundedInput = goal.Length > MaxDecomposeInputChars
                ? SafeTruncateUtf16(goal, MaxDecomposeInputChars)
                : goal;

            string trimmed = CollapseWhitespacePreserveNewlines(boundedInput);
            if (trimmed.Length == 0)
            {
                return result;
            }

            string[] sentences = SafeRegexSplit(SentenceSplitRegex, trimmed);
            var rawMainClauses = new List<string>();

            for (int i = 0; i < sentences.Length; i++)
            {
                string sentence = (sentences[i] ?? string.Empty).Trim();
                if (sentence.Length == 0)
                {
                    continue;
                }

                string normSentence = NormalizeForMatch(sentence);
                if (StartsWithConditionalStarter(normSentence))
                {
                    AddUniqueHint(extractedConditionalHints, CleanHintClause(sentence));
                    continue;
                }

                // Extract any trailing mid-sentence conditional fallback before splitting main clauses
                string mainPart = sentence;
                if (MayContainConditionalCue(normSentence))
                {
                    Match condMatch = SafeRegexMatch(MidSentenceConditionalRegex, sentence);
                    if (condMatch != null && condMatch.Success && condMatch.Index > 0)
                    {
                        string condTail = sentence.Substring(condMatch.Index + condMatch.Length).Trim();
                        string head = sentence.Substring(0, condMatch.Index).Trim();
                        if (condTail.Length >= 6)
                        {
                            AddUniqueHint(extractedConditionalHints, CleanHintClause(condTail));
                            mainPart = head;
                        }
                    }
                }

                if (mainPart.Length == 0)
                {
                    continue;
                }

                SplitMainSentenceIntoClauses(mainPart, rawMainClauses);
            }

            // Secondary fallback split for long spoken single-clause missions without commas
            if (rawMainClauses.Count == 1 && CountWordsFast(rawMainClauses[0]) >= 10)
            {
                List<string> fallbackSplit = TryFallbackSplitLongClause(rawMainClauses[0]);
                if (fallbackSplit.Count >= 2)
                {
                    rawMainClauses = fallbackSplit;
                }
            }

            // Filter past-tense / narrative / context preamble clauses so real destination stages survive in S1..S6
            var mainClauses = new List<string>(rawMainClauses.Count);
            for (int i = 0; i < rawMainClauses.Count; i++)
            {
                if (!IsNarrativeOrContextPreambleClause(rawMainClauses[i]))
                {
                    mainClauses.Add(rawMainClauses[i]);
                }
            }

            // Safety fallback: if a non-narrative single-clause input was somehow emptied, restore non-preamble items
            if (mainClauses.Count == 0 && rawMainClauses.Count > 0)
            {
                for (int i = 0; i < rawMainClauses.Count; i++)
                {
                    string c = rawMainClauses[i];
                    string normC = NormalizeForMatch(c);
                    if (CountDistinctActionVerbs(normC) >= 1 && !IsPureNarrativeBackstory(normC))
                    {
                        mainClauses.Add(c);
                    }
                }
            }

            // Linear O(N) guard for adversarial clause explosions before smart merge
            if (mainClauses.Count > 24)
            {
                var compacted = new List<string>(18);
                for (int i = 0; i < 12; i++)
                {
                    compacted.Add(mainClauses[i]);
                }
                for (int i = mainClauses.Count - 6; i < mainClauses.Count; i++)
                {
                    compacted.Add(mainClauses[i]);
                }
                mainClauses = compacted;
            }

            // Cap cleanly to MaxSubgoals (6), preserving cross-app boundaries & final destination stage
            while (mainClauses.Count > MaxSubgoals)
            {
                int bestIdx = FindBestMergeIndex(mainClauses);
                string merged = mainClauses[bestIdx] + ", " + LowercaseFirstLetter(mainClauses[bestIdx + 1]);
                mainClauses[bestIdx] = merged;
                mainClauses.RemoveAt(bestIdx + 1);
            }

            ulong now = GetNowTickMs();
            for (int i = 0; i < mainClauses.Count; i++)
            {
                string rawClause = mainClauses[i];
                string fullTitle = FormatFullSubgoalTitle(rawClause);
                string safeTitle = FormatSubgoalTitle(rawClause);
                if (safeTitle.Length == 0)
                {
                    continue;
                }

                var sub = new MissionSubgoal();
                sub.Id = "S" + (result.Count + 1).ToString(CultureInfo.InvariantCulture);
                sub.Title = safeTitle;
                sub.FullTitle = fullTitle.Length > 0 ? fullTitle : safeTitle;
                sub.Status = (result.Count == 0) ? MissionSubgoalStatus.Active : MissionSubgoalStatus.Pending;
                sub.Evidence = string.Empty;
                sub.AppHint = InferAppHint(rawClause);
                sub.UpdatedTickMs = now;
                result.Add(sub);
            }

            return result;
        }

        public bool TryResumeOrStartMission(
            string incomingCommand,
            out string enrichedGoal,
            out bool resumedFromCheckpoint,
            out string hudBadge,
            out bool hudAwaitingUser)
        {
            enrichedGoal = incomingCommand ?? string.Empty;
            resumedFromCheckpoint = false;
            hudBadge = string.Empty;
            hudAwaitingUser = false;

            if (string.IsNullOrWhiteSpace(incomingCommand))
            {
                return false;
            }

            lock (_lock)
            {
                ulong now = GetNowTickMs();
                ExpireIfStaleLocked(now);

                // Case 1: Resume active or checkpoint-paused mission
                if (_active != null
                    && (_active.AwaitingUserAction || HasUnfinishedSubgoalsLocked(_active))
                    && IsCheckpointResumePhrase(incomingCommand))
                {
                    bool wasAwaiting = _active.AwaitingUserAction;
                    bool explicitAuthConfirmed = IsExplicitAuthConfirmPhrase(incomingCommand);

                    MissionSubgoal pausedOrActive = FindSubgoalByStatusLocked(_active, MissionSubgoalStatus.AwaitingUser);
                    if (pausedOrActive == null && (wasAwaiting || explicitAuthConfirmed))
                    {
                        pausedOrActive = FindSubgoalByStatusLocked(_active, MissionSubgoalStatus.Active);
                    }
                    if (pausedOrActive == null && wasAwaiting)
                    {
                        pausedOrActive = FindSubgoalByStatusLocked(_active, MissionSubgoalStatus.Blocked);
                    }

                    if (pausedOrActive != null && (wasAwaiting || explicitAuthConfirmed))
                    {
                        pausedOrActive.Status = MissionSubgoalStatus.Done;
                        string confirmNote = SecurityPolicy.ScrubSecretsForLog(incomingCommand.Trim());
                        pausedOrActive.Evidence = ClipSingleLine("Подтверждено пользователем: " + confirmNote, MaxSubgoalEvidenceChars);
                        pausedOrActive.UpdatedTickMs = now;
                    }

                    MissionSubgoal currentActive = FindSubgoalByStatusLocked(_active, MissionSubgoalStatus.Active);
                    if (currentActive == null)
                    {
                        MissionSubgoal nextPending = FindSubgoalByStatusLocked(_active, MissionSubgoalStatus.Pending);
                        if (nextPending != null)
                        {
                            nextPending.Status = MissionSubgoalStatus.Active;
                            nextPending.UpdatedTickMs = now;
                        }
                    }

                    _active.AwaitingUserAction = false;
                    _active.CheckpointReason = string.Empty;
                    _active.UpdatedTickMs = now;

                    enrichedGoal = BuildResumedGoalLocked(incomingCommand);
                    resumedFromCheckpoint = true;
                    hudBadge = BuildHudProgressBadgeLocked(out hudAwaitingUser);

                    TrayLogger.Log("MISSION_CHECKPOINT_RESUMED id=" + _active.MissionId +
                        " badge=" + SecurityPolicy.ScrubSecretsForLog(hudBadge));
                    return true;
                }

                // Case 2: Start new long-horizon mission
                if (IsLongHorizonMissionCommand(incomingCommand))
                {
                    List<string> hints;
                    List<MissionSubgoal> subgoals = DecomposeDeterministic(incomingCommand, out hints);
                    if (subgoals.Count >= 1)
                    {
                        subgoals[0].Status = MissionSubgoalStatus.Active;
                        for (int i = 1; i < subgoals.Count; i++)
                        {
                            subgoals[i].Status = MissionSubgoalStatus.Pending;
                        }

                        _missionSeq++;
                        var state = new ActiveMissionState();
                        state.MissionId = "M" + _missionSeq.ToString(CultureInfo.InvariantCulture) + "-" + (now % 100000UL).ToString(CultureInfo.InvariantCulture);
                        state.OriginalGoal = ClipSingleLine(SecurityPolicy.ScrubSecretsForLog(incomingCommand.Trim()), MaxOriginalGoalChars);
                        state.Subgoals = subgoals;
                        state.Artifacts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        state.GuidanceHints = new List<string>();
                        if (hints != null)
                        {
                            for (int i = 0; i < hints.Count && state.GuidanceHints.Count < MaxGuidanceHints; i++)
                            {
                                AddUniqueHint(state.GuidanceHints, hints[i]);
                            }
                        }
                        state.CheckpointReason = string.Empty;
                        state.AwaitingUserAction = false;
                        state.CreatedTickMs = now;
                        state.UpdatedTickMs = now;
                        state.TotalStepsExecuted = 0;

                        _active = state;
                        enrichedGoal = incomingCommand;
                        resumedFromCheckpoint = false;
                        hudBadge = BuildHudProgressBadgeLocked(out hudAwaitingUser);

                        TrayLogger.Log("MISSION_STARTED id=" + state.MissionId +
                            " subgoals=" + state.Subgoals.Count.ToString(CultureInfo.InvariantCulture) +
                            " hints=" + state.GuidanceHints.Count.ToString(CultureInfo.InvariantCulture));
                        return true;
                    }
                }

                // Case 3: Short single-step command (preserve any paused mission HUD badge, zero overhead)
                if (_active != null)
                {
                    hudBadge = BuildHudProgressBadgeLocked(out hudAwaitingUser);
                }

                return false;
            }
        }

        public void AppendGuidanceHint(string hint)
        {
            if (string.IsNullOrWhiteSpace(hint))
            {
                return;
            }

            lock (_lock)
            {
                ulong now = GetNowTickMs();
                ExpireIfStaleLocked(now);
                if (_active == null)
                {
                    return;
                }

                string clean = CleanHintClause(hint);
                if (clean.Length == 0)
                {
                    return;
                }

                if (_active.GuidanceHints == null)
                {
                    _active.GuidanceHints = new List<string>();
                }

                if (!ContainsNormalizedHint(_active.GuidanceHints, clean))
                {
                    while (_active.GuidanceHints.Count >= MaxGuidanceHints)
                    {
                        _active.GuidanceHints.RemoveAt(0);
                    }
                    _active.GuidanceHints.Add(clean);
                }

                _active.UpdatedTickMs = now;
            }
        }

        public void RecordStepProgress(string toolSummary, string artifactKey, string artifactValue)
        {
            lock (_lock)
            {
                ulong now = GetNowTickMs();
                ExpireIfStaleLocked(now);
                if (_active == null)
                {
                    return;
                }

                _active.TotalStepsExecuted++;
                _active.UpdatedTickMs = now;

                if (!string.IsNullOrWhiteSpace(artifactKey) && !string.IsNullOrWhiteSpace(artifactValue))
                {
                    if (_active.Artifacts == null)
                    {
                        _active.Artifacts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    }

                    string cleanKey = ClipSingleLine(SecurityPolicy.ScrubSecretsForLog(artifactKey.Trim()), 40);
                    string cleanVal = ClipSingleLine(SecurityPolicy.ScrubSecretsForLog(artifactValue.Trim()), 120);
                    if (cleanKey.Length > 0 && cleanVal.Length > 0)
                    {
                        if (!_active.Artifacts.ContainsKey(cleanKey) && _active.Artifacts.Count >= MaxArtifacts)
                        {
                            string firstKey = null;
                            foreach (KeyValuePair<string, string> kv in _active.Artifacts)
                            {
                                firstKey = kv.Key;
                                break;
                            }
                            if (firstKey != null)
                            {
                                _active.Artifacts.Remove(firstKey);
                            }
                        }
                        _active.Artifacts[cleanKey] = cleanVal;
                    }
                }

                if (!string.IsNullOrWhiteSpace(toolSummary))
                {
                    MissionSubgoal activeSub = FindSubgoalByStatusLocked(_active, MissionSubgoalStatus.Active);
                    if (activeSub != null)
                    {
                        activeSub.Evidence = ClipSingleLine(SecurityPolicy.ScrubSecretsForLog(toolSummary.Trim()), MaxSubgoalEvidenceChars);
                        activeSub.UpdatedTickMs = now;
                    }
                }
            }
        }

        public void MarkSubgoalDoneAndAdvance(string completedSubgoalId, string evidence, string nextSubgoalId)
        {
            lock (_lock)
            {
                ulong now = GetNowTickMs();
                ExpireIfStaleLocked(now);
                if (_active == null || _active.Subgoals == null || _active.Subgoals.Count == 0)
                {
                    return;
                }

                MissionSubgoal completed = null;
                if (!string.IsNullOrWhiteSpace(completedSubgoalId))
                {
                    completed = FindSubgoalByIdLocked(_active, completedSubgoalId.Trim());
                }
                if (completed == null)
                {
                    completed = FindSubgoalByStatusLocked(_active, MissionSubgoalStatus.Active);
                }
                if (completed == null)
                {
                    completed = FindSubgoalByStatusLocked(_active, MissionSubgoalStatus.AwaitingUser);
                }
                if (completed == null)
                {
                    completed = FindSubgoalByStatusLocked(_active, MissionSubgoalStatus.Pending);
                }

                if (completed != null)
                {
                    completed.Status = MissionSubgoalStatus.Done;
                    if (!string.IsNullOrWhiteSpace(evidence))
                    {
                        completed.Evidence = ClipSingleLine(SecurityPolicy.ScrubSecretsForLog(evidence.Trim()), MaxSubgoalEvidenceChars);
                    }
                    completed.UpdatedTickMs = now;
                }

                MissionSubgoal nextTarget = null;
                if (!string.IsNullOrWhiteSpace(nextSubgoalId))
                {
                    MissionSubgoal explicitNext = FindSubgoalByIdLocked(_active, nextSubgoalId.Trim());
                    if (explicitNext != null && explicitNext.Status != MissionSubgoalStatus.Done)
                    {
                        nextTarget = explicitNext;
                    }
                }

                if (nextTarget == null)
                {
                    MissionSubgoal alreadyActive = FindSubgoalByStatusLocked(_active, MissionSubgoalStatus.Active);
                    if (alreadyActive == null)
                    {
                        nextTarget = FindSubgoalByStatusLocked(_active, MissionSubgoalStatus.Pending);
                    }
                }

                if (nextTarget != null)
                {
                    for (int i = 0; i < _active.Subgoals.Count; i++)
                    {
                        if (_active.Subgoals[i].Status == MissionSubgoalStatus.Active && _active.Subgoals[i] != nextTarget)
                        {
                            _active.Subgoals[i].Status = MissionSubgoalStatus.Pending;
                        }
                    }
                    nextTarget.Status = MissionSubgoalStatus.Active;
                    nextTarget.UpdatedTickMs = now;
                }

                _active.AwaitingUserAction = false;
                _active.CheckpointReason = string.Empty;
                _active.UpdatedTickMs = now;
            }
        }

        public bool TryAdvanceSubgoalFromStepEvidence(
            string foregroundInfo,
            string toolName,
            string toolResult,
            out string updatedHudBadge,
            out bool awaitingUser)
        {
            updatedHudBadge = string.Empty;
            awaitingUser = false;

            lock (_lock)
            {
                ulong now = GetNowTickMs();
                ExpireIfStaleLocked(now);

                if (_active == null || _active.Subgoals == null || _active.Subgoals.Count < 2 || _active.AwaitingUserAction)
                {
                    updatedHudBadge = BuildHudProgressBadgeLocked(out awaitingUser);
                    return false;
                }

                int activeIdx = FindSubgoalIndexByStatusLocked(_active, MissionSubgoalStatus.Active);
                if (activeIdx < 0)
                {
                    updatedHudBadge = BuildHudProgressBadgeLocked(out awaitingUser);
                    return false;
                }

                int nextPendingIdx = FindNextPendingSubgoalIndexLocked(_active, activeIdx);
                if (nextPendingIdx < 0)
                {
                    updatedHudBadge = BuildHudProgressBadgeLocked(out awaitingUser);
                    return false;
                }

                MissionSubgoal activeSub = _active.Subgoals[activeIdx];
                string fgNorm = NormalizeForMatch(foregroundInfo ?? string.Empty);
                string toolNorm = NormalizeForMatch(toolName ?? string.Empty);
                string resNorm = NormalizeForMatch(toolResult ?? string.Empty);
                bool toolFailed = IsToolFailureResult(resNorm);

                int targetNextIdx = -1;

                // Trigger A: foreground / navigation transitioned into a later pending subgoal's distinct app or domain
                // (scans forward from activeIdx + 1 so intermediate generic sub-steps like "Проверь инструкцию" don't block cross-app progression)
                for (int k = activeIdx + 1; k < _active.Subgoals.Count; k++)
                {
                    MissionSubgoal cand = _active.Subgoals[k];
                    if (cand.Status != MissionSubgoalStatus.Pending)
                    {
                        continue;
                    }

                    if (!MatchesSubgoalTargetContext(cand, fgNorm, toolNorm, resNorm))
                    {
                        continue;
                    }

                    bool activeDistinctFromCand = !AreSameTargetAppAndDomain(activeSub, cand);
                    bool stillStrictlyOnActiveOnly = activeDistinctFromCand
                        && !string.IsNullOrEmpty(activeSub.AppHint)
                        && MatchesAppLabelInText(activeSub.AppHint, fgNorm)
                        && !HasDistinctDomainCueInText(cand, activeSub, fgNorm);

                    if (activeDistinctFromCand && !stillStrictlyOnActiveOnly)
                    {
                        targetNextIdx = k;
                        break;
                    }
                }

                // Trigger B: concrete non-error milestone tool action completed the active subgoal -> advance to nextPendingIdx
                if (targetNextIdx < 0 && !toolFailed && !string.IsNullOrEmpty(toolNorm))
                {
                    if (DidToolCompleteActiveSubgoal(activeSub, fgNorm, toolNorm, resNorm))
                    {
                        targetNextIdx = nextPendingIdx;
                    }
                }

                if (targetNextIdx < 0)
                {
                    updatedHudBadge = BuildHudProgressBadgeLocked(out awaitingUser);
                    return false;
                }

                MissionSubgoal nextSub = _active.Subgoals[targetNextIdx];
                string evidenceRaw = BuildStepEvidenceSummary(toolName, toolResult, foregroundInfo);
                string cleanEvidence = evidenceRaw.Length > 0
                    ? ClipSingleLine(SecurityPolicy.ScrubSecretsForLog(evidenceRaw), MaxSubgoalEvidenceChars)
                    : string.Empty;

                for (int i = activeIdx; i < targetNextIdx; i++)
                {
                    MissionSubgoal doneSub = _active.Subgoals[i];
                    if (doneSub.Status != MissionSubgoalStatus.Done)
                    {
                        doneSub.Status = MissionSubgoalStatus.Done;
                        if (cleanEvidence.Length > 0 && (i == activeIdx || string.IsNullOrEmpty(doneSub.Evidence)))
                        {
                            doneSub.Evidence = cleanEvidence;
                        }
                        doneSub.UpdatedTickMs = now;
                    }
                }

                nextSub.Status = MissionSubgoalStatus.Active;
                nextSub.UpdatedTickMs = now;
                _active.UpdatedTickMs = now;

                updatedHudBadge = BuildHudProgressBadgeLocked(out awaitingUser);
                TrayLogger.Log("MISSION_SUBGOAL_AUTO_ADVANCED id=" + _active.MissionId +
                    " done=" + activeSub.Id +
                    " next=" + nextSub.Id +
                    " tool=" + SecurityPolicy.ScrubSecretsForLog(toolName ?? string.Empty));
                return true;
            }
        }

        public void PauseForUserCheckpoint(string reason, string replyText, out string hudBadge)
        {
            hudBadge = string.Empty;

            lock (_lock)
            {
                ulong now = GetNowTickMs();
                ExpireIfStaleLocked(now);

                string cleanReason = BuildCheckpointReasonText(reason, replyText);

                if (_active == null)
                {
                    _missionSeq++;
                    var singleSub = new MissionSubgoal();
                    singleSub.Id = "S1";
                    singleSub.Title = ClipSingleLine(cleanReason, MaxSubgoalTitleChars);
                    singleSub.FullTitle = cleanReason;
                    singleSub.Status = MissionSubgoalStatus.AwaitingUser;
                    singleSub.Evidence = ClipSingleLine(SecurityPolicy.ScrubSecretsForLog(replyText ?? string.Empty), MaxSubgoalEvidenceChars);
                    singleSub.AppHint = InferAppHint((reason ?? string.Empty) + " " + (replyText ?? string.Empty));
                    singleSub.UpdatedTickMs = now;

                    var fallbackState = new ActiveMissionState();
                    fallbackState.MissionId = "M" + _missionSeq.ToString(CultureInfo.InvariantCulture) + "-" + (now % 100000UL).ToString(CultureInfo.InvariantCulture);
                    fallbackState.OriginalGoal = cleanReason;
                    fallbackState.Subgoals = new List<MissionSubgoal> { singleSub };
                    fallbackState.Artifacts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    fallbackState.GuidanceHints = new List<string>();
                    fallbackState.CheckpointReason = cleanReason;
                    fallbackState.AwaitingUserAction = true;
                    fallbackState.CreatedTickMs = now;
                    fallbackState.UpdatedTickMs = now;
                    fallbackState.TotalStepsExecuted = 0;

                    _active = fallbackState;
                }
                else
                {
                    MissionSubgoal target = FindSubgoalByStatusLocked(_active, MissionSubgoalStatus.Active);
                    if (target == null)
                    {
                        target = FindSubgoalByStatusLocked(_active, MissionSubgoalStatus.AwaitingUser);
                    }
                    if (target == null)
                    {
                        target = FindSubgoalByStatusLocked(_active, MissionSubgoalStatus.Pending);
                    }
                    if (target == null && _active.Subgoals != null && _active.Subgoals.Count > 0)
                    {
                        target = _active.Subgoals[_active.Subgoals.Count - 1];
                    }

                    if (target != null)
                    {
                        target.Status = MissionSubgoalStatus.AwaitingUser;
                        string evSource = !string.IsNullOrWhiteSpace(replyText) ? replyText : cleanReason;
                        target.Evidence = ClipSingleLine(SecurityPolicy.ScrubSecretsForLog(evSource.Trim()), MaxSubgoalEvidenceChars);
                        target.UpdatedTickMs = now;
                    }

                    _active.AwaitingUserAction = true;
                    _active.CheckpointReason = cleanReason;
                    _active.UpdatedTickMs = now;
                }

                bool awaitingDummy;
                hudBadge = BuildHudProgressBadgeLocked(out awaitingDummy);
                TrayLogger.Log("MISSION_CHECKPOINT_PAUSED id=" + _active.MissionId +
                    " reason=" + SecurityPolicy.ScrubSecretsForLog(cleanReason));
            }
        }

        public void CompleteMission()
        {
            lock (_lock)
            {
                if (_active == null)
                {
                    return;
                }

                TrayLogger.Log("MISSION_COMPLETED id=" + _active.MissionId +
                    " steps=" + _active.TotalStepsExecuted.ToString(CultureInfo.InvariantCulture));
                _active = null;
            }
        }

        public void ClearMission()
        {
            lock (_lock)
            {
                if (_active == null)
                {
                    return;
                }

                TrayLogger.Log("MISSION_CLEARED id=" + _active.MissionId);
                _active = null;
            }
        }

        public ActiveMissionState GetSnapshot()
        {
            lock (_lock)
            {
                ExpireIfStaleLocked(GetNowTickMs());
                if (_active == null)
                {
                    return null;
                }

                var copy = new ActiveMissionState();
                copy.MissionId = _active.MissionId;
                copy.OriginalGoal = _active.OriginalGoal;
                copy.CheckpointReason = _active.CheckpointReason;
                copy.AwaitingUserAction = _active.AwaitingUserAction;
                copy.CreatedTickMs = _active.CreatedTickMs;
                copy.UpdatedTickMs = _active.UpdatedTickMs;
                copy.TotalStepsExecuted = _active.TotalStepsExecuted;

                copy.Subgoals = new List<MissionSubgoal>();
                if (_active.Subgoals != null)
                {
                    for (int i = 0; i < _active.Subgoals.Count; i++)
                    {
                        MissionSubgoal src = _active.Subgoals[i];
                        var subCopy = new MissionSubgoal();
                        subCopy.Id = src.Id;
                        subCopy.Title = src.Title;
                        subCopy.FullTitle = src.FullTitle;
                        subCopy.Status = src.Status;
                        subCopy.Evidence = src.Evidence;
                        subCopy.AppHint = src.AppHint;
                        subCopy.UpdatedTickMs = src.UpdatedTickMs;
                        copy.Subgoals.Add(subCopy);
                    }
                }

                copy.Artifacts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (_active.Artifacts != null)
                {
                    foreach (KeyValuePair<string, string> kv in _active.Artifacts)
                    {
                        copy.Artifacts[kv.Key] = kv.Value;
                    }
                }

                copy.GuidanceHints = new List<string>();
                if (_active.GuidanceHints != null)
                {
                    for (int i = 0; i < _active.GuidanceHints.Count; i++)
                    {
                        copy.GuidanceHints.Add(_active.GuidanceHints[i]);
                    }
                }

                return copy;
            }
        }

        public string GetHudProgressBadge(out bool awaitingUser)
        {
            lock (_lock)
            {
                ExpireIfStaleLocked(GetNowTickMs());
                return BuildHudProgressBadgeLocked(out awaitingUser);
            }
        }

        public string GetFullActiveContextSummary(
            out List<string> stepLines,
            out bool awaitingUser,
            out string checkpointReason)
        {
            stepLines = new List<string>();
            awaitingUser = false;
            checkpointReason = string.Empty;

            lock (_lock)
            {
                ExpireIfStaleLocked(GetNowTickMs());
                if (_active == null || _active.Subgoals == null || _active.Subgoals.Count == 0)
                {
                    return string.Empty;
                }

                if (!_active.AwaitingUserAction && !HasUnfinishedSubgoalsLocked(_active))
                {
                    return string.Empty;
                }

                int total = _active.Subgoals.Count;
                var lines = new List<string>(total);
                for (int i = 0; i < total; i++)
                {
                    MissionSubgoal sub = _active.Subgoals[i];
                    string marker;
                    switch (sub.Status)
                    {
                        case MissionSubgoalStatus.Done:
                            marker = "\u2713";
                            break;
                        case MissionSubgoalStatus.Active:
                        case MissionSubgoalStatus.AwaitingUser:
                            marker = "\u25CF";
                            break;
                        case MissionSubgoalStatus.Blocked:
                            marker = "\u2715";
                            break;
                        default:
                            marker = "\u25CB";
                            break;
                    }

                    string fullDesc = !string.IsNullOrWhiteSpace(sub.FullTitle)
                        ? sub.FullTitle
                        : (sub.Title ?? string.Empty);
                    string idPart = !string.IsNullOrWhiteSpace(sub.Id)
                        ? sub.Id
                        : ("S" + (i + 1).ToString(CultureInfo.InvariantCulture));
                    lines.Add(marker + " " + idPart + ": " + fullDesc);
                }

                stepLines = lines;
                awaitingUser = _active.AwaitingUserAction;
                checkpointReason = _active.CheckpointReason ?? string.Empty;

                if (_active.AwaitingUserAction)
                {
                    int pausedIdx = FindSubgoalIndexByStatusLocked(_active, MissionSubgoalStatus.AwaitingUser);
                    if (pausedIdx < 0)
                    {
                        pausedIdx = FindSubgoalIndexByStatusLocked(_active, MissionSubgoalStatus.Active);
                    }
                    if (pausedIdx < 0)
                    {
                        pausedIdx = FindSubgoalIndexByStatusLocked(_active, MissionSubgoalStatus.Pending);
                    }
                    if (pausedIdx < 0)
                    {
                        pausedIdx = total - 1;
                    }

                    MissionSubgoal pausedSub = _active.Subgoals[pausedIdx];
                    string stepDesc = !string.IsNullOrWhiteSpace(pausedSub.FullTitle)
                        ? pausedSub.FullTitle
                        : (pausedSub.Title ?? string.Empty);
                    string reasonText = !string.IsNullOrWhiteSpace(checkpointReason)
                        ? checkpointReason
                        : "Ожидаю подтверждения пользователя";

                    string prefix = "Пауза (шаг " + (pausedIdx + 1).ToString(CultureInfo.InvariantCulture) + " из " +
                        total.ToString(CultureInfo.InvariantCulture) + "): " + reasonText;
                    if (!string.IsNullOrWhiteSpace(stepDesc)
                        && !string.Equals(stepDesc, reasonText, StringComparison.OrdinalIgnoreCase)
                        && reasonText.IndexOf(stepDesc, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        return prefix + " — " + stepDesc;
                    }
                    return prefix;
                }

                int activeIdx = FindSubgoalIndexByStatusLocked(_active, MissionSubgoalStatus.Active);
                if (activeIdx < 0)
                {
                    activeIdx = FindSubgoalIndexByStatusLocked(_active, MissionSubgoalStatus.Pending);
                }
                if (activeIdx < 0)
                {
                    activeIdx = FindSubgoalIndexByStatusLocked(_active, MissionSubgoalStatus.Blocked);
                }
                if (activeIdx < 0)
                {
                    return string.Empty;
                }

                MissionSubgoal activeSub = _active.Subgoals[activeIdx];
                string activeDesc = !string.IsNullOrWhiteSpace(activeSub.FullTitle)
                    ? activeSub.FullTitle
                    : (activeSub.Title ?? string.Empty);
                return "Шаг " + (activeIdx + 1).ToString(CultureInfo.InvariantCulture) + " из " +
                    total.ToString(CultureInfo.InvariantCulture) + ": " + activeDesc;
            }
        }

        public string BuildCompactMissionPromptBlock(string nonce, int maxChars)
        {
            int limit = maxChars > 0 ? maxChars : DefaultPromptMaxChars;

            lock (_lock)
            {
                ExpireIfStaleLocked(GetNowTickMs());
                if (_active == null)
                {
                    return string.Empty;
                }

                int minEnvelopeLen = MissionBlockStartTag.Length + 1 + MissionBlockEndTag.Length;
                if (limit <= minEnvelopeLen)
                {
                    return MissionBlockStartTag.Substring(0, Math.Min(limit, MissionBlockStartTag.Length));
                }

                int endTagWithNlLen = 1 + MissionBlockEndTag.Length;
                var sb = new StringBuilder(Math.Min(limit, DefaultPromptMaxChars));
                sb.Append(MissionBlockStartTag);

                string statusLabel = _active.AwaitingUserAction ? "awaiting_user" : "active";
                int goalCap = Math.Max(40, Math.Min(130, limit / 4));
                string safeGoal = SanitizeMissionField(_active.OriginalGoal, nonce, goalCap);
                string headerLine = "id=" + SanitizeMissionField(_active.MissionId, nonce, 20)
                    + " status=" + statusLabel
                    + " steps=" + _active.TotalStepsExecuted.ToString(CultureInfo.InvariantCulture)
                    + " goal=" + safeGoal;
                TryAppendBudgetLine(sb, headerLine, limit, endTagWithNlLen);

                if (_active.Subgoals != null && _active.Subgoals.Count > 0)
                {
                    for (int i = 0; i < _active.Subgoals.Count; i++)
                    {
                        MissionSubgoal sub = _active.Subgoals[i];
                        string subLine = FormatSubgoalPromptLine(sub, nonce);
                        if (!TryAppendBudgetLine(sb, subLine, limit, endTagWithNlLen))
                        {
                            break;
                        }
                    }
                }

                if (_active.AwaitingUserAction && !string.IsNullOrWhiteSpace(_active.CheckpointReason))
                {
                    string cpLine = "checkpoint: " + SanitizeMissionField(_active.CheckpointReason, nonce, 100);
                    TryAppendBudgetLine(sb, cpLine, limit, endTagWithNlLen);
                }

                if (_active.GuidanceHints != null && _active.GuidanceHints.Count > 0)
                {
                    var hintsSb = new StringBuilder();
                    hintsSb.Append("hints: ");
                    int added = 0;
                    for (int i = 0; i < _active.GuidanceHints.Count; i++)
                    {
                        string h = SanitizeMissionField(_active.GuidanceHints[i], nonce, 90);
                        if (h.Length == 0)
                        {
                            continue;
                        }
                        if (added > 0)
                        {
                            hintsSb.Append("; ");
                        }
                        hintsSb.Append(h);
                        added++;
                    }
                    if (added > 0)
                    {
                        TryAppendBudgetLine(sb, hintsSb.ToString(), limit, endTagWithNlLen);
                    }
                }

                if (_active.Artifacts != null && _active.Artifacts.Count > 0)
                {
                    var artSb = new StringBuilder();
                    artSb.Append("artifacts: ");
                    int added = 0;
                    foreach (KeyValuePair<string, string> kv in _active.Artifacts)
                    {
                        string k = SanitizeMissionField(kv.Key, nonce, 30);
                        string v = SanitizeMissionField(kv.Value, nonce, 64);
                        if (k.Length == 0 || v.Length == 0)
                        {
                            continue;
                        }
                        if (added > 0)
                        {
                            artSb.Append("; ");
                        }
                        artSb.Append(k).Append('=').Append(v);
                        added++;
                    }
                    if (added > 0)
                    {
                        TryAppendBudgetLine(sb, artSb.ToString(), limit, endTagWithNlLen);
                    }
                }

                sb.Append('\n').Append(MissionBlockEndTag);
                string finalBlock = sb.ToString();
                if (finalBlock.Length > limit)
                {
                    int bodyBudget = limit - minEnvelopeLen - 1;
                    if (bodyBudget <= 0)
                    {
                        return finalBlock.Substring(0, limit);
                    }
                    string trimmedBody = finalBlock.Substring(MissionBlockStartTag.Length + 1);
                    if (trimmedBody.Length > bodyBudget)
                    {
                        trimmedBody = trimmedBody.Substring(0, bodyBudget);
                    }
                    finalBlock = MissionBlockStartTag + "\n" + trimmedBody.TrimEnd('\r', '\n') + "\n" + MissionBlockEndTag;
                    if (finalBlock.Length > limit)
                    {
                        finalBlock = finalBlock.Substring(0, limit);
                    }
                }
                return finalBlock;
            }
        }

        private string BuildHudProgressBadgeLocked(out bool awaitingUser)
        {
            awaitingUser = false;
            if (_active == null || _active.Subgoals == null || _active.Subgoals.Count == 0)
            {
                return string.Empty;
            }

            int total = _active.Subgoals.Count;
            int stepIndex = -1;

            if (_active.AwaitingUserAction)
            {
                awaitingUser = true;
                stepIndex = FindSubgoalIndexByStatusLocked(_active, MissionSubgoalStatus.AwaitingUser);
                if (stepIndex < 0)
                {
                    stepIndex = FindSubgoalIndexByStatusLocked(_active, MissionSubgoalStatus.Active);
                }
                if (stepIndex < 0)
                {
                    stepIndex = FindSubgoalIndexByStatusLocked(_active, MissionSubgoalStatus.Pending);
                }
                if (stepIndex < 0)
                {
                    stepIndex = total - 1;
                }
                string reasonLabel = !string.IsNullOrWhiteSpace(_active.CheckpointReason)
                    ? ClipSingleLine(_active.CheckpointReason, 28)
                    : "Жду подтверждения";
                return "Пауза " + (stepIndex + 1).ToString(CultureInfo.InvariantCulture) + "/" +
                    total.ToString(CultureInfo.InvariantCulture) + " · " + reasonLabel;
            }

            stepIndex = FindSubgoalIndexByStatusLocked(_active, MissionSubgoalStatus.Active);
            if (stepIndex < 0)
            {
                stepIndex = FindSubgoalIndexByStatusLocked(_active, MissionSubgoalStatus.Pending);
            }
            if (stepIndex < 0)
            {
                return string.Empty;
            }

            string titleClip = ClipSingleLine(_active.Subgoals[stepIndex].Title ?? string.Empty, 28);
            string prefix = "Миссия " + (stepIndex + 1).ToString(CultureInfo.InvariantCulture) + "/" +
                total.ToString(CultureInfo.InvariantCulture);
            if (titleClip.Length == 0)
            {
                return prefix;
            }
            return prefix + " · " + titleClip;
        }

        private string BuildResumedGoalLocked(string resumeCommand)
        {
            var sb = new StringBuilder(384);
            string cleanResume = ClipSingleLine(SecurityPolicy.ScrubSecretsForLog(resumeCommand.Trim()), 100);
            sb.Append("Продолжи миссию после подтверждения пользователя (\"").Append(cleanResume).Append("\"). ");
            sb.Append("Исходная цель: ").Append(_active.OriginalGoal ?? string.Empty).Append(". ");

            var remaining = new List<string>();
            if (_active.Subgoals != null)
            {
                for (int i = 0; i < _active.Subgoals.Count; i++)
                {
                    MissionSubgoal sub = _active.Subgoals[i];
                    if (sub.Status != MissionSubgoalStatus.Done)
                    {
                        remaining.Add(sub.Id + ": " + sub.Title);
                    }
                }
            }

            if (remaining.Count > 0)
            {
                sb.Append("Оставшиеся подцели: ").Append(string.Join("; ", remaining.ToArray())).Append(".");
            }
            else
            {
                sb.Append("Проверь результат на экране и заверши финальный шаг задачи.");
            }

            if (_active.GuidanceHints != null && _active.GuidanceHints.Count > 0)
            {
                sb.Append(" Подсказки: ");
                int count = Math.Min(_active.GuidanceHints.Count, 3);
                for (int i = 0; i < count; i++)
                {
                    if (i > 0) sb.Append("; ");
                    sb.Append(_active.GuidanceHints[i]);
                }
                sb.Append(".");
            }

            return sb.ToString();
        }

        private void ExpireIfStaleLocked(ulong nowMs)
        {
            if (_active == null)
            {
                return;
            }

            if (nowMs >= _active.UpdatedTickMs && (nowMs - _active.UpdatedTickMs) > DefaultMissionTtlMs)
            {
                ulong ageMs = nowMs - _active.UpdatedTickMs;
                TrayLogger.Log("MISSION_EXPIRED id=" + _active.MissionId +
                    " age_ms=" + ageMs.ToString(CultureInfo.InvariantCulture));
                _active = null;
            }
        }

        private static bool HasUnfinishedSubgoalsLocked(ActiveMissionState state)
        {
            if (state == null || state.Subgoals == null || state.Subgoals.Count == 0)
            {
                return false;
            }
            for (int i = 0; i < state.Subgoals.Count; i++)
            {
                if (state.Subgoals[i].Status != MissionSubgoalStatus.Done)
                {
                    return true;
                }
            }
            return false;
        }

        private static MissionSubgoal FindSubgoalByStatusLocked(ActiveMissionState state, MissionSubgoalStatus status)
        {
            if (state == null || state.Subgoals == null)
            {
                return null;
            }
            for (int i = 0; i < state.Subgoals.Count; i++)
            {
                if (state.Subgoals[i].Status == status)
                {
                    return state.Subgoals[i];
                }
            }
            return null;
        }

        private static int FindSubgoalIndexByStatusLocked(ActiveMissionState state, MissionSubgoalStatus status)
        {
            if (state == null || state.Subgoals == null)
            {
                return -1;
            }
            for (int i = 0; i < state.Subgoals.Count; i++)
            {
                if (state.Subgoals[i].Status == status)
                {
                    return i;
                }
            }
            return -1;
        }

        private static MissionSubgoal FindSubgoalByIdLocked(ActiveMissionState state, string id)
        {
            if (state == null || state.Subgoals == null || string.IsNullOrEmpty(id))
            {
                return null;
            }
            for (int i = 0; i < state.Subgoals.Count; i++)
            {
                if (string.Equals(state.Subgoals[i].Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    return state.Subgoals[i];
                }
            }
            return null;
        }

        private static string FormatSubgoalPromptLine(MissionSubgoal sub, string nonce)
        {
            string tag;
            switch (sub.Status)
            {
                case MissionSubgoalStatus.Done:
                    tag = "DONE";
                    break;
                case MissionSubgoalStatus.Active:
                    tag = "ACTIVE";
                    break;
                case MissionSubgoalStatus.AwaitingUser:
                    tag = "AWAITING_USER";
                    break;
                case MissionSubgoalStatus.Blocked:
                    tag = "BLOCKED";
                    break;
                default:
                    tag = "PENDING";
                    break;
            }

            string id = SanitizeMissionField(sub.Id, nonce, 8);
            string title = SanitizeMissionField(sub.Title, nonce, MaxSubgoalTitleChars);
            var sb = new StringBuilder(120);
            sb.Append(id).Append('[').Append(tag).Append("] ").Append(title);

            if (!string.IsNullOrWhiteSpace(sub.AppHint) && sub.Status != MissionSubgoalStatus.Done)
            {
                string app = SanitizeMissionField(sub.AppHint, nonce, 24);
                if (app.Length > 0)
                {
                    sb.Append(" (").Append(app).Append(')');
                }
            }

            if (!string.IsNullOrWhiteSpace(sub.Evidence) &&
                (sub.Status == MissionSubgoalStatus.Done || sub.Status == MissionSubgoalStatus.AwaitingUser || sub.Status == MissionSubgoalStatus.Blocked))
            {
                string ev = SanitizeMissionField(sub.Evidence, nonce, 60);
                if (ev.Length > 0)
                {
                    sb.Append(" | ").Append(ev);
                }
            }

            return sb.ToString();
        }

        private static bool TryAppendBudgetLine(StringBuilder sb, string line, int maxChars, int reservedEndLen)
        {
            if (string.IsNullOrEmpty(line))
            {
                return true;
            }

            int available = maxChars - sb.Length - reservedEndLen - 1; // -1 for '\n'
            if (available < 12)
            {
                return false;
            }

            string toAppend = line;
            if (toAppend.Length > available)
            {
                toAppend = ClipSingleLine(toAppend, available);
            }

            if (toAppend.Length == 0)
            {
                return false;
            }

            sb.Append('\n').Append(toAppend);
            return true;
        }

        private static string SanitizeMissionField(string text, string nonce, int maxLen)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            string sanitized = SecurityPolicy.SanitizeUntrustedText(text, nonce, maxLen > 0 ? maxLen * 2 : 0);
            sanitized = SecurityPolicy.ScrubSecretsForLog(sanitized);
            if (sanitized.IndexOf("MISSION_STATE", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                sanitized = SafeRegexReplace(MissionTagEscapeRegex, sanitized, "($1MISSION_STATE)");
            }
            sanitized = CollapseWhitespaceSingleLine(sanitized);
            if (maxLen > 0 && sanitized.Length > maxLen)
            {
                sanitized = ClipSingleLine(sanitized, maxLen);
            }
            return sanitized;
        }

        private static void SplitMainSentenceIntoClauses(string sentence, List<string> target)
        {
            string[] seqParts = SafeRegexSplit(SequenceSeparatorRegex, sentence);
            for (int i = 0; i < seqParts.Length; i++)
            {
                string part = (seqParts[i] ?? string.Empty).Trim();
                if (part.Length == 0)
                {
                    continue;
                }

                // Also split on "дальше" when RHS has a clear continuation clause
                string[] dalsheParts = SplitOnDalsheIfClause(part);
                for (int j = 0; j < dalsheParts.Length; j++)
                {
                    SplitOnSoftActionBoundaries(dalsheParts[j], target);
                }
            }
        }

        private static string[] SplitOnDalsheIfClause(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.IndexOf("дальше", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return new string[] { text };
            }

            Match m = SafeRegexMatch(DalsheSeparatorRegex, text);
            if (m == null || !m.Success)
            {
                return new string[] { text };
            }

            var parts = new List<string>();
            int cursor = 0;
            int guard = 0;
            while (m != null && m.Success && guard < 32)
            {
                guard++;
                int rhsStart = m.Index + m.Length;
                int leftTrimmedLen = CountTrimmedLength(text, cursor, m.Index);
                if (leftTrimmedLen >= 3 && (StartsWithActionClauseAt(text, rhsStart) || HasAtLeastTwoWordsAt(text, rhsStart)))
                {
                    parts.Add(text.Substring(cursor, m.Index - cursor).Trim());
                    cursor = rhsStart;
                }
                m = SafeRegexNextMatch(m);
            }

            string tail = text.Substring(cursor).Trim();
            if (tail.Length > 0)
            {
                parts.Add(tail);
            }

            return parts.Count > 0 ? parts.ToArray() : new string[] { text };
        }

        // Single-pass O(N) soft boundary splitter: never copies or normalizes the trailing remainder per comma.
        private static void SplitOnSoftActionBoundaries(string segment, List<string> target)
        {
            string trimmed = (segment ?? string.Empty).Trim();
            if (trimmed.Length == 0)
            {
                return;
            }

            int len = trimmed.Length;
            int startIdx = 0;
            int pos = 0;

            while (pos < len)
            {
                int delimStart = -1;
                int rhsStart = -1;
                char c = trimmed[pos];

                if (c == ',' || c == ':')
                {
                    if (c == ':' && (pos + 1 >= len || !char.IsWhiteSpace(trimmed[pos + 1])))
                    {
                        pos++;
                        continue;
                    }
                    if (c == ':')
                    {
                        string leftProbe = trimmed.Substring(startIdx, pos - startIdx);
                        if (!IsNarrativeOrContextPreambleClause(leftProbe))
                        {
                            pos++;
                            continue;
                        }
                    }
                    delimStart = pos;
                    int p = pos + 1;
                    while (p < len && char.IsWhiteSpace(trimmed[p]))
                    {
                        p++;
                    }
                    // Consume optional single conjunction after comma (" , и " / " , а " / " , но ")
                    if (c == ',')
                    {
                        int afterConj = TrySkipConjunctionToken(trimmed, p);
                        if (afterConj > p)
                        {
                            p = afterConj;
                        }
                    }
                    rhsStart = p;
                }
                else if (char.IsWhiteSpace(c))
                {
                    int p = pos;
                    while (p < len && char.IsWhiteSpace(trimmed[p]))
                    {
                        p++;
                    }
                    int afterConj = TrySkipConjunctionToken(trimmed, p);
                    if (afterConj > p)
                    {
                        delimStart = pos;
                        rhsStart = afterConj;
                    }
                }

                if (delimStart >= startIdx && rhsStart > delimStart && rhsStart < len)
                {
                    int leftLen = CountTrimmedLength(trimmed, startIdx, delimStart);
                    int rightLen = CountTrimmedLength(trimmed, rhsStart, len);
                    if (leftLen >= 3 && rightLen >= 3 && StartsWithActionClauseAt(trimmed, rhsStart))
                    {
                        AddCleanedMainClause(target, trimmed.Substring(startIdx, delimStart - startIdx));
                        startIdx = rhsStart;
                        pos = rhsStart;
                        continue;
                    }
                    pos = rhsStart;
                    continue;
                }

                pos++;
            }

            if (startIdx < len)
            {
                AddCleanedMainClause(target, trimmed.Substring(startIdx));
            }
        }

        // Linear O(N) fallback split for long comma-free Russian spoken commands
        private static List<string> TryFallbackSplitLongClause(string clause)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(clause))
            {
                return result;
            }

            int totalWords = CountWordsFast(clause);
            if (totalWords < 6)
            {
                return result;
            }

            int len = clause.Length;
            int wordsSoFar = 0;
            bool inWord = false;
            int bestSplitLeftEnd = -1;
            int bestSplitRightStart = -1;
            int bestBalanceDiff = int.MaxValue;

            for (int pos = 0; pos < len; pos++)
            {
                char c = clause[pos];
                if (char.IsLetterOrDigit(c))
                {
                    if (!inWord)
                    {
                        wordsSoFar++;
                        inWord = true;
                    }
                    continue;
                }
                if (c != '-' && c != '\'')
                {
                    inWord = false;
                }

                int delimStart = -1;
                int rhsStart = -1;
                if (c == ',')
                {
                    delimStart = pos;
                    int p = pos + 1;
                    while (p < len && char.IsWhiteSpace(clause[p])) p++;
                    int afterConj = TrySkipConjunctionToken(clause, p);
                    if (afterConj > p) p = afterConj;
                    rhsStart = p;
                }
                else if (char.IsWhiteSpace(c))
                {
                    int p = pos;
                    while (p < len && char.IsWhiteSpace(clause[p])) p++;
                    int afterConj = TrySkipConjunctionToken(clause, p);
                    if (afterConj > p)
                    {
                        delimStart = pos;
                        rhsStart = afterConj;
                    }
                }

                if (delimStart > 0 && rhsStart > delimStart && rhsStart < len)
                {
                    int rightApproxWords = totalWords - wordsSoFar;
                    if (wordsSoFar >= 3 && rightApproxWords >= 3)
                    {
                        int diff = Math.Abs(wordsSoFar - rightApproxWords);
                        if (diff < bestBalanceDiff)
                        {
                            bestBalanceDiff = diff;
                            bestSplitLeftEnd = delimStart;
                            bestSplitRightStart = rhsStart;
                        }
                    }
                }
            }

            if (bestSplitLeftEnd > 0 && bestSplitRightStart > bestSplitLeftEnd)
            {
                string left = clause.Substring(0, bestSplitLeftEnd).Trim();
                string right = clause.Substring(bestSplitRightStart).Trim();
                if (CountWordsFast(left) >= 3 && CountWordsFast(right) >= 3)
                {
                    string leftNorm = NormalizeForMatch(left);
                    string rightNorm = NormalizeForMatch(right);
                    bool leftHasSignal = CountDistinctActionVerbs(leftNorm) >= 1 || InferAppHint(left).Length > 0;
                    bool rightHasSignal = CountDistinctActionVerbs(rightNorm) >= 1 || InferAppHint(right).Length > 0;
                    if (leftHasSignal && rightHasSignal)
                    {
                        AddCleanedMainClause(result, left);
                        AddCleanedMainClause(result, right);
                    }
                }
            }

            return result;
        }

        private static void AddCleanedMainClause(List<string> target, string raw)
        {
            string cleaned = CleanMainClause(raw);
            if (cleaned.Length < 3)
            {
                return;
            }

            // Drop bare filler fragments like "всё" / "все"
            string norm = NormalizeForMatch(cleaned);
            if (norm == "все" || norm == "это" || norm == "там" || norm == "тут")
            {
                return;
            }

            target.Add(cleaned);
        }

        private static string CleanMainClause(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            string s = CollapseWhitespaceSingleLine(raw);
            s = s.Trim(' ', ',', '.', ';', ':', '-', '\u2013', '\u2014');

            for (int guard = 0; guard < 3; guard++)
            {
                string next = SafeRegexReplace(LeadingConnectorRegex, s, string.Empty).Trim(' ', ',', '.', ';', ':', '-', '\u2013', '\u2014');
                if (next.Length == s.Length)
                {
                    break;
                }
                s = next;
            }

            if (s.EndsWith(" и", StringComparison.OrdinalIgnoreCase) || s.EndsWith(" а", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(0, s.Length - 2).Trim();
            }

            return s;
        }

        private static string CleanHintClause(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            string s = CollapseWhitespaceSingleLine(SecurityPolicy.ScrubSecretsForLog(raw));
            s = s.Trim(' ', ',', ';', '-', '\u2013', '\u2014');
            if (s.StartsWith("а если ", StringComparison.OrdinalIgnoreCase)
                || s.StartsWith("и если ", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(2).Trim();
            }
            else if (s.StartsWith("но если ", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(3).Trim();
            }

            s = CapitalizeFirstLetter(s);
            return ClipSingleLine(s, 160);
        }

        private static string FormatFullSubgoalTitle(string rawClause)
        {
            string clean = CleanMainClause(rawClause);
            if (clean.Length == 0)
            {
                return string.Empty;
            }

            clean = SecurityPolicy.ScrubSecretsForLog(clean);
            clean = CollapseWhitespaceSingleLine(clean);
            clean = CapitalizeFirstLetter(clean);
            return clean;
        }

        private static string FormatSubgoalTitle(string rawClause)
        {
            string full = FormatFullSubgoalTitle(rawClause);
            if (full.Length == 0)
            {
                return string.Empty;
            }

            return ClipSingleLine(full, MaxSubgoalTitleChars);
        }

        private static int FindBestMergeIndex(List<string> clauses)
        {
            int bestIdx = clauses.Count - 2;
            int bestScore = int.MaxValue;
            int lastPairIdx = clauses.Count - 2;

            for (int i = 0; i < clauses.Count - 1; i++)
            {
                int combinedLen = clauses[i].Length + clauses[i + 1].Length + 2;
                int score = combinedLen;
                if (combinedLen > MaxSubgoalTitleChars)
                {
                    score += 200;
                    if (i == lastPairIdx)
                    {
                        score += 250;
                    }
                }

                string appA = InferAppHint(clauses[i]);
                string appB = InferAppHint(clauses[i + 1]);
                if (appA.Length == 0 || appB.Length == 0 || string.Equals(appA, appB, StringComparison.OrdinalIgnoreCase))
                {
                    score -= 60;
                }
                else
                {
                    score += 150;
                }

                if (score < bestScore)
                {
                    bestScore = score;
                    bestIdx = i;
                }
            }
            return bestIdx;
        }

        // O(1) prefix word peek: reads at most 3 words starting at startIndex without allocating substrings.
        private static bool StartsWithActionClauseAt(string text, int startIndex)
        {
            if (string.IsNullOrEmpty(text) || startIndex < 0 || startIndex >= text.Length)
            {
                return false;
            }

            int idx = startIndex;
            int checkedTokens = 0;

            while (idx < text.Length && checkedTokens < 3)
            {
                string token = ReadNextNormalizedWord(text, ref idx);
                if (token.Length == 0)
                {
                    break;
                }
                if (ActionVerbs.Contains(token))
                {
                    return true;
                }
                if (!ClauseLeadFillers.Contains(token))
                {
                    break;
                }
                checkedTokens++;
            }

            return false;
        }

        private static bool HasAtLeastTwoWordsAt(string text, int startIndex)
        {
            if (string.IsNullOrEmpty(text) || startIndex < 0 || startIndex >= text.Length)
            {
                return false;
            }

            int count = 0;
            bool inWord = false;
            for (int i = startIndex; i < text.Length; i++)
            {
                if (char.IsLetterOrDigit(text[i]))
                {
                    if (!inWord)
                    {
                        count++;
                        if (count >= 2)
                        {
                            return true;
                        }
                        inWord = true;
                    }
                }
                else if (text[i] != '-' && text[i] != '\'')
                {
                    inWord = false;
                }
            }
            return false;
        }

        private static int CountTrimmedLength(string text, int start, int endExclusive)
        {
            int s = start;
            int e = endExclusive;
            while (s < e && char.IsWhiteSpace(text[s])) s++;
            while (e > s && char.IsWhiteSpace(text[e - 1])) e--;
            return e - s;
        }

        private static int TrySkipConjunctionToken(string text, int start)
        {
            int len = text.Length;
            if (start >= len)
            {
                return start;
            }

            char c0 = char.ToLowerInvariant(text[start]);
            if (c0 == 'и' || c0 == 'а')
            {
                int after = start + 1;
                if (after < len && char.IsWhiteSpace(text[after]))
                {
                    while (after < len && char.IsWhiteSpace(text[after])) after++;
                    return after;
                }
            }
            else if (c0 == 'н' && start + 2 < len
                && char.ToLowerInvariant(text[start + 1]) == 'о'
                && char.IsWhiteSpace(text[start + 2]))
            {
                int after = start + 2;
                while (after < len && char.IsWhiteSpace(text[after])) after++;
                return after;
            }
            else if (c0 == 'a' && start + 3 < len
                && char.ToLowerInvariant(text[start + 1]) == 'n'
                && char.ToLowerInvariant(text[start + 2]) == 'd'
                && char.IsWhiteSpace(text[start + 3]))
            {
                int after = start + 3;
                while (after < len && char.IsWhiteSpace(text[after])) after++;
                return after;
            }

            return start;
        }

        private static string ReadNextNormalizedWord(string text, ref int index)
        {
            int len = text.Length;
            while (index < len && !char.IsLetterOrDigit(text[index]))
            {
                index++;
            }

            int start = index;
            int maxScan = Math.Min(len, start + 40);
            var sb = new StringBuilder(16);
            while (index < maxScan && (char.IsLetterOrDigit(text[index]) || text[index] == '-'))
            {
                char ch = char.ToLowerInvariant(text[index]);
                if (ch == 'ё')
                {
                    ch = 'е';
                }
                sb.Append(ch);
                index++;
            }

            while (index < len && (char.IsLetterOrDigit(text[index]) || text[index] == '-'))
            {
                index++;
            }

            if (sb.Length == 0)
            {
                return string.Empty;
            }

            return sb.ToString().Trim('-');
        }

        private static bool IsNarrativeOrContextPreambleClause(string clause)
        {
            if (string.IsNullOrWhiteSpace(clause))
            {
                return true;
            }

            string norm = NormalizeForMatch(clause);
            if (norm.Length == 0)
            {
                return true;
            }

            string flat = FlattenPunctuationToSpaces(norm);

            // Check generic help preamble without concrete app/imperative ("мне нужно чтобы ты помог...")
            if (ContainsAnyWordBounded(flat, GenericHelpPreambles))
            {
                if (!HasSecondPersonImperativeVerb(norm) && InferAppHint(norm).Length == 0)
                {
                    return true;
                }
            }

            // Check narrative / past-tense backstory cues ("мы вчера", "я уже", "у меня сейчас", "помнишь", "короче у меня", "он сказал", "там было")
            if (ContainsAnyWordBounded(flat, NarrativePreambleCues))
            {
                if (!HasSecondPersonImperativeVerb(norm))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsPureNarrativeBackstory(string norm)
        {
            string flat = FlattenPunctuationToSpaces(norm);
            return ContainsAnyWordBounded(flat, NarrativePreambleCues)
                || ContainsAnyWordBounded(flat, GenericHelpPreambles);
        }

        private static bool HasSecondPersonImperativeVerb(string norm)
        {
            if (string.IsNullOrEmpty(norm))
            {
                return false;
            }

            int idx = 0;
            while (idx < norm.Length)
            {
                string token = ReadNextWord(norm, ref idx);
                if (token.Length == 0)
                {
                    break;
                }
                if (ActionVerbs.Contains(token) && !PastTenseActionVerbs.Contains(token) && !IsRussianInfinitive(token))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsRussianInfinitive(string token)
        {
            return token.Length >= 4
                && (token.EndsWith("ть", StringComparison.Ordinal)
                    || token.EndsWith("ться", StringComparison.Ordinal)
                    || token.EndsWith("ти", StringComparison.Ordinal));
        }

        private static bool MayContainConditionalCue(string normSentence)
        {
            return normSentence.IndexOf("если", StringComparison.Ordinal) >= 0
                || normSentence.IndexOf("случа", StringComparison.Ordinal) >= 0
                || normSentence.IndexOf("if ", StringComparison.Ordinal) >= 0
                || normSentence.IndexOf("in case", StringComparison.Ordinal) >= 0;
        }

        private static int FindNextPendingSubgoalIndexLocked(ActiveMissionState state, int afterIdx)
        {
            if (state == null || state.Subgoals == null)
            {
                return -1;
            }
            for (int i = afterIdx + 1; i < state.Subgoals.Count; i++)
            {
                if (state.Subgoals[i].Status == MissionSubgoalStatus.Pending)
                {
                    return i;
                }
            }
            for (int i = 0; i < state.Subgoals.Count; i++)
            {
                if (state.Subgoals[i].Status == MissionSubgoalStatus.Pending)
                {
                    return i;
                }
            }
            return -1;
        }

        private static bool MatchesSubgoalTargetContext(MissionSubgoal sub, string fgNorm, string toolNorm, string resNorm)
        {
            if (sub == null)
            {
                return false;
            }

            bool isNavTool = toolNorm == "window"
                || toolNorm == "open_app"
                || toolNorm == "browser"
                || toolNorm == "focus_window"
                || toolNorm == "switch_window";
            string probeText = isNavTool ? (fgNorm + " " + resNorm) : fgNorm;
            if (string.IsNullOrWhiteSpace(probeText))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(sub.AppHint) && MatchesAppLabelInText(sub.AppHint, probeText))
            {
                return true;
            }

            List<string> titleApps = CollectAppLabelsInText(NormalizeForMatch(sub.Title ?? string.Empty));
            for (int i = 0; i < titleApps.Count; i++)
            {
                if (MatchesAppLabelInText(titleApps[i], probeText))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool AreSameTargetAppAndDomain(MissionSubgoal a, MissionSubgoal b)
        {
            if (a == null || b == null)
            {
                return false;
            }

            List<string> appsA = CollectSubgoalAppLabels(a);
            List<string> appsB = CollectSubgoalAppLabels(b);
            if (appsA.Count == 0 || appsB.Count == 0)
            {
                return false;
            }
            if (appsA.Count != appsB.Count)
            {
                return false;
            }
            for (int i = 0; i < appsA.Count; i++)
            {
                if (!appsB.Contains(appsA[i]))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool HasDistinctDomainCueInText(MissionSubgoal nextSub, MissionSubgoal activeSub, string fgNorm)
        {
            if (string.IsNullOrEmpty(fgNorm))
            {
                return false;
            }

            List<string> activeApps = CollectSubgoalAppLabels(activeSub);
            List<string> nextApps = CollectSubgoalAppLabels(nextSub);
            for (int i = 0; i < nextApps.Count; i++)
            {
                string lbl = nextApps[i];
                if (!activeApps.Contains(lbl) && MatchesAppLabelInText(lbl, fgNorm))
                {
                    return true;
                }
            }
            return false;
        }

        private static List<string> CollectSubgoalAppLabels(MissionSubgoal sub)
        {
            var labels = CollectAppLabelsInText(NormalizeForMatch(sub.Title ?? string.Empty));
            if (!string.IsNullOrEmpty(sub.AppHint) && !labels.Contains(sub.AppHint))
            {
                labels.Add(sub.AppHint);
            }
            return labels;
        }

        private static List<string> CollectAppLabelsInText(string normText)
        {
            var labels = new List<string>();
            if (string.IsNullOrEmpty(normText))
            {
                return labels;
            }
            for (int i = 0; i < AppHintMatchers.Length; i++)
            {
                string label = AppHintMatchers[i].Value;
                if (labels.Contains(label))
                {
                    continue;
                }
                if (normText.IndexOf(AppHintMatchers[i].Key, StringComparison.Ordinal) >= 0)
                {
                    labels.Add(label);
                }
            }
            return labels;
        }

        private static bool MatchesAppLabelInText(string appLabel, string normText)
        {
            if (string.IsNullOrEmpty(appLabel) || string.IsNullOrEmpty(normText))
            {
                return false;
            }
            for (int i = 0; i < AppHintMatchers.Length; i++)
            {
                if (string.Equals(AppHintMatchers[i].Value, appLabel, StringComparison.OrdinalIgnoreCase))
                {
                    if (normText.IndexOf(AppHintMatchers[i].Key, StringComparison.Ordinal) >= 0)
                    {
                        return true;
                    }
                }
            }
            return normText.IndexOf(NormalizeForMatch(appLabel), StringComparison.Ordinal) >= 0;
        }

        private static bool DidToolCompleteActiveSubgoal(MissionSubgoal activeSub, string fgNorm, string toolNorm, string resNorm)
        {
            string titleNorm = NormalizeForMatch(activeSub.Title ?? string.Empty);
            if (titleNorm.Length == 0)
            {
                return false;
            }

            // 1. Pure open / launch / switch / focus subgoal completed by window / open_app / browser / click (or aliases)
            bool isOpenGoal = titleNorm.StartsWith("открой", StringComparison.Ordinal)
                || titleNorm.StartsWith("запусти", StringComparison.Ordinal)
                || titleNorm.StartsWith("перейди", StringComparison.Ordinal)
                || titleNorm.StartsWith("переключись", StringComparison.Ordinal)
                || titleNorm.StartsWith("переключи", StringComparison.Ordinal)
                || titleNorm.StartsWith("вернись", StringComparison.Ordinal)
                || titleNorm.StartsWith("open ", StringComparison.Ordinal)
                || titleNorm.StartsWith("launch ", StringComparison.Ordinal)
                || titleNorm.StartsWith("switch ", StringComparison.Ordinal)
                || titleNorm.StartsWith("focus ", StringComparison.Ordinal);

            bool hasSecondaryWorkVerb = ContainsWordBounded(titleNorm, "получи")
                || ContainsWordBounded(titleNorm, "создай")
                || ContainsWordBounded(titleNorm, "скопируй")
                || ContainsWordBounded(titleNorm, "вставь")
                || ContainsWordBounded(titleNorm, "отправь")
                || ContainsWordBounded(titleNorm, "напиши")
                || ContainsWordBounded(titleNorm, "настрой")
                || ContainsWordBounded(titleNorm, "скачай")
                || ContainsWordBounded(titleNorm, "дождись")
                || ContainsWordBounded(titleNorm, "copy")
                || ContainsWordBounded(titleNorm, "paste")
                || ContainsWordBounded(titleNorm, "send");

            if (isOpenGoal && !hasSecondaryWorkVerb
                && (toolNorm == "window" || toolNorm == "open_app" || toolNorm == "browser"
                    || toolNorm == "focus_window" || toolNorm == "switch_window"
                    || (toolNorm == "click" && fgNorm.Length > 0)))
            {
                if (MatchesSubgoalTargetContext(activeSub, fgNorm, toolNorm, resNorm))
                {
                    return true;
                }
            }

            // 2. Copy / clipboard milestone (canonical keyboard / pc_tool / click or clipboard alias)
            bool isCopyGoal = ContainsWordBounded(titleNorm, "скопируй")
                || ContainsWordBounded(titleNorm, "copy");
            if (isCopyGoal && (
                ((toolNorm == "clipboard" || toolNorm == "pc_tool")
                    && resNorm.IndexOf("empty", StringComparison.Ordinal) < 0
                    && (toolNorm == "clipboard"
                        || resNorm.IndexOf("clipboard", StringComparison.Ordinal) >= 0
                        || resNorm.IndexOf("copied", StringComparison.Ordinal) >= 0
                        || resNorm.IndexOf("copy", StringComparison.Ordinal) >= 0
                        || resNorm.IndexOf("буфер", StringComparison.Ordinal) >= 0))
                || (toolNorm == "keyboard"
                    && (resNorm.IndexOf("ctrl+c", StringComparison.Ordinal) >= 0
                        || resNorm.IndexOf("copied", StringComparison.Ordinal) >= 0
                        || resNorm.IndexOf("copy", StringComparison.Ordinal) >= 0))
                || (toolNorm == "click"
                    && (resNorm.IndexOf("copy", StringComparison.Ordinal) >= 0
                        || resNorm.IndexOf("copied", StringComparison.Ordinal) >= 0
                        || resNorm.IndexOf("скопир", StringComparison.Ordinal) >= 0))))
            {
                return true;
            }

            // 3. Paste / insert / input milestone (canonical keyboard / pc_tool or type_text / paste_text aliases)
            bool isPasteGoal = ContainsWordBounded(titleNorm, "вставь")
                || ContainsWordBounded(titleNorm, "вбей")
                || ContainsWordBounded(titleNorm, "пропиши")
                || ContainsWordBounded(titleNorm, "введи")
                || ContainsWordBounded(titleNorm, "paste");
            bool isKeyboardInputResult = toolNorm == "keyboard" && !IsPureNavOrCopyKeyboardResult(resNorm);
            if (isPasteGoal && (isKeyboardInputResult
                || toolNorm == "type_text"
                || toolNorm == "paste_text"
                || (toolNorm == "pc_tool"
                    && (resNorm.IndexOf("paste", StringComparison.Ordinal) >= 0
                        || resNorm.IndexOf("clipboard", StringComparison.Ordinal) >= 0
                        || resNorm.IndexOf("встав", StringComparison.Ordinal) >= 0))))
            {
                if (string.IsNullOrEmpty(activeSub.AppHint) || fgNorm.Length == 0 || MatchesAppLabelInText(activeSub.AppHint, fgNorm))
                {
                    return true;
                }
            }

            // 4. Send / ask / write milestone (canonical keyboard / click or type_text / paste_text aliases; never when queued or waiting)
            bool isSendGoal = ContainsWordBounded(titleNorm, "напиши")
                || ContainsWordBounded(titleNorm, "отправь")
                || ContainsWordBounded(titleNorm, "спроси")
                || ContainsWordBounded(titleNorm, "попроси")
                || ContainsWordBounded(titleNorm, "перешли")
                || ContainsWordBounded(titleNorm, "send")
                || ContainsWordBounded(titleNorm, "write")
                || ContainsWordBounded(titleNorm, "ask");
            bool alsoWaits = ContainsWordBounded(titleNorm, "дождись")
                || ContainsWordBounded(titleNorm, "подожди")
                || ContainsWordBounded(titleNorm, "wait");
            bool isSendToolMatch = isKeyboardInputResult
                || toolNorm == "type_text"
                || toolNorm == "paste_text"
                || (toolNorm == "click"
                    && (resNorm.IndexOf("send", StringComparison.Ordinal) >= 0
                        || resNorm.IndexOf("отправ", StringComparison.Ordinal) >= 0
                        || resNorm.IndexOf("submit", StringComparison.Ordinal) >= 0));
            if (isSendGoal && !alsoWaits
                && isSendToolMatch
                && resNorm.IndexOf("queued", StringComparison.Ordinal) < 0
                && resNorm.IndexOf("очеред", StringComparison.Ordinal) < 0)
            {
                if (string.IsNullOrEmpty(activeSub.AppHint) || fgNorm.Length == 0 || MatchesAppLabelInText(activeSub.AppHint, fgNorm))
                {
                    return true;
                }
            }

            // 5. Wait / read / inspect / save milestones (canonical wait_for_ui / read_screen_text / pc_tool / click / browser)
            if (alsoWaits && toolNorm == "wait_for_ui"
                && resNorm.IndexOf("timeout", StringComparison.Ordinal) < 0
                && resNorm.IndexOf("preempt", StringComparison.Ordinal) < 0
                && resNorm.IndexOf("met=false", StringComparison.Ordinal) < 0)
            {
                return true;
            }

            bool isReadOrInspectGoal = (ContainsWordBounded(titleNorm, "прочитай")
                || ContainsWordBounded(titleNorm, "посмотри")
                || ContainsWordBounded(titleNorm, "проверь")
                || ContainsWordBounded(titleNorm, "узнай")
                || ContainsWordBounded(titleNorm, "read")
                || ContainsWordBounded(titleNorm, "check")
                || ContainsWordBounded(titleNorm, "inspect"))
                && !isPasteGoal && !isSendGoal && !isCopyGoal;
            if (isReadOrInspectGoal
                && (toolNorm == "read_screen_text"
                    || (toolNorm == "pc_tool" && resNorm.Length > 0)
                    || (toolNorm == "browser" && resNorm.Length > 0)))
            {
                if (string.IsNullOrEmpty(activeSub.AppHint) || fgNorm.Length == 0 || MatchesAppLabelInText(activeSub.AppHint, fgNorm))
                {
                    return true;
                }
            }

            bool isSaveOrConfirmGoal = (ContainsWordBounded(titleNorm, "сохрани")
                || ContainsWordBounded(titleNorm, "нажми")
                || ContainsWordBounded(titleNorm, "кликни")
                || ContainsWordBounded(titleNorm, "save")
                || ContainsWordBounded(titleNorm, "click"))
                && !isPasteGoal && !isSendGoal && !isCopyGoal;
            if (isSaveOrConfirmGoal
                && (toolNorm == "click"
                    || (toolNorm == "keyboard" && (resNorm.IndexOf("ctrl+s", StringComparison.Ordinal) >= 0 || resNorm.IndexOf("enter", StringComparison.Ordinal) >= 0))))
            {
                if (string.IsNullOrEmpty(activeSub.AppHint) || fgNorm.Length == 0 || MatchesAppLabelInText(activeSub.AppHint, fgNorm))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsPureNavOrCopyKeyboardResult(string resNorm)
        {
            if (string.IsNullOrEmpty(resNorm))
            {
                return false;
            }
            if (resNorm.IndexOf("type", StringComparison.Ordinal) >= 0
                || resNorm.IndexOf("paste", StringComparison.Ordinal) >= 0
                || resNorm.IndexOf("ctrl+v", StringComparison.Ordinal) >= 0
                || resNorm.IndexOf("встав", StringComparison.Ordinal) >= 0
                || resNorm.IndexOf("напечат", StringComparison.Ordinal) >= 0
                || resNorm.IndexOf("введ", StringComparison.Ordinal) >= 0
                || resNorm.IndexOf("sent", StringComparison.Ordinal) >= 0)
            {
                return false;
            }
            return resNorm.IndexOf("ctrl+c", StringComparison.Ordinal) >= 0
                || resNorm.IndexOf("ctrl+a", StringComparison.Ordinal) >= 0
                || resNorm.IndexOf("escape", StringComparison.Ordinal) >= 0
                || resNorm.IndexOf("alt+tab", StringComparison.Ordinal) >= 0
                || resNorm.IndexOf("pgup", StringComparison.Ordinal) >= 0
                || resNorm.IndexOf("pgdn", StringComparison.Ordinal) >= 0;
        }

        private static bool IsToolFailureResult(string resNorm)
        {
            if (string.IsNullOrEmpty(resNorm))
            {
                return false;
            }
            return resNorm.StartsWith("error", StringComparison.Ordinal)
                || resNorm.StartsWith("failed", StringComparison.Ordinal)
                || resNorm.StartsWith("ошибка", StringComparison.Ordinal)
                || resNorm.IndexOf("blocked_by_policy", StringComparison.Ordinal) >= 0
                || resNorm.IndexOf("no_visual_change", StringComparison.Ordinal) >= 0
                || resNorm.IndexOf("not_found", StringComparison.Ordinal) >= 0
                || resNorm.IndexOf("rejected", StringComparison.Ordinal) >= 0;
        }

        private static string BuildStepEvidenceSummary(string toolName, string toolResult, string foregroundInfo)
        {
            var sb = new StringBuilder(128);
            if (!string.IsNullOrWhiteSpace(toolName))
            {
                sb.Append(toolName.Trim());
            }
            if (!string.IsNullOrWhiteSpace(foregroundInfo))
            {
                if (sb.Length > 0) sb.Append(" @ ");
                sb.Append(ClipSingleLine(foregroundInfo, 64));
            }
            if (!string.IsNullOrWhiteSpace(toolResult))
            {
                if (sb.Length > 0) sb.Append(": ");
                sb.Append(ClipSingleLine(toolResult, 64));
            }
            return sb.ToString();
        }

        private static string[] SafeRegexSplit(Regex rx, string input)
        {
            try
            {
                return rx.Split(input);
            }
            catch (RegexMatchTimeoutException)
            {
                return new string[] { input };
            }
        }

        private static Match SafeRegexMatch(Regex rx, string input)
        {
            try
            {
                return rx.Match(input);
            }
            catch (RegexMatchTimeoutException)
            {
                return null;
            }
        }

        private static Match SafeRegexNextMatch(Match current)
        {
            try
            {
                return current.NextMatch();
            }
            catch (RegexMatchTimeoutException)
            {
                return null;
            }
        }

        private static string SafeRegexReplace(Regex rx, string input, string replacement)
        {
            try
            {
                return rx.Replace(input, replacement);
            }
            catch (RegexMatchTimeoutException)
            {
                return input;
            }
        }

        private static string SafeTruncateUtf16(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= maxChars)
            {
                return text ?? string.Empty;
            }
            int cut = maxChars;
            if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
            {
                cut--;
            }
            return text.Substring(0, cut);
        }

        private static bool StartsWithConditionalStarter(string norm)
        {
            if (string.IsNullOrEmpty(norm))
            {
                return false;
            }

            for (int i = 0; i < ConditionalStarters.Length; i++)
            {
                if (norm.StartsWith(ConditionalStarters[i], StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasExplicitSequenceWorkflow(string norm)
        {
            if (string.IsNullOrEmpty(norm))
            {
                return false;
            }

            if (ContainsAnyWordBounded(norm, StrongSequenceMarkers))
            {
                return true;
            }

            if (ContainsAnyWordBounded(norm, SequenceLeadMarkers)
                && ContainsAnyWordBounded(norm, WeakSequenceTailMarkers))
            {
                return true;
            }

            return false;
        }

        private static string ExtractNonConditionalMainText(string trimmed)
        {
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                return string.Empty;
            }

            string normalizedNewlines = CollapseWhitespacePreserveNewlines(trimmed);
            string[] sentences = SafeRegexSplit(SentenceSplitRegex, normalizedNewlines);
            var kept = new List<string>(sentences.Length);

            for (int i = 0; i < sentences.Length; i++)
            {
                string sentence = (sentences[i] ?? string.Empty).Trim();
                if (sentence.Length == 0)
                {
                    continue;
                }

                string normSentence = NormalizeForMatch(sentence);
                if (StartsWithConditionalStarter(normSentence))
                {
                    continue;
                }

                string mainPart = sentence;
                if (MayContainConditionalCue(normSentence))
                {
                    Match condMatch = SafeRegexMatch(MidSentenceConditionalRegex, sentence);
                    if (condMatch != null && condMatch.Success && condMatch.Index > 0)
                    {
                        string condTail = sentence.Substring(condMatch.Index + condMatch.Length).Trim();
                        if (condTail.Length >= 6)
                        {
                            mainPart = sentence.Substring(0, condMatch.Index).Trim();
                        }
                    }
                }

                if (mainPart.Length == 0)
                {
                    continue;
                }

                if (IsNarrativeOrContextPreambleClause(mainPart))
                {
                    continue;
                }

                kept.Add(mainPart);
            }

            return kept.Count > 0 ? string.Join(". ", kept.ToArray()) : string.Empty;
        }

        private static string StripLeadingSpokenFillers(string flat, bool includeDictationFillers)
        {
            if (string.IsNullOrEmpty(flat))
            {
                return string.Empty;
            }

            string cur = flat.Trim();
            for (int guard = 0; guard < 5; guard++)
            {
                bool matched = false;
                for (int i = 0; i < SpokenLeadingFillers.Length; i++)
                {
                    string filler = SpokenLeadingFillers[i];
                    if (StartsWithWordBounded(cur, filler))
                    {
                        cur = cur.Substring(filler.Length).TrimStart();
                        matched = true;
                        break;
                    }
                }
                if (!matched && includeDictationFillers)
                {
                    string[] extra = new string[] { "еще", "также", "обязательно", "просто", "тут", "там", "сюда", "туда" };
                    for (int i = 0; i < extra.Length; i++)
                    {
                        if (StartsWithWordBounded(cur, extra[i]))
                        {
                            cur = cur.Substring(extra[i].Length).TrimStart();
                            matched = true;
                            break;
                        }
                    }
                }
                if (!matched || cur.Length == 0)
                {
                    break;
                }
            }

            return cur;
        }

        private static string StripPoliteFillersInside(string flat)
        {
            if (string.IsNullOrEmpty(flat))
            {
                return string.Empty;
            }

            string[] tokens = flat.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var sb = new StringBuilder(flat.Length);
            for (int i = 0; i < tokens.Length; i++)
            {
                string t = tokens[i];
                if (t == "пожалуйста" || t == "плиз" || t == "please")
                {
                    continue;
                }
                if (sb.Length > 0)
                {
                    sb.Append(' ');
                }
                sb.Append(t);
            }
            return sb.ToString();
        }

        private static bool StartsWithWordBounded(string text, string prefix)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(prefix) || text.Length < prefix.Length)
            {
                return false;
            }
            if (!text.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }
            if (text.Length == prefix.Length)
            {
                return true;
            }
            return !IsWordChar(text[prefix.Length]);
        }

        private static int IndexOfWordBounded(string text, string phrase)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(phrase))
            {
                return -1;
            }

            int start = 0;
            while (start <= text.Length - phrase.Length)
            {
                int idx = text.IndexOf(phrase, start, StringComparison.Ordinal);
                if (idx < 0)
                {
                    return -1;
                }

                bool leftOk = (idx == 0) || !IsWordChar(text[idx - 1]);
                int endIdx = idx + phrase.Length;
                bool rightOk = (endIdx >= text.Length) || !IsWordChar(text[endIdx]);
                if (leftOk && rightOk)
                {
                    return idx;
                }

                start = idx + 1;
            }

            return -1;
        }

        private static bool IsUserQuestionOrComplaint(string rawTrimmed, string norm, string mainNorm)
        {
            string flat = FlattenPunctuationToSpaces(norm);
            string stripped = StripLeadingSpokenFillers(flat, false);
            if (stripped.Length == 0)
            {
                return false;
            }

            for (int i = 0; i < QuestionOrComplaintStarters.Length; i++)
            {
                string starter = QuestionOrComplaintStarters[i];
                if (starter.EndsWith(" ", StringComparison.Ordinal))
                {
                    if (stripped.StartsWith(starter, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
                else if (StartsWithWordBounded(stripped, starter))
                {
                    return true;
                }
            }

            if (rawTrimmed.EndsWith("?", StringComparison.Ordinal))
            {
                bool isPoliteRequest = false;
                for (int i = 0; i < PoliteRequestStarters.Length; i++)
                {
                    if (StartsWithWordBounded(stripped, PoliteRequestStarters[i]))
                    {
                        isPoliteRequest = true;
                        break;
                    }
                }

                if (!isPoliteRequest && !HasExplicitSequenceWorkflow(mainNorm))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsSingleChatDictationCommand(string mainText, string mainNorm)
        {
            if (string.IsNullOrEmpty(mainNorm))
            {
                return false;
            }

            string mainFlat = StripPoliteFillersInside(FlattenPunctuationToSpaces(mainNorm));
            string stripped = StripLeadingSpokenFillers(mainFlat, true);
            if (stripped.Length == 0)
            {
                return false;
            }

            // 1. Direct prompt / chat dictation opener at the start of the command
            for (int i = 0; i < DirectChatDictationOpeners.Length; i++)
            {
                if (StartsWithWordBounded(stripped, DirectChatDictationOpeners[i]))
                {
                    return true;
                }
            }

            // 2. Mid-sentence chat/prompt dictation after a single-app focus/open prefix
            int earliestCueIdx = -1;
            string matchedCue = null;
            for (int i = 0; i < MidSentenceChatDictationCues.Length; i++)
            {
                string cue = MidSentenceChatDictationCues[i];
                int idx = IndexOfWordBounded(mainFlat, cue);
                if (idx >= 0 && (earliestCueIdx < 0 || idx < earliestCueIdx))
                {
                    earliestCueIdx = idx;
                    matchedCue = cue;
                }
            }

            if (earliestCueIdx < 0 || matchedCue == null)
            {
                return false;
            }

            string prefix = mainFlat.Substring(0, earliestCueIdx).Trim();
            int prefixTargets = CountDistinctWorkflowTargets(prefix);
            bool prefixIsMultiWorkflow = prefixTargets >= 2;
            if (!prefixIsMultiWorkflow && HasExplicitSequenceWorkflow(prefix))
            {
                List<string> prefHints;
                List<MissionSubgoal> prefSubgoals = DecomposeDeterministic(prefix, out prefHints);
                if (prefSubgoals.Count >= 2)
                {
                    prefixIsMultiWorkflow = true;
                }
            }

            if (prefixIsMultiWorkflow)
            {
                return false;
            }

            // Prompt-editing / dictation cues ("в промпте", "допиши к этому промпту", "диктую") with single-app prefix
            for (int i = 0; i < PromptBodyEditCues.Length; i++)
            {
                if (string.Equals(matchedCue, PromptBodyEditCues[i], StringComparison.Ordinal))
                {
                    return true;
                }
            }

            string tailFlat = mainFlat.Substring(earliestCueIdx + matchedCue.Length).Trim();
            bool hasContentIntroducer = ContainsAnyWordBounded(tailFlat, DictatedContentIntroducers);
            if (!hasContentIntroducer && !string.IsNullOrEmpty(mainText))
            {
                int normCuePos = mainNorm.IndexOf(matchedCue, StringComparison.Ordinal);
                if (normCuePos >= 0)
                {
                    int colonIdx = mainNorm.IndexOf(':', normCuePos + matchedCue.Length);
                    if (colonIdx >= 0 && colonIdx - (normCuePos + matchedCue.Length) <= 48)
                    {
                        hasContentIntroducer = true;
                    }
                }
            }

            if (hasContentIntroducer)
            {
                return true;
            }

            // Without a post-send sequential stage (e.g. "... потом дождись ответа и вставь в Telegram")
            // or a second target app/domain, a chat/prompt dictation cue operates inside a single chat.
            if (!HasExplicitSequenceWorkflow(tailFlat) || CountDistinctWorkflowTargets(mainNorm) <= 1)
            {
                return true;
            }

            return false;
        }

        private static string BuildSubgoalsNormalizedText(List<MissionSubgoal> subgoals)
        {
            if (subgoals == null || subgoals.Count == 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder(256);
            for (int i = 0; i < subgoals.Count; i++)
            {
                MissionSubgoal sub = subgoals[i];
                if (sub == null)
                {
                    continue;
                }
                string text = !string.IsNullOrWhiteSpace(sub.FullTitle) ? sub.FullTitle : (sub.Title ?? string.Empty);
                if (text.Length > 0)
                {
                    if (sb.Length > 0) sb.Append(' ');
                    sb.Append(text);
                }
                if (!string.IsNullOrWhiteSpace(sub.AppHint))
                {
                    if (sb.Length > 0) sb.Append(' ');
                    sb.Append(sub.AppHint);
                }
            }

            return NormalizeForMatch(sb.ToString());
        }

        private static int CountDistinctWorkflowTargets(string norm)
        {
            if (string.IsNullOrEmpty(norm))
            {
                return 0;
            }

            // Collapse compound browser names ("Google Chrome" / "Гугл Хром") so they count as 1 browser, not 2 apps.
            string adjusted = norm
                .Replace("google chrome", "chrome")
                .Replace("гугл хром", "хром");

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < AppHintMatchers.Length; i++)
            {
                string label = AppHintMatchers[i].Value;
                if (string.Equals(label, "Skydive", StringComparison.Ordinal))
                {
                    continue;
                }
                if (seen.Contains(label))
                {
                    continue;
                }
                if (adjusted.IndexOf(AppHintMatchers[i].Key, StringComparison.Ordinal) >= 0)
                {
                    seen.Add(label);
                }
            }

            int browserCount = 0;
            int webDomainCount = 0;
            int otherDesktopCount = 0;
            foreach (string label in seen)
            {
                if (BrowserAppLabels.Contains(label))
                {
                    browserCount++;
                }
                else if (WebDomainAppLabels.Contains(label))
                {
                    webDomainCount++;
                }
                else
                {
                    otherDesktopCount++;
                }
            }

            // Opening a single website/domain inside a single browser is a 1-target single-app task.
            if (otherDesktopCount == 0 && browserCount == 1 && webDomainCount == 1)
            {
                return 1;
            }

            return otherDesktopCount + browserCount + webDomainCount;
        }

        private static bool IsExplicitAuthConfirmPhrase(string text)
        {
            string flat = FlattenPunctuationToSpaces(NormalizeForMatch(text));
            return ContainsAnyWordBounded(flat, StrongAuthConfirmPhrases);
        }

        private static string InferAppHint(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            string norm = NormalizeForMatch(text);
            for (int i = 0; i < AppHintMatchers.Length; i++)
            {
                if (norm.IndexOf(AppHintMatchers[i].Key, StringComparison.Ordinal) >= 0)
                {
                    return AppHintMatchers[i].Value;
                }
            }

            return string.Empty;
        }

        private static int CountDistinctActionVerbs(string norm)
        {
            if (string.IsNullOrEmpty(norm))
            {
                return 0;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            int idx = 0;
            while (idx < norm.Length)
            {
                string token = ReadNextWord(norm, ref idx);
                if (token.Length == 0)
                {
                    break;
                }
                if (ActionVerbs.Contains(token))
                {
                    seen.Add(token);
                }
            }

            return seen.Count;
        }

        private static string BuildCheckpointReasonText(string reason, string replyText)
        {
            if (!string.IsNullOrWhiteSpace(reason))
            {
                return ClipSingleLine(SecurityPolicy.ScrubSecretsForLog(reason.Trim()), 400);
            }
            if (!string.IsNullOrWhiteSpace(replyText))
            {
                return ClipSingleLine(SecurityPolicy.ScrubSecretsForLog(replyText.Trim()), 400);
            }
            return "Требуется подтверждение пользователя";
        }

        private static void AddUniqueHint(List<string> list, string hint)
        {
            if (list == null || string.IsNullOrWhiteSpace(hint))
            {
                return;
            }
            if (!ContainsNormalizedHint(list, hint))
            {
                list.Add(hint);
            }
        }

        private static bool ContainsNormalizedHint(List<string> list, string candidate)
        {
            string normCandidate = NormalizeForMatch(candidate);
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(NormalizeForMatch(list[i]), normCandidate, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static string NormalizeForMatch(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(text.Length);
            bool prevSpace = true;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c))
                {
                    if (!prevSpace)
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                    continue;
                }

                char lower = char.ToLowerInvariant(c);
                if (lower == 'ё')
                {
                    lower = 'е';
                }
                sb.Append(lower);
                prevSpace = false;
            }

            int len = sb.Length;
            while (len > 0 && sb[len - 1] == ' ')
            {
                len--;
            }
            return len == sb.Length ? sb.ToString() : sb.ToString(0, len);
        }

        private static string FlattenPunctuationToSpaces(string norm)
        {
            if (string.IsNullOrEmpty(norm))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(norm.Length);
            bool prevSpace = true;
            for (int i = 0; i < norm.Length; i++)
            {
                char c = norm[i];
                if (char.IsLetterOrDigit(c) || c == '\'' || c == '-')
                {
                    sb.Append(c);
                    prevSpace = false;
                }
                else
                {
                    if (!prevSpace)
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                }
            }

            int len = sb.Length;
            while (len > 0 && sb[len - 1] == ' ')
            {
                len--;
            }
            return len == sb.Length ? sb.ToString() : sb.ToString(0, len);
        }

        private static bool ContainsAnyWordBounded(string text, string[] phrases)
        {
            if (string.IsNullOrEmpty(text) || phrases == null)
            {
                return false;
            }

            for (int i = 0; i < phrases.Length; i++)
            {
                if (ContainsWordBounded(text, phrases[i]))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsWordBounded(string text, string phrase)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(phrase))
            {
                return false;
            }

            int start = 0;
            while (start <= text.Length - phrase.Length)
            {
                int idx = text.IndexOf(phrase, start, StringComparison.Ordinal);
                if (idx < 0)
                {
                    return false;
                }

                bool leftOk = (idx == 0) || !IsWordChar(text[idx - 1]);
                int endIdx = idx + phrase.Length;
                bool rightOk = (endIdx >= text.Length) || !IsWordChar(text[endIdx]);

                if (leftOk && rightOk)
                {
                    return true;
                }

                start = idx + 1;
            }

            return false;
        }

        private static bool IsWordChar(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_';
        }

        private static string ReadNextWord(string text, ref int index)
        {
            int len = text.Length;
            while (index < len && !char.IsLetterOrDigit(text[index]))
            {
                index++;
            }

            int start = index;
            while (index < len && (char.IsLetterOrDigit(text[index]) || text[index] == '-'))
            {
                index++;
            }

            if (index <= start)
            {
                return string.Empty;
            }

            return text.Substring(start, index - start).Trim('-');
        }

        private static int CountWordsFast(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            int count = 0;
            bool inWord = false;
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsLetterOrDigit(text[i]))
                {
                    if (!inWord)
                    {
                        count++;
                        inWord = true;
                    }
                }
                else if (text[i] != '-' && text[i] != '\'')
                {
                    inWord = false;
                }
            }
            return count;
        }

        private static string CollapseWhitespacePreserveNewlines(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(text.Length);
            bool prevSpace = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\r')
                {
                    continue;
                }
                if (c == '\n')
                {
                    while (sb.Length > 0 && sb[sb.Length - 1] == ' ')
                    {
                        sb.Length--;
                    }
                    if (sb.Length > 0 && sb[sb.Length - 1] != '\n')
                    {
                        sb.Append('\n');
                    }
                    prevSpace = false;
                    continue;
                }
                if (char.IsWhiteSpace(c))
                {
                    if (!prevSpace && sb.Length > 0 && sb[sb.Length - 1] != '\n')
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                }
                else
                {
                    sb.Append(c);
                    prevSpace = false;
                }
            }

            return sb.ToString().Trim();
        }

        private static string CollapseWhitespaceSingleLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(text.Length);
            bool prevSpace = true;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c))
                {
                    if (!prevSpace)
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                }
                else
                {
                    sb.Append(c);
                    prevSpace = false;
                }
            }

            int len = sb.Length;
            while (len > 0 && sb[len - 1] == ' ')
            {
                len--;
            }
            return len == sb.Length ? sb.ToString() : sb.ToString(0, len);
        }

        private static string ClipSingleLine(string text, int maxChars)
        {
            string s = CollapseWhitespaceSingleLine(text);
            if (maxChars <= 0 || s.Length <= maxChars)
            {
                return s;
            }
            if (maxChars <= 3)
            {
                return s.Substring(0, maxChars);
            }

            int cut = maxChars - 3;
            int lastSpace = s.LastIndexOf(' ', cut);
            if (lastSpace > cut / 2)
            {
                cut = lastSpace;
            }
            while (cut > 0 && char.IsHighSurrogate(s[cut - 1]))
            {
                cut--;
            }
            return s.Substring(0, cut).TrimEnd(' ', ',', ';', ':') + "...";
        }

        private static string CapitalizeFirstLetter(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return string.Empty;
            }
            char first = s[0];
            if (!char.IsLower(first))
            {
                return s;
            }
            return char.ToUpper(first, CultureInfo.CurrentCulture) + s.Substring(1);
        }

        private static string LowercaseFirstLetter(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return string.Empty;
            }
            // Keep acronyms like "API" or "VPN" uppercase
            if (s.Length >= 2 && char.IsUpper(s[0]) && char.IsUpper(s[1]))
            {
                return s;
            }
            return char.ToLower(s[0], CultureInfo.CurrentCulture) + s.Substring(1);
        }

        private static ulong GetNowTickMs()
        {
            return NativeMethods.GetTickCount64();
        }
    }
}
