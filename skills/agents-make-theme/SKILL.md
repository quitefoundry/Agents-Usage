---
name: agents-make-theme
description: >
  Make a new Windows 11 theme for Agents, Windows Terminal, and the desktop wallpaper: writes a colors.toml palette in %LOCALAPPDATA%\Agents\themes\<slug>\, downloads 2-4 wallpapers, updates Windows Terminal's color scheme, and applies the theme live via Agents.exe --theme <slug>. Triggers: make a theme, new theme, custom theme, color scheme, palette.
---

# Making a Windows 11 Theme

A theme lives in `%LOCALAPPDATA%\Agents\themes\<slug>\` (for example `%LOCALAPPDATA%\Agents\themes\tokyo-dusk\`) and contains:
- `colors.toml` — palette keys (`mode`, `background`, `card`, `surface_alt`, `border`, `accent`, `foreground`, `dim`, `track`, `urgent`, `warning`, `success`).
- `backgrounds\` — optional 1920x1080+ wallpaper image (`1-wallpaper.jpg`, etc.).

## Steps
1. Ask the user what aesthetic, mood, or inspiration they have in mind (dark or light, warm or cool, minimal or vibrant).
2. Create `%LOCALAPPDATA%\Agents\themes\<slug>\colors.toml` with readable contrast (>= 7:1 for `foreground` on `background`, >= 3:1 for `accent`). Example:
   ```toml
   name = "Tokyo Dusk"
   mode = "dark"
   background = "#1a1b26"
   card = "#24283b"
   surface_alt = "#292e42"
   border = "#3b4261"
   accent = "#7aa2f7"
   foreground = "#c0caf5"
   dim = "#7982a9"
   track = "#3b4261"
   urgent = "#f7768e"
   warning = "#e0af68"
   success = "#9ece6a"
   ```
3. Optionally download a fitting wallpaper into `backgrounds\1-wallpaper.jpg` and set it on Windows 11 using PowerShell `SystemParametersInfo(20, 0, path, 3)`.
4. If Windows Terminal (`%LOCALAPPDATA%\Packages\Microsoft.WindowsTerminal_8wekyb3d8bbwe\LocalState\settings.json`) exists, add/update the matching color scheme in `schemes` and optionally set `profiles.defaults.colorScheme`.
5. Apply the theme live to the Windows 11 Agents tray plugin by locating `Agents.exe` dynamically:
   ```powershell
   $exe = (Get-Process Agents -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Path)
   if (-not $exe) { $exe = ".\bin\Agents.exe" }
   & $exe --theme <slug>
   ```
