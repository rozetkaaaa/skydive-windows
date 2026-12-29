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
            "stop skydive",
            // v14 C2: Standalone Russian abandonment phrases (cancel cleanly without steering)
            "ладно забей",
            "ну ладно забей",
            "да ладно забей",
            "ой ладно забей",
            "все ладно забей",
            "всё ладно забей",
            "забей",
            "ну забей",
            "да забей",
            "все забей",
            "всё забей",
            "короче забей",
            "забей на это",
            "забей на это все",
            "забей на это всё",
            "забей на все",
            "забей на всё",
            "забей на эту задачу",
            "забей на задачу",
            "ладно забей на это",
            "ладно забей на эту задачу",
            "ладно забей на задачу",
            "ладно забей на все",
            "ладно забей на всё",
            "хрен на эту задачу",
            "хрен на задачу",
            "хрен на это",
            "хрен с ним",
            "хрен с ней",
            "хрен с этим",
            "хрен с этой задачей",
            "фиг с ним",
            "фиг с ней",
            "фиг на эту задачу",
            "пофиг на эту задачу",
            "пофиг на это",
            "пофиг на все",
            "пофиг на всё",
            "нафиг",
            "нафиг это",
            "нафиг эту задачу",
            "нафиг все",
            "нафиг всё",
            "на фиг",
            "на фиг это",
            "на фиг эту задачу",
            "забудь",
            "забудь это",
            "забудь про это",
            "забудь эту задачу",
            "забудь задачу",
            "забудь вообще",
            "брось",
            "брось это",
            "брось эту задачу",
            "брось задачу",
            "не надо уже",
            "уже не надо",
            "не надо это",
            "не надо эту задачу",
            "не надо задачу",
            "не нужно уже",
            "уже не нужно",
            "отмени все",
            "отмени всё",
            "отменить все",
            "отменить всё",
            "отменяй все",
            "отменяй всё",
            "отмени эту задачу",
            "отмени это",
            "отменить эту задачу",
            "отменить это",
            "сбрось все",
            "сбрось всё",
            "сбрось задачу",
            "сбрось эту задачу",
            "сбрось это"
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

        // v11/v12/v13 Spoken credential / OTP / 2FA / secret hint phrases & stems (never log spoken passwords/PINs/CVV/OTP;
        // strictly word-start / standalone bounded so normal words like "параллельный", "турбо-рой", "промпт", "код в VS Code" never trigger)
        private static readonly string[] SpokenCredentialStems = new string[]
        {
            "парол",
            "password",
            "passcode",
            "passphrase"
        };

        private static readonly string[] SpokenCredentialPhrases = new string[]
        {
            "пин-код",
            "пин код",
            "пинкод",
            "pin-code",
            "pin code",
            "cvv",
            "cvv2",
            "cvc",
            "cvc2",
            "кодовое слово",
            "кодового слова",
            "кодовым словом",
            "кодовому слову",
            "секретный код",
            "секретного кода",
            "секретным кодом",
            "секретному коду",
            "секретное слово",
            "секретного слова",
            // v13 RC-8: Russian & English OTP/2FA, SMS codes, seed phrases, API/secret keys, card numbers
            "код из смс",
            "кода из смс",
            "код из sms",
            "кода из sms",
            "код из эсэмэс",
            "смс код",
            "смс-код",
            "sms код",
            "sms-код",
            "sms code",
            "sms-code",
            "код подтверждения",
            "кода подтверждения",
            "кодом подтверждения",
            "код для подтверждения",
            "код доступа",
            "кода доступа",
            "кодом доступа",
            "одноразовый код",
            "одноразового кода",
            "одноразовым кодом",
            "проверочный код",
            "проверочного кода",
            "код безопасности",
            "кода безопасности",
            "код верификации",
            "код авторизации",
            "код входа",
            "код активации",
            "двухфакторный код",
            "код двухфакторки",
            "код 2fa",
            "2fa-код",
            "2fa код",
            "2fa",
            "2фа",
            "otp-код",
            "otp код",
            "otp",
            "totp",
            "verification code",
            "security code",
            "one-time code",
            "one time code",
            "auth code",
            "access code",
            "сид фраза",
            "сид-фраза",
            "сид фразу",
            "сид-фразу",
            "seed phrase",
            "seed-phrase",
            "мнемоническая фраза",
            "секретная фраза",
            "секретный ключ",
            "секретного ключа",
            "приватный ключ",
            "приватного ключа",
            "private key",
            "secret key",
            "api ключ",
            "api-ключ",
            "апи ключ",
            "апи-ключ",
            "api key",
            "api-key",
            "токен доступа",
            "access token",
            "bearer token",
            "бот токен",
            "bot token",
            "номер карты",
            "номера карты",
            "данные карты"
        };

        // v13 RC-8: Split & trailing-keyword spoken OTP/SMS/password patterns
        // (e.g. "код 849201 из смс", "849201 из смс", "смс с кодом 849201", "код 482910 подтверждения", "12345 мой пароль")
        private static readonly Regex SplitSpokenOtpOrTrailingCredRegex = new Regex(
            @"(?<![а-яёa-z0-9])(?:" +
            @"(?:код(?:а|у)?|code)\s*[:=\-]?\s*(?:\d{4,8}|\d{2,3}[\s\-]\d{2,3}(?:[\s\-]\d{2,3})?)\s+(?:это\s+)?(?:из\s+(?:смс|с\s+м\s+с|sms|эсэмэс)|(?:для\s+)?подтверждения|доступа|безопасности|верификации|авторизации|входа|активации)" +
            @"|(?:\d{4,8}|\d{2,3}[\s\-]\d{2,3}(?:[\s\-]\d{2,3})?)\s*[,:\-]?\s+(?:это\s+)?(?:(?:мой|мои|наш)\s+)?(?:из\s+(?:смс|с\s+м\s+с|sms|эсэмэс)|код(?:а|ом)?\s+(?:из\s+(?:смс|с\s+м\s+с|sms|эсэмэс)|(?:для\s+)?подтверждения|доступа|безопасности|верификации|авторизации|входа)|парол[ьяею]|пин[\s\-]?код)" +
            @"|(?:смс|с\s+м\s+с|sms|эсэмэс)\s+(?:с\s+)?код(?:ом|а|у)?(?![а-яёa-z0-9])" +
            @"|код(?:а|ом)?\s+(?:от|для)\s+(?:входа|подтверждения|доступа|авторизации|верификации|банка|телеграма|телеграмма|почты|аккаунта)" +
            @")(?![а-яёa-z0-9])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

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

        // v13 Russian continuation, dictation, and referential steering phrases (normalized: ё->е, punctuation->space; NO 25-char cap)
        private static readonly string[] ContinuationOrDictationPhrases = new string[]
        {
            "то что",
            "что смотри",
            "вот скриншот",
            "вот скрин",
            "вот этот скриншот",
            "вот этот скрин",
            "данный скриншот",
            "этот скриншот",
            "этот скрин",
            "и в этот чат",
            "в этот чат",
            "в этот же чат",
            "в тот чат",
            "в тот же чат",
            "в другой чат",
            "в нужный чат",
            "сюда в чат",
            "туда в чат",
            "а открой еще",
            "и открой еще",
            "открой еще",
            "а еще",
            "а теперь еще",
            "еще открой",
            "еще прикрепи",
            "еще добавь",
            "еще напиши",
            "еще отправь",
            "именно этот",
            "именно эта",
            "именно это",
            "именно эту",
            "именно эти",
            "именно его",
            "именно ее",
            "именно их",
            "именно туда",
            "именно сюда",
            "именно ему",
            "именно ей",
            "именно там",
            "именно тот",
            "именно ту",
            "прикрепи еще",
            "добавь еще",
            "допиши еще",
            "припиши еще",
            "вставь еще",
            "прикрепи туда",
            "прикрепи сюда",
            "прикрепи его",
            "прикрепи ее",
            "прикрепи этот",
            "прикрепи скриншот и напиши",
            "прикрепи скрин и напиши",
            "прикрепи скриншот",
            "прикрепи скрин",
            "скрин ему прикрепи",
            "скриншот ему прикрепи",
            "нет сверху",
            "нет снизу",
            "нет слева",
            "нет справа",
            "нет в другой",
            "нет в другую",
            "нет в другое",
            "нет не понял",
            "нет не поняла",
            "нет ты не понял",
            "нет ты не поняла",
            "нет не туда",
            "нет не тот",
            "нет не этот",
            "нет не то",
            "отправь ему",
            "отправь ей",
            "отправь им",
            "отправь туда",
            "отправь сюда",
            "отправь этот",
            "отправь его",
            "отошли ему",
            "перешли ему",
            "напиши ему",
            "напиши ей",
            "напиши им",
            "напиши туда",
            "напиши сюда",
            "допиши туда",
            "допиши ему",
            "добавь туда",
            "добавь к этому",
            "добавь в промпт",
            "добавь в сообщение",
            "продолжи писать",
            "продолжаю диктовать"
        };

        private static readonly string[] ContinuationStarterPhrases = new string[]
        {
            "и еще",
            "а также"
        };

        // v16: Dictation openers signalling extended thinking-pause tolerance in WaveInRecorder
        private static readonly string[] DictationPauseOpenerPhrases = new string[]
        {
            "напиши ему",
            "напиши ей",
            "напиши им",
            "напиши агенту",
            "напиши в чат",
            "напиши промпт",
            "в промпте",
            "в промпт",
            "к промпту",
            "к этому промпту",
            "отправь промпт",
            "добавь в промпт",
            "допиши в промпт",
            "допиши к промпту",
            "диктую",
            "надиктую",
            "продиктую",
            "передай агенту",
            "передай ему",
            "передай ей",
            "передай в чат",
            "допиши в чат",
            "допиши ему",
            "добавь в чат"
        };

        // v16: Trailing multi-word incomplete thought / hesitation markers for partial pause tolerance (normalized: ё->е)
        private static readonly string[] IncompleteThoughtTrailingMultiWordPhrases = new string[]
        {
            "то есть",
            "как бы",
            "а именно",
            "в котором",
            "в которой",
            "в которых",
            "с которым",
            "с которой",
            "о котором",
            "о которой",
            "на котором",
            "на которой",
            "а также",
            "и плюс",
            "плюс еще",
            "а еще",
            "и еще",
            "а пусть",
            "пусть он",
            "пусть она",
            "пусть они",
            "чтобы он",
            "чтобы она",
            "чтобы они",
            "чтобы ты",
            "чтобы мы"
        };

        // v16: Trailing single-word hesitation / dangling thought markers for partial pause tolerance (normalized: ё->е)
        private static readonly HashSet<string> IncompleteThoughtTrailingSingleTokens = BuildNormalizedSet(new string[]
        {
            "и",
            "но",
            "а",
            "чтобы",
            "чтоб",
            "получается",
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
            "где",
            "плюс",
            "допустим",
            "условно",
            "значит",
            "типа"
        });

        // v16: Relative and continuation clause starters that ALWAYS classify as LIVE_STEERING
        // and NEVER as standalone new tasks (fixes 20:05:34 comma/relative continuation barge-in bug).
        private static readonly string[] RelativeOrContinuationStarters = new string[]
        {
            "в котором",
            "в которой",
            "в которых",
            "на котором",
            "на которой",
            "на которых",
            "с которым",
            "с которой",
            "с которыми",
            "о котором",
            "о которой",
            "о которых",
            "к которому",
            "к которой",
            "к которым",
            "из которого",
            "из которой",
            "из которых",
            "про который",
            "про которую",
            "про которые",
            "по которому",
            "по которой",
            "по которым",
            "у которого",
            "у которой",
            "у которых",
            "тот который",
            "та которая",
            "то которое",
            "те которые",
            "который",
            "которая",
            "которое",
            "которые",
            "которого",
            "которому",
            "которую",
            "которым",
            "которых",
            "которыми",
            "где мы",
            "где он",
            "где она",
            "где они",
            "где я",
            "где ты",
            "где вы",
            "где был",
            "где была",
            "где были",
            "где работал",
            "где работала",
            "где работали",
            "чтобы он",
            "чтобы она",
            "чтобы они",
            "чтобы ты",
            "чтобы вы",
            "чтобы мы",
            "чтобы я",
            "чтобы оно",
            "чтоб он",
            "чтоб она",
            "чтоб они",
            "чтоб ты",
            "чтоб мы",
            "и чтобы",
            "а чтобы",
            "а пусть",
            "и пусть",
            "пусть он",
            "пусть она",
            "пусть они",
            "пусть оно",
            "пусть также",
            "пусть еще",
            "пусть заодно",
            "и плюс",
            "а плюс",
            "плюс еще",
            "плюс ко всему",
            "плюс к этому",
            "плюс добавь",
            "плюс напиши",
            "плюс открой",
            "плюс проверь",
            "плюс отправь",
            "плюс прикрепи",
            "а также",
            "и также",
            "и заодно",
            "а заодно"
        };

        private static readonly HashSet<string> RelativeContinuationLeadInFillers = BuildNormalizedSet(new string[]
        {
            "ну",
            "вот",
            "да",
            "так",
            "и",
            "а",
            "но",
            "короче",
            "типа",
            "получается"
        });

        // v13 Active task goal stems & phrases indicating prompt/chat/screenshot composition or attachment
        private static readonly string[] ActiveComposeGoalStems = new string[]
        {
            "промпт",
            "напиш",
            "написа",
            "напечат",
            "сообщен",
            "прикреп",
            "скрин",
            "дикту",
            "диктов",
            "допиш"
        };

        private static readonly string[] ActiveComposeGoalPhrases = new string[]
        {
            "в чат",
            "в этот чат",
            "отправь ему",
            "отправь ей",
            "отправь им",
            "отправить ему",
            "отправить ей",
            "отправь в чат",
            "отправить в чат",
            "напиши ему",
            "напиши ей"
        };

        // v13 Explicit standalone new-task classifiers (presence checks, OS/window/audio/timer, weather/rates/time, app launches)
        private static readonly HashSet<string> StandalonePresenceExactSet = BuildNormalizedSet(new string[]
        {
            "алло",
            "алло алло",
            "прием",
            "прием прием",
            "раз раз прием",
            "ау",
            "ты тут",
            "ты здесь",
            "эй ты тут",
            "эй ты здесь"
        });

        private static readonly string[] StandalonePresencePhrases = new string[]
        {
            "алло ты меня слышишь",
            "ты меня слышишь",
            "ты слышишь меня",
            "ты слышишь",
            "слышишь меня",
            "ты меня слышишь вообще",
            "ты вообще слышишь",
            "ты здесь",
            "ты тут",
            "проверка связи",
            "can you hear me",
            "are you there"
        };

        private static readonly string[] StandaloneSystemWindowPhrases = new string[]
        {
            "сверни все окна",
            "свернуть все окна",
            "сворачивай все окна",
            "покажи рабочий стол",
            "перейди на рабочий стол",
            "выведи рабочий стол",
            "на рабочий стол",
            "разверни все окна",
            "закрой все окна",
            "заблокируй экран",
            "заблокируй компьютер",
            "выключи компьютер",
            "перезагрузи компьютер",
            "выключи пк",
            "перезагрузи пк",
            "переведи в сон",
            "спящий режим",
            "minimize all windows",
            "show desktop"
        };

        private static readonly string[] StandaloneMediaAudioTimerPhrases = new string[]
        {
            "сделай погромче",
            "сделай потише",
            "прибавь громкость",
            "убавь громкость",
            "увеличь громкость",
            "уменьши громкость",
            "поставь громкость",
            "выключи звук",
            "включи звук",
            "убери звук",
            "отключи звук",
            "без звука",
            "включи музыку",
            "выключи музыку",
            "поставь музыку на паузу",
            "музыку на паузу",
            "следующий трек",
            "предыдущий трек",
            "переключи трек",
            "увеличь яркость",
            "уменьши яркость",
            "сделай поярче",
            "сделай потемнее",
            "поставь таймер",
            "засеки таймер",
            "установи таймер",
            "поставь будильник",
            "установи будильник",
            "mute sound",
            "volume up",
            "volume down"
        };

        private static readonly string[] StandaloneWeatherPhrases = new string[]
        {
            "какая погода",
            "какая сейчас погода",
            "какая сегодня погода",
            "какая завтра погода",
            "погода сегодня",
            "погода завтра",
            "погода сейчас",
            "погода в",
            "погода на",
            "прогноз погоды",
            "что с погодой",
            "покажи погоду",
            "скажи погоду",
            "узнай погоду",
            "проверь погоду",
            "подскажи погоду",
            "сколько градусов",
            "какая температура",
            "какая сейчас температура",
            "what is the weather",
            "weather today"
        };

        private static readonly string[] StandaloneRatePhrases = new string[]
        {
            "курс доллара",
            "курс евро",
            "курс рубля",
            "курс юаня",
            "курс биткоина",
            "курс битка",
            "курс соланы",
            "курс эфира",
            "курс криптовалют",
            "какой курс",
            "какой сейчас курс",
            "сколько стоит доллар",
            "сколько стоит евро",
            "сколько стоит биткоин",
            "сколько стоит солана",
            "почем доллар",
            "почем евро",
            "почем биткоин",
            "почем солана",
            "цена доллара",
            "цена евро",
            "цена биткоина",
            "цена соланы"
        };

        private static readonly string[] StandaloneRateQueryCues = new string[]
        {
            "какой",
            "сколько",
            "почем",
            "скажи",
            "покажи",
            "узнай",
            "проверь",
            "подскажи",
            "найди"
        };

        private static readonly string[] StandaloneTimeDatePhrases = new string[]
        {
            "который час",
            "сколько времени",
            "сколько сейчас времени",
            "какое время",
            "какое сейчас время",
            "текущее время",
            "какое сегодня число",
            "какой сегодня день",
            "какая сегодня дата",
            "what time is it"
        };

        private static readonly string[] StandaloneWebSearchPrefixes = new string[]
        {
            "загугли ",
            "погугли ",
            "найди в интернете ",
            "найди в гугле ",
            "найди в яндексе ",
            "поищи в интернете ",
            "поищи в гугле ",
            "сколько будет "
        };

        private static readonly string[] StandaloneAppLaunchVerbs = new string[]
        {
            "открой",
            "открыть",
            "отрой",
            "запусти",
            "запустить",
            "включи",
            "включить",
            "open",
            "launch",
            "start"
        };

        private static readonly string[] StandaloneAppCloseVerbs = new string[]
        {
            "закрой",
            "закрыть",
            "close"
        };

        private static readonly string[] StandaloneAppTargets = new string[]
        {
            "калькулятор",
            "калькулятора",
            "calculator",
            "calc",
            "блокнот",
            "notepad",
            "проводник",
            "explorer",
            "диспетчер задач",
            "task manager",
            "панель управления",
            "настройки",
            "параметры",
            "settings",
            "терминал",
            "командную строку",
            "powershell",
            "cmd",
            "спотифай",
            "spotify",
            "ютуб",
            "youtube",
            "телеграм",
            "телегу",
            "telegram",
            "ватсап",
            "whatsapp",
            "дискорд",
            "discord",
            "стим",
            "steam",
            "ворд",
            "word",
            "эксель",
            "excel",
            "паверпоинт",
            "powerpoint",
            "пэйнт",
            "paint",
            "ножницы",
            "яндекс музыку",
            "яндекс карты",
            "яндекс браузер",
            "хром",
            "chrome",
            "оперу",
            "opera",
            "фаерфокс",
            "firefox",
            "edge",
            "календарь",
            "часы",
            "будильник",
            "таймер"
        };

        private static readonly HashSet<string> StandaloneTargetDisqualifyingPrepositions = BuildNormalizedSet(new string[]
        {
            "в", "во", "из", "с", "со", "на", "для", "про", "о", "об", "от", "у", "к", "ко", "по"
        });

        private static readonly HashSet<string> StandaloneCommandLeadInFillers = BuildNormalizedSet(new string[]
        {
            "смотри", "слушай", "ну", "так", "окей", "ок", "давай", "пожалуйста",
            "можешь", "сможешь", "ты", "мне", "быстро", "сейчас", "стоп", "стой",
            "эй", "ало", "алло", "теперь", "просто", "кстати"
        });

        private static readonly string[] HardStopSplitWords = new string[]
        {
            "остановись",
            "останови",
            "прекрати",
            "отмена",
            "отмени",
            "хватит",
            "отбой",
            "cancel",
            "стоп",
            "стой",
            "stop"
        };

        // v14: Russian abandon/pivot phrases for IsAbortAndReplaceTask (folded: lowercase, ё->е, ordered longest-first)
        private static readonly string[] AbortAndReplaceMultiWordPhrases = new string[]
        {
            "ладно забей на эту задачу",
            "ладно забей на задачу",
            "ладно забей на это все",
            "ладно забей на все это",
            "ладно забей на это",
            "ладно забей на нее",
            "ладно забей на него",
            "ладно забей на все",
            "ладно забей вообще",
            "ладно забей короче",
            "ладно забей",
            "забей на эту задачу",
            "забей на эту фигню",
            "забей на эту хрень",
            "забей на эту тему",
            "забей на задачу",
            "забей на это все",
            "забей на все это",
            "забей на это",
            "забей на нее",
            "забей на него",
            "забей на все",
            "забей вообще",
            "забей короче",
            "хрен с ней с этой задачей",
            "хрен на эту задачу",
            "хрен на задачу",
            "хрен на это все",
            "хрен на это",
            "хрен с этой задачей",
            "хрен с ней",
            "хрен с ним",
            "хрен с этим",
            "хер на эту задачу",
            "хер на это",
            "хер с этой задачей",
            "хер с ней",
            "хер с ним",
            "хер с этим",
            "фиг на эту задачу",
            "фиг на это",
            "фиг с этой задачей",
            "фиг с ней",
            "фиг с ним",
            "фиг с этим",
            "нафиг эту задачу",
            "нафиг задачу",
            "нафиг это все",
            "нафиг все это",
            "нафиг это",
            "нафиг ее",
            "нафиг его",
            "нафиг все",
            "на фиг эту задачу",
            "на фиг задачу",
            "на фиг это все",
            "на фиг это",
            "на фиг все",
            "на фиг",
            "нахрен эту задачу",
            "нахрен это все",
            "нахрен это",
            "на хрен эту задачу",
            "на хрен это",
            "нахер эту задачу",
            "нахер это все",
            "нахер это",
            "на хер эту задачу",
            "на хер это",
            "пофиг на эту задачу",
            "пофиг на задачу",
            "пофиг на это все",
            "пофиг на это",
            "пофиг на все",
            "плевать на эту задачу",
            "плевать на это",
            "к черту эту задачу",
            "к черту это",
            "к чертям эту задачу",
            "к чертям это",
            "забудь про эту задачу",
            "забудь про задачу",
            "забудь про это все",
            "забудь про это",
            "забудь эту задачу",
            "забудь задачу",
            "забудь это все",
            "забудь все это",
            "забудь это",
            "забудь вообще",
            "забудь короче",
            "брось эту задачу",
            "брось задачу",
            "брось это дело",
            "брось это все",
            "брось все это",
            "брось это",
            "бросай эту задачу",
            "бросай задачу",
            "бросай это все",
            "бросай это",
            "не надо эту задачу",
            "не надо задачу",
            "не надо это делать",
            "не надо этого делать",
            "не надо это все",
            "не надо все это",
            "не надо это",
            "не надо уже",
            "уже не надо",
            "не нужно эту задачу",
            "не нужно это делать",
            "не нужно это",
            "отмени эту задачу",
            "отмени задачу",
            "отмени это все",
            "отмени все это",
            "отмени это",
            "отмени все",
            "отменить эту задачу",
            "отменить задачу",
            "отменить это все",
            "отменить все это",
            "отменить это",
            "отменить все",
            "отменяй эту задачу",
            "отменяй задачу",
            "отменяй это все",
            "отменяй все это",
            "отменяй это",
            "отменяй все",
            "отмена этой задачи",
            "отмена задачи",
            "отмена все",
            "сбрось эту задачу",
            "сбрось задачу",
            "сбрось это все",
            "сбрось все это",
            "сбрось это",
            "сбрось все",
            "останови эту задачу",
            "останови задачу",
            "останови это все",
            "останови это",
            "останови все",
            "прекрати это все",
            "прекрати это",
            "прекрати все",
            "давай другую задачу",
            "давай другое дело",
            "давай что нибудь другое",
            "давай что то другое",
            "давай лучше другое",
            "давай вообще другое",
            "давай сделаем другое",
            "давай другое",
            "сделаем другое",
            "сделай другое",
            "другую задачу"
        };

        // Single-word abandon starters (require pause punctuation, chained abandon clause, or command-starting remainder)
        private static readonly string[] AbortAndReplaceSingleWordPhrases = new string[]
        {
            "забей",
            "нафиг",
            "нахрен",
            "нахер",
            "забудь",
            "брось",
            "бросай",
            "отмена",
            "отмени",
            "отменяй"
        };

        // Soft conversational lead-in fillers permitted BEFORE an abandon clause (NEVER includes "не")
        private static readonly string[] AbortLeadInFillers = new string[]
        {
            "ладно",
            "окей",
            "хорошо",
            "короче",
            "слушай",
            "смотри",
            "хватит",
            "подожди",
            "погоди",
            "отбой",
            "сбрось",
            "сброс",
            "пофигу",
            "пофиг",
            "блин",
            "стоп",
            "стой",
            "все",
            "так",
            "ок",
            "ну",
            "да",
            "ой",
            "эй",
            "а",
            "и"
        };

        // Discourse fillers allowed BETWEEN/AFTER an abandon clause when followed by pause punctuation or another abandon clause
        private static readonly string[] AbortAfterPauseFillers = new string[]
        {
            "короче",
            "вообще",
            "ладно",
            "хорошо",
            "окей",
            "все",
            "так",
            "ок",
            "ну",
            "да",
            "ой",
            "блин",
            "пофиг"
        };

        private static readonly HashSet<string> PureDismissalRemainderExactSet = BuildNormalizedSet(new string[]
        {
            "пожалуйста",
            "спасибо",
            "ладно",
            "хорошо",
            "окей",
            "ок",
            "все",
            "всё",
            "короче",
            "вообще",
            "не важно",
            "неважно",
            "ничего",
            "ничего не надо",
            "уже не надо",
            "не нужно",
            "сам сделаю",
            "сама сделаю",
            "я сам",
            "я сама",
            "я сам сделаю",
            "я сама сделаю",
            "я передумал",
            "я передумала",
            "передумал",
            "передумала",
            "потом",
            "позже",
            "не сейчас",
            "потом сделаю",
            "потом как нибудь",
            "пофиг",
            "плевать",
            "да",
            "нет"
        });

        private static readonly string[] ZabeiNonAbandonNextWords = new string[]
        {
            "в",
            "во",
            "сюда",
            "туда",
            "текст",
            "гол",
            "гвоздь"
        };

        private static readonly string[] AbortReplacementFirstPersonVerbs = new string[]
        {
            "откроем",
            "закроем",
            "запустим",
            "посмотрим",
            "проверим",
            "зайдем",
            "напишем",
            "найдем",
            "сделаем",
            "переключим",
            "включим",
            "выключим",
            "поищем",
            "загуглим"
        };

        private static readonly string[] AbortNonReplacementSteeringStarts = new string[]
        {
            "не ",
            "нет ",
            "чуть ",
            "левее",
            "правее",
            "выше",
            "ниже",
            "медленнее",
            "медленней",
            "помедленнее",
            "быстрее",
            "быстрей",
            "побыстрее"
        };

        // v14: Quick voice memory triggers for TryExtractQuickMemoryFact (folded: lowercase, ё->е, ordered longest-first)
        private static readonly string[] QuickMemoryTriggerPhrases = new string[]
        {
            "запиши в базу знаний что",
            "запиши в базу знаний",
            "запиши в базу данных что",
            "запиши в базу данных",
            "запиши в личную базу что",
            "запиши в личную базу",
            "запиши в свою базу что",
            "запиши в свою базу",
            "запиши в базу пожалуйста что",
            "запиши в базу пожалуйста",
            "запиши в базу что",
            "запиши в базу",
            "сохрани в базу знаний что",
            "сохрани в базу знаний",
            "сохрани в базу данных что",
            "сохрани в базу данных",
            "сохрани в личную базу что",
            "сохрани в личную базу",
            "сохрани в свою базу что",
            "сохрани в свою базу",
            "сохрани в базу пожалуйста что",
            "сохрани в базу пожалуйста",
            "сохрани в базу что",
            "сохрани в базу",
            "добавь в базу знаний что",
            "добавь в базу знаний",
            "добавь в базу данных что",
            "добавь в базу данных",
            "добавь в личную базу что",
            "добавь в личную базу",
            "добавь в свою базу что",
            "добавь в свою базу",
            "добавь в базу пожалуйста что",
            "добавь в базу пожалуйста",
            "добавь в базу что",
            "добавь в базу",
            "запомни пожалуйста что",
            "запомни пожалуйста",
            "запомни себе что",
            "запомни себе",
            "запомни что",
            "запомни"
        };

        private static readonly string[] QuickMemoryLeadInFillers = new string[]
        {
            "пожалуйста",
            "слушай",
            "смотри",
            "кстати",
            "хорошо",
            "ладно",
            "окей",
            "давай",
            "так",
            "ок",
            "ну",
            "эй"
        };

        private static readonly string[] QuickMemoryQuestionMarkers = new string[]
        {
            "ты помнишь",
            "вы помните",
            "помнишь ли",
            "ты запомнил",
            "ты запомнила",
            "запомнил ли",
            "запомнила ли",
            "можешь вспомнить",
            "ты знаешь"
        };

        private static readonly HashSet<string> QuickMemoryPlaceholderFactSet = BuildNormalizedSet(new string[]
        {
            "что нибудь",
            "что то",
            "кое что",
            "ничего",
            "это все",
            "все это",
            "пожалуйста"
        });

        // v15: Conversational lead-in fillers that may precede a conditional clause ("ну, если ...", "а если ...")
        private static readonly HashSet<string> ConditionalLeadInFillers = BuildNormalizedSet(new string[]
        {
            "ну",
            "а",
            "и",
            "да",
            "но",
            "слушай",
            "смотри",
            "короче",
            "эй",
            "ой",
            "так",
            "ок",
            "окей"
        });

        // v15: Pure conditional/optional fallback tips that should NOT preempt a healthy in-flight LLM step
        // (normalized: lowercase, ё->е, punctuation->space)
        private static readonly string[] PureConditionalFallbackPhrases = new string[]
        {
            "если что то непонятно",
            "если не получится",
            "если не знаешь",
            "если не найдешь",
            "если непонятно",
            "если попросит",
            "если вдруг",
            "если что",
            "если там",
            "в случае если",
            "на крайний случай",
            "в крайнем случае",
            "подсказка"
        };

        // v15: Non-conditional mid-task clarification/supplement steering phrases (normalized: ё->е)
        // Note: "кстати" is handled separately in IsConditionalOrStatusSteeringHint so "кстати, открой калькулятор"
        // is NOT hijacked as steering when followed by an explicit standalone app/system command (C-R1-07).
        private static readonly string[] ConditionalSupplementHintPhrases = new string[]
        {
            "имеется в виду",
            "и еще если",
            "уточнение",
            "уточню",
            "заодно"
        };

        // v15: Mid-task status, checkpoint confirmation, and queue/wait complaint phrases (normalized: ё->е)
        private static readonly string[] MidTaskStatusQueueFeedbackPhrases = new string[]
        {
            "ты же мне не отправил",
            "ты же не отправил",
            "оно не отправилось",
            "все еще в очереди",
            "висит в очереди",
            "почему ты ждешь",
            "подтвердил вход",
            "подтвердила вход",
            "вход подтвердил",
            "вход подтвердила",
            "все подтвердил",
            "все подтвердила",
            "я подтвердил",
            "я подтвердила",
            "что ты ждешь",
            "чего ты ждешь",
            "он не отправил",
            "он не отправлен",
            "не отправилось",
            "в очереди",
            "ты не туда",
            "ты не то"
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

            if (lower.IndexOf("  ", StringComparison.Ordinal) >= 0 || lower.IndexOf('\t') >= 0)
            {
                lower = MultiSpaceRegex.Replace(lower, " ");
            }

            for (int i = 0; i < SpokenCredentialStems.Length; i++)
            {
                if (ContainsCredentialStemNonLetterBoundary(lower, SpokenCredentialStems[i]))
                {
                    return true;
                }
            }

            if (ContainsAnyStandalonePhrase(lower, SpokenCredentialPhrases))
            {
                return true;
            }

            if (SplitSpokenOtpOrTrailingCredRegex.IsMatch(lower))
            {
                return true;
            }

            return false;
        }

        // Allows digit-prefixed trailing password forms ("12345пароль") while rejecting mid-word letter overlaps
        private static bool ContainsCredentialStemNonLetterBoundary(string lowerText, string stem)
        {
            int pos = 0;
            while (pos < lowerText.Length)
            {
                int idx = lowerText.IndexOf(stem, pos, StringComparison.Ordinal);
                if (idx < 0) return false;
                if (idx == 0 || !char.IsLetter(lowerText[idx - 1]))
                {
                    return true;
                }
                pos = idx + 1;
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

        // v16: Detects live partial transcripts that open prompt/chat dictation OR pause mid-thought
        // on a trailing comma/ellipsis/hesitation marker so WaveInRecorder extends thinking-pause grace (~2200-2600ms).
        public static bool LooksLikeDictationOrIncompleteThoughtPause(string partialTranscript)
        {
            if (string.IsNullOrWhiteSpace(partialTranscript)) return false;

            string trimmed = partialTranscript.Trim();
            if (trimmed.Length == 0) return false;

            string withoutTags = AnyBracketedTagRegex.Replace(trimmed, " ").Trim();
            if (withoutTags.Length == 0) return false;

            // Crisp standalone stop/cancel commands MUST release immediately without extended pause tolerance
            if (IsStopCommand(withoutTags) || IsPureCancellationNotSteering(withoutTags))
            {
                return false;
            }

            if (CountSpeechLetters(withoutTags) < 2)
            {
                return false;
            }

            string trimmedForPunct = withoutTags.TrimEnd(' ', '"', '\'', '«', '»', '`', ')', ']');
            if (trimmedForPunct.Length == 0) return false;

            bool endsWithCommaOrEllipsis =
                trimmedForPunct.EndsWith(",", StringComparison.Ordinal) ||
                trimmedForPunct.EndsWith("...", StringComparison.Ordinal) ||
                trimmedForPunct.EndsWith("\u2026", StringComparison.Ordinal) ||
                trimmedForPunct.EndsWith(":", StringComparison.Ordinal);

            bool endsWithQuestion =
                trimmedForPunct.EndsWith("?", StringComparison.Ordinal) ||
                trimmedForPunct.EndsWith("?!", StringComparison.Ordinal) ||
                trimmedForPunct.EndsWith("!?", StringComparison.Ordinal);

            string norm = NormalizePhrase(withoutTags);
            if (norm.Length == 0) return false;

            // 1. Dictation openers & hold cues ("напиши ему", "напиши агенту", "в промпте", "диктую", "передай агенту", "допиши в чат", ...)
            if (ContainsAnyStandalonePhrase(norm, DictationPauseOpenerPhrases) ||
                IsDictationHoldCommand(withoutTags))
            {
                return true;
            }

            // 2. Trailing comma / ellipsis / colon signals an unfinished thought pause
            if (endsWithCommaOrEllipsis)
            {
                return true;
            }

            // 3. Trailing multi-word incomplete thought / hesitation markers ("то есть", "как бы", "а именно", "в котором", "а также", ...)
            for (int i = 0; i < IncompleteThoughtTrailingMultiWordPhrases.Length; i++)
            {
                string phrase = IncompleteThoughtTrailingMultiWordPhrases[i];
                if (endsWithQuestion && phrase.StartsWith("то есть", StringComparison.Ordinal))
                {
                    continue;
                }
                if (EndsWithNormalizedPhrase(norm, phrase))
                {
                    return true;
                }
            }

            // 4. Trailing single-word hesitation / dangling connector markers ("и", "но", "а", "чтобы", "получается", "который", "которая", "где", "плюс", "допустим", "условно", ...)
            int lastSpace = norm.LastIndexOf(' ');
            string lastWord = (lastSpace >= 0) ? norm.Substring(lastSpace + 1) : norm;
            if (lastWord.Length > 0 && IncompleteThoughtTrailingSingleTokens.Contains(lastWord))
            {
                if (endsWithQuestion &&
                    (lastSpace < 0 ||
                     string.Equals(lastWord, "где", StringComparison.Ordinal) ||
                     CompleteQuestionTrailingTokens.Contains(lastWord)))
                {
                    return false;
                }
                return true;
            }

            // 5. Existing incomplete Russian/EN clause endings (prepositions, "потому что", "о том", etc.)
            if (IsIncompleteRussianClause(withoutTags))
            {
                return true;
            }

            return false;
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

            string quickFactCheck;
            if (TryExtractQuickMemoryFact(normalized, out quickFactCheck) && !string.IsNullOrEmpty(quickFactCheck))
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

            if (NormalizedPureCancelSet.Contains(norm))
            {
                return true;
            }

            // v14 C2: Recognize chained pure abandonment without a replacement command
            // (e.g. "Ладно, забей, хрен на эту задачу." or "Забей, я сам сделаю")
            return IsChainedPureAbandonmentWithoutCommand(working);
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

            // Abandon-and-replace ("Ладно, забей, хрен на эту задачу. Открой Chrome.") is a task pivot, NOT mid-task steering
            string abortPivotCheck;
            if (IsAbortAndReplaceTask(normalized, out abortPivotCheck) && !string.IsNullOrEmpty(abortPivotCheck))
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

        // v15 (S-R1-05): Returns true ONLY for pure conditional/optional fallback tips ("если ...", "если вдруг",
        // "если что-то непонятно", "в случае если", "на крайний случай", "в крайнем случае", "подсказка") that
        // should be queued as non-interrupting guidance without cancelling an active in-flight LLM step.
        // Returns false for urgent complaints/status alerts ("ты же не отправил", "что ты ждёшь", "в очереди",
        // "ты не туда"), pure cancellations, abort-and-replace, or standalone new tasks.
        public static bool IsPureConditionalFallbackHint(string transcript)
        {
            if (string.IsNullOrWhiteSpace(transcript)) return false;

            string normalized = NormalizeNoisyRussianTranscript(transcript);
            if (string.IsNullOrEmpty(normalized)) return false;
            if (IsLikelyAmbientNoiseTranscript(normalized)) return false;
            if (IsPromptEchoOrTimestampHallucination(normalized)) return false;

            if (IsPureCancellationNotSteering(normalized))
            {
                return false;
            }

            string abortPivotCheck;
            if (IsAbortAndReplaceTask(normalized, out abortPivotCheck) && !string.IsNullOrEmpty(abortPivotCheck))
            {
                return false;
            }

            string working = normalized;
            string wakeStripped;
            if (TryStripWakeWord(working, out wakeStripped) && wakeStripped.Length > 0)
            {
                working = wakeStripped;
            }

            string norm = NormalizePhrase(working);
            if (norm.Length == 0) return false;

            // Urgent status/queue complaints must ALWAYS preempt rather than being treated as passive fallback tips
            if (ContainsAnyStandalonePhrase(norm, MidTaskStatusQueueFeedbackPhrases))
            {
                return false;
            }

            if (StartsWithConditionalSentence(norm))
            {
                return true;
            }

            if (ContainsAnyStandalonePhrase(norm, PureConditionalFallbackPhrases))
            {
                return true;
            }

            return false;
        }

        // v15: Classifies conditional/fallback steering hints ("если что-то непонятно...", "в случае если...",
        // "на крайний случай...", "подсказка...", "кстати...") and mid-task status/queue complaints
        // ("я подтвердил", "что ты ждёшь-то?", "ты же мне не отправил сообщение", "в очереди") so they route
        // to LIVE_STEERING_INJECTED instead of aborting or overwriting the active mission.
        public static bool IsConditionalOrStatusSteeringHint(string transcript)
        {
            if (string.IsNullOrWhiteSpace(transcript)) return false;

            string normalized = NormalizeNoisyRussianTranscript(transcript);
            if (string.IsNullOrEmpty(normalized)) return false;
            if (IsLikelyAmbientNoiseTranscript(normalized)) return false;
            if (IsPromptEchoOrTimestampHallucination(normalized)) return false;

            // Pure stop/cancel is cancellation, NOT conditional/status steering
            if (IsPureCancellationNotSteering(normalized))
            {
                return false;
            }

            // Abandon-and-replace ("Ладно, забей, открой Chrome") is a task pivot, NOT steering
            string abortPivotCheck;
            if (IsAbortAndReplaceTask(normalized, out abortPivotCheck) && !string.IsNullOrEmpty(abortPivotCheck))
            {
                return false;
            }

            string working = normalized;
            string wakeStripped;
            if (TryStripWakeWord(working, out wakeStripped) && wakeStripped.Length > 0)
            {
                working = wakeStripped;
            }

            string norm = NormalizePhrase(working);
            if (norm.Length == 0) return false;

            if (StartsWithConditionalSentence(norm))
            {
                return true;
            }

            if (ContainsAnyStandalonePhrase(norm, PureConditionalFallbackPhrases))
            {
                return true;
            }

            if (ContainsAnyStandalonePhrase(norm, ConditionalSupplementHintPhrases))
            {
                return true;
            }

            if (ContainsAnyStandalonePhrase(norm, MidTaskStatusQueueFeedbackPhrases))
            {
                return true;
            }

            // C-R1-07: Guard bare "кстати" followed (or preceded) by an explicit standalone app/system command
            // (e.g. "Кстати, открой калькулятор" -> standalone new task, NOT mid-task steering!).
            int kstatiIdx = FindStandalonePhrase(norm, "кстати");
            if (kstatiIdx >= 0)
            {
                string afterKstati = norm.Substring(kstatiIdx + "кстати".Length).Trim();
                while (afterKstati.StartsWith("кстати ", StringComparison.Ordinal))
                {
                    afterKstati = afterKstati.Substring("кстати".Length).Trim();
                }
                if (afterKstati.Length > 0 && IsExplicitStandaloneNewTask(afterKstati))
                {
                    return false;
                }
                if (afterKstati.Length == 0 && kstatiIdx > 0)
                {
                    string beforeKstati = norm.Substring(0, kstatiIdx).Trim();
                    if (beforeKstati.Length > 0 && IsExplicitStandaloneNewTask(beforeKstati))
                    {
                        return false;
                    }
                }
                return true;
            }

            return false;
        }

        private static bool StartsWithConditionalSentence(string norm)
        {
            if (string.IsNullOrEmpty(norm)) return false;

            string[] tokens = norm.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) return false;

            int idx = 0;
            while (idx < tokens.Length && idx < 3 && ConditionalLeadInFillers.Contains(tokens[idx]))
            {
                idx++;
            }
            if (idx >= tokens.Length) return false;

            string trimmed = (idx == 0) ? norm : string.Join(" ", tokens, idx, tokens.Length - idx);

            if (trimmed.StartsWith("если ", StringComparison.Ordinal))
            {
                return true;
            }
            if (trimmed.Equals("в случае если", StringComparison.Ordinal) ||
                trimmed.StartsWith("в случае если ", StringComparison.Ordinal))
            {
                return true;
            }
            if (trimmed.Equals("на крайний случай", StringComparison.Ordinal) ||
                trimmed.StartsWith("на крайний случай ", StringComparison.Ordinal))
            {
                return true;
            }
            if (trimmed.Equals("в крайнем случае", StringComparison.Ordinal) ||
                trimmed.StartsWith("в крайнем случае ", StringComparison.Ordinal))
            {
                return true;
            }

            return false;
        }

        // v13: Classifies explicit unrelated standalone tasks (presence check, global OS/window/audio/timer commands,
        // weather/currency/time/web queries, standalone app launches) that should interrupt as a new task rather than steering.
        internal static bool IsExplicitStandaloneNewTask(string heard)
        {
            if (string.IsNullOrWhiteSpace(heard)) return false;

            string normalized = NormalizeNoisyRussianTranscript(heard);
            if (string.IsNullOrEmpty(normalized)) return false;
            if (IsLikelyAmbientNoiseTranscript(normalized)) return false;
            if (IsPromptEchoOrTimestampHallucination(normalized)) return false;
            if (IsPureCancellationNotSteering(normalized)) return false;

            // v16: Transcripts starting with leading comma/continuation punctuation (", в котором GPT работал...")
            // are ALWAYS continuations, NEVER standalone new tasks.
            if (StartsWithContinuationPunctuation(normalized))
            {
                return false;
            }

            string working = normalized;
            string wakeStripped;
            if (TryStripWakeWord(working, out wakeStripped) && wakeStripped.Length > 0)
            {
                working = wakeStripped;
            }

            string norm = NormalizePhrase(working);
            if (norm.Length == 0) return false;

            // v15: Conditional sentences ("если ...", "в случае если ...", "на крайний случай ...",
            // "в крайнем случае ...") and mid-task status/queue hints are NEVER standalone new tasks.
            if (StartsWithConditionalSentence(norm) || IsConditionalOrStatusSteeringHint(working))
            {
                return false;
            }

            // Continuation, dictation, or referential follow-ups ("а открой ещё тут...", "то, что...", "в этот чат...")
            // are NEVER standalone new tasks.
            if (ContainsContinuationOrDictationMarker(norm) || IsDictationHoldCommand(working))
            {
                return false;
            }

            int words = CountWords(norm);
            if (words <= 0) return false;

            // 1. Presence / mic check ("алло, ты меня слышишь?", "ты здесь?", "проверка связи")
            if (StandalonePresenceExactSet.Contains(norm))
            {
                return true;
            }
            if (words <= 8 && ContainsAnyStandalonePhrase(norm, StandalonePresencePhrases))
            {
                return true;
            }

            // 2. Global OS / window / desktop / power commands ("сверни все окна", "Смотри, можешь свернуть все окна сейчас?")
            if (words <= 12 && ContainsNonNegatedStandalonePhrase(norm, StandaloneSystemWindowPhrases))
            {
                return true;
            }

            // 3. Volume / media / brightness / timer standalone controls
            if (words <= 8 && ContainsNonNegatedStandalonePhrase(norm, StandaloneMediaAudioTimerPhrases))
            {
                return true;
            }

            // 4. Weather / currency / time / explicit web search standalone queries
            if (words <= 10 && ContainsAnyStandalonePhrase(norm, StandaloneWeatherPhrases))
            {
                return true;
            }
            if (words <= 8 && ContainsAnyStandalonePhrase(norm, StandaloneRatePhrases))
            {
                if (words <= 5 || ContainsAnyStandalonePhrase(norm, StandaloneRateQueryCues))
                {
                    return true;
                }
            }
            if (words <= 8 && ContainsAnyStandalonePhrase(norm, StandaloneTimeDatePhrases))
            {
                return true;
            }
            if (words <= 12 && StartsWithStandaloneWebSearchAfterFillers(norm))
            {
                return true;
            }

            // 5. Explicit standalone app launch/close ("открой калькулятор", "запусти блокнот", "открой Telegram")
            if (LooksLikeStandaloneAppCommand(norm, words))
            {
                return true;
            }

            return false;
        }

        // v14: Detects Russian abandon/pivot phrases ("ладно забей...", "забей на эту задачу...", "хрен на эту задачу...",
        // "нафиг эту задачу...", "забудь...", "брось это...", "не надо это...", "отмена, ...", "давай другое...") followed
        // by a new replacement command, extracting replacementCommand cleanly.
        public static bool IsAbortAndReplaceTask(string heard, out string replacementCommand)
        {
            replacementCommand = string.Empty;
            if (string.IsNullOrWhiteSpace(heard)) return false;

            string normalized = NormalizeNoisyRussianTranscript(heard);
            if (string.IsNullOrEmpty(normalized)) return false;
            if (IsLikelyAmbientNoiseTranscript(normalized)) return false;
            if (IsPromptEchoOrTimestampHallucination(normalized)) return false;

            string working = StripMatchingOuterQuotes(normalized);
            if (working.Length == 0) return false;

            string lower = ToFoldedLowerSameLength(working);
            int pos = SkipLeadingSeparators(lower, 0);

            // Strip optional leading wake word (without touching wake words that appear inside the replacement command)
            int afterWake;
            if (TryMatchWakeWordAt(lower, pos, out afterWake))
            {
                pos = SkipLeadingSeparators(lower, afterWake);
            }

            bool matchedAbandon = false;
            bool hadStrongAbandon = false;
            bool onlyBareDavaiDrugoeNoPunct = false;
            int abandonCount = 0;

            int steps = 0;
            while (pos < lower.Length && steps < 12)
            {
                steps++;

                // Optional wake word after a leading filler ("эй, Скайдайв, забей...")
                if (!matchedAbandon && TryMatchWakeWordAt(lower, pos, out afterWake))
                {
                    if (afterWake > pos)
                    {
                        pos = SkipLeadingSeparators(lower, afterWake);
                        continue;
                    }
                }

                // 1. Try explicit multi-word abandon phrases (longest-first)
                int nextPos;
                bool followedByPause;
                string matchedMulti;
                if (TryMatchAnyPhraseAt(lower, pos, AbortAndReplaceMultiWordPhrases, out nextPos, out followedByPause, out matchedMulti))
                {
                    if (string.Equals(matchedMulti, "давай другое", StringComparison.Ordinal) &&
                        !followedByPause &&
                        !matchedAbandon)
                    {
                        // Guard against "давай другое окно" (noun phrase) vs "давай другое открой Chrome" (new command)
                        if (!StartsWithAbortReplacementStarter(lower, nextPos) &&
                            !StartsWithAnyAbandonPhraseAt(lower, nextPos))
                        {
                            return false;
                        }
                        onlyBareDavaiDrugoeNoPunct = true;
                    }
                    else
                    {
                        onlyBareDavaiDrugoeNoPunct = false;
                    }

                    matchedAbandon = true;
                    hadStrongAbandon = true;
                    abandonCount++;
                    if (nextPos <= pos) break;
                    pos = SkipLeadingSeparators(lower, nextPos);
                    continue;
                }

                // 2. Try single-word abandon starters ("забей", "забудь", "брось", "отмена", "отмени", "нафиг", ...)
                string matchedSingle;
                if (TryMatchAnyPhraseAt(lower, pos, AbortAndReplaceSingleWordPhrases, out nextPos, out followedByPause, out matchedSingle))
                {
                    if (!followedByPause)
                    {
                        // Guard against Russian search/input idiom "забей в поиске ..." / "забей сюда ..."
                        if (string.Equals(matchedSingle, "забей", StringComparison.Ordinal) &&
                            StartsWithAnyWordAt(lower, nextPos, ZabeiNonAbandonNextWords))
                        {
                            break;
                        }

                        // Without pause punctuation, require another abandon clause, explicit command starter,
                        // or coordinating conjunction ("и"/"а") leading into an explicit command starter
                        // (blocks "забудь пароль", "брось ссылку в чат", "отмени загрузку")
                        if (!StartsWithAnyAbandonPhraseAt(lower, nextPos) &&
                            !StartsWithAbortReplacementStarter(lower, nextPos) &&
                            !StartsWithCoordinatingConjunctionAndCommand(lower, nextPos))
                        {
                            break;
                        }
                    }

                    matchedAbandon = true;
                    if (followedByPause) hadStrongAbandon = true;
                    onlyBareDavaiDrugoeNoPunct = false;
                    abandonCount++;
                    if (nextPos <= pos) break;
                    pos = SkipLeadingSeparators(lower, nextPos);
                    continue;
                }

                // 3. Before first abandon clause: allow soft conversational lead-in fillers ("ну", "да", "ладно", "ой", "всё", "стоп", ...)
                if (!matchedAbandon)
                {
                    string matchedLead;
                    if (TryMatchAnyPhraseAt(lower, pos, AbortLeadInFillers, out nextPos, out followedByPause, out matchedLead))
                    {
                        if (nextPos <= pos) break;
                        pos = SkipLeadingSeparators(lower, nextPos);
                        continue;
                    }
                    break;
                }

                // 4. After an abandon clause: consume discourse bridge fillers only when followed by pause punct or another abandon clause
                string matchedBridge;
                if (TryMatchAnyPhraseAt(lower, pos, AbortAfterPauseFillers, out nextPos, out followedByPause, out matchedBridge))
                {
                    if (followedByPause || StartsWithAnyAbandonPhraseAt(lower, nextPos))
                    {
                        if (nextPos <= pos) break;
                        pos = SkipLeadingSeparators(lower, nextPos);
                        continue;
                    }
                }

                break;
            }

            if (!matchedAbandon || pos >= working.Length) return false;

            // Optional single leading conjunction ("а " / "и ") right before the replacement command ("Отмени всё и открой хром")
            int afterConj;
            bool conjPause;
            if ((TryMatchPhraseAt(lower, pos, "а", out afterConj, out conjPause) ||
                 TryMatchPhraseAt(lower, pos, "и", out afterConj, out conjPause)) &&
                afterConj > pos &&
                afterConj < working.Length &&
                (StartsWithAbortReplacementStarter(lower, afterConj) ||
                 IsActionableCommand(working.Substring(afterConj))))
            {
                pos = afterConj;
            }

            string remainder = working.Substring(pos).Trim();
            if (remainder.Length < 2) return false;
            if (CountSpeechLetters(remainder) < 2) return false;
            if (IsLikelyAmbientNoiseTranscript(remainder)) return false;
            if (IsPromptEchoOrTimestampHallucination(remainder)) return false;
            if (IsStopCommand(remainder) || IsPureCancellationNotSteering(remainder)) return false;

            string remNorm = NormalizePhrase(remainder);
            if (remNorm.Length == 0 || PureDismissalRemainderExactSet.Contains(remNorm))
            {
                return false;
            }

            string quickFact;
            bool looksLikeCommand =
                IsActionableCommand(remainder) ||
                LooksLikeDirectAssistantUtterance(remainder) ||
                (TryExtractQuickMemoryFact(remainder, out quickFact) && !string.IsNullOrEmpty(quickFact));

            if (!looksLikeCommand)
            {
                if (onlyBareDavaiDrugoeNoPunct) return false;
                if (!hadStrongAbandon && abandonCount < 2) return false;
                if (CountWords(remainder) < 2) return false;
                if (IsProfanityWithoutAction(remainder)) return false;
                if (ContainsAnyStandalonePhrase(remNorm, RoomSideChatterPhrases)) return false;

                // Reject bare mid-task steering fragments after "отмена, ..." (e.g. "отмена, не туда", "отмена, не этот чат")
                string remLower = ToFoldedLowerSameLength(remainder);
                for (int i = 0; i < AbortNonReplacementSteeringStarts.Length; i++)
                {
                    if (remLower.StartsWith(AbortNonReplacementSteeringStarts[i], StringComparison.Ordinal))
                    {
                        return false;
                    }
                }
            }

            replacementCommand = remainder;
            return true;
        }

        // v14: Extracts quick personal memory facts from Tier-0 voice phrases:
        // "запомни [что] ...", "запиши в базу ...", "сохрани в базу ...", "добавь в базу ..."
        // Requires >= 5 chars after trigger and rejects questions like "ты помнишь ...".
        public static bool TryExtractQuickMemoryFact(string heard, out string factText)
        {
            factText = string.Empty;
            if (string.IsNullOrWhiteSpace(heard)) return false;

            string normalized = NormalizeNoisyRussianTranscript(heard);
            if (string.IsNullOrEmpty(normalized)) return false;
            if (IsLikelyAmbientNoiseTranscript(normalized)) return false;
            if (IsPromptEchoOrTimestampHallucination(normalized)) return false;

            string working = StripMatchingOuterQuotes(normalized);
            if (working.Length == 0) return false;

            // Reject questions ("ты помнишь ...?", "запомнишь это?", "ты запомнил ...?")
            string trimmedEnd = working.TrimEnd(' ', '"', '\'', '«', '»', '`', ')', ']');
            if (trimmedEnd.EndsWith("?", StringComparison.Ordinal))
            {
                return false;
            }

            string lower = ToFoldedLowerSameLength(working);
            if (ContainsAnyStandalonePhrase(lower, QuickMemoryQuestionMarkers))
            {
                return false;
            }

            int pos = SkipLeadingSeparators(lower, 0);

            // Strip optional leading wake word and up to 2 polite lead-in fillers ("Скайдайв, окей, запомни, что ...")
            int afterWake;
            if (TryMatchWakeWordAt(lower, pos, out afterWake))
            {
                pos = SkipLeadingSeparators(lower, afterWake);
            }

            for (int f = 0; f < 2 && pos < lower.Length; f++)
            {
                int nextPos;
                bool pause;
                string matchedFiller;
                if (TryMatchAnyPhraseAt(lower, pos, QuickMemoryLeadInFillers, out nextPos, out pause, out matchedFiller) &&
                    nextPos > pos)
                {
                    pos = SkipLeadingSeparators(lower, nextPos);
                    if (TryMatchWakeWordAt(lower, pos, out afterWake) && afterWake > pos)
                    {
                        pos = SkipLeadingSeparators(lower, afterWake);
                    }
                }
                else
                {
                    break;
                }
            }

            int factStart;
            bool triggerPause;
            string matchedTrigger;
            if (!TryMatchAnyPhraseAt(lower, pos, QuickMemoryTriggerPhrases, out factStart, out triggerPause, out matchedTrigger))
            {
                return false;
            }

            if (factStart >= working.Length) return false;

            string extracted = working.Substring(factStart).Trim();
            extracted = StripMatchingOuterQuotes(extracted);
            if (extracted.Length < 5) return false;

            string coreForLen = extracted.TrimEnd('.', '!', '?', ',', ';', ':', ' ');
            if (coreForLen.Length < 5) return false;
            if (CountSpeechLetters(coreForLen) < 2) return false;
            if (CountAlnumChars(coreForLen) < 5) return false;
            if (IsLikelyAmbientNoiseTranscript(coreForLen)) return false;

            string factNorm = NormalizePhrase(coreForLen);
            if (factNorm.Length == 0 || QuickMemoryPlaceholderFactSet.Contains(factNorm))
            {
                return false;
            }

            factText = extracted;
            return true;
        }

        private static bool IsPivotNotPureCancelPhrase(string phrase)
        {
            if (string.IsNullOrEmpty(phrase)) return false;
            return phrase.IndexOf("друго", StringComparison.Ordinal) >= 0 ||
                   phrase.IndexOf("другую", StringComparison.Ordinal) >= 0;
        }

        private static bool IsChainedPureAbandonmentWithoutCommand(string working)
        {
            if (string.IsNullOrWhiteSpace(working)) return false;

            string trimmed = StripMatchingOuterQuotes(working);
            if (trimmed.Length == 0) return false;

            string lower = ToFoldedLowerSameLength(trimmed);
            int pos = SkipLeadingSeparators(lower, 0);

            int afterWake;
            if (TryMatchWakeWordAt(lower, pos, out afterWake) && afterWake > pos)
            {
                pos = SkipLeadingSeparators(lower, afterWake);
            }

            bool matchedAbandon = false;
            int steps = 0;
            while (pos < lower.Length && steps < 12)
            {
                steps++;

                if (!matchedAbandon && TryMatchWakeWordAt(lower, pos, out afterWake) && afterWake > pos)
                {
                    pos = SkipLeadingSeparators(lower, afterWake);
                    continue;
                }

                int nextPos;
                bool followedByPause;
                string matchedMulti;
                if (TryMatchAnyPhraseAt(lower, pos, AbortAndReplaceMultiWordPhrases, out nextPos, out followedByPause, out matchedMulti))
                {
                    if (IsPivotNotPureCancelPhrase(matchedMulti))
                    {
                        return false;
                    }
                    matchedAbandon = true;
                    if (nextPos <= pos) break;
                    pos = SkipLeadingSeparators(lower, nextPos);
                    continue;
                }

                string matchedSingle;
                if (TryMatchAnyPhraseAt(lower, pos, AbortAndReplaceSingleWordPhrases, out nextPos, out followedByPause, out matchedSingle))
                {
                    if (!followedByPause && nextPos < lower.Length)
                    {
                        if (string.Equals(matchedSingle, "забей", StringComparison.Ordinal) &&
                            StartsWithAnyWordAt(lower, nextPos, ZabeiNonAbandonNextWords))
                        {
                            return false;
                        }
                        if (!StartsWithAnyAbandonPhraseAt(lower, nextPos))
                        {
                            string remCheck = NormalizePhrase(trimmed.Substring(nextPos));
                            if (!NormalizedPureCancelSet.Contains(remCheck) &&
                                !PureDismissalRemainderExactSet.Contains(remCheck))
                            {
                                return false;
                            }
                        }
                    }

                    matchedAbandon = true;
                    if (nextPos <= pos) break;
                    pos = SkipLeadingSeparators(lower, nextPos);
                    continue;
                }

                if (!matchedAbandon)
                {
                    string matchedLead;
                    if (TryMatchAnyPhraseAt(lower, pos, AbortLeadInFillers, out nextPos, out followedByPause, out matchedLead))
                    {
                        if (nextPos <= pos) break;
                        pos = SkipLeadingSeparators(lower, nextPos);
                        continue;
                    }
                    break;
                }

                string matchedBridge;
                if (TryMatchAnyPhraseAt(lower, pos, AbortAfterPauseFillers, out nextPos, out followedByPause, out matchedBridge))
                {
                    if (nextPos >= lower.Length || followedByPause || StartsWithAnyAbandonPhraseAt(lower, nextPos))
                    {
                        if (nextPos <= pos) break;
                        pos = SkipLeadingSeparators(lower, nextPos);
                        continue;
                    }
                }

                break;
            }

            if (!matchedAbandon) return false;
            if (pos >= trimmed.Length) return true;

            string remNorm = NormalizePhrase(trimmed.Substring(pos));
            if (remNorm.Length == 0) return true;
            return NormalizedPureCancelSet.Contains(remNorm) ||
                   PureDismissalRemainderExactSet.Contains(remNorm);
        }

        private static bool StartsWithCoordinatingConjunctionAndCommand(string lower, int startPos)
        {
            if (string.IsNullOrEmpty(lower) || startPos < 0 || startPos >= lower.Length) return false;

            int afterConj;
            bool conjPause;
            if ((TryMatchPhraseAt(lower, startPos, "и", out afterConj, out conjPause) ||
                 TryMatchPhraseAt(lower, startPos, "а", out afterConj, out conjPause)) &&
                afterConj > startPos &&
                afterConj < lower.Length)
            {
                return StartsWithAbortReplacementStarter(lower, afterConj);
            }
            return false;
        }

        private static string ToFoldedLowerSameLength(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            char[] buf = new char[text.Length];
            for (int i = 0; i < text.Length; i++)
            {
                char c = char.ToLowerInvariant(text[i]);
                if (c == 'ё') c = 'е';
                buf[i] = c;
            }
            return new string(buf);
        }

        private static bool IsIntraPhraseSeparator(char c)
        {
            return char.IsWhiteSpace(c) || c == ',' || c == '-' || c == '\u2013' || c == '\u2014';
        }

        private static bool IsPausePunctuation(char c)
        {
            return c == ',' || c == '.' || c == '!' || c == ';' || c == ':' ||
                   c == '\u2013' || c == '\u2014' || c == '\u2026';
        }

        private static int SkipLeadingSeparators(string text, int pos)
        {
            int i = pos;
            while (i < text.Length)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c) || IsPausePunctuation(c))
                {
                    i++;
                    continue;
                }
                if (c == '-' && !(i + 1 < text.Length && char.IsDigit(text[i + 1])))
                {
                    i++;
                    continue;
                }
                break;
            }
            return i;
        }

        private static bool TryMatchPhraseAt(string lower, int startPos, string phrase, out int nextPos, out bool followedByPausePunct)
        {
            nextPos = startPos;
            followedByPausePunct = false;

            if (string.IsNullOrEmpty(lower) || string.IsNullOrEmpty(phrase)) return false;
            if (startPos < 0 || startPos >= lower.Length) return false;
            if (startPos > 0 && char.IsLetterOrDigit(lower[startPos - 1])) return false;

            int i = startPos;
            int p = 0;
            while (p < phrase.Length)
            {
                if (phrase[p] == ' ')
                {
                    int sepStart = i;
                    while (i < lower.Length && IsIntraPhraseSeparator(lower[i]))
                    {
                        i++;
                    }
                    if (i == sepStart) return false;
                    p++;
                    continue;
                }

                if (i >= lower.Length || lower[i] != phrase[p])
                {
                    return false;
                }
                i++;
                p++;
            }

            if (i < lower.Length)
            {
                char after = lower[i];
                if (char.IsLetterOrDigit(after)) return false;
                if (after == '-' && i + 1 < lower.Length && char.IsLetterOrDigit(lower[i + 1])) return false;
            }

            while (i < lower.Length)
            {
                char c = lower[i];
                if (IsPausePunctuation(c))
                {
                    followedByPausePunct = true;
                    i++;
                    continue;
                }
                if (c == '-' && !(i + 1 < lower.Length && char.IsDigit(lower[i + 1])))
                {
                    followedByPausePunct = true;
                    i++;
                    continue;
                }
                if (char.IsWhiteSpace(c))
                {
                    i++;
                    continue;
                }
                break;
            }

            nextPos = i;
            return true;
        }

        private static bool TryMatchAnyPhraseAt(string lower, int startPos, string[] phrases, out int nextPos, out bool followedByPausePunct, out string matchedPhrase)
        {
            nextPos = startPos;
            followedByPausePunct = false;
            matchedPhrase = string.Empty;

            for (int i = 0; i < phrases.Length; i++)
            {
                int candNext;
                bool candPause;
                if (TryMatchPhraseAt(lower, startPos, phrases[i], out candNext, out candPause))
                {
                    nextPos = candNext;
                    followedByPausePunct = candPause;
                    matchedPhrase = phrases[i];
                    return true;
                }
            }
            return false;
        }

        private static bool TryMatchWakeWordAt(string lower, int startPos, out int nextPos)
        {
            nextPos = startPos;
            for (int i = 0; i < WakeWords.Length; i++)
            {
                int candNext;
                bool candPause;
                if (TryMatchPhraseAt(lower, startPos, WakeWords[i], out candNext, out candPause))
                {
                    nextPos = candNext;
                    return true;
                }
            }
            return false;
        }

        private static bool StartsWithAnyWordAt(string lower, int startPos, string[] words)
        {
            for (int i = 0; i < words.Length; i++)
            {
                int candNext;
                bool candPause;
                if (TryMatchPhraseAt(lower, startPos, words[i], out candNext, out candPause))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool StartsWithAnyAbandonPhraseAt(string lower, int startPos)
        {
            int nextPos;
            bool pause;
            string matched;
            if (TryMatchAnyPhraseAt(lower, startPos, AbortAndReplaceMultiWordPhrases, out nextPos, out pause, out matched))
            {
                return true;
            }
            if (TryMatchAnyPhraseAt(lower, startPos, AbortAndReplaceSingleWordPhrases, out nextPos, out pause, out matched))
            {
                return true;
            }
            return false;
        }

        private static bool StartsWithAbortReplacementStarter(string lower, int startPos)
        {
            if (startPos < 0 || startPos >= lower.Length) return false;
            string tail = lower.Substring(startPos);

            for (int i = 0; i < ExplicitActionVerbStems.Length; i++)
            {
                if (tail.StartsWith(ExplicitActionVerbStems[i], StringComparison.Ordinal))
                {
                    return true;
                }
            }

            for (int i = 0; i < DirectAssistantVerbStems.Length; i++)
            {
                if (tail.StartsWith(DirectAssistantVerbStems[i], StringComparison.Ordinal))
                {
                    return true;
                }
            }

            for (int i = 0; i < DirectQuestionStarters.Length; i++)
            {
                if (tail.StartsWith(DirectQuestionStarters[i], StringComparison.Ordinal))
                {
                    return true;
                }
            }

            for (int i = 0; i < AbortReplacementFirstPersonVerbs.Length; i++)
            {
                if (tail.StartsWith(AbortReplacementFirstPersonVerbs[i], StringComparison.Ordinal))
                {
                    return true;
                }
            }

            int nextPos;
            bool pause;
            string matchedTrigger;
            if (TryMatchAnyPhraseAt(lower, startPos, QuickMemoryTriggerPhrases, out nextPos, out pause, out matchedTrigger))
            {
                return true;
            }

            // Polite replacement starters ("давай откроем ...", "лучше проверь ...", "просто открой ...")
            if (tail.StartsWith("давай ", StringComparison.Ordinal) ||
                tail.StartsWith("лучше ", StringComparison.Ordinal) ||
                tail.StartsWith("просто ", StringComparison.Ordinal) ||
                tail.StartsWith("можешь ", StringComparison.Ordinal) ||
                tail.StartsWith("сможешь ", StringComparison.Ordinal) ||
                tail.StartsWith("теперь ", StringComparison.Ordinal) ||
                tail.StartsWith("попробуй ", StringComparison.Ordinal))
            {
                return IsActionableCommand(tail) || LooksLikeDirectAssistantUtterance(tail);
            }

            return false;
        }

        private static string StripMatchingOuterQuotes(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            string s = text.Trim();
            while (s.Length >= 2)
            {
                char first = s[0];
                char last = s[s.Length - 1];
                bool matchedPair =
                    (first == '"' && last == '"') ||
                    (first == '\'' && last == '\'') ||
                    (first == '«' && last == '»') ||
                    (first == '`' && last == '`');
                if (!matchedPair) break;
                s = s.Substring(1, s.Length - 2).Trim();
            }
            return s;
        }

        private static int CountAlnumChars(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int count = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsLetterOrDigit(text[i]))
                {
                    count++;
                }
            }
            return count;
        }

        // v13: Classifies Russian continuation, dictation, and referential steering WITHOUT any 25-char length cap.
        // Returns true when heard contains continuation/dictation/referential phrasing OR when activeTaskGoal involves
        // prompt/chat/screenshot composition and heard is neither pure cancellation nor an unrelated standalone new task.
        internal static bool IsDictationOrContinuationSteering(string heard, string activeTaskGoal)
        {
            if (string.IsNullOrWhiteSpace(heard)) return false;

            string normalized = NormalizeNoisyRussianTranscript(heard);
            if (string.IsNullOrEmpty(normalized)) return false;
            if (IsLikelyAmbientNoiseTranscript(normalized)) return false;
            if (IsPromptEchoOrTimestampHallucination(normalized)) return false;
            if (IsPureCancellationNotSteering(normalized)) return false;

            // v14: Abandon-and-replace ("Ладно, забей, хрен на эту задачу. Открой Chrome.") MUST NEVER be swallowed as dictation steering!
            string abortReplacement;
            if (IsAbortAndReplaceTask(normalized, out abortReplacement) && !string.IsNullOrEmpty(abortReplacement))
            {
                return false;
            }

            if (IsExplicitStandaloneNewTask(normalized)) return false;

            string working = normalized;
            string wakeStripped;
            if (TryStripWakeWord(working, out wakeStripped) && wakeStripped.Length > 0)
            {
                working = wakeStripped;
            }

            string norm = NormalizePhrase(working);
            if (norm.Length == 0) return false;

            // Reject bare 1-2 word profanity venting with no action/steering value
            if (IsProfanityWithoutAction(working, true))
            {
                return false;
            }

            // v16: Transcripts starting with leading comma/continuation punctuation (", в котором GPT работал...")
            // ALWAYS classify as LIVE_STEERING, even when activeTaskGoal is not a compose goal.
            if (StartsWithContinuationPunctuation(normalized))
            {
                return true;
            }

            // 1. Explicit continuation / dictation / referential / relative phrasing (any length — NO 25-char cap!)
            if (ContainsContinuationOrDictationMarker(norm) || IsDictationHoldCommand(working))
            {
                return true;
            }

            // Hard stop + unrelated replacement command ("стоп, закрой всё" / "отмена, сделай другое") is not dictation steering
            if (IsHardStopReplacementWithoutContinuation(working))
            {
                return false;
            }

            // 2. Active prompt/chat/screenshot compose or attach goal: free-form dictated content steers active task
            //    as long as heard is neither pure cancel nor an unrelated standalone app/system command (checked above).
            if (IsComposeOrAttachTaskGoal(activeTaskGoal))
            {
                return true;
            }

            return false;
        }

        private static bool ContainsContinuationOrDictationMarker(string norm)
        {
            if (string.IsNullOrEmpty(norm)) return false;

            if (StartsWithRelativeOrContinuationClause(norm))
            {
                return true;
            }

            if (ContainsAnyStandalonePhrase(norm, ContinuationOrDictationPhrases))
            {
                return true;
            }

            for (int i = 0; i < ContinuationStarterPhrases.Length; i++)
            {
                string starter = ContinuationStarterPhrases[i];
                if (norm.Equals(starter, StringComparison.Ordinal) ||
                    norm.StartsWith(starter + " ", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool StartsWithContinuationPunctuation(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;

            string trimmed = StripMatchingOuterQuotes(text);
            if (trimmed.Length == 0) return false;

            char first = trimmed[0];
            if (first == ',' || first == ';' || first == ':' ||
                first == '\u2026' || first == '\u2014' || first == '\u2013')
            {
                return true;
            }

            if (trimmed.StartsWith("...", StringComparison.Ordinal))
            {
                return true;
            }

            if (first == '-' && trimmed.Length >= 2 && char.IsWhiteSpace(trimmed[1]))
            {
                return true;
            }

            return false;
        }

        private static bool StartsWithRelativeOrContinuationClause(string norm)
        {
            if (string.IsNullOrEmpty(norm)) return false;

            // Preserve standalone time queries ("который час", "который сейчас час")
            if (ContainsAnyStandalonePhrase(norm, StandaloneTimeDatePhrases) ||
                FindStandalonePhrase(norm, "который сейчас час") >= 0)
            {
                return false;
            }

            if (MatchesAnyNormalizedStarter(norm, RelativeOrContinuationStarters))
            {
                return true;
            }

            string[] tokens = norm.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) return false;

            int idx = 0;
            while (idx < tokens.Length && idx < 2 && RelativeContinuationLeadInFillers.Contains(tokens[idx]))
            {
                idx++;
                if (idx >= tokens.Length) return false;
                string tail = string.Join(" ", tokens, idx, tokens.Length - idx);
                if (MatchesAnyNormalizedStarter(tail, RelativeOrContinuationStarters))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool MatchesAnyNormalizedStarter(string norm, string[] starters)
        {
            for (int i = 0; i < starters.Length; i++)
            {
                string starter = starters[i];
                if (norm.Equals(starter, StringComparison.Ordinal) ||
                    norm.StartsWith(starter + " ", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsComposeOrAttachTaskGoal(string activeTaskGoal)
        {
            if (string.IsNullOrWhiteSpace(activeTaskGoal)) return false;

            string normGoal = NormalizePhrase(activeTaskGoal);
            if (normGoal.Length == 0) return false;

            for (int i = 0; i < ActiveComposeGoalStems.Length; i++)
            {
                if (ContainsStemAtWordStart(normGoal, ActiveComposeGoalStems[i]))
                {
                    return true;
                }
            }

            if (ContainsAnyStandalonePhrase(normGoal, ActiveComposeGoalPhrases))
            {
                return true;
            }

            return false;
        }

        private static bool ContainsNonNegatedStandalonePhrase(string norm, string[] phrases)
        {
            for (int i = 0; i < phrases.Length; i++)
            {
                int idx = FindStandalonePhrase(norm, phrases[i]);
                if (idx >= 0 && !IsNegatedBeforeIndex(norm, idx))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsNegatedBeforeIndex(string norm, int phraseIdx)
        {
            if (phraseIdx <= 0) return false;
            string prefix = norm.Substring(0, phraseIdx).TrimEnd(' ');
            if (prefix.Length == 0) return false;

            return EndsWithNormalizedPhrase(prefix, "не") ||
                   EndsWithNormalizedPhrase(prefix, "не смог") ||
                   EndsWithNormalizedPhrase(prefix, "не смогла") ||
                   EndsWithNormalizedPhrase(prefix, "не может") ||
                   EndsWithNormalizedPhrase(prefix, "не удалось") ||
                   EndsWithNormalizedPhrase(prefix, "не надо") ||
                   EndsWithNormalizedPhrase(prefix, "не нужно") ||
                   EndsWithNormalizedPhrase(prefix, "без");
        }

        private static bool StartsWithStandaloneWebSearchAfterFillers(string norm)
        {
            string trimmed = StripLeadingStandaloneFillers(norm);
            if (trimmed.Length == 0) return false;

            for (int i = 0; i < StandaloneWebSearchPrefixes.Length; i++)
            {
                if (trimmed.StartsWith(StandaloneWebSearchPrefixes[i], StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static string StripLeadingStandaloneFillers(string norm)
        {
            string[] tokens = norm.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int idx = 0;
            while (idx < tokens.Length && idx < 4 && StandaloneCommandLeadInFillers.Contains(tokens[idx]))
            {
                idx++;
            }
            if (idx >= tokens.Length) return string.Empty;
            if (idx == 0) return norm;
            return string.Join(" ", tokens, idx, tokens.Length - idx);
        }

        private static bool LooksLikeStandaloneAppCommand(string norm, int words)
        {
            if (words < 2 || words > 12) return false;

            string[] tokens = norm.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) return false;
            if (string.Equals(tokens[0], "нет", StringComparison.Ordinal) ||
                string.Equals(tokens[0], "не", StringComparison.Ordinal))
            {
                return false;
            }

            int idx = 0;
            while (idx < tokens.Length && idx < 4 && StandaloneCommandLeadInFillers.Contains(tokens[idx]))
            {
                idx++;
            }
            if (idx >= tokens.Length - 1) return false;

            string verb = tokens[idx];
            bool isLaunchVerb = IsStringInArray(verb, StandaloneAppLaunchVerbs);
            bool isCloseVerb = !isLaunchVerb && (tokens.Length <= 6) && IsStringInArray(verb, StandaloneAppCloseVerbs);
            if (!isLaunchVerb && !isCloseVerb) return false;

            string afterVerb = string.Join(" ", tokens, idx + 1, tokens.Length - (idx + 1));
            for (int i = 0; i < StandaloneAppTargets.Length; i++)
            {
                string target = StandaloneAppTargets[i];
                int relIdx = FindStandalonePhrase(afterVerb, target);
                if (relIdx < 0) continue;

                if (relIdx > 0)
                {
                    string beforeTarget = afterVerb.Substring(0, relIdx).TrimEnd(' ');
                    int lastSp = beforeTarget.LastIndexOf(' ');
                    string prevWord = (lastSp >= 0) ? beforeTarget.Substring(lastSp + 1) : beforeTarget;
                    if (StandaloneTargetDisqualifyingPrepositions.Contains(prevWord))
                    {
                        continue;
                    }
                }

                return true;
            }

            return false;
        }

        private static bool IsHardStopReplacementWithoutContinuation(string working)
        {
            string trailingCmd;
            if (!TrySplitStopAndCommand(working, out trailingCmd) || string.IsNullOrEmpty(trailingCmd))
            {
                return false;
            }

            string normWorking = NormalizePhrase(working);
            bool startsWithHardStop = false;
            for (int i = 0; i < HardStopSplitWords.Length; i++)
            {
                string sw = HardStopSplitWords[i];
                if (normWorking.StartsWith(sw + " ", StringComparison.Ordinal))
                {
                    startsWithHardStop = true;
                    break;
                }
            }
            if (!startsWithHardStop) return false;

            string normTrailing = NormalizePhrase(trailingCmd);
            return !ContainsContinuationOrDictationMarker(normTrailing) && !IsDictationHoldCommand(trailingCmd);
        }

        private static bool IsStringInArray(string value, string[] array)
        {
            for (int i = 0; i < array.Length; i++)
            {
                if (string.Equals(value, array[i], StringComparison.Ordinal))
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
