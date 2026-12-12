using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SmartHdrManager
{
    /// <summary>
    /// The settings window: a status card on top, a segmented tab bar, and four pages (Games, Apps, Settings, Log).
    /// Layout values are in 96-DPI pixels; WinForms scales them for the actual display DPI.
    /// Closing or minimizing hides it to the tray; the tray context disposes it a few seconds later to free memory.
    /// </summary>
    public sealed class MainForm : Form
    {
        private const int CardWidth = 680;   // initial width of full-width cards (the form is 720 wide with 20 px padding)

        private readonly HdrEngine _engine;
        private readonly Action<bool> _setPaused;
        private readonly Action<HdrOverride, TimeSpan?> _setOverride;
        private readonly Action _applyHotkeys;
        private readonly Action _exitApp;
        private readonly SegmentedTabs _hotkeyChoice = new() { Size = new Size(240, 34) };
        private static readonly string[] HotkeyModes = { HotkeySettings.WinAlt, HotkeySettings.CtrlAlt, HotkeySettings.Off };
        private readonly Icon _windowIcon = AppIcons.Create(IconStyle.Vivid, 48);
        private readonly ToolTip _toolTip = new();

        // Status card
        private readonly StatusCard _statusCard = new() { Radius = 12, Dock = DockStyle.Fill, Margin = new Padding(0) };
        private readonly Label _hdrLabel = new() { AutoSize = true, Font = Theme.Title, ForeColor = Theme.Text };
        private readonly Label _detailLabel = new() { AutoSize = false, AutoEllipsis = true, Font = Theme.Body, ForeColor = Theme.Muted };
        private readonly ModernButton _pauseButton = new() { Glyph = Theme.GlyphPause, Text = "暂停自动化" };

        // Tabs
        private readonly SegmentedTabs _tabs = new() { Size = new Size(330, 40), Anchor = AnchorStyles.Top | AnchorStyles.Left, Margin = new Padding(0, 16, 0, 0) };
        private readonly Panel _content = new() { Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0) };

        // Content column: never wider than this (96-DPI pixels). A maximized window on a 4K screen would otherwise
        // stretch every card to the full screen width – harder to read, and much more to repaint while scrolling.
        private const int MaxContentWidth = 900;
        private TableLayoutPanel? _root;
        private readonly List<Control> _pages = new();

        // Games page
        private readonly TextBox _search = new() { BorderStyle = BorderStyle.None, PlaceholderText = "搜索游戏…" };
        private readonly GameList _games = new() { Dock = DockStyle.Fill };
        private readonly Label _gamesCount = new() { AutoSize = true, Font = Theme.Small, ForeColor = Theme.Muted, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, Margin = new Padding(12, 0, 2, 0) };
        private readonly ModernButton _scanButton = new() { Primary = true, Glyph = Theme.GlyphRefresh, Text = "扫描游戏", AutoSize = true };

        // Settings page
        private readonly ToggleSwitch _swAutostart = new();
        // Automatic drive scan: off / at every start / daily / weekly / monthly (2.6)
        private readonly Stepper _scanInterval = new()
        {
            Minimum = -1, Maximum = 30, Size = new Size(150, 34),
            Stops = new[] { -1, 0, 1, 7, 30 },
            Format = v => v switch { < 0 => "关", 0 => "每次启动", 1 => "Daily", 7 => "Weekly", 30 => "Monthly", _ => $"{v} days" }
        };
        private SettingText? _scanIntervalDesc;
        private SettingText? _neverHdrDesc;
        private readonly ToggleSwitch _swShowOthers = new();
        private readonly ToggleSwitch _swRenoDx = new();
        private readonly Label _renoDxCount = new();
        private readonly Stepper _minimumHdr = new() { Minimum = 0, Maximum = 120, Step = 5, ZeroText = "关" };
        private readonly Stepper _shadowLift = new() { Minimum = 0, Maximum = 100, Step = 5, Suffix = " %", ZeroText = "关" };
        private readonly List<(MonitorInfo Monitor, ToggleSwitch Switch)> _monitorSwitches = new();
        private readonly ToggleSwitch _swBrowserWindowed = new();
        private readonly ToggleSwitch _swKeepBrowserHdr = new();
        private readonly ToggleSwitch _swColorProfile = new();
        private readonly ToggleSwitch _swRefreshApps = new();
        private readonly ToggleSwitch _swKeepDesktopSdr = new();
        private readonly ToggleSwitch _swAlwaysHdr = new();
        private readonly ToggleSwitch _swAlwaysKeepHdr = new();
        private SettingText? _alwaysHdrDesc;
        private Label? _backToSdrDesc;
        private SettingText? _keepDesktopDesc;
        private string? _lastHdrLabel;

        private const string BackToSdrText = "本程序只会关闭它自己开启的 HDR。你手动开启的 HDR 会保持开启。";
        private const string KeepDesktopText = "同时关闭你或其他程序开启的 HDR。";

        private static string AlwaysHdrDefaultText => HdrEngine.AlwaysHdrSupported
            ? "需要 Windows HDR 校准配置文件（Microsoft Store）。请在“游戏”标签页中打开你的 HDR 游戏。"
            : "需要 Windows 11：当前 Windows 没有色彩配置文件相关功能。";
        private readonly ToggleSwitch _swAutoUpdate = new();
        private ModernButton? _checkUpdatesButton;
        private SettingText? _updateDesc;
        private readonly Stepper _fallback = new() { Minimum = 0, Maximum = 30 };

        // Video & RTX HDR
        private readonly ToggleSwitch _swVideoAuto = new();
        private readonly SegmentedTabs _videoMode = new() { Size = new Size(240, 34) };
        private static readonly string[] VideoModes = { VideoHdrModes.Smart, VideoHdrModes.NativeOnly, VideoHdrModes.Always };
        private readonly SegmentedTabs _videoTrigger = new() { Size = new Size(200, 34) };
        private static readonly string[] VideoTriggerModes = { VideoTriggers.Fullscreen, VideoTriggers.Any };
        private readonly ToggleSwitch _swVideoBrowsers = new();
        private readonly ToggleSwitch _swVideoPlayers = new();
        // 0 s … 5 min: small steps first, then 1 / 2 / 3 / 5 minutes (keeps HDR through a pause)
        private readonly Stepper _videoRevert = new()
        {
            Minimum = 0, Maximum = HdrEngine.MaxVideoRevertSeconds,
            Stops = new[] { 0, 1, 2, 3, 5, 10, 15, 20, 30, 60, 120, 180, 300 },
            Format = v => v >= 60 && v % 60 == 0 ? $"{v / 60} 分钟" : $"{v} 秒"
        };
        private readonly ToggleSwitch _swVideoBattery = new();

        // Log page
        private readonly TextBox _log = new()
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, WordWrap = false,
            BorderStyle = BorderStyle.None
        };

        private bool _loadingSettings;

        // Settings page parts that change at runtime
        private SmoothScrollTable? _settingsPage;
        private SmoothScrollTable? _appsPage;
        private readonly List<(int Row, int Height, Control Control)> _videoDetailRows = new();
        private int _videoMasterRow;
        private SettingText? _scriptStatusLabel, _browserWindowedDesc, _keepBrowserDesc;
        private bool? _lastScriptSeen;
        private bool _reallyExit;
        private int _logCursor;
        private int _lastState = -1;
        private bool _scanInFlight;

        public event EventHandler? HiddenToTray;

        public MainForm(HdrEngine engine, Action<bool> setPaused, Action<HdrOverride, TimeSpan?> setOverride, Action applyHotkeys, Action exitApp)
        {
            _engine = engine;
            _setPaused = setPaused;
            _setOverride = setOverride;
            _applyHotkeys = applyHotkeys;
            _exitApp = exitApp;
            _hotkeyChoice.AddTab("Win+Alt");
            _hotkeyChoice.AddTab("Ctrl+Alt");
            _hotkeyChoice.AddTab("关");
            _videoMode.AddTab("智能");
            _videoMode.AddTab("仅 HDR");
            _videoMode.AddTab("始终");
            _videoTrigger.AddTab("全屏");
            _videoTrigger.AddTab("任意");

            SuspendLayout();

            Text = "Smart HDR Manager";
            Icon = _windowIcon;
            Font = Theme.Body;
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;

            // Not docked: OnLayout places it as a centred column
            var root = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, Padding = new Padding(20) };
            _root = root;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 104));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            BuildStatusCard();
            root.Controls.Add(_statusCard, 0, 0);

            _tabs.AddTab("游戏");
            _tabs.AddTab("程序");
            _tabs.AddTab("设置");
            _tabs.AddTab("日志");
            root.Controls.Add(_tabs, 0, 1);

            AddPage(BuildGamesPage());
            AddPage(BuildAppsPage());
            AddPage(BuildSettingsPage());
            AddPage(BuildLogPage());
            root.Controls.Add(_content, 0, 2);

            // Designer-style auto scaling: everything above is in 96-DPI pixels
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(720, 660);
            MinimumSize = new Size(660, 560);
            Controls.Add(root);

            ResumeLayout(false);
            PerformLayout();
            WindowMemory.Remember(this, _engine, WindowMemory.Main);   // size and position survive restarts (#13)

            LayoutStatusCard();
            ShowPage(0);
            WireEvents();
            LoadSettings();
            RebuildGames();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.StyleWindow(Handle);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _engine.LibraryChanged -= OnLibraryChanged;
            base.Dispose(disposing);
            if (disposing)
            {
                _toolTip.Dispose();
                _windowIcon.Dispose();
            }
        }

        // ------------------------------------------------------------------
        // Layout
        // ------------------------------------------------------------------
        private void BuildStatusCard()
        {
            const int h = 104;
            _statusCard.Size = new Size(CardWidth, h);
            _statusCard.IndicatorX = 28;

            // Initial bounds (96-DPI pixels); the real positions are set in LayoutStatusCard on every resize,
            // because edge anchoring combined with DPI scaling can stretch the label over the buttons.
            _hdrLabel.Location = new Point(52, 18);
            _pauseButton.SetBounds(CardWidth - 18 - 196, (h - 34) / 2, 196, 34);
            _detailLabel.SetBounds(54, 60, _pauseButton.Left - 16 - 54, 22);

            // Transparent so the animated HDR sweep on the card shows behind the text and around the buttons
            _hdrLabel.BackColor = Color.Transparent;
            _detailLabel.BackColor = Color.Transparent;
            _pauseButton.BackColor = Color.Transparent;

            // Button first = on top of the labels (minimize / close in the title bar hide the window to the tray)
            _statusCard.Controls.Add(_pauseButton);
            _statusCard.Controls.Add(_hdrLabel);
            _statusCard.Controls.Add(_detailLabel);
            // Layout (not Resize): runs after WinForms has finished DPI-scaling the child controls,
            // so the positions set here are not scaled a second time.
            _statusCard.Layout += (_, _) => LayoutStatusCard();
        }

        private void LayoutStatusCard()
        {
            int S(int v) => _statusCard.LogicalToDeviceUnits(v);
            int w = _statusCard.ClientSize.Width;
            int h = _statusCard.ClientSize.Height;

            _pauseButton.Location = new Point(w - S(18) - _pauseButton.Width, (h - _pauseButton.Height) / 2);

            // Title + detail as one block, vertically centred
            int detailHeight = _detailLabel.PreferredHeight;
            int top = Math.Max(0, (h - _hdrLabel.Height - S(2) - detailHeight) / 2);
            int left = S(52);
            _hdrLabel.Location = new Point(left, top);
            _detailLabel.SetBounds(left + S(2), _hdrLabel.Bottom + S(2), Math.Max(0, _pauseButton.Left - S(16) - left), detailHeight);
        }

        private void AddPage(Control page)
        {
            page.Dock = DockStyle.Fill;
            page.Visible = false;
            _pages.Add(page);
            _content.Controls.Add(page);
        }

        private void ShowPage(int index)
        {
            for (int i = 0; i < _pages.Count; i++)
                _pages[i].Visible = i == index;
            if (index == 2) UpdateNeverHdrDescription();   // Settings: games excluded meanwhile with Win+Alt+I
        }

        private Control BuildGamesPage()
        {
            var page = new TableLayoutPanel { ColumnCount = 1, RowCount = 5, Margin = new Padding(0) };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));    // RenoDX option
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));    // hint + count
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));    // search
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));    // list
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));    // buttons

            // RenoDX option
            const string renoDxTip = "为文件夹中带有 RenoDX 附加组件的每个游戏使用 HDR。\n" +
                                     "已禁用 HDR 的游戏会被跳过。若与你手动设置的游戏冲突，每个游戏由你自行决定。";
            var renoDxRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0) };
            renoDxRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            renoDxRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            renoDxRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var renoDxLabel = new Label
            {
                Text = "RenoDX 游戏", Font = Theme.Small, ForeColor = Theme.Muted, AutoSize = true, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleRight, Margin = new Padding(16, 0, 6, 0)
            };
            _renoDxCount.AutoSize = false;
            _renoDxCount.AutoEllipsis = true;
            _renoDxCount.Font = Theme.Small;
            _renoDxCount.ForeColor = Theme.Muted;
            _renoDxCount.Dock = DockStyle.Fill;
            _renoDxCount.TextAlign = ContentAlignment.MiddleLeft;
            _renoDxCount.Margin = new Padding(2, 0, 0, 0);
            _swRenoDx.Anchor = AnchorStyles.Right;
            _swRenoDx.Margin = new Padding(0);
            _toolTip.SetToolTip(_swRenoDx, renoDxTip);
            _toolTip.SetToolTip(renoDxLabel, renoDxTip);
            renoDxRow.Controls.Add(_renoDxCount, 0, 0);
            renoDxRow.Controls.Add(renoDxLabel, 1, 0);
            renoDxRow.Controls.Add(_swRenoDx, 2, 0);
            page.Controls.Add(renoDxRow, 0, 0);

            // Hint + count
            var hintRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = new Padding(0) };
            hintRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            hintRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            hintRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            hintRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var hint = new Label
            {
                Text = "打开某个游戏，让它在运行时使用 HDR",
                Font = Theme.Small, ForeColor = Theme.Muted, AutoSize = false, AutoEllipsis = true, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(2, 0, 0, 0)
            };
            var othersLabel = new Label
            {
                Text = "其他程序", Font = Theme.Small, ForeColor = Theme.Muted, AutoSize = true, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleRight, Margin = new Padding(16, 0, 6, 0)
            };
            _swShowOthers.Anchor = AnchorStyles.Right;
            _swShowOthers.Margin = new Padding(0);
            _toolTip.SetToolTip(_swShowOthers, "同时列出磁盘扫描找到、但不在游戏库中的程序");
            _toolTip.SetToolTip(othersLabel, "同时列出磁盘扫描找到、但不在游戏库中的程序");
            hintRow.Controls.Add(hint, 0, 0);
            hintRow.Controls.Add(_gamesCount, 1, 0);
            hintRow.Controls.Add(othersLabel, 2, 0);
            hintRow.Controls.Add(_swShowOthers, 3, 0);
            page.Controls.Add(hintRow, 0, 1);

            // Search box: rounded field with a search icon
            var searchCard = new RoundedPanel
            {
                Radius = 8, BackColor = Theme.Input, BorderColor = Theme.Border,
                Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 10), Size = new Size(CardWidth, 34)
            };
            var searchIcon = new Label
            {
                Text = Theme.GlyphSearch, Font = Theme.IconFont, ForeColor = Theme.Muted, BackColor = Theme.Input,
                TextAlign = ContentAlignment.MiddleCenter, AutoSize = false
            };
            searchIcon.SetBounds(8, 0, 26, 34);
            _search.BackColor = Theme.Input;
            _search.ForeColor = Theme.Text;
            _search.Font = Theme.Body;
            _search.SetBounds(38, (34 - _search.PreferredHeight) / 2, CardWidth - 50, _search.PreferredHeight);
            searchCard.Controls.Add(searchIcon);
            searchCard.Controls.Add(_search);
            searchCard.Layout += (_, _) =>   // after DPI scaling, see LayoutStatusCard
            {
                // explicit layout instead of anchoring (DPI-safe), text box vertically centred
                int S(int v) => searchCard.LogicalToDeviceUnits(v);
                int ch = searchCard.ClientSize.Height;
                searchIcon.SetBounds(S(8), S(1), S(26), Math.Max(0, ch - S(2)));
                int x = S(40);
                _search.SetBounds(x, Math.Max(0, (ch - _search.Height) / 2), Math.Max(0, searchCard.ClientSize.Width - x - S(12)), _search.Height);
            };
            page.Controls.Add(searchCard, 0, 2);

            // Game list card
            var listCard = new RoundedPanel { Radius = 12, BackColor = Theme.Surface, Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(6) };
            listCard.Controls.Add(_games);
            page.Controls.Add(listCard, 0, 3);

            // Actions
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 12, 0, 0), Padding = new Padding(0) };
            var addExe = new ModernButton { Glyph = Theme.GlyphAdd, Text = "添加程序", AutoSize = true };
            var addRunning = new ModernButton { Glyph = Theme.GlyphAdd, Text = "添加运行中", AutoSize = true };
            var exclude = new ModernButton { Glyph = Theme.GlyphCancel, Text = "禁用 HDR", AutoSize = true };
            var options = new ModernButton { Glyph = Theme.GlyphSettings, Text = "选项", AutoSize = true };
            _toolTip.SetToolTip(options, "所选游戏的单独选项：开启 HDR 前的延迟、关闭后保持 HDR");
            options.Click += (_, _) => OnGameOptions();
            _toolTip.SetToolTip(addExe, "选择游戏的 .exe 文件");
            _toolTip.SetToolTip(addRunning, "从当前正在运行的程序中选择");
            _toolTip.SetToolTip(exclude, "永不对所选游戏使用 HDR。撤销：设置 › 禁用 HDR 的游戏，或在此搜索该游戏");
            addExe.Click += (_, _) => OnAddExe();
            addRunning.Click += (_, _) => OnAddRunning();
            exclude.Click += (_, _) => OnExclude();
            _scanButton.Click += OnScan;

            _toolTip.SetToolTip(_scanButton, "重新读取游戏平台库（Steam、Epic、GOG、Xbox 等）并扫描游戏文件夹");
            foreach (var b in new Control[] { _scanButton, addExe, addRunning, options, exclude })
            {
                b.Margin = new Padding(0, 0, 8, 0);
                buttons.Controls.Add(b);
            }
            page.Controls.Add(buttons, 0, 4);

            return page;
        }

        private Control BuildSettingsPage()
        {
            var page = new SmoothScrollTable { ColumnCount = 1, Margin = new Padding(0), AutoScroll = true, Padding = new Padding(0, 0, SystemInformation.VerticalScrollBarWidth, 0) };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Theme.UseDarkScrollbars(page);
            _settingsPage = page;

            int Add(Control c, int height)
            {
                page.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
                int row = page.RowStyles.Count - 1;
                page.Controls.Add(c, 0, row);
                return row;
            }
            void Section(string title, string description, bool first = false)
            {
                Add(SectionHeader(title), first ? 34 : 46);
                Add(SectionDescription(description), 30);
            }

            // ---- General ----
            Section("常规", "开机启动、游戏搜索与键盘快捷键。", first: true);
            Add(SettingRow("开机启动", "登录 Windows 后在托盘区静默启动。", _swAutostart), 68);
            var scanRow = SettingRow("查找新游戏", "扫描磁盘，查找新安装的游戏。", _scanInterval);
            _scanIntervalDesc = RowDescription(scanRow);
            Add(scanRow, 68);
            Add(SettingRow("键盘快捷键", "+ H：为当前游戏开启 HDR  ·  + I：禁用 HDR  ·  + O：强制 HDR / SDR", _hotkeyChoice), 68);
            var neverButton = new ModernButton { Text = "显示列表", AutoSize = true };
            neverButton.Click += (_, _) => OnManageNeverHdr();
            var neverRow = SettingRow("禁用 HDR 的游戏", "已排除的游戏 —— 可在此撤销。", neverButton);
            _neverHdrDesc = RowDescription(neverRow);
            Add(neverRow, 68);

            // ---- Always-HDR ----
            Section("常开 HDR（实验性）", "HDR 保持开启。SDR 内容使用 gamma 2.2 校正，HDR 内容只使用你的校准配置文件。");
            var alwaysRow = SettingRow("常开 HDR", AlwaysHdrDefaultText, _swAlwaysHdr);
            _alwaysHdrDesc = RowDescription(alwaysRow);
            _swAlwaysHdr.Enabled = HdrEngine.AlwaysHdrSupported;
            Add(alwaysRow, 68);
            _toolTip.SetToolTip(_shadowLift, "关：完整的 gamma 2.2 校正。100 %：暗部按 Windows 未校正时的效果显示。\n" +
                                             "只影响 SDR 内容；HDR 游戏与视频不受影响。");
            Add(SettingRow("暗部提升", "若显示器上黑色被压得过暗，可提亮暗部。", _shadowLift), 68);
            Add(SettingRow("退出程序时保持 HDR", "关：HDR 恢复到程序启动时的状态。", _swAlwaysKeepHdr), 68);
            var removeAlways = new ModernButton { Text = "移除", AutoSize = true };
            _toolTip.SetToolTip(removeAlways, "关闭常开 HDR、恢复你的校准配置文件，并删除它创建的所有色彩配置文件");
            removeAlways.Click += (_, _) => OnRemoveAlwaysHdr();
            Add(SettingRow("移除常开 HDR 配置", "关闭该模式并删除它创建的所有色彩配置文件。", removeAlways), 68);

            // ---- Monitors ----
            var monitors = _engine.GetMonitors();
            int hdrMonitors = monitors.Count(m => m.HdrSupported);
            Section("显示器", hdrMonitors > 1
                ? "只有这些显示器会切换。在别的屏幕上玩？请把那一台也打开。"
                : "哪些显示器参与 HDR 切换。");
            foreach (var monitor in monitors)
            {
                var sw = new ToggleSwitch { Enabled = monitor.HdrSupported };
                string title = monitor.IsPrimary ? $"{monitor.Name}  （主显示器）" : monitor.Name;
                string desc = !monitor.HdrSupported
                    ? "此显示器不支持 HDR。"
                    : $"HDR 当前{(monitor.HdrEnabled ? "已开启" : "已关闭")}";
                _monitorSwitches.Add((monitor, sw));
                Add(SettingRow(title, desc, sw), 68);
            }

            // ---- Switching back ----
            Add(SectionHeader("切回 SDR"), 46);
            _backToSdrDesc = SectionDescription(BackToSdrText);
            Add(_backToSdrDesc, 30);
            Add(SettingRow("切回前等待", "游戏或视频结束后。", _fallback), 68);
            Add(SettingRow("HDR 最短保持时间", "快速启停时减少黑屏。", _minimumHdr), 68);
            var keepDesktopRow = SettingRow("桌面保持 SDR", KeepDesktopText, _swKeepDesktopSdr);
            _keepDesktopDesc = RowDescription(keepDesktopRow);
            Add(keepDesktopRow, 68);

            // ---- YouTube & browser ----
            Section("浏览器中的 YouTube", "为 YouTube 的 HDR 视频启用 HDR —— 需要浏览器脚本（Tampermonkey）。");
            var guide = new ModernButton { Glyph = Theme.GlyphDocument, Text = "安装指南", AutoSize = true };
            guide.Click += (_, _) => OpenScriptGuide();
            var scriptRow = SettingRow("浏览器脚本", "检查中…", guide);
            _scriptStatusLabel = RowDescription(scriptRow);
            Add(scriptRow, 68);
            var windowedRow = SettingRow("窗口模式下也切换", "不只在视频全屏时。", _swBrowserWindowed);
            _browserWindowedDesc = RowDescription(windowedRow);
            Add(windowedRow, 68);
            var keepRow = SettingRow("后台时保持 HDR", "HDR 视频播放期间，即使你在使用其他窗口。", _swKeepBrowserHdr);
            _keepBrowserDesc = RowDescription(keepRow);
            Add(keepRow, 68);

            // ---- Videos & RTX Video HDR ----
            Section("视频 / RTX Video HDR", "播放视频时开启 HDR —— SDR 视频也会由 NVIDIA RTX Video HDR 升级。");
            _videoMasterRow = Add(SettingRow("视频 HDR", "播放视频时开启，结束后关闭。", _swVideoAuto), 68);
            void Detail(Control c, int height)
            {
                int row = Add(c, height);
                _videoDetailRows.Add((row, height, c));
            }
            Detail(SettingRow("哪些视频", "智能：HDR 视频，以及开启 RTX Video HDR 时的 SDR 视频。", _videoMode), 68);
            Detail(SettingRow("时机", "仅全屏，或窗口模式下也切换。", _videoTrigger), 68);
            Detail(SettingRow("浏览器内", "需要浏览器脚本  ·  按浏览器设置：程序标签页。", _swVideoBrowsers), 68);
            Detail(SettingRow("视频播放器内", "按播放器设置：程序标签页。", _swVideoPlayers), 68);
            Detail(SettingRow("视频停止后等待", "时间更长 = 暂停或跳过时不切换。", _videoRevert), 68);
            Detail(SettingRow("电池供电时不切换", "笔记本：未接电源时不启用视频 HDR。", _swVideoBattery), 68);

            var videoCard = new RoundedPanel { Radius = 10, BackColor = Theme.Surface, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8), Padding = new Padding(16, 12, 16, 12) };
            videoCard.Controls.Add(new Label
            {
                Dock = DockStyle.Fill, Font = Theme.Small, ForeColor = Theme.Muted,
                Text = RtxVideoStatus.Query().Describe() + " 只有播放视频的那台显示器会切换，且游戏始终 " +
                       "优先。某个视频希望保持 SDR？托盘菜单 › 此视频使用 SDR。"
            });
            Detail(videoCard, 84);

            // ---- Display fixes ----
            Section("显示修复", "修复退出 HDR 后的副作用。");
            Add(SettingRow("重新加载色彩配置文件", "HDR 之后重新应用你的校准（可能需要管理员权限）。", _swColorProfile), 68);
            Add(SettingRow("刷新应用", "修复 Chrome 等浏览器在 HDR 后变暗的问题。", _swRefreshApps), 68);

            // ---- Updates ----
            Section("更新", "仅连接 GitHub 检查更新，不会发送任何关于你的信息。");
            _checkUpdatesButton = new ModernButton { Glyph = Theme.GlyphRefresh, Text = "检查更新", AutoSize = true };
            _checkUpdatesButton.Click += async (_, _) => await OnCheckForUpdatesAsync();
            var updateRow = SettingRow($"版本 {Updater.CurrentVersionText}  （{Updater.BuildDescription}）", "一键安装新版本。", _checkUpdatesButton);
            _updateDesc = RowDescription(updateRow);
            Add(updateRow, 68);
            Add(SettingRow("自动检查", "每周一次 —— 只做提示，不会自行安装。", _swAutoUpdate), 68);

            // ---- Advanced ----
            Section("高级", "设置文件、日志与重置。");
            var advanced = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
            var openConfig = new ModernButton { Glyph = Theme.GlyphDocument, Text = "打开 config.json", AutoSize = true, Margin = new Padding(0, 0, 8, 0) };
            var reload = new ModernButton { Glyph = Theme.GlyphRefresh, Text = "重新加载 config.json", AutoSize = true, Margin = new Padding(0, 0, 8, 0) };
            var openLog = new ModernButton { Glyph = Theme.GlyphFolder, Text = "打开日志文件", AutoSize = true, Margin = new Padding(0, 0, 8, 0) };
            var reset = new ModernButton { Text = "恢复默认设置", AutoSize = true, Margin = new Padding(0) };
            openConfig.Click += (_, _) => OpenInNotepad(HdrEngine.ConfigPath);
            openLog.Click += (_, _) => OpenInNotepad(HdrEngine.LogPath);
            reload.Click += (_, _) =>
            {
                if (_engine.ReloadConfig()) { LoadSettings(); RebuildGames(); }
                else MessageBox.Show(this, "无法读取 config.json。详见“日志”标签页。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            reset.Click += (_, _) => OnResetSettings();
            advanced.Controls.Add(openConfig);
            advanced.Controls.Add(reload);
            advanced.Controls.Add(openLog);
            advanced.Controls.Add(reset);
            Add(advanced, 52);

            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // filler
            return page;
        }

        /// <summary>Always-HDR row: the mode's current state while it runs, otherwise the hint.</summary>
        private void UpdateAlwaysHdrDescription(bool active)
        {
            if (_alwaysHdrDesc == null || _alwaysHdrDesc.IsDisposed) return;
            string status = _engine.AlwaysHdrStatus;
            string text = active && status.Length > 0 ? status : AlwaysHdrDefaultText;
            if (_alwaysHdrDesc.Text != text) _alwaysHdrDesc.Text = text;
        }

        private void OnRemoveAlwaysHdr()
        {
            if (MessageBox.Show(this, "关闭常开 HDR、恢复你的校准配置文件，并删除常开 HDR " +
                                      "创建的所有色彩配置文件？", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            _engine.RemoveAlwaysHdr();
            _loadingSettings = true;
            try { _swAlwaysHdr.Checked = false; }
            finally { _loadingSettings = false; }
            UpdateAlwaysHdrSettings(false);
        }

        /// <summary>
        /// Always-HDR builds on the profile the Windows HDR Calibration app makes. Without one the mode can't correct
        /// anything, so it is not turned on: the user is told how to make one, and the Microsoft Store can be opened.
        /// </summary>
        private bool CheckCalibrationProfile()
        {
            if (AlwaysHdrProfiles.AnyCalibrationProfile(out int hdrDisplays)) return true;
            if (hdrDisplays == 0)
            {
                MessageBox.Show(this, "未找到 HDR 显示器。常开 HDR 需要一台在 Windows 设置 › 显示 中已启用 HDR 的显示器。",
                                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            var answer = MessageBox.Show(this,
                "常开 HDR 需要 Windows HDR 校准配置文件，而你的 HDR 显示器还没有。\n\n" +
                "1. 从 Microsoft Store 安装免费的“Windows HDR 校准”应用。\n" +
                "2. 打开 HDR（Win+Alt+B）并运行一次。\n" +
                "3. 然后在此开启常开 HDR。\n\n" +
                "现在打开 Microsoft Store 吗？", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (answer == DialogResult.Yes) OpenHdrCalibrationInStore();
            return false;
        }

        private static void OpenHdrCalibrationInStore()
        {
            foreach (string uri in new[] { "ms-windows-store://search/?query=Windows%20HDR%20Calibration",
                                           "https://apps.microsoft.com/search?query=Windows+HDR+Calibration" })
            {
                try
                {
                    Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
                    return;
                }
                catch { }
            }
        }

        /// <summary>Settings that do nothing in the current mode are greyed out, and the texts say what applies.</summary>
        private void UpdateAlwaysHdrSettings(bool alwaysOn)
        {
            _swKeepDesktopSdr.Enabled = !alwaysOn;
            _swAlwaysKeepHdr.Enabled = alwaysOn && HdrEngine.AlwaysHdrSupported;
            _shadowLift.Enabled = alwaysOn && HdrEngine.AlwaysHdrSupported;
            if (_keepDesktopDesc != null) _keepDesktopDesc.Text = alwaysOn ? "常开 HDR 时不使用。" : KeepDesktopText;
            if (_backToSdrDesc != null)
                _backToSdrDesc.Text = alwaysOn ? "常开 HDR：HDR 内容结束后何时恢复校正。" : BackToSdrText;
        }

        private static Label SectionDescription(string text) => new()
        {
            UseMnemonic = false,   // "&" must show as "&", not underline the next letter
            Text = text, Font = Theme.Small, ForeColor = Theme.Muted, Dock = DockStyle.Fill, AutoEllipsis = true,
            TextAlign = ContentAlignment.TopLeft, Margin = new Padding(2, 0, 0, 6), AutoSize = false
        };

        /// <summary>The description line of a <see cref="SettingRow"/>.</summary>
        private static SettingText RowDescription(SettingCard row) => row.Description;

        /// <summary>Shows or hides the detail rows of "Videos / RTX Video HDR" (only shown while the main switch is on).</summary>
        private void SetVideoDetailsVisible(bool visible)
        {
            if (_settingsPage == null) return;
            _settingsPage.SuspendLayout();
            foreach (var (row, height, control) in _videoDetailRows)
            {
                // Same scale as the "Switch to HDR for videos" row, which is never hidden: WinForms DPI-scales row
                // heights (68 -> 102 px at 150 %), so restoring the plain value made these rows smaller than the rest.
                float scale = _settingsPage.RowStyles[_videoMasterRow].Height / 68f;
                _settingsPage.RowStyles[row].Height = visible ? height * scale : 0;
                control.Visible = visible;
            }
            _settingsPage.ResumeLayout(true);
        }

        private void UpdateScriptStatus()
        {
            bool seen = _engine.BrowserScriptSeen;
            if (_scriptStatusLabel == null || _lastScriptSeen == seen) return;
            _lastScriptSeen = seen;
            _scriptStatusLabel.Text = seen
                ? "已检测 ✓"
                : "尚未检测到 —— 请播放一个 YouTube 视频，或查看指南。";
            _scriptStatusLabel.ForeColor = seen ? Theme.Muted : Theme.Warn;
        }

        private void OpenScriptGuide()
        {
            const string url = "https://github.com/VantaCode420/SmartHdrManager#browser-script-needed-for-youtube-hdr-and-browser-videos";
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            }
            catch
            {
                string readme = Path.Combine(AppContext.BaseDirectory, "README.md");
                OpenInNotepad(readme);
            }
        }

        private void OnResetSettings()
        {
            var answer = MessageBox.Show(this,
                "将所有设置恢复为默认值？\n\n你的游戏、它们的 HDR 开关及单游戏选项都会保留。" +
                "“开机启动”不会被修改。",
                "恢复默认设置", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            _engine.ResetSettings();
            _applyHotkeys();
            LoadSettings();
            RebuildGames();
        }

        private static Label SectionHeader(string text) => new()
        {
            UseMnemonic = false,   // "&" must show as "&", not underline the next letter
            Text = text, Font = Theme.Section, ForeColor = Theme.Text, Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.BottomLeft, Margin = new Padding(2, 0, 0, 2), AutoSize = false
        };

        /// <summary>A settings card: title and description (drawn by the card, see <see cref="SettingCard"/>), control on the right.</summary>
        private static SettingCard SettingRow(string title, string description, Control control)
        {
            const int w = CardWidth - 8;   // a little narrower: room for the scrollbar
            const int h = 60;
            control.Location = new Point(w - 18 - control.Width, (h - control.Height) / 2);
            return new SettingCard(title, description, control)
            {
                Radius = 10, BackColor = Theme.Surface, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8), Size = new Size(w, h)
            };
        }

        private Control BuildLogPage()
        {
            var card = new RoundedPanel { Radius = 12, BackColor = Theme.Surface, Padding = new Padding(14, 12, 6, 12), Margin = new Padding(0) };
            _log.BackColor = Theme.Surface;
            _log.ForeColor = Theme.Text;
            _log.Font = Theme.Small;   // Chinese log lines: Microsoft YaHei UI instead of a Latin-only monospace font
            Theme.UseDarkScrollbars(_log);
            card.Controls.Add(_log);
            return card;
        }

        // ------------------------------------------------------------------
        // Events
        // ------------------------------------------------------------------
        private void WireEvents()
        {
            _tabs.SelectedIndexChanged += (_, _) => ShowPage(_tabs.SelectedIndex);
            _pauseButton.Click += (_, _) =>
            {
                // While a manual override is active this button ends it; otherwise it pauses/resumes automation
                if (_engine.OverrideMode != HdrOverride.None) _setOverride(HdrOverride.None, null);
                else _setPaused(!_engine.Paused);
                RefreshView();
            };
            _search.TextChanged += (_, _) => RebuildGames();

            _games.HdrToggled += (_, item) =>
            {
                _engine.SetGameHdr(item.Processes, item.Hdr, item.Name);   // turning it on also undoes "Never HDR"
                SyncRenoDxSwitch();
                if (item.Excluded)
                {
                    BeginInvoke(new Action(RebuildGames));   // not inside the list's own click handler
                    UpdateNeverHdrDescription();
                }
                UpdateGamesCount();
            };
            _engine.LibraryChanged += OnLibraryChanged;
            // _games.AnimationStats reports the scroll frame rate (diagnostics) – not logged in releases: it filled the log
            _swShowOthers.CheckedChanged += (_, _) =>
            {
                if (_loadingSettings) return;
                _engine.Update(c => c.ShowOtherPrograms = _swShowOthers.Checked);
                RebuildGames();
            };
            _swRenoDx.CheckedChanged += async (_, _) =>
            {
                if (_loadingSettings) return;
                bool on = _swRenoDx.Checked;
                _swRenoDx.Enabled = false;
                try
                {
                    await Task.Run(() => _engine.SetAutoHdrForRenoDx(on));   // checks the game folders
                    if (!IsDisposed) ResolveRenoDxConflicts(on);
                }
                finally
                {
                    if (!IsDisposed)
                    {
                        _swRenoDx.Enabled = true;
                        RebuildGames();
                    }
                }
            };
            _minimumHdr.ValueChanged += (_, _) => { if (!_loadingSettings) _engine.Update(c => c.MinimumHdrSeconds = _minimumHdr.Value); };
            _shadowLift.ValueChanged += (_, _) => { if (!_loadingSettings) _engine.Update(c => c.AlwaysHdrShadowLift = _shadowLift.Value); };
            _hotkeyChoice.SelectedIndexChanged += (_, _) =>
            {
                if (_loadingSettings) return;
                string mode = HotkeyModes[Math.Clamp(_hotkeyChoice.SelectedIndex, 0, HotkeyModes.Length - 1)];
                _engine.Update(c => c.HotkeyModifier = mode);
                _applyHotkeys();
            };
            foreach (var (_, sw) in _monitorSwitches)
                sw.CheckedChanged += (_, _) => OnMonitorToggled(sw);

            _swAutostart.CheckedChanged += (_, _) =>
            {
                if (_loadingSettings) return;
                if (!TrayAndStartupManager.SetAutostart(_swAutostart.Checked))
                {
                    MessageBox.Show(this, "无法更新 Windows 启动项。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    _loadingSettings = true;
                    _swAutostart.Checked = TrayAndStartupManager.IsAutostartEnabled();
                    _loadingSettings = false;
                }
            };
            _scanInterval.ValueChanged += (_, _) =>
            {
                if (_loadingSettings) return;
                int days = _scanInterval.Value;
                _engine.Update(c => c.DriveScanIntervalDays = days);
                UpdateScanDescription();
            };
            _swBrowserWindowed.CheckedChanged += (_, _) => { if (!_loadingSettings) _engine.Update(c => c.EnableHdrForBrowserInWindowedMode = _swBrowserWindowed.Checked); };
            _swKeepBrowserHdr.CheckedChanged += (_, _) => { if (!_loadingSettings) _engine.Update(c => c.KeepBrowserHdrWhenNotFocused = _swKeepBrowserHdr.Checked); };
            _swColorProfile.CheckedChanged += (_, _) => { if (!_loadingSettings) _engine.Update(c => c.ReloadColorProfileAfterSdr = _swColorProfile.Checked); };
            _swRefreshApps.CheckedChanged += (_, _) => { if (!_loadingSettings) _engine.Update(c => c.RefreshAppsAfterSdr = _swRefreshApps.Checked); };
            _swAlwaysKeepHdr.CheckedChanged += (_, _) => { if (!_loadingSettings) _engine.Update(c => c.AlwaysHdrKeepHdrOnExit = _swAlwaysKeepHdr.Checked); };
            _swAlwaysHdr.CheckedChanged += (_, _) =>
            {
                if (_loadingSettings) return;
                bool on = _swAlwaysHdr.Checked;
                if (on && !CheckCalibrationProfile())
                {
                    _loadingSettings = true;
                    try { _swAlwaysHdr.Checked = false; }
                    finally { _loadingSettings = false; }
                    return;
                }
                if (on && MessageBox.Show(this,
                        "常开 HDR 保持 Windows HDR 开启并切换色彩配置文件：SDR 内容使用 gamma 2.2 校正，" +
                        "HDR 内容仅使用你自己的校准。\n\n" +
                        "请在“游戏”标签页中打开你的 HDR 游戏。未在此打开的游戏仍会保留校正，" +
                        "其暗部会显得过暗。\n\n" +
                        "OLED 显示器：长期停留在 HDR 桌面会让大面积的亮色窗口变暗，并加速面板老化。\n\n" +
                        "开启常开 HDR 吗？", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes)
                {
                    _loadingSettings = true;
                    try { _swAlwaysHdr.Checked = false; }
                    finally { _loadingSettings = false; }
                    return;
                }
                _engine.Update(c => c.AlwaysHdrMode = on);
                UpdateAlwaysHdrSettings(on);
            };
            _fallback.ValueChanged += (_, _) => { if (!_loadingSettings) _engine.Update(c => c.SdrFallbackDelaySeconds = _fallback.Value); };

            _swVideoAuto.CheckedChanged += (_, _) =>
            {
                if (_loadingSettings) return;
                _engine.Update(c => c.VideoHdrAutomation = _swVideoAuto.Checked);
                UpdateVideoDependents();
            };
            _videoMode.SelectedIndexChanged += (_, _) =>
            {
                if (_loadingSettings) return;
                string mode = VideoModes[Math.Clamp(_videoMode.SelectedIndex, 0, VideoModes.Length - 1)];
                _engine.Update(c => c.VideoHdrMode = mode);
            };
            _videoTrigger.SelectedIndexChanged += (_, _) =>
            {
                if (_loadingSettings) return;
                string trigger = VideoTriggerModes[Math.Clamp(_videoTrigger.SelectedIndex, 0, VideoTriggerModes.Length - 1)];
                _engine.Update(c => c.VideoHdrTrigger = trigger);
            };
            _swVideoBrowsers.CheckedChanged += (_, _) =>
            {
                if (_loadingSettings) return;
                _engine.Update(c => c.VideoHdrInBrowsers = _swVideoBrowsers.Checked);
                UpdateVideoDependents();
            };
            _swVideoPlayers.CheckedChanged += (_, _) => { if (!_loadingSettings) _engine.Update(c => c.VideoHdrInPlayers = _swVideoPlayers.Checked); };
            _videoRevert.ValueChanged += (_, _) => { if (!_loadingSettings) _engine.Update(c => c.VideoHdrRevertSeconds = _videoRevert.Value); };
            _swVideoBattery.CheckedChanged += (_, _) => { if (!_loadingSettings) _engine.Update(c => c.VideoHdrDisableOnBattery = _swVideoBattery.Checked); };
            _swKeepDesktopSdr.CheckedChanged += (_, _) =>
            {
                if (_loadingSettings) return;
                bool on = _swKeepDesktopSdr.Checked;
                _engine.Update(c => c.KeepDesktopSdr = on);
                _engine.Log("CONFIG", on
                    ? "桌面保持 SDR：开 —— 你或其他程序开启的 HDR 也会被切回 SDR。"
                    : "桌面保持 SDR：关 —— 只切回本程序开启的 HDR。");
            };
            _swAutoUpdate.CheckedChanged += (_, _) =>
            {
                if (_loadingSettings) return;
                bool on = _swAutoUpdate.Checked;
                _engine.Update(c => c.CheckForUpdatesAutomatically = on);
                _engine.Log("UPDATE", on ? "已开启每周更新检查。" : "已关闭每周更新检查。");
            };

            Resize += (_, _) =>
            {
                // Minimize = hide to tray (no taskbar button, not in Alt-Tab)
                if (WindowState == FormWindowState.Minimized)
                    BeginInvoke(new Action(HideToTray));
            };

            FormClosing += (_, e) =>
            {
                if (!_reallyExit && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    HideToTray();
                }
            };
        }

        /// <summary>
        /// The content is a centred column of at most <see cref="MaxContentWidth"/> (wide / maximized windows), placed
        /// here instead of docked with a changing padding: when the window is wider than the column, resizing only moves
        /// the column, and nothing inside it is laid out again. (The padding version laid out every control twice on
        /// each step of a resize.)
        /// </summary>
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (_root == null || WindowState == FormWindowState.Minimized) return;
            Size client = ClientSize;
            int width = Math.Min(client.Width, LogicalToDeviceUnits(MaxContentWidth) + _root.Padding.Horizontal);
            var bounds = new Rectangle((client.Width - width) / 2, 0, width, client.Height);
            if (_root.Bounds != bounds) _root.Bounds = bounds;
        }

        // ------------------------------------------------------------------
        // Show / hide
        // ------------------------------------------------------------------
        public void ShowFromTray()
        {
            if (!Visible)
            {
                LoadSettings();
                RebuildGames();
                Show();
                // Games installed or deleted while the app ran in the tray; the list updates when this is done
                _ = Task.Run(() => _engine.RefreshLibrary(fullRescan: false, quiet: true));
            }
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            TopMost = true; TopMost = false;   // reliably bring to front from a background process
            Activate();
            RefreshView();
        }

        public void HideToTray()
        {
            if (IsDisposed) return;
            // Hide first: restoring a minimized window while it is still visible made it flash up before it vanished
            Hide();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            HiddenToTray?.Invoke(this, EventArgs.Empty);
        }

        private const int WM_SYSCOMMAND = 0x0112;
        private const int SC_MINIMIZE = 0xF020;

        /// <summary>
        /// The title bar's minimize button hides the window straight to the tray – no minimize animation to a taskbar
        /// button that disappears right after. (Win+D / Win+M still minimize; Resize then hides the window.)
        /// </summary>
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_SYSCOMMAND && ((int)m.WParam.ToInt64() & 0xFFF0) == SC_MINIMIZE)
            {
                HideToTray();
                return;
            }
            base.WndProc(ref m);
        }

        public void AllowExit() => _reallyExit = true;

        // ------------------------------------------------------------------
        // Refresh (called every 500 ms by the tray context while the window is visible)
        // ------------------------------------------------------------------
        public void RefreshView()
        {
            var s = _engine.Status;
            UpdateScriptStatus();
            UpdateAlwaysHdrDescription(s.AlwaysHdr);

            // Visual state: 0 off, 1 on, 2 paused; +10 / +20 while a manual override (HDR / SDR) is active.
            // Always-HDR: the card shows whether Windows HDR is really on (corrected or HDR content), not the engine's view.
            bool visualOn = s.AlwaysHdr ? s.AlwaysRealHdr : s.HdrOn;
            int state = (s.Paused && s.Override == HdrOverride.None ? 2 : visualOn ? 1 : 0) + (int)s.Override * 10;
            string label = s.Override switch
            {
                HdrOverride.ForceHdr => "已强制开启 HDR",
                HdrOverride.ForceSdr => "已强制 SDR",
                _ => state == 2 ? (visualOn ? (s.AlwaysHdr ? "常开 HDR · 已暂停" : "HDR 开启 · 已暂停") : "自动化已暂停")
                     : !s.AlwaysHdr ? (s.HdrOn ? "HDR 已开启" : "HDR 已关闭")
                     : s.AlwaysSdrFor != null ? $"“{s.AlwaysSdrFor}”使用 SDR"
                     : !s.AlwaysRealHdr ? "HDR 已关闭（由你关闭）"
                     : s.HdrOn ? "HDR 内容 · 未校正" : "常开 HDR · SDR 已校正"
            };
            if (state != _lastState || label != _lastHdrLabel)
            {
                _lastState = state;
                _lastHdrLabel = label;

                _statusCard.SetState(state == 2 ? HdrVisualState.Paused : visualOn ? HdrVisualState.On : HdrVisualState.Off);
                _hdrLabel.Text = label;

                if (s.Override != HdrOverride.None)
                {
                    _pauseButton.Text = "恢复自动";
                    _pauseButton.Glyph = Theme.GlyphPlay;
                    _pauseButton.Primary = true;
                }
                else if (state == 2)
                {
                    _pauseButton.Text = "继续自动化";
                    _pauseButton.Glyph = Theme.GlyphPlay;
                    _pauseButton.Primary = true;
                }
                else
                {
                    _pauseButton.Text = "暂停自动化";
                    _pauseButton.Glyph = Theme.GlyphPause;
                    _pauseButton.Primary = false;
                }
            }

            string detail;
            if (s.Override != HdrOverride.None)
            {
                string length = s.OverrideRemainingMs >= 0
                    ? $"剩余 {Math.Max(1, (int)Math.Ceiling(s.OverrideRemainingMs / 60000.0))} 分钟"
                    : "直到你手动恢复";
                string shortcut = HotkeySettings.Describe(_engine.Read(c => c.HotkeyModifier), 'O');
                detail = shortcut.Length > 0 ? $"手动覆盖 · {length}  （{shortcut}）" : $"手动覆盖 · {length}";
            }
            else if (s.Paused)
            {
                detail = "在你继续之前不会自动切换 HDR。";
            }
            else if (s.BlockedBy != null)
            {
                detail = $"HDR 已阻止 —— {s.BlockedBy} 正在运行（程序 › 录制与串流）";
            }
            else if (s.LaunchHold)
            {
                detail = s.RunningGame != null ? $"以 HDR 启动 · {s.RunningGame}" : "以 HDR 启动 · 正在启动…";
            }
            else if (s.WaitingForGame != null)
            {
                detail = $"{s.WaitingForGame} 已启动 · {s.WaitingSecondsLeft} 秒后开启 HDR（游戏选项）";
            }
            else if (s.RunningGame != null)
            {
                detail = $"HDR 游戏运行中：{s.RunningGame}";
            }
            else if (s.FollowingLauncher != null)
            {
                detail = $"{s.FollowingLauncher} 已关闭 · 正在等待它启动的游戏…";
            }
            else if (s.Video != null)
            {
                detail = s.HoldSecondsLeft > 0 ? $"视频已停止 · {FormatSeconds(s.HoldSecondsLeft)} 后切回 SDR" : $"正在播放：{s.Video}";
            }
            else if (s.HoldSecondsLeft > 0)
            {
                detail = $"HDR 继续保持 {s.HoldSecondsLeft} 秒";
            }
            else
            {
                detail = string.IsNullOrEmpty(s.ActiveProcess)
                    ? "等待中…"
                    : $"活动窗口：{s.ActiveProcess}{(s.IsFullscreen ? "（全屏）" : "")}";
            }
            if (_detailLabel.Text != detail) _detailLabel.Text = detail;

            bool scanning = _scanInFlight || _engine.IsScanning;
            if (_scanButton.Enabled == scanning)
            {
                _scanButton.Enabled = !scanning;
                _scanButton.Text = scanning ? "扫描中…" : "扫描游戏";
            }

            var lines = _engine.ReadLog(ref _logCursor);
            if (lines.Length > 0)
            {
                _log.AppendText(string.Join(Environment.NewLine, lines) + Environment.NewLine);
                if (_log.TextLength > 200_000)
                    _log.Text = _log.Text[^100_000..];
            }
        }

        // ------------------------------------------------------------------
        // Games page
        // ------------------------------------------------------------------
        /// <summary>45 -> "45 s", 299 -> "4:59 min" (long video delays since 2.5.2).</summary>
        private static string FormatSeconds(int seconds) =>
            seconds < 60 ? $"{seconds} 秒" : $"{seconds / 60}:{seconds % 60:00} 分钟";

        private void RebuildGames()
        {
            string filter = _search.Text.Trim();
            bool showOthers = _engine.Read(c => c.ShowOtherPrograms);
            // "Never HDR" games are hidden from the list, but a search finds them so they can be turned back on
            var items = _engine.GetGameRows(showOthers, includeExcluded: filter.Length > 0)
                .Where(r => filter.Length == 0 ||
                            r.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                            r.Subtitle.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .Select(r => new GameItem(r))
                .ToArray();

            // Keeps the selection and scroll position
            _games.SetItems(items, _games.SelectedItem?.Key);
            UpdateGamesCount();

            int renoDx = _engine.RenoDxGameCount();
            if (_swRenoDx.Enabled) SyncRenoDxSwitch();   // Never HDR or Restore can turn it off; not while the switch itself is being changed
            _renoDxCount.Text = renoDx == 0 ? "未找到带有 RenoDX 附加组件的游戏"
                              : renoDx == 1 ? "在 1 个游戏中找到 RenoDX 附加组件"
                              : $"在 {renoDx} 个游戏中找到 RenoDX 附加组件";
        }

        /// <summary>
        /// The RenoDX Games switch was just changed: lists the games whose own switch, set by hand, disagrees with it, so
        /// the user decides per game. Closing the list keeps every choice. No conflict: nothing is shown.
        /// </summary>
        private void ResolveRenoDxConflicts(bool switchOn)
        {
            var conflicts = _engine.GetRenoDxConflicts();
            if (conflicts.Count == 0) return;

            var (dlg, list) = CreateRenoDxConflictDialog(conflicts, switchOn);
            using (dlg)
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                    _engine.OverrideRenoDxChoices(list.Items.Where(i => i.Hdr).Select(i => i.Key).ToList());
            }
            _engine.TurnOffRenoDxIfAllOff();
            SyncRenoDxSwitch();
        }

        /// <summary>Shows the state of the RenoDX Games switch after the engine changed it, without running its click logic.</summary>
        private void SyncRenoDxSwitch()
        {
            bool on = _engine.Read(c => c.AutoHdrForRenoDx);
            if (_swRenoDx.Checked == on) return;
            bool wasLoading = _loadingSettings;
            _loadingSettings = true;
            try { _swRenoDx.Checked = on; }
            finally { _loadingSettings = wasLoading; }
        }

        private (Form Dialog, GameList List) CreateRenoDxConflictDialog(List<GameRow> conflicts, bool switchOn)
        {
            var dlg = new Form
            {
                Text = "RenoDX 游戏",
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.Sizable, SizeGripStyle = SizeGripStyle.Hide,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false,
                BackColor = Theme.Back, ForeColor = Theme.Text, Font = Theme.Body,
                Icon = _windowIcon, KeyPreview = true,
                Padding = new Padding(16)
            };
            dlg.HandleCreated += (_, _) => Theme.StyleWindow(dlg.Handle);
            dlg.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Escape)
                {
                    dlg.DialogResult = DialogResult.Cancel;
                    e.Handled = e.SuppressKeyPress = true;
                }
            };

            dlg.SuspendLayout();
            var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = new Padding(0) };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));    // title + count
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));    // description
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));    // the list
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));    // buttons

            var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.Controls.Add(new Label
            {
                Text = "你手动设置的游戏", Font = Theme.Section, ForeColor = Theme.Text, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Margin = new Padding(2, 0, 0, 0)
            }, 0, 0);
            var count = new Label { AutoSize = true, Font = Theme.Small, ForeColor = Theme.Muted, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, Margin = new Padding(12, 0, 2, 0) };
            header.Controls.Add(count, 1, 0);
            table.Controls.Add(header, 0, 0);

            table.Controls.Add(new Label
            {
                Text = switchOn
                    ? "常开 HDR 已开启，但你手动关闭了这些游戏的 HDR。打开某个游戏的开关即可覆盖你的选择，为其使用 HDR。"
                    : "常开 HDR 已关闭，但你手动打开了这些游戏的 HDR。打开某个游戏的开关即可覆盖你的选择，关闭其 HDR。",
                Font = Theme.Small, ForeColor = Theme.Muted, AutoSize = false, Dock = DockStyle.Fill, UseMnemonic = false,
                TextAlign = ContentAlignment.TopLeft, AutoEllipsis = true, Margin = new Padding(2, 0, 2, 6)
            }, 0, 1);

            var listCard = new RoundedPanel { Radius = 12, BackColor = Theme.Surface, Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(6) };
            var list = new GameList { Dock = DockStyle.Fill };
            listCard.Controls.Add(list);
            table.Controls.Add(listCard, 0, 2);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = new Padding(0, 12, 0, 0) };
            var done = new ModernButton { Text = "完成", Primary = true, AutoSize = true, Margin = new Padding(8, 0, 0, 0) };
            var overrideAll = new ModernButton { Text = "全部覆盖", AutoSize = true, Margin = new Padding(0) };
            buttons.Controls.Add(done);
            buttons.Controls.Add(overrideAll);
            table.Controls.Add(buttons, 0, 3);

            void UpdateCount()
            {
                int picked = list.Items.Count(i => i.Hdr);
                count.Text = (list.Items.Count == 1 ? "1 个游戏" : $"{list.Items.Count} 个游戏") + (picked > 0 ? $" · 已选 {picked} 个待覆盖" : "");
            }
            list.HdrToggled += (_, _) => UpdateCount();
            done.Click += (_, _) => dlg.DialogResult = DialogResult.OK;
            overrideAll.Click += (_, _) =>
            {
                foreach (var item in list.Items) item.Hdr = true;
                dlg.DialogResult = DialogResult.OK;
            };

            dlg.Controls.Add(table);
            dlg.AutoScaleDimensions = new SizeF(96F, 96F);
            dlg.AutoScaleMode = AutoScaleMode.Dpi;
            dlg.ClientSize = new Size(560, Math.Clamp(200 + conflicts.Count * 50, 300, 500));
            dlg.ResumeLayout(false);
            WindowMemory.Remember(dlg, _engine, WindowMemory.RenoDxConflicts, new Size(560, 300));
            list.SetItems(conflicts.Select(r => new GameItem(r)).ToArray(), null);
            UpdateCount();
            return (dlg, list);
        }

        private void UpdateGamesCount()
        {
            if (IsDisposed) return;
            int enabled = _games.Items.Count(i => i.Hdr);
            _gamesCount.Text = $"{enabled} 个已启用 HDR · 显示 {_games.Items.Count} 个";
        }

        private async void OnScan(object? sender, EventArgs e)
        {
            _scanInFlight = true;
            _scanButton.Enabled = false;
            _scanButton.Text = "扫描中…";
            try { await Task.Run(() => _engine.ScanDrives()); }
            finally
            {
                _scanInFlight = false;
                if (!IsDisposed)
                {
                    _scanButton.Text = "扫描游戏";
                    _scanButton.Enabled = true;
                    RebuildGames();
                }
            }
        }

        private void OnAddExe()
        {
            using var dlg = new OpenFileDialog
            {
                Title = "选择应使用 HDR 的游戏或程序（.exe）",
                Filter = "程序 (*.exe)|*.exe|所有文件 (*.*)|*.*",
                Multiselect = true,
                InitialDirectory = _engine.GetInitialDirectory() ?? string.Empty
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            foreach (var file in dlg.FileNames)
                _engine.AddGame(HdrEngine.CleanExeInput(file), fromHotkey: false, exePath: file);
            RebuildGames();
        }

        private void OnAddRunning()
        {
            var picked = PickRunningProcess();
            if (picked == null) return;
            _engine.AddGame(picked.Value.Name, fromHotkey: false, exePath: picked.Value.Path);
            RebuildGames();
        }

        private void OnExclude()
        {
            if (_games.SelectedItem is not GameItem item)
            {
                MessageBox.Show(this, "请先在列表中选择一个游戏。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            _engine.IgnoreProcesses(item.Processes, item.Name);
            RebuildGames();
            UpdateNeverHdrDescription();
        }

        /// <summary>
        /// "Never HDR" games with a way to undo it (2.6.1 – before, excluded games could only be undone in config.json).
        /// The same list as the Games tab: icon, name, source and a switch. Switch on = HDR for the game (like in the
        /// Games tab, it is no longer excluded); Restore = no longer excluded, HDR stays off.
        /// </summary>
        private void OnManageNeverHdr()
        {
            const string prefix = "禁用 HDR  ·  ";
            var items = _engine.GetExcludedRows()
                .Select(r => new GameItem(new GameRow
                {
                    Key = r.Key, Name = r.Name, Processes = r.Processes, ExePath = r.ExePath, Excluded = true,
                    Subtitle = r.Subtitle.StartsWith(prefix, StringComparison.Ordinal) ? r.Subtitle[prefix.Length..] : r.Subtitle
                }))
                .ToList();

            using var dlg = new Form
            {
                Text = "禁用 HDR 的游戏",
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.Sizable, SizeGripStyle = SizeGripStyle.Hide,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false,
                BackColor = Theme.Back, ForeColor = Theme.Text, Font = Theme.Body,
                Icon = _windowIcon, KeyPreview = true,
                Padding = new Padding(16)
            };
            dlg.HandleCreated += (_, _) => Theme.StyleWindow(dlg.Handle);
            dlg.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Escape)
                {
                    dlg.DialogResult = DialogResult.Cancel;
                    e.Handled = e.SuppressKeyPress = true;
                }
            };

            dlg.SuspendLayout();
            var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = new Padding(0) };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));    // title + count
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));    // description
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));    // the list
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));    // buttons

            // Title on the left, "2 games" on the right (like "6 with HDR · 36 shown" in the Games tab)
            var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.Controls.Add(new Label
            {
                Text = "禁用 HDR 的游戏", Font = Theme.Section, ForeColor = Theme.Text, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Margin = new Padding(2, 0, 0, 0)
            }, 0, 0);
            var count = new Label { AutoSize = true, Font = Theme.Small, ForeColor = Theme.Muted, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, Margin = new Padding(12, 0, 2, 0) };
            header.Controls.Add(count, 1, 0);
            table.Controls.Add(header, 0, 0);

            table.Controls.Add(new Label
            {
                Text = "打开某个游戏的开关即可重新使用 HDR，或选中它后点击“恢复”。",
                Font = Theme.Small, ForeColor = Theme.Muted, AutoSize = false, Dock = DockStyle.Fill, UseMnemonic = false,
                TextAlign = ContentAlignment.TopLeft, AutoEllipsis = true, Margin = new Padding(2, 0, 2, 6)
            }, 0, 1);

            // The list, in the same rounded card as the Games tab
            var listCard = new RoundedPanel { Radius = 12, BackColor = Theme.Surface, Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(6) };
            var list = new GameList { Dock = DockStyle.Fill };
            var empty = new Label
            {
                Text = "没有被排除的游戏。\n在“游戏”标签页中点击“禁用 HDR”可在此添加游戏。",
                Font = Theme.Body, ForeColor = Theme.Muted, BackColor = Theme.Surface, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false
            };
            listCard.Controls.Add(list);
            listCard.Controls.Add(empty);
            table.Controls.Add(listCard, 0, 2);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = new Padding(0, 12, 0, 0) };
            var close = new ModernButton { Text = "关闭", Primary = true, AutoSize = true, Margin = new Padding(8, 0, 0, 0) };
            var restore = new ModernButton { Glyph = Theme.GlyphRefresh, Text = "恢复", AutoSize = true, Margin = new Padding(0) };
            // Own tooltip for this dialog: the main window's tooltip would keep the closed dialog's button alive
            using var tips = new ToolTip();
            tips.SetToolTip(restore, "将所选游戏从此列表移除 —— 在“游戏”标签页中打开它之前，HDR 保持关闭");
            buttons.Controls.Add(close);
            buttons.Controls.Add(restore);
            table.Controls.Add(buttons, 0, 3);

            void ShowItems(List<GameItem> rows)
            {
                list.SetItems(rows, list.SelectedItem?.Key);
                list.Visible = rows.Count > 0;
                empty.Visible = rows.Count == 0;
                restore.Enabled = rows.Count > 0;
                int on = rows.Count(i => i.Hdr);
                count.Text = rows.Count == 1 ? "1 个游戏" : $"{rows.Count} 个游戏";
                if (on > 0) count.Text += $" · {on} 个已重新启用 HDR";
            }

            // Switch on: HDR for the game (this also undoes "Never HDR"). Switch off again: back to "Never HDR".
            list.HdrToggled += (_, item) =>
            {
                if (item.Hdr)
                    _engine.SetGameHdr(item.Processes, true, item.Name);
                else
                    _engine.IgnoreProcesses(item.Processes, item.Name);
                int on = list.Items.Count(i => i.Hdr);
                count.Text = (list.Items.Count == 1 ? "1 个游戏" : $"{list.Items.Count} 个游戏") + (on > 0 ? $" · {on} 个已重新启用 HDR" : "");
            };
            restore.Click += (_, _) =>
            {
                if (list.SelectedItem is not GameItem item)
                {
                    MessageBox.Show(dlg, "请先在列表中选择一个游戏。", dlg.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                if (!item.Hdr)   // switched on already = not excluded any more
                    _engine.RestoreProcesses(item.Processes, item.Name);
                ShowItems(list.Items.Where(i => i.Key != item.Key).ToList());
            };
            close.Click += (_, _) => dlg.DialogResult = DialogResult.OK;

            dlg.Controls.Add(table);
            dlg.AutoScaleDimensions = new SizeF(96F, 96F);
            dlg.AutoScaleMode = AutoScaleMode.Dpi;
            dlg.ClientSize = new Size(560, 500);
            dlg.ResumeLayout(false);
            WindowMemory.Remember(dlg, _engine, WindowMemory.NeverHdr, new Size(520, 360));
            ShowItems(items);
            dlg.ShowDialog(this);

            RebuildGames();
            UpdateNeverHdrDescription();
        }

        /// <summary>Settings › Never HDR games: "2 games excluded – undo it here."</summary>
        private void UpdateNeverHdrDescription()
        {
            if (_neverHdrDesc == null || IsDisposed) return;
            int count = _engine.GetExcludedRows().Count;
            _neverHdrDesc.Text = count == 0 ? "无。在“游戏”标签页中点击“禁用 HDR”可在此添加游戏。"
                : count == 1 ? "已排除 1 个游戏 —— 可在此撤销。"
                : $"已排除 {count} 个游戏 —— 可在此撤销。";
        }

        private void OnLibraryChanged(object? sender, EventArgs e)
        {
            // Raised on a background thread
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(new Action(() => { if (!IsDisposed) RebuildGames(); })); } catch { }
        }

        /// <summary>Per-game options dialog: delay before HDR turns on, keep HDR on after the game closes.</summary>
        private void OnGameOptions()
        {
            if (_games.SelectedItem is not GameItem item)
            {
                MessageBox.Show(this, "请先在列表中选择一个游戏。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var current = _engine.GetGameOptions(item.Processes);
            int quickExits = _engine.GetQuickExitCount(item.Processes);   // crash hint (2.6)
            int hintHeight = quickExits > 0 ? 56 : 0;
            var delay = new Stepper { Minimum = 0, Maximum = 120, Step = 5, ZeroText = "关" };
            var keep = new Stepper { Minimum = 0, Maximum = 600, Step = 15, ZeroText = "关" };
            delay.Value = current.HdrDelaySeconds;
            keep.Value = current.KeepHdrAfterExitSeconds;

            using var dlg = new Form
            {
                Text = $"游戏选项 —— {item.Name}",
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.Sizable, SizeGripStyle = SizeGripStyle.Hide,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false,
                BackColor = Theme.Back, ForeColor = Theme.Text, Font = Theme.Body,
                Icon = _windowIcon, KeyPreview = true,
                Padding = new Padding(16)
            };
            dlg.HandleCreated += (_, _) => Theme.StyleWindow(dlg.Handle);
            dlg.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Escape)
                {
                    dlg.DialogResult = DialogResult.Cancel;
                    e.Handled = e.SuppressKeyPress = true;
                }
                else if (e.KeyCode == Keys.Enter && dlg.ActiveControl is not ModernButton)
                {
                    dlg.DialogResult = DialogResult.OK;
                    e.Handled = e.SuppressKeyPress = true;
                }
            };

            dlg.SuspendLayout();
            var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 9, Margin = new Padding(0) };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, hintHeight));   // "closed right after HDR came on" hint
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));   // hint text for the delay (wraps; scales with DPI)
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));   // the exes the game is watched by
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));   // "Launch with HDR" buttons
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));   // "Launch with HDR" hint
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            table.Controls.Add(new Label
            {
                Text = item.Name, Font = Theme.Section, ForeColor = Theme.Text, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Margin = new Padding(2, 0, 0, 8)
            }, 0, 0);
            if (quickExits > 0)
            {
                table.Controls.Add(new Label
                {
                    Text = $"该游戏在 HDR 开启后立即关闭（{quickExits}×）。若发生崩溃：请关闭 RTX HDR（NVIDIA 应用 › " +
                           "图形 › 全局设置），或使用下方的“以 HDR 启动”。",
                    Font = Theme.Small, ForeColor = Theme.Warn, AutoSize = false, Dock = DockStyle.Fill, UseMnemonic = false,
                    TextAlign = ContentAlignment.TopLeft, Margin = new Padding(18, 0, 18, 8)
                }, 0, 1);
            }
            table.Controls.Add(SettingRow("开启 HDR 前的延迟",
                "游戏启动后等待一段时间再开启 HDR。", delay), 0, 2);
            table.Controls.Add(new Label
            {
                Text = "大多数游戏保持“关”即可。只有在切换显示时游戏闪烁或崩溃，才使用 3–5 秒" +
                       "—— 更好的做法是使用下方的“以 HDR 启动”。",
                Font = Theme.Small, ForeColor = Theme.Muted, AutoSize = false, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.TopLeft, Margin = new Padding(18, 0, 18, 8)
            }, 0, 3);
            table.Controls.Add(SettingRow("游戏关闭后保持 HDR",
                "快速重启游戏时不会再次黑屏。", keep), 0, 4);

            // The exes the game is watched by (GitHub issue #11): library games get a list, other programs another exe
            bool library = IsLibraryKey(item.Key);
            var processes = new List<string>(item.Processes);
            var changeExes = new ModernButton
            {
                Text = library ? "Change…" : "更改 exe…", AutoSize = true, Margin = new Padding(0),
                Enabled = !item.Excluded && processes.Count > 0   // a "Never HDR" row: restore it first
            };
            var exesRow = SettingRow("该游戏对应的程序", ExesSummary(item, library), changeExes);
            var exesDesc = exesRow.Description;
            _toolTip.SetToolTip(changeExes, library
                ? "如果监视了错误的 exe：添加正确的那个，移除错误的那个"
                : "重新选择程序的 exe，例如它被改名或移动位置之后");
            changeExes.Click += (_, _) =>
            {
                if (library)
                {
                    if (!EditGameExes(dlg, item.Key, item.Name)) return;
                    processes = (_engine.GetGameExes(item.Key) ?? new List<GameExe>()).Select(x => x.Process).ToList();
                }
                else
                {
                    string? path = PickGameExe(dlg, $"选择“{item.Name}”的 exe", item.ExePath);
                    if (path == null) return;
                    string newProcess = HdrEngine.ProcessNameOf(path);
                    string? other = _engine.GameUsingProcess(newProcess, item.Key);
                    if (other != null && !newProcess.Equals(processes[0], StringComparison.OrdinalIgnoreCase) &&
                        MessageBox.Show(dlg, $"{newProcess}.exe 已在你的列表中（“{other}”）。仍要将它用于“{item.Name}”吗？",
                                        dlg.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    _engine.ReplaceProgramExe(processes[0], path);
                    processes = new List<string> { newProcess };
                }
                exesDesc.Text = library ? ExesSummary(item, true) : $"{processes[0]}.exe";
                RebuildGames();
            };
            table.Controls.Add(exesRow, 0, 5);

            // "Launch with HDR": HDR on first, then the game starts (for games that only check HDR at startup)
            var launch = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(14, 8, 0, 0) };
            var copySteam = new ModernButton { Text = "复制 Steam 启动选项", AutoSize = true, Margin = new Padding(0, 0, 8, 0) };
            var makeShortcut = new ModernButton { Text = "创建 HDR 桌面快捷方式", AutoSize = true, Margin = new Padding(0), Enabled = !string.IsNullOrEmpty(item.ExePath) };
            copySteam.Click += (_, _) => CopySteamLaunchOption(dlg);
            makeShortcut.Click += (_, _) => CreateHdrShortcut(dlg, item);
            launch.Controls.Add(copySteam);
            launch.Controls.Add(makeShortcut);
            table.Controls.Add(launch, 0, 6);
            table.Controls.Add(new Label
            {
                Text = "以 HDR 启动：先开启 HDR，再启动游戏 —— 适用于只有在 HDR 已开启时才有 HDR（或不" +
                       "崩溃）的游戏。Steam：粘贴到 属性 › 启动选项。",
                Font = Theme.Small, ForeColor = Theme.Muted, AutoSize = false, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.TopLeft, Margin = new Padding(18, 4, 18, 0)
            }, 0, 7);

            // At the bottom however tall the window is dragged
            var buttons = new FlowLayoutPanel
            {
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = new Padding(0, 8, 0, 0)
            };
            var save = new ModernButton { Text = "保存", Primary = true, AutoSize = true, Margin = new Padding(8, 0, 0, 0) };
            var cancel = new ModernButton { Text = "取消", AutoSize = true, Margin = new Padding(8, 0, 0, 0) };
            var reset = new ModernButton { Text = "重置", AutoSize = true, Margin = new Padding(0) };
            save.Click += (_, _) => dlg.DialogResult = DialogResult.OK;
            cancel.Click += (_, _) => dlg.DialogResult = DialogResult.Cancel;
            reset.Click += (_, _) => { delay.Value = 0; keep.Value = 0; };
            buttons.Controls.Add(save);
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(reset);
            table.Controls.Add(buttons, 0, 8);

            dlg.Controls.Add(table);
            dlg.AutoScaleDimensions = new SizeF(96F, 96F);
            dlg.AutoScaleMode = AutoScaleMode.Dpi;
            dlg.ClientSize = new Size(620, 504 + hintHeight);
            dlg.ResumeLayout(false);
            WindowMemory.Remember(dlg, _engine, WindowMemory.GameOptions);   // never smaller than this

            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            _engine.SetGameOptions(processes,
                new GameOptions { HdrDelaySeconds = delay.Value, KeepHdrAfterExitSeconds = keep.Value }, item.Name);
            RebuildGames();
        }

        /// <summary>A Games tab row of a library game (not a program added by hand or found by the drive scan).</summary>
        private static bool IsLibraryKey(string key) =>
            !key.StartsWith("proc:", StringComparison.OrdinalIgnoreCase) && !key.StartsWith("never:", StringComparison.OrdinalIgnoreCase);

        /// <summary>"acz.exe, acecombat8.exe · found automatically" for the Options dialog.</summary>
        private string ExesSummary(GameItem item, bool library)
        {
            if (!library) return item.Processes.Count > 0 ? $"{item.Processes[0]}.exe" : string.Empty;
            var exes = _engine.GetGameExes(item.Key) ?? new List<GameExe>();
            bool changed = !_engine.GetGameExeOverride(item.Key).IsEmpty;
            return string.Join(", ", exes.Select(x => x.Process + ".exe")) + (changed ? "  ·  由你修改" : "  ·  自动找到");
        }

        /// <summary>File dialog for one exe, starting in the game's folder. Null when cancelled or not a usable exe.</summary>
        private static string? PickGameExe(IWin32Window owner, string title, string? nearExe)
        {
            string? start = null;
            try
            {
                if (!string.IsNullOrEmpty(nearExe))
                    start = HdrLauncher.GameFolder(nearExe) ?? Path.GetDirectoryName(nearExe);
                if (start != null && !Directory.Exists(start)) start = null;
            }
            catch { start = null; }

            using var dlg = new OpenFileDialog
            {
                Title = title,
                Filter = "程序 (*.exe)|*.exe",
                Multiselect = false,
                InitialDirectory = start ?? string.Empty
            };
            if (dlg.ShowDialog(owner) != DialogResult.OK) return null;
            string path = dlg.FileName;
            string caption = "Smart HDR Manager";
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            {
                MessageBox.Show(owner, "请选择一个存在的程序（.exe）。", caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return null;
            }
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
            if (windows.Length > 0 && path.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(owner, "Windows 文件夹中的程序不能用于游戏：只要 Windows 运行它们，HDR 就会被切换。",
                                caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return null;
            }
            return path;
        }

        /// <summary>
        /// Games tab › Options › Programs: the exes a library game is watched by, with Add exe…, Remove and Reset to detected
        /// (GitHub issue #11). Applied on Save; a rescan keeps the changes. True when something was saved.
        /// </summary>
        private bool EditGameExes(IWin32Window owner, string gameId, string gameName)
        {
            var draft = _engine.GetGameExeOverride(gameId);
            string storedJson = System.Text.Json.JsonSerializer.Serialize(draft);
            var entries = _engine.GetGameExes(gameId, draft) ?? new List<GameExe>();

            using var dlg = new Form
            {
                Text = $"程序 —— {gameName}",
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.Sizable, SizeGripStyle = SizeGripStyle.Hide,   // long paths: drag it wider (#14)
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false,
                BackColor = Theme.Back, ForeColor = Theme.Text, Font = Theme.Body,
                Icon = _windowIcon, KeyPreview = true,
                Padding = new Padding(16)
            };
            dlg.HandleCreated += (_, _) => Theme.StyleWindow(dlg.Handle);
            dlg.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Escape) return;
                dlg.DialogResult = DialogResult.Cancel;
                e.Handled = e.SuppressKeyPress = true;
            };

            dlg.SuspendLayout();
            var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Margin = new Padding(0) };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));    // title + count
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));    // description (wraps; scales with DPI)
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));    // the exes
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));    // Add / Remove / Reset
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));    // Save / Cancel

            // Title on the left, "2 exes" on the right (like the other lists)
            var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.Controls.Add(new Label
            {
                Text = "该游戏对应的程序", Font = Theme.Section, ForeColor = Theme.Text, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Margin = new Padding(2, 0, 0, 0)
            }, 0, 0);
            var count = new Label { AutoSize = true, Font = Theme.Small, ForeColor = Theme.Muted, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, Margin = new Padding(12, 0, 2, 0) };
            header.Controls.Add(count, 1, 0);
            table.Controls.Add(header, 0, 0);

            table.Controls.Add(new Label
            {
                Text = "这些程序运行时即开启 HDR。exe 选错了？请添加游戏真正的那个 —— 通常是文件夹中最大的" +
                       "exe（常见于 Binaries\\Win64），并移除错误的那个。重新扫描会保留你的修改。",
                Font = Theme.Small, ForeColor = Theme.Muted, AutoSize = false, Dock = DockStyle.Fill, UseMnemonic = false,
                TextAlign = ContentAlignment.TopLeft, Margin = new Padding(2, 2, 2, 10)
            }, 0, 1);

            var list = new ExeList { Dock = DockStyle.Fill, Margin = new Padding(0) };
            table.Controls.Add(list, 0, 2);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 14, 0, 0) };
            var add = new ModernButton { Text = "添加 exe…", AutoSize = true, Margin = new Padding(0, 0, 8, 0) };
            var remove = new ModernButton { Text = "移除", AutoSize = true, Margin = new Padding(0, 0, 8, 0) };
            var reset = new ModernButton { Glyph = Theme.GlyphRefresh, Text = "恢复为自动检测", AutoSize = true, Margin = new Padding(0) };
            using var tips = new ToolTip();   // own tooltip: the main window's would keep the closed dialog's buttons alive
            tips.SetToolTip(add, "选择游戏运行时实际运行的 exe");
            tips.SetToolTip(remove, "不再为此游戏监视所选 exe");
            tips.SetToolTip(reset, "回到 Smart HDR Manager 自动找到的 exe");
            actions.Controls.Add(add);
            actions.Controls.Add(remove);
            actions.Controls.Add(reset);
            table.Controls.Add(actions, 0, 3);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
            var save = new ModernButton { Text = "保存", Primary = true, AutoSize = true, Margin = new Padding(8, 0, 0, 0) };
            var cancel = new ModernButton { Text = "取消", AutoSize = true, Margin = new Padding(8, 0, 0, 0) };
            save.Click += (_, _) => dlg.DialogResult = DialogResult.OK;
            cancel.Click += (_, _) => dlg.DialogResult = DialogResult.Cancel;
            buttons.Controls.Add(save);
            buttons.Controls.Add(cancel);
            table.Controls.Add(buttons, 0, 4);

            void ShowEntries(string? select = null)
            {
                entries = _engine.GetGameExes(gameId, draft) ?? new List<GameExe>();
                var rows = entries.Select(x => new ExeListItem
                {
                    Title = x.Process + ".exe",
                    Path = x.Path,
                    Tag = x.Origin switch { GameExeOrigin.Added => "由你添加", GameExeOrigin.Learned => "从启动器学习", _ => "自动找到" },
                    TagColor = x.Origin switch { GameExeOrigin.Added => Theme.Accent, GameExeOrigin.Learned => Theme.Warn, _ => Theme.Good }
                }).ToList();
                int index = select == null ? -1 : entries.FindIndex(x => x.Process.Equals(select, StringComparison.OrdinalIgnoreCase));
                list.SetItems(rows, index >= 0 ? index : entries.Count > 0 ? 0 : -1);
                count.Text = entries.Count == 1 ? "1 个 exe" : $"{entries.Count} 个 exe";
                if (!draft.IsEmpty) count.Text += " · 由你修改";
                remove.Enabled = entries.Count > 1;
                reset.Enabled = !draft.IsEmpty;
            }

            add.Click += (_, _) =>
            {
                string? near = entries.Select(x => x.Path).FirstOrDefault(p => !string.IsNullOrEmpty(p));
                string? path = PickGameExe(dlg, $"选择运行“{gameName}”时实际运行的 exe", near);
                if (path == null) return;
                string process = HdrEngine.ProcessNameOf(path);
                if (entries.Any(x => x.Process.Equals(process, StringComparison.OrdinalIgnoreCase) &&
                                     string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase)))
                {
                    MessageBox.Show(dlg, $"{process}.exe 已在列表中。", dlg.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                string? other = _engine.GameUsingProcess(process, gameId);
                if (other != null && MessageBox.Show(dlg,
                        $"{process}.exe 也在为“{other}”监视。这样两个游戏都会在它运行时使用 HDR。\n\n仍要添加吗？",
                        dlg.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                draft.Removed.RemoveAll(p => p.Equals(process, StringComparison.OrdinalIgnoreCase));
                draft.Added.RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));
                draft.Added.Add(path);
                ShowEntries(process);
            };
            remove.Click += (_, _) =>
            {
                if (list.SelectedIndex < 0 || list.SelectedIndex >= entries.Count) return;
                if (entries.Count <= 1)
                {
                    MessageBox.Show(dlg, "每个游戏至少需要一个程序。若要停止此游戏的 HDR，请在“游戏”标签页中使用“禁用 HDR”。",
                                    dlg.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                string process = entries[list.SelectedIndex].Process;
                draft.Added.RemoveAll(p => HdrEngine.ProcessNameOf(p).Equals(process, StringComparison.OrdinalIgnoreCase));
                // Also found by the scan or learned: removed for good (until Reset)
                if ((_engine.GetGameExes(gameId, draft) ?? new List<GameExe>()).Any(x => x.Process.Equals(process, StringComparison.OrdinalIgnoreCase)) &&
                    !draft.Removed.Contains(process, StringComparer.OrdinalIgnoreCase))
                    draft.Removed.Add(process);
                ShowEntries();
            };
            reset.Click += (_, _) =>
            {
                draft = new GameExeOverride();
                ShowEntries();
            };
            dlg.Controls.Add(table);
            dlg.AutoScaleDimensions = new SizeF(96F, 96F);
            dlg.AutoScaleMode = AutoScaleMode.Dpi;
            dlg.ClientSize = new Size(780, 520);
            dlg.ResumeLayout(false);
            WindowMemory.Remember(dlg, _engine, WindowMemory.GamePrograms, new Size(600, 420));
            ShowEntries();

            if (dlg.ShowDialog(owner) != DialogResult.OK) return false;
            if (System.Text.Json.JsonSerializer.Serialize(draft) == storedJson) return false;
            _engine.SetGameExeOverride(gameId, draft);
            return true;
        }

        // ---- Launch with HDR ----
        private static string LauncherExe => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "SmartHdrManager.exe");

        private static void CopySteamLaunchOption(IWin32Window owner)
        {
            string option = $"\"{LauncherExe}\" --launch %command%";
            try
            {
                Clipboard.SetText(option);
                MessageBox.Show(owner,
                    "Copied:\n\n" + option + "\n\n在 Steam 中：右键点击游戏 › 属性 › 常规 › 启动选项，然后粘贴到那里。\n\n" +
                    "请将 Smart HDR Manager 保留在此文件夹 —— 移动位置后需要重新复制启动选项。",
                    "以 HDR 启动", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, $"无法复制到剪贴板（{ex.Message}）。\n\n{option}", "以 HDR 启动", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static void CreateHdrShortcut(IWin32Window owner, GameItem item)
        {
            if (string.IsNullOrEmpty(item.ExePath) || !File.Exists(item.ExePath))
            {
                MessageBox.Show(owner, "不知道该游戏的 exe 文件。请先启动一次游戏，或用“添加程序”添加。",
                    "以 HDR 启动", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            CreateLaunchShortcut(owner, item.Name, item.ExePath);
        }

        /// <summary>
        /// Desktop shortcut "&lt;name&gt; (HDR)" that runs SmartHdrManager.exe --launch "&lt;exe&gt;": HDR on first, then the program.
        /// Files dropped onto the shortcut are passed on to the program (e.g. a video onto a player shortcut).
        /// </summary>
        private static void CreateLaunchShortcut(IWin32Window owner, string displayName, string exePath, bool videoPlayer = false)
        {
            string name = string.Concat(displayName.Split(Path.GetInvalidFileNameChars())).Trim();
            if (name.Length == 0) name = Path.GetFileNameWithoutExtension(exePath);
            string link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"{name} (HDR).lnk");
            try
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell 不可用");
                dynamic shell = Activator.CreateInstance(shellType)!;
                dynamic shortcut = shell.CreateShortcut(link);
                shortcut.TargetPath = LauncherExe;
                shortcut.Arguments = $"{(videoPlayer ? "--launch-video" : "--launch")} \"{exePath}\"";
                shortcut.WorkingDirectory = Path.GetDirectoryName(exePath) ?? string.Empty;
                shortcut.IconLocation = exePath + ",0";
                shortcut.Description = $"以 HDR 启动 {displayName}（Smart HDR Manager）";
                shortcut.Save();
                MessageBox.Show(owner, $"已在桌面创建快捷方式：\n{Path.GetFileName(link)}", "以 HDR 启动", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, $"无法创建快捷方式（{ex.Message}）。", "以 HDR 启动", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // ------------------------------------------------------------------
        // Apps tab (2.6): every program that is not a game but that the app reacts to, one mode per program.
        // Video players (also: start them with HDR already on, for NVIDIA RTX Video HDR), web browsers, creative apps
        // that need SDR, recording / streaming apps. Programs that are not listed are never touched.
        // ------------------------------------------------------------------
        private Control BuildAppsPage()
        {
            var page = new SmoothScrollTable { ColumnCount = 1, Margin = new Padding(0), AutoScroll = true, Padding = new Padding(0, 0, SystemInformation.VerticalScrollBarWidth, 0) };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Theme.UseDarkScrollbars(page);
            _appsPage = page;
            FillAppsPage();
            return page;
        }

        // Apps › Creative apps › Stay in SDR after you switch away: seconds, -1 = until the app closes
        private static readonly int[] CreativeHoldStops = { 3, 10, 30, 60, 120, 300, -1 };

        private void FillAppsPage()
        {
            var page = _appsPage;
            if (page == null || page.IsDisposed) return;

            // No drawing while the rows are rebuilt: otherwise the half-built page flashes for a moment
            bool redrawOff = page.IsHandleCreated;
            if (redrawOff) SendMessage(page.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
            page.SuspendLayout();
            foreach (Control c in page.Controls.Cast<Control>().ToList())
            {
                ForgetToolTips(c);   // the shared ToolTip would otherwise keep the old buttons alive
                c.Dispose();
            }
            page.Controls.Clear();
            page.RowStyles.Clear();

            // Row heights in the window's current scale: before WinForms has DPI-scaled the window (first build in
            // the constructor) the plain values are used and scaled with everything else; on later rebuilds the
            // window is already scaled, so the rows have to be too. The tab bar (designed 40 px high) tells which.
            float scale = _tabs.Height / 40f;
            int S(int v) => (int)Math.Round(v * scale);
            void Add(Control c, int height)
            {
                page.RowStyles.Add(new RowStyle(SizeType.Absolute, S(height)));
                page.Controls.Add(c, 0, page.RowStyles.Count - 1);
            }
            RoundedPanel Note(string text)
            {
                var card = new RoundedPanel { Radius = 10, BackColor = Theme.Surface, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8), Padding = new Padding(16, 12, 16, 12) };
                card.Controls.Add(new Label { Dock = DockStyle.Fill, Font = Theme.Small, ForeColor = Theme.Muted, UseMnemonic = false, Text = text });
                return card;
            }
            // A row's control with a "Remove" button in front of it (programs added by hand)
            Control WithRemove(Control main, string process)
            {
                var panel = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0), BackColor = Color.Transparent };
                var remove = new ModernButton { Glyph = Theme.GlyphCancel, Text = "移除", AutoSize = true, Margin = new Padding(0, 0, 10, 0) };
                _toolTip.SetToolTip(remove, "从此列表中移除此程序");
                remove.Click += (_, _) =>
                {
                    _engine.RemoveApp(process);
                    BeginInvoke(new Action(FillAppsPage));   // not while this button's click is still running
                };
                remove.Size = remove.GetPreferredSize(Size.Empty);
                main.Margin = new Padding(main.Margin.Left, Math.Max(0, (remove.Height - main.Height) / 2), 0, 0);
                panel.Controls.Add(remove);
                panel.Controls.Add(main);
                panel.Size = panel.PreferredSize;
                return panel;
            }
            FlowLayoutPanel Actions(params Control[] buttons)
            {
                var row = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
                foreach (var b in buttons) { b.Margin = new Padding(0, 0, 8, 0); row.Controls.Add(b); }
                return row;
            }

            // Installed programs: new ones join the list with their suggested mode (a listed program keeps its mode)
            List<PlayerInfo> players;
            List<FoundApp> found;
            try { players = VideoPlayers.Find(_engine.Read(c => c.HdrPlayerPaths.ToList())); }
            catch { players = new List<PlayerInfo>(); }
            try { found = AppCatalog.Find(); }
            catch { found = new List<FoundApp>(); }
            _engine.AddFoundApps(players.Where(p => !p.Custom).Select(p => (AppCatalog.ProcessOf(p.ExePath), AppCategories.Player, AppModes.Auto))
                .Concat(found.Select(f => (f.Process, f.Category, f.DefaultMode))));
            var rules = _engine.GetAppRules();
            string ModeOf(string process, string category) =>
                rules.TryGetValue(process, out var r) && r.Category == category ? r.Mode : AppModes.Normalize(category, null);

            // Rows of one group: installed catalogue programs + programs added by hand
            List<(string Process, string Name, string Path, bool Added)> GroupRows(string category)
            {
                var list = found.Where(f => f.Category == category)
                                .Select(f => (f.Process, f.Name, f.ExePath, rules.TryGetValue(f.Process, out var r) && r.AddedByUser))
                                .ToList();
                // Added by hand – also a known program picked with "Add app" that was not found automatically (e.g. an
                // unusual install folder): it has an exe path then, and must show up too
                foreach (var kv in rules.Where(x => x.Value.Category == category && (x.Value.AddedByUser || !string.IsNullOrEmpty(x.Value.ExePath))))
                {
                    if (list.Any(x => x.Process.Equals(kv.Key, StringComparison.OrdinalIgnoreCase))) continue;
                    list.Add((kv.Key, AppCatalog.NameFor(kv.Key, kv.Value.ExePath), kv.Value.ExePath ?? $"{kv.Key}.exe", true));
                }
                return list.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }

            // ---- Video players ----
            Add(SectionHeader("视频播放器"), 34);
            Add(SectionDescription("自动：同 设置 › 视频  ·  仅 HDR：只处理 HDR 视频  ·  关：不做处理（如 madVR）。"), 30);
            if (players.Count == 0)
                Add(Note("未找到视频播放器。请使用下方的“添加播放器”选择它的 .exe 文件。"), 60);

            foreach (var player in players)
            {
                var p = player;
                string process = AppCatalog.ProcessOf(p.ExePath);
                var buttons = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0), BackColor = Color.Transparent };
                bool isApp = VideoPlayers.IsRegisteredAsApp(p.ExePath);
                bool inMenu = VideoPlayers.IsInContextMenu(p.ExePath);

                var mode = ModeButton(process, AppCategories.Player, ModeOf(process, AppCategories.Player), p.Name, removable: false);

                var setDefault = new ModernButton { Text = "默认应用…", AutoSize = true, Primary = true, Margin = new Padding(0, 0, 8, 0) };
                _toolTip.SetToolTip(setDefault, $"将“{VideoPlayers.AppName(p)}”设为视频默认应用：双击任意视频即以 HDR 播放");
                setDefault.Click += (_, _) => OnSetDefaultPlayer(p);

                var more = new ModernButton { Text = "更多 ▾", AutoSize = true, Margin = new Padding(0) };
                more.Click += (_, _) =>
                {
                    var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), BackColor = Theme.Surface, ForeColor = Theme.Text, ShowImageMargin = false };
                    menu.Items.Add("创建桌面快捷方式", null, (_, _) => CreateLaunchShortcut(this, p.Name, p.ExePath, videoPlayer: true));
                    menu.Items.Add(inMenu ? "移除右键菜单项" : "添加右键菜单项（“以 HDR 播放”）", null, (_, _) => ToggleContextMenu(p));
                    if (isApp)
                        menu.Items.Add($"从“打开方式”中移除“{VideoPlayers.AppName(p)}”", null, (_, _) => OnUnregisterPlayer(p));
                    if (p.Custom)
                    {
                        menu.Items.Add(new ToolStripSeparator());
                        menu.Items.Add("从此列表中移除播放器", null, (_, _) => RemovePlayer(p));
                    }
                    menu.Closed += (_, _) => BeginInvoke(new Action(menu.Dispose));
                    menu.Show(more, new Point(0, more.Height));
                };
                buttons.Controls.Add(mode);
                buttons.Controls.Add(setDefault);
                buttons.Controls.Add(more);
                buttons.Size = buttons.PreferredSize;

                var status = new List<string> { p.Custom ? "由你添加" : "自动找到" };
                if (isApp) status.Add("打开方式 ✓");
                if (inMenu) status.Add("右键菜单 ✓");
                Add(SettingRow(p.Name, $"{string.Join("  ·  ", status)}  ·  {p.ExePath}", buttons), 68);
            }

            // Player names typed into config.json by hand (no exe known): mode and "remove" only
            var shownPlayers = new HashSet<string>(players.Select(x => AppCatalog.ProcessOf(x.ExePath)), StringComparer.OrdinalIgnoreCase);
            foreach (var kv in rules.Where(x => x.Value.Category == AppCategories.Player && x.Value.AddedByUser && !shownPlayers.Contains(x.Key))
                                    .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
            {
                string name = AppCatalog.NameFor(kv.Key, kv.Value.ExePath);
                var mode = ModeButton(kv.Key, AppCategories.Player, kv.Value.Mode, name, removable: false);
                mode.Margin = new Padding(0);
                Add(SettingRow(name, $"由你添加  ·  {kv.Value.ExePath ?? kv.Key + ".exe"}", WithRemove(mode, kv.Key)), 68);
            }

            var addPlayer = new ModernButton { Glyph = Theme.GlyphAdd, Text = "添加播放器", AutoSize = true };
            addPlayer.Click += (_, _) => OnAddPlayer();
            Add(Actions(addPlayer), 52);
            Add(Note("默认应用…：双击任意视频即以已开启的 HDR 播放 —— 最适合 RTX Video HDR。" +
                     "更多：桌面快捷方式、右键菜单项、移除。播放器设置：见 README。"), 76);

            // ---- Web browsers ----
            Add(SectionHeader("网页浏览器"), 46);
            Add(SectionDescription("YouTube HDR 与浏览器视频 —— 需要浏览器脚本。"), 30);
            var browsers = GroupRows(AppCategories.Browser);
            if (browsers.Count == 0) Add(Note("未找到浏览器。"), 60);
            foreach (var (process, name, path, added) in browsers)
            {
                var mode = ModeButton(process, AppCategories.Browser, ModeOf(process, AppCategories.Browser), name, removable: false);
                mode.Margin = new Padding(0);
                Add(SettingRow(name, $"{(added ? "你添加的" : "自动找到")}  ·  {path}", added ? WithRemove(mode, process) : mode), 68);
            }
            var addBrowser = new ModernButton { Glyph = Theme.GlyphAdd, Text = "添加浏览器", AutoSize = true };
            addBrowser.Click += (_, _) => OnAddApp(AppCategories.Browser, "选择网页浏览器（.exe）");
            Add(Actions(addBrowser), 52);

            // ---- Creative apps ----
            Add(SectionHeader("创作类应用"), 46);
            Add(SectionDescription("开：该应用在前台时使用 SDR，以获得准确的色彩。之后会恢复你的 HDR。"), 30);
            var creative = GroupRows(AppCategories.Creative);
            if (creative.Count == 0) Add(Note("未找到照片或视频编辑软件。可在下方添加。"), 60);
            foreach (var (process, name, path, added) in creative)
            {
                string proc = process, display = name;
                var sw = new ToggleSwitch { Size = new Size(S(44), S(22)), BackColor = Theme.Surface, Checked = ModeOf(proc, AppCategories.Creative) == AppModes.Sdr };
                sw.CheckedChanged += (_, _) => _engine.SetAppMode(proc, sw.Checked ? AppModes.Sdr : AppModes.Off, display);
                _toolTip.SetToolTip(sw, "开：此应用在前台时使用 SDR");
                sw.Margin = new Padding(0);
                Add(SettingRow(name, $"{(added ? "你添加的" : "自动找到")}  ·  {path}", added ? WithRemove(sw, proc) : sw), 68);
            }
            var addCreative = new ModernButton { Glyph = Theme.GlyphAdd, Text = "添加应用", AutoSize = true };
            addCreative.Click += (_, _) => OnAddApp(AppCategories.Creative, "选择需要 SDR 的应用（.exe）");
            Add(Actions(addCreative), 52);

            // How long SDR stays after a creative app leaves the front (index into CreativeHoldStops; last = until it closes)
            int holdSeconds = _engine.Read(c => c.CreativeSdrHoldSeconds);
            int holdIndex = holdSeconds < 0 ? CreativeHoldStops.Length - 1
                : Math.Max(0, Array.FindLastIndex(CreativeHoldStops, v => v >= 0 && v <= holdSeconds));
            var hold = new Stepper
            {
                Minimum = 0, Maximum = CreativeHoldStops.Length - 1, Step = 1, Size = new Size(S(196), S(34)), BackColor = Theme.Surface,
                Format = i => CreativeHoldStops[i] < 0 ? "直到关闭" : CreativeHoldStops[i] < 60 ? $"{CreativeHoldStops[i]} s" : $"{CreativeHoldStops[i] / 60} 分钟",
                Margin = new Padding(0)
            };
            hold.Value = holdIndex;
            hold.ValueChanged += (_, _) =>
            {
                int seconds = CreativeHoldStops[hold.Value];
                _engine.Update(c => c.CreativeSdrHoldSeconds = seconds);
                _engine.Log("CONFIG", seconds < 0
                    ? "创作类应用：切到后台后，SDR 会保持到该应用关闭。"
                    : $"创作类应用：应用切到后台后，SDR 继续保持 {seconds} 秒。");
            };
            _toolTip.SetToolTip(hold, "从创作类应用切走后 SDR 保持多久 —— alt-tab 时不会黑屏。\n" +
                                      "切换到 HDR 游戏或视频时仍会立即启用 HDR。");
            Add(SettingRow("切走后保持 SDR", "alt-tab 时不会黑屏。HDR 游戏与视频仍会立即切换。", hold), 68);

            // ---- Recording & streaming ----
            Add(SectionHeader("录制与串流"), 46);
            Add(SectionDescription("开：它运行时关闭 HDR，录制不会过曝。之后会恢复你的 HDR。"), 30);
            var recording = GroupRows(AppCategories.Recording);
            if (recording.Count == 0) Add(Note("未找到录制软件（OBS Studio、Streamlabs）。可在下方添加。"), 60);
            foreach (var (process, name, path, added) in recording)
            {
                string proc = process, display = name;
                var sw = new ToggleSwitch { Size = new Size(S(44), S(22)), BackColor = Theme.Surface, Checked = ModeOf(proc, AppCategories.Recording) == AppModes.NoHdr };
                sw.CheckedChanged += (_, _) => _engine.SetAppMode(proc, sw.Checked ? AppModes.NoHdr : AppModes.Off, display);
                _toolTip.SetToolTip(sw, "开：此应用运行时无 HDR（游戏也一样）");
                sw.Margin = new Padding(0);
                Add(SettingRow(name, $"{(added ? "你添加的" : "自动找到")}  ·  {path}", added ? WithRemove(sw, proc) : sw), 68);
            }
            var addRecording = new ModernButton { Glyph = Theme.GlyphAdd, Text = "添加应用", AutoSize = true };
            addRecording.Click += (_, _) => OnAddApp(AppCategories.Recording, "选择录制或串流软件（.exe）");
            Add(Actions(addRecording), 52);

            Add(Note("未在此处或“游戏”中列出的程序一律不受影响。“关”也是同样效果。"), 60);

            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // filler
            page.ResumeLayout(true);
            if (redrawOff)
            {
                SendMessage(page.Handle, WM_SETREDRAW, new IntPtr(1), IntPtr.Zero);
                page.Invalidate(true);
            }
        }

        private static (string Mode, string Short, string Long)[] ModeOptions(string category) => category switch
        {
            AppCategories.Recording => new[]
            {
                (AppModes.NoHdr, "无 HDR", "无 HDR —— 游戏与视频保持 SDR，之后会恢复你的 HDR"),
                (AppModes.Off, "关", "关 —— 运行它不产生任何变化")
            },
            AppCategories.Browser => new[]
            {
                (AppModes.Auto, "自动", "自动 —— YouTube 的 HDR 视频，其他视频按 设置 › 视频 的设置"),
                (AppModes.HdrOnly, "仅 HDR", "仅 HDR —— 只有真正的 HDR 视频才开启 HDR"),
                (AppModes.Off, "关", "关 —— 此浏览器永不开启 HDR")
            },
            _ => new[]
            {
                (AppModes.Auto, "自动", "自动 —— HDR 视频，SDR 视频按 设置 › 视频 的设置"),
                (AppModes.HdrOnly, "仅 HDR", "仅 HDR —— 只有 HDR 视频才开启 HDR"),
                (AppModes.Off, "关", "关 —— 不干预 HDR（由播放器自行切换，如 madVR）")
            }
        };

        /// <summary>Grey first line of a mode menu: what the choices are about.</summary>
        private static string ModeMenuTitle(string category, string name) => category switch
        {
            AppCategories.Recording => $"{name} 运行时：",
            AppCategories.Browser => $"{name} 中的视频：",
            _ => $"{name} 中的视频："
        };

        private static string ShortMode(string category, string mode)
        {
            foreach (var (m, shortText, _) in ModeOptions(category))
                if (m == mode) return shortText;
            return mode;
        }

        /// <summary>A button showing the program's mode ("Auto ▾"); a click opens the choices.</summary>
        private ModernButton ModeButton(string process, string category, string mode, string displayName, bool removable)
        {
            string current = mode;
            // Same width for every choice (no jumping); a preferred size, so the row's layout reserves the room for it
            string widest = ModeOptions(category).Select(o => o.Short + "  ▾").OrderByDescending(t => t.Length).First();
            var button = new ModernButton { Margin = new Padding(0, 0, 8, 0), SizingText = widest, Text = ShortMode(category, current) + "  ▾" };
            button.AutoSize = true;
            button.Size = button.GetPreferredSize(Size.Empty);
            _toolTip.SetToolTip(button, "此程序的处理方式 —— 点击更改");
            button.Click += (_, _) =>
            {
                var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), BackColor = Theme.Surface, ForeColor = Theme.Text, ShowImageMargin = false, ShowCheckMargin = true };
                menu.Items.Add(new ToolStripMenuItem(ModeMenuTitle(category, displayName)) { Enabled = false });
                menu.Items.Add(new ToolStripSeparator());
                foreach (var (m, _, longText) in ModeOptions(category))
                {
                    string chosen = m;
                    var item = new ToolStripMenuItem(longText) { Checked = chosen == current };
                    item.Click += (_, _) =>
                    {
                        if (chosen == current) return;
                        current = chosen;
                        _engine.SetAppMode(process, chosen, displayName);
                        if (!button.IsDisposed) button.Text = ShortMode(category, chosen) + "  ▾";
                    };
                    menu.Items.Add(item);
                }
                if (removable)
                {
                    menu.Items.Add(new ToolStripSeparator());
                    menu.Items.Add("从此列表中移除", null, (_, _) =>
                    {
                        _engine.RemoveApp(process);
                        BeginInvoke(new Action(FillAppsPage));
                    });
                }
                menu.Closed += (_, _) => BeginInvoke(new Action(menu.Dispose));
                menu.Show(button, new Point(0, button.Height));
            };
            return button;
        }

        private void OnAddApp(string category, string title)
        {
            using var dlg = new OpenFileDialog
            {
                Title = title,
                Filter = "程序 (*.exe)|*.exe",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            if (!_engine.AddApp(dlg.FileName, category))
            {
                MessageBox.Show(this, "无法添加此程序。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            FillAppsPage();
        }

        private const int WM_SETREDRAW = 0x000B;
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private void ForgetToolTips(Control control)
        {
            _toolTip.SetToolTip(control, null);
            foreach (Control child in control.Controls) ForgetToolTips(child);
        }

        private void OnSetDefaultPlayer(PlayerInfo player)
        {
            if (!VideoPlayers.IsRegisteredAsApp(player.ExePath))
            {
                if (!VideoPlayers.RegisterAsApp(player, LauncherExe, out string error))
                {
                    MessageBox.Show(this, $"无法注册“{VideoPlayers.AppName(player)}”（{error}）。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                _engine.Log("VIDEO", $"“{VideoPlayers.AppName(player)}”已注册为视频文件的应用。");
            }

            MessageBox.Show(this,
                $"“{VideoPlayers.AppName(player)}”现在可作为视频应用使用。\n\n" +
                "接下来 Windows 会打开 设置 › 默认应用。点击顶部的“设置默认值”即可用它打开所有视频类型" +
                "（或在下方单独选择文件类型）。\n\n" +
                "Windows 不允许程序自行更改，所以这一步需要你手动完成。" +
                "或者：右键视频 › 打开方式 › 选择其他应用 › 选中它 › 始终。",
                "视频默认应用", MessageBoxButtons.OK, MessageBoxIcon.Information);
            VideoPlayers.OpenDefaultAppsSettings(player.ExePath);
            FillAppsPage();   // shows "Open with ✓"
        }

        private void OnUnregisterPlayer(PlayerInfo player)
        {
            VideoPlayers.UnregisterApp(player.ExePath);
            _engine.Log("VIDEO", $"已从“打开方式”中移除“{VideoPlayers.AppName(player)}”。");
            FillAppsPage();
        }

        private void ToggleContextMenu(PlayerInfo player)
        {
            if (VideoPlayers.IsInContextMenu(player.ExePath))
            {
                VideoPlayers.RemoveFromContextMenu(player.ExePath);
                _engine.Log("VIDEO", $"已移除右键菜单项“以 HDR 播放（{player.Name}）”。");
            }
            else if (VideoPlayers.AddToContextMenu(player, LauncherExe, out string error))
            {
                _engine.Log("VIDEO", $"已为视频文件添加右键菜单项“以 HDR 播放（{player.Name}）”。");
            }
            else
            {
                MessageBox.Show(this, $"无法添加右键菜单项（{error}）。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            FillAppsPage();
        }

        private void OnAddPlayer()
        {
            using var dlg = new OpenFileDialog
            {
                Title = "选择视频播放器（.exe）",
                Filter = "程序 (*.exe)|*.exe",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            string file = dlg.FileName;
            _engine.Update(c =>
            {
                if (!c.HdrPlayerPaths.Contains(file, StringComparer.OrdinalIgnoreCase)) c.HdrPlayerPaths.Add(file);
            });
            _engine.AddApp(file, AppCategories.Player);   // also watched for videos (Auto)
            FillAppsPage();
        }

        private void RemovePlayer(PlayerInfo player)
        {
            VideoPlayers.RemoveFromContextMenu(player.ExePath);
            VideoPlayers.UnregisterApp(player.ExePath);
            _engine.Update(c => c.HdrPlayerPaths.RemoveAll(x => string.Equals(x, player.ExePath, StringComparison.OrdinalIgnoreCase)));
            _engine.RemoveApp(AppCatalog.ProcessOf(player.ExePath));   // only if it was added by hand
            FillAppsPage();
        }

        // ---- monitors ----
        private void OnMonitorToggled(ToggleSwitch changed)
        {
            if (_loadingSettings) return;

            var selected = _monitorSwitches.Where(m => m.Switch.Checked && m.Monitor.HdrSupported).Select(m => m.Monitor.DevicePath).ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show(this, "至少需要保留一台支持 HDR 的显示器。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                _loadingSettings = true;
                changed.Checked = true;
                _loadingSettings = false;
                return;
            }

            var connected = new HashSet<string>(_monitorSwitches.Select(m => m.Monitor.DevicePath), StringComparer.OrdinalIgnoreCase);
            _engine.Update(c =>
            {
                // keep selections of monitors that are not connected right now
                var keepDisconnected = (c.SelectedMonitors ?? new List<string>()).Where(p => !connected.Contains(p));
                c.SelectedMonitors = keepDisconnected.Concat(selected).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            });
        }

        private (string Name, string? Path)? PickRunningProcess()
        {
            var rows = new List<(string Name, string Title, string? Path)>();
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(p.MainWindowTitle))
                    {
                        string? path = ProcessPaths.TryGetExePath(p.Id);   // limited access only, never reads process memory
                        rows.Add((p.ProcessName.ToLowerInvariant(), p.MainWindowTitle, path));
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
            rows = rows.GroupBy(r => r.Name).Select(g => g.First()).OrderBy(r => r.Name).ToList();

            using var dlg = new Form
            {
                Text = "添加运行中的程序", StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.Sizable, SizeGripStyle = SizeGripStyle.Hide, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false,
                Padding = new Padding(12)
            };
            dlg.SuspendLayout();
            var list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
            foreach (var r in rows)
            {
                string t = r.Title.Length > 60 ? r.Title[..57] + "..." : r.Title;
                list.Items.Add($"{r.Name}   —   {t}");
            }
            var ok = new Button { Text = "添加", DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, AutoSize = true };
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0) };
            bottom.Controls.Add(cancel);
            bottom.Controls.Add(ok);
            list.DoubleClick += (_, _) => { if (list.SelectedIndex >= 0) dlg.DialogResult = DialogResult.OK; };
            dlg.Controls.Add(list);
            dlg.Controls.Add(bottom);
            dlg.AutoScaleDimensions = new SizeF(96F, 96F);
            dlg.AutoScaleMode = AutoScaleMode.Dpi;
            dlg.ClientSize = new Size(560, 420);
            dlg.ResumeLayout(false);
            dlg.AcceptButton = ok;
            dlg.CancelButton = cancel;
            dlg.Icon = _windowIcon;
            Theme.ApplyForm(dlg);
            WindowMemory.Remember(dlg, _engine, WindowMemory.AddRunning, new Size(420, 300));

            if (dlg.ShowDialog(this) != DialogResult.OK || list.SelectedIndex < 0) return null;
            return (rows[list.SelectedIndex].Name, rows[list.SelectedIndex].Path);
        }

        // ------------------------------------------------------------------
        // Settings page
        // ------------------------------------------------------------------
        private void LoadSettings()
        {
            _loadingSettings = true;
            try
            {
                _swAutostart.Checked = TrayAndStartupManager.IsAutostartEnabled();
                _scanInterval.Value = _engine.Read(c => c.DriveScanIntervalDays);
                UpdateScanDescription();
                _swShowOthers.Checked = _engine.Read(c => c.ShowOtherPrograms);
                _swRenoDx.Checked = _engine.Read(c => c.AutoHdrForRenoDx);
                _minimumHdr.Value = _engine.Read(c => c.MinimumHdrSeconds);
                _hotkeyChoice.SelectedIndex = Math.Max(0, Array.IndexOf(HotkeyModes, _engine.Read(c => HotkeySettings.Normalize(c.HotkeyModifier))));

                // Monitors: explicit selection if set, otherwise "primary only" / "all HDR monitors"
                var selection = _engine.Read(c => (c.SelectedMonitors ?? new List<string>()).ToList());
                bool onlyPrimary = _engine.Read(c => c.OnlyPrimaryMonitor);
                foreach (var (monitor, sw) in _monitorSwitches)
                {
                    sw.Checked = monitor.HdrSupported && (selection.Count > 0
                        ? selection.Contains(monitor.DevicePath, StringComparer.OrdinalIgnoreCase)
                        : !onlyPrimary || monitor.IsPrimary);
                }
                _swBrowserWindowed.Checked = _engine.Read(c => c.EnableHdrForBrowserInWindowedMode);
                _swKeepBrowserHdr.Checked = _engine.Read(c => c.KeepBrowserHdrWhenNotFocused);
                _swColorProfile.Checked = _engine.Read(c => c.ReloadColorProfileAfterSdr);
                _swRefreshApps.Checked = _engine.Read(c => c.RefreshAppsAfterSdr);
                _fallback.Value = _engine.Read(c => c.SdrFallbackDelaySeconds);
                _swKeepDesktopSdr.Checked = _engine.Read(c => c.KeepDesktopSdr);
                _swAlwaysHdr.Checked = HdrEngine.AlwaysHdrSupported && _engine.Read(c => c.AlwaysHdrMode);
                _swAlwaysKeepHdr.Checked = _engine.Read(c => c.AlwaysHdrKeepHdrOnExit);
                _shadowLift.Value = _engine.Read(c => c.AlwaysHdrShadowLift);
                UpdateAlwaysHdrSettings(_swAlwaysHdr.Checked);
                _swAutoUpdate.Checked = _engine.Read(c => c.CheckForUpdatesAutomatically);

                _swVideoAuto.Checked = _engine.Read(c => c.VideoHdrAutomation);
                _videoMode.SelectedIndex = Math.Max(0, Array.IndexOf(VideoModes, _engine.Read(c => VideoHdrModes.Normalize(c.VideoHdrMode))));
                _videoTrigger.SelectedIndex = Math.Max(0, Array.IndexOf(VideoTriggerModes, _engine.Read(c => VideoTriggers.Normalize(c.VideoHdrTrigger))));
                _swVideoBrowsers.Checked = _engine.Read(c => c.VideoHdrInBrowsers);
                _swVideoPlayers.Checked = _engine.Read(c => c.VideoHdrInPlayers);
                _videoRevert.Value = _engine.Read(c => c.VideoHdrRevertSeconds);
                _swVideoBattery.Checked = _engine.Read(c => c.VideoHdrDisableOnBattery);
                UpdateVideoDependents();
                _lastScriptSeen = null;
                UpdateScriptStatus();
                UpdateNeverHdrDescription();
            }
            finally { _loadingSettings = false; }
        }

        /// <summary>
        /// The video detail rows are only shown while video switching is on. With video automation for browsers on,
        /// the two older YouTube switches no longer apply – their description says why instead of just greying out.
        /// </summary>
        private void UpdateVideoDependents()
        {
            SetVideoDetailsVisible(_swVideoAuto.Checked);

            bool videoHandlesBrowsers = _swVideoAuto.Checked && _swVideoBrowsers.Checked;
            _swBrowserWindowed.Enabled = !videoHandlesBrowsers;
            _swKeepBrowserHdr.Enabled = !videoHandlesBrowsers;
            const string handled = "由下方的“视频 HDR”决定。";
            if (_browserWindowedDesc != null)
                _browserWindowedDesc.Text = videoHandlesBrowsers ? handled : "不只在视频全屏时。";
            if (_keepBrowserDesc != null)
                _keepBrowserDesc.Text = videoHandlesBrowsers ? handled : "HDR 视频播放期间，即使你在使用其他窗口。";
        }

        /// <summary>"Looks for newly installed games · last scan: 3 days ago".</summary>
        private void UpdateScanDescription()
        {
            if (_scanIntervalDesc == null) return;
            DateTime? last = _engine.Read(c => c.LastDriveScanUtc);
            string when = last == null ? "尚未扫描"
                : (DateTime.UtcNow - last.Value).TotalDays >= 2 ? $"上次扫描：{(int)(DateTime.UtcNow - last.Value).TotalDays} 天前"
                : (DateTime.UtcNow - last.Value).TotalHours >= 20 ? "上次扫描：昨天"
                : "上次扫描：今天";
            _scanIntervalDesc.Text = _scanInterval.Value < 0
                ? $"关 —— 请使用“游戏”标签页中的“扫描游戏”  ·  {when}"
                : $"扫描磁盘查找新游戏  ·  {when}";
        }

        // ---- Check for updates (Settings › Updates) ----
        private bool _checkingUpdates;

        private async Task OnCheckForUpdatesAsync()
        {
            if (_checkingUpdates) return;
            _checkingUpdates = true;
            var button = _checkUpdatesButton;
            if (button != null)
            {
                button.Enabled = false;
                button.Text = "检查中…";
            }
            try
            {
                var info = await Updater.CheckAsync(System.Threading.CancellationToken.None);
                _engine.Update(c => c.LastUpdateCheckUtc = DateTime.UtcNow);
                if (IsDisposed) return;
                if (!info.IsNewer)
                {
                    _engine.Log("UPDATE", $"版本 {Updater.CurrentVersionText} 已是最新版本。");
                    if (_updateDesc != null) _updateDesc.Text = $"已是最新 ✓  （{DateTime.Now:HH:mm} 检查）";
                    return;
                }

                _engine.Log("UPDATE", $"版本 {info.VersionText} 可用。");
                if (_updateDesc != null) _updateDesc.Text = $"版本 {info.VersionText} 可用。";
                bool restart;
                using (var dlg = new UpdateDialog(info, _engine, _windowIcon))
                {
                    dlg.ShowDialog(this);
                    restart = dlg.RestartRequested;
                }
                // The new version has been started and waits for this one: exit after this click has been handled
                if (restart && !IsDisposed) BeginInvoke(new Action(_exitApp));
            }
            catch (Exception ex)
            {
                _engine.Log("UPDATE", $"更新检查失败：{ex.Message}");
                if (!IsDisposed)
                {
                    if (_updateDesc != null) _updateDesc.Text = "无法检查更新 —— 详见“日志”标签页。";
                    MessageBox.Show(this, $"无法检查更新：\n{ex.Message}", "检查更新", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally
            {
                _checkingUpdates = false;
                if (button != null && !button.IsDisposed)
                {
                    button.Enabled = true;
                    button.Text = "检查更新";
                }
            }
        }

        private void OpenInNotepad(string path)
        {
            try
            {
                if (!File.Exists(path)) { MessageBox.Show(this, "文件尚不存在：\n" + path, Text); return; }
                Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
