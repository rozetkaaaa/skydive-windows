# Skydive для Windows 11 — голосовой ИИ-помощник для ПК

Нативный голосовой и визуальный помощник для Windows 11. Он работает в системном трее как независимый процесс, занимает около 75–95 МБ памяти, быстро закрывает короткие команды, терпит паузы на раздумье при длинной диктовке и ведёт сложные задачи через несколько окон без зависаний.

> **English summary:** Native Windows 11 voice and vision desktop assistant (`.NET Framework 4.8`, zero runtime bloat) with independent Job-Object-breaking startup (`ProcessDetacher` via Explorer COM + optional Windows AutoStart), zero-truncation Obsidian HUD (`460–600 px` wrapped context cards, single unified HITL pause card, `×` & `Esc` dismiss), local Procedural Skill Memory (`procedural_skills.json`, `< 1 ms` BM25 playbook retrieval with automatic `<user_text>` privacy stripping), semantic dictation pause tolerance (`120 s` recording, `2.2–2.8 s` thinking-pause grace, verbatim prompt transfer), Antigravity `Queued Messages` queue control, adaptive `1.5–2.0 s` Gemini hedging + hot Codex CLI standby, empty-by-default Per-User Personal Knowledge Base, DPAPI Credential Vault, and SHA-256 verified auto-updates.

---

## Что нового в Skydive v16

- **Полная независимость от IDE и терминалов (`ProcessDetacher`).** При запуске из VS Code, Antigravity, Cursor, терминала или через `Launch_DeskDive.bat` Skydive автоматически выходит из родительского Windows Job Object через Desktop Explorer COM (`explorer.exe`). Закройте IDE или консоль — помощник спокойно останется в трее. По желанию можно включить тихий автозапуск вместе с Windows прямо в настройках.
- **Читаемый интерфейс без обрезаний и зависших «Миссий 1/2».** Мелкие обрезанные плашки ушли в прошлое. На экране теперь одна аккуратная карточка шириной 460–600 px с полным переносом вашей команды и шагов, плюс кнопка `×` и закрытие по `Esc`. При паузе на 2FA или пароль показывается одна янтарная карточка без дублей. Но если агент завершил шаг со статусом `blocked`, задача и интерфейс сразу очищаются, поэтому старый план больше не мешает следующим командам.
- **Умная диктовка без обрывов и перефразирования.** Лимит непрерывной речи вырос до 120 секунд. Когда вы надиктовываете длинный промпт и задумываетесь на пару секунд, Skydive ждёт (`2.2–2.8 с` тишины вместо преждевременной отправки), зато короткие команды по-прежнему уходят без задержки. Продолжения вроде «, в котором GPT работал…» приклеиваются к текущей задаче, поэтому текст промпта передаётся дословно.
- **Очередь сообщений в ИИ-чатах.** Агент различает, когда сообщение в Antigravity или другом чате ушло в `Queued Messages` и ещё не в работе, не путает очередь с генерацией и умеет отправить промпт из очереди в обработку по вашей команде.
- **Локальное запоминание частых алгоритмов (`ProceduralSkillMemory`).** Успешные повторяющиеся сценарии сохраняются локально (по умолчанию база пустая, поиск за `< 1 мс`), поэтому в следующий раз они проходят за 2–3 шага вместо десяти. Личные тексты диктовки сворачиваются в `<user_text>`, а пароли и API-ключи вырезаются ещё до записи на диск.
- **Быстрее отклик моделей.** Снижен порог подстраховки Gemini (`1.5 с` для быстрых и `2.0 с` для сложных шагов) с автоматическим выводом быстрого победителя на первое место, а для Codex CLI заранее прогревается резервный процесс. Простые команды вроде «О'кей, зайди в AntiGravity теперь» срабатывают локально за `< 1 мс` и не тормозятся из-за фонового чата.

---

## Быстрый старт на Windows 11 x64

1. Скачайте архив из [GitHub Releases](https://github.com/rozetkaaaa/skydive-windows/releases/latest) или с [зеркала Cloudflare](https://skydive-releases.seryak-license-control.workers.dev/).
2. Распакуйте в любую папку (например, `C:\Apps\Skydive`) и запустите `DeskDiveTray.exe` (или `Launch_DeskDive.bat`).
3. Кликните правой кнопкой по значку в трее (или по капсуле) и откройте **«Настройки AI, ключи и обновления…»**:
   - во вкладке **«ИИ и ключи»** выберите режим **«Гибрид (Flash + Codex)»** и добавьте ключи Gemini, OpenAI, Anthropic, OpenRouter или адрес локальной Ollama;
   - во вкладке **«CLI-подписки»** подключите `OpenAI Codex CLI` или `Claude Code CLI` по своей подписке;
   - во вкладке **«Профиль и База»** нажмите **«Сканировать ПК»**, опишите свои клоны программ и контакты, затем нажмите **«Собрать базу ИИ»** (пароли вносите в отдельный DPAPI-сейф; выученные алгоритмы хранятся там же и очищаются одной кнопкой).
4. Горячие клавиши:
   - `Ctrl + Alt + Space` — включить или выключить микрофон;
   - `Ctrl + Alt + K` — открыть текстовый ввод;
   - `Esc` — закрыть карточку статуса или ответа.

---

## Сборка из исходников

Нужна Windows 10 или 11 x64. Код собирается штатным `.NET Framework 4.8` (`csc.exe`) без NuGet и лишних SDK:

```bat
Build_Skydive.bat
```

Сборка идёт со строгими флагами (`/platform:x64 /warn:4 /warnaserror+`) и создаёт `DeskDiveTray.exe` вместе с `DeskDiveTray.exe.config` для чёткого текста на High-DPI экранах.

Запуск встроенных автотестов (более 230 проверок по всем модулям, включая изолированный прогон базы знаний и живой тест выхода из Job Object):

```powershell
$env:DESKDIVE_ALLOW_CLI_TESTS = "1"
.\DeskDiveTray.exe --test-v16
.\DeskDiveTray.exe --test-kb-local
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

- Личная база (`%APPDATA%\DeskDive\personal_kb.json`) и выученные алгоритмы (`%APPDATA%\DeskDive\procedural_skills.json`) пусты при первом запуске и хранятся только локально. Все ключи API (`provider_vault.dpapi`) и пароли (`account_credentials.dpapi`) шифруются через Windows DPAPI под вашу учётку и никогда не попадают в логи или промпты.
- Автозапуск Windows проверяет реальный локальный `.exe` и блокирует сетевые UNC-пути, скрипты и NTFS-симлинки.
- Данные с экрана, из истории и из сохранённых алгоритмов закрыты одноразовыми nonce-метками с защитой от поддельных тегов.
- Агент не читает `.dpapi`, `personal_kb.json`, `procedural_skills.json`, `.env`, `.pem`, `.key`, `credentials.json` и `.git-credentials`, не трогает порт `:9222` и вводит пароли через `SendInput` только по вашей прямой команде.
- Обновление работает без телеметрии, сверяет SHA-256 хеш файла до замены и хранит резервную копию `.bak`.

---

## Лицензия

[MIT](LICENSE)
