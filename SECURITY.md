# Security & Privacy Policy

## Reporting a Vulnerability
If you discover a security issue in **Agents Usage**, please report it privately via a GitHub Security Advisory on [`quitefoundry/agents-usage`](https://github.com/quitefoundry/agents-usage/security/advisories/new) instead of opening a public issue.

## Security Model
- **Strict least privilege:** Embedded `app.manifest` sets `requestedExecutionLevel = asInvoker` and `uiAccess = false`. No administrator rights are required to run or auto-start the app.
- **Encrypted secret storage:** Saved API keys and account metadata are encrypted at rest with Windows **DPAPI (`ProtectedData`, `CurrentUser`)** in `%LOCALAPPDATA%\Agents\credentials.dat`.
- **Safe CLI launches:** API keys are passed to launched terminals via `ProcessStartInfo.EnvironmentVariables`, never embedded inside `-EncodedCommand`. All user-supplied identifiers, model names, slugs, and URLs are validated before use.
- **Read-only local database access:** Local SQLite stores (`session-store.db`, `opencode.db`, `state.db`, `state.vscdb`) are opened strictly with `SQLITE_OPEN_READONLY` via Windows 11's built-in `winsqlite3.dll`.
- **Process isolation:** Uses session-scoped `Local\` mutex and event handles. Never injects into, hooks, reads memory from, or modifies another running process.
- **No telemetry:** Zero analytics, tracking pixels, crash-upload beacons, or custom servers. Local error diagnostics (exception type and message only, never API keys) are written to `%LOCALAPPDATA%\Agents\last-error.txt` (overwritten, capped at 2 KB).
- **Network calls:** Contacts **only** the official quota/balance endpoints of providers you have configured (or signed into locally), local `127.0.0.1` Ollama/LM Studio endpoints, and GitHub's public `releases/latest` endpoint (max once per 24h) for update checks. HTTP redirects are disabled (`AllowAutoRedirect = false`) and responses are capped at 4 MB.
- **GitHub Enterprise safety:** Copilot token discovery runs `gh auth token --hostname github.com` so Enterprise tokens are never sent to `api.github.com`.

## Verifying Downloads
Every release published on [`quitefoundry/agents-usage`](https://github.com/quitefoundry/agents-usage/releases) includes `SHA256SUMS.txt`. Verify your download in PowerShell:

```powershell
Get-FileHash .\Agents.exe -Algorithm SHA256
```

## Smart App Control Notice
Unsigned local builds show `NotSigned`. Users with Windows 11 **Smart App Control = On** should either use a signed official release (once code-signed) or compile locally from source with `.\build.ps1`.
