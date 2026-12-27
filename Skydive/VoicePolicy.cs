using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DeskDiveTray
{
    internal static class VoicePolicy
    {
        // Ordered longest-first so multi-word variants match before shorter prefixes.
        // Note: "слушай" is intentionally REMOVED to prevent false wakeups in speech.
        public static readonly string[] WakeWords = new string[]
        {
            "скай драйв",
            "скай дайв",
            "скай дайф",
            "ассистент",
            "скайдрайв",
            "опен скай",
            "скай даф",
            "скайдайв",
            "скайдайф",
            "скайлайф",
            "опенскай",
            "sky dive",
            "скайдаф",
            "skydive",
            "скайдай",
            "opensky"
        };

        public static readonly string[] ExactStopPhrases = new string[]
        {
            "стоп",
            "стой",
            "отмена",
            "отмени",
            "отменить",
            "хватит",
            "достаточно",
            "остановись",
            "останови",
            "прекрати",
            "подожди",
            "отбой",
            "стоп стоп",
            "стой стой",
            "все стоп",
            "всё стоп",
            "все хватит",
            "всё хватит",
            "стоп все",
            "стоп всё",
            "стой все",
            "стой всё",
            "отмена все",
            "отмена всё",
            "стоп работа",
            "стоп задача",
            "стой подожди",
            "стоп подожди",
            "stop",
            "cancel",
            "abort"
        };

        // Narrow 2-3 word stop whitelist — NEVER bare "стоп " or "стой " (avoids "стоп кран в поезде")!
        public static readonly string[] ShortStopPrefixes = new string[]
        {
            "стоп скайдайв",
            "стой скайдайв",
            "стоп ассистент",
            "стой ассистент",
            "стоп пожалуйста",
            "стой пожалуйста",
            "отмена пожалуйста",
            "отмени пожалуйста",
            "хватит пожалуйста",
            "остановись пожалуйста",
            "останови задачу",
            "отмени задачу",
            "прекрати это",
            "останови это",
            "стоп хватит",
            "стой хватит",
            "стоп отмена",
            "стой отмена",
            "stop please",
            "cancel please",
            "stop skydive"
        };

        private static readonly HashSet<string> NormalizedExactStopSet = BuildNormalizedSet(ExactStopPhrases);
        private static readonly HashSet<string> NormalizedShortStopSet = BuildNormalizedSet(ShortStopPrefixes);

        // Leading single stop-words that may precede a replacement command ("стоп, открой Оперу")
        private static readonly string[] LeadingStopSplitWords = new string[]
        {
            "остановись",
            "останови",
            "прекрати",
            "подожди",
            "отмена",
            "отмени",
            "хватит",
            "отбой",
            "cancel",
            "стоп",
            "стой",
            "stop"
        };

        // Word-start-bounded profanity regex (prevents Scantorp bugs: "застрахуй", "оскорблять", "употреблять", "колебать", "хлебать")
        private static readonly Regex ProfanityWordRegex = new Regex(
            @"(?<![а-яёa-z])(?:долбо[её]б|долба[её]б|нахуй|похуй|хуй|хуя|ху[её]|хуи|бляд|блять|бля(?![а-яё])|пизд|распизд|ебан|[её]бан|ебат|[её]бат|ебал|[её]бал|ебуч|[её]бну|заеб|вы[её]б|у[её]б|отъеб|съеб|доеб|оху[еи]|аху[еи]|сука|суки|сучк|пидор|пидар|мудак|мудил|дебил|хрена|херн)",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Prompt-echo fragments and bare timestamp hallucinations (v7 L574 / L583 / Whisper subtitle drift)
        private static readonly string[] PromptEchoMarkers = new string[]
        {
            "строгий голосовой фильтр",
            "фильтр намерений",
            "расшифровщик (asr)",
            "ассистента windows",
            "валидным json",
            "ignore|stop|cmd",
            "расшифруй аудио и классифицируй",
            "классифицируй намерение в json",
            "редактор субтитров",
            "субтитры создавал",
            "субтитры делал"
        };

        private static readonly Regex TimestampOnlyHallucinationRegex = new Regex(
            @"^[\[\(\s]*\d{1,2}:\d{2}(?::\d{2})?(?:\.\d{1,3})?(?:\s*[-\u2013\u2014]\s*\d{1,2}:\d{2}(?::\d{2})?(?:\.\d{1,3})?)?[\]\)\s.,!?]*$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        // Conservative local ASR (tiny Whisper) phonetic fixups
        private static readonly Regex PhoneticPoGromcheRegex = new Regex(
            @"(?<![а-яёa-z])по\s+громче(?![а-яёa-z])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex PhoneticPoTisheRegex = new Regex(
            @"(?<![а-яёa-z])по\s+тише(?![а-яёa-z])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex PhoneticOtkroiRegex = new Regex(
            @"(?<![а-яёa-z])открои(?![а-яёa-z])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex PhoneticZakroiRegex = new Regex(
            @"(?<![а-яёa-z])закрои(?![а-яёa-z])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex PhoneticTelegrammRegex = new Regex(
            @"(?<![а-яёa-z])телеграмм(?![а-яёa-z])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex PhoneticSkaidaivRegex = new Regex(
            @"(?<![а-яёa-z])скаидайв(?![а-яёa-z])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex MultiSpaceRegex = new Regex(
            @"\s{2,}",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        // v9 Noisy-room Russian ASR phonetic & ambient-tag normalization
        private static readonly Regex ExplicitAmbientTagRegex = new Regex(
            @"[\[\(\*]\s*(?:музыка|шум|фоновый\s+шум|тишина|аплодисменты|смех|кашель|вздох|неразборчиво|щелчок|стук|дыхание|гул|хрип|помехи|без\s+звука|music|noise|background\s+noise|silence|applause|laughter|cough|sigh|inaudible|static|blank_audio|unintelligible)\s*[\]\)\*]|♪[^♪]*♪",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex AnyBracketedTagRegex = new Regex(
            @"\[[^\]]*\]|\([^\)]*\)|\*[^\*]*\*|♪[^♪]*♪",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex NoisySolanaGenRegex = new Regex(
            @"(?<![а-яёa-z])(?:заланы|саланы|солан|салан|(?:за|са|со)\s+ланы)(?![а-яёa-z])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex NoisySolanaNomRegex = new Regex(
            @"(?<![а-яёa-z])(?:салана|залана)(?![а-яёa-z])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex NoisySolanaInsRegex = new Regex(
            @"(?<![а-яёa-z])(?:саланой|заланой)(?![а-яёa-z])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex NoisySolanaAccRegex = new Regex(
            @"(?<![а-яёa-z])(?:салану|залану)(?![а-яёa-z])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ShortNumericDialogReplyRegex = new Regex(
            @"^[+\-]?(?:[$€₽]\s*)?\d{1,6}(?:[.,]\d{1,4})?(?:\s*[%$€₽])?$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex NoisySkydiveRegex = new Regex(
            @"(?<![а-яёa-z])(?:скай[\s\-]+дайв|скай[\s\-]+драйв|скай[\s\-]+дайф|скай[\s\-]+даф|скайдрайв|скайдаф|скайдайф|скаидайв|скайлайф|скайдай)(?![а-яёa-z])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex NoisyOperaAccRegex = new Regex(
            @"(?<![а-яёa-z])(?:еперу|ёперу|опиру|оперуу)(?![а-яёa-z])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ElongatedFillerRegex = new Regex(
            @"^(?:а+|э+|м+|о+|у+|и+|ы+|хм+|гм+|эм+|пф+|ш+|тс+|кхм+|угу+|uh+|um+|hm+|ah+|eh+|oh+)$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly HashSet<string> StandaloneFillerSet = BuildNormalizedSet(new string[]
        {
            "а", "аа", "ааа",
            "э", "ээ", "эээ", "эм", "эмм",
            "м", "мм", "ммм", "мгу",
            "хм", "хмм", "хммм", "гм", "гмм",
            "угу", "кхм", "кхе", "пф", "пфф",
            "тсс", "шш", "шшш",
            "оо", "ооо", "уу", "ууу", "ыы", "ыыы", "ии", "иии",
            "ой", "ай", "эх", "ох", "ах", "ух", "фу", "тьфу", "апчхи",
            "ха", "хаха", "ахах", "ахаха", "хех", "хихи",
            "uh", "uhh", "um", "umm", "hm", "hmm", "mhm", "ah", "eh", "oh", "shh", "tsk"
        });

        // Direct Russian imperative verbs & desktop actions for SmartHandsFree standby gating
        private static readonly string[] DirectAssistantVerbStems = new string[]
        {
            "пролистай",
            "полистай",
            "промотай",
            "мотай",
            "вернись",
            "верни",
            "повтори",
            "зайди",
            "зайти",
            "отправь",
            "позвони",
            "набери",
            "сохрани",
            "выдели",
            "выбери",
            "очисти",
            "загрузи",
            "скачай",
            "увеличь",
            "уменьши",
            "приблизь",
            "отдали",
            "перемести",
            "перетащи",
            "отмотай",
            "перемотай",
            "добавь",
            "продолжи",
            "продолжай",
            "возобнови",
            "выполни",
            "посмотри",
            "глянь",
            "узнай",
            "вычисли",
            "конвертируй",
            "помоги",
            "ответь",
            "подсвети",
            "перескажи",
            "обведи",
            "резюмируй",
            "перезапусти",
            "сфотографируй",
            "разблокируй",
            "заблокируй",
            "выруби",
            "вруби",
            "погромче",
            "потише",
            "тише",
            "громче",
            "пауза",
            "паузу",
            "без звука",
            "следующий трек",
            "предыдущий трек"
        };

        private static readonly string[] DirectAssistantPhrases = new string[]
        {
            "можешь ",
            "сможешь ",
            "ты слышишь",
            "слышишь меня",
            "ты здесь",
            "ты тут",
            "что на экране",
            "что сейчас на экране",
            "что открыто",
            "который час",
            "сколько времени",
            "какое время",
            "какая погода",
            "какая сейчас погода",
            "какая сегодня погода",
            "какой курс",
            "какой сейчас курс",
            "сколько стоит",
            "сколько будет",
            "что такое",
            "кто такой",
            "кто такая",
            "как сделать",
            "как открыть",
            "как закрыть",
            "как включить",
            "как выключить",
            "как настроить",
            "как работает",
            "как перевести",
            "как называется",
            "алло",
            "прием"
        };

        private static readonly string[] DirectQuestionStarters = new string[]
        {
            "сколько ",
            "какой ",
            "какая ",
            "какое ",
            "какие ",
            "как ",
            "что ",
            "где ",
            "когда ",
            "почему ",
            "зачем ",
            "кто ",
            "который "
        };

        private static readonly string[] DirectQuestionTopicStems = new string[]
        {
            "курс",
            "погод",
            "время",
            "времени",
            "час",
            "доллар",
            "евро",
            "рубл",
            "солан",
            "solana",
            "биткоин",
            "bitcoin",
            "экран",
            "окн",
            "вкладк",
            "файл",
            "папк",
            "сайт",
            "браузер",
            "опер",
            "хром",
            "телеграм",
            "телегу",
            "спотифай",
            "spotify",
            "музык",
            "трек",
            "компьютер",
            "систем",
            "интернет",
            "памят",
            "процессор",
            "батаре",
            "громкост",
            "яркост"
        };

        private static readonly string[] ShortDirectTargetStems = new string[]
        {
            "курс",
            "погод",
            "время",
            "времени",
            "громкост",
            "яркост",
            "скриншот",
            "рабочий стол",
            "оперу",
            "опере",
            "опера",
            "телеграм",
            "телегу",
            "телеге",
            "спотифай",
            "spotify",
            "хром",
            "chrome",
            "браузер",
            "вкладку",
            "вкладки",
            "калькулятор",
            "блокнот",
            "проводник",
            "антигравити",
            "antigravity",
            "ютуб",
            "youtube",
            "дискорд",
            "discord",
            "яндекс",
            "гугл",
            "google",
            "ватсап",
            "whatsapp",
            "терминал",
            "диспетчер",
            "таймер",
            "будильник",
            "дальше",
            "назад",
            "вперед",
            "вверх",
            "вниз",
            "поиск"
        };

        // Explicit action verb stems that override profanity-venting (e.g. frustrated commands like "какой блядь скриншот, открой...")
        private static readonly string[] ExplicitActionVerbStems = new string[]
        {
            "открой",
            "открыть",
            "закрой",
            "закрыть",
            "разверни",
            "развернуть",
            "раскрой",
            "раскрыть",
            "сверни",
            "свернуть",
            "восстанови",
            "найди",
            "найти",
            "поищи",
            "загугли",
            "переключи",
            "переключить",
            "включи",
            "включить",
            "выключи",
            "выключить",
            "отключи",
            "поставь",
            "поставить",
            "установи",
            "сделай",
            "нажми",
            "кликни",
            "напиши",
            "напечатай",
            "введи",
            "покажи",
            "посчитай",
            "убери",
            "удали",
            "создай",
            "прочитай",
            "скопируй",
            "вставь",
            "перейди",
            "обнови",
            "перезагрузи",
            "листай",
            "прокрути",
            "запусти",
            "запустить",
            "выведи",
            "проверь",
            "скажи",
            "подскажи",
            "расскажи",
            "объясни",
            "переведи",
            "прибавь",
            "убавь",
            "сделай погромче",
            "сделай потише",
            "open ",
            "close ",
            "click ",
            "scroll ",
            "type ",
            "launch ",
            "start ",
            "search ",
            "find "
        };

        // Extended actionable query / informational stems (for IsActionableCommand, split-command & barge-in refinement checks)
        private static readonly string[] ExtendedActionableStems = new string[]
        {
            "курс",
            "погод",
            "время",
            "времени",
            "сколько",
            "скажи",
            "объясни",
            "потише",
            "погромче",
            "тише",
            "громче",
            "громкость",
            "без звука",
            "пауза",
            "дальше",
            "назад",
            "вперед",
            "вперёд",
            "скриншот",
            "рабочий стол",
            "weather",
            "volume",
            "mute"
        };

        // v10 Pure task cancellation phrases (cancel/abort without steering or pause)
        private static readonly string[] PureCancellationPhrases = new string[]
        {
            "стоп",
            "стой",
            "отмена",
            "отмени",
            "отменить",
            "отменяй",
            "хватит",
            "достаточно",
            "остановись",
            "останови",
            "прекрати",
            "отбой",
            "сброс",
            "сбрось",
            "не надо",
            "стоп стоп",
            "стой стой",
            "все стоп",
            "всё стоп",
            "все хватит",
            "всё хватит",
            "стоп все",
            "стоп всё",
            "стой все",
            "стой всё",
            "отмена все",
            "отмена всё",
            "стоп работа",
            "стоп задача",
            "стоп скайдайв",
            "стой скайдайв",
            "стоп ассистент",
            "стой ассистент",
            "стоп пожалуйста",
            "стой пожалуйста",
            "отмена пожалуйста",
            "отмени пожалуйста",
            "хватит пожалуйста",
            "остановись пожалуйста",
            "останови задачу",
            "отмени задачу",
            "прекрати это",
            "останови это",
            "стоп хватит",
            "стой хватит",
            "стоп отмена",
            "стой отмена",
            "stop",
            "cancel",
            "abort",
            "stop please",
            "cancel please",
            "stop skydive"
        };

        private static readonly HashSet<string> NormalizedPureCancelSet = BuildNormalizedSet(PureCancellationPhrases);

        // Unrelated new-task stems that should NOT be misclassified as live scroll controls
        private static readonly string[] ScrollControlNonScrollTopicStems = new string[]
        {
            "открой",
            "открыть",
            "закрой",
            "закрыть",
            "запусти",
            "запустить",
            "найди",
            "найти",
            "поищи",
            "загугли",
            "скачай",
            "напиши",
            "напечатай",
            "позвони",
            "выдели",
            "подсвети",
            "обведи",
            "перескажи",
            "резюмируй",
            "курс",
            "погод",
            "биткоин",
            "доллар",
            "евро",
            "солан",
            "solana",
            "bitcoin"
        };

        private static readonly string[] ScrollSlowerPhrases = new string[]
        {
            "не так быстро",
            "слишком быстро",
            "еще медленнее",
            "еще медленней",
            "чуть медленнее",
            "чуть медленней",
            "немного медленнее",
            "помедленнее",
            "помедленней",
            "медленнее",
            "медленней",
            "сбавь скорость",
            "снизь скорость",
            "уменьши скорость",
            "тише листай",
            "потише листай",
            "slower",
            "slow down"
        };

        private static readonly string[] ScrollFasterPhrases = new string[]
        {
            "не так медленно",
            "слишком медленно",
            "еще быстрее",
            "еще быстрей",
            "чуть быстрее",
            "чуть быстрей",
            "немного быстрее",
            "побыстрее",
            "побыстрей",
            "быстрее",
            "быстрей",
            "ускорься",
            "ускорь",
            "прибавь скорость",
            "увеличь скорость",
            "faster",
            "speed up"
        };

        private static readonly string[] ScrollResumeExplicitPhrases = new string[]
        {
            "сними с паузы",
            "убери паузу",
            "с паузы",
            "продолжай",
            "продолжи",
            "продолжить",
            "возобнови",
            "поехали дальше",
            "давай дальше",
            "листай дальше",
            "крути дальше",
            "мотай дальше",
            "дальше",
            "поехали",
            "resume",
            "continue",
            "go on"
        };

        private static readonly string[] ScrollPausePhrases = new string[]
        {
            "на паузу",
            "пауза",
            "паузу",
            "приостановись",
            "приостанови",
            "притормозись",
            "притормози",
            "подожди",
            "погоди",
            "секундочку",
            "секунду",
            "замри",
            "pause",
            "hold on"
        };

        private static readonly string[] ScrollReverseUpPhrases = new string[]
        {
            "обратно вверх",
            "обратно наверх",
            "вернись вверх",
            "вернись выше",
            "в обратную сторону",
            "чуть выше",
            "повыше",
            "выше",
            "наверх",
            "вверх",
            "чуть назад",
            "scroll up",
            "go up",
            "reverse up"
        };

        private static readonly string[] ScrollReverseDownPhrases = new string[]
        {
            "обратно вниз",
            "дальше вниз",
            "листай вниз",
            "прокрути вниз",
            "чуть ниже",
            "пониже",
            "ниже",
            "вниз",
            "scroll down",
            "go down",
            "reverse down"
        };

        private static readonly string[] ScrollStopPhrases = new string[]
        {
            "хватит листать",
            "перестань листать",
            "не листай",
            "останови прокрутку",
            "останови скролл",
            "хватит крутить",
            "не крути",
            "стоп",
            "стой",
            "хватит",
            "достаточно",
            "остановись",
            "останови",
            "прекрати",
            "отмена",
            "отмени",
            "отбой",
            "stop",
            "cancel",
            "abort"
        };

        // v11/v12 Spoken credential / secret hint phrases & stems (never log spoken passwords/PINs/CVV;
        // strictly word-start / standalone bounded so normal words like "параллельный", "турбо-рой", "промпт" never trigger)
        private static readonly string[] SpokenCredentialStems = new string[]
        {
            "парол",
            "password",
            "passcode"
        };

        private static readonly string[] SpokenCredentialPhrases = new string[]
        {
            "пин-код",
            "пин код",
            "пинкод",
            "pin-code",
            "pin code",
            "cvv",
            "cvc",
            "кодовое слово",
            "кодового слова",
            "кодовым словом",
            "кодовому слову",
            "секретный код",
            "секретного кода",
            "секретным кодом",
            "секретному коду",
            "секретное слово",
            "секретного слова"
        };

        // v12 Semantic incomplete Russian/EN clause endings (dangling connectors, prepositions, relative pronouns)
        private static readonly HashSet<string> IncompleteTrailingSingleTokens = BuildNormalizedSet(new string[]
        {
            // Russian conjunctions & subordinating connectors
            "и",
            "а",
            "но",
            "или",
            "либо",
            "что",
            "чтобы",
            "чтоб",
            "если",
            "потому",
            "поэтому",
            "зато",
            "хотя",
            "будто",
            "например",
            // Russian relative pronouns
            "который",
            "которая",
            "которое",
            "которые",
            "которого",
            "которой",
            "которому",
            "которую",
            "которым",
            "которых",
            "которыми",
            // Russian prepositions
            "на",
            "в",
            "во",
            "к",
            "ко",
            "с",
            "со",
            "по",
            "про",
            "для",
            "о",
            "об",
            "обо",
            "от",
            "до",
            "из",
            "у",
            "при",
            "без",
            "под",
            "над",
            "перед",
            "между",
            "через",
            "вместо",
            "кроме",
            "ради",
            "среди",
            "возле",
            "около",
            // English dangling connectors & prepositions
            "and",
            "or",
            "but",
            "because",
            "with",
            "about",
            "from",
            "into",
            "which",
            "for",
            "to",
            "whether"
        });

        private static readonly string[] IncompleteTrailingMultiWordPhrases = new string[]
        {
            "потому что",
            "то есть",
            "о том",
            "о том что",
            "о том чтобы",
            "сделал ли он",
            "сделала ли она",
            "сделали ли они",
            "сделал ли",
            "сделала ли",
            "сделали ли",
            "research на",
            "ресерч на",
            "то есть агент",
            "то есть агенты",
            "то есть он",
            "то есть она",
            "то есть они",
            "то есть ты",
            "то есть мы",
            "то есть это",
            "так как",
            "так что",
            "для того чтобы",
            "для того чтоб",
            "для того",
            "из за",
            "из за того",
            "из за того что",
            "при том что",
            "несмотря на",
            "несмотря на то что",
            "а именно",
            "как будто",
            "как только",
            "прежде чем",
            "после того как",
            "перед тем как",
            "вместо того чтобы",
            "чтобы он",
            "чтобы она",
            "чтобы они",
            "чтобы ты",
            "чтобы мы",
            "чтобы я",
            "если он",
            "если она",
            "если они",
            "если ты",
            "если мы",
            "если я",
            "если это"
        };

        // Tokens in IncompleteTrailingSingleTokens that validly end a complete question when punctuated with '?'
        private static readonly HashSet<string> CompleteQuestionTrailingTokens = BuildNormalizedSet(new string[]
        {
            "что",
            "а",
            "который",
            "которая",
            "которое",
            "которые",
            "которого",
            "которой",
            "которому",
            "которую",
            "которым",
            "которых",
            "которыми",
            "for",
            "to",
            "about",
            "with",
            "from",
            "which"
        });

        private static readonly HashSet<string> CrispCompleteStandaloneCommands = BuildNormalizedSet(new string[]
        {
            "стоп",
            "стой",
            "пауза",
            "паузу",
            "отправляй",
            "отправь",
            "отмена",
            "отмени",
            "хватит",
            "да",
            "нет",
            "ок",
            "окей",
            "ладно",
            "хорошо",
            "готово",
            "дальше",
            "назад",
            "вверх",
            "вниз",
            "выше",
            "ниже",
            "медленнее",
            "быстрее",
            "продолжай",
            "продолжи",
            "stop",
            "pause",
            "send",
            "cancel",
            "yes",
            "no",
            "ok",
            "okay"
        });

        // v12 Explicit dictation-hold phrases (keep dictating, do NOT press Enter/Send yet)
        private static readonly string[] DictationHoldPhrases = new string[]
        {
            "сейчас я тебе диктую",
            "сейчас тебе диктую",
            "я тебе диктую",
            "тебе диктую",
            "я диктую",
            "я еще диктую",
            "сейчас диктую",
            "диктую тебе",
            "не отправляй",
            "пока не отправляй",
            "не отправляй пока",
            "не отправлять",
            "пока не отправлять",
            "не надо отправлять",
            "не спеши отправлять",
            "без отправки",
            "не отсылай",
            "пока не отсылай",
            "не отсылать",
            "как только скажу отправляй",
            "как только скажу отправь",
            "когда скажу отправляй",
            "когда скажу отправь",
            "как скажу отправляй",
            "как скажу отправь",
            "не нажимай enter",
            "не нажимай на enter",
            "не нажимай энтер",
            "не нажимай на энтер",
            "не жми enter",
            "не жми энтер",
            "без enter",
            "без энтера",
            "додиктую",
            "еще не додиктовал",
            "еще не додиктовала",
            "я не додиктовал",
            "я не додиктовала",
            "не додиктовал",
            "не додиктовала",
            "дай додиктовать",
            "я еще не закончил",
            "я еще не закончила",
            "еще не закончил диктовать",
            "еще не закончила диктовать",
            "не закончил диктовать",
            "не закончила диктовать",
            "don t send",
            "do not send",
            "dont send",
            "don t press enter",
            "do not press enter"
        };

        // v11 Casual off-topic room conversation / anecdote markers (filtered during active task barge-in)
        private static readonly string[] RoomSideChatterPhrases = new string[]
        {
            "вчера вечером",
            "сходили в магазин",
            "ходили в магазин",
            "купили хлеба",
            "привет как дела",
            "как дела у тебя",
            "у тебя на работе",
            "на работе",
            "пошли гулять",
            "будешь чай",
            "будешь кофе",
            "мама звонила",
            "папа звонил",
            "мы сходили",
            "мы ходили",
            "мы купили",
            "мы ездили",
            "мы погуляли",
            "мы поели",
            "в магазине",
            "ну да вчера"
        };

        private static readonly string[] TaskRelevantSteeringCueStems = new string[]
        {
            "кноп",
            "экран",
            "профил",
            "вкладк",
            "окн",
            "приложен",
            "ярлык",
            "чат",
            "сайт",
            "браузер",
            "почт",
            "аккаунт",
            "способ",
            "мыш",
            "курсор",
            "трек",
            "сюда",
            "туда",
            "левее",
            "правее",
            "выше",
            "ниже",
            "круж",
            "клон",
            "гостев",
            "основн",
            "нажм",
            "клик",
            "включ",
            "выключ",
            "откр",
            "закр",
            "сверн",
            "введ",
            "попробуй",
            "давай",
            "пожалуйста",
            "имею в виду",
            "ты не ",
            "ты его",
            "ты куда"
        };

        // Unconditional mid-task steering phrases & stems (clear UI/task corrections even in multi-clause utterances)
        private static readonly string[] MidTaskSteeringStrongPhrases = new string[]
        {
            "не этот",
            "не эта",
            "не это",
            "не тот",
            "не та",
            "не ту",
            "не те",
            "не туда",
            "не сюда",
            "не туда нажал",
            "не то нажал",
            "не то открыл",
            "ты не понял",
            "ты не поняла",
            "не понял",
            "не поняла",
            "не клон",
            "не копию",
            "основное приложение",
            "основной профиль",
            "основное окно",
            "в кружок",
            "кружком",
            "обведи кружком",
            "другой профиль",
            "другом профиле",
            "в этом профиле",
            "этом профиле",
            "не гостевой",
            "гостевой профиль",
            "другой способ",
            "другим способом",
            "нажать да",
            "нажми да",
            "нажми на",
            "кликни на",
            "вот сюда",
            "наведись",
            "наведи мышкой",
            "не включил",
            "не новую вкладку",
            "на рабочем столе",
            "сверни все",
            "не этот чат",
            "не тот чат",
            "другой чат",
            "активный чат",
            "рабочий чат",
            "этот чат",
            "открой другой",
            "открой другую",
            "открой тот",
            "открой этот",
            "кликни на другой",
            "нажми на другой",
            "тот который",
            "та которая",
            "то которое",
            "который в работе",
            "которая в работе",
            "в работе",
            "в облачке",
            "в облако",
            "облачко",
            "облачке",
            "облачком",
            "покажи на экране",
            "комментарий на экране",
            "убери выделение",
            "убери облачко",
            "убери подсветку",
            "очисти экран",
            "до самого низа",
            "до самого верха",
            "до конца",
            "до верха",
            "до низа",
            "сверху вниз",
            "снизу вверх",
            "еще медленнее",
            "еще быстрее",
            "чуть выше",
            "чуть ниже",
            "чуть правее",
            "чуть левее",
            "чуть назад",
            "чуть вперед",
            "не так быстро",
            "не так медленно",
            "слишком быстро",
            "слишком медленно",
            "о чем там",
            "что там написано",
            "промахнулся",
            "мимо"
        };

        private static readonly string[] MidTaskSteeringStrongStems = new string[]
        {
            "медленне",
            "медленней",
            "помедлен",
            "быстрее",
            "быстрей",
            "побыстр",
            "плавнее",
            "поплавн",
            "выдели",
            "выделить",
            "подсвети",
            "подсветить",
            "обведи",
            "пометь",
            "подпиши",
            "перескаж",
            "резюмир",
            "покороче",
            "поподробн",
            "приостанов",
            "возобнов",
            "отмотай",
            "промотай",
            "пролистай",
            "полистай",
            "прокрути",
            "вернись"
        };

        // Concise spatial / ordinal / correction cues (valid when concise <= 8 words OR paired with a UI/task anchor)
        private static readonly string[] MidTaskSteeringShortPhrases = new string[]
        {
            "не там",
            "не здесь",
            "не так",
            "не то",
            "не оно",
            "не он",
            "не она",
            "ошибся",
            "неправильно",
            "неверно",
            "другой",
            "другую",
            "другое",
            "другие",
            "другого",
            "соседний",
            "соседнюю",
            "следующий",
            "следующую",
            "предыдущий",
            "предыдущую",
            "верхний",
            "верхнюю",
            "верхнее",
            "нижний",
            "нижнюю",
            "нижнее",
            "левый",
            "левую",
            "правый",
            "правую",
            "средний",
            "центральный",
            "последний",
            "последнюю",
            "первый",
            "первую",
            "второй",
            "вторую",
            "третий",
            "третью",
            "четвертый",
            "пятый",
            "выше",
            "повыше",
            "ниже",
            "пониже",
            "правее",
            "поправее",
            "левее",
            "полевее",
            "вверх",
            "наверх",
            "вниз",
            "влево",
            "вправо",
            "налево",
            "направо",
            "обратно",
            "назад",
            "вперед",
            "дальше",
            "подожди",
            "погоди",
            "притормози",
            "притормозись",
            "пауза",
            "паузу",
            "продолжай",
            "продолжи",
            "верни",
            "кратко",
            "подробнее",
            "резюме",
            "итог",
            "суть",
            "прочитай",
            "прочти",
            "объясни",
            "поясни",
            "разбери"
        };

        private static readonly string[] MidTaskSteeringAnchorStems = new string[]
        {
            "чат",
            "окн",
            "вкладк",
            "кнопк",
            "строк",
            "пункт",
            "элемент",
            "спис",
            "экран",
            "страниц",
            "лист",
            "крут",
            "скрол",
            "клик",
            "нажм",
            "откр",
            "закр",
            "выдел",
            "подсвет",
            "облач",
            "перескаж",
            "прочит",
            "скаж",
            "объясн",
            "поясн",
            "резюм",
            "чуть",
            "немног",
            "еще",
            "давай",
            "сюда",
            "туда",
            "в работе",
            "активн",
            "курсор",
            "мыш",
            "профил",
            "ярлык",
            "приложен",
            "способ",
            "круж",
            "клон",
            "трек",
            "гостев",
            "рабоч",
            "стол",
            "включ",
            "почт",
            "аккаунт"
        };

        public static bool ContainsSpokenCredentialHint(string transcript)
        {
            if (string.IsNullOrWhiteSpace(transcript)) return false;

            string lower = transcript.ToLowerInvariant()
                .Replace('ё', 'е')
                .Replace('\u2010', '-')
                .Replace('\u2011', '-')
                .Replace('\u2012', '-')
                .Replace('\u2013', '-')
                .Replace('\u2014', '-');

            for (int i = 0; i < SpokenCredentialStems.Length; i++)
            {
                if (ContainsStemAtWordStart(lower, SpokenCredentialStems[i]))
                {
                    return true;
                }
            }

            if (ContainsAnyStandalonePhrase(lower, SpokenCredentialPhrases))
            {
                return true;
            }

            return false;
        }

        public static bool IsIncompleteRussianClause(string transcript)
        {
            if (string.IsNullOrWhiteSpace(transcript)) return false;

            string trimmed = transcript.Trim();
            if (trimmed.Length == 0) return false;

            string withoutTags = AnyBracketedTagRegex.Replace(trimmed, " ").Trim();
            if (withoutTags.Length == 0) return false;

            // Crisp standalone stop/cancel commands MUST never be held as incomplete
            if (IsStopCommand(withoutTags) || IsPureCancellationNotSteering(withoutTags))
            {
                return false;
            }

            string trimmedForPunct = withoutTags.TrimEnd(' ', '"', '\'', '«', '»', '`', ')', ']');
            if (trimmedForPunct.Length == 0) return false;

            bool endsWithEllipsis =
                trimmedForPunct.EndsWith("...", StringComparison.Ordinal) ||
                trimmedForPunct.EndsWith("\u2026", StringComparison.Ordinal);
            bool endsWithQuestion =
                trimmedForPunct.EndsWith("?", StringComparison.Ordinal) ||
                trimmedForPunct.EndsWith("?!", StringComparison.Ordinal) ||
                trimmedForPunct.EndsWith("!?", StringComparison.Ordinal);

            string norm = NormalizePhrase(withoutTags);
            if (norm.Length == 0) return false;

            string commandNorm = norm;
            string wakeStripped;
            if (TryStripWakeWord(withoutTags, out wakeStripped) && wakeStripped.Length > 0)
            {
                string strippedNorm = NormalizePhrase(wakeStripped);
                if (strippedNorm.Length > 0)
                {
                    commandNorm = strippedNorm;
                }
            }

            if (CrispCompleteStandaloneCommands.Contains(norm) ||
                CrispCompleteStandaloneCommands.Contains(commandNorm))
            {
                return false;
            }

            if (endsWithEllipsis)
            {
                return CountSpeechLetters(withoutTags) >= 2;
            }

            for (int i = 0; i < IncompleteTrailingMultiWordPhrases.Length; i++)
            {
                string phrase = IncompleteTrailingMultiWordPhrases[i];
                if (endsWithQuestion &&
                    (phrase.StartsWith("то есть", StringComparison.Ordinal) ||
                     phrase.IndexOf(" ли ", StringComparison.Ordinal) >= 0))
                {
                    continue;
                }
                if (EndsWithNormalizedPhrase(norm, phrase))
                {
                    return true;
                }
            }

            int lastSpace = norm.LastIndexOf(' ');
            string lastWord = (lastSpace >= 0) ? norm.Substring(lastSpace + 1) : norm;
            if (lastWord.Length == 0) return false;

            if (endsWithQuestion)
            {
                if (lastSpace < 0 || CompleteQuestionTrailingTokens.Contains(lastWord))
                {
                    return false;
                }
            }

            return IncompleteTrailingSingleTokens.Contains(lastWord);
        }

        public static bool IsDictationHoldCommand(string transcript)
        {
            if (string.IsNullOrWhiteSpace(transcript)) return false;

            string norm = NormalizePhrase(transcript);
            if (norm.Length == 0) return false;

            return ContainsAnyStandalonePhrase(norm, DictationHoldPhrases);
        }

        private static bool EndsWithNormalizedPhrase(string norm, string phrase)
        {
            if (norm.Length < phrase.Length) return false;
            if (!norm.EndsWith(phrase, StringComparison.Ordinal)) return false;
            return norm.Length == phrase.Length || norm[norm.Length - phrase.Length - 1] == ' ';
        }

        internal static bool IsLikelyRoomSideChatter(string transcript)
        {
            if (string.IsNullOrWhiteSpace(transcript)) return false;

            if (LooksLikeMidTaskSteering(transcript) ||
                LooksLikeDirectAssistantUtterance(transcript) ||
                IsActionableCommand(transcript))
            {
                return false;
            }

            string lower = transcript.ToLowerInvariant().Replace('ё', 'е');
            for (int i = 0; i < TaskRelevantSteeringCueStems.Length; i++)
            {
                if (ContainsStemAtWordStart(lower, TaskRelevantSteeringCueStems[i]))
                {
                    return false;
                }
            }

            string norm = NormalizePhrase(lower);
            for (int i = 0; i < RoomSideChatterPhrases.Length; i++)
            {
                if (FindStandalonePhrase(norm, RoomSideChatterPhrases[i]) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        public static bool IsStopCommand(string rawText)
        {
            if (string.IsNullOrWhiteSpace(rawText)) return false;

            string norm = NormalizePhrase(rawText);
            if (norm.Length == 0) return false;

            if (NormalizedExactStopSet.Contains(norm) || NormalizedShortStopSet.Contains(norm))
            {
                return true;
            }

            // Also recognize "<wake word> <stop phrase>" (e.g. "скайдайв стоп")
            string stripped;
            if (TryStripWakeWord(rawText, out stripped) && stripped.Length > 0)
            {
                string strippedNorm = NormalizePhrase(stripped);
                if (NormalizedExactStopSet.Contains(strippedNorm) || NormalizedShortStopSet.Contains(strippedNorm))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool TrySplitStopAndCommand(string rawText, out string trailingCommand)
        {
            trailingCommand = string.Empty;
            if (string.IsNullOrWhiteSpace(rawText)) return false;

            string working = CleanTranscript(rawText);
            string wakeStripped;
            if (TryStripWakeWord(working, out wakeStripped) && wakeStripped.Length > 0)
            {
                // Only unwrap leading wake word when the phrase actually starts with it
                string lowW = working.ToLowerInvariant();
                if (StartsWithAnyWakeWord(lowW))
                {
                    working = wakeStripped;
                }
            }

            string lower = working.ToLowerInvariant();
            for (int i = 0; i < LeadingStopSplitWords.Length; i++)
            {
                string stopWord = LeadingStopSplitWords[i];
                if (!lower.StartsWith(stopWord, StringComparison.Ordinal)) continue;
                if (working.Length <= stopWord.Length) continue;

                char sep = working[stopWord.Length];
                if (char.IsLetterOrDigit(sep)) continue;

                bool hasExplicitPunct = (sep == ',' || sep == ';' || sep == '.' || sep == '!' || sep == ':' || sep == '—');
                // Note: hyphen '-' like "стоп-кран" is a compound word, NOT a stop+command separator unless followed by actionable command
                string rest = working.Substring(stopWord.Length).TrimStart(',', ';', '.', '!', ':', '-', '—', ' ');
                rest = CleanTranscript(rest);
                if (rest.Length < 3) continue;

                // Do not split if the remainder is itself just another stop word ("стоп, хватит")
                if (IsStopCommand(rest)) continue;

                // Require the trailing segment to be genuinely actionable (blocks "стоп кран в поезде", "стоп-кран", "стой погоди")
                if (IsActionableCommand(rest))
                {
                    trailingCommand = rest;
                    return true;
                }

                // If explicit strong pause punctuation (comma/period/exclamation) followed by >= 2 words and no bare noun compound
                if (hasExplicitPunct && CountWords(rest) >= 2 && sep != '-')
                {
                    // Still check it isn't a pure filler/stop echo
                    string restNorm = NormalizePhrase(rest);
                    if (!NormalizedExactStopSet.Contains(restNorm) &&
                        !NormalizedShortStopSet.Contains(restNorm) &&
                        restNorm != "пожалуйста" &&
                        restNorm != "не надо")
                    {
                        trailingCommand = rest;
                        return true;
                    }
                }
            }

            return false;
        }

        public static bool TryStripWakeWord(string transcript, out string stripped)
        {
            stripped = string.Empty;
            if (string.IsNullOrEmpty(transcript)) return false;

            string lower = transcript.ToLowerInvariant().Replace('ё', 'е');
            for (int i = 0; i < WakeWords.Length; i++)
            {
                string wake = WakeWords[i];
                int idx = FindStandalonePhrase(lower, wake);
                if (idx >= 0)
                {
                    string before = transcript.Substring(0, idx).Trim();
                    string after = transcript.Substring(idx + wake.Length).Trim();
                    after = after.TrimStart(',', '.', ':', ';', '!', '?', '-', '—', ' ');
                    before = before.TrimEnd(',', '.', ':', ';', '!', '?', '-', '—', ' ');

                    string combined;
                    if (before.Length == 0)
                    {
                        combined = after;
                    }
                    else if (after.Length == 0)
                    {
                        combined = before;
                    }
                    else
                    {
                        combined = before + " " + after;
                    }

                    stripped = CleanTranscript(combined);
                    return true;
                }
            }

            return false;
        }

        public static bool IsPromptEchoOrTimestampHallucination(string transcript)
        {
            if (string.IsNullOrWhiteSpace(transcript)) return false;

            string trimmed = transcript.Trim();
            if (TimestampOnlyHallucinationRegex.IsMatch(trimmed))
            {
                return true;
            }

            string lower = trimmed.ToLowerInvariant().Replace('ё', 'е');
            for (int i = 0; i < PromptEchoMarkers.Length; i++)
            {
                if (lower.IndexOf(PromptEchoMarkers[i], StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        public static string NormalizeLocalAsrPhonetics(string transcript)
        {
            if (string.IsNullOrEmpty(transcript)) return string.Empty;

            string s = transcript.Trim();
            if (s.Length == 0) return string.Empty;

            s = ReplacePreserveInitialCase(s, PhoneticPoGromcheRegex, "погромче");
            s = ReplacePreserveInitialCase(s, PhoneticPoTisheRegex, "потише");
            s = ReplacePreserveInitialCase(s, PhoneticOtkroiRegex, "открой");
            s = ReplacePreserveInitialCase(s, PhoneticZakroiRegex, "закрой");
            s = ReplacePreserveInitialCase(s, PhoneticTelegrammRegex, "телеграм");
            s = ReplacePreserveInitialCase(s, PhoneticSkaidaivRegex, "скайдайв");

            if (s.IndexOf("  ", StringComparison.Ordinal) >= 0 || s.IndexOf('\t') >= 0)
            {
                s = MultiSpaceRegex.Replace(s, " ");
            }

            return s.Trim();
        }

        // v9 noisy-room Russian ASR cleanup: fixes common lavalier phonetic slips
        // (заланы/саланы/салана/солан/салан -> Соланы, скай дайв/скайдрайв/скайдаф/скайдай -> Скайдайв,
        // еперу/опиру -> Оперу), preserves "телегу" & normal Russian text, strips explicit ambient tags, cleans whitespace.
        public static string NormalizeNoisyRussianTranscript(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

            string s = raw.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
            if (s.Length == 0) return string.Empty;

            // Strip explicit non-speech annotations like "[музыка]" or "(фоновый шум)" without touching normal parentheticals
            s = ExplicitAmbientTagRegex.Replace(s, " ");

            // Fix noisy-room Russian ASR slips (strictly word-bounded and case-preserving so valid "соланой" and normal Russian words stay intact)
            s = NoisySolanaGenRegex.Replace(s, "Соланы");
            s = NoisySolanaNomRegex.Replace(s, "Солана");
            s = NoisySolanaInsRegex.Replace(s, "Соланой");
            s = NoisySolanaAccRegex.Replace(s, "Солану");
            s = NoisySkydiveRegex.Replace(s, "Скайдайв");
            s = NoisyOperaAccRegex.Replace(s, "Оперу");

            // Preserve existing conservative phonetic fixups ("по громче" -> "погромче", "телеграмм" -> "телеграм", etc.)
            s = NormalizeLocalAsrPhonetics(s);

            if (s.IndexOf("  ", StringComparison.Ordinal) >= 0)
            {
                s = MultiSpaceRegex.Replace(s, " ");
            }

            return s.Trim();
        }

        // Detects concise numeric replies ("2", "50", "100", "0.25", "50%") while rejecting timestamps ("00:05") and bracketed noise tags.
        public static bool IsShortNumericDialogReply(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;

            string rawTrimmed = text.Trim();
            if (TimestampOnlyHallucinationRegex.IsMatch(rawTrimmed))
            {
                return false;
            }

            string withoutTags = AnyBracketedTagRegex.Replace(rawTrimmed, " ").Trim();
            if (withoutTags.Length == 0 || withoutTags.IndexOf(':') >= 0)
            {
                return false;
            }

            string trimmed = withoutTags.TrimEnd('.', '!', '?', ',', ';', ' ');
            if (trimmed.Length == 0)
            {
                return false;
            }

            return ShortNumericDialogReplyRegex.IsMatch(trimmed);
        }

        // Detects non-speech ambient noise tags ([музыка], (шум), (аплодисменты)), pure ellipsis/punctuation,
        // standalone filler interjections (а, ээ, мм, хм, угу), or fewer than 2 Cyrillic/Latin letters.
        public static bool IsLikelyAmbientNoiseTranscript(string text)
        {
            return IsLikelyAmbientNoiseTranscript(text, false);
        }

        public static bool IsLikelyAmbientNoiseTranscript(string text, bool allowShortNumericReply)
        {
            if (string.IsNullOrWhiteSpace(text)) return true;

            string withoutTags = AnyBracketedTagRegex.Replace(text, " ").Trim();
            if (allowShortNumericReply && IsShortNumericDialogReply(withoutTags))
            {
                return false;
            }

            if (CountSpeechLetters(withoutTags) < 2)
            {
                return true;
            }

            string norm = NormalizePhrase(withoutTags);
            if (norm.Length == 0) return true;

            if (StandaloneFillerSet.Contains(norm) || ElongatedFillerRegex.IsMatch(norm))
            {
                return true;
            }

            return false;
        }

        // Distinguishes direct assistant commands/questions from TV/background side-chatter in SmartHandsFree standby mode.
        public static bool LooksLikeDirectAssistantUtterance(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;

            string normalized = NormalizeNoisyRussianTranscript(text);
            if (IsLikelyAmbientNoiseTranscript(normalized)) return false;
            if (IsPromptEchoOrTimestampHallucination(normalized)) return false;
            if (IsStopCommand(normalized)) return true;

            string wakeStripped;
            if (TryStripWakeWord(normalized, out wakeStripped))
            {
                return true;
            }

            if (IsProfanityWithoutAction(normalized)) return false;

            string lower = normalized.ToLowerInvariant().Replace('ё', 'е');

            for (int i = 0; i < ExplicitActionVerbStems.Length; i++)
            {
                if (ContainsStemAtWordStart(lower, ExplicitActionVerbStems[i]))
                {
                    return true;
                }
            }

            for (int i = 0; i < DirectAssistantVerbStems.Length; i++)
            {
                if (ContainsStemAtWordStart(lower, DirectAssistantVerbStems[i]))
                {
                    return true;
                }
            }

            for (int i = 0; i < DirectAssistantPhrases.Length; i++)
            {
                if (ContainsStemAtWordStart(lower, DirectAssistantPhrases[i]))
                {
                    return true;
                }
            }

            bool startsWithQuestion = false;
            for (int i = 0; i < DirectQuestionStarters.Length; i++)
            {
                if (lower.StartsWith(DirectQuestionStarters[i], StringComparison.Ordinal))
                {
                    startsWithQuestion = true;
                    break;
                }
            }

            if (startsWithQuestion)
            {
                if (normalized.IndexOf('?') >= 0)
                {
                    return true;
                }
                for (int i = 0; i < DirectQuestionTopicStems.Length; i++)
                {
                    if (ContainsStemAtWordStart(lower, DirectQuestionTopicStems[i]))
                    {
                        return true;
                    }
                }
            }

            if (CountWords(normalized) <= 4)
            {
                for (int i = 0; i < ShortDirectTargetStems.Length; i++)
                {
                    if (ContainsStemAtWordStart(lower, ShortDirectTargetStems[i]))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        internal static int CountSpeechLetters(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int count = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (IsCyrillicLetter(c) || IsAsciiLetter(c))
                {
                    count++;
                }
            }
            return count;
        }

        private static string ReplacePreserveInitialCase(string input, Regex rx, string lowerReplacement)
        {
            if (string.IsNullOrEmpty(input)) return input;
            return rx.Replace(input, delegate(Match m)
            {
                if (m.Length > 0 && char.IsUpper(m.Value[0]) && lowerReplacement.Length > 0)
                {
                    return char.ToUpper(lowerReplacement[0], CultureInfo.InvariantCulture) + lowerReplacement.Substring(1);
                }
                return lowerReplacement;
            });
        }

        public static bool IsPureCancellationNotSteering(string transcript)
        {
            if (string.IsNullOrWhiteSpace(transcript)) return false;

            string working = NormalizeNoisyRussianTranscript(transcript);
            if (string.IsNullOrEmpty(working)) return false;

            string wakeStripped;
            if (TryStripWakeWord(working, out wakeStripped) && wakeStripped.Length > 0)
            {
                working = wakeStripped;
            }

            string norm = NormalizePhrase(working);
            if (norm.Length == 0) return false;

            return NormalizedPureCancelSet.Contains(norm);
        }

        public static bool TryParseLiveScrollControl(string transcript, out string scrollAction)
        {
            scrollAction = string.Empty;
            if (string.IsNullOrWhiteSpace(transcript)) return false;

            string normalized = NormalizeNoisyRussianTranscript(transcript);
            if (string.IsNullOrEmpty(normalized)) return false;
            if (IsLikelyAmbientNoiseTranscript(normalized)) return false;
            if (IsPromptEchoOrTimestampHallucination(normalized)) return false;

            string working = normalized;
            string wakeStripped;
            if (TryStripWakeWord(working, out wakeStripped) && wakeStripped.Length > 0)
            {
                working = wakeStripped;
            }

            int words = CountWords(working);
            if (words <= 0 || words > 7) return false;

            string lower = working.ToLowerInvariant().Replace('ё', 'е');

            // Reject unrelated new-task commands / queries ("открой оперу", "курс биткоина выше ста тысяч", "выдели в облачке")
            for (int i = 0; i < ScrollControlNonScrollTopicStems.Length; i++)
            {
                if (ContainsStemAtWordStart(lower, ScrollControlNonScrollTopicStems[i]))
                {
                    return false;
                }
            }

            // 1. Slower (check BEFORE faster & resume because "не так быстро" contains "быстро" and "еще медленнее" contains "еще")
            if (ContainsAnyStandalonePhrase(lower, ScrollSlowerPhrases))
            {
                scrollAction = "slower";
                return true;
            }

            // 2. Faster (check BEFORE bare "медленно" because "слишком медленно" / "не так медленно" means faster)
            if (ContainsAnyStandalonePhrase(lower, ScrollFasterPhrases))
            {
                scrollAction = "faster";
                return true;
            }

            // Concise bare "медленно" / "быстро" (e.g. "медленно", "очень медленно", "листай медленно")
            if (FindStandalonePhrase(lower, "медленно") >= 0 &&
                (words <= 3 || HasScrollVerbCue(lower)))
            {
                scrollAction = "slower";
                return true;
            }
            if (FindStandalonePhrase(lower, "быстро") >= 0 &&
                (words <= 3 || HasScrollVerbCue(lower)))
            {
                scrollAction = "faster";
                return true;
            }

            // 3. Resume (check explicit "сними с паузы" / "убери паузу" BEFORE pause!)
            if (ContainsAnyStandalonePhrase(lower, ScrollResumeExplicitPhrases))
            {
                scrollAction = "resume";
                return true;
            }

            // 4. Pause
            if (ContainsAnyStandalonePhrase(lower, ScrollPausePhrases))
            {
                scrollAction = "pause";
                return true;
            }

            // 5. Reverse direction (check if user explicitly corrected "не вверх, а вниз" vs "не вниз, а вверх")
            int upIdx = FindLastStandalonePhraseIndex(lower, ScrollReverseUpPhrases);
            int downIdx = FindLastStandalonePhraseIndex(lower, ScrollReverseDownPhrases);
            if (upIdx >= 0 || downIdx >= 0)
            {
                if (downIdx > upIdx)
                {
                    scrollAction = "reverse_down";
                    return true;
                }
                scrollAction = "reverse_up";
                return true;
            }

            // 6. Stop scroll
            if (ContainsAnyStandalonePhrase(lower, ScrollStopPhrases) || IsStopCommand(working))
            {
                scrollAction = "stop";
                return true;
            }

            return false;
        }

        public static bool LooksLikeMidTaskSteering(string transcript)
        {
            if (string.IsNullOrWhiteSpace(transcript)) return false;

            string normalized = NormalizeNoisyRussianTranscript(transcript);
            if (string.IsNullOrEmpty(normalized)) return false;
            if (IsLikelyAmbientNoiseTranscript(normalized)) return false;
            if (IsPromptEchoOrTimestampHallucination(normalized)) return false;

            // Pure stop/cancel is cancellation, NOT mid-task steering
            if (IsPureCancellationNotSteering(normalized))
            {
                return false;
            }

            string working = normalized;
            string wakeStripped;
            if (TryStripWakeWord(working, out wakeStripped) && wakeStripped.Length > 0)
            {
                working = wakeStripped;
            }

            // Non-stop live scroll controls are always valid mid-task steering
            string scrollAct;
            if (TryParseLiveScrollControl(working, out scrollAct) &&
                !string.Equals(scrollAct, "stop", StringComparison.Ordinal))
            {
                return true;
            }

            string lower = working.ToLowerInvariant().Replace('ё', 'е');
            int words = CountWords(working);
            if (words <= 0) return false;

            // 1. Strong unambiguous steering phrases & verb/comparative stems
            if (ContainsAnyStandalonePhrase(lower, MidTaskSteeringStrongPhrases))
            {
                return true;
            }
            for (int i = 0; i < MidTaskSteeringStrongStems.Length; i++)
            {
                if (ContainsStemAtWordStart(lower, MidTaskSteeringStrongStems[i]))
                {
                    return true;
                }
            }

            // 2. Concise "короче" (guard against long room chatter like "короче, вчера мы ходили в магазин...")
            if (FindStandalonePhrase(lower, "короче") >= 0)
            {
                if (words <= 5 || HasAnySteeringAnchorStem(lower))
                {
                    return true;
                }
            }

            // 3. Spatial / ordinal / correction cues (guard against long unrelated side-chatter)
            if (ContainsAnyStandalonePhrase(lower, MidTaskSteeringShortPhrases))
            {
                if (words <= 8 || HasAnySteeringAnchorStem(lower))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool IsProfanityWithoutAction(string transcript)
        {
            return IsProfanityWithoutAction(transcript, false);
        }

        public static bool IsProfanityWithoutAction(string transcript, bool isTaskActive)
        {
            if (string.IsNullOrWhiteSpace(transcript)) return false;
            if (!ProfanityWordRegex.IsMatch(transcript)) return false;

            // Explicit action verbs override profanity venting (so "курс доллара долбоёб" stays ignored,
            // while "какой блядь скриншот, открой..." or "скажи блядь погоду" is allowed).
            string lower = transcript.ToLowerInvariant();
            for (int i = 0; i < ExplicitActionVerbStems.Length; i++)
            {
                if (ContainsStemAtWordStart(lower, ExplicitActionVerbStems[i]))
                {
                    return false;
                }
            }

            // During an active task, frustrated mid-task steering / scroll controls / >=3-word steering MUST NEVER be rejected!
            if (isTaskActive)
            {
                string scrollAct;
                if (TryParseLiveScrollControl(transcript, out scrollAct) ||
                    LooksLikeMidTaskSteering(transcript))
                {
                    return false;
                }

                if (CountWords(transcript) >= 3)
                {
                    string withoutProfanity = ProfanityWordRegex.Replace(transcript, " ");
                    if (CountWords(withoutProfanity) >= 2 &&
                        !IsLikelyAmbientNoiseTranscript(withoutProfanity) &&
                        !IsLikelyRoomSideChatter(withoutProfanity))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static bool ContainsAnyStandalonePhrase(string lowerText, string[] phrases)
        {
            for (int i = 0; i < phrases.Length; i++)
            {
                if (FindStandalonePhrase(lowerText, phrases[i]) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static int FindLastStandalonePhraseIndex(string lowerText, string[] phrases)
        {
            int best = -1;
            for (int i = 0; i < phrases.Length; i++)
            {
                string phrase = phrases[i];
                int pos = 0;
                while (pos < lowerText.Length)
                {
                    int idx = lowerText.IndexOf(phrase, pos, StringComparison.Ordinal);
                    if (idx < 0) break;
                    bool leftOk = (idx == 0) || !char.IsLetterOrDigit(lowerText[idx - 1]);
                    int end = idx + phrase.Length;
                    bool rightOk = (end >= lowerText.Length) || !char.IsLetterOrDigit(lowerText[end]);
                    if (leftOk && rightOk && idx > best)
                    {
                        best = idx;
                    }
                    pos = idx + 1;
                }
            }
            return best;
        }

        private static bool HasScrollVerbCue(string lowerText)
        {
            return ContainsStemAtWordStart(lowerText, "лист") ||
                   ContainsStemAtWordStart(lowerText, "крут") ||
                   ContainsStemAtWordStart(lowerText, "прокрут") ||
                   ContainsStemAtWordStart(lowerText, "мотай") ||
                   ContainsStemAtWordStart(lowerText, "скрол") ||
                   ContainsStemAtWordStart(lowerText, "scroll");
        }

        private static bool HasAnySteeringAnchorStem(string lowerText)
        {
            for (int i = 0; i < MidTaskSteeringAnchorStems.Length; i++)
            {
                if (ContainsStemAtWordStart(lowerText, MidTaskSteeringAnchorStems[i]))
                {
                    return true;
                }
            }
            return false;
        }

        public static bool IsActionableCommand(string transcript)
        {
            if (string.IsNullOrWhiteSpace(transcript)) return false;
            string lower = transcript.ToLowerInvariant();

            for (int i = 0; i < ExplicitActionVerbStems.Length; i++)
            {
                if (ContainsStemAtWordStart(lower, ExplicitActionVerbStems[i]))
                {
                    return true;
                }
            }

            for (int i = 0; i < ExtendedActionableStems.Length; i++)
            {
                if (ContainsStemAtWordStart(lower, ExtendedActionableStems[i]))
                {
                    return true;
                }
            }

            return false;
        }

        public static int EstimateSyllableCount(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;

            int total = 0;
            int i = 0;
            int len = text.Length;

            while (i < len)
            {
                char ch = text[i];

                // Digit run: pairs of digits = 1 syllable (1..2 digits -> 1, 3..4 -> 2, ...)
                if (ch >= '0' && ch <= '9')
                {
                    int start = i;
                    while (i < len && text[i] >= '0' && text[i] <= '9')
                    {
                        i++;
                    }
                    int runLen = i - start;
                    total += (runLen + 1) / 2;
                    continue;
                }

                // Cyrillic word run: every Cyrillic vowel forms a syllable
                if (IsCyrillicLetter(ch))
                {
                    while (i < len && IsCyrillicLetter(text[i]))
                    {
                        if (IsCyrillicVowel(char.ToLowerInvariant(text[i])))
                        {
                            total++;
                        }
                        i++;
                    }
                    continue;
                }

                // Latin word run: count vowel clusters (digraphs ou/oo/ee/ea/ai = 1 syllable), silent final 'e' = 0
                if (IsAsciiLetter(ch))
                {
                    int start = i;
                    while (i < len && IsAsciiLetter(text[i]))
                    {
                        i++;
                    }
                    total += EstimateLatinWordSyllables(text, start, i - start);
                    continue;
                }

                i++;
            }

            return total;
        }

        private static int EstimateLatinWordSyllables(string text, int start, int length)
        {
            if (length <= 0) return 0;

            int clusters = 0;
            bool inVowelCluster = false;

            for (int k = 0; k < length; k++)
            {
                char c = char.ToLowerInvariant(text[start + k]);
                char next = (k + 1 < length) ? char.ToLowerInvariant(text[start + k + 1]) : '\0';
                bool isVowel = IsLatinVowelAt(c, next);

                if (isVowel)
                {
                    if (!inVowelCluster)
                    {
                        clusters++;
                        inVowelCluster = true;
                    }
                }
                else
                {
                    inVowelCluster = false;
                }
            }

            // Silent trailing 'e' in Latin words (e.g. YouTube, Chrome, Skydive, Edge)
            if (length >= 3 && clusters > 1)
            {
                char last = char.ToLowerInvariant(text[start + length - 1]);
                char prev = char.ToLowerInvariant(text[start + length - 2]);
                char prev2 = char.ToLowerInvariant(text[start + length - 3]);
                if (last == 'e' && !IsStrictLatinVowel(prev))
                {
                    // Keep syllable for consonant + "le" endings (e.g. "google", "apple", "table")
                    bool isSyllabicLe = (prev == 'l' && !IsStrictLatinVowel(prev2));
                    if (!isSyllabicLe)
                    {
                        clusters--;
                    }
                }
            }

            // Short consonant-only acronyms (e.g. "GX", "VK", "PDF") -> 1 syllable
            if (clusters == 0 && length >= 2 && length <= 4)
            {
                clusters = 1;
            }

            return clusters;
        }

        private static bool IsStrictLatinVowel(char lower)
        {
            return lower == 'a' || lower == 'e' || lower == 'i' || lower == 'o' || lower == 'u';
        }

        private static bool IsLatinVowelAt(char lower, char nextLower)
        {
            if (IsStrictLatinVowel(lower)) return true;
            if (lower == 'y')
            {
                // Leading/prevocalic 'y' (e.g. "You", "Yes", "Yandex") is a consonant glide, not a vowel
                return !IsStrictLatinVowel(nextLower);
            }
            return false;
        }

        private static bool IsCyrillicLetter(char c)
        {
            return (c >= 'А' && c <= 'я') || c == 'Ё' || c == 'ё';
        }

        private static bool IsCyrillicVowel(char lower)
        {
            return lower == 'а' || lower == 'е' || lower == 'ё' || lower == 'и' || lower == 'о' ||
                   lower == 'у' || lower == 'ы' || lower == 'э' || lower == 'ю' || lower == 'я';
        }

        private static bool IsAsciiLetter(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
        }

        private static bool ContainsStemAtWordStart(string lowerText, string stem)
        {
            int pos = 0;
            while (pos < lowerText.Length)
            {
                int idx = lowerText.IndexOf(stem, pos, StringComparison.Ordinal);
                if (idx < 0) return false;
                if (idx == 0 || !char.IsLetterOrDigit(lowerText[idx - 1]))
                {
                    return true;
                }
                pos = idx + 1;
            }
            return false;
        }

        private static bool StartsWithAnyWakeWord(string lowerText)
        {
            string norm = lowerText.Replace('ё', 'е');
            for (int i = 0; i < WakeWords.Length; i++)
            {
                string wake = WakeWords[i];
                if (norm.StartsWith(wake, StringComparison.Ordinal))
                {
                    int end = wake.Length;
                    if (end >= norm.Length || !char.IsLetterOrDigit(norm[end]))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static int FindStandalonePhrase(string lowerText, string phrase)
        {
            int pos = 0;
            while (pos < lowerText.Length)
            {
                int idx = lowerText.IndexOf(phrase, pos, StringComparison.Ordinal);
                if (idx < 0) return -1;

                bool leftOk = (idx == 0) || !char.IsLetterOrDigit(lowerText[idx - 1]);
                int end = idx + phrase.Length;
                bool rightOk = (end >= lowerText.Length) || !char.IsLetterOrDigit(lowerText[end]);
                if (leftOk && rightOk)
                {
                    return idx;
                }
                pos = idx + 1;
            }
            return -1;
        }

        internal static int CountWords(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0;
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
                else
                {
                    inWord = false;
                }
            }
            return count;
        }

        private static string CleanTranscript(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Trim().Trim('"', '\'', '«', '»', '`', ' ');
        }

        private static string NormalizePhrase(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            var sb = new StringBuilder(raw.Length);
            bool lastSpace = true;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = char.ToLowerInvariant(raw[i]);
                if (c == 'ё') c = 'е';
                if (char.IsLetterOrDigit(c))
                {
                    sb.Append(c);
                    lastSpace = false;
                }
                else if (!lastSpace)
                {
                    sb.Append(' ');
                    lastSpace = true;
                }
            }
            return sb.ToString().Trim();
        }

        private static HashSet<string> BuildNormalizedSet(string[] items)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < items.Length; i++)
            {
                string n = NormalizePhrase(items[i]);
                if (n.Length > 0)
                {
                    set.Add(n);
                }
            }
            return set;
        }
    }
}
