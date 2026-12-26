---
name: agents-make-plugin
description: >
  Make a new plugin or usage collector for the Windows 11 Agents taskbar tray app: drops a JSON usage record into %LOCALAPPDATA%\Agents\usage\<id>.json or builds a scheduled PowerShell/C# collector script. Triggers: make a plugin, new widget, usage collector, add provider to Agents.
---

# Making a Windows 11 Agents Plugin

The Windows 11 `Agents` tray app automatically discovers and renders any JSON usage record dropped into:
`%LOCALAPPDATA%\Agents\usage\<id>.json`

## JSON Record Contract
Write an atomic `.json` file (write temp file then rename/replace) with these fields:
```json
{
  "schemaVersion": 1,
  "id": "my-service",
  "name": "My Service",
  "tierLabel": "Pro",
  "ready": true,
  "usageStatusText": "",
  "authHelpText": "",
  "limits": [
    { "label": "Session", "title": "Session", "percent": 0.25, "resetsAt": "2026-12-13T20:00:00Z" }
  ],
  "balance": { "remaining": 18.50, "funded": 25.00, "currency": "USD" },
  "todayPrompts": 12,
  "todaySessions": 2,
  "todayTotalTokens": 45000
}
```
- Omit `balance` for rate-limited subscriptions, or omit `limits` for prepaid/pay-as-you-go services.
- Include `"spend": { "amount": 12.40, "cap": 0, "currency": "USD", "days": [0.1, ...] }` (up to 30 daily values, today last) for sparkline spend bars.
- Optional fields also supported: `"account": { "id", "label", "email", "active", "primary" }`, `"resetCredits": { "count", "expiresAt" }`, `"limitsStale"`, `"limitsFetchedAtMs"`, `"recentDays": [{ "date", "messageCount" }]`, `"modelUsage": { "<model>": { "inputTokens", "outputTokens", "cacheReadInputTokens", "cacheCreationInputTokens" } }`, and `"scoped": [{ "title", "percent", "resetsAt" }]` inside a limit entry.
- Optional Windows Scheduled Task or background script can refresh `%LOCALAPPDATA%\Agents\usage\<id>.json` periodically; `Agents.exe` watches that directory and updates the flyout automatically.
