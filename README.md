# Agents Usage

![Latest release](https://img.shields.io/github/v/release/quitefoundry/agents-usage?style=flat-square)
![Total downloads](https://img.shields.io/github/downloads/quitefoundry/agents-usage/total?style=flat-square)
![License](https://img.shields.io/github/license/quitefoundry/agents-usage?style=flat-square)

A tiny native Windows 11 taskbar tray app (`Agents.exe`) that tracks your AI coding subscriptions, rate-limit windows, prepaid balances, 30-day spend, and local models from one clean flyout.

<p align="center">
  <a href="https://apps.microsoft.com/detail/9MV9QZ3S8H9V">
    <img src="https://img.shields.io/badge/Get_it_from-Microsoft_Store-0078D4?style=for-the-badge&logo=windows11&logoColor=white" alt="Get it from Microsoft Store" />
  </a>
  &nbsp;&nbsp;
  <a href="https://github.com/quitefoundry/agents-usage/releases/latest">
    <img src="https://img.shields.io/badge/Download_Latest-GitHub_Releases-2da44e?style=for-the-badge&logo=github" alt="Download Latest Release" />
  </a>
  &nbsp;&nbsp;
  <a href="https://github.com/quitefoundry/agents-usage/releases/latest/download/Agents.exe">
    <img src="https://img.shields.io/badge/Direct_Download-Agents.exe_(~400_KB)-0969da?style=for-the-badge&logo=windows11" alt="Direct Download Agents.exe" />
  </a>
</p>

> **Recommended for most Windows 11 users:** Install from the **[Microsoft Store](https://apps.microsoft.com/detail/9MV9QZ3S8H9V)** for automatic signing (works with **Smart App Control On**) and automatic background updates.
>
> **Standalone GitHub builds:** Always download from the [Latest Release](https://github.com/quitefoundry/agents-usage/releases/latest). GitHub `.exe` builds are unsigned, so if Smart App Control is **On**, use the [Microsoft Store](https://apps.microsoft.com/detail/9MV9QZ3S8H9V) version or build from source with `.\build.ps1`.

<p align="center">
  <img src="docs/screenshot-dark.png" alt="Agents Usage Dark Mode" width="340" />
  &nbsp;&nbsp;&nbsp;
  <img src="docs/screenshot-light.png" alt="Agents Usage Light Mode" width="340" />
</p>

## 1. Quick Start

**Option A (recommended): Microsoft Store**

Install **[Agents Usage from the Microsoft Store](https://apps.microsoft.com/detail/9MV9QZ3S8H9V)**. It is Microsoft-signed (works with Smart App Control On) and updates automatically.

**Option B: Standalone GitHub download**

1. Download **`Agents.exe`** (or **`AgentsUsage-vX.Y.Z-win-x64.zip`** if you also want the 4 starter skills) from the [Latest Release](https://github.com/quitefoundry/agents-usage/releases/latest).
2. Move it into its own writable folder, not `Downloads\` and not `C:\Program Files\`:

```text
C:\Users\<you>\Apps\AgentsUsage\
  ├── Agents.exe
  └── skills\        (only if you extracted the .zip)
```

3. Double-click **`Agents.exe`**. If SmartScreen pops up, click **More info > Run anyway**.
4. Optional: right-click the robot tray icon and turn on **Start with Windows** (no admin rights needed, and it auto-heals its path if you move the folder later).

Your settings, theme choice, cache, and encrypted keys live separately in `%LOCALAPPDATA%\Agents\`, so moving or updating `Agents.exe` never wipes them.

## 2. Features

- **Usage bars & timers:** Session, Weekly, and Monthly meters with reset countdowns, model-scoped tick markers (such as Opus Weekly), prepaid balance bars, and free reset-credit captions.
- **30-day spend sparklines:** Daily spend bars with cost and token tooltips on hover.
- **Global hotkey:** Press `Ctrl+Shift+A` anywhere to toggle the flyout (`0%` CPU Win32 hotkey). Switch to `Ctrl+Shift+U`, `Ctrl+Alt+A`, or `Off` from the tray menu. If the default combo is already taken by another app, it falls back automatically.
- **Windows 11 Dark / Light sync:** Defaults to `System (Windows Auto)` and switches live when Windows changes theme. Also includes `tokyo-night`, `catppuccin-mocha`, `nord`, `gruvbox-dark`, `fluent-dark`, `fluent-light`, and custom `colors.toml` themes.
- **Smarter sign-in & CLI installs:**
  1. Detects existing local auth before launching a browser, so already signed-in providers show **Use Existing Sign-In** directly.
  2. Uses verified native Windows PowerShell installers (no Node.js needed for Claude, Codex, Grok, Gemini, Cursor, or Kimi) and `winget` for Copilot (`GitHub.Copilot`) and OpenCode (`Anomaly.OpenCode`).
  3. Runs installs in Windows Terminal (`wt.exe`) with PowerShell 7 (`pwsh.exe`) when available, falling back to `powershell.exe`. Uses user scope first and only triggers a UAC prompt if permissions are actually denied.
- **Real API-key checks:** Validates keys against provider endpoints before saving (including providers that return HTTP 200 error JSON bodies).
- **Right-click card menu:** Refresh a provider, sign in again, clear a stale saved token, remove a card, or uninstall a CLI (opens a visible PowerShell window, keeps your conversation history untouched).
- **Multi-account support:** Add multiple accounts per provider (`claude`, `codex`, `grok`, `agy`, `openrouter`), rename inline, drag to reorder, and star a default account.
- **Make something cool:** Clicking Theme, Plugin, App, or Game launches your starred default agent in Windows Terminal with the prompt ready. If no default is starred yet, an inline picker lets you choose one of your added agents directly.
- **Edit AGENTS.md:** Keeps `%USERPROFILE%\.agents\AGENTS.md` and starter skills synced across installed agent folders (backing up differing files as `.bak`).
- **Instant startup & urgent tray alerts:** Opens straight to your last cached usage snapshot (no provider-logo flash while live limits refresh). The tray icon turns red at 90%+ usage, low balance, or out of credits, and hovering names the affected agent.
- **Installed CLI tick marks & Custom CLI:** The Add picker marks CLIs already installed on disk with a green checkmark, runs atomic health-checked installs with rollback on broken downloads, and lets you add any favorite CLI (with monogram icon and optional drop-in usage JSON).
- **Clearer card controls:** Always-visible subtle trash icon opens an inline bar to hide/remove a card (keeping CLI and transcripts) or uninstall the CLI separately.
- **Free tier & official endpoints:** Shows live Free tiers where exposed (Codex Monthly, Grok Weekly, Cursor `about --format json`, OpenCode Go `/inference/go/v1/usage`, OpenRouter 0-credit Free).
- **Offline-safe polling:** Detects offline networks before calling remote APIs or CLI probes, uses read-only status checks (`agy login --status`, `agy usage --json`, `codex login status`, `NO_OPEN_BROWSER=1`), pauses failing background CLI checks for 5 minutes, and refreshes automatically when internet returns. No surprise login browser tabs when offline.
- **Low idle footprint:** Single `~400 KB` `.NET Framework 4.8` WPF binary with zero external dependencies. Clears its card tree when hidden and trims working set down to a few MB idle.

### Tray Icon & Right-Click Menu

- **Left-click** the robot icon to toggle the usage flyout.
- **Hover** to see a live usage summary. When any active agent hits 90%+ usage, low prepaid balance, or out of credits, the icon turns **red** and hovering names the affected agent.
- **Right-click** the tray icon for quick controls:
  - **Open Agents Usage** / **Launch Default Agent** / **Add Subscription / Agent...**
  - **Refresh Usage** (forces an immediate live check across all providers)
  - **Edit AGENTS.md** (opens your shared `%USERPROFILE%\.agents\AGENTS.md`)
  - **Theme** (switch live between System Auto and built-in/custom palettes)
  - **Cross-Device Sync Folder...** (merge usage across PCs via OneDrive, Dropbox, or Syncthing)
  - **Demo Preview Mode** (preview sample multi-account data safely)
  - **Start with Windows** (no admin rights needed)
  - **Global Hotkey** (`Ctrl+Shift+A`, `Ctrl+Shift+U`, `Ctrl+Alt+A`, or `Off`)
  - **Check for updates (`vX.Y.Z`)** *(GitHub standalone builds only; Microsoft Store updates automatically)*
  - **Exit**

## 3. Supported Providers

| Category | Providers |
|---|---|
| **Subscriptions (live limits)** | Gemini (`agy`), Claude Code (`claude`), Codex (`codex`), GitHub Copilot (`copilot`), Cursor (`cursor`), Grok (`grok`), Grok Bot (`grokbot`), Synthetic (`synthetic`), Z.ai (`zai`), MiniMax (`minimax`), Ollama Cloud (`ollama`), OpenCode Go (`opencode`), Kimi (`kimi`), Muse (`muse`, WSL2 CLI) |
| **Pay as you go / credits** | OpenRouter (`openrouter`), DeepSeek (`deepseek`), Fireworks (`fireworks`), Kimchi (`kimchi`) |
| **Local history** | Hermes (`hermes`), Devin (`devin`), Mistral Vibe (`vibe`), Qwen Code (`qwen`) |
| **Local models & plugins** | Ollama (`127.0.0.1:11434`), LM Studio (`127.0.0.1:1234`), drop-in JSON plugins (`%LOCALAPPDATA%\Agents\usage\*.json`) |

See [ARCHITECTURE.md](ARCHITECTURE.md) for provider env vars, local paths, token calculation, and signing steps.

## 4. How Updates Work

Always update when a new release comes out so you stay current with provider API changes, installer updates, and bug fixes.

> **Manual check anytime:** Right-click the robot tray icon and click **`Check for updates (vX.Y.Z)`**. If a newer release exists, you will get a Windows notification and a **`· Update vX.Y.Z`** link right next to the version in the flyout header. Click either one and confirm **Yes** to update in one click.

| Where you installed it | How updates happen | What you do |
|---|---|---|
| **Microsoft Store** ([link](https://apps.microsoft.com/detail/9MV9QZ3S8H9V)) | Automatic background updates via the Store app | Nothing |
| **GitHub `Agents.exe`** | Checks `releases/latest` at most once every 24h (or tray menu **`Check for updates (vX.Y.Z)`**) and shows a Windows notification plus **`· Update vX.Y.Z`** next to the version in the flyout | Click the notification or **`· Update vX.Y.Z`**, then click **Yes**. Downloads `Agents.exe` and `SHA256SUMS.txt`, checks the SHA-256 hash, swaps in place, and restarts |
| **GitHub `.zip`** | Same 1-click updater replaces `Agents.exe` in your extracted folder | Same as above (only re-extract if you want updated `skills\` files) |

*(Users still on `v1.0.0` or `v1.0.1` should download the latest release once manually; after that, future updates are 1-click.)*

## 5. Build From Source

```powershell
# Compile bin\Agents.exe with built-in Windows 11 csc.exe (zero SDK installs)
powershell -ExecutionPolicy Bypass -File .\build.ps1

# Launch in the taskbar tray
.\bin\Agents.exe --open

# Preview with sample multi-account data
.\bin\Agents.exe --demo

# Apply a custom theme from %LOCALAPPDATA%\Agents\themes\<slug>\
.\bin\Agents.exe --theme tokyo-night
```

## 6. Security & Privacy

- Zero telemetry, analytics, or custom developer servers.
- Saved API keys are encrypted locally with Windows DPAPI (`CurrentUser`).
- Local SQLite histories are opened strictly read-only via Windows 11's built-in `winsqlite3.dll`.
- Runs as a standard user (`asInvoker`, `uiAccess="false"`).
- Verify any release manually with `Get-FileHash .\Agents.exe -Algorithm SHA256` against `SHA256SUMS.txt`.

Read [SECURITY.md](SECURITY.md) for the full policy and vulnerability reporting details.

## 7. Contributing & Testing

Because no single person has paid subscriptions for every AI provider, community testing helps a lot.

1. **Test and report:** Try building locally with `.\build.ps1` and check how your providers, CLI installers, and Free/Paid tiers behave. If something breaks or looks off, open an [Issue](https://github.com/quitefoundry/agents-usage/issues) with the provider name and error text (never paste API keys or tokens).
2. **Share setups and ideas:** Drop custom `colors.toml` themes, `%LOCALAPPDATA%\Agents\usage\` plugins, or feature requests in [Discussions](https://github.com/quitefoundry/agents-usage/discussions).
3. **Send a pull request:** Fork the repo, create a branch for one focused fix or provider, run `powershell -ExecutionPolicy Bypass -File .\build.ps1` to make sure it compiles cleanly, verify your change locally, and open a PR describing what you tested.

## Credits

Inspired by the AI agents panel in [Omarchy](https://github.com/omacom/omarchy). Built independently for Windows 11 under [`quitefoundry/agents-usage`](https://github.com/quitefoundry/agents-usage). Licensed under the [MIT License](LICENSE).
