---
name: agents-make-app
description: >
  Build a lightweight native Windows 11 desktop app (C# WPF/Win32 compiled with built-in csc.exe or Rust/WebView2) and install a Start Menu shortcut. Triggers: make an app, new app, build a desktop app, Windows 11 app.
---

# Making a Lightweight Windows 11 App

1. Ask what the app should do, its name, and whether it should be a tray utility or standard window.
2. Keep it lightweight and dependency-free on Windows 11:
   - Prefer native **C# (.NET 4.8 WPF + Win32 DWM)** compiled with `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe` (~150-300 KB single `.exe`, instant startup, Per-Monitor V2 DPI aware, Windows 11 DWM rounded corners & dark mode via `dwmapi.dll`).
   - Or use Rust / .NET 8 if those SDKs are installed on the machine.
3. Save the project in `%USERPROFILE%\Work\<app-slug>\` with a `build.ps1` script and `README.md`.
4. Verify it compiles cleanly with zero errors, and create a `.lnk` shortcut in `%APPDATA%\Microsoft\Windows\Start Menu\Programs\<App Name>.lnk` so it appears in Windows 11 Start / Search.
