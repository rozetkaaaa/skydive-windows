# Skydive для Windows 11 — голосовой ИИ-помощник для ПК

Нативный голосовой и визуальный помощник для Windows 11. Он работает в системном трее, занимает 75–95 МБ памяти, мгновенно закрывает короткие команды, слушает правки на ходу и спокойно ведёт длинные задачи через несколько окон.

> **English summary:** Native Windows 11 voice and vision desktop assistant (`.NET Framework 4.8`, zero runtime bloat) with a persistent Long-Horizon Mission Engine (subgoal state machine, HITL 2FA/login checkpoints & resume, deterministic chat queue/busy/draft analytics, interruptible `wait_for_ui` & pure-sleep shell preemption, Verify-Before-Done anti-hallucination gate, Step-N mid-task provider failover continuity), Hybrid Fast+Deep routing (Gemini Flash/Lite + OpenAI Codex CLI & Claude Code CLI), Tier-0 local FastPath, empty-by-default Per-User Personal Knowledge Base, Zero-Plaintext-in-LLM DPAPI Credential Vault, and SHA-256 verified auto-updates.

---

## Что нового в Skydive v15

- **План длинных задач (`MissionPlanner`).** Большие поручения на несколько шагов и окон (прочитать текст в одном окне, зайти в аккаунт в Chrome, включить 2FA и перенести ключ в CRM в Opera GX) делятся на понятный список этапов с бейджем прямо над капсулой (`Миссия 2/4 · …`). Если сайт ждёт пароль, код 2FA или капчу, Skydive ставит миссию на паузу на 15 минут и держит янтарную карточку на экране. Но даже если по пути попросить сделать мелкое дело вроде «закрой окно», план не слетит: скажите «готово» или «я подтвердил вход, дальше сам» — и агент продолжит с нужного шага.
- **Мягкие подсказки голосом без сброса задачи.** Если вы говорите условие по ходу дела («Если что-то непонятно, напиши агенту…», «На крайний случай попробуй…»), Skydive не бросает текущий шаг и не переписывает цель. Он просто кладёт подсказку в план миссии. А вот срочные правки («он ещё в очереди», «не туда кликнул») сразу меняют ход шага, и явная отмена («ладно, забей, открой Chrome») так же быстро переключает задачу.
- **Прерываемое ожидание `wait_for_ui` вместо долгих пауз.** Новый инструмент ждёт смены экрана, выхода из очереди или нужной фразы, но просыпается на голос за 15–50 мс. Если модель по привычке вызовет `Start-Sleep` в PowerShell, Skydive перехватит его без запуска `powershell.exe`.
- **Честный контроль ИИ-чатов и защита от выдумок.** На каждом кадре локальный разбор за `< 1 мс` видит баннеры очереди (`Queued Messages`, `в очереди`, `Waiting on subagents`), черновик в поле ввода и хеш хвоста ленты. Поэтому агент больше не может сказать «отправил и получил ответ», пока запрос реально стоит в очереди или текст в чате не обновился.
- **Передача контекста при смене модели на полпути.** Когда посреди длинной задачи у Codex CLI кончается квота и ход уходит в Gemini, Skydive передаёт список уже сделанных шагов и состояние плана прямо на том же шаге до генерации ответа. А фильтр дублей не даёт напечатать один и тот же промпт второй раз.

---

## Быстрый старт на Windows 11 x64

1. Скачайте архив из [GitHub Releases](https://github.com/rozetkaaaa/skydive-windows/releases/latest) или с [зеркала Cloudflare](https://skydive-releases.seryak-license-control.workers.dev/).
2. Распакуйте в любую папку (например, `C:\Apps\Skydive`) и запустите `DeskDiveTray.exe`.
3. Кликните правой кнопкой по значку в трее (или по капсуле) и откройте **«Настройки AI, ключи и обновления…»**:
   - во вкладке **«ИИ и ключи»** выберите режим **«Гибрид (Flash + Codex)»** и добавьте ключи Gemini, OpenAI, Anthropic, OpenRouter или адрес локальной Ollama;
   - во вкладке **«CLI-подписки»** подключите `OpenAI Codex CLI` или `Claude Code CLI` по своей подписке;
   - во вкладке **«Профиль и База»** нажмите **«Сканировать ПК»**, опишите свои клоны программ и нужные контакты, затем нажмите **«Собрать базу ИИ»** (пароли лучше вносить прямо в форму сейфа).
4. Горячие клавиши:
   - `Ctrl + Alt + Space` — включить или выключить микрофон;
   - `Ctrl + Alt + K` — открыть текстовый ввод.

---

## Сборка из исходников

Нужна Windows 10 или 11 x64. Код собирается штатным `.NET Framework 4.8` (`csc.exe`) без NuGet и лишних SDK:

```bat
Build_Skydive.bat
```

Сборка идёт со строгими флагами (`/platform:x64 /warn:4 /warnaserror+`) и создаёт `DeskDiveTray.exe` вместе с `DeskDiveTray.exe.config` для чёткого текста на High-DPI экранах.

Запуск встроенных автотестов (более 190 проверок по всем модулям):

```powershell
$env:DESKDIVE_ALLOW_CLI_TESTS = "1"
.\DeskDiveTray.exe --test-v15
.\DeskDiveTray.exe --test-v14
.\DeskDiveTray.exe --test-v13
.\DeskDiveTray.exe --test-v12-gates
.\DeskDiveTray.exe --test-v11-gates
.\DeskDiveTray.exe --test-v10-gates
.\DeskDiveTray.exe --test-ux
```

---

## Приватность и защита данных

- Личная база (`%APPDATA%\DeskDive\personal_kb.json`) пуста при первом запуске и лежит только на диске. Все ключи API (`provider_vault.dpapi`) и пароли (`account_credentials.dpapi`) шифруются через Windows DPAPI под вашу учётку и сразу попадают в фильтр очистки логов.
- Данные с экрана и из истории закрыты одноразовыми nonce-метками с защитой от поддельных тегов.
- Агент не читает `.dpapi`, `personal_kb.json`, `.env`, `.pem`, `.key`, `credentials.json` и `.git-credentials`, не трогает порт `:9222` и вводит пароли через `SendInput` только по вашей прямой команде.
- Обновление работает без телеметрии, сверяет SHA-256 хеш файла до замены и хранит копию `.bak`.

---

## Лицензия

[MIT](LICENSE)
