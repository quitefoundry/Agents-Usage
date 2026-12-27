# Architecture & Configuration Guide

Technical documentation for **Agents Usage** (`quitefoundry/agents-usage`).

## 1. Source File Map

| File | Responsibility |
|---|---|
| `src/AssemblyInfo.cs` | Single source of truth for `AppInfo` (`Name`, `Version`, `RepoOwner = "quitefoundry"`, `RepoName = "agents-usage"`, release URLs) and assembly metadata. |
| `src/Program.cs` | Single-instance `Local\` mutex/events, WinForms `NotifyIcon` tray icon & Fluent context menu, `SystemEvents.UserPreferenceChanged` Windows Dark/Light auto-sync, debounced `FileSystemWatcher`, adaptive refresh timer, 24h update check trigger, multi-account threshold alerts, clean GDI/handle disposal. |
| `src/UpdateChecker.cs` | Privacy-safe GitHub Releases latest-version checker (`https://api.github.com/repos/quitefoundry/agents-usage/releases/latest`, cached 24h in `%LOCALAPPDATA%\Agents\cache\update_check.json`, zero telemetry). |
| `src/FlyoutWindow.cs` | Native WPF flyout with Windows 11 `dwmapi.dll` rounded corners & dark/light border, subtle `v1.0.0` version label + clickable `Update vX.Y.Z` badge, `DisplayWindows`, `BindingWindow`, `CompactLimit`, `Meter`, `BuildBalanceRow`, `BuildSpendRow`, `FormatSpendDayTooltip`, `BuildSummaryPhrases`, drag-to-reorder, inline rename, keyboard shortcuts (`r`, `1`–`9`, `Ctrl+Up/Down`, `Esc`, `Delete`), and *Make something cool* tiles. |
| `src/Collectors.cs` | Live usage/quota/balance collectors for all 22 providers + local Ollama/LM Studio discovery + drop-in JSON plugin loader + cross-device sync merger. Unified `15 s` probe cache and stale-cache fallback. |
| `src/LocalScanners.cs` | Zero-dependency read-only `winsqlite3.dll` wrapper (`WinSqlite`), `StatsAccumulator`, and local transcript/DB scanners for Codex, Grok, Muse, Kimi, Copilot, Cursor, Pi/omp/Kimchi, OpenCode, Hermes, Mistral Vibe, and Qwen Code. |
| `src/StorageAndAuth.cs` | DPAPI-encrypted credential store (`credentials.dat`), JSON config (`settings.json`, `order.json`, `launch-modes.json`), `AgentsInstructionsManager` (`~/.agents/AGENTS.md` & skill sync), `Launcher` (safe URI/identifier validation, per-account isolated `--user-data-dir` profiles, PowerShell/Windows Terminal auto-install with UAC `RunAs` fallback). |
| `src/Theme.cs` | Theme palettes (`auto`, `fluent-dark`, `fluent-light`, `tokyo-night`, `catppuccin-mocha`, `nord`, `gruvbox-dark`) + custom `colors.toml` parser + Windows registry Dark/Light detection (`AppsUseLightTheme`, `SystemUsesLightTheme`). |
| `src/Models.cs` | Data contracts (`AgentRecord`, `LimitWindow`, `BalanceInfo`, `SpendInfo`, `ResetCreditsInfo`, `AccountEntry`, `LocalModelInfo`, `ProviderCatalog`). |
| `src/Icons.cs` | Frozen vector SVG icon geometries (robot mark + provider marks). |
| `src/app.manifest` | Explicit least-privilege manifest: `asInvoker`, `uiAccess="false"`, Per-Monitor V2 DPI awareness. |
| `build.ps1` | Builds `bin\Agents.exe` using built-in `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`. |

## 2. State Directory (`%LOCALAPPDATA%\Agents\`)

| Path | Purpose |
|---|---|
| `credentials.dat` | API keys / account labels encrypted with Windows DPAPI (`CurrentUser`, entropy `"Agents-Win11-v1"`). |
| `settings.json` | Active theme (`"auto"` default), refresh interval, default agent, alert threshold, sync folder, disabled providers. |
| `order.json` | Drag-reordered card `LineId` sequence. |
| `launch-modes.json` | Per-account preferred launch mode (`"gui"` or `"terminal"`). |
| `copilot.json` | Optional `{ "monthlyCredits": 1500, "remote": true }` local fallback config for Copilot. |
| `cache\*.json` | Per-provider/account last-known limits, `update_check.json`, and `fetchedAtMs` timestamps (never stores raw API keys). |
| `accounts\<provider>\<id>\` | Isolated account homes (`CLAUDE_CONFIG_DIR`, `CODEX_HOME`, `GROK_HOME`) and `.desktop\<id>\` Chromium profiles. |
| `usage\*.json` | Drop-in third-party plugin usage records (auto-discovered and live-watched). |
| `themes\<slug>\` | Custom themes containing `colors.toml` and optional `backgrounds\*.jpg`. |

## 3. Token Calculation Formula

```text
total_step_tokens = input_tokens + output_tokens + cache_read_tokens + cache_write_tokens
```

- **`todayTotalTokens`:** Sum of `total_step_tokens` for records dated in the local timezone's today.
- **`recentDays`:** Rolling 7 local calendar days (today and the previous 6 days). Conversations older than 7 days are excluded from `"tokens this week"`.
- **Cache reads:** Because agent harnesses resend conversation context via prompt cache every turn, `cache_read_tokens` often makes up 85–95% of reported totals.
- **Estimated spend (`≈$amount`):** Summed from per-reply local costs recorded by Pi/omp/OpenCode over the last 30 local days when a provider has no billing API.

## 4. Provider Environment Variables & Paths

| Provider | Env Override(s) | Local Path(s) Checked |
|---|---|---|
| Claude | `CLAUDE_CONFIG_DIR`, `CLAUDE_CODE_OAUTH_TOKEN` | `%USERPROFILE%\.claude` |
| Codex | `CODEX_HOME` | `%USERPROFILE%\.codex` (`auth.json`, `sessions\**\*.jsonl`) |
| Gemini (`agy`) | `AGY_DIR` | `%USERPROFILE%\.gemini\{antigravity,antigravity-cli}`, `agy -p /usage --output-format json --log-file NUL` |
| Copilot | `COPILOT_HOME`, `COPILOT_QUOTA_TOKEN`, `GH_TOKEN`, `GITHUB_TOKEN` | `%USERPROFILE%\.copilot\session-store.db`, `%LOCALAPPDATA%\copilot\copilot-user-cache.json`, `%LOCALAPPDATA%\GitHubCopilotCLI\copilot.exe`, `gh auth token --hostname github.com` |
| Cursor / Grok Bot | `CURSOR_AUTH_TOKEN` | `%APPDATA%\Cursor\User\globalStorage\state.vscdb`, `%USERPROFILE%\.config\cursor\auth.json`, `%APPDATA%\cursor\auth.json` |
| Grok | `GROK_HOME` | `%USERPROFILE%\.grok` (`auth.json`, `settings_cache.json`, `sessions\*\*\usage.json`) |
| OpenRouter | `OPENROUTER_API_KEY`, `OPENROUTER_MANAGEMENT_KEY` | DPAPI store / `/api/v1/{credits,key,activity}` |
| DeepSeek | `DEEPSEEK_API_KEY` | DPAPI store / `/user/balance` + Pi/OpenCode local cost scan |
| Fireworks | `FIREWORKS_API_KEY`, `FIREWORKS_ACCOUNT_ID` | DPAPI store / `/v1/accounts/*/usageCosts:query` + `/quotas/monthly-spend-usd` |
| Synthetic | `SYNTHETIC_API_KEY` | DPAPI store / `/v2/quotas` |
| Z.ai | `ZAI_API_KEY` | DPAPI store / `/api/monitor/usage/quota/limit` |
| MiniMax | `MINIMAX_API_KEY`, `MINIMAX_REGION` (`global`/`cn`) | DPAPI store / `/v1/token_plan/remains` |
| Ollama Cloud | `OLLAMA_API_KEY` | DPAPI store / `https://ollama.com/api/balance` |
| OpenCode | `OPENCODE_API_KEY`, `OPENCODE_GO_API_KEY`, `OPENCODE_DB` | `%LOCALAPPDATA%\opencode\`, `%APPDATA%\opencode\`, `%USERPROFILE%\.local\share\opencode\` |
| Kimi | `KIMI_API_KEY`, `KIMI_CODE_HOME` | `%USERPROFILE%\.kimi-code` (`sessions\**\wire.jsonl`) |
| Muse | `MUSE_DATA_DIR`, `MUSE_AUTH_PATH` | `%USERPROFILE%\.config\muse\auth.json`, `%APPDATA%\muse\auth.json`, `%LOCALAPPDATA%\muse`, `%USERPROFILE%\.local\share\muse` |
| Kimchi | `KIMCHI_API_KEY`, `KIMCHI_REGION`, `KIMCHI_BASE_URL`, `KIMCHI_CODING_AGENT_DIR` | `%USERPROFILE%\.config\kimchi\config.json`, `%APPDATA%\kimchi\config.json`, `harness\sessions` |
| Hermes | `HERMES_HOME` | `%USERPROFILE%\.hermes\{state.db,profiles\*\state.db}` |
| Devin | `DEVIN_CACHE_DIR`, `DEVIN_DATA_DIR` | `%LOCALAPPDATA%\devin\cli`, `%USERPROFILE%\.cache\devin\cli`, `%USERPROFILE%\.local\share\devin\cli` |
| Mistral Vibe | `VIBE_HOME` | `%USERPROFILE%\.vibe\logs\session` |
| Qwen Code | `QWEN_HOME` | `%USERPROFILE%\.qwen\projects\*\chats\*.jsonl` |
| Pi / omp | `PI_CODING_AGENT_DIR`, `PI_CODING_AGENT_SESSION_DIR` | `%USERPROFILE%\.{pi,omp}\agent\sessions` |

## 5. Security & Least-Privilege Guarantees

- **Manifest:** `requestedExecutionLevel = asInvoker`, `uiAccess = false`.
- **Secrets:** Stored only via Windows DPAPI (`CurrentUser`). API keys are passed to launched terminals via `ProcessStartInfo.EnvironmentVariables` (never embedded in `-EncodedCommand`).
- **Process isolation:** Uses `Local\` mutex/events (current interactive session only). Never injects into, hooks, reads memory from, or modifies another running process.
- **Input validation:** `IsSafeIdentifier`, `IsSafeModelTarget`, `SanitizeSlug`, `SafeId`, `Path.GetFileName`, HTTP-only URI checks (`OpenUrl` / `LaunchPrivateBrowser` / `SendAsync`), `AllowAutoRedirect = false`, `4 MB` HTTP response cap, `2 MB` drop-in JSON cap.
- **SQLite:** Always opened with `SQLITE_OPEN_READONLY` via built-in `winsqlite3.dll`.
- **GitHub Enterprise safety:** Copilot token lookup uses `gh auth token --hostname github.com` so Enterprise tokens are never sent to `api.github.com`.
- **Safe updates:** `UpdateChecker` only queries GitHub's public `releases/latest` API (rate-limited to once per 24h) and verifies the release URL belongs to `https://github.com/quitefoundry/` before opening it in your browser.

## 6. Performance & Resource Profile

Measured on Windows 11 Build `26300`:
- **Binary size:** `~364 KB`
- **Idle in tray (hidden, after trim):** **`2.9 MB` working set** (`54.2 MB` private commit, `587` handles, `0.86 s` startup CPU)
- **Open flyout:** **`70.6 MB` working set** (`88.6 MB` private commit, `839` handles, `1.23 s` cumulative CPU)

## 7. Code Signing for Smart App Control

Smart App Control (`Enforce`) blocks unsigned local executables. Before publishing to end-users:

### Option A: Azure Trusted Signing (recommended low-cost option)
```powershell
signtool.exe sign /v /fd SHA256 /tr "http://timestamp.acs.microsoft.com" /td SHA256 `
  /dlib "<path>\Azure.CodeSigning.Dlib.dll" /dmdf "metadata.json" ".\bin\Agents.exe"
signtool.exe verify /pa ".\bin\Agents.exe"
```

### Option B: Standard OV/EV Authenticode Certificate (Certum, DigiCert, Sectigo)
```powershell
signtool.exe sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /a ".\bin\Agents.exe"
signtool.exe verify /pa ".\bin\Agents.exe"
```

### Option C: Microsoft Store (MSIX)
Package `bin\Agents.exe` + `skills\` as an MSIX and publish via Partner Center — Microsoft signs the distributed package automatically.

## 8. Creating a GitHub Release (`quitefoundry/agents-usage`)

```powershell
# 1. Build, package, and hash release artifacts
powershell -ExecutionPolicy Bypass -File .\release.ps1
```

Upload `dist\Agents.exe`, `dist\AgentsUsage-v1.0.0-win-x64.zip`, and `dist\SHA256SUMS.txt` to a tagged release (`v1.0.0`) on `https://github.com/quitefoundry/agents-usage/releases`. GitHub automatically tracks download counts for the Shields.io badge in `README.md`.

---

## Credits

Design and usage-bar workflow inspired by [Omarchy](https://github.com/omacom/omarchy).
