using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace AgentsPlugin
{
    public sealed class ThemePalette
    {
        public string Slug;
        public string Name;
        public bool IsDark;
        public Color Bg;
        public Color Card;
        public Color SurfaceAlt;
        public Color TileBg;
        public Color TileHover;
        public Color BorderSubtle;
        public Color Accent;
        public Color Divider;
        public Color Fg;
        public Color Dim;
        public Color Muted;
        public Color Track;
        public Color MeterFill;
        public Color Urgent;
        public Color Warning;
        public Color Success;
    }

    public static class Theme
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SystemParametersInfo(int uAction, int uParam, string lpvParam, int fuWinIni);

        public static bool IsDarkMode = true;
        public static bool IsTaskbarDarkMode = true;
        public static Color BgColor;
        public static Color CardColor;
        public static Color SurfaceAltColor;
        public static Color TileBgColor;
        public static Color TileHoverColor;
        public static Color BorderSubtleColor;
        public static Color AccentColor;
        public static Color DividerColor;
        public static Color ForegroundColor;
        public static Color DimColor;
        public static Color MutedColor;
        public static Color TrackColor;
        public static Color MeterFillColor;
        public static Color UrgentColor;
        public static Color WarningColor;
        public static Color SuccessColor;

        public static SolidColorBrush BgBrush;
        public static SolidColorBrush CardBrush;
        public static SolidColorBrush SurfaceAltBrush;
        public static SolidColorBrush TileBgBrush;
        public static SolidColorBrush TileHoverBrush;
        public static SolidColorBrush BorderSubtleBrush;
        public static SolidColorBrush AccentBrush;
        public static SolidColorBrush AccentSoftBrush;
        public static SolidColorBrush AccentHoverBrush;
        public static SolidColorBrush DividerBrush;
        public static SolidColorBrush FgBrush;
        public static SolidColorBrush DimBrush;
        public static SolidColorBrush MutedBrush;
        public static SolidColorBrush TrackBrush;
        public static SolidColorBrush MeterFillBrush;
        public static SolidColorBrush UrgentBrush;
        public static SolidColorBrush WarningBrush;
        public static SolidColorBrush SuccessBrush;
        public static SolidColorBrush ButtonHoverBrush;
        public static SolidColorBrush ButtonIdleBrush;

        public static readonly FontFamily UiFont = ResolveFont("Segoe UI Variable Text", "Segoe UI Variable Display", "Segoe UI");
        public static readonly FontFamily DisplayFont = ResolveFont("Segoe UI Variable Display", "Segoe UI Variable Text", "Segoe UI");
        public static readonly FontFamily MonoFont = ResolveFont("Cascadia Mono", "Cascadia Code", "JetBrains Mono", "Consolas");

        public const double PanelWidth = 380;
        public const double PanelPadding = 16;
        public const double LabelColumnRatio = 0.34;
        public const double ValueColumnWidth = 56;

        static Theme()
        {
            ApplyTheme("auto", false);
        }

        public static bool IsWindowsAppsDarkMode()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("AppsUseLightTheme");
                        if (v != null) return Convert.ToInt32(v) == 0;
                    }
                }
            }
            catch { }
            return true;
        }

        public static bool IsWindowsSystemDarkMode()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("SystemUsesLightTheme");
                        if (v != null) return Convert.ToInt32(v) == 0;
                    }
                }
            }
            catch { }
            return IsWindowsAppsDarkMode();
        }

        public static List<ThemePalette> BuiltInThemes()
        {
            return new List<ThemePalette>
            {
                MakePalette("fluent-dark", "Fluent Dark", true, "#202229", "#292c35", "#2d313b", "#383d4a", "#60cdff", "#f3f5f8", "#9ea4b3", "#404554", "#ff6b7a", "#fce100", "#6ccb5f"),
                MakePalette("tokyo-night", "Tokyo Night", true, "#1a1b26", "#24283b", "#292e42", "#3b4261", "#7dcfff", "#c0caf5", "#7982a9", "#3b4261", "#f7768e", "#e0af68", "#9ece6a"),
                MakePalette("catppuccin-mocha", "Catppuccin Mocha", true, "#1e1e2e", "#282839", "#313244", "#45475a", "#89b4fa", "#cdd6f4", "#a6adc8", "#45475a", "#f38ba8", "#f9e2af", "#a6e3a1"),
                MakePalette("nord", "Nord", true, "#2e3440", "#3b4252", "#434c5e", "#4c566a", "#88c0d0", "#eceff4", "#d8dee9", "#4c566a", "#bf616a", "#ebcb8b", "#a3be8c"),
                MakePalette("gruvbox-dark", "Gruvbox Dark", true, "#282828", "#32302f", "#3c3836", "#504945", "#fabd2f", "#ebdbb2", "#a89984", "#504945", "#fb4934", "#fe8019", "#b8bb26"),
                MakePalette("fluent-light", "Fluent Light", false, "#f3f3f3", "#ffffff", "#eaeaea", "#d6d6d6", "#0067c0", "#1b1b1b", "#5c5c5c", "#d0d0d0", "#c42b1c", "#9d5d00", "#0f7b0f")
            };
        }

        public static List<string> ListAllThemeSlugs()
        {
            var slugs = new List<string> { "auto" };
            foreach (var p in BuiltInThemes()) slugs.Add(p.Slug);
            try
            {
                string dir = Path.Combine(AppPaths.Root, "themes");
                if (Directory.Exists(dir))
                {
                    foreach (var sub in Directory.GetDirectories(dir))
                    {
                        string name = Path.GetFileName(sub);
                        if (File.Exists(Path.Combine(sub, "colors.toml")) && !slugs.Contains(name))
                            slugs.Add(name);
                    }
                }
            }
            catch { }
            return slugs;
        }

        private static string SanitizeSlug(string slug)
        {
            if (string.IsNullOrWhiteSpace(slug)) return "auto";
            string s = Path.GetFileName(slug.Trim());
            if (string.IsNullOrEmpty(s) || s == "." || s == ".." || s.Contains("..")) return "auto";
            return s;
        }

        public static void ApplyTheme(string slug, bool applyWallpaper = false)
        {
            IsTaskbarDarkMode = IsWindowsSystemDarkMode();
            string cleanSlug = SanitizeSlug(slug);
            string resolvedSlug = cleanSlug;
            if (string.Equals(cleanSlug, "auto", StringComparison.OrdinalIgnoreCase))
            {
                resolvedSlug = IsWindowsAppsDarkMode() ? "fluent-dark" : "fluent-light";
            }

            ThemePalette palette = null;
            string customDir = Path.Combine(AppPaths.Root, "themes", resolvedSlug);
            string tomlPath = Path.Combine(customDir, "colors.toml");

            if (File.Exists(tomlPath))
                palette = ParseTomlTheme(resolvedSlug, tomlPath);

            if (palette == null)
            {
                foreach (var p in BuiltInThemes())
                {
                    if (string.Equals(p.Slug, resolvedSlug, StringComparison.OrdinalIgnoreCase))
                    {
                        palette = p;
                        break;
                    }
                }
            }
            if (palette == null) palette = BuiltInThemes()[0];

            IsDarkMode = palette.IsDark;
            BgColor = palette.Bg;
            CardColor = palette.Card;
            SurfaceAltColor = palette.SurfaceAlt;
            TileBgColor = palette.TileBg;
            TileHoverColor = palette.TileHover;
            BorderSubtleColor = palette.BorderSubtle;
            AccentColor = palette.Accent;
            DividerColor = palette.Divider;
            ForegroundColor = palette.Fg;
            DimColor = palette.Dim;
            MutedColor = palette.Muted;
            TrackColor = palette.Track;
            MeterFillColor = palette.MeterFill;
            UrgentColor = palette.Urgent;
            WarningColor = palette.Warning;
            SuccessColor = palette.Success;

            BgBrush = Freeze(new SolidColorBrush(BgColor));
            CardBrush = Freeze(new SolidColorBrush(CardColor));
            SurfaceAltBrush = Freeze(new SolidColorBrush(SurfaceAltColor));
            TileBgBrush = Freeze(new SolidColorBrush(TileBgColor));
            TileHoverBrush = Freeze(new SolidColorBrush(TileHoverColor));
            BorderSubtleBrush = Freeze(new SolidColorBrush(BorderSubtleColor));
            AccentBrush = Freeze(new SolidColorBrush(AccentColor));
            AccentSoftBrush = Freeze(new SolidColorBrush(Color.FromArgb(36, AccentColor.R, AccentColor.G, AccentColor.B)));
            AccentHoverBrush = Freeze(new SolidColorBrush(Color.FromArgb(58, AccentColor.R, AccentColor.G, AccentColor.B)));
            DividerBrush = Freeze(new SolidColorBrush(DividerColor));
            FgBrush = Freeze(new SolidColorBrush(ForegroundColor));
            DimBrush = Freeze(new SolidColorBrush(DimColor));
            MutedBrush = Freeze(new SolidColorBrush(MutedColor));
            TrackBrush = Freeze(new SolidColorBrush(TrackColor));
            MeterFillBrush = Freeze(new SolidColorBrush(MeterFillColor));
            UrgentBrush = Freeze(new SolidColorBrush(UrgentColor));
            WarningBrush = Freeze(new SolidColorBrush(WarningColor));
            SuccessBrush = Freeze(new SolidColorBrush(SuccessColor));
            byte hoverAlpha = IsDarkMode ? (byte)24 : (byte)16;
            byte idleAlpha = IsDarkMode ? (byte)14 : (byte)10;
            Color overlayBase = IsDarkMode ? Colors.White : Colors.Black;
            ButtonHoverBrush = Freeze(new SolidColorBrush(Color.FromArgb(hoverAlpha, overlayBase.R, overlayBase.G, overlayBase.B)));
            ButtonIdleBrush = Freeze(new SolidColorBrush(Color.FromArgb(idleAlpha, overlayBase.R, overlayBase.G, overlayBase.B)));

            if (applyWallpaper)
            {
                try
                {
                    string bgDir = Path.Combine(customDir, "backgrounds");
                    if (Directory.Exists(bgDir))
                    {
                        foreach (var f in Directory.GetFiles(bgDir))
                        {
                            if (f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                            {
                                SystemParametersInfo(20, 0, f, 3);
                                break;
                            }
                        }
                    }
                }
                catch { }
            }
        }

        private static ThemePalette ParseTomlTheme(string slug, string path)
        {
            try
            {
                var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var rawLine in File.ReadAllLines(path))
                {
                    string line = rawLine.Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1).Trim().Trim('"', '\'');
                    kv[k] = v;
                }
                bool dark = !kv.ContainsKey("mode") || !string.Equals(kv["mode"], "light", StringComparison.OrdinalIgnoreCase);
                string bg = GetHex(kv, "background", dark ? "#202229" : "#f3f3f3");
                string card = GetHex(kv, "card", GetHex(kv, "lighter_background", dark ? "#292c35" : "#ffffff"));
                string surf = GetHex(kv, "surface_alt", GetHex(kv, "selection", dark ? "#2d313b" : "#eaeaea"));
                string border = GetHex(kv, "border", GetHex(kv, "muted", dark ? "#383d4a" : "#d6d6d6"));
                string accent = GetHex(kv, "accent", "#60cdff");
                string fg = GetHex(kv, "foreground", dark ? "#f3f5f8" : "#1b1b1b");
                string dim = GetHex(kv, "dim", GetHex(kv, "dark_foreground", dark ? "#9ea4b3" : "#5c5c5c"));
                string track = GetHex(kv, "track", border);
                string urgent = GetHex(kv, "urgent", GetHex(kv, "red", "#ff6b7a"));
                string warn = GetHex(kv, "warning", GetHex(kv, "yellow", "#fce100"));
                string ok = GetHex(kv, "success", GetHex(kv, "green", "#6ccb5f"));
                string name = kv.ContainsKey("name") ? kv["name"] : slug;
                return MakePalette(slug, name, dark, bg, card, surf, border, accent, fg, dim, track, urgent, warn, ok);
            }
            catch { return null; }
        }

        private static string GetHex(Dictionary<string, string> d, string key, string fallback)
        {
            string v;
            if (d.TryGetValue(key, out v) && v.StartsWith("#") && (v.Length == 7 || v.Length == 9)) return v;
            return fallback;
        }

        private static ThemePalette MakePalette(string slug, string name, bool dark, string bg, string card, string surf, string border, string accent, string fg, string dim, string track, string urgent, string warn, string ok)
        {
            return new ThemePalette
            {
                Slug = slug,
                Name = name,
                IsDark = dark,
                Bg = Hex(bg),
                Card = Hex(card),
                SurfaceAlt = Hex(surf),
                TileBg = Hex(card),
                TileHover = Hex(surf),
                BorderSubtle = Hex(border),
                Accent = Hex(accent),
                Divider = Hex(border),
                Fg = Hex(fg),
                Dim = Hex(dim),
                Muted = Hex(dim),
                Track = Hex(track),
                MeterFill = Hex(fg),
                Urgent = Hex(urgent),
                Warning = Hex(warn),
                Success = Hex(ok)
            };
        }

        private static Color Hex(string hex)
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }

        private static SolidColorBrush Freeze(SolidColorBrush brush)
        {
            brush.Freeze();
            return brush;
        }

        private static FontFamily ResolveFont(params string[] candidates)
        {
            foreach (var name in candidates)
            {
                foreach (var f in Fonts.SystemFontFamilies)
                {
                    if (string.Equals(f.Source, name, StringComparison.OrdinalIgnoreCase))
                        return f;
                }
            }
            return new FontFamily("Segoe UI");
        }
    }
}
