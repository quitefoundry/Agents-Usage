# Agents Usage

![Latest release](https://img.shields.io/github/v/release/quitefoundry/agents-usage?style=flat-square)
![Total downloads](https://img.shields.io/github/downloads/quitefoundry/agents-usage/total?style=flat-square)
![License](https://img.shields.io/github/license/quitefoundry/agents-usage?style=flat-square)

A lightweight, native **Windows 11 taskbar tray app** (`Agents.exe`) for monitoring AI coding subscriptions, rate-limit windows, prepaid balances, 30-day spend sparklines, and local models — all from a clean Fluent Design flyout anchored to your taskbar.

<p align="center">
  <a href="https://github.com/quitefoundry/agents-usage/releases/latest">
    <img src="https://img.shields.io/badge/Download_Latest-GitHub_Releases-2da44e?style=for-the-badge&logo=github" alt="Download Latest Release" />
  </a>
  &nbsp;&nbsp;
  <a href="https://github.com/quitefoundry/agents-usage/releases/latest/download/Agents.exe">
    <img src="https://img.shields.io/badge/Direct_Download-Agents.exe_(~341_KB)-0969da?style=for-the-badge&logo=windows11" alt="Direct Download Agents.exe" />
  </a>
</p>

> **Always download from the [Latest Release](https://github.com/quitefoundry/agents-usage/releases/latest) (`v1.0.2+`).** If you previously downloaded `v1.0.0` or `v1.0.1`, download **`v1.0.2`** once manually to get the settings/theme persistence fix and the reliable `60 s` 1-click updater for all future updates.
>
> **Smart App Control notice:** Direct GitHub builds are currently **unsigned** (if Windows 11 **Smart App Control** is set to **On**, use the Microsoft-signed **Microsoft Store** version once live, or build locally from source with `.\build.ps1`).

> **App or plugin?** Technically it is a standalone native Windows 11 **desktop tray app** (Utilities / Developer Tools) that also discovers and renders drop-in JSON **plugins** placed in `%LOCALAPPDATA%\Agents\usage\`.

<p align="center">
  <img src="docs/screenshot-dark.png" alt="Agents Usage — Dark Mode" width="340" />
  &nbsp;&nbsp;&nbsp;
  <img src="docs/screenshot-light.png" alt="Agents Usage — Light Mode" width="340" />
</p>

## Highlights

- **Single ~341 KB Executable — Zero External Dependencies:** Compiles with the `.NET Framework 4.8` compiler built into Windows 11 (`csc.exe`) with an embedded multi-size robot icon (`16–256 px`). Uses built-in `dwmapi.dll` (rounded corners & dark/light borders), `winsqlite3.dll` (read-only local SQLite scanning), and DPAPI (`ProtectedData`, `CurrentUser`) for encrypted credential storage.
- **Clean Usage Bars & Spend Sparklines:**
  - `Session` / `Weekly` / `Monthly` meters (`34%` label, `5 px` rounded track, foreground fill turning coral-red at `>= 90%`, rendered immediately with zero lag).
  - Model-scoped allowances (e.g., `Opus Weekly`, `Auto models`, `Named models`) rendered as vertical tick markers on the matching window's bar.
  - Expired limit windows automatically reset to `0%` with empty countdowns.
  - Prepaid balance fuel gauges (urgent at `<= 10%` remaining) and 30-day spend sparklines (with per-day cost + token tooltips).
  - Free `resetCredits` caption beneath limit rows and rotating hero summary stats (`tokens this week`, `tokens today`, `most used model`, `busiest day`, `prompts`, `sessions`).
- **Windows 11 Dark / Light Auto-Sync:** Defaults to `System (Windows Auto)` reading `AppsUseLightTheme` and `SystemUsesLightTheme` and reacting live to `UserPreferenceChanged` — updating the flyout, DWM border, context menu, vector provider icons, and taskbar tray icon automatically.
- **Sleep / Wake, Crash & Startup Resilience:**
  - Global exception handlers keep the tray alive and log secret-free summaries (capped at 2 KB) to `%LOCALAPPDATA%\Agents\last-error.txt`.
  - Handles Windows suspend/resume (`4 s` post-wake refresh for Wi-Fi), desktop unlock, and clean shutdown on logoff/reboot.
  - **Start with Windows** toggle in the tray menu is off unless enabled, runs with no admin rights (`HKCU\...\Run`), and auto-heals its path if you move `Agents.exe`.
- **Built-in Version & 1-Click Updater:** Shows the current version (`v1.0.2`) subtly beside the hero title. Microsoft Store installs auto-update silently through the Store. Standalone GitHub builds check `quitefoundry/agents-usage` once every 24h (or manually from the tray menu) and show a clickable **`· Update vX.Y.Z`** link that downloads `Agents.exe`, verifies its SHA-256 against `SHA256SUMS.txt`, swaps in place, and restarts automatically. Zero telemetry.
- **Multi-Account & Launch Mode Parity:**
  - Unlimited accounts per multi-account provider (`claude`, `codex`, `grok`, `agy`, `openrouter`), drag-to-reorder, inline rename, default star (`★`), and isolated `--user-data-dir` desktop profiles for secondary Claude/Codex accounts.
  - Per-account `launch-modes.json` remembers whether each account last launched Desktop GUI or Windows Terminal.
- **Auto-Install Missing CLIs (with Non-Admin UAC Fallback):** Attempts user-scope install first; if permissions are required on a standard account, triggers Windows' native UAC `RunAs` prompt, refreshes `PATH`, and launches sign-in.
- **`Edit AGENTS.md` & *Make something cool*:** Syncs `%USERPROFILE%\.agents\AGENTS.md` and Windows 11 starter skills (`Theme`, `Plugin`, `App`, `Game`) to all installed agent harnesses (backing up differing files as `.bak`).
- **Strict Least Privilege:** Embedded `app.manifest` (`asInvoker`, `uiAccess="false"`, Per-Monitor V2 DPI), session-scoped `Local\` mutex/events, DPAPI-encrypted secrets, HTTPS-only URL checks, path-traversal guards, and zero tampering with other processes. See [SECURITY.md](SECURITY.md) for the full security & privacy policy.

## Supported Providers (22 + Local + Drop-In Plugins)

| Category | Providers |
|---|---|
| **Subscriptions (Live Limits)** | Gemini / Antigravity (`agy`), Claude Code (`claude`), Codex (`codex`), GitHub Copilot (`copilot`), Cursor (`cursor`), Grok (`grok`), Grok Bot (`grokbot`), Synthetic (`synthetic`), Z.ai (`zai`), MiniMax (`minimax`), Ollama Cloud (`ollama`), OpenCode Go (`opencode`), Kimi (`kimi`), Muse (`muse`) |
| **Pay As You Go / Credits** | OpenRouter (`openrouter`, incl. `/activity` 30-day sparkline), DeepSeek (`deepseek`), Fireworks (`fireworks`, 30-day UTC spend + monthly cap), Kimchi (`kimchi`) |
| **Local History / Sessions** | Hermes (`hermes`), Devin (`devin`), Mistral Vibe (`vibe`), Qwen Code (`qwen`) |
| **Local Models & Extensibility** | Ollama (`127.0.0.1:11434`), LM Studio (`127.0.0.1:1234`), Drop-in JSON plugins (`%LOCALAPPDATA%\Agents\usage\*.json`) |

See [ARCHITECTURE.md](ARCHITECTURE.md) for every provider's exact folders, environment variables, API endpoints, security model, token calculation formula, and code-signing instructions.

## Measured Performance (Windows 11)

- **Binary size:** `~341 KB` single `.exe`
- **Idle in tray (hidden, after trim):** **`3.8 MB` working set** (`54.5 MB` private commit, `663` handles, `0.47 s` startup CPU) — the WPF card tree is cleared whenever the flyout closes and the OS trims unused pages
- **Open flyout:** **`70.4 MB` working set** (`89 MB` private commit, `909` handles, `0.70 s` cumulative CPU)
- **Polling:** `15 s` probe cache, `15 min` default refresh (`3 min` when near limit, `30 s` on transport retry), `250 ms` debounced `FileSystemWatcher` on `%LOCALAPPDATA%\Agents\usage\`.

## Download, Where to Keep It & Run

Always grab files from the **[Latest Release](https://github.com/quitefoundry/agents-usage/releases/latest)** page:

| Download | What's inside | Best for |
|---|---|---|
| **`Agents.exe`** | Single portable app (`~341 KB`) | Most users who just want the tray app quickly |
| **`AgentsUsage-vX.Y.Z-win-x64.zip`** | `Agents.exe` + `skills\` + docs | Users who also want the 4 *Make something cool* starter skills synced automatically |
| **`SHA256SUMS.txt`** | SHA-256 checksums | Verifying downloads manually (`Get-FileHash .\Agents.exe -Algorithm SHA256`) |

### Recommended Folder Setup (Not Your Configs)
Put the app in its **own writable folder** — **not** `Downloads\` and **not** `C:\Program Files\`:

```text
C:\Users\<you>\Apps\AgentsUsage\
  ├── Agents.exe
  └── skills\        (only if you extracted the .zip)
```

- **Why a dedicated folder?** It won't get accidentally deleted when you clear `Downloads\`.
- **Why a writable user folder (not `Program Files`)?** The 1-click updater needs permission to replace `Agents.exe` in place without asking for Administrator rights.
- **If you downloaded `Agents.exe` alone:** Move `Agents.exe` into `C:\Users\<you>\Apps\AgentsUsage\` and double-click it.
- **If you downloaded the `.zip`:** Extract the entire `.zip` into `C:\Users\<you>\Apps\AgentsUsage\` keeping `Agents.exe` and `skills\` side by side, then double-click `Agents.exe`.
- *(Your settings, theme choice, cache, and DPAPI-encrypted accounts live separately in `%LOCALAPPDATA%\Agents\`, so moving or updating `Agents.exe` never wipes them.)*

### Quick Steps (First Run)
1. Download **`Agents.exe`** (or the `.zip`) from the **[Latest Release](https://github.com/quitefoundry/agents-usage/releases/latest)**.
2. Place it in **`C:\Users\<you>\Apps\AgentsUsage\`**.
3. Double-click **`Agents.exe`** (if SmartScreen shows *"Windows protected your PC"*, click **More info → Run anyway**).
4. Optional: right-click the tray robot icon → **Start with Windows** *(no admin needed; auto-heals if you later move the folder)*.

### Or Build From Source

```powershell
# Compile bin\Agents.exe using built-in Windows 11 csc.exe (zero NuGet/SDK installs)
powershell -ExecutionPolicy Bypass -File .\build.ps1

# Run in the Windows 11 taskbar tray
.\bin\Agents.exe --open

# Preview the full multi-subscription UI with sample data
.\bin\Agents.exe --demo

# Apply a custom theme from %LOCALAPPDATA%\Agents\themes\<slug>\
.\bin\Agents.exe --theme tokyo-night
```

## Smart App Control & Code Signing

Locally compiled or unsigned `.exe` files show as **`NotSigned`**. If Windows 11 **Smart App Control** is set to **On (`Enforce`)**, it blocks unsigned executables that lack Microsoft cloud reputation. Use the Microsoft-signed **Microsoft Store** build (once published), build locally with `.\build.ps1`, or sign releases with a trusted certificate — see [ARCHITECTURE.md](ARCHITECTURE.md#7-code-signing-for-smart-app-control).

## How Updates Work

Updates depend on where you installed **Agents Usage** from:

| Where you got it | How updates happen | What you need to do |
|---|---|---|
| **Microsoft Store** | Automatic differential update in the background via the Microsoft Store app | **Nothing** — settings and accounts in `%LOCALAPPDATA%\Agents\` stay intact |
| **GitHub `Agents.exe`** | Checks `releases/latest` at most once every 24h (or via tray menu **Check for updates**). Shows a Windows notification and **`· Update vX.Y.Z`** inside the app. | Click the notification (or **`· Update vX.Y.Z`**) → **Yes**. It downloads `Agents.exe` + `SHA256SUMS.txt`, verifies SHA-256, swaps in place, and restarts automatically |
| **GitHub `.zip`** | Same **1-click updater** updates `Agents.exe` inside your extracted folder (`skills\` is only re-downloaded if you want updated starter skill files) | Same as `Agents.exe` — click **Yes** to update automatically |

- **On `v1.0.0` or `v1.0.1`?** Download **`v1.0.2`** manually once from **[Latest Release](https://github.com/quitefoundry/agents-usage/releases/latest)** — `v1.0.0` didn't have the 1-click updater yet, and `v1.0.1` had a short `8 s` download timeout that could cancel on cold GitHub CDN connections.
- **Download counter:** Tracked automatically by GitHub Releases (no custom server or telemetry) and shown in the badge at the top of this README.

---

## Credits & Inspiration

Inspired by the AI agents panel in [Omarchy](https://github.com/omacom/omarchy). Rebuilt independently as a native Windows 11 desktop tray application under [`quitefoundry/agents-usage`](https://github.com/quitefoundry/agents-usage). Licensed under the [MIT License](LICENSE).
