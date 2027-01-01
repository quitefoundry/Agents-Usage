using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Threading;
using Microsoft.Win32;
using Application = System.Windows.Application;

namespace AgentsPlugin
{
    public static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        [DllImport("kernel32.dll")]
        private static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);

        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);
        private const string MutexName = "Local\\AgentsWin11TrayMutex";
        private const string ShowEventName = "Local\\AgentsWin11TrayShowEvent";
        private const string ThemeEventName = "Local\\AgentsWin11TrayThemeEvent";

        private static NotifyIcon _trayIcon;
        private static ContextMenuStrip _trayMenu;
        private static ToolStripMenuItem _themeMenu;
        private static ToolStripMenuItem _hotkeyMenu;
        private static GlobalHotkeyManager _hotkey;
        private static Font _trayMenuFont;
        private static Icon _normalIcon;
        private static Icon _urgentIcon;
        private static bool _isUrgent;
        private static FlyoutWindow _flyout;
        private static DispatcherTimer _refreshTimer;
        private static DispatcherTimer _watcherDebounceTimer;
        private static DispatcherTimer _wakeTimer;
        private static DispatcherTimer _trimTimer;
        private static FileSystemWatcher _usageWatcher;
        private static UserPreferenceChangedEventHandler _prefHandler;
        private static PowerModeChangedEventHandler _powerHandler;
        private static SessionSwitchEventHandler _sessionSwitchHandler;
        private static SessionEndingEventHandler _sessionEndingHandler;
        private static System.Net.NetworkInformation.NetworkAvailabilityChangedEventHandler _netHandler;
        private static bool _isRefreshing;
        private static bool _sessionDemoMode;
        private static readonly HashSet<string> _alertedAccounts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static void LogError(string context, Exception ex)
        {
            try
            {
                if (ex == null) return;
                AppPaths.EnsureDirs();
                string path = Path.Combine(AppPaths.Root, "last-error.txt");
                string msg = DateTime.UtcNow.ToString("o") + " [" + context + "] " + ex.GetType().Name + ": " + ex.Message;
                if (msg.Length > 2048) msg = msg.Substring(0, 2048);
                File.WriteAllText(path, msg + Environment.NewLine, System.Text.Encoding.UTF8);
            }
            catch { }
        }

        public static void ScheduleWorkingSetTrim()
        {
            try
            {
                if (_trimTimer == null) return;
                _trimTimer.Stop();
                _trimTimer.Start();
            }
            catch { }
        }

        private static void TrimWorkingSetNow()
        {
            try
            {
                if (_flyout != null && _flyout.IsVisible) return;
                GC.Collect(1, GCCollectionMode.Optimized, false);
                using (var p = System.Diagnostics.Process.GetCurrentProcess())
                    SetProcessWorkingSetSize(p.Handle, new IntPtr(-1), new IntPtr(-1));
            }
            catch { }
        }

        [STAThread]
        public static void Main(string[] args)
        {
            try { SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2); } catch { }

            bool openArg = false;
            bool updatedArg = false;
            string themeArg = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--demo", StringComparison.OrdinalIgnoreCase)) _sessionDemoMode = true;
                else if (string.Equals(args[i], "--open", StringComparison.OrdinalIgnoreCase)) openArg = true;
                else if (string.Equals(args[i], "--updated", StringComparison.OrdinalIgnoreCase)) updatedArg = true;
                else if (string.Equals(args[i], "--theme", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    themeArg = args[++i];
            }

            UpdateChecker.CleanupOldExecutable();

            if (!string.IsNullOrEmpty(themeArg))
            {
                var st = AppStorage.LoadSettings();
                st.ActiveTheme = themeArg;
                AppStorage.SaveSettings(st);
                Theme.ApplyTheme(themeArg, true);
            }

            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName))
            using (var themeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ThemeEventName))
            {
                if (!createdNew && updatedArg)
                {
                    try { createdNew = mutex.WaitOne(TimeSpan.FromSeconds(5)); }
                    catch (AbandonedMutexException) { createdNew = true; }
                }
                if (!createdNew)
                {
                    if (!string.IsNullOrEmpty(themeArg)) themeEvent.Set();
                    else showEvent.Set();
                    return;
                }

                // Global resilience: never silently crash or pop up raw .NET error dialogs
                AppDomain.CurrentDomain.UnhandledException += (s, e) => LogError("AppDomain", e.ExceptionObject as Exception);
                TaskScheduler.UnobservedTaskException += (s, e) =>
                {
                    LogError("Task", e.Exception);
                    e.SetObserved();
                };

                // Auto-heal Run registry entry if the user moved Agents.exe while Start with Windows is enabled
                if (AppStorage.IsAutoStartEnabled())
                    AppStorage.SetAutoStart(true);

                // Sync global instructions & Windows 11 skills on startup
                AgentsInstructionsManager.SyncSkills();

                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.DispatcherUnhandledException += (s, e) =>
                {
                    LogError("Dispatcher", e.Exception);
                    e.Handled = true;
                };

                var startupSettings = AppStorage.LoadSettings();
                Theme.ApplyTheme(startupSettings.ActiveTheme, false);
                RebuildTrayIcons();

                _flyout = new FlyoutWindow(
                    () => RefreshUsageAsync(true),
                    urgent =>
                    {
                        _isUrgent = urgent;
                        if (_trayIcon != null)
                            _trayIcon.Icon = urgent ? _urgentIcon : _normalIcon;
                    },
                    (title, body) => ShowBalloon(title, body, ToolTipIcon.Info));

                SetupTrayIcon();
                SetupGlobalHotkey();
                SetupUsageWatcher(app);

                _trimTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                _trimTimer.Tick += (s, e) =>
                {
                    _trimTimer.Stop();
                    TrimWorkingSetNow();
                };

                _wakeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                _wakeTimer.Tick += (s, e) =>
                {
                    _wakeTimer.Stop();
                    var t = RefreshUsageAsync(false);
                };

                // Sync automatically when Windows 11 switches Dark <-> Light theme
                _prefHandler = (s, e) =>
                {
                    if (e.Category == UserPreferenceCategory.General || e.Category == UserPreferenceCategory.Color)
                    {
                        app.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            _flyout.ApplyActiveTheme(false);
                            RebuildTrayIcons();
                            ApplyTrayMenuTheme();
                            if (_trayIcon != null)
                                _trayIcon.Icon = _isUrgent ? _urgentIcon : _normalIcon;
                        }));
                    }
                };
                SystemEvents.UserPreferenceChanged += _prefHandler;

                // Sleep / Wake resilience: wait 4s for Wi-Fi after resume, then refresh cleanly
                _powerHandler = (s, e) =>
                {
                    if (e.Mode == PowerModes.Resume)
                    {
                        app.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (_wakeTimer != null)
                            {
                                _wakeTimer.Stop();
                                _wakeTimer.Start();
                            }
                        }));
                    }
                    else if (e.Mode == PowerModes.Suspend)
                    {
                        app.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (_flyout != null) _flyout.StopTimers();
                            if (_wakeTimer != null) _wakeTimer.Stop();
                        }));
                    }
                };
                SystemEvents.PowerModeChanged += _powerHandler;

                // Refresh when unlocking the desktop after being away
                _sessionSwitchHandler = (s, e) =>
                {
                    if (e.Reason == SessionSwitchReason.SessionUnlock)
                    {
                        app.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (_wakeTimer != null)
                            {
                                _wakeTimer.Stop();
                                _wakeTimer.Start();
                            }
                        }));
                    }
                };
                SystemEvents.SessionSwitch += _sessionSwitchHandler;

                // Clean shutdown on Windows logoff / reboot
                _sessionEndingHandler = (s, e) =>
                {
                    try
                    {
                        if (_refreshTimer != null) _refreshTimer.Stop();
                        if (_watcherDebounceTimer != null) _watcherDebounceTimer.Stop();
                        if (_wakeTimer != null) _wakeTimer.Stop();
                        if (_trimTimer != null) _trimTimer.Stop();
                        if (_flyout != null) _flyout.StopTimers();
                        if (_trayIcon != null) _trayIcon.Visible = false;
                        app.Shutdown();
                    }
                    catch { }
                };
                SystemEvents.SessionEnding += _sessionEndingHandler;

                // Refresh calmly when internet returns instead of polling offline every 30s
                _netHandler = (s, e) =>
                {
                    if (e.IsAvailable)
                    {
                        app.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (_wakeTimer != null)
                            {
                                _wakeTimer.Stop();
                                _wakeTimer.Start();
                            }
                        }));
                    }
                };
                System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += _netHandler;

                var listener = new Thread(() =>
                {
                    while (true)
                    {
                        int idx = WaitHandle.WaitAny(new WaitHandle[] { showEvent, themeEvent });
                        if (idx == 0)
                            app.Dispatcher.BeginInvoke(new Action(() => _flyout.ShowAtTaskbar()));
                        else if (idx == 1)
                            app.Dispatcher.BeginInvoke(new Action(() => _flyout.ApplyActiveTheme(true)));
                    }
                })
                { IsBackground = true };
                listener.Start();

                var settings = AppStorage.LoadSettings();
                _refreshTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(Math.Max(30, settings.RefreshIntervalSec))
                };
                _refreshTimer.Tick += (s, e) => { var t = RefreshUsageAsync(false); };
                _refreshTimer.Start();

                // Seed last display snapshot immediately so startup never flashes the Add-provider grid.
                if (!_sessionDemoMode)
                {
                    var snap = AppStorage.LoadSnapshot();
                    if (snap.Count > 0)
                    {
                        _flyout.SeedCachedRecords(snap);
                        UpdateTrayTooltip(snap);
                    }
                }

                app.Dispatcher.BeginInvoke(new Action(async () =>
                {
                    if (openArg || _sessionDemoMode)
                        _flyout.ShowAtTaskbar();
                    await RefreshUsageAsync(false);
                    if (!openArg && !_sessionDemoMode)
                        ScheduleWorkingSetTrim();
                    await CheckForUpdatesAsync(false);
                }));

                app.Run();

                if (_prefHandler != null)
                {
                    SystemEvents.UserPreferenceChanged -= _prefHandler;
                    _prefHandler = null;
                }
                if (_powerHandler != null)
                {
                    SystemEvents.PowerModeChanged -= _powerHandler;
                    _powerHandler = null;
                }
                if (_sessionSwitchHandler != null)
                {
                    SystemEvents.SessionSwitch -= _sessionSwitchHandler;
                    _sessionSwitchHandler = null;
                }
                if (_sessionEndingHandler != null)
                {
                    SystemEvents.SessionEnding -= _sessionEndingHandler;
                    _sessionEndingHandler = null;
                }
                if (_netHandler != null)
                {
                    System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged -= _netHandler;
                    _netHandler = null;
                }
                if (_refreshTimer != null) _refreshTimer.Stop();
                if (_watcherDebounceTimer != null) _watcherDebounceTimer.Stop();
                if (_wakeTimer != null) _wakeTimer.Stop();
                if (_trimTimer != null) _trimTimer.Stop();
                if (_flyout != null) _flyout.StopTimers();
                if (_usageWatcher != null) _usageWatcher.Dispose();
                if (_hotkey != null) _hotkey.Dispose();
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                }
                if (_trayMenu != null) _trayMenu.Dispose();
                if (_trayMenuFont != null) _trayMenuFont.Dispose();
                if (_normalIcon != null) _normalIcon.Dispose();
                if (_urgentIcon != null) _urgentIcon.Dispose();
            }
        }

        private static void RebuildTrayIcons()
        {
            bool darkTaskbar = Theme.IsWindowsSystemDarkMode();
            var fg = darkTaskbar ? Color.FromArgb(243, 245, 248) : Color.FromArgb(28, 30, 36);
            var eyeBg = darkTaskbar ? Color.FromArgb(32, 34, 41) : Color.FromArgb(243, 243, 243);
            var urgent = darkTaskbar ? Color.FromArgb(255, 107, 122) : Color.FromArgb(196, 43, 28);

            var oldNormal = _normalIcon;
            var oldUrgent = _urgentIcon;
            _normalIcon = CreateRobotTrayIcon(fg, eyeBg);
            _urgentIcon = CreateRobotTrayIcon(urgent, eyeBg);
            if (_trayIcon != null)
                _trayIcon.Icon = _isUrgent ? _urgentIcon : _normalIcon;
            if (oldNormal != null) oldNormal.Dispose();
            if (oldUrgent != null) oldUrgent.Dispose();
        }

        private static void ApplyTrayMenuTheme()
        {
            if (_trayMenu == null) return;
            bool dark = Theme.IsDarkMode;
            var renderer = new FluentMenuRenderer(dark);
            var fg = dark ? Color.FromArgb(243, 245, 248) : Color.FromArgb(27, 27, 27);
            var bg = dark ? Color.FromArgb(32, 34, 41) : Color.FromArgb(249, 249, 249);
            _trayMenu.Renderer = renderer;
            _trayMenu.ForeColor = fg;
            _trayMenu.BackColor = bg;
            if (_themeMenu != null && _themeMenu.HasDropDownItems)
            {
                _themeMenu.DropDown.Renderer = renderer;
                _themeMenu.DropDown.ForeColor = fg;
                _themeMenu.DropDown.BackColor = bg;
            }
            if (_hotkeyMenu != null && _hotkeyMenu.HasDropDownItems)
            {
                _hotkeyMenu.DropDown.Renderer = renderer;
                _hotkeyMenu.DropDown.ForeColor = fg;
                _hotkeyMenu.DropDown.BackColor = bg;
            }
        }

        private static void SetupGlobalHotkey()
        {
            _hotkey = new GlobalHotkeyManager(() =>
            {
                if (Application.Current == null || _flyout == null) return;
                Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_flyout.IsVisible)
                        _flyout.HideFlyout();
                    else
                    {
                        _flyout.ShowAtTaskbar();
                        var t = RefreshUsageAsync(false);
                    }
                }));
            });
            ApplyGlobalHotkeyFromSettings(false);
        }

        private static void ApplyGlobalHotkeyFromSettings(bool notifyOnFallback)
        {
            if (_hotkey == null) return;
            var st = AppStorage.LoadSettings();
            if (!st.HotkeyEnabled || string.IsNullOrWhiteSpace(st.HotkeyCombo))
            {
                _hotkey.Unregister();
                return;
            }
            if (_hotkey.Register(st.HotkeyCombo)) return;
            // Fallback if default Ctrl+Shift+A is already used by another app
            foreach (var alt in GlobalHotkeyManager.PresetCombos)
            {
                if (string.Equals(alt, st.HotkeyCombo, StringComparison.OrdinalIgnoreCase)) continue;
                if (_hotkey.Register(alt))
                {
                    if (notifyOnFallback)
                        ShowBalloon("Hotkey already in use", st.HotkeyCombo + " is busy; using " + alt + " instead.", ToolTipIcon.Warning);
                    return;
                }
            }
            if (notifyOnFallback)
                ShowBalloon("Hotkey unavailable", "Could not register " + st.HotkeyCombo + " (already taken by another app).", ToolTipIcon.Warning);
        }

        private static void PopulateHotkeyMenu()
        {
            if (_hotkeyMenu == null) return;
            var st = AppStorage.LoadSettings();
            string active = _hotkey != null ? _hotkey.ActiveCombo : "";

            if (_hotkeyMenu.DropDownItems.Count == 0)
            {
                foreach (var combo in GlobalHotkeyManager.PresetCombos)
                {
                    string c = combo;
                    var mi = new ToolStripMenuItem(c) { Tag = c };
                    mi.Click += (s, e) =>
                    {
                        var ns = AppStorage.LoadSettings();
                        ns.HotkeyEnabled = true;
                        ns.HotkeyCombo = c;
                        AppStorage.SaveSettings(ns);
                        ApplyGlobalHotkeyFromSettings(true);
                        PopulateHotkeyMenu();
                    };
                    _hotkeyMenu.DropDownItems.Add(mi);
                }
                var offItem = new ToolStripMenuItem("Off") { Tag = "__off__" };
                offItem.Click += (s, e) =>
                {
                    var ns = AppStorage.LoadSettings();
                    ns.HotkeyEnabled = false;
                    AppStorage.SaveSettings(ns);
                    ApplyGlobalHotkeyFromSettings(false);
                    PopulateHotkeyMenu();
                };
                _hotkeyMenu.DropDownItems.Add(new ToolStripSeparator());
                _hotkeyMenu.DropDownItems.Add(offItem);
            }

            foreach (ToolStripItem item in _hotkeyMenu.DropDownItems)
            {
                var mi = item as ToolStripMenuItem;
                if (mi == null) continue;
                string tag = mi.Tag as string;
                if (tag == "__off__") mi.Checked = !st.HotkeyEnabled;
                else mi.Checked = st.HotkeyEnabled && string.Equals(active, tag, StringComparison.OrdinalIgnoreCase);
            }
            ApplyTrayMenuTheme();
        }

        private static void PopulateThemeMenu()
        {
            if (_themeMenu == null) return;
            var slugs = Theme.ListAllThemeSlugs();
            string current = AppStorage.LoadSettings().ActiveTheme ?? "auto";
            bool needsRebuild = _themeMenu.DropDownItems.Count != slugs.Count;
            if (!needsRebuild)
            {
                for (int i = 0; i < slugs.Count; i++)
                {
                    if (!string.Equals(_themeMenu.DropDownItems[i].Tag as string, slugs[i], StringComparison.OrdinalIgnoreCase))
                    {
                        needsRebuild = true;
                        break;
                    }
                }
            }
            if (needsRebuild)
            {
                _themeMenu.DropDownItems.Clear();
                foreach (var slug in slugs)
                {
                    string sSlug = slug;
                    string label = string.Equals(sSlug, "auto", StringComparison.OrdinalIgnoreCase)
                        ? "System (Windows Auto)"
                        : sSlug;
                    var ti = new ToolStripMenuItem(label) { Tag = sSlug };
                    ti.Click += (sender, args) =>
                    {
                        var st = AppStorage.LoadSettings();
                        st.ActiveTheme = sSlug;
                        AppStorage.SaveSettings(st);
                        _flyout.ApplyActiveTheme(sSlug != "auto");
                        ApplyTrayMenuTheme();
                        RebuildTrayIcons();
                        _flyout.ShowAtTaskbar();
                    };
                    _themeMenu.DropDownItems.Add(ti);
                }
            }
            foreach (ToolStripItem item in _themeMenu.DropDownItems)
            {
                var mi = item as ToolStripMenuItem;
                if (mi != null)
                    mi.Checked = string.Equals(mi.Tag as string, current, StringComparison.OrdinalIgnoreCase);
            }
            ApplyTrayMenuTheme();
        }

        private static void SetupUsageWatcher(Application app)
        {
            try
            {
                AppPaths.EnsureDirs();
                _watcherDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                _watcherDebounceTimer.Tick += (s, e) =>
                {
                    _watcherDebounceTimer.Stop();
                    var t = RefreshUsageAsync(false);
                };
                _usageWatcher = new FileSystemWatcher(AppPaths.UsageDir, "*.json")
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime,
                    EnableRaisingEvents = true
                };
                FileSystemEventHandler onChange = (s, e) =>
                {
                    app.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _watcherDebounceTimer.Stop();
                        _watcherDebounceTimer.Start();
                    }));
                };
                _usageWatcher.Changed += onChange;
                _usageWatcher.Created += onChange;
                _usageWatcher.Deleted += onChange;
            }
            catch { }
        }

        private static void ShowBalloon(string title, string body, ToolTipIcon icon)
        {
            if (_trayIcon == null) return;
            try
            {
                _trayIcon.BalloonTipTitle = title ?? "Agents Usage";
                _trayIcon.BalloonTipText = body ?? "";
                _trayIcon.BalloonTipIcon = icon;
                _trayIcon.ShowBalloonTip(4000);
            }
            catch { }
        }

        private static void SetupTrayIcon()
        {
            _trayMenu = new ContextMenuStrip();
            _trayMenuFont = new Font("Segoe UI Variable Text", 9.5f);
            _trayMenu.Font = _trayMenuFont;
            ApplyTrayMenuTheme();
            var menu = _trayMenu;

            var openItem = new ToolStripMenuItem("Open Agents Usage");
            openItem.Click += (s, e) => _flyout.ShowAtTaskbar();

            var launchItem = new ToolStripMenuItem("Launch Default Agent");
            launchItem.Click += (s, e) =>
            {
                var st = AppStorage.LoadSettings();
                if (string.IsNullOrEmpty(st.DefaultAgent))
                    _flyout.ShowAtTaskbar("add");
                else
                    Launcher.LaunchAgentTerminal(st.DefaultAgent);
            };

            var addItem = new ToolStripMenuItem("Add Subscription / Agent...");
            addItem.Click += (s, e) => _flyout.ShowAtTaskbar("add");

            var refreshItem = new ToolStripMenuItem("Refresh Usage");
            refreshItem.Click += (s, e) => { var t = RefreshUsageAsync(true); };

            var agentsMdItem = new ToolStripMenuItem("Edit AGENTS.md");
            agentsMdItem.Click += (s, e) => AgentsInstructionsManager.OpenInEditor();

            // Theme submenu (populate upfront and update checks in place to avoid WinForms click drops)
            _themeMenu = new ToolStripMenuItem("Theme");
            _themeMenu.DropDownOpening += (s, e) => PopulateThemeMenu();
            PopulateThemeMenu();
            var themeMenu = _themeMenu;

            var syncItem = new ToolStripMenuItem("Cross-Device Sync Folder...");
            syncItem.Checked = AppStorage.LoadSettings().SyncMode;
            syncItem.Click += (s, e) =>
            {
                var st = AppStorage.LoadSettings();
                if (st.SyncMode)
                {
                    st.SyncMode = false;
                    AppStorage.SaveSettings(st);
                    syncItem.Checked = false;
                    var t = RefreshUsageAsync(true);
                    return;
                }
                using (var dlg = new FolderBrowserDialog())
                {
                    dlg.Description = "Choose a synced folder (OneDrive, Dropbox, Syncthing) to merge usage across PCs:";
                    if (!string.IsNullOrEmpty(st.SyncDir) && Directory.Exists(st.SyncDir))
                        dlg.SelectedPath = st.SyncDir;
                    if (dlg.ShowDialog() == DialogResult.OK)
                    {
                        st.SyncDir = dlg.SelectedPath;
                        st.SyncMode = true;
                        AppStorage.SaveSettings(st);
                        syncItem.Checked = true;
                        var t = RefreshUsageAsync(true);
                    }
                }
            };

            var demoItem = new ToolStripMenuItem("Demo Preview Mode");
            demoItem.Checked = AppStorage.LoadSettings().DemoMode;
            demoItem.Click += (s, e) =>
            {
                var st = AppStorage.LoadSettings();
                st.DemoMode = !st.DemoMode;
                AppStorage.SaveSettings(st);
                demoItem.Checked = st.DemoMode;
                var t = RefreshUsageAsync(true);
            };

            var startupItem = new ToolStripMenuItem("Start with Windows");
            startupItem.Checked = AppStorage.IsAutoStartEnabled();
            startupItem.Click += (s, e) =>
            {
                bool next = !AppStorage.IsAutoStartEnabled();
                AppStorage.SetAutoStart(next);
                startupItem.Checked = next;
            };

            var updateItem = new ToolStripMenuItem("Check for updates (" + AppInfo.VersionTag + ")");
            updateItem.Click += (s, e) => { var t = CheckForUpdatesAsync(true); };

            var exitItem = new ToolStripMenuItem("Exit");
            exitItem.Click += (s, e) => Application.Current.Shutdown();

            menu.Items.Add(openItem);
            menu.Items.Add(launchItem);
            menu.Items.Add(addItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(refreshItem);
            menu.Items.Add(agentsMdItem);
            menu.Items.Add(themeMenu);
            menu.Items.Add(syncItem);
            menu.Items.Add(new ToolStripSeparator());
            _hotkeyMenu = new ToolStripMenuItem("Global Hotkey");
            _hotkeyMenu.DropDownOpening += (s, e) => PopulateHotkeyMenu();
            PopulateHotkeyMenu();

            menu.Items.Add(demoItem);
            menu.Items.Add(startupItem);
            menu.Items.Add(_hotkeyMenu);
            if (!UpdateChecker.IsRunningAsMsix())
                menu.Items.Add(updateItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);

            _trayIcon = new NotifyIcon
            {
                Icon = _normalIcon,
                Text = "Agents Usage",
                Visible = true,
                ContextMenuStrip = menu
            };

            _trayIcon.BalloonTipClicked += (s, e) =>
            {
                if (_latestUpdateInfo != null && _latestUpdateInfo.UpdateAvailable && !UpdateChecker.IsRunningAsMsix())
                {
                    _flyout.ShowAtTaskbar();
                    var t = UpdateChecker.InstallUpdateWithPromptAsync(_latestUpdateInfo, status =>
                    {
                        if (Application.Current != null)
                            Application.Current.Dispatcher.BeginInvoke(new Action(() => _flyout.SetUpdateStatusText(status)));
                    });
                }
                else
                {
                    _flyout.ShowAtTaskbar();
                }
            };

            _trayIcon.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    if (_flyout.IsVisible || (DateTime.UtcNow - _flyout.LastDeactivatedUtc).TotalMilliseconds < 220)
                    {
                        _flyout.HideFlyout();
                    }
                    else
                    {
                        _flyout.ShowAtTaskbar();
                        var t = RefreshUsageAsync(false);
                    }
                }
                else if (e.Button == MouseButtons.Middle)
                {
                    var t = RefreshUsageAsync(true);
                }
            };
        }

        private static string _lastNotifiedVersion = "";
        private static UpdateInfo _latestUpdateInfo;

        private static async Task CheckForUpdatesAsync(bool manual)
        {
            if (UpdateChecker.IsRunningAsMsix()) return;
            try
            {
                var info = await UpdateChecker.CheckAsync(manual).ConfigureAwait(false);
                if (Application.Current == null) return;
                Application.Current.Dispatcher.Invoke(() =>
                {
                    _latestUpdateInfo = info;
                    if (_flyout != null) _flyout.SetUpdateAvailable(info);
                    if (info.UpdateAvailable && (manual || _lastNotifiedVersion != info.LatestVersion))
                    {
                        _lastNotifiedVersion = info.LatestVersion;
                        ShowBalloon(
                            "Agents Usage v" + info.LatestVersion + " available",
                            "Click this notification or 'Update v" + info.LatestVersion + "' to install in one click.",
                            ToolTipIcon.Info);
                    }
                    else if (manual && !info.UpdateAvailable)
                    {
                        ShowBalloon(
                            "Agents Usage is up to date",
                            "You are running " + AppInfo.VersionTag + ".",
                            ToolTipIcon.Info);
                    }
                });
            }
            catch { }
        }

        private static async Task RefreshUsageAsync(bool force)
        {
            if (_isRefreshing) return;
            _isRefreshing = true;
            try
            {
                var settings = AppStorage.LoadSettings();
                if (_sessionDemoMode) settings.DemoMode = true;
                var recordsTask = Collectors.CollectAllAsync(settings, force);
                var localTask = Collectors.DiscoverLocalRuntimesAsync();
                await Task.WhenAll(recordsTask, localTask);

                var records = recordsTask.Result;
                var local = localTask.Result;

                if (Application.Current != null)
                {
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        _flyout.UpdateData(records, local);
                        UpdateTrayTooltip(records);
                        AdjustPollingAndCheckAlerts(settings, records);
                    });
                }
            }
            catch { }
            finally
            {
                _isRefreshing = false;
            }
        }

        private static void AdjustPollingAndCheckAlerts(AppSettings settings, List<AgentRecord> records)
        {
            bool retryAdvised = false;
            bool nearLimit = false;
            double threshold = Math.Max(50, Math.Min(100, settings.SwitchAlertThreshold)) / 100.0;
            double nearFrom = Math.Min(0.80, threshold - 0.15);

            var multiProviders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in records)
            {
                counts[r.Id] = (counts.ContainsKey(r.Id) ? counts[r.Id] : 0) + 1;
                if (counts[r.Id] > 1) multiProviders.Add(r.Id);
            }

            foreach (var r in records)
            {
                if (r.RetryAdvised) retryAdvised = true;
                if (!multiProviders.Contains(r.Id) || r.Account == null || !r.Account.Active) continue;

                foreach (var l in r.Limits)
                {
                    string alertKey = r.LineId + ":" + l.Title;
                    if (l.Percent >= nearFrom) nearLimit = true;
                    if (l.Percent >= threshold)
                    {
                        if (_alertedAccounts.Add(alertKey))
                        {
                            string acctName = string.IsNullOrEmpty(r.Account.Label) ? r.Account.Id : r.Account.Label;
                            ShowBalloon(
                                r.Name + " (" + acctName + ") at " + (int)Math.Round(l.Percent * 100) + "%",
                                "Near your " + l.Title + " limit. Open Agents Usage to switch accounts.",
                                ToolTipIcon.Warning);
                        }
                    }
                    else if (l.Percent < Math.Max(0.50, threshold - 0.10))
                    {
                        _alertedAccounts.Remove(alertKey);
                    }
                }
            }

            if (_refreshTimer != null)
            {
                bool online = Collectors.IsNetworkAvailable();
                int sec = !online ? Math.Max(300, settings.RefreshIntervalSec)
                    : retryAdvised ? 120
                    : nearLimit ? Math.Min(180, settings.RefreshIntervalSec)
                    : Math.Max(30, settings.RefreshIntervalSec);
                var targetSpan = TimeSpan.FromSeconds(sec);
                if (_refreshTimer.Interval != targetSpan)
                    _refreshTimer.Interval = targetSpan;
            }
        }

        private static void UpdateTrayTooltip(List<AgentRecord> records)
        {
            if (_trayIcon == null) return;
            if (records == null || records.Count == 0)
            {
                _trayIcon.Text = "Agents Usage · Click to add a subscription";
                return;
            }
            var urgentParts = new List<string>();
            var parts = new List<string>();
            foreach (var r in records)
            {
                if (r.Account != null && !r.Account.Active) continue;
                var best = FlyoutWindow.BindingWindow(r);
                if (best != null)
                {
                    int pct = (int)Math.Round(best.Percent * 100);
                    parts.Add(r.Name + " " + pct + "%");
                    if (best.Percent >= 0.90)
                    {
                        string wName = string.IsNullOrEmpty(best.Title) ? "" : " " + best.Title;
                        urgentParts.Add(r.Name + wName + " " + pct + "%");
                    }
                }
                else if (r.UsageStatusText == "Out of credits")
                {
                    urgentParts.Add(r.Name + " out of credits");
                }
                else if (r.Balance != null && r.Balance.Funded > 0 && (r.Balance.Remaining / r.Balance.Funded) <= 0.10)
                {
                    int leftPct = (int)Math.Round((r.Balance.Remaining / r.Balance.Funded) * 100);
                    urgentParts.Add(r.Name + " " + leftPct + "% left");
                }
                else if (r.Spend != null && r.Spend.Cap > 0 && (r.Spend.Amount / r.Spend.Cap) >= 0.90)
                {
                    int capPct = (int)Math.Round((r.Spend.Amount / r.Spend.Cap) * 100);
                    urgentParts.Add(r.Name + " " + capPct + "% cap");
                }
            }
            string tip;
            if (urgentParts.Count > 0)
            {
                tip = "Limit alert: " + urgentParts[0];
                if (urgentParts.Count > 1)
                    tip += " +" + (urgentParts.Count - 1) + " more";
            }
            else if (parts.Count > 0)
            {
                tip = "Agents Usage · " + string.Join(" · ", parts.ToArray());
            }
            else
            {
                long prompts = 0;
                foreach (var r in records)
                {
                    if (r.HasPromptStats) prompts += r.TodayPrompts;
                }
                tip = "Agents Usage · " + records.Count + (records.Count == 1 ? " subscription" : " subscriptions");
                if (prompts > 0) tip += " · " + prompts + " prompts today";
            }
            _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        private static Icon CreateRobotTrayIcon(Color fg, Color eyeBg)
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (var brush = new SolidBrush(fg))
                using (var pen = new Pen(fg, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(pen, 10, 8, 7, 4);
                    g.DrawLine(pen, 22, 8, 25, 4);

                    using (var path = RoundedRect(new RectangleF(5, 8, 22, 18), 8))
                    {
                        g.FillPath(brush, path);
                    }
                    g.FillEllipse(brush, 2.5f, 14, 4.5f, 7);
                    g.FillEllipse(brush, 25f, 14, 4.5f, 7);

                    using (var eyeBrush = new SolidBrush(eyeBg))
                    {
                        g.FillEllipse(eyeBrush, 9.5f, 14f, 4f, 4.5f);
                        g.FillEllipse(eyeBrush, 18.5f, 14f, 4f, 4.5f);
                    }
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    return (Icon)Icon.FromHandle(hIcon).Clone();
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        private static GraphicsPath RoundedRect(RectangleF bounds, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2;
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private sealed class FluentColorTable : ProfessionalColorTable
        {
            private readonly bool _dark;
            public FluentColorTable(bool dark) { _dark = dark; }
            public override Color MenuBorder { get { return _dark ? Color.FromArgb(56, 61, 74) : Color.FromArgb(214, 214, 214); } }
            public override Color MenuItemBorder { get { return _dark ? Color.FromArgb(96, 205, 255) : Color.FromArgb(0, 103, 192); } }
            public override Color MenuItemSelected { get { return _dark ? Color.FromArgb(45, 49, 59) : Color.FromArgb(234, 234, 234); } }
            public override Color ToolStripDropDownBackground { get { return _dark ? Color.FromArgb(32, 34, 41) : Color.FromArgb(249, 249, 249); } }
            public override Color ImageMarginGradientBegin { get { return ToolStripDropDownBackground; } }
            public override Color ImageMarginGradientMiddle { get { return ToolStripDropDownBackground; } }
            public override Color ImageMarginGradientEnd { get { return ToolStripDropDownBackground; } }
            public override Color SeparatorDark { get { return _dark ? Color.FromArgb(50, 54, 66) : Color.FromArgb(218, 218, 218); } }
            public override Color SeparatorLight { get { return SeparatorDark; } }
        }

        private sealed class FluentMenuRenderer : ToolStripProfessionalRenderer
        {
            private readonly bool _dark;
            public FluentMenuRenderer(bool dark) : base(new FluentColorTable(dark)) { _dark = dark; }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = _dark ? Color.FromArgb(243, 245, 248) : Color.FromArgb(27, 27, 27);
                base.OnRenderItemText(e);
            }
        }
    }
}
