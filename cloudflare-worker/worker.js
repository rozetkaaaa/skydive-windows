/**
 * Skydive for Windows 11 — Cloudflare Edge Release Mirror & Manifest Service
 * Zero-secret stateless Worker: serves / (landing page), /manifest.json,
 * /download/latest/:file (302 to GitHub Release), and /mirror/latest/:file (streaming proxy).
 */

const GITHUB_REPO = "rozetkaaaa/skydive-windows";
const WORKER_ORIGIN = "https://skydive-releases.seryak-license-control.workers.dev";
const SHA256_RE = /^[0-9a-f]{64}$/;

const RELEASE = Object.freeze({
  version: "16.0.0",
  tag: "v16.0.0",
  publishedAt: "2026-12-29T16:32:30Z",
  releaseNotesRu: "Skydive v16.0.0: полная независимость от AntiGravity/IDE/терминалов (ProcessDetacher через Desktop Explorer COM + опциональный автозапуск Windows с защитой HKCU), читаемый Obsidian HUD без обрезаний и зависших «Миссий 1/2» (карточка 460-600 px с полным переносом команды/шагов/правок, единая янтарная карточка паузы 2FA без дублей, закрытие × и Esc), умная диктовка до 120 с с терпимостью к паузам на раздумье (2.2-2.8 с) и дословной передачей промпта, работа с очередью Queued Messages в AntiGravity, локальная память частых алгоритмов ProceduralSkillMemory (<1 мс поиск, сворачивание личного текста в <user_text> и очистка секретов) и ускоренный отклик (хедж Gemini 1.5/2.0 с + прогретый резерв Codex CLI + локальный FastPath <1 мс).",
  releaseNotesEn: "Skydive v16.0.0: Full process independence from Antigravity/IDEs/terminals (ProcessDetacher via Explorer COM + hardened HKCU AutoStart), zero-truncation Obsidian HUD eliminating stuck Mission 1/2 pills (460-600px wrapped context card, unified single HITL 2FA pause card, × and Esc dismiss), 120s smart dictation pause tolerance (2.2-2.8s thinking grace, verbatim prompt transfer), Antigravity Queued Messages handling, local ProceduralSkillMemory (<1ms BM25 playbook retrieval with <user_text> privacy stripping & secret scrubbing), and faster response latency (1.5/2.0s adaptive Gemini hedging + hot Codex standby + <1ms FastPath).",
  assets: Object.freeze({
    "DeskDiveTray.exe": Object.freeze({
      sha256: "0222e76984b8123712e0462c8bb0454636e6d2fa4aad9479282b08946bf5e2c7",
      sizeBytes: Number("2528256") || 0,
      contentType: "application/vnd.microsoft.portable-executable",
    }),
    "DeskDiveTray.exe.config": Object.freeze({
      sha256: "7dd3fcea32bb52ca778c1dc4adef760e282f6486ccba2326c7ed270011e748a6",
      sizeBytes: Number("372") || 0,
      contentType: "application/xml; charset=utf-8",
    }),
    "Skydive-v16.0.0-win-x64.zip": Object.freeze({
      sha256: "4a33e0de6072bbf2356b0f7d1ba9c825cc897af16c5bdc22089673563689173b",
      sizeBytes: Number("941064") || 0,
      contentType: "application/zip",
    }),
    "SHA256SUMS.txt": Object.freeze({
      sha256: "940f01f95100d421024a02aef70c74b002423d7ffd8fb3938fe504741bc5badb",
      sizeBytes: Number("267") || 0,
      contentType: "text/plain; charset=utf-8",
    }),
  }),
});

function isReleaseStamped() {
  if (!RELEASE.publishedAt || RELEASE.publishedAt.includes("__")) return false;
  const exe = RELEASE.assets["DeskDiveTray.exe"];
  const cfg = RELEASE.assets["DeskDiveTray.exe.config"];
  const zip = RELEASE.assets["Skydive-v16.0.0-win-x64.zip"];
  return (
    SHA256_RE.test(exe.sha256) &&
    exe.sizeBytes > 0 &&
    SHA256_RE.test(cfg.sha256) &&
    cfg.sizeBytes > 0 &&
    SHA256_RE.test(zip.sha256) &&
    zip.sizeBytes > 0
  );
}

function safeDecodeSegment(raw) {
  try {
    return decodeURIComponent(raw);
  } catch {
    return null;
  }
}

function githubAssetUrl(fileName) {
  return `https://github.com/${GITHUB_REPO}/releases/download/${RELEASE.tag}/${encodeURIComponent(fileName)}`;
}

function workerDownloadUrl(fileName) {
  return `${WORKER_ORIGIN}/download/latest/${encodeURIComponent(fileName)}`;
}

function workerMirrorUrl(fileName) {
  return `${WORKER_ORIGIN}/mirror/latest/${encodeURIComponent(fileName)}`;
}

function buildManifest() {
  const exe = RELEASE.assets["DeskDiveTray.exe"];
  const cfg = RELEASE.assets["DeskDiveTray.exe.config"];
  const zip = RELEASE.assets["Skydive-v16.0.0-win-x64.zip"];

  return {
    schema_version: 1,
    version: RELEASE.version,
    tag: RELEASE.tag,
    published_at: RELEASE.publishedAt,
    release_notes_ru: RELEASE.releaseNotesRu,
    release_notes_en: RELEASE.releaseNotesEn,
    source_url: `https://github.com/${GITHUB_REPO}/releases/tag/${RELEASE.tag}`,
    exe_download_url: workerMirrorUrl("DeskDiveTray.exe"),
    exe_sha256: exe.sha256,
    exe_size_bytes: exe.sizeBytes,
    config_download_url: workerMirrorUrl("DeskDiveTray.exe.config"),
    config_sha256: cfg.sha256,
    zip_download_url: workerDownloadUrl("Skydive-v16.0.0-win-x64.zip"),
    zip_sha256: zip.sha256,
    zip_size_bytes: zip.sizeBytes,
    files: [
      {
        name: "DeskDiveTray.exe",
        size: exe.sizeBytes,
        sha256: exe.sha256,
        urls: [
          workerMirrorUrl("DeskDiveTray.exe"),
          githubAssetUrl("DeskDiveTray.exe"),
        ],
      },
      {
        name: "DeskDiveTray.exe.config",
        size: cfg.sizeBytes,
        sha256: cfg.sha256,
        urls: [
          workerMirrorUrl("DeskDiveTray.exe.config"),
          githubAssetUrl("DeskDiveTray.exe.config"),
        ],
      },
      {
        name: "Skydive-v16.0.0-win-x64.zip",
        size: zip.sizeBytes,
        sha256: zip.sha256,
        urls: [
          workerDownloadUrl("Skydive-v16.0.0-win-x64.zip"),
          githubAssetUrl("Skydive-v16.0.0-win-x64.zip"),
        ],
      },
    ],
  };
}

function formatBytes(bytes) {
  if (!Number.isFinite(bytes) || bytes <= 0) return "—";
  if (bytes < 1024) return `${bytes} B`;
  const kb = bytes / 1024;
  if (kb < 1024) return `${kb.toFixed(1)} KB`;
  return `${(kb / 1024).toFixed(2)} MB`;
}

function escapeHtml(value) {
  return String(value ?? "")
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/"/g, "&quot;");
}

function renderLandingHtml() {
  const zip = RELEASE.assets["Skydive-v16.0.0-win-x64.zip"];
  const exe = RELEASE.assets["DeskDiveTray.exe"];
  const repoUrl = `https://github.com/${GITHUB_REPO}`;
  const releaseUrl = `${repoUrl}/releases/tag/${RELEASE.tag}`;
  const zipHref = workerDownloadUrl("Skydive-v16.0.0-win-x64.zip");
  const exeHref = workerMirrorUrl("DeskDiveTray.exe");

  return `<!DOCTYPE html>
<html lang="ru">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1" />
  <title>Skydive v${escapeHtml(RELEASE.version)} — Голосовой ИИ-ассистент для Windows 11</title>
  <meta name="description" content="Нативный голосовой и визуальный ИИ-ассистент для Windows 11 с потоковой речью, пулом API-ключей, клик-сквозным оверлеем и SHA-256 автообновлением." />
  <meta name="color-scheme" content="dark" />
  <style>
    :root {
      --bg: #0a0c12;
      --bg-elevated: #121622;
      --bg-card: #161b29;
      --border: #242c40;
      --border-strong: #34405c;
      --text: #f3f6fc;
      --text-muted: #9aa7c0;
      --accent: #2dd49a;
      --accent-hover: #3be0a7;
      --accent-ink: #071f17;
      --emerald: #34d399;
      --emerald-bg: rgba(52, 211, 153, 0.12);
      --radius-lg: 18px;
      --radius-md: 12px;
      --mono: ui-monospace, "Cascadia Code", "JetBrains Mono", Consolas, monospace;
      --sans: "Segoe UI Variable", "Segoe UI", system-ui, -apple-system, sans-serif;
    }
    * { box-sizing: border-box; }
    html, body {
      margin: 0;
      padding: 0;
      background: radial-gradient(900px 460px at 18% -10%, rgba(45, 212, 154, 0.14), transparent 65%),
                  radial-gradient(760px 420px at 88% 0%, rgba(56, 189, 248, 0.08), transparent 62%),
                  var(--bg);
      color: var(--text);
      font-family: var(--sans);
      line-height: 1.55;
      -webkit-font-smoothing: antialiased;
    }
    a { color: inherit; }
    .shell {
      max-width: 1040px;
      margin: 0 auto;
      padding: 28px 20px 64px;
    }
    header {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 16px;
      padding-bottom: 24px;
      border-bottom: 1px solid var(--border);
    }
    .brand {
      display: inline-flex;
      align-items: center;
      gap: 12px;
      font-weight: 700;
      letter-spacing: -0.02em;
      font-size: 1.05rem;
      text-decoration: none;
    }
    .brand-mark {
      width: 34px;
      height: 34px;
      border-radius: 10px;
      background: linear-gradient(145deg, #2dd49a, #0e9f76);
      display: grid;
      place-items: center;
      box-shadow: 0 8px 22px rgba(45, 212, 154, 0.24);
    }
    .header-actions {
      display: flex;
      align-items: center;
      gap: 10px;
      flex-wrap: wrap;
    }
    .lang-group {
      display: inline-flex;
      padding: 3px;
      border-radius: 10px;
      background: var(--bg-elevated);
      border: 1px solid var(--border);
    }
    .lang-btn {
      border: 0;
      background: transparent;
      color: var(--text-muted);
      font: inherit;
      font-size: 0.85rem;
      font-weight: 600;
      padding: 6px 11px;
      border-radius: 7px;
      cursor: pointer;
    }
    .lang-btn[aria-pressed="true"] {
      background: var(--border);
      color: var(--text);
    }
    .ghost-link {
      display: inline-flex;
      align-items: center;
      gap: 8px;
      padding: 8px 13px;
      border-radius: 10px;
      border: 1px solid var(--border);
      background: var(--bg-elevated);
      font-size: 0.88rem;
      font-weight: 600;
      text-decoration: none;
    }
    .ghost-link:hover { border-color: var(--border-strong); }

    .hero {
      padding: 44px 0 32px;
      display: grid;
      grid-template-columns: minmax(0, 1.25fr) minmax(0, 0.9fr);
      gap: 28px;
      align-items: start;
    }
    @media (max-width: 820px) {
      .hero { grid-template-columns: 1fr; padding-top: 30px; }
    }
    .pill {
      display: inline-flex;
      align-items: center;
      gap: 8px;
      padding: 6px 12px;
      border-radius: 999px;
      background: var(--emerald-bg);
      color: var(--emerald);
      font-size: 0.82rem;
      font-weight: 600;
      border: 1px solid rgba(52, 211, 153, 0.28);
    }
    h1 {
      margin: 16px 0 14px;
      font-size: clamp(1.95rem, 4vw, 2.8rem);
      line-height: 1.12;
      letter-spacing: -0.03em;
    }
    .lead {
      margin: 0 0 24px;
      color: var(--text-muted);
      font-size: 1.04rem;
      max-width: 58ch;
    }
    .cta-row {
      display: flex;
      flex-wrap: wrap;
      gap: 12px;
      align-items: center;
    }
    .btn-primary {
      display: inline-flex;
      align-items: center;
      gap: 10px;
      padding: 13px 20px;
      border-radius: var(--radius-md);
      background: var(--accent);
      color: var(--accent-ink);
      font-weight: 700;
      font-size: 0.96rem;
      text-decoration: none;
      box-shadow: 0 10px 26px rgba(45, 212, 154, 0.28);
    }
    .btn-primary:hover { background: var(--accent-hover); }
    .btn-secondary {
      display: inline-flex;
      align-items: center;
      gap: 8px;
      padding: 12px 16px;
      border-radius: var(--radius-md);
      border: 1px solid var(--border-strong);
      background: var(--bg-elevated);
      color: var(--text);
      font-weight: 600;
      font-size: 0.92rem;
      text-decoration: none;
    }
    .btn-secondary:hover { background: var(--bg-card); }

    .verify-card {
      background: var(--bg-card);
      border: 1px solid var(--border);
      border-radius: var(--radius-lg);
      padding: 20px;
    }
    .verify-title {
      font-size: 0.82rem;
      text-transform: uppercase;
      letter-spacing: 0.08em;
      color: var(--text-muted);
      margin: 0 0 12px;
      font-weight: 700;
    }
    .meta-row {
      display: flex;
      justify-content: space-between;
      gap: 12px;
      padding: 8px 0;
      border-bottom: 1px solid var(--border);
      font-size: 0.9rem;
    }
    .meta-row:last-of-type { border-bottom: 0; }
    .meta-key { color: var(--text-muted); }
    .meta-val { font-weight: 600; font-family: var(--mono); font-size: 0.84rem; }
    .hash-box {
      margin-top: 14px;
      padding: 12px;
      border-radius: 10px;
      background: var(--bg);
      border: 1px solid var(--border);
    }
    .hash-head {
      display: flex;
      justify-content: space-between;
      align-items: center;
      margin-bottom: 6px;
      font-size: 0.78rem;
      color: var(--text-muted);
    }
    .copy-btn {
      border: 1px solid var(--border-strong);
      background: var(--bg-elevated);
      color: var(--text);
      border-radius: 7px;
      padding: 4px 9px;
      font-size: 0.76rem;
      font-weight: 600;
      cursor: pointer;
    }
    .hash-code {
      display: block;
      font-family: var(--mono);
      font-size: 0.76rem;
      word-break: break-all;
      color: #c9d5ec;
    }

    .grid {
      margin-top: 24px;
      display: grid;
      grid-template-columns: repeat(3, minmax(0, 1fr));
      gap: 16px;
    }
    @media (max-width: 820px) {
      .grid { grid-template-columns: 1fr; }
    }
    .feature {
      background: var(--bg-elevated);
      border: 1px solid var(--border);
      border-radius: var(--radius-lg);
      padding: 20px;
    }
    .feature h2 {
      margin: 0 0 8px;
      font-size: 1.02rem;
      letter-spacing: -0.01em;
    }
    .feature p {
      margin: 0;
      color: var(--text-muted);
      font-size: 0.92rem;
    }

    .notes {
      margin-top: 24px;
      background: var(--bg-elevated);
      border: 1px solid var(--border);
      border-radius: var(--radius-lg);
      padding: 20px 22px;
    }
    .notes h2 {
      margin: 0 0 8px;
      font-size: 1rem;
    }
    .notes p {
      margin: 0;
      color: var(--text-muted);
      font-size: 0.93rem;
    }
    footer {
      margin-top: 40px;
      padding-top: 20px;
      border-top: 1px solid var(--border);
      display: flex;
      flex-wrap: wrap;
      justify-content: space-between;
      gap: 12px;
      color: var(--text-muted);
      font-size: 0.85rem;
    }
    footer a { text-decoration: none; border-bottom: 1px solid var(--border-strong); }
    [data-lang="en"] { display: none; }
    html[data-ui-lang="en"] [data-lang="ru"] { display: none; }
    html[data-ui-lang="en"] [data-lang="en"] { display: revert; }
  </style>
</head>
<body>
  <div class="shell">
    <header>
      <a class="brand" href="/">
        <span class="brand-mark" aria-hidden="true">
          <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="#071f17" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round">
            <path d="M12 2L2 19h20L12 2z"></path>
            <path d="M12 9v5"></path>
          </svg>
        </span>
        <span>Skydive for Windows 11</span>
      </a>
      <div class="header-actions">
        <div class="lang-group" role="group" aria-label="Language">
          <button class="lang-btn" id="btn-ru" type="button" aria-pressed="true">RU</button>
          <button class="lang-btn" id="btn-en" type="button" aria-pressed="false">EN</button>
        </div>
        <a class="ghost-link" href="${escapeHtml(repoUrl)}" rel="noopener">GitHub</a>
        <a class="ghost-link" href="/manifest.json">
          <span data-lang="ru">Манифест JSON</span>
          <span data-lang="en">manifest.json</span>
        </a>
      </div>
    </header>

    <main>
      <section class="hero">
        <div>
          <span class="pill">
            <span data-lang="ru">Релиз v${escapeHtml(RELEASE.version)} · SHA-256 проверен</span>
            <span data-lang="en">Release v${escapeHtml(RELEASE.version)} · SHA-256 Verified</span>
          </span>
          <h1 data-lang="ru">Голосовое и визуальное управление Windows 11 без задержек</h1>
          <h1 data-lang="en">Real-time voice and vision control for Windows 11</h1>
          <p class="lead" data-lang="ru">
            Нативный ассистент на .NET Framework 4.8 в системном трее: понимает живые правки во время работы,
            переключается между вашими ключами Gemini, OpenAI, Anthropic, OpenRouter, Ollama и CLI-подписками,
            подсвечивает элементы поверх окон и обновляется в один клик.
          </p>
          <p class="lead" data-lang="en">
            Native .NET Framework 4.8 tray assistant with live voice steering, encrypted Windows key pool
            (Gemini, OpenAI, Anthropic, OpenRouter, Ollama, and official Claude Code / Codex CLI bridges),
            click-through visual highlights, and SHA-256 verified auto-updates.
          </p>
          <div class="cta-row">
            <a class="btn-primary" href="${escapeHtml(zipHref)}">
              <svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
                <path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"></path>
                <polyline points="7 10 12 15 17 10"></polyline>
                <line x1="12" y1="15" x2="12" y2="3"></line>
              </svg>
              <span data-lang="ru">Скачать архив Windows x64 (${escapeHtml(formatBytes(zip.sizeBytes))})</span>
              <span data-lang="en">Download Windows x64 ZIP (${escapeHtml(formatBytes(zip.sizeBytes))})</span>
            </a>
            <a class="btn-secondary" href="${escapeHtml(exeHref)}">
              <span data-lang="ru">Только DeskDiveTray.exe (${escapeHtml(formatBytes(exe.sizeBytes))})</span>
              <span data-lang="en">Standalone DeskDiveTray.exe (${escapeHtml(formatBytes(exe.sizeBytes))})</span>
            </a>
            <a class="btn-secondary" href="${escapeHtml(releaseUrl)}" rel="noopener">
              <span data-lang="ru">Релиз на GitHub</span>
              <span data-lang="en">GitHub Release</span>
            </a>
          </div>
        </div>

        <aside class="verify-card" aria-label="Release verification">
          <p class="verify-title" data-lang="ru">Паспорт сборки</p>
          <p class="verify-title" data-lang="en">Build Integrity</p>
          <div class="meta-row">
            <span class="meta-key" data-lang="ru">Версия</span>
            <span class="meta-key" data-lang="en">Version</span>
            <span class="meta-val">v${escapeHtml(RELEASE.version)}</span>
          </div>
          <div class="meta-row">
            <span class="meta-key" data-lang="ru">Дата публикации</span>
            <span class="meta-key" data-lang="en">Published</span>
            <span class="meta-val">${escapeHtml(RELEASE.publishedAt)}</span>
          </div>
          <div class="meta-row">
            <span class="meta-key" data-lang="ru">Платформа</span>
            <span class="meta-key" data-lang="en">Platform</span>
            <span class="meta-val">Windows 10/11 x64 (.NET 4.8)</span>
          </div>
          <div class="hash-box">
            <div class="hash-head">
              <span>DeskDiveTray.exe · SHA-256</span>
              <button class="copy-btn" type="button" data-copy="${escapeHtml(exe.sha256)}">
                <span data-lang="ru">Копировать</span>
                <span data-lang="en">Copy</span>
              </button>
            </div>
            <code class="hash-code">${escapeHtml(exe.sha256)}</code>
          </div>
          <div class="hash-box">
            <div class="hash-head">
              <span data-lang="ru">Архив ZIP · SHA-256</span>
              <span data-lang="en">ZIP Archive · SHA-256</span>
              <button class="copy-btn" type="button" data-copy="${escapeHtml(zip.sha256)}">
                <span data-lang="ru">Копировать</span>
                <span data-lang="en">Copy</span>
              </button>
            </div>
            <code class="hash-code">${escapeHtml(zip.sha256)}</code>
          </div>
        </aside>
      </section>

      <section class="grid">
        <article class="feature">
          <h2 data-lang="ru">Пул ключей и мульти-провайдер</h2>
          <h2 data-lang="en">Multi-Provider Key Pool</h2>
          <p data-lang="ru">Локальное шифрование в хранилище Windows, мгновенное переключение при лимите 429, автоматический подбор умной модели и официальные мосты к Claude Code CLI и Codex CLI.</p>
          <p data-lang="en">Local Windows DPAPI encryption, instant failover on HTTP 429, automatic smart model selection, and official local bridges to Claude Code CLI and Codex CLI.</p>
        </article>
        <article class="feature">
          <h2 data-lang="ru">Точное зрение в браузерах</h2>
          <h2 data-lang="en">Browser Body OCR &amp; Click Snap</h2>
          <p data-lang="ru">Принудительный RU+EN OCR тела Chrome, Edge и Electron-окон, 64 неперекрывающие метки и автодоводка курсора по тексту кнопки перед кликом.</p>
          <p data-lang="en">Forced bilingual RU+EN body OCR inside Chrome, Edge, and Electron apps, 64 non-occluding Set-of-Marks badges, and target-text crop snapping before clicking.</p>
        </article>
        <article class="feature">
          <h2 data-lang="ru">Клик-сквозной оверлей и автообновление</h2>
          <h2 data-lang="en">Click-Through Overlay &amp; Auto-Update</h2>
          <p data-lang="ru">Неоновые рамки, круги и облачка поверх окон без кражи фокуса, плюс тихая фоновая проверка релизов с проверкой SHA-256 и безопасным откатом.</p>
          <p data-lang="en">Focus-free highlight frames, circles, and callout bubbles over any window, paired with background SHA-256 verified updates and automatic .bak rollback.</p>
        </article>
      </section>

      <section class="notes">
        <h2 data-lang="ru">Что нового в v${escapeHtml(RELEASE.version)}</h2>
        <h2 data-lang="en">Release Notes — v${escapeHtml(RELEASE.version)}</h2>
        <p data-lang="ru">${escapeHtml(RELEASE.releaseNotesRu)}</p>
        <p data-lang="en">${escapeHtml(RELEASE.releaseNotesEn)}</p>
      </section>
    </main>

    <footer>
      <span data-lang="ru">Skydive · Лицензия MIT · Ноль телеметрии</span>
      <span data-lang="en">Skydive · MIT License · Zero telemetry</span>
      <span>
        <a href="${escapeHtml(repoUrl)}" rel="noopener">
          <span data-lang="ru">Репозиторий на GitHub</span>
          <span data-lang="en">GitHub Repository</span>
        </a> ·
        <a href="/manifest.json">
          <span data-lang="ru">Манифест обновлений</span>
          <span data-lang="en">Auto-Updater Manifest</span>
        </a>
      </span>
    </footer>
  </div>

  <script>
    (function () {
      var root = document.documentElement;
      var ruBtn = document.getElementById("btn-ru");
      var enBtn = document.getElementById("btn-en");
      function setLang(lang) {
        root.setAttribute("data-ui-lang", lang);
        root.setAttribute("lang", lang);
        ruBtn.setAttribute("aria-pressed", lang === "ru" ? "true" : "false");
        enBtn.setAttribute("aria-pressed", lang === "en" ? "true" : "false");
      }
      ruBtn.addEventListener("click", function () { setLang("ru"); });
      enBtn.addEventListener("click", function () { setLang("en"); });
      document.querySelectorAll("[data-copy]").forEach(function (btn) {
        btn.addEventListener("click", function () {
          var val = btn.getAttribute("data-copy") || "";
          if (navigator.clipboard && val) {
            navigator.clipboard.writeText(val).then(function () {
              var isEn = root.getAttribute("data-ui-lang") === "en";
              var prev = btn.innerHTML;
              btn.textContent = isEn ? "Copied" : "Скопировано";
              setTimeout(function () { btn.innerHTML = prev; }, 1400);
            });
          }
        });
      });
    })();
  </script>
</body>
</html>`;
}

export default {
  async fetch(request) {
    try {
      if (request.method !== "GET" && request.method !== "HEAD") {
        return Response.json(
          { error: "method_not_allowed" },
          { status: 405, headers: { Allow: "GET, HEAD" } }
        );
      }

      const url = new URL(request.url);
      const path = url.pathname;

      if (path === "/" || path === "/index.html") {
        const html = renderLandingHtml();
        return new Response(request.method === "HEAD" ? null : html, {
          status: 200,
          headers: {
            "Content-Type": "text/html; charset=utf-8",
            "Cache-Control": "public, max-age=120, stale-while-revalidate=600",
            "X-Content-Type-Options": "nosniff",
            "X-Frame-Options": "DENY",
            "Referrer-Policy": "no-referrer",
            "Content-Security-Policy":
              "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'",
          },
        });
      }

      if (path === "/manifest.json") {
        if (!isReleaseStamped()) {
          return Response.json(
            { error: "release_manifest_unstamped" },
            {
              status: 503,
              headers: {
                "Cache-Control": "no-store",
                "X-Content-Type-Options": "nosniff",
              },
            }
          );
        }
        const body = JSON.stringify(buildManifest(), null, 2);
        return new Response(request.method === "HEAD" ? null : body, {
          status: 200,
          headers: {
            "Content-Type": "application/json; charset=utf-8",
            "Cache-Control": "public, max-age=120, stale-while-revalidate=600",
            "X-Content-Type-Options": "nosniff",
            "Referrer-Policy": "no-referrer",
          },
        });
      }

      if (path === "/health") {
        return Response.json(
          { ok: true, version: RELEASE.version, tag: RELEASE.tag, stamped: isReleaseStamped() },
          { headers: { "Cache-Control": "no-store", "X-Content-Type-Options": "nosniff" } }
        );
      }

      const downloadPrefix = "/download/latest/";
      if (path.startsWith(downloadPrefix)) {
        const fileName = safeDecodeSegment(path.slice(downloadPrefix.length));
        if (fileName === null) {
          return Response.json(
            { error: "bad_request" },
            { status: 400, headers: { "X-Content-Type-Options": "nosniff" } }
          );
        }
        if (!Object.prototype.hasOwnProperty.call(RELEASE.assets, fileName)) {
          return Response.json(
            { error: "asset_not_found" },
            { status: 404, headers: { "X-Content-Type-Options": "nosniff" } }
          );
        }
        return new Response(null, {
          status: 302,
          headers: {
            Location: githubAssetUrl(fileName),
            "Cache-Control": "public, max-age=120",
            "X-Content-Type-Options": "nosniff",
          },
        });
      }

      const mirrorPrefix = "/mirror/latest/";
      if (path.startsWith(mirrorPrefix)) {
        const fileName = safeDecodeSegment(path.slice(mirrorPrefix.length));
        if (fileName === null) {
          return Response.json(
            { error: "bad_request" },
            { status: 400, headers: { "X-Content-Type-Options": "nosniff" } }
          );
        }
        if (!Object.prototype.hasOwnProperty.call(RELEASE.assets, fileName)) {
          return Response.json(
            { error: "asset_not_found" },
            { status: 404, headers: { "X-Content-Type-Options": "nosniff" } }
          );
        }
        const asset = RELEASE.assets[fileName];
        const upstream = await fetch(githubAssetUrl(fileName), {
          method: request.method,
          redirect: "follow",
          headers: { "User-Agent": "Skydive-Release-Mirror/16.0.0" },
          cf: { cacheTtl: 600, cacheEverything: true },
        });
        if (!upstream.ok) {
          if (upstream.body) {
            try {
              await upstream.body.cancel();
            } catch {
              // ignore stream cancel errors
            }
          }
          return Response.json(
            { error: "upstream_unavailable", status: upstream.status },
            { status: 502, headers: { "X-Content-Type-Options": "nosniff" } }
          );
        }
        const headers = new Headers();
        headers.set("Content-Type", asset.contentType);
        const contentLength = upstream.headers.get("Content-Length");
        if (contentLength) headers.set("Content-Length", contentLength);
        headers.set("Content-Disposition", `attachment; filename="${fileName}"`);
        headers.set("Cache-Control", "public, max-age=600, stale-while-revalidate=3600");
        headers.set("X-Content-Type-Options", "nosniff");
        headers.set("X-Skydive-Sha256", asset.sha256);
        return new Response(request.method === "HEAD" ? null : upstream.body, {
          status: 200,
          headers,
        });
      }

      return Response.json(
        { error: "not_found" },
        { status: 404, headers: { "X-Content-Type-Options": "nosniff" } }
      );
    } catch (error) {
      const message = error instanceof Error ? error.message : "unknown_error";
      console.error(JSON.stringify({ event: "worker_error", message }));
      return Response.json(
        { error: "internal_error" },
        { status: 500, headers: { "X-Content-Type-Options": "nosniff" } }
      );
    }
  },
};
