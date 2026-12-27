# Agents Usage

![Latest release](https://img.shields.io/github/v/release/quitefoundry/agents-usage?style=flat-square)
![Total downloads](https://img.shields.io/github/downloads/quitefoundry/agents-usage/total?style=flat-square)
![License](https://img.shields.io/github/license/quitefoundry/agents-usage?style=flat-square)

A lightweight, native **Windows 11 taskbar tray app** (`Agents.exe`) for monitoring AI coding subscriptions, rate-limit windows, prepaid balances, 30-day spend sparklines, and local models — all from a clean Fluent Design flyout anchored to your taskbar.

> **App or plugin?** Technically it is a standalone native Windows 11 **desktop tray app** (Utilities / Developer Tools) that also discovers and renders drop-in JSON **plugins** placed in `%LOCALAPPDATA%\Agents\usage\`.

<p align="center">
  <img src="docs/screenshot-dark.png" alt="Agents Usage — Dark Mode" width="340" />
  &nbsp;&nbsp;&nbsp;
  <img src="docs/screenshot-light.png" alt="Agents Usage — Light Mode" width="340" />
</p>

## Highlights

- **Single ~329 KB Executable — Zero External Dependencies:** Compiles with the `.NET Framework 4.8` compiler built into Windows 11 (`csc.exe`) with an embedded multi-size robot icon (`16–256 px`). Uses built-in `dwmapi.dll` (rounded corners & dark/light borders), `winsqlite3.dll` (read-only local SQLite scanning), and DPAPI (`ProtectedData`, `CurrentUser`) for encrypted credential storage.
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

- **Binary size:** `~329 KB` single `.exe`
- **Idle in tray (hidden, after trim):** **`3.8 MB` working set** (`54.5 MB` private commit, `663` handles, `0.47 s` startup CPU) — the WPF card tree is cleared whenever the flyout closes and the OS trims unused pages
- **Open flyout:** **`70.4 MB` working set** (`89 MB` private commit, `909` handles, `0.70 s` cumulative CPU)
- **Polling:** `15 s` probe cache, `15 min` default refresh (`3 min` when near limit, `30 s` on transport retry), `250 ms` debounced `FileSystemWatcher` on `%LOCALAPPDATA%\Agents\usage\`.

## Download, Build & Run

- **Download:** Grab the latest `Agents.exe` (or `AgentsUsage-v1.0.2-win-x64.zip`) and `SHA256SUMS.txt` from [GitHub Releases](https://github.com/quitefoundry/agents-usage/releases). Verify integrity with `Get-FileHash .\Agents.exe -Algorithm SHA256`.
- **Or build from source:**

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

Locally compiled or unsigned `.exe` files show as **`NotSigned`**. If Windows 11 **Smart App Control** is set to **On (`Enforce`)**, it blocks unsigned executables that lack Microsoft cloud reputation. Public releases should be signed with a trusted Authenticode certificate (e.g., **Azure Trusted Signing**, Certum Open Source, DigiCert, or Sectigo) or packaged as a **Microsoft Store MSIX** — see [ARCHITECTURE.md](ARCHITECTURE.md#7-code-signing-for-smart-app-control).

## Downloads & Updates

- **Download counter:** Tracked automatically by GitHub Releases (no custom server or telemetry) and displayed via the Shields.io badge at the top of this README.
- **Updates:** Checks `github.com/quitefoundry/agents-usage/releases/latest` at most once every 24 hours (or via **Check for updates** in the tray menu) and opens the verified GitHub Release page when a newer version is available.

---

## Credits & Inspiration

Inspired by the AI agents panel in [Omarchy](https://github.com/omacom/omarchy). Rebuilt independently as a native Windows 11 desktop tray application under [`quitefoundry/agents-usage`](https://github.com/quitefoundry/agents-usage). Licensed under the [MIT License](LICENSE).
