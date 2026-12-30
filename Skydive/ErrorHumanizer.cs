using System;
using System.Text;
using System.Text.RegularExpressions;

namespace DeskDiveTray
{
    internal static class ErrorHumanizer
    {
        private static readonly Regex HwndBracketRegex = new Regex(
            @"\[\s*hwnd\s*=[^\]]*\]",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string HumanizeToolError(string rawResult, string subjectLabel, string actionHint)
        {
            string low = (rawResult ?? string.Empty).ToLowerInvariant();
            string label = CleanSubjectLabel(subjectLabel);
            string action = CleanActionHint(actionHint);

            if (low.IndexOf("uipi_blocked_elevated_fg", StringComparison.Ordinal) >= 0)
            {
                return "Сейчас открыто окно с правами администратора, поэтому Windows не даёт переключиться поверх него. Нажмите на нужное окно в панели задач.";
            }

            if (low.IndexOf("uipi_blocked", StringComparison.Ordinal) >= 0)
            {
                return "Это окно запущено с правами администратора, поэтому Windows закрывает к нему автоматический доступ.";
            }

            if (low.IndexOf("verify_failed", StringComparison.Ordinal) >= 0 &&
                low.IndexOf("focus_existing", StringComparison.Ordinal) >= 0)
            {
                if (label.Length > 0)
                {
                    return "Окно «" + label + "» уже открыто, но Windows не вывела его на передний план. Нажмите на него в панели задач.";
                }
                return "Программа уже открыта, но Windows не вывела её на передний план. Нажмите на неё в панели задач.";
            }

            if (low.IndexOf("verify_failed", StringComparison.Ordinal) >= 0)
            {
                if (action.Length > 0 && label.Length > 0)
                {
                    return "Не получилось " + action + " окно «" + label + "». Скорее всего, оно свёрнуто в трей или ждёт ответа.";
                }
                if (label.Length > 0)
                {
                    return "Не получилось управлять окном «" + label + "». Скорее всего, оно свёрнуто в трей или ждёт ответа.";
                }
                if (action.Length > 0)
                {
                    return "Не получилось " + action + " окно. Скорее всего, оно свёрнуто в трей или ждёт ответа.";
                }
                return "Не получилось управлять окном. Скорее всего, оно свёрнуто в трей или ждёт ответа.";
            }

            if (low.IndexOf("backup_account_excluded", StringComparison.Ordinal) >= 0)
            {
                return "Резервный аккаунт защищён от случайного входа. Назовите его явно, если нужно войти именно в него.";
            }

            if (low.IndexOf("fill_vault_credential_blocked", StringComparison.Ordinal) >= 0)
            {
                return "Подстановка пароля остановлена правилами безопасности. Проверьте окно входа и повторите команду.";
            }

            if (low.IndexOf("account_not_found", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("vault_not_found", StringComparison.Ordinal) >= 0)
            {
                return "Нужный аккаунт не найден в сейфе. Добавьте его в «Настройках Skydive» в разделе «Мой ПК и аккаунты».";
            }

            if (low.IndexOf("open_app_blocked", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("policy_denied", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("blocked_browser_scheme", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("dangerous_browser_flag", StringComparison.Ordinal) >= 0)
            {
                return "Запуск этой программы закрыт правилами безопасности «Скайдайв».";
            }

            if (low.IndexOf("window_not_found", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("not_found", StringComparison.Ordinal) >= 0)
            {
                if (label.Length > 0)
                {
                    return "Не нашёл «" + label + "» среди открытых окон и программ.";
                }
                return "Не нашёл нужное окно или программу.";
            }

            if (low.IndexOf("single_monitor_only", StringComparison.Ordinal) >= 0)
            {
                return "Сейчас подключён 1 экран, поэтому перенести окно на второй монитор не получится.";
            }

            if (low.IndexOf("tab_index_gt_8_requires_click", StringComparison.Ordinal) >= 0)
            {
                return "По номеру открываются только вкладки с 1 по 8. Назовите нужную вкладку по имени.";
            }

            if (low.IndexOf("failed to set master", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("volume", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("mute", StringComparison.Ordinal) >= 0)
            {
                return "Не вышло изменить громкость. Проверьте активный вывод звука в параметрах Windows.";
            }

            if (low.IndexOf("unknown_hotkey", StringComparison.Ordinal) >= 0)
            {
                return "Не разобрал сочетание клавиш. Попробуйте сказать команду чуть иначе.";
            }

            if (low.IndexOf("overlay_disabled", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("overlay_unavailable", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("overlay_failed", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("annotate_screen", StringComparison.Ordinal) >= 0)
            {
                return "Экранные подсказки сейчас выключены. Нажмите правой кнопкой по панели и включите пункт «Экранные подсказки» в разделе «Расположение и вид»\u00A0— после этого появятся рамки и облачка.";
            }

            if (low.IndexOf("scroll_no_move", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("no_scrollable_pane", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("reading_scroll_failed", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("scroll_blocked", StringComparison.Ordinal) >= 0)
            {
                return "Эту область сейчас не прокрутить. Нажмите один раз внутри нужного чата или документа и повторите команду.";
            }

            if (low.IndexOf("read_screen_empty", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("ocr_empty", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("no_readable_text", StringComparison.Ordinal) >= 0)
            {
                return "На экране не нашлось читаемого текста. Откройте нужное окно с документом или перепиской на переднем плане и повторите запрос.";
            }

            return "Действие не сработало. Попробуйте повторить команду.";
        }

        public static string HumanizeApiError(string errorCode, bool isAsr)
        {
            string code = (errorCode ?? string.Empty).Trim().ToLowerInvariant();

            if (code.IndexOf("missing_api_key", StringComparison.Ordinal) >= 0)
            {
                return "Ключ доступа к ИИ ещё не добавлен. Откройте «Настройки Skydive» (значок шестерёнки на панели), чтобы добавить ключ или подключить подписку.";
            }

            if (code.IndexOf("401", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("403", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("unauthorized", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("forbidden", StringComparison.Ordinal) >= 0)
            {
                return "Сервис отклонил ключ доступа к ИИ. Проверьте ключ или добавьте запасной в «Настройках Skydive».";
            }

            if (code.IndexOf("rpd_exhausted", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("per_day", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("daily", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("quota_exhausted", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("all_providers_exhausted", StringComparison.Ordinal) >= 0)
            {
                return "Дневной лимит на 24\u00A0часа закончился. Откройте «Настройки Skydive», чтобы добавить второй ключ, другой сервис или подписку.";
            }

            if (code.IndexOf("provider_rotated", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("provider_failover", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("all_keys_cooldown", StringComparison.Ordinal) >= 0)
            {
                return "Основной канал сейчас занят, поэтому «Скайдайв» за 1\u00A0секунду переключился на запасной. Задача продолжается без паузы.";
            }

            if (code.IndexOf("circuit", StringComparison.Ordinal) >= 0)
            {
                return "Этот сервис временно на паузе после серии ошибок. «Скайдайв» автоматически использует запасной канал.";
            }

            if (code.IndexOf("cli_not_installed", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("cli_not_logged_in", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("cli_bridge", StringComparison.Ordinal) >= 0)
            {
                return "Подписка пока не готова к работе. Откройте «Настройки Skydive» и проверьте вход на вкладке подписок.";
            }

            if (code.IndexOf("429", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("rate_limit", StringComparison.Ordinal) >= 0)
            {
                return "Запросов стало слишком много. Подождите 10–15 секунд и повторите команду.";
            }

            if (code.IndexOf("503", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("overloaded", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("unavailable", StringComparison.Ordinal) >= 0)
            {
                return "Сервис сейчас перегружен. Подождите 5 секунд и повторите.";
            }

            if (code.IndexOf("ws_reconnect", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("ws_reconnecting", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("live_ws_reconnect", StringComparison.Ordinal) >= 0)
            {
                return isAsr
                    ? "Голосовая связь обновляется\u00A0— она вернётся через 2–3\u00A0секунды. Можно говорить дальше, фраза не пропадёт."
                    : "Быстрая связь обновляется, поэтому «Скайдайв» уже перешёл на запасной канал. Задача идёт дальше без паузы.";
            }

            if (code.IndexOf("ws_host_blocked", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("invalid_ws_host", StringComparison.Ordinal) >= 0)
            {
                return "Подключение к этому адресу закрыто правилами безопасности «Скайдайв». Разрешён только официальный сервер модели.";
            }

            if (code.IndexOf("websocket", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("live_ws", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("ws_closed", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("ws_error", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("ws_timeout", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("stream_closed", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("bidi", StringComparison.Ordinal) >= 0)
            {
                return isAsr
                    ? "Голосовая связь прервалась, уже переподключаюсь. Подождите 2–3\u00A0секунды и повторите фразу."
                    : "Быстрая связь прервалась, поэтому я перешёл на обычный режим. Продолжаю задачу с того же шага.";
            }

            if (code.IndexOf("timeout", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("timed out", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("запрос был прерван", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("запрос отменен", StringComparison.Ordinal) >= 0)
            {
                return isAsr
                    ? "Речь не успела распознаться вовремя. Проверьте интернет и повторите фразу."
                    : "Ответ не пришёл вовремя. Проверьте интернет и повторите команду.";
            }

            if (code.IndexOf("proxy", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("unreachable", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("nameresolution", StringComparison.Ordinal) >= 0)
            {
                return "Нет связи с сервером. Проверьте интернет и настройки сети.";
            }

            if (code.IndexOf("connection_reset", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("connectionclosed", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("keepalive", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("базовое соединение закрыто", StringComparison.Ordinal) >= 0)
            {
                return "Связь с сервером оборвалась, поэтому ответ не дошёл. Повторите команду.";
            }

            if (code.IndexOf("tls", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("ssl", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("securechannel", StringComparison.Ordinal) >= 0 ||
                code.IndexOf("trustfailure", StringComparison.Ordinal) >= 0)
            {
                return "Защищённая связь не установилась. Проверьте точное время Windows и параметры сети.";
            }

            return isAsr
                ? "Не вышло распознать речь. Проверьте интернет и повторите."
                : "Не вышло связаться с сервисом. Проверьте интернет и повторите.";
        }

        public static string HumanizeMicError(int winMmCode, string fallbackDetail)
        {
            if (winMmCode == 4)
            {
                return "Микрофон сейчас занят другой программой. Закройте её или выберите другое устройство ввода в Windows.";
            }

            if (winMmCode == 2 || winMmCode == 32)
            {
                return "Микрофон не найден. Подключите гарнитуру и проверьте устройства ввода в Windows.";
            }

            if (!string.IsNullOrEmpty(fallbackDetail))
            {
                string low = fallbackDetail.ToLowerInvariant();
                if (low.IndexOf("занят", StringComparison.Ordinal) >= 0 ||
                    low.IndexOf("allocated", StringComparison.Ordinal) >= 0 ||
                    low.IndexOf("in use", StringComparison.Ordinal) >= 0)
                {
                    return "Микрофон сейчас занят другой программой. Закройте её или выберите другое устройство ввода в Windows.";
                }
                if (low.IndexOf("не найден", StringComparison.Ordinal) >= 0 ||
                    low.IndexOf("nodriver", StringComparison.Ordinal) >= 0 ||
                    low.IndexOf("baddevice", StringComparison.Ordinal) >= 0 ||
                    low.IndexOf("no device", StringComparison.Ordinal) >= 0)
                {
                    return "Микрофон не найден. Подключите гарнитуру и проверьте устройства ввода в Windows.";
                }
            }

            return "Не вышло включить микрофон. Проверьте устройство ввода в параметрах звука Windows.";
        }

        public static string HumanizeDeadMic(string deviceName)
        {
            string clean = CleanDeviceName(deviceName);
            if (clean.Length > 0)
            {
                return "Микрофон «" + clean + "» включён, но звука нет уже 10 секунд. Проверьте кнопку отключения на гарнитуре или уровень в Windows.";
            }
            return "Микрофон включён, но звука нет уже 10 секунд. Проверьте кнопку отключения на гарнитуре или уровень в Windows.";
        }

        public static string HumanizeException(Exception ex)
        {
            if (ex == null)
            {
                return "Команда не сработала. Детали уже в журнале, попробуйте повторить ещё раз.";
            }
            return "Команда не сработала. Детали уже в журнале, попробуйте повторить ещё раз.";
        }

        public static string HumanizeEngineLimit(string kind)
        {
            string k = (kind ?? string.Empty).Trim().ToLowerInvariant();
            if (k == "loop_abort")
            {
                return "Действие не дало результата, поэтому я остановился. Уточните команду и попробуем снова.";
            }
            if (k == "degenerate")
            {
                return "Ответ пришёл неполным. Повторите команду ещё раз.";
            }
            if (k == "step_limit")
            {
                return "Задача заняла больше шагов, чем обычно, поэтому я остановился на полпути. Подскажите следующий шаг.";
            }
            return "Я остановил задачу. Уточните фразу или повторите команду.";
        }

        public static string HumanizeLiveWsStatus(string eventKind)
        {
            string k = (eventKind ?? string.Empty).Trim().ToLowerInvariant();
            if (k == "reconnecting")
            {
                return "Обновляю голосовую связь\u00A0— займёт 2–3\u00A0секунды.";
            }
            if (k == "reconnected")
            {
                return "Голосовая связь снова активна.";
            }
            if (k == "fallback")
            {
                return "Перешёл на обычный режим связи, задача идёт дальше без остановки.";
            }
            if (k == "closed")
            {
                return "Голосовая связь временно на паузе и сама включится при следующей вашей фразе.";
            }
            if (k == "offline")
            {
                return "Нет связи с сервером. Как только интернет вернётся, «Скайдайв» подключится сам.";
            }
            return "Обновляю связь с сервисом\u00A0— подождите 2–3\u00A0секунды.";
        }

        public static string HumanizeReadingScrollFeedback(string actionKind)
        {
            string k = (actionKind ?? string.Empty).Trim().ToLowerInvariant();
            if (k == "slower") return "Медленнее";
            if (k == "faster") return "Быстрее";
            if (k == "pause") return "Пауза";
            if (k == "resume") return "Листаю дальше";
            if (k == "reverse_up") return "Листаю вверх";
            if (k == "reverse_down") return "Листаю вниз";
            if (k == "stop") return "Остановил прокрутку";
            if (k == "reached_end") return "Дошёл до конца";
            if (k == "started") return "Плавно листаю";
            return "Листаю";
        }

        public static string HumanizeOverlayFeedback(string eventKind)
        {
            string k = (eventKind ?? string.Empty).Trim().ToLowerInvariant();
            if (k == "highlighted") return "Подсветил нужную область на экране на 5\u00A0секунд.";
            if (k == "callout_shown") return "Показал облачко с пояснением рядом с элементом.";
            if (k == "cleared") return "Убрал все отметки с экрана.";
            if (k == "disabled") return "Пункт «Экранные подсказки» выключен в разделе «Расположение и вид».";
            return "Обновил отметки на экране.";
        }

        public static string HumanizeProviderRotation(string fromProvider, string toProvider, string reason)
        {
            string toLabel = MapFriendlyProviderName(toProvider);
            string lowReason = (reason ?? string.Empty).Trim().ToLowerInvariant();

            if (toLabel.Length > 0)
            {
                if (lowReason.IndexOf("rpd", StringComparison.Ordinal) >= 0 ||
                    lowReason.IndexOf("quota", StringComparison.Ordinal) >= 0 ||
                    lowReason.IndexOf("429", StringComparison.Ordinal) >= 0 ||
                    lowReason.IndexOf("daily", StringComparison.Ordinal) >= 0)
                {
                    return "Лимит на прежнем ключе закончился, поэтому «Скайдайв» сразу переключился на " + toLabel + ".";
                }
                return "Основной канал сейчас недоступен, поэтому «Скайдайв» переключился на " + toLabel + ".";
            }

            if (lowReason.IndexOf("rpd", StringComparison.Ordinal) >= 0 ||
                lowReason.IndexOf("quota", StringComparison.Ordinal) >= 0 ||
                lowReason.IndexOf("daily", StringComparison.Ordinal) >= 0 ||
                lowReason.IndexOf("exhausted", StringComparison.Ordinal) >= 0)
            {
                return "Все активные ключи достигли дневного лимита. Откройте «Настройки Skydive», чтобы добавить запасной ключ или выбрать другой сервис.";
            }

            return "Переключаюсь на запасной канал связи, чтобы продолжить задачу без остановки.";
        }

        public static string HumanizeUpdateStatus(string statusKind, string version)
        {
            string k = (statusKind ?? string.Empty).Trim().ToLowerInvariant();
            string cleanVer = CleanVersionLabel(version);
            string verPhrase = cleanVer.Length > 0 ? ("v" + cleanVer) : "новую версию";

            if (k == "checking")
            {
                return "Проверяю, вышла ли свежая версия «Скайдайв»…";
            }
            if (k == "up_to_date")
            {
                return "У вас уже установлена последняя версия «Скайдайв».";
            }
            if (k == "available")
            {
                return "Вышла свежая версия " + verPhrase + ". Нажмите на плашку обновления, чтобы установить её в 1\u00A0клик.";
            }
            if (k == "downloading")
            {
                return "Загружаю обновление " + verPhrase + " в фоне\u00A0— займёт 5–10\u00A0секунд…";
            }
            if (k == "verifying")
            {
                return "Проверяю подлинность и целостность файлов обновления…";
            }
            if (k == "deferred_busy")
            {
                return "Дождусь окончания текущей задачи, а затем за 2\u00A0секунды начну установку обновления.";
            }
            if (k == "restarting")
            {
                return "Файлы проверены. Через 2\u00A0секунды перезапущу «Скайдайв» для завершения обновления…";
            }
            if (k == "installed")
            {
                return "«Скайдайв» обновился до версии " + verPhrase + ".";
            }
            if (k == "verify_failed")
            {
                return "Проверка файлов обновления не прошла, поэтому установка отменена. Прежняя версия продолжает работать.";
            }
            if (k == "download_failed")
            {
                return "Не вышло загрузить обновление. Проверьте интернет и попробуйте позже в «Настройках Skydive».";
            }
            if (k == "swap_failed")
            {
                return "Не вышло заменить файлы программы. Закройте лишние копии «Скайдайв» и попробуйте ещё раз.";
            }
            return "Сейчас не вышло проверить обновления. Попробуйте позже в «Настройках Skydive».";
        }

        private static string MapFriendlyProviderName(string rawProvider)
        {
            if (string.IsNullOrWhiteSpace(rawProvider)) return string.Empty;
            string low = SecurityPolicy.ScrubSecretsForLog(rawProvider).Trim().ToLowerInvariant();
            if (low.IndexOf("gemini", StringComparison.Ordinal) >= 0) return "запасной канал Gemini";
            if (low.IndexOf("openai", StringComparison.Ordinal) >= 0) return "запасной канал OpenAI";
            if (low.IndexOf("anthropic", StringComparison.Ordinal) >= 0) return "запасной канал Claude";
            if (low.IndexOf("openrouter", StringComparison.Ordinal) >= 0) return "запасной канал OpenRouter";
            if (low.IndexOf("claude_cli", StringComparison.Ordinal) >= 0 || low.IndexOf("claude", StringComparison.Ordinal) >= 0) return "локальную подписку Claude";
            if (low.IndexOf("codex_cli", StringComparison.Ordinal) >= 0 || low.IndexOf("codex", StringComparison.Ordinal) >= 0) return "локальную подписку Codex";
            if (low.IndexOf("custom", StringComparison.Ordinal) >= 0 || low.IndexOf("ollama", StringComparison.Ordinal) >= 0) return "локальную модель ИИ";
            return string.Empty;
        }

        private static string CleanVersionLabel(string version)
        {
            if (string.IsNullOrWhiteSpace(version)) return string.Empty;
            string raw = version.Trim();
            if (raw.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                raw = raw.Substring(1).Trim();
            }
            var sb = new StringBuilder(24);
            for (int i = 0; i < raw.Length && sb.Length < 24; i++)
            {
                char c = raw[i];
                if ((c >= '0' && c <= '9') || c == '.' || c == '-')
                {
                    sb.Append(c);
                }
            }
            return sb.ToString().Trim('.');
        }

        private static string CleanSubjectLabel(string rawLabel)
        {
            if (string.IsNullOrWhiteSpace(rawLabel)) return string.Empty;

            string safe = SecurityPolicy.SanitizeWindowDescForLog(rawLabel);
            safe = HwndBracketRegex.Replace(safe, string.Empty).Trim();
            if (safe.Length == 0) return string.Empty;

            string low = safe.ToLowerInvariant();
            if (low.IndexOf("verify_failed", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("uipi_blocked", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("error:", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("http_", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("peak_rms", StringComparison.Ordinal) >= 0)
            {
                return string.Empty;
            }

            if (safe.Length > 64)
            {
                safe = safe.Substring(0, 64).Trim();
            }
            return safe.Trim('"', '\'', '«', '»', ' ');
        }

        private static string CleanActionHint(string actionHint)
        {
            if (string.IsNullOrWhiteSpace(actionHint)) return string.Empty;
            string s = SecurityPolicy.ScrubSecretsForLog(actionHint).Trim();
            if (s.Length == 0 || s.Length > 48) return string.Empty;

            string low = s.ToLowerInvariant();
            if (low.IndexOf("verify_failed", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("uipi_", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("error:", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("hwnd=", StringComparison.Ordinal) >= 0)
            {
                return string.Empty;
            }

            // Map internal English action tokens to natural Russian infinitives
            if (low == "minimize") return "свернуть";
            if (low == "maximize") return "развернуть";
            if (low == "restore" || low == "reopen_tab") return "восстановить";
            if (low == "close" || low == "close_tab") return "закрыть";
            if (low == "focus" || low == "focus_browser" || low == "activate" ||
                low == "switch_tab" || low == "next_tab" || low == "prev_tab" ||
                low == "tab_index" || low == "back" || low == "forward")
            {
                return "переключить";
            }
            if (low == "open_app" || low == "open_url" || low == "open" ||
                low == "launch" || low == "new_tab" || low == "search")
            {
                return "открыть";
            }
            if (low == "reload" || low == "refresh") return "обновить";
            if (low == "move" || low == "move_monitor" || low == "next_monitor" ||
                low == "prev_monitor" || low == "snap_left" || low == "snap_right")
            {
                return "переместить";
            }
            if (low == "scroll" || low == "drag_scroll" || low == "reading_scroll")
            {
                return "прокрутить";
            }
            if (low == "annotate_screen" || low == "highlight" || low == "callout")
            {
                return "подсветить";
            }
            if (low == "read_screen_text")
            {
                return "прочитать";
            }
            if (low == "fill_vault_credential")
            {
                return "подставить данные";
            }
            if (low == "type_text")
            {
                return "ввести текст";
            }
            if (low == "click")
            {
                return "нажать";
            }

            // Reject any unmapped ASCII/snake_case technical identifier so it never leaks into Russian UI
            bool hasCyrillic = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if ((c >= 'А' && c <= 'я') || c == 'Ё' || c == 'ё')
                {
                    hasCyrillic = true;
                    break;
                }
            }
            if (!hasCyrillic)
            {
                return string.Empty;
            }

            return s;
        }

        private static string CleanDeviceName(string deviceName)
        {
            if (string.IsNullOrWhiteSpace(deviceName)) return string.Empty;
            string s = SecurityPolicy.ScrubSecretsForLog(deviceName).Trim();
            if (s.Length == 0) return string.Empty;

            // Defensively extract pure device name if caller accidentally passed a pre-formatted dead-mic sentence
            string low = s.ToLowerInvariant();
            if (low.IndexOf("peak_rms", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("не передаёт звук", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("не передает звук", StringComparison.Ordinal) >= 0)
            {
                int openQ = s.IndexOf('«');
                int closeQ = (openQ >= 0) ? s.IndexOf('»', openQ + 1) : -1;
                if (openQ >= 0 && closeQ > openQ + 1)
                {
                    s = s.Substring(openQ + 1, closeQ - openQ - 1).Trim();
                }
                else
                {
                    return string.Empty;
                }
            }

            if (s.IndexOf("peak_rms", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("(код ", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder(Math.Min(s.Length, 80));
            for (int i = 0; i < s.Length && sb.Length < 80; i++)
            {
                char c = s[i];
                if (c < 0x20 || c == '«' || c == '»') continue;
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }
    }
}
