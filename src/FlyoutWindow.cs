using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace AgentsPlugin
{
    public sealed class FlyoutWindow : Window
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWCP_ROUND = 2;

        private readonly Func<Task> _onForceRefresh;
        private readonly Action<bool> _onUrgentChanged;
        private readonly Action<string, string> _onNotify;

        private AppSettings _settings;
        private bool _hasLoadedOnce;
        private List<AgentRecord> _records = new List<AgentRecord>();
        private List<LocalModelInfo> _localOffers = new List<LocalModelInfo>();

        private string _viewMode = "list";
        private string _moreGroup = "";
        private ProviderDef _setupProvider;
        private bool _setupReauth;
        private string _confirmDeleteLineId = "";
        private string _renamingCredId = "";
        private int _makesOpenIndex = -1;
        private int _selectedIndex = -1;
        private string _noticeBanner = "";
        private string _pendingMakeKind = "";

        private readonly List<string> _summaryPhrases = new List<string>();
        private int _phraseIdx;
        private readonly DispatcherTimer _phraseTimer;
        private readonly DispatcherTimer _countdownTimer;

        private readonly Border _outerBorder;
        private readonly StackPanel _rootCol;
        private readonly ScrollViewer _scrollViewer;
        private readonly Grid _heroIconSlot;
        private readonly TextBlock _heroTitle;
        private readonly TextBlock _heroVersion;
        private readonly TextBlock _updateBadge;
        private readonly TextBlock _heroMeta;
        private readonly StackPanel _heroButtons;
        private readonly StackPanel _bodyStack;
        private string _latestReleaseUrl = AppInfo.ReleasesUrl;
        private UpdateInfo _latestUpdate;

        public DateTime LastDeactivatedUtc { get; private set; }

        public FlyoutWindow(Func<Task> onForceRefresh, Action<bool> onUrgentChanged, Action<string, string> onNotify = null)
        {
            LastDeactivatedUtc = DateTime.MinValue;
            _onForceRefresh = onForceRefresh;
            _onUrgentChanged = onUrgentChanged;
            _onNotify = onNotify;
            _settings = AppStorage.LoadSettings();
            Theme.ApplyTheme(_settings.ActiveTheme, false);

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Width = Theme.PanelWidth;
            SizeToContent = SizeToContent.Height;
            Background = Theme.BgBrush;
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;

            SourceInitialized += (s, e) => ApplyWindows11DwmStyling();

            _outerBorder = new Border
            {
                Background = Theme.BgBrush,
                BorderBrush = Theme.BorderSubtleBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(Theme.PanelPadding, 14, Theme.PanelPadding, 14)
            };

            _rootCol = new StackPanel { Orientation = Orientation.Vertical };

            // Hero Header
            var heroGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _heroIconSlot = new Grid
            {
                Width = 30,
                Height = 30,
                Margin = new Thickness(0, 0, 11, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_heroIconSlot, 0);
            heroGrid.Children.Add(_heroIconSlot);

            var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _heroTitle = new TextBlock
            {
                Text = AppInfo.Name,
                FontFamily = Theme.DisplayFont,
                FontSize = 15.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.FgBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            _heroVersion = new TextBlock
            {
                Text = AppInfo.VersionTag,
                FontFamily = Theme.UiFont,
                FontSize = 10.5,
                Foreground = Theme.DimBrush,
                Margin = new Thickness(6, 3, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = "Open " + AppInfo.RepoOwner + "/" + AppInfo.RepoName + " releases"
            };
            _heroVersion.MouseLeftButtonUp += (s, e) => Launcher.OpenUrl(AppInfo.ReleasesUrl);
            _updateBadge = new TextBlock
            {
                Text = "",
                FontFamily = Theme.UiFont,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.AccentBrush,
                Margin = new Thickness(7, 3, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                Visibility = Visibility.Collapsed
            };
            _updateBadge.MouseLeftButtonUp += (s, e) =>
            {
                if (_latestUpdate != null && _latestUpdate.UpdateAvailable && !UpdateChecker.IsRunningAsMsix())
                {
                    var t = UpdateChecker.InstallUpdateWithPromptAsync(_latestUpdate, status =>
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            _updateBadge.Text = status;
                            _updateBadge.Visibility = Visibility.Visible;
                        }));
                    });
                }
                else
                {
                    Launcher.OpenUrl(_latestReleaseUrl);
                }
            };
            titleRow.Children.Add(_heroTitle);
            titleRow.Children.Add(_heroVersion);
            titleRow.Children.Add(_updateBadge);
            _heroMeta = new TextBlock
            {
                Text = "Ready to build",
                FontFamily = Theme.UiFont,
                FontSize = 11.5,
                Foreground = Theme.DimBrush,
                Margin = new Thickness(0, 1, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            titleStack.Children.Add(titleRow);
            titleStack.Children.Add(_heroMeta);
            Grid.SetColumn(titleStack, 1);
            heroGrid.Children.Add(titleStack);

            _heroButtons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_heroButtons, 2);
            heroGrid.Children.Add(_heroButtons);

            _rootCol.Children.Add(heroGrid);

            _bodyStack = new StackPanel { Orientation = Orientation.Vertical };
            _scrollViewer = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _bodyStack
            };
            _rootCol.Children.Add(_scrollViewer);

            _outerBorder.Child = _rootCol;
            Content = _outerBorder;

            Deactivated += (s, e) =>
            {
                LastDeactivatedUtc = DateTime.UtcNow;
                StopTimers();
                Hide();
            };

            IsVisibleChanged += (s, e) =>
            {
                if (!IsVisible)
                {
                    StopTimers();
                    // Release rendered card tree & trigger gentle idle working-set trim
                    _bodyStack.Children.Clear();
                    Program.ScheduleWorkingSetTrim();
                }
            };

            Closed += (s, e) => StopTimers();

            PreviewKeyDown += OnFlyoutKeyDown;

            _phraseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2800) };
            _phraseTimer.Tick += (s, e) => CycleSummaryPhrase();

            _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _countdownTimer.Tick += (s, e) =>
            {
                if (IsVisible && _viewMode == "list") Render();
            };
        }

        public void StopTimers()
        {
            if (_phraseTimer != null) _phraseTimer.Stop();
            if (_countdownTimer != null) _countdownTimer.Stop();
        }

        public void HideFlyout()
        {
            StopTimers();
            Hide();
        }

        private void ApplyWindows11DwmStyling()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                int dark = Theme.IsDarkMode ? 1 : 0;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                int round = DWMWCP_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
                var c = Theme.BorderSubtleColor;
                int borderRef = (c.B << 16) | (c.G << 8) | c.R;
                DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderRef, sizeof(int));
            }
            catch { }
        }

        public void ApplyActiveTheme(bool applyWallpaper = false)
        {
            _settings = AppStorage.LoadSettings();
            Theme.ApplyTheme(_settings.ActiveTheme, applyWallpaper);
            Background = Theme.BgBrush;
            _outerBorder.Background = Theme.BgBrush;
            _outerBorder.BorderBrush = Theme.BorderSubtleBrush;
            _heroTitle.Foreground = Theme.FgBrush;
            _heroVersion.Foreground = Theme.DimBrush;
            _updateBadge.Foreground = Theme.AccentBrush;
            _heroMeta.Foreground = Theme.DimBrush;
            ApplyWindows11DwmStyling();
            if (IsVisible)
            {
                Render();
                PositionNearTaskbar();
            }
        }

        public void SetUpdateStatusText(string status)
        {
            _updateBadge.Text = status ?? "";
            _updateBadge.Visibility = string.IsNullOrEmpty(status) ? Visibility.Collapsed : Visibility.Visible;
        }

        public void SetUpdateAvailable(UpdateInfo info)
        {
            _latestUpdate = info;
            if (info != null && info.UpdateAvailable)
            {
                _latestReleaseUrl = !string.IsNullOrEmpty(info.ReleaseUrl) ? info.ReleaseUrl : AppInfo.ReleasesUrl;
                _updateBadge.Text = "· Update v" + info.LatestVersion;
                _updateBadge.ToolTip = "Click to download, verify SHA-256, and update automatically";
                _updateBadge.Visibility = Visibility.Visible;
            }
            else
            {
                _updateBadge.Visibility = Visibility.Collapsed;
            }
        }

        public void PositionNearTaskbar()
        {
            UpdateLayout();
            var cursor = System.Windows.Forms.Cursor.Position;
            var screen = System.Windows.Forms.Screen.FromPoint(cursor);
            var work = screen.WorkingArea;

            var source = PresentationSource.FromVisual(this);
            double dpiX = 1.0, dpiY = 1.0;
            if (source != null && source.CompositionTarget != null)
            {
                dpiX = source.CompositionTarget.TransformToDevice.M11;
                dpiY = source.CompositionTarget.TransformToDevice.M22;
            }

            double workRight = work.Right / dpiX;
            double workBottom = work.Bottom / dpiY;
            double workLeft = work.Left / dpiX;
            double workTop = work.Top / dpiY;
            double maxH = Math.Max(320, (work.Height / dpiY) - 24);
            _scrollViewer.MaxHeight = maxH - 76;
            MaxHeight = maxH;
            UpdateLayout();

            double w = ActualWidth > 0 ? ActualWidth : Theme.PanelWidth;
            double h = ActualHeight > 0 ? ActualHeight : 420;
            double margin = 12;

            Left = Math.Max(workLeft + margin, workRight - w - margin);
            Top = Math.Max(workTop + margin, workBottom - h - margin);
        }

        public void SeedCachedRecords(List<AgentRecord> records)
        {
            if (records == null || records.Count == 0) return;
            _records = records;
            RebuildSummaryPhrases();
        }

        public void ShowAtTaskbar(string initialMode = null)
        {
            _settings = AppStorage.LoadSettings();
            if (!string.IsNullOrEmpty(initialMode)) _viewMode = initialMode;
            else if (_hasLoadedOnce && _records.Count == 0 && _viewMode == "list") _viewMode = "add";
            else _viewMode = "list";

            _confirmDeleteLineId = "";
            _renamingCredId = "";
            _makesOpenIndex = -1;

            Render();
            Show();
            Activate();
            PositionNearTaskbar();
            _phraseTimer.Start();
            _countdownTimer.Start();
        }

        public void UpdateData(List<AgentRecord> records, List<LocalModelInfo> localOffers)
        {
            _hasLoadedOnce = true;
            _records = records ?? new List<AgentRecord>();
            _localOffers = localOffers ?? new List<LocalModelInfo>();
            _settings = AppStorage.LoadSettings();
            if (!_settings.DemoMode)
                AppStorage.SaveSnapshot(_records);
            RebuildSummaryPhrases();

            bool urgent = IsAnyUrgent(_records);
            if (_onUrgentChanged != null) _onUrgentChanged(urgent);

            if (_viewMode == "add" && _records.Count > 0 && !IsVisible)
                _viewMode = "list";

            if (IsVisible)
            {
                Render();
                PositionNearTaskbar();
            }
        }

        // Window normalization helpers (rolling/weekly/monthly labels + model-scoped ticks).
        private static bool WindowIsLong(string text)
        {
            return text.Contains("week") || text.Contains("7-day") || text.Contains("seven")
                || text.Contains("month") || text.Contains("30-day");
        }

        private static long WindowSpanMs(string label)
        {
            string text = (label ?? "").ToLowerInvariant();
            if (text.Contains("month") || text.Contains("30-day")) return 30L * 24 * 3600 * 1000;
            if (WindowIsLong(text)) return 7L * 24 * 3600 * 1000;
            var hours = Regex.Match(text, @"(\d+)\s*-?\s*h(?:our)?\b");
            if (hours.Success) return long.Parse(hours.Groups[1].Value, CultureInfo.InvariantCulture) * 3600 * 1000;
            var mins = Regex.Match(text, @"(\d+)\s*-?\s*m(?:in(?:ute)?s?)?\b");
            if (mins.Success) return long.Parse(mins.Groups[1].Value, CultureInfo.InvariantCulture) * 60 * 1000;
            return 0;
        }

        private static string WindowTitle(string label)
        {
            string text = (label ?? "").ToLowerInvariant();
            if (text.Contains("month")) return "Monthly";
            if (WindowIsLong(text)) return "Weekly";
            if (text.Contains("session") || WindowSpanMs(label) > 0) return "Session";
            string plain = Regex.Replace(label ?? "", @"\s*\(.*\)\s*", "").Trim();
            return string.IsNullOrEmpty(plain) ? "Limit" : plain;
        }

        private static Tuple<string, string> ScopedPart(string title)
        {
            var m = Regex.Match(title ?? "", @"^(.+) (Session|Weekly|Monthly)$");
            return m.Success ? Tuple.Create(m.Groups[1].Value, m.Groups[2].Value) : null;
        }

        private static double ResetMsFor(LimitWindow w)
        {
            if (w == null || string.IsNullOrWhiteSpace(w.ResetsAt)) return -1;
            DateTimeOffset dt;
            if (!DateTimeOffset.TryParse(w.ResetsAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dt))
                return -1;
            return (dt - DateTimeOffset.UtcNow).TotalMilliseconds;
        }

        public static List<LimitWindow> DisplayWindows(AgentRecord rec)
        {
            var outList = new List<LimitWindow>();
            if (rec == null || rec.Limits == null) return outList;

            var normalized = new List<LimitWindow>();
            var now = DateTimeOffset.UtcNow;
            foreach (var entry in rec.Limits)
            {
                if (entry == null || entry.Percent < 0) continue;
                bool expired = false;
                if (!string.IsNullOrWhiteSpace(entry.ResetsAt))
                {
                    DateTimeOffset dt;
                    if (DateTimeOffset.TryParse(entry.ResetsAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dt) && dt <= now)
                        expired = true;
                }
                string title = !string.IsNullOrEmpty(entry.Title) ? entry.Title : WindowTitle(entry.Label);
                var copy = new LimitWindow
                {
                    Label = entry.Label,
                    Title = title,
                    Percent = expired ? 0 : Math.Max(0, Math.Min(1, entry.Percent)),
                    ResetsAt = expired ? "" : (entry.ResetsAt ?? ""),
                    Scoped = new List<LimitWindow>()
                };
                if (entry.Scoped != null)
                {
                    foreach (var sc in entry.Scoped)
                        copy.Scoped.Add(sc);
                }
                normalized.Add(copy);
            }

            var byTitle = new Dictionary<string, LimitWindow>(StringComparer.Ordinal);
            foreach (var w in normalized)
            {
                if (ScopedPart(w.Title) != null) continue;
                outList.Add(w);
                if (!byTitle.ContainsKey(w.Title))
                    byTitle[w.Title] = w;
            }
            foreach (var w in normalized)
            {
                var part = ScopedPart(w.Title);
                if (part == null) continue;
                LimitWindow baseWin;
                if (byTitle.TryGetValue(part.Item2, out baseWin))
                {
                    baseWin.Scoped.Add(new LimitWindow { Title = part.Item1, Percent = w.Percent, ResetsAt = w.ResetsAt });
                }
                else
                {
                    outList.Add(w);
                }
            }
            return outList;
        }

        public static LimitWindow BindingWindow(AgentRecord rec)
        {
            var windows = DisplayWindows(rec);
            LimitWindow best = null;
            foreach (var w in windows)
            {
                if (best == null || w.Percent > best.Percent)
                    best = w;
            }
            return best;
        }

        private static bool IsAnyUrgent(List<AgentRecord> records)
        {
            foreach (var r in records)
            {
                // An account not in use limits nothing until it's switched to.
                if (r.Account != null && !r.Account.Active) continue;
                var best = BindingWindow(r);
                if (best != null && best.Percent >= 0.90) return true;
                if (r.Balance != null && r.Balance.Funded > 0 && (r.Balance.Remaining / r.Balance.Funded) <= 0.10)
                    return true;
                if (r.Spend != null && r.Spend.Cap > 0 && (r.Spend.Amount / r.Spend.Cap) >= 0.90)
                    return true;
                if (r.UsageStatusText == "Out of credits")
                    return true;
            }
            return false;
        }

        private double MeasureValueColumnWidth()
        {
            try
            {
                double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                var ft = new FormattedText(
                    "00h 00m",
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    new Typeface(Theme.UiFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                    12,
                    Theme.DimBrush,
                    ppd);
                return Math.Ceiling(ft.Width);
            }
            catch
            {
                return Theme.ValueColumnWidth;
            }
        }

        public static List<string> BuildSummaryPhrases(List<AgentRecord> records)
        {
            var phrases = new List<string>();
            if (records == null) return phrases;

            long weekTokens = 0, todayTokens = 0, prompts = 0, sessions = 0;
            var byDay = new Dictionary<string, long>();
            var byModel = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

            foreach (var r in records)
            {
                todayTokens += r.TodayTotalTokens;
                if (r.HasPromptStats)
                {
                    prompts += r.TodayPrompts;
                    sessions += r.TodaySessions;
                }
                foreach (var d in r.RecentDays)
                {
                    weekTokens += d.MessageCount;
                    byDay[d.Date] = (byDay.ContainsKey(d.Date) ? byDay[d.Date] : 0) + d.MessageCount;
                }
                foreach (var kv in r.ModelUsage)
                {
                    long cur = byModel.ContainsKey(kv.Key) ? byModel[kv.Key] : 0;
                    byModel[kv.Key] = cur + kv.Value.Total;
                }
            }

            if (prompts > 0) phrases.Add(prompts + (prompts == 1 ? " prompt today" : " prompts today"));
            if (weekTokens > 0) phrases.Add(FormatTokens(weekTokens) + (weekTokens == 1 ? " token this week" : " tokens this week"));
            if (todayTokens > 0) phrases.Add(FormatTokens(todayTokens) + (todayTokens == 1 ? " token today" : " tokens today"));
            if (sessions > 0) phrases.Add(sessions + (sessions == 1 ? " session today" : " sessions today"));

            string topModel = null;
            long topVal = 0;
            foreach (var kv in byModel)
            {
                if (kv.Value > topVal) { topVal = kv.Value; topModel = kv.Key; }
            }
            if (!string.IsNullOrEmpty(topModel)) phrases.Add("Mostly " + topModel);

            string busiestDate = null;
            long busiestVal = 0;
            foreach (var kv in byDay)
            {
                if (kv.Value > busiestVal) { busiestVal = kv.Value; busiestDate = kv.Key; }
            }
            DateTime bdt;
            if (!string.IsNullOrEmpty(busiestDate) && DateTime.TryParse(busiestDate, out bdt))
                phrases.Add("Busiest day " + bdt.ToString("dddd", CultureInfo.InvariantCulture));

            if (phrases.Count == 0 && records.Count > 0)
                phrases.Add(records.Count + (records.Count == 1 ? " subscription active" : " subscriptions active"));

            return phrases;
        }

        private void RebuildSummaryPhrases()
        {
            _summaryPhrases.Clear();
            _summaryPhrases.AddRange(BuildSummaryPhrases(_records));
        }

        private void CycleSummaryPhrase()
        {
            if (_viewMode != "list" || _summaryPhrases.Count <= 1) return;
            _phraseIdx = (_phraseIdx + 1) % _summaryPhrases.Count;
            _heroMeta.Text = _summaryPhrases[_phraseIdx];
        }

        private void Render()
        {
            _heroIconSlot.Children.Clear();
            _heroButtons.Children.Clear();
            _bodyStack.Children.Clear();

            if (_viewMode == "setup" && _setupProvider != null)
            {
                _heroIconSlot.Children.Add(Icons.Provider(_setupProvider.IconId != "" ? _setupProvider.IconId : _setupProvider.ProviderId, 26));
                _heroTitle.Text = _setupProvider.Name;
                _heroMeta.Text = _setupReauth ? "Sign in again" : "Connect account";
                _heroButtons.Children.Add(MakeIconButton(Icons.CloseGlyph(14, Theme.FgBrush), "Back to Agents Usage", () =>
                {
                    _viewMode = _records.Count > 0 ? "list" : "add";
                    Render();
                    PositionNearTaskbar();
                }));
                RenderSetupView();
                return;
            }

            _heroIconSlot.Children.Add(Icons.Robot(26, Theme.FgBrush));

            if (_viewMode == "custom")
            {
                _heroTitle.Text = "Add custom CLI";
                _heroMeta.Text = "Launch any CLI agent (optional drop-in usage JSON)";
                _heroButtons.Children.Add(MakeIconButton(Icons.CloseGlyph(14, Theme.FgBrush), "Back", () =>
                {
                    _viewMode = "add";
                    Render();
                    PositionNearTaskbar();
                }));
                RenderCustomAgentView();
                return;
            }

            if (_viewMode == "pickAgent" && !string.IsNullOrEmpty(_pendingMakeKind))
            {
                _heroTitle.Text = "Pick an agent";
                _heroMeta.Text = "Star an agent to make it your default";
                _heroButtons.Children.Add(MakeIconButton(Icons.CloseGlyph(14, Theme.FgBrush), "Back to Agents Usage", () =>
                {
                    _pendingMakeKind = "";
                    _viewMode = "list";
                    Render();
                    PositionNearTaskbar();
                }));
                RenderPickAgentView();
                return;
            }

            if (_viewMode == "list" && !_hasLoadedOnce && _records.Count == 0)
            {
                _heroTitle.Text = "Agents Usage";
                _heroMeta.Text = "Loading usage...";
                _bodyStack.Children.Add(new Border
                {
                    Background = Theme.CardBrush,
                    BorderBrush = Theme.BorderSubtleBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(14, 18, 14, 18),
                    Child = new TextBlock
                    {
                        Text = "Checking connected agents...",
                        FontFamily = Theme.UiFont,
                        FontSize = 12,
                        Foreground = Theme.DimBrush,
                        HorizontalAlignment = HorizontalAlignment.Center
                    }
                });
                return;
            }

            if (_viewMode == "add" || _viewMode == "more" || (_viewMode == "list" && _hasLoadedOnce && _records.Count == 0))
            {
                _heroTitle.Text = _records.Count == 0 ? "Set up an agent" : "Add an agent";
                _heroMeta.Text = !string.IsNullOrEmpty(_noticeBanner) ? _noticeBanner : "Subscription, pay-as-you-go, or local";
                if (_records.Count > 0 || _viewMode == "more")
                {
                    _heroButtons.Children.Add(MakeIconButton(Icons.CloseGlyph(14, Theme.FgBrush), "Back to Agents Usage", () =>
                    {
                        _noticeBanner = "";
                        if (_viewMode == "more") _viewMode = "add";
                        else _viewMode = "list";
                        Render();
                        PositionNearTaskbar();
                    }));
                }

                if (_viewMode == "more") RenderMoreView();
                else RenderAddView();
                return;
            }

            // Main List View
            _heroTitle.Text = "Agents Usage";
            _heroMeta.Text = _summaryPhrases.Count > 0
                ? _summaryPhrases[_phraseIdx % _summaryPhrases.Count]
                : "Make something cool";

            var docBtn = MakeIconButton(Icons.DocumentGlyph(15, Theme.FgBrush), "Edit AGENTS.md, shared instructions for every agent", () =>
            {
                Hide();
                AgentsInstructionsManager.OpenInEditor();
            });
            docBtn.Margin = new Thickness(0, 0, 6, 0);
            _heroButtons.Children.Add(docBtn);

            _heroButtons.Children.Add(MakeIconButton(Icons.PlusGlyph(15, Theme.FgBrush), "Add an agent", () =>
            {
                _viewMode = "add";
                Render();
                PositionNearTaskbar();
            }));

            RenderListView();
        }

        // ------------------------------------------------------------ List View (Windows 11 Fluent Cards)

        private void RenderListView()
        {
            for (int i = 0; i < _records.Count; i++)
            {
                _bodyStack.Children.Add(BuildProviderCard(_records[i], i));
            }

            if (_records.Count > 0)
            {
                _bodyStack.Children.Add(BuildMakeSomethingCoolSection());
                int syncCount = _records.Max(r => r.SyncDeviceCount);
                if (_settings.SyncMode && syncCount > 1)
                {
                    _bodyStack.Children.Add(new TextBlock
                    {
                        Text = "Merged across " + syncCount + " devices",
                        FontFamily = Theme.UiFont,
                        FontSize = 11,
                        Foreground = Theme.DimBrush,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 8, 0, 0)
                    });
                }
            }

            if (_settings.DemoMode)
            {
                _bodyStack.Children.Add(new TextBlock
                {
                    Text = "Demo preview · Right-click tray icon to disable",
                    FontFamily = Theme.UiFont,
                    FontSize = 11,
                    Foreground = Theme.DimBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 10, 0, 0)
                });
            }
        }

        private UIElement BuildProviderCard(AgentRecord rec, int index)
        {
            bool resting = rec.Account != null && !rec.Account.Active;
            bool isFocused = _selectedIndex == index;

            var card = new Border
            {
                Background = isFocused ? Theme.SurfaceAltBrush : Theme.CardBrush,
                BorderBrush = isFocused ? Theme.AccentBrush : Theme.BorderSubtleBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 8)
            };

            var section = new StackPanel { Orientation = Orientation.Vertical };

            // Head Row
            var head = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var markBox = new Border
            {
                Width = 22,
                Height = 22,
                Margin = new Thickness(0, 0, 10, 0),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Opacity = resting ? 0.45 : 1.0,
                ToolTip = "Drag or Ctrl+Up/Down to reorder",
                Child = Icons.Provider(!string.IsNullOrEmpty(rec.IconId) ? rec.IconId : rec.Id, 19)
            };
            Grid.SetColumn(markBox, 0);
            head.Children.Add(markBox);

            // Name + Account + Plan
            var nameRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            nameRow.Children.Add(new TextBlock
            {
                Text = rec.Name,
                FontFamily = Theme.DisplayFont,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.FgBrush,
                Opacity = resting ? 0.55 : 1.0,
                VerticalAlignment = VerticalAlignment.Center
            });

            if (rec.Account != null)
            {
                if (_renamingCredId == rec.Account.Id && !string.IsNullOrEmpty(rec.Account.Id))
                {
                    var box = new TextBox
                    {
                        Text = rec.Account.Label,
                        Width = 96,
                        FontFamily = Theme.UiFont,
                        FontSize = 12,
                        Foreground = Theme.FgBrush,
                        Background = Theme.TileBgBrush,
                        BorderBrush = Theme.AccentBrush,
                        BorderThickness = new Thickness(1),
                        Margin = new Thickness(8, 0, 0, 0),
                        Padding = new Thickness(5, 2, 5, 2)
                    };
                    box.KeyDown += (s, e) =>
                    {
                        if (e.Key == Key.Enter)
                        {
                            AppStorage.RenameCredential(rec.Account.Id, box.Text);
                            _renamingCredId = "";
                            if (_onForceRefresh != null) { var t = _onForceRefresh(); }
                        }
                        else if (e.Key == Key.Escape)
                        {
                            _renamingCredId = "";
                            Render();
                        }
                    };
                    box.Loaded += (s, e) => { box.Focus(); box.SelectAll(); };
                    nameRow.Children.Add(box);
                }
                else
                {
                    string acctDisplay = string.IsNullOrEmpty(rec.Account.Label) ? rec.Account.Id : rec.Account.Label;
                    var acctText = new TextBlock
                    {
                        Text = acctDisplay,
                        FontFamily = Theme.UiFont,
                        FontSize = 12,
                        Foreground = rec.Account.Active ? Theme.AccentBrush : Theme.DimBrush,
                        Margin = new Thickness(8, 1, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Cursor = Cursors.IBeam,
                        ToolTip = string.IsNullOrEmpty(rec.Account.Email) ? "Click to rename account" : rec.Account.Email + " (click to rename)"
                    };
                    acctText.MouseLeftButtonUp += (s, e) =>
                    {
                        if (!_settings.DemoMode && rec.Account != null)
                        {
                            _renamingCredId = rec.Account.Id;
                            Render();
                        }
                    };
                    nameRow.Children.Add(acctText);
                }
            }

            if (!string.IsNullOrEmpty(rec.TierLabel))
            {
                var planText = new TextBlock
                {
                    Text = rec.Account != null ? "· " + rec.TierLabel : rec.TierLabel,
                    FontFamily = Theme.UiFont,
                    FontSize = 11.5,
                    Foreground = Theme.DimBrush,
                    Margin = new Thickness(7, 1, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                if (rec.Account != null && !string.IsNullOrEmpty(rec.Account.Email))
                    planText.ToolTip = rec.Account.Email;
                nameRow.Children.Add(planText);
            }

            // Normalize limit windows (expire elapsed windows and attach model-scoped ticks)
            var displayWindows = DisplayWindows(rec);
            bool hasNote = !string.IsNullOrEmpty(rec.AuthHelpText) && string.IsNullOrEmpty(rec.UsageStatusText);
            bool noteInRow = hasNote && displayWindows.Count > 0 && ResetMsFor(displayWindows[0]) <= 0;

            if (hasNote && !noteInRow)
            {
                var infoWrap = new Border
                {
                    Child = Icons.InfoGlyph(12, Theme.DimBrush),
                    Margin = new Thickness(6, 1, 0, 0),
                    ToolTip = rec.AuthHelpText,
                    VerticalAlignment = VerticalAlignment.Center
                };
                nameRow.Children.Add(infoWrap);
            }

            Grid.SetColumn(nameRow, 1);
            head.Children.Add(nameRow);

            // Action Buttons (Right side)
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            bool isDefault = IsLineDefault(rec);
            bool isCustom = !string.IsNullOrEmpty(rec.Id) && rec.Id.StartsWith("custom:", StringComparison.OrdinalIgnoreCase);
            bool hasHarness = isCustom || (ProviderCatalog.Find(rec.Id) != null && !string.IsNullOrEmpty(ProviderCatalog.Find(rec.Id).HarnessCmd));

            var removeBtn = MakeSmallActionButton(Icons.TrashOrRemoveGlyph(13, Theme.DimBrush), "Hide / Remove card (keeps CLI & transcripts)", () =>
            {
                _confirmDeleteLineId = (_confirmDeleteLineId == rec.LineId) ? "" : rec.LineId;
                Render();
            });
            removeBtn.Opacity = 0.42;
            actions.Children.Add(removeBtn);

            if (hasHarness || rec.LocalModel != null)
            {
                var starBtn = MakeSmallActionButton(
                    Icons.StarGlyph(14, isDefault ? Theme.AccentBrush : Theme.DimBrush, isDefault),
                    isDefault ? "Default agent" : "Make " + rec.Name + " default",
                    () => SetLineDefault(rec));
                starBtn.Visibility = isDefault ? Visibility.Visible : Visibility.Collapsed;
                actions.Children.Add(starBtn);

                var sparklesBtn = MakeSmallActionButton(Icons.SparklesGlyph(13, Theme.DimBrush), "Make something with " + rec.Name, () =>
                {
                    _makesOpenIndex = (_makesOpenIndex == index) ? -1 : index;
                    Render();
                });
                sparklesBtn.Visibility = Visibility.Collapsed;
                actions.Children.Add(sparklesBtn);

                if (_makesOpenIndex == index)
                {
                    foreach (var kind in new[] { "theme", "plugin", "app", "game" })
                    {
                        string k = kind;
                        var mkBtn = MakeSmallActionButton(Icons.StarterGlyph(k, 13, Theme.AccentBrush), "Make a " + k + " with " + rec.Name, () =>
                        {
                            Hide();
                            Launcher.LaunchMakePrompt(k, rec.Id, rec.Account, rec.LocalModel != null ? rec.LocalModel.Target : null);
                        });
                        actions.Children.Add(mkBtn);
                    }
                }

                string desktopExe = Launcher.FindDesktopApp(rec.Id);
                bool prefersGui = desktopExe != null && AppStorage.GetLaunchMode(rec.LineId) == "gui";
                UIElement desktopBtn = null;
                if (desktopExe != null)
                {
                    desktopBtn = MakeSmallActionButton(Icons.DesktopGlyph(13, prefersGui ? Theme.FgBrush : Theme.DimBrush), "Open " + rec.Name + " desktop app", () =>
                    {
                        AppStorage.SetLaunchMode(rec.LineId, "gui");
                        Hide();
                        Launcher.OpenDesktopApp(rec.Id, rec.Account);
                    });
                    desktopBtn.Visibility = prefersGui ? Visibility.Visible : Visibility.Collapsed;
                    actions.Children.Add(desktopBtn);
                }

                if (rec.LocalModel != null && rec.LocalModel.Runtime == "ollama")
                {
                    bool running = rec.LocalModel.Running;
                    var playPauseBtn = MakeSmallActionButton(
                        running ? Icons.PauseGlyph(13, Theme.FgBrush) : Icons.PlayGlyph(13, Theme.AccentBrush),
                        running ? "Stop " + rec.LocalModel.Name : "Start " + rec.LocalModel.Name,
                        () =>
                        {
                            Launcher.ControlLocalModel(rec.LocalModel.Target, !running);
                            if (_onForceRefresh != null) { var t = _onForceRefresh(); }
                        });
                    actions.Children.Add(playPauseBtn);
                }

                var termBtn = MakeSmallActionButton(Icons.TerminalGlyph(14, prefersGui ? Theme.DimBrush : Theme.FgBrush), "Open " + rec.Name + " in Windows Terminal (auto-installs if missing)", () =>
                {
                    AppStorage.SetLaunchMode(rec.LineId, "terminal");
                    Hide();
                    Launcher.LaunchAgentTerminal(rec.Id, rec.Account, null, rec.LocalModel != null ? rec.LocalModel.Target : null);
                });
                termBtn.Visibility = prefersGui ? Visibility.Collapsed : Visibility.Visible;
                actions.Children.Add(termBtn);

                card.MouseEnter += (s, e) =>
                {
                    card.Background = Theme.SurfaceAltBrush;
                    removeBtn.Opacity = 1.0;
                    starBtn.Visibility = Visibility.Visible;
                    if (_makesOpenIndex != index) sparklesBtn.Visibility = Visibility.Visible;
                    if (desktopBtn != null) desktopBtn.Visibility = Visibility.Visible;
                    termBtn.Visibility = Visibility.Visible;
                };
                card.MouseLeave += (s, e) =>
                {
                    card.Background = Theme.CardBrush;
                    removeBtn.Opacity = 0.42;
                    starBtn.Visibility = isDefault ? Visibility.Visible : Visibility.Collapsed;
                    sparklesBtn.Visibility = Visibility.Collapsed;
                    if (desktopBtn != null) desktopBtn.Visibility = prefersGui ? Visibility.Visible : Visibility.Collapsed;
                    termBtn.Visibility = prefersGui ? Visibility.Collapsed : Visibility.Visible;
                };
            }
            else
            {
                card.MouseEnter += (s, e) =>
                {
                    card.Background = Theme.SurfaceAltBrush;
                    removeBtn.Opacity = 1.0;
                };
                card.MouseLeave += (s, e) =>
                {
                    card.Background = Theme.CardBrush;
                    removeBtn.Opacity = 0.42;
                };
            }

            Grid.SetColumn(actions, 2);
            head.Children.Add(actions);
            section.Children.Add(head);

            // Right-click card menu for secondary actions (re-auth, clear stale token, uninstall CLI)
            if (!_settings.DemoMode && rec.LocalModel == null)
            {
                var cardMenu = new ContextMenu();
                var refreshOne = new MenuItem { Header = "Refresh usage" };
                refreshOne.Click += (s, e) => { if (_onForceRefresh != null) { var t = _onForceRefresh(); } };
                cardMenu.Items.Add(refreshOne);

                var cDef = ProviderCatalog.Find(rec.Id);
                if (cDef != null && cDef.IsDeviceOrCliLogin)
                {
                    var reauthItem = new MenuItem { Header = "Sign in again (" + cDef.Name + ")" };
                    reauthItem.Click += (s, e) =>
                    {
                        _setupProvider = cDef;
                        _setupReauth = true;
                        _viewMode = "setup";
                        Render();
                        PositionNearTaskbar();
                    };
                    cardMenu.Items.Add(reauthItem);
                }

                var storedMatch = AppStorage.LoadCredentials().FirstOrDefault(c =>
                    string.Equals(c.ProviderId, rec.Id, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrEmpty(c.ApiKey) &&
                    (rec.Account == null || string.Equals(c.Id, rec.Account.Id, StringComparison.OrdinalIgnoreCase)));
                if (storedMatch != null && cDef != null && cDef.IsDeviceOrCliLogin)
                {
                    var clearTokItem = new MenuItem { Header = "Clear saved token (use local CLI)" };
                    clearTokItem.Click += (s, e) =>
                    {
                        storedMatch.ApiKey = "";
                        AppStorage.AddOrUpdateCredential(storedMatch);
                        if (_onForceRefresh != null) { var t = _onForceRefresh(); }
                    };
                    cardMenu.Items.Add(clearTokItem);
                }

                if (cDef != null && Launcher.CanUninstallCli(cDef.ProviderId))
                {
                    cardMenu.Items.Add(new Separator());
                    string note = cDef.HarnessCmd == "opencode" ? " (shared with OpenCode providers)" : "";
                    var uninstItem = new MenuItem { Header = "Uninstall " + cDef.HarnessCmd + " CLI" + note + "..." };
                    uninstItem.Click += (s, e) =>
                    {
                        var ans = MessageBox.Show(
                            "Uninstall the `" + cDef.HarnessCmd + "` CLI?\n\nYour conversation history and transcripts will NOT be deleted.",
                            "Agents Usage — Uninstall CLI",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Question);
                        if (ans == MessageBoxResult.Yes)
                        {
                            Hide();
                            Launcher.UninstallAgentCli(cDef.ProviderId);
                        }
                    };
                    cardMenu.Items.Add(uninstItem);
                }

                cardMenu.Items.Add(new Separator());
                var rmItem = new MenuItem { Header = "Remove " + rec.Name };
                rmItem.Click += (s, e) => DeleteLine(rec);
                cardMenu.Items.Add(rmItem);
                card.ContextMenu = cardMenu;
            }

            // Inline Confirm Delete Banner
            if (_confirmDeleteLineId == rec.LineId)
            {
                var delDef = ProviderCatalog.Find(rec.Id);
                bool canUninst = !_settings.DemoMode && rec.LocalModel == null && delDef != null && Launcher.CanUninstallCli(delDef.ProviderId);
                var confirmBar = new Border
                {
                    Background = Theme.TileBgBrush,
                    BorderBrush = Theme.UrgentBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 6, 8, 6),
                    Margin = new Thickness(0, 0, 0, 8)
                };
                var cg = new Grid();
                cg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                cg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                if (canUninst) cg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                cg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                cg.Children.Add(new TextBlock
                {
                    Text = "Hide " + rec.Name + "?",
                    FontFamily = Theme.UiFont,
                    FontSize = 12,
                    Foreground = Theme.FgBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "Removes the card and any saved key for this card. Keeps CLI & transcripts."
                });

                var yesBtn = MakeTextChip("Remove", Theme.UrgentBrush, () =>
                {
                    _confirmDeleteLineId = "";
                    DeleteLine(rec);
                });
                yesBtn.ToolTip = "Remove card & saved credentials (keeps CLI & transcripts)";
                Grid.SetColumn(yesBtn, 1);
                cg.Children.Add(yesBtn);

                int cancelCol = 2;
                if (canUninst)
                {
                    var unBtn = MakeTextChip("Uninstall CLI", Theme.DimBrush, () =>
                    {
                        var ans = MessageBox.Show(
                            "Uninstall the `" + delDef.HarnessCmd + "` CLI?\n\nYour conversation history and transcripts will NOT be deleted.",
                            "Agents Usage — Uninstall CLI",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Question);
                        if (ans == MessageBoxResult.Yes)
                        {
                            _confirmDeleteLineId = "";
                            Hide();
                            Launcher.UninstallAgentCli(delDef.ProviderId);
                        }
                    });
                    unBtn.Margin = new Thickness(6, 0, 0, 0);
                    unBtn.ToolTip = "Uninstall `" + delDef.HarnessCmd + "` CLI (keeps transcripts)";
                    Grid.SetColumn(unBtn, 2);
                    cg.Children.Add(unBtn);
                    cancelCol = 3;
                }

                var noBtn = MakeTextChip("Cancel", Theme.DimBrush, () =>
                {
                    _confirmDeleteLineId = "";
                    Render();
                });
                noBtn.Margin = new Thickness(6, 0, 0, 0);
                Grid.SetColumn(noBtn, cancelCol);
                cg.Children.Add(noBtn);

                confirmBar.Child = cg;
                section.Children.Add(confirmBar);
            }

            // Status / Sign-in required link
            if (!string.IsNullOrEmpty(rec.UsageStatusText))
            {
                bool needsAuth = rec.UsageStatusText == "Sign-in expired" || rec.UsageStatusText == "Waiting for auth";
                bool infoStatus = rec.UsageStatusText == "Free tier"
                    || rec.UsageStatusText == "Signed in (limits need token)"
                    || rec.UsageStatusText == "No active subscription"
                    || rec.UsageStatusText == "No usage collector"
                    || rec.UsageStatusText == "CLI not installed"
                    || rec.UsageStatusText == "Offline";
                var def = ProviderCatalog.Find(rec.Id);
                bool cliMissing = def != null && !string.IsNullOrEmpty(def.HarnessCmd) && Launcher.FindCommand(def.HarnessCmd) == null;
                string linkText = needsAuth
                    ? (cliMissing ? "Install CLI & sign in" : "Sign-in required")
                    : rec.UsageStatusText;

                var statusTb = new TextBlock
                {
                    Text = linkText,
                    FontFamily = Theme.UiFont,
                    FontSize = 12,
                    Foreground = needsAuth ? Theme.AccentBrush : (infoStatus ? Theme.DimBrush : Theme.UrgentBrush),
                    TextDecorations = needsAuth ? TextDecorations.Underline : null,
                    Cursor = needsAuth ? Cursors.Hand : Cursors.Arrow,
                    Margin = new Thickness(0, 0, 0, 6),
                    ToolTip = rec.AuthHelpText
                };
                if (needsAuth && def != null)
                {
                    statusTb.MouseLeftButtonUp += (s, e) =>
                    {
                        _setupProvider = def;
                        _setupReauth = true;
                        _viewMode = "setup";
                        Render();
                        PositionNearTaskbar();
                    };
                }
                section.Children.Add(statusTb);
            }

            // Limit Windows (compact rows)
            for (int wi = 0; wi < displayWindows.Count; wi++)
            {
                string rowNote = (wi == 0 && noteInRow) ? rec.AuthHelpText : null;
                section.Children.Add(BuildLimitRow(displayWindows[wi], rec.LimitsStale, rec.LimitsFetchedAtMs, rowNote));
            }

            // Free reset credits caption
            if (displayWindows.Count > 0 && rec.ResetCredits != null && rec.ResetCredits.Count > 0)
            {
                string creditMsg = rec.ResetCredits.Count + (rec.ResetCredits.Count == 1 ? " free reset" : " free resets");
                if (!string.IsNullOrEmpty(rec.ResetCredits.ExpiresAt))
                    creditMsg += " (expires)";
                section.Children.Add(new TextBlock
                {
                    Text = creditMsg,
                    FontFamily = Theme.UiFont,
                    FontSize = 11,
                    Foreground = Theme.DimBrush,
                    Margin = new Thickness(0, 2, 0, 2)
                });
            }

            // Prepaid Balance
            if (rec.Balance != null)
                section.Children.Add(BuildBalanceRow(rec.Balance));

            // Spend
            if (rec.Spend != null && rec.Balance == null)
                section.Children.Add(BuildSpendRow(rec.Spend, rec.RecentDays));

            // Local model specs (status + memory + context length)
            if (rec.LocalModel != null)
            {
                string meta = (rec.LocalModel.Running ? "Running" : "Stopped")
                    + (rec.LocalModel.SizeGb > 0 ? " · " + rec.LocalModel.SizeGb.ToString("0.0") + " GB" : "")
                    + (rec.LocalModel.ContextLength > 0 ? " · " + FormatTokens(rec.LocalModel.ContextLength) + " ctx" : "");
                section.Children.Add(new TextBlock
                {
                    Text = meta,
                    FontFamily = Theme.UiFont,
                    FontSize = 11.5,
                    Foreground = Theme.DimBrush
                });
            }

            // Local activity summary when a provider has no remote meter/balance
            if (displayWindows.Count == 0 && rec.Balance == null && rec.Spend == null && rec.LocalModel == null && string.IsNullOrEmpty(rec.UsageStatusText))
            {
                string summary = rec.TodayTotalTokens > 0
                    ? FormatTokens(rec.TodayTotalTokens) + " tokens today"
                    : (rec.TodayPrompts > 0 || rec.TodaySessions > 0)
                        ? rec.TodayPrompts + " prompts · " + rec.TodaySessions + " sessions today"
                        : "Connected";
                section.Children.Add(new TextBlock
                {
                    Text = summary,
                    FontFamily = Theme.UiFont,
                    FontSize = 11.5,
                    Foreground = Theme.DimBrush
                });
            }

            // Drag or Ctrl+click mark to reorder
            double dragStartY = 0;
            bool dragging = false;
            markBox.MouseLeftButtonDown += (s, e) =>
            {
                dragStartY = e.GetPosition(this).Y;
                dragging = true;
                markBox.CaptureMouse();
                e.Handled = true;
            };
            markBox.MouseMove += (s, e) =>
            {
                if (!dragging) return;
                double dy = e.GetPosition(this).Y - dragStartY;
                if (Math.Abs(dy) >= 28)
                {
                    dragging = false;
                    markBox.ReleaseMouseCapture();
                    MoveLine(index, dy > 0 ? 1 : -1);
                }
            };
            markBox.MouseLeftButtonUp += (s, e) =>
            {
                if (dragging)
                {
                    dragging = false;
                    markBox.ReleaseMouseCapture();
                }
                if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
                    MoveLine(index, -1);
                else
                    _selectedIndex = index;
            };

            card.Child = section;
            return card;
        }

        // Compact limit row: title, meter bar, and countdown/note slot.
        private UIElement BuildLimitRow(LimitWindow win, bool stale, long fetchedAtMs, string noteText = null)
        {
            double valColW = MeasureValueColumnWidth();
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 6), Background = Brushes.Transparent };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Theme.LabelColumnRatio * 100, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength((1 - Theme.LabelColumnRatio) * 100, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(valColW) });

            string title = string.IsNullOrEmpty(win.Title) ? win.Label : win.Title;
            var labelTb = new TextBlock
            {
                Text = title,
                FontFamily = Theme.UiFont,
                FontSize = 12,
                Foreground = Theme.FgBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(labelTb, 0);
            grid.Children.Add(labelTb);

            bool alarming = win.Percent >= 0.90;
            var meter = BuildMeter(win.Percent, alarming, win.Scoped);
            meter.Margin = new Thickness(0, 0, 20, 0);
            Grid.SetColumn(meter, 1);
            grid.Children.Add(meter);

            double resetMs = ResetMsFor(win);
            string resetText = resetMs > 0 ? FormatResetCountdown(win.ResetsAt) : "";
            if (resetMs <= 0 && !string.IsNullOrEmpty(noteText))
            {
                var infoWrap = new Border
                {
                    Child = Icons.InfoGlyph(12, Theme.DimBrush),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = noteText
                };
                Grid.SetColumn(infoWrap, 2);
                grid.Children.Add(infoWrap);
            }
            else
            {
                var valTb = new TextBlock
                {
                    Text = resetText,
                    FontFamily = Theme.UiFont,
                    FontSize = 12,
                    Foreground = Theme.DimBrush,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(valTb, 2);
                grid.Children.Add(valTb);
            }

            int pctInt = (int)Math.Round(win.Percent * 100);
            string tip = title + ": " + pctInt + "% used" + (string.IsNullOrEmpty(resetText) ? "" : " · resets in " + resetText);
            if (stale)
            {
                if (fetchedAtMs > 0)
                {
                    var age = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - fetchedAtMs;
                    tip += age > 60000
                        ? "\nLast updated " + FormatAge(age) + " ago"
                        : "\nLast updated just now";
                }
                else
                {
                    tip += "\nLast updated unknown";
                }
            }
            if (win.Scoped != null)
            {
                foreach (var sc in win.Scoped)
                    tip += "\n" + sc.Title + ": " + (int)Math.Round(sc.Percent * 100) + "% used (" + title + ")";
            }
            grid.ToolTip = tip;

            return grid;
        }

        // Rounded usage meter with optional model-scoped tick markers.
        private FrameworkElement BuildMeter(double value, bool alarming, List<LimitWindow> scoped = null)
        {
            const double thickness = 5.0;
            const double markerWidth = 2.5;
            const double markerHeight = 12.5;
            double clamped = Math.Max(0, Math.Min(1, value));
            var host = new Grid
            {
                Height = 14,
                VerticalAlignment = VerticalAlignment.Center
            };

            var track = new Border
            {
                Height = thickness,
                CornerRadius = new CornerRadius(thickness / 2.0),
                Background = Theme.TrackBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            host.Children.Add(track);

            // Meters fill with foreground color and switch to urgent at >= 90%.
            var fill = new Border
            {
                Height = thickness,
                CornerRadius = new CornerRadius(thickness / 2.0),
                Background = alarming ? Theme.UrgentBrush : Theme.FgBrush,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Width = 0
            };
            host.Children.Add(fill);

            var ticksCanvas = new Canvas { IsHitTestVisible = false };
            host.Children.Add(ticksCanvas);

            host.SizeChanged += (s, e) =>
            {
                double w = host.ActualWidth;
                if (w <= 0) return;
                double targetW = w * clamped;
                fill.BeginAnimation(WidthProperty, null);
                fill.Width = targetW;

                ticksCanvas.Children.Clear();
                if (scoped != null)
                {
                    foreach (var sc in scoped)
                    {
                        double sw = Math.Max(0, Math.Min(1, sc.Percent));
                        var tick = new Border
                        {
                            Width = markerWidth,
                            Height = markerHeight,
                            CornerRadius = new CornerRadius(markerWidth / 2.0),
                            Background = alarming ? Theme.UrgentBrush : Theme.FgBrush
                        };
                        double along = Math.Max(0, Math.Min(w - markerWidth, w * sw - markerWidth / 2.0));
                        Canvas.SetLeft(tick, along);
                        Canvas.SetTop(tick, (host.Height - markerHeight) / 2.0);
                        ticksCanvas.Children.Add(tick);
                    }
                }
            };

            return host;
        }

        private UIElement BuildBalanceRow(BalanceInfo bal)
        {
            double valColW = Math.Max(MeasureValueColumnWidth(), 56);
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Theme.LabelColumnRatio * 100, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength((1 - Theme.LabelColumnRatio) * 100, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            grid.Children.Add(new TextBlock
            {
                Text = "Balance",
                FontFamily = Theme.UiFont,
                FontSize = 12,
                Foreground = Theme.FgBrush,
                VerticalAlignment = VerticalAlignment.Center
            });

            bool alarming = bal.Funded > 0 && (bal.Remaining / bal.Funded) <= 0.10;
            if (bal.Funded > 0)
            {
                var meter = BuildMeter(1.0 - (bal.Remaining / bal.Funded), alarming);
                meter.Margin = new Thickness(0, 0, 20, 0);
                Grid.SetColumn(meter, 1);
                grid.Children.Add(meter);
            }

            var valTb = new TextBlock
            {
                Text = FormatMoney(bal.Remaining, bal.Currency),
                MinWidth = valColW,
                TextAlignment = TextAlignment.Right,
                FontFamily = Theme.UiFont,
                FontSize = 12,
                Foreground = alarming ? Theme.UrgentBrush : Theme.DimBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(valTb, 2);
            grid.Children.Add(valTb);
            return grid;
        }

        public static string FormatSpendDayTooltip(SpendInfo spend, List<DayTokens> recentDays, int index)
        {
            if (spend == null || spend.Days == null || index < 0 || index >= spend.Days.Count) return "";
            int dayOffset = spend.Days.Count - 1 - index;
            DateTime dt = DateTime.Today.AddDays(-dayOffset);
            string dateKey = dt.ToString("yyyy-MM-dd");
            string text = dt.ToString("d MMM") + ": " + FormatMoney(spend.Days[index], spend.Currency);
            if (!spend.Utc && recentDays != null)
            {
                var match = recentDays.Find(x => x.Date == dateKey);
                if (match != null && match.MessageCount > 0)
                    text += " · " + FormatTokens(match.MessageCount) + " tokens";
            }
            return text;
        }

        private UIElement BuildSpendRow(SpendInfo spend, List<DayTokens> recentDays = null)
        {
            double valColW = Math.Max(MeasureValueColumnWidth(), 56);
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Theme.LabelColumnRatio * 100, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength((1 - Theme.LabelColumnRatio) * 100, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            grid.Children.Add(new TextBlock
            {
                Text = spend.Cap > 0 ? "Spend (month)" : "Spend (30d)",
                FontFamily = Theme.UiFont,
                FontSize = 12,
                Foreground = Theme.FgBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });

            bool alarming = spend.Cap > 0 && (spend.Amount / spend.Cap) >= 0.90;
            if (spend.Cap > 0)
            {
                var meter = BuildMeter(spend.Amount / spend.Cap, alarming);
                meter.Margin = new Thickness(0, 0, 20, 0);
                Grid.SetColumn(meter, 1);
                grid.Children.Add(meter);
            }
            else if (spend.Days != null && spend.Days.Count > 0)
            {
                double max = spend.Days.Max();
                var barsGrid = new Grid
                {
                    Height = 12,
                    Margin = new Thickness(0, 0, 20, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                for (int i = 0; i < spend.Days.Count; i++)
                    barsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                for (int i = 0; i < spend.Days.Count; i++)
                {
                    double c = spend.Days[i];
                    double h = (c > 0 && max > 0) ? Math.Max(2.0, 12.0 * (c / max)) : 2.0;
                    var bar = new Border
                    {
                        Height = h,
                        Margin = new Thickness(1.0, 0, 1.0, 0),
                        CornerRadius = new CornerRadius(1.0),
                        VerticalAlignment = VerticalAlignment.Bottom,
                        Background = c > 0 ? Theme.FgBrush : Theme.TrackBrush,
                        ToolTip = FormatSpendDayTooltip(spend, recentDays, i)
                    };
                    bar.MouseEnter += (s, e) => bar.Background = Theme.AccentBrush;
                    bar.MouseLeave += (s, e) => bar.Background = c > 0 ? Theme.FgBrush : Theme.TrackBrush;
                    Grid.SetColumn(bar, i);
                    barsGrid.Children.Add(bar);
                }
                Grid.SetColumn(barsGrid, 1);
                grid.Children.Add(barsGrid);
            }

            string amountText = FormatMoney(spend.Amount, spend.Currency);
            string displayVal = spend.Estimated
                ? "≈" + amountText
                : (spend.Cap > 0 ? amountText + " / " + FormatMoney(spend.Cap, spend.Currency) : amountText);

            var valTb = new TextBlock
            {
                Text = displayVal,
                MinWidth = valColW,
                TextAlignment = TextAlignment.Right,
                FontFamily = Theme.UiFont,
                FontSize = 12,
                Foreground = alarming ? Theme.UrgentBrush : Theme.DimBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(valTb, 2);
            grid.Children.Add(valTb);
            return grid;
        }

        private UIElement BuildMakeSomethingCoolSection()
        {
            var stack = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 6, 0, 2) };
            stack.Children.Add(new TextBlock
            {
                Text = "Make something cool",
                FontFamily = Theme.UiFont,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.DimBrush,
                Margin = new Thickness(2, 0, 0, 8)
            });

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            AddStarterTile(grid, 0, 0, "theme", "Theme");
            AddStarterTile(grid, 2, 0, "plugin", "Plugin");
            AddStarterTile(grid, 0, 2, "app", "App");
            AddStarterTile(grid, 2, 2, "game", "Game");

            stack.Children.Add(grid);
            return stack;
        }

        private void AddStarterTile(Grid grid, int col, int row, string kind, string title)
        {
            var border = new Border
            {
                Background = Theme.CardBrush,
                BorderBrush = Theme.BorderSubtleBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 10),
                Cursor = Cursors.Hand,
                ToolTip = kind == "theme"
                    ? "Ask your default agent to design a custom theme (switch built-in themes via tray right-click → Theme)"
                    : "Start your default agent on a new " + title.ToLowerInvariant()
            };

            var rowPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var glyph = Icons.StarterGlyph(kind, 15, Theme.AccentBrush);
            var text = new TextBlock
            {
                Text = title,
                FontFamily = Theme.UiFont,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.FgBrush,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            rowPanel.Children.Add(glyph);
            rowPanel.Children.Add(text);
            border.Child = rowPanel;

            border.MouseEnter += (s, e) =>
            {
                border.Background = Theme.TileHoverBrush;
                border.BorderBrush = Theme.AccentBrush;
                text.Foreground = Theme.AccentBrush;
            };
            border.MouseLeave += (s, e) =>
            {
                border.Background = Theme.CardBrush;
                border.BorderBrush = Theme.BorderSubtleBrush;
                text.Foreground = Theme.FgBrush;
            };
            border.MouseLeftButtonUp += (s, e) =>
            {
                if (Launcher.LaunchMakePrompt(kind))
                {
                    Hide();
                }
                else if (_records.Any(r =>
                {
                    var d = ProviderCatalog.Find(r.Id);
                    return (d != null && !string.IsNullOrEmpty(d.HarnessCmd)) || r.LocalModel != null;
                }))
                {
                    _pendingMakeKind = kind;
                    _viewMode = "pickAgent";
                    Render();
                    PositionNearTaskbar();
                }
                else
                {
                    _noticeBanner = "Prompt copied. Add an agent to start.";
                    _viewMode = "add";
                    Render();
                    PositionNearTaskbar();
                }
            };

            Grid.SetColumn(border, col);
            Grid.SetRow(border, row);
            grid.Children.Add(border);
        }

        private void RenderPickAgentView()
        {
            _bodyStack.Children.Add(MakeDivider());
            _bodyStack.Children.Add(new TextBlock
            {
                Text = "CHOOSE AN AGENT FOR YOUR " + (_pendingMakeKind ?? "PROJECT").ToUpperInvariant(),
                FontFamily = Theme.UiFont,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.DimBrush,
                Margin = new Thickness(0, 12, 0, 8)
            });

            foreach (var r in _records)
            {
                var rec = r;
                var d = ProviderCatalog.Find(rec.Id);
                bool hasHarness = (d != null && !string.IsNullOrEmpty(d.HarnessCmd))
                    || rec.LocalModel != null
                    || (!string.IsNullOrEmpty(rec.Id) && rec.Id.StartsWith("custom:", StringComparison.OrdinalIgnoreCase));
                if (!hasHarness) continue;
                string label = rec.Name;
                if (rec.Account != null && !string.IsNullOrEmpty(rec.Account.Label))
                    label += " (" + rec.Account.Label + ")";
                _bodyStack.Children.Add(MakeListRow(
                    Icons.Provider(!string.IsNullOrEmpty(rec.IconId) ? rec.IconId : rec.Id, 18),
                    label,
                    () =>
                    {
                        string k = _pendingMakeKind;
                        _pendingMakeKind = "";
                        _viewMode = "list";
                        Hide();
                        Launcher.LaunchMakePrompt(k, rec.Id, rec.Account, rec.LocalModel != null ? rec.LocalModel.Target : null);
                    }));
            }
        }

        // ------------------------------------------------------------ Add & More & Setup Views

        private void RenderAddView()
        {
            _bodyStack.Children.Add(MakeDivider());
            RenderChoiceBlock("USE A SUBSCRIPTION", ProviderCatalog.All.Where(p => p.Group == "subscription").ToList());
            _bodyStack.Children.Add(MakeDivider());
            RenderChoiceBlock("USE PAY AS YOU GO", ProviderCatalog.All.Where(p => p.Group == "provider").ToList());

            if (_localOffers.Count > 0)
            {
                _bodyStack.Children.Add(MakeDivider());
                _bodyStack.Children.Add(new TextBlock
                {
                    Text = "USE A LOCAL MODEL",
                    FontFamily = Theme.UiFont,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Theme.DimBrush,
                    Margin = new Thickness(0, 12, 0, 8)
                });
                foreach (var lm in _localOffers)
                {
                    var m = lm;
                    _bodyStack.Children.Add(MakeListRow(Icons.Provider(m.Vendor, 18), m.Name + " (" + m.Runtime + ")", () =>
                    {
                        AppStorage.AddOrUpdateCredential(new StoredCredential
                        {
                            Id = "local_" + m.Target,
                            ProviderId = "local",
                            Label = m.Name,
                            ApiKey = m.Target,
                            Active = true,
                            AddedAtMs = Collectors.NowMs()
                        });
                        _viewMode = "list";
                        if (_onForceRefresh != null) { var t = _onForceRefresh(); }
                    }));
                }
            }

            _bodyStack.Children.Add(MakeDivider());
            _bodyStack.Children.Add(new TextBlock
            {
                Text = "ADD ANY CLI",
                FontFamily = Theme.UiFont,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.DimBrush,
                Margin = new Thickness(0, 12, 0, 6)
            });
            _bodyStack.Children.Add(MakeListRow(
                Icons.PlusGlyph(16, Theme.AccentBrush),
                "Custom CLI (e.g. aider, goose)...",
                () =>
                {
                    _viewMode = "custom";
                    Render();
                    PositionNearTaskbar();
                }));
        }

        private void RenderCustomAgentView()
        {
            _bodyStack.Children.Add(MakeDivider());
            var stack = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 12, 0, 4) };

            Func<string, string, TextBox> addField = (label, placeholder) =>
            {
                stack.Children.Add(new TextBlock
                {
                    Text = label,
                    FontFamily = Theme.UiFont,
                    FontSize = 11.5,
                    Foreground = Theme.DimBrush,
                    Margin = new Thickness(0, 0, 0, 4)
                });
                var tb = new TextBox
                {
                    Text = placeholder,
                    FontFamily = Theme.UiFont,
                    FontSize = 12.5,
                    Foreground = Theme.FgBrush,
                    Background = Theme.CardBrush,
                    BorderBrush = Theme.BorderSubtleBrush,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(9, 6, 9, 6),
                    Margin = new Thickness(0, 0, 0, 10)
                };
                stack.Children.Add(tb);
                return tb;
            };

            var nameBox = addField("Display name", "");
            var cmdBox = addField("CLI command (on PATH, e.g. aider)", "");
            var installBox = addField("Install command (optional PowerShell)", "");
            nameBox.Loaded += (s, e) => nameBox.Focus();

            var errTb = new TextBlock
            {
                Text = "",
                FontFamily = Theme.UiFont,
                FontSize = 11.5,
                Foreground = Theme.UrgentBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0)
            };

            var saveBtn = MakeActionPill("Add Agent", true, async () =>
            {
                string name = nameBox.Text.Trim();
                string cmd = cmdBox.Text.Trim();
                string inst = installBox.Text.Trim();
                if (string.IsNullOrEmpty(name)) { errTb.Text = "Enter a display name."; return; }
                if (!Launcher.IsSafeIdentifier(cmd)) { errTb.Text = "Enter a valid CLI command name (letters, numbers, -, _, .)."; return; }

                string slug = new string(cmd.ToLowerInvariant().Where(ch => char.IsLetterOrDigit(ch) || ch == '-' || ch == '_').ToArray());
                if (string.IsNullOrEmpty(slug)) slug = "agent";
                if (_settings.CustomAgents == null) _settings.CustomAgents = new List<CustomAgentDef>();
                if (_settings.CustomAgents.Exists(x => string.Equals(x.Id, slug, StringComparison.OrdinalIgnoreCase)))
                    slug += "_" + (Collectors.NowMs() % 10000);

                _settings.CustomAgents.Add(new CustomAgentDef { Id = slug, Name = name, Cmd = cmd, InstallPs = inst });
                _settings.DisabledProviders.RemoveAll(x => string.Equals(x, "custom:" + slug, StringComparison.OrdinalIgnoreCase));
                AppStorage.SaveSettings(_settings);

                _viewMode = "list";
                if (_onForceRefresh != null) await _onForceRefresh();
            });
            stack.Children.Add(saveBtn);
            stack.Children.Add(new TextBlock
            {
                Text = "Tip: Drop a JSON file at %LOCALAPPDATA%\\Agents\\usage\\<cmd>.json anytime to add custom usage bars.",
                FontFamily = Theme.UiFont,
                FontSize = 11,
                Foreground = Theme.DimBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 10, 0, 0)
            });
            stack.Children.Add(errTb);
            _bodyStack.Children.Add(stack);
        }

        private static bool HasDedicatedCliInstalled(ProviderDef p)
        {
            return p != null
                && p.IsDeviceOrCliLogin
                && !string.IsNullOrEmpty(p.HarnessCmd)
                && Launcher.FindCommand(p.HarnessCmd) != null;
        }

        private void RenderChoiceBlock(string heading, List<ProviderDef> items)
        {
            _bodyStack.Children.Add(new TextBlock
            {
                Text = heading,
                FontFamily = Theme.UiFont,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.DimBrush,
                Margin = new Thickness(0, 12, 0, 8)
            });

            var grid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            for (int c = 0; c < 4; c++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            int rows = (int)Math.Ceiling(items.Count / 4.0);
            for (int r = 0; r < rows; r++)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            for (int i = 0; i < items.Count; i++)
            {
                var p = items[i];
                bool cliInstalled = HasDedicatedCliInstalled(p);
                var tile = new Border
                {
                    Background = Brushes.Transparent,
                    BorderBrush = Brushes.Transparent,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(4, 10, 4, 10),
                    Cursor = Cursors.Hand,
                    ToolTip = !string.IsNullOrEmpty(p.MoreTarget)
                        ? "Show more options"
                        : (cliInstalled
                            ? p.HarnessCmd + " CLI installed — click to connect or manage"
                            : "Click to set up " + p.Name)
                };
                var sp = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center };
                var iconBox = new Grid { Width = 36, Height = 32, HorizontalAlignment = HorizontalAlignment.Center };
                var iconEl = Icons.Provider(!string.IsNullOrEmpty(p.IconId) ? p.IconId : p.ProviderId, 28);
                iconBox.Children.Add(iconEl);
                if (cliInstalled)
                {
                    var badge = new Border
                    {
                        Width = 14,
                        Height = 14,
                        CornerRadius = new CornerRadius(7),
                        Background = Theme.CardBrush,
                        BorderBrush = Theme.SuccessBrush,
                        BorderThickness = new Thickness(1),
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, -3, -2, 0),
                        Child = new TextBlock
                        {
                            Text = "✓",
                            FontSize = 9,
                            FontWeight = FontWeights.Bold,
                            Foreground = Theme.SuccessBrush,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    };
                    iconBox.Children.Add(badge);
                }
                sp.Children.Add(iconBox);

                var lbl = new TextBlock
                {
                    Text = p.Name,
                    FontFamily = Theme.UiFont,
                    FontSize = 12,
                    Foreground = Theme.FgBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 8, 0, 0)
                };
                sp.Children.Add(lbl);
                tile.Child = sp;

                tile.MouseEnter += (s, e) =>
                {
                    tile.Background = Theme.CardBrush;
                    tile.BorderBrush = Theme.BorderSubtleBrush;
                    lbl.Foreground = Theme.AccentBrush;
                };
                tile.MouseLeave += (s, e) =>
                {
                    tile.Background = Brushes.Transparent;
                    tile.BorderBrush = Brushes.Transparent;
                    lbl.Foreground = Theme.FgBrush;
                };
                tile.MouseLeftButtonUp += (s, e) => OnProviderChoiceClicked(p);

                Grid.SetColumn(tile, i % 4);
                Grid.SetRow(tile, i / 4);
                grid.Children.Add(tile);
            }

            _bodyStack.Children.Add(grid);
        }

        private void RenderMoreView()
        {
            _bodyStack.Children.Add(MakeDivider());
            string title = _moreGroup == "moreSubscriptions" ? "USE A SUBSCRIPTION" : "USE PAY AS YOU GO";
            _bodyStack.Children.Add(new TextBlock
            {
                Text = title,
                FontFamily = Theme.UiFont,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.DimBrush,
                Margin = new Thickness(0, 12, 0, 8)
            });

            var items = ProviderCatalog.All.Where(p => p.Group == _moreGroup).ToList();
            foreach (var p in items)
            {
                var def = p;
                bool installed = HasDedicatedCliInstalled(def);
                _bodyStack.Children.Add(MakeListRow(
                    Icons.Provider(!string.IsNullOrEmpty(def.IconId) ? def.IconId : def.ProviderId, 18),
                    def.Name,
                    () => OnProviderChoiceClicked(def),
                    installed ? "✓ Installed" : null,
                    installed ? Theme.SuccessBrush : null));
            }
        }

        private void OnProviderChoiceClicked(ProviderDef def)
        {
            if (!string.IsNullOrEmpty(def.MoreTarget))
            {
                _moreGroup = def.MoreTarget;
                _viewMode = "more";
                Render();
                PositionNearTaskbar();
                return;
            }
            _setupProvider = def;
            _setupReauth = false;
            _viewMode = "setup";
            Render();
            PositionNearTaskbar();
        }

        private void RenderSetupView()
        {
            _bodyStack.Children.Add(MakeDivider());
            var def = _setupProvider;
            var stack = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 12, 0, 4) };

            TextBox labelBox = null;
            if (def.SupportsMultiAccount)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "Account label (optional, e.g. Work, Personal)",
                    FontFamily = Theme.UiFont,
                    FontSize = 11.5,
                    Foreground = Theme.DimBrush,
                    Margin = new Thickness(0, 0, 0, 6)
                });
                labelBox = new TextBox
                {
                    Text = "",
                    FontFamily = Theme.UiFont,
                    FontSize = 12.5,
                    Foreground = Theme.FgBrush,
                    Background = Theme.CardBrush,
                    BorderBrush = Theme.BorderSubtleBrush,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(9, 6, 9, 6),
                    Margin = new Thickness(0, 0, 0, 12)
                };
                stack.Children.Add(labelBox);
            }

            var statusText = new TextBlock
            {
                Text = "",
                FontFamily = Theme.UiFont,
                FontSize = 11.5,
                Foreground = Theme.DimBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0)
            };

            if (def.IsApiKeyLogin)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "API Key" + (!string.IsNullOrEmpty(def.EnvVarName) ? " (" + def.EnvVarName + ")" : ""),
                    FontFamily = Theme.UiFont,
                    FontSize = 11.5,
                    Foreground = Theme.DimBrush,
                    Margin = new Thickness(0, 0, 0, 6)
                });
                var keyBox = new PasswordBox
                {
                    FontFamily = Theme.MonoFont,
                    FontSize = 12,
                    Foreground = Theme.FgBrush,
                    Background = Theme.CardBrush,
                    BorderBrush = Theme.BorderSubtleBrush,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(9, 6, 9, 6),
                    Margin = new Thickness(0, 0, 0, 10)
                };
                keyBox.Loaded += (s, e) => keyBox.Focus();
                stack.Children.Add(keyBox);

                PasswordBox mgmtBox = null;
                if (def.ProviderId == "openrouter")
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = "Management Key (optional, for 30-day activity)",
                        FontFamily = Theme.UiFont,
                        FontSize = 11.5,
                        Foreground = Theme.DimBrush,
                        Margin = new Thickness(0, 2, 0, 6)
                    });
                    mgmtBox = new PasswordBox
                    {
                        FontFamily = Theme.MonoFont,
                        FontSize = 12,
                        Foreground = Theme.FgBrush,
                        Background = Theme.CardBrush,
                        BorderBrush = Theme.BorderSubtleBrush,
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(9, 6, 9, 6),
                        Margin = new Thickness(0, 0, 0, 10)
                    };
                    stack.Children.Add(mgmtBox);
                }

                var btnRow = new StackPanel { Orientation = Orientation.Horizontal };
                bool verifyingKey = false;
                var saveBtn = MakeActionPill("Verify & Connect", true, async () =>
                {
                    if (verifyingKey) return;
                    string key = keyBox.Password.Trim();
                    string mgmt = mgmtBox != null ? mgmtBox.Password.Trim() : "";
                    string label = labelBox != null ? labelBox.Text.Trim() : "";
                    verifyingKey = true;
                    statusText.Foreground = Theme.DimBrush;
                    statusText.Text = "Verifying key...";

                    try
                    {
                        string checkId = def.ProviderId == "opencode-go"
                            ? "opencode-go"
                            : (string.IsNullOrEmpty(def.SignsInAs) ? def.ProviderId : def.SignsInAs);
                        var res = await Collectors.ValidateApiKeyAsync(checkId, key);
                        if (!res.Item1)
                        {
                            statusText.Foreground = Theme.UrgentBrush;
                            statusText.Text = res.Item2;
                            return;
                        }

                        string credId = def.SupportsMultiAccount && !string.IsNullOrEmpty(label)
                            ? def.ProviderId + "_" + label.ToLowerInvariant().Replace(" ", "_") + "_" + (Collectors.NowMs() % 10000)
                            : def.ProviderId + "_primary";

                        AppStorage.AddOrUpdateCredential(new StoredCredential
                        {
                            Id = credId,
                            ProviderId = def.ProviderId,
                            Label = label,
                            ApiKey = key,
                            ManagementKey = mgmt,
                            Active = true,
                            AddedAtMs = Collectors.NowMs()
                        });

                        _settings.DisabledProviders.RemoveAll(x => string.Equals(x, def.ProviderId, StringComparison.OrdinalIgnoreCase));
                        if (string.IsNullOrEmpty(_settings.DefaultAgent) && !string.IsNullOrEmpty(def.HarnessCmd))
                            _settings.DefaultAgent = def.HarnessCmd;
                        AppStorage.SaveSettings(_settings);

                        _noticeBanner = "";
                        _viewMode = "list";
                        if (_onNotify != null) _onNotify(def.Name + " connected", res.Item2);
                        if (_onForceRefresh != null) await _onForceRefresh();
                    }
                    finally
                    {
                        verifyingKey = false;
                    }
                });
                btnRow.Children.Add(saveBtn);

                if (!string.IsNullOrEmpty(def.KeyHelpUrl))
                {
                    var getBtn = MakeActionPill("Get API Key", false, () => Launcher.OpenUrl(def.KeyHelpUrl));
                    getBtn.Margin = new Thickness(8, 0, 0, 0);
                    btnRow.Children.Add(getBtn);
                }
                stack.Children.Add(btnRow);
            }

            if (def.IsDeviceOrCliLogin)
            {
                bool cliInstalled = !string.IsNullOrEmpty(def.HarnessCmd) && Launcher.FindCommand(def.HarnessCmd) != null;
                bool hasLocalAuth = !_setupReauth && Collectors.HasExistingLocalAuth(def.ProviderId);

                if (def.IsApiKeyLogin)
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = "Or sign in via CLI / browser",
                        FontFamily = Theme.UiFont,
                        FontSize = 11.5,
                        Foreground = Theme.DimBrush,
                        Margin = new Thickness(0, 14, 0, 6)
                    });
                }
                else
                {
                    string hint = hasLocalAuth
                        ? "Existing local " + def.Name + " sign-in detected — no browser login needed."
                        : cliInstalled
                            ? "Launch `" + def.LoginCmdHint + "` in Windows Terminal to authenticate via your browser."
                            : def.Name + " CLI (`" + def.HarnessCmd + "`) is not installed yet. Clicking below installs it (user-scope first) and starts sign-in.";
                    stack.Children.Add(new TextBlock
                    {
                        Text = hint,
                        FontFamily = Theme.UiFont,
                        FontSize = 12,
                        Foreground = hasLocalAuth ? Theme.SuccessBrush : Theme.DimBrush,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 0, 0, 10)
                    });
                }

                string primaryBtnText = hasLocalAuth
                    ? "Use Existing Sign-In"
                    : (cliInstalled ? "Sign in in Terminal" : "Install CLI & Sign in");
                var cliBtnRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };

                if (hasLocalAuth && !def.IsApiKeyLogin)
                {
                    var useExistingBtn = MakeActionPill("Use Existing Sign-In", true, async () =>
                    {
                        _settings.DisabledProviders.RemoveAll(x => string.Equals(x, def.ProviderId, StringComparison.OrdinalIgnoreCase));
                        AppStorage.SaveSettings(_settings);
                        // Clear any stale pasted token on primary so local CLI / auth file is used cleanly
                        var existing = AppStorage.LoadCredentials().FirstOrDefault(c =>
                            string.Equals(c.ProviderId, def.ProviderId, StringComparison.OrdinalIgnoreCase) &&
                            (c.Id == "primary" || c.Id == def.ProviderId + "_primary"));
                        if (existing != null && !string.IsNullOrEmpty(existing.ApiKey))
                        {
                            existing.ApiKey = "";
                            AppStorage.AddOrUpdateCredential(existing);
                        }
                        _noticeBanner = "";
                        _viewMode = "list";
                        if (_onForceRefresh != null) await _onForceRefresh();
                    });
                    cliBtnRow.Children.Add(useExistingBtn);
                }

                var loginBtn = MakeActionPill(
                    hasLocalAuth ? (cliInstalled ? "Sign in again" : "Install CLI") : primaryBtnText,
                    !def.IsApiKeyLogin && !hasLocalAuth,
                    () =>
                {
                    string label = labelBox != null ? labelBox.Text.Trim() : "";
                    string credId = def.SupportsMultiAccount && !string.IsNullOrEmpty(label)
                        ? def.ProviderId + "_" + label.ToLowerInvariant().Replace(" ", "_")
                        : def.ProviderId + "_primary";

                    var cred = new StoredCredential
                    {
                        Id = credId,
                        ProviderId = def.ProviderId,
                        Label = label,
                        Active = true,
                        AddedAtMs = Collectors.NowMs()
                    };
                    AppStorage.AddOrUpdateCredential(cred);
                    _settings.DisabledProviders.RemoveAll(x => string.Equals(x, def.ProviderId, StringComparison.OrdinalIgnoreCase));
                    AppStorage.SaveSettings(_settings);

                    bool isPrimary = credId == "primary" || credId == def.ProviderId + "_primary";
                    string home = isPrimary ? null : AppStorage.GetAccountHome(def.ProviderId, credId);
                    var acct = home != null ? new AccountEntry { Id = credId, Label = label, HomeDir = home } : null;
                    _noticeBanner = "";
                    Hide();
                    Launcher.LaunchAgentTerminal(def.ProviderId, acct, null, null, true);
                });
                if (hasLocalAuth && !def.IsApiKeyLogin)
                    loginBtn.Margin = new Thickness(8, 0, 0, 0);
                cliBtnRow.Children.Add(loginBtn);

                if (def.SupportsMultiAccount)
                {
                    string site = null;
                    switch ((def.ProviderId ?? "").ToLowerInvariant())
                    {
                        case "claude": site = "https://claude.ai"; break;
                        case "codex": site = "https://chatgpt.com"; break;
                        case "grok": site = "https://x.ai"; break;
                        case "agy": site = "https://accounts.google.com"; break;
                        case "openrouter": site = "https://openrouter.ai"; break;
                        case "cursor": site = "https://cursor.com"; break;
                    }
                    if (!string.IsNullOrEmpty(site))
                    {
                        var privBtn = MakeActionPill("InPrivate Window", false, () => Launcher.LaunchPrivateBrowser(site));
                        privBtn.Margin = new Thickness(8, 0, 0, 0);
                        privBtn.ToolTip = "Open a private browser window first when adding a second account";
                        cliBtnRow.Children.Add(privBtn);
                    }
                }

                stack.Children.Add(cliBtnRow);

                if (cliInstalled && Launcher.CanUninstallCli(def.ProviderId))
                {
                    var cliMetaRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
                    cliMetaRow.Children.Add(new TextBlock
                    {
                        Text = "✓ " + def.HarnessCmd + " CLI installed",
                        FontFamily = Theme.UiFont,
                        FontSize = 11.5,
                        Foreground = Theme.SuccessBrush,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    string uninstLabel = "Uninstall " + def.HarnessCmd + " CLI";
                    var uninstBtn = MakeTextChip(uninstLabel, Theme.DimBrush, () =>
                    {
                        var ans = MessageBox.Show(
                            "Uninstall the `" + def.HarnessCmd + "` CLI?\n\nYour conversation history and transcripts will NOT be deleted.",
                            "Agents Usage — Uninstall CLI",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Question);
                        if (ans == MessageBoxResult.Yes)
                        {
                            Hide();
                            Launcher.UninstallAgentCli(def.ProviderId);
                        }
                    });
                    uninstBtn.Margin = new Thickness(10, 0, 0, 0);
                    cliMetaRow.Children.Add(uninstBtn);
                    stack.Children.Add(cliMetaRow);
                }

                if (!def.IsApiKeyLogin)
                {
                    var tokBox = new PasswordBox
                    {
                        FontFamily = Theme.MonoFont,
                        FontSize = 12,
                        Foreground = Theme.FgBrush,
                        Background = Theme.CardBrush,
                        BorderBrush = Theme.BorderSubtleBrush,
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(9, 6, 9, 6),
                        Margin = new Thickness(0, 0, 0, 8)
                    };
                    stack.Children.Add(new TextBlock
                    {
                        Text = "Or paste an existing OAuth token",
                        FontFamily = Theme.UiFont,
                        FontSize = 11,
                        Foreground = Theme.DimBrush,
                        Margin = new Thickness(0, 2, 0, 4)
                    });
                    stack.Children.Add(tokBox);
                    bool savingTok = false;
                    stack.Children.Add(MakeActionPill("Save Token", false, async () =>
                    {
                        if (savingTok) return;
                        string tok = tokBox.Password.Trim();
                        if (string.IsNullOrEmpty(tok))
                        {
                            statusText.Foreground = Theme.UrgentBrush;
                            statusText.Text = "Paste a token or click '" + primaryBtnText + "'.";
                            return;
                        }
                        savingTok = true;
                        statusText.Foreground = Theme.DimBrush;
                        statusText.Text = "Checking token...";
                        try
                        {
                            var chk = await Collectors.ValidateOAuthTokenAsync(def.ProviderId, tok);
                            if (!chk.Item1)
                            {
                                statusText.Foreground = Theme.UrgentBrush;
                                statusText.Text = chk.Item2;
                                return;
                            }
                            string label = labelBox != null ? labelBox.Text.Trim() : "";
                            string credId = def.SupportsMultiAccount && !string.IsNullOrEmpty(label)
                                ? def.ProviderId + "_" + label.ToLowerInvariant().Replace(" ", "_")
                                : def.ProviderId + "_primary";
                            AppStorage.AddOrUpdateCredential(new StoredCredential
                            {
                                Id = credId,
                                ProviderId = def.ProviderId,
                                Label = label,
                                ApiKey = tok,
                                Active = true,
                                AddedAtMs = Collectors.NowMs()
                            });
                            _settings.DisabledProviders.RemoveAll(x => string.Equals(x, def.ProviderId, StringComparison.OrdinalIgnoreCase));
                            AppStorage.SaveSettings(_settings);
                            _viewMode = "list";
                            if (_onForceRefresh != null) await _onForceRefresh();
                        }
                        finally
                        {
                            savingTok = false;
                        }
                    }));
                }
            }

            stack.Children.Add(statusText);
            _bodyStack.Children.Add(stack);
        }

        // ------------------------------------------------------------ Actions & Keyboard

        private bool IsLineDefault(AgentRecord rec)
        {
            if (rec.LocalModel != null)
                return _settings.DefaultAgent == "local" && _settings.DefaultLocalModel == rec.LocalModel.Target;

            var def = ProviderCatalog.Find(rec.Id);
            string id = def != null && !string.IsNullOrEmpty(def.HarnessCmd) ? def.HarnessCmd : rec.Id;
            if (_settings.DefaultAgent != id) return false;
            return rec.Account == null || rec.Account.Active;
        }

        private void SetLineDefault(AgentRecord rec)
        {
            if (_settings.DemoMode) return;
            if (rec.LocalModel != null)
            {
                _settings.DefaultAgent = "local";
                _settings.DefaultLocalModel = rec.LocalModel.Target;
            }
            else
            {
                var def = ProviderCatalog.Find(rec.Id);
                _settings.DefaultAgent = def != null && !string.IsNullOrEmpty(def.HarnessCmd) ? def.HarnessCmd : rec.Id;
                if (rec.Account != null && !rec.Account.Active)
                    AppStorage.SetActiveAccount(rec.Id, rec.Account.Id);
            }
            AppStorage.SaveSettings(_settings);
            if (_onForceRefresh != null) { var t = _onForceRefresh(); }
        }

        private void DeleteLine(AgentRecord rec)
        {
            if (_settings.DemoMode) return;
            if (!string.IsNullOrEmpty(rec.Id) && rec.Id.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
            {
                string cId = rec.Id.Substring("custom:".Length);
                if (_settings.CustomAgents != null)
                    _settings.CustomAgents.RemoveAll(x => string.Equals(x.Id, cId, StringComparison.OrdinalIgnoreCase));
                AppStorage.SaveSettings(_settings);
                if (_onForceRefresh != null) { var t = _onForceRefresh(); }
                return;
            }
            if (rec.Account != null)
            {
                AppStorage.RemoveCredential(rec.Account.Id);
            }
            else
            {
                var creds = AppStorage.LoadCredentials();
                foreach (var c in creds.Where(c => string.Equals(c.ProviderId, rec.Id, StringComparison.OrdinalIgnoreCase)).ToList())
                    AppStorage.RemoveCredential(c.Id);
                // Also hide auto-detected local CLIs so removed cards don't reappear on the next refresh.
                if (!_settings.DisabledProviders.Exists(x => string.Equals(x, rec.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    _settings.DisabledProviders.Add(rec.Id);
                    AppStorage.SaveSettings(_settings);
                }
            }
            if (_onForceRefresh != null) { var t = _onForceRefresh(); }
        }

        private void MoveLine(int fromIndex, int delta)
        {
            int toIndex = fromIndex + delta;
            if (fromIndex < 0 || fromIndex >= _records.Count || toIndex < 0 || toIndex >= _records.Count) return;
            var item = _records[fromIndex];
            _records.RemoveAt(fromIndex);
            _records.Insert(toIndex, item);
            _selectedIndex = toIndex;
            AppStorage.SaveOrder(_records.Select(r => r.LineId).ToList());
            Render();
        }

        private void OnFlyoutKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is PasswordBox)
                return;

            if (e.Key == Key.Escape)
            {
                if (_confirmDeleteLineId != "") { _confirmDeleteLineId = ""; Render(); }
                else if (_viewMode == "more" || _viewMode == "setup" || _viewMode == "custom") { _viewMode = "add"; Render(); PositionNearTaskbar(); }
                else if (_viewMode == "add" && _records.Count > 0) { _noticeBanner = ""; _viewMode = "list"; Render(); PositionNearTaskbar(); }
                else Hide();
                e.Handled = true;
            }
            else if (e.Key == Key.R && _onForceRefresh != null)
            {
                var t = _onForceRefresh();
                e.Handled = true;
            }
            else if (_viewMode == "list" && _records.Count > 0)
            {
                bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
                if (ctrl && (e.Key == Key.Up || e.Key == Key.Down || e.Key == Key.K || e.Key == Key.J))
                {
                    if (_selectedIndex < 0) _selectedIndex = 0;
                    MoveLine(_selectedIndex, (e.Key == Key.Up || e.Key == Key.K) ? -1 : 1);
                    e.Handled = true;
                }
                else if (e.Key == Key.Up || e.Key == Key.K)
                {
                    _selectedIndex = _selectedIndex <= 0 ? 0 : _selectedIndex - 1;
                    Render();
                    e.Handled = true;
                }
                else if (e.Key == Key.Down || e.Key == Key.J)
                {
                    _selectedIndex = _selectedIndex < 0 ? 0 : Math.Min(_records.Count - 1, _selectedIndex + 1);
                    Render();
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter && _selectedIndex >= 0 && _selectedIndex < _records.Count)
                {
                    var rec = _records[_selectedIndex];
                    Hide();
                    Launcher.LaunchAgentTerminal(rec.Id, rec.Account, null, rec.LocalModel != null ? rec.LocalModel.Target : null);
                    e.Handled = true;
                }
                else if (e.Key == Key.Delete && _selectedIndex >= 0 && _selectedIndex < _records.Count)
                {
                    _confirmDeleteLineId = _records[_selectedIndex].LineId;
                    Render();
                    e.Handled = true;
                }
                else if (e.Key >= Key.D1 && e.Key <= Key.D9)
                {
                    int idx = e.Key - Key.D1;
                    if (idx >= 0 && idx < _records.Count)
                    {
                        _selectedIndex = idx;
                        Render();
                    }
                    e.Handled = true;
                }
            }
        }

        // ------------------------------------------------------------ UI Helpers

        private Border MakeDivider()
        {
            return new Border { Height = 1, Background = Theme.DividerBrush };
        }

        private Border MakeIconButton(UIElement icon, string tooltip, Action onClick)
        {
            var inner = new Border
            {
                Child = icon,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var b = new Border
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(6),
                Background = Theme.CardBrush,
                BorderBrush = Theme.BorderSubtleBrush,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = tooltip,
                Child = inner
            };
            b.MouseEnter += (s, e) => { b.Background = Theme.TileHoverBrush; b.BorderBrush = Theme.AccentBrush; };
            b.MouseLeave += (s, e) => { b.Background = Theme.CardBrush; b.BorderBrush = Theme.BorderSubtleBrush; };
            b.MouseLeftButtonUp += (s, e) => onClick();
            return b;
        }

        private Border MakeSmallActionButton(UIElement icon, string tooltip, Action onClick)
        {
            var inner = new Border
            {
                Child = icon,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var b = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(5),
                Margin = new Thickness(3, 0, 0, 0),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = tooltip,
                Child = inner
            };
            b.MouseEnter += (s, e) => b.Background = Theme.ButtonHoverBrush;
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };
            return b;
        }

        private Border MakeTextChip(string text, Brush fg, Action onClick)
        {
            var b = new Border
            {
                Background = Theme.TileBgBrush,
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(9, 4, 9, 4),
                Cursor = Cursors.Hand,
                Child = new TextBlock { Text = text, FontFamily = Theme.UiFont, FontSize = 11.5, Foreground = fg }
            };
            b.MouseEnter += (s, e) => b.Background = Theme.TileHoverBrush;
            b.MouseLeave += (s, e) => b.Background = Theme.TileBgBrush;
            b.MouseLeftButtonUp += (s, e) => onClick();
            return b;
        }

        private Border MakeActionPill(string text, bool primary, Action onClick)
        {
            var b = new Border
            {
                Background = primary ? Theme.AccentSoftBrush : Theme.CardBrush,
                BorderBrush = primary ? Theme.AccentBrush : Theme.BorderSubtleBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 7, 14, 7),
                HorizontalAlignment = HorizontalAlignment.Left,
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = text,
                    FontFamily = Theme.UiFont,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = primary ? Theme.AccentBrush : Theme.FgBrush
                }
            };
            b.MouseEnter += (s, e) => b.Background = primary ? Theme.AccentHoverBrush : Theme.TileHoverBrush;
            b.MouseLeave += (s, e) => b.Background = primary ? Theme.AccentSoftBrush : Theme.CardBrush;
            b.MouseLeftButtonUp += (s, e) => onClick();
            return b;
        }

        private Border MakeListRow(UIElement icon, string text, Action onClick, string badgeText = null, Brush badgeBrush = null)
        {
            var b = new Border
            {
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 9, 10, 9),
                Cursor = Cursors.Hand
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconBox = new Border { Width = 20, Height = 20, Margin = new Thickness(0, 0, 12, 0), Child = icon };
            var lbl = new TextBlock
            {
                Text = text,
                FontFamily = Theme.UiFont,
                FontSize = 13,
                Foreground = Theme.FgBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(iconBox, 0);
            Grid.SetColumn(lbl, 1);
            g.Children.Add(iconBox);
            g.Children.Add(lbl);
            if (!string.IsNullOrEmpty(badgeText))
            {
                var badge = new TextBlock
                {
                    Text = badgeText,
                    FontFamily = Theme.UiFont,
                    FontSize = 11,
                    Foreground = badgeBrush ?? Theme.DimBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                Grid.SetColumn(badge, 2);
                g.Children.Add(badge);
            }
            b.Child = g;

            b.MouseEnter += (s, e) => { b.Background = Theme.CardBrush; b.BorderBrush = Theme.BorderSubtleBrush; lbl.Foreground = Theme.AccentBrush; };
            b.MouseLeave += (s, e) => { b.Background = Brushes.Transparent; b.BorderBrush = Brushes.Transparent; lbl.Foreground = Theme.FgBrush; };
            b.MouseLeftButtonUp += (s, e) => onClick();
            return b;
        }

        // ------------------------------------------------------------ Formatting

        private static string FormatResetCountdown(string resetsAt)
        {
            if (string.IsNullOrWhiteSpace(resetsAt)) return "";
            DateTimeOffset dt;
            if (!DateTimeOffset.TryParse(resetsAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dt))
                return "";
            var diff = dt - DateTimeOffset.UtcNow;
            if (diff.TotalSeconds <= 0) return "";
            if (diff.TotalDays >= 1)
                return ((int)diff.TotalDays) + "d " + diff.Hours + "h";
            if (diff.TotalHours >= 1)
                return ((int)diff.TotalHours) + "h " + diff.Minutes + "m";
            return Math.Max(1, (int)diff.TotalMinutes) + "m";
        }

        private static string FormatAge(long ms)
        {
            if (ms < 60000) return "just now";
            var ts = TimeSpan.FromMilliseconds(ms);
            if (ts.TotalHours >= 1) return ((int)ts.TotalHours) + "h " + ts.Minutes + "m";
            return Math.Max(1, (int)ts.TotalMinutes) + "m";
        }

        private static string FormatMoney(double amount, string currency)
        {
            string c = (currency ?? "USD").ToUpperInvariant();
            string prefix = c == "USD" ? "$" : c == "EUR" ? "€" : c == "GBP" ? "£" : c + " ";
            return prefix + amount.ToString("N2", CultureInfo.InvariantCulture);
        }

        public static string FormatTokens(long n)
        {
            if (n >= 1000000000) return (n / 1000000000.0).ToString("0.0", CultureInfo.InvariantCulture) + "B";
            if (n >= 1000000) return (n / 1000000.0).ToString("0.0", CultureInfo.InvariantCulture) + "M";
            if (n >= 1000) return (n / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "K";
            return n.ToString(CultureInfo.InvariantCulture);
        }
    }
}
