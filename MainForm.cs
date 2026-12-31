using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FxSoundDevicePresetSwitcher
{
    public class MainForm : Form
    {
        private readonly PresetMonitorService _monitor;
        private readonly string _exePath;
        private readonly uint _showWindowMsg;
        private readonly float _dpiScale;
        private bool _allowExit;
        private bool _startMinimized;

        // Colors (matching FxSound dark aesthetic)
        private static readonly Color BgWindow = Color.FromArgb(24, 26, 32);
        private static readonly Color BgPanel = Color.FromArgb(34, 37, 46);
        private static readonly Color BgRow = Color.FromArgb(40, 44, 54);
        private static readonly Color BgRowCurrent = Color.FromArgb(36, 52, 74);
        private static readonly Color BgCombo = Color.FromArgb(48, 53, 66);
        private static readonly Color BorderColor = Color.FromArgb(56, 61, 74);
        private static readonly Color AccentBlue = Color.FromArgb(79, 140, 255);
        private static readonly Color AccentGreen = Color.FromArgb(62, 207, 142);
        private static readonly Color AccentAmber = Color.FromArgb(245, 180, 66);
        private static readonly Color AccentRed = Color.FromArgb(239, 98, 98);
        private static readonly Color TextPrimary = Color.FromArgb(238, 241, 246);
        private static readonly Color TextSecondary = Color.FromArgb(156, 166, 184);
        private static readonly Color TextMuted = Color.FromArgb(115, 124, 142);

        private const string NoBindingOption = "（不绑定）";

        // UI controls
        private Label _lblFxStatusDot;
        private Label _lblFxStatus;
        private Label _lblCurDevice;
        private Label _lblCurPreset;
        private Label _lblPower;
        private Label _lblFxDir;
        private Panel _pnlDeviceList;
        private Button _btnSaveApply;
        private Button _btnRefresh;
        private Button _btnPause;
        private CheckBox _chkAutoStart;
        private TextBox _txtLog;
        private ToolTip _toolTip;

        // Tray controls
        private NotifyIcon _trayIcon;
        private ContextMenuStrip _trayMenu;
        private ToolStripMenuItem _miPause;
        private ToolStripMenuItem _miAutoStart;
        private Icon _appIcon;
        private IntPtr _appIconHandle = IntPtr.Zero;

        private class BorderPanel : Panel
        {
            public Color BorderLineColor { get; set; }

            public BorderPanel()
            {
                BorderLineColor = BorderColor;
                SetStyle(
                    ControlStyles.ResizeRedraw |
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint,
                    true);
                UpdateStyles();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                using (SolidBrush bg = new SolidBrush(BackColor))
                {
                    e.Graphics.FillRectangle(bg, ClientRectangle);
                }
                if (Width > 1 && Height > 1)
                {
                    using (Pen pen = new Pen(BorderLineColor, 1))
                    {
                        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
                    }
                }
            }
        }

        private class DeviceRowControl
        {
            public string DeviceId;
            public string DeviceName;
            public bool Connected;
            public TableLayoutPanel Container;
            public Label Badge;
            public Label NameLabel;
            public ComboBox PresetCombo;
        }

        private readonly List<DeviceRowControl> _rows = new List<DeviceRowControl>();
        private readonly List<string> _logBuffer = new List<string>();
        private const int MaxLogLines = 80;

        private MonitorSnapshot _latestSnapshot;

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public MainForm(PresetMonitorService monitor, string exePath, uint showWindowMsg, bool startMinimized)
        {
            _monitor = monitor;
            _exePath = exePath;
            _showWindowMsg = showWindowMsg;
            _startMinimized = startMinimized;

            using (Graphics g = CreateGraphics())
            {
                _dpiScale = Math.Max(1.0f, g.DpiX / 96.0f);
            }

            InitializeUi();
            InitializeTray();

            _monitor.StateChanged += OnMonitorStateChanged;
            _monitor.LogAdded += OnMonitorLogAdded;

            _latestSnapshot = _monitor.GetSnapshot();
            UpdateStatusLabels(_latestSnapshot);
            RefreshDeviceRows(false);
            SyncAutoStartCheckState();
            SyncPauseUiState(_latestSnapshot.Paused);
        }

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        protected override void SetVisibleCore(bool value)
        {
            if (_startMinimized)
            {
                _startMinimized = false;
                if (!IsHandleCreated) CreateHandle();
                base.SetVisibleCore(false);
                return;
            }
            base.SetVisibleCore(value);
        }

        protected override void WndProc(ref Message m)
        {
            if (_showWindowMsg != 0 && m.Msg == (int)_showWindowMsg)
            {
                ShowFromTray();
                return;
            }
            base.WndProc(ref m);
        }

        private void InitializeUi()
        {
            Text = "FxSound 设备预设联动";
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(S(840), S(650));
            MinimumSize = new Size(S(700), S(540));
            BackColor = BgWindow;
            ForeColor = TextPrimary;
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular);
            DoubleBuffered = true;

            _appIcon = CreateAppIcon();
            Icon = _appIcon;

            _toolTip = new ToolTip();
            _toolTip.AutoPopDelay = 12000;
            _toolTip.InitialDelay = 300;
            _toolTip.ReshowDelay = 200;

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.BackColor = BgWindow;
            root.Padding = new Padding(S(16), S(14), S(16), S(14));
            root.ColumnCount = 1;
            root.RowCount = 5;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));            // 0: Header / status card
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));            // 1: Section title
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));       // 2: Device list
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));            // 3: Action bar
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(150)));    // 4: Activity log
            Controls.Add(root);

            // 1. Status card
            BorderPanel statusCard = new BorderPanel();
            statusCard.AutoSize = true;
            statusCard.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            statusCard.Dock = DockStyle.Top;
            statusCard.BackColor = BgPanel;
            statusCard.Padding = new Padding(S(14), S(10), S(14), S(10));
            statusCard.Margin = new Padding(0, 0, 0, S(12));

            TableLayoutPanel statusGrid = new TableLayoutPanel();
            statusGrid.AutoSize = true;
            statusGrid.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            statusGrid.Dock = DockStyle.Top;
            statusGrid.BackColor = BgPanel;
            statusGrid.ColumnCount = 4;
            statusGrid.RowCount = 3;
            statusGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            statusGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58f));
            statusGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            statusGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));
            statusGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            statusGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            statusGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            FlowLayoutPanel fxStatusFlow = new FlowLayoutPanel();
            fxStatusFlow.FlowDirection = FlowDirection.LeftToRight;
            fxStatusFlow.AutoSize = true;
            fxStatusFlow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            fxStatusFlow.WrapContents = false;
            fxStatusFlow.BackColor = BgPanel;
            fxStatusFlow.Margin = new Padding(0, S(3), S(10), S(4));

            _lblFxStatusDot = new Label();
            _lblFxStatusDot.Text = "●";
            _lblFxStatusDot.ForeColor = TextMuted;
            _lblFxStatusDot.AutoSize = true;
            _lblFxStatusDot.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            _lblFxStatusDot.Margin = new Padding(0, 0, S(6), 0);

            _lblFxStatus = new Label();
            _lblFxStatus.Text = "FxSound：检测中...";
            _lblFxStatus.ForeColor = TextPrimary;
            _lblFxStatus.AutoSize = true;
            _lblFxStatus.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            _lblFxStatus.Margin = new Padding(0, 0, 0, 0);

            fxStatusFlow.Controls.Add(_lblFxStatusDot);
            fxStatusFlow.Controls.Add(_lblFxStatus);
            statusGrid.Controls.Add(fxStatusFlow, 0, 0);
            statusGrid.SetColumnSpan(fxStatusFlow, 2);

            Label lblPowTag = CreateFieldTag("音效状态：");
            _lblPower = CreateFieldValue("未知");
            statusGrid.Controls.Add(lblPowTag, 2, 0);
            statusGrid.Controls.Add(_lblPower, 3, 0);

            Label lblDevTag = CreateFieldTag("当前设备：");
            _lblCurDevice = CreateFieldValue("—");
            statusGrid.Controls.Add(lblDevTag, 0, 1);
            statusGrid.Controls.Add(_lblCurDevice, 1, 1);

            Label lblPresetTag = CreateFieldTag("当前预设：");
            _lblCurPreset = CreateFieldValue("—");
            _lblCurPreset.ForeColor = AccentBlue;
            statusGrid.Controls.Add(lblPresetTag, 2, 1);
            statusGrid.Controls.Add(_lblCurPreset, 3, 1);

            Label lblDirTag = CreateFieldTag("目录位置：");
            lblDirTag.ForeColor = TextMuted;
            lblDirTag.Font = new Font("Microsoft YaHei UI", 8.5f);
            _lblFxDir = CreateFieldValue("未定位");
            _lblFxDir.ForeColor = TextMuted;
            _lblFxDir.Font = new Font("Microsoft YaHei UI", 8.5f);
            statusGrid.Controls.Add(lblDirTag, 0, 2);
            statusGrid.Controls.Add(_lblFxDir, 1, 2);
            statusGrid.SetColumnSpan(_lblFxDir, 3);

            statusCard.Controls.Add(statusGrid);
            root.Controls.Add(statusCard, 0, 0);

            // 2. Section header (FlowLayoutPanel so title & hint never overlap at any DPI)
            FlowLayoutPanel listHeader = new FlowLayoutPanel();
            listHeader.Dock = DockStyle.Fill;
            listHeader.AutoSize = true;
            listHeader.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            listHeader.WrapContents = true;
            listHeader.FlowDirection = FlowDirection.LeftToRight;
            listHeader.BackColor = BgWindow;
            listHeader.Margin = new Padding(0, 0, 0, S(6));

            Label lblTitle = new Label();
            lblTitle.Text = "输出设备与预设固定绑定";
            lblTitle.ForeColor = TextPrimary;
            lblTitle.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            lblTitle.AutoSize = true;
            lblTitle.Margin = new Padding(S(2), 0, S(12), S(2));

            Label lblHint = new Label();
            lblHint.Text = "切换输出设备时自动静默应用绑定预设；未绑定设备保持当前预设不变";
            lblHint.ForeColor = TextMuted;
            lblHint.Font = new Font("Microsoft YaHei UI", 8.5f);
            lblHint.AutoSize = true;
            lblHint.Margin = new Padding(0, S(3), 0, S(2));

            listHeader.Controls.Add(lblTitle);
            listHeader.Controls.Add(lblHint);
            root.Controls.Add(listHeader, 0, 1);

            // 3. Scrollable device list container
            BorderPanel listCard = new BorderPanel();
            listCard.Dock = DockStyle.Fill;
            listCard.BackColor = BgPanel;
            listCard.Padding = new Padding(S(8), S(8), S(8), S(8));
            listCard.Margin = new Padding(0, 0, 0, S(12));

            _pnlDeviceList = new Panel();
            _pnlDeviceList.Dock = DockStyle.Fill;
            _pnlDeviceList.AutoScroll = true;
            _pnlDeviceList.BackColor = BgPanel;
            _pnlDeviceList.Resize += delegate { LayoutDeviceRows(); };
            listCard.Controls.Add(_pnlDeviceList);
            root.Controls.Add(listCard, 0, 2);

            // 4. Action bar
            TableLayoutPanel actionBar = new TableLayoutPanel();
            actionBar.Dock = DockStyle.Fill;
            actionBar.AutoSize = true;
            actionBar.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            actionBar.BackColor = BgWindow;
            actionBar.Padding = new Padding(0);
            actionBar.ColumnCount = 2;
            actionBar.RowCount = 1;
            actionBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            actionBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actionBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            actionBar.Margin = new Padding(0, 0, 0, S(10));

            FlowLayoutPanel btnFlow = new FlowLayoutPanel();
            btnFlow.AutoSize = true;
            btnFlow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            btnFlow.WrapContents = false;
            btnFlow.Dock = DockStyle.Fill;
            btnFlow.BackColor = BgWindow;
            btnFlow.Padding = new Padding(0);
            btnFlow.Margin = new Padding(0);

            _btnSaveApply = CreateStyledButton("保存并立即应用", AccentBlue, Color.White);
            _btnSaveApply.Click += OnSaveAndApplyClick;

            _btnRefresh = CreateStyledButton("刷新列表", BgRow, TextPrimary);
            _btnRefresh.Click += delegate { RefreshDeviceRows(true); };

            _btnPause = CreateStyledButton("暂停监听", BgRow, TextPrimary);
            _btnPause.Click += OnTogglePauseClick;

            btnFlow.Controls.Add(_btnSaveApply);
            btnFlow.Controls.Add(_btnRefresh);
            btnFlow.Controls.Add(_btnPause);

            _chkAutoStart = new CheckBox();
            _chkAutoStart.Text = "开机自动启动（后台托盘）";
            _chkAutoStart.ForeColor = TextSecondary;
            _chkAutoStart.AutoSize = true;
            _chkAutoStart.Anchor = AnchorStyles.Right;
            _chkAutoStart.Margin = new Padding(S(12), 0, 0, 0);
            _chkAutoStart.CheckedChanged += OnAutoStartCheckedChanged;

            actionBar.Controls.Add(btnFlow, 0, 0);
            actionBar.Controls.Add(_chkAutoStart, 1, 0);
            root.Controls.Add(actionBar, 0, 3);

            // 5. Compact activity log (2-row TableLayoutPanel so title & textbox never overlap)
            BorderPanel logCard = new BorderPanel();
            logCard.Dock = DockStyle.Fill;
            logCard.BackColor = BgPanel;
            logCard.Padding = new Padding(S(10), S(8), S(10), S(8));
            logCard.Margin = new Padding(0, 0, 0, 0);

            TableLayoutPanel logLayout = new TableLayoutPanel();
            logLayout.Dock = DockStyle.Fill;
            logLayout.BackColor = BgPanel;
            logLayout.ColumnCount = 1;
            logLayout.RowCount = 2;
            logLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            logLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            logLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            Label lblLogTitle = new Label();
            lblLogTitle.Text = "运行日志";
            lblLogTitle.ForeColor = TextMuted;
            lblLogTitle.Font = new Font("Microsoft YaHei UI", 8.5f);
            lblLogTitle.Dock = DockStyle.Top;
            lblLogTitle.AutoSize = true;
            lblLogTitle.Padding = new Padding(0, 0, 0, S(6));
            lblLogTitle.Margin = new Padding(0, 0, 0, 0);

            _txtLog = new TextBox();
            _txtLog.Dock = DockStyle.Fill;
            _txtLog.Multiline = true;
            _txtLog.ReadOnly = true;
            _txtLog.ScrollBars = ScrollBars.Vertical;
            _txtLog.BorderStyle = BorderStyle.None;
            _txtLog.BackColor = BgPanel;
            _txtLog.ForeColor = TextSecondary;
            _txtLog.Font = new Font("Consolas", 8.75f);
            _txtLog.TabStop = false;
            _txtLog.Margin = new Padding(0, 0, 0, 0);

            logLayout.Controls.Add(lblLogTitle, 0, 0);
            logLayout.Controls.Add(_txtLog, 0, 1);
            logCard.Controls.Add(logLayout);
            root.Controls.Add(logCard, 0, 4);

            FormClosing += OnMainFormClosing;
        }

        private void InitializeTray()
        {
            _trayMenu = new ContextMenuStrip();

            ToolStripMenuItem miOpen = new ToolStripMenuItem("打开设置窗口");
            miOpen.Click += delegate { ShowFromTray(); };

            ToolStripMenuItem miSyncNow = new ToolStripMenuItem("立即同步当前设备预设");
            miSyncNow.Click += delegate { _monitor.RequestImmediateSync("托盘手动同步"); };

            _miPause = new ToolStripMenuItem("暂停监听");
            _miPause.Click += OnTogglePauseClick;

            _miAutoStart = new ToolStripMenuItem("开机自动启动");
            _miAutoStart.Click += delegate
            {
                _chkAutoStart.Checked = !_chkAutoStart.Checked;
            };

            ToolStripMenuItem miExit = new ToolStripMenuItem("退出");
            miExit.Click += delegate
            {
                _allowExit = true;
                Close();
            };

            _trayMenu.Items.Add(miOpen);
            _trayMenu.Items.Add(miSyncNow);
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(_miPause);
            _trayMenu.Items.Add(_miAutoStart);
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(miExit);

            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = _appIcon;
            _trayIcon.Text = TruncateTrayText("FxSound 设备预设联动");
            _trayIcon.ContextMenuStrip = _trayMenu;
            _trayIcon.Visible = true;
            _trayIcon.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    if (Visible && WindowState != FormWindowState.Minimized)
                    {
                        Hide();
                    }
                    else
                    {
                        ShowFromTray();
                    }
                }
            };
            _trayIcon.DoubleClick += delegate { ShowFromTray(); };
        }

        private Label CreateFieldTag(string text)
        {
            Label lbl = new Label();
            lbl.Text = text;
            lbl.ForeColor = TextSecondary;
            lbl.AutoSize = true;
            lbl.Anchor = AnchorStyles.Left;
            lbl.Margin = new Padding(0, S(4), S(4), S(4));
            return lbl;
        }

        private Label CreateFieldValue(string text)
        {
            Label lbl = new Label();
            lbl.Text = text;
            lbl.ForeColor = TextPrimary;
            lbl.AutoEllipsis = true;
            lbl.AutoSize = false;
            lbl.Dock = DockStyle.Fill;
            lbl.MinimumSize = new Size(0, S(24));
            lbl.TextAlign = ContentAlignment.MiddleLeft;
            lbl.Margin = new Padding(0, S(2), S(12), S(2));
            return lbl;
        }

        private Button CreateStyledButton(string text, Color back, Color fore)
        {
            Button btn = new Button();
            btn.Text = text;
            btn.AutoSize = true;
            btn.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            btn.MinimumSize = new Size(S(96), S(36));
            btn.Padding = new Padding(S(14), S(4), S(14), S(4));
            btn.Margin = new Padding(0, 0, S(10), 0);
            btn.FlatStyle = FlatStyle.Flat;
            btn.BackColor = back;
            btn.ForeColor = fore;
            btn.Cursor = Cursors.Hand;
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = back == AccentBlue ? AccentBlue : BorderColor;
            btn.Font = new Font("Microsoft YaHei UI", 9.25f, back == AccentBlue ? FontStyle.Bold : FontStyle.Regular);
            return btn;
        }

        private void OnMainFormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_allowExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }

            _monitor.StateChanged -= OnMonitorStateChanged;
            _monitor.LogAdded -= OnMonitorLogAdded;

            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            if (_trayMenu != null)
            {
                _trayMenu.Dispose();
                _trayMenu = null;
            }
            if (_appIcon != null)
            {
                _appIcon.Dispose();
                _appIcon = null;
            }
            if (_appIconHandle != IntPtr.Zero)
            {
                DestroyIcon(_appIconHandle);
                _appIconHandle = IntPtr.Zero;
            }
            if (_toolTip != null)
            {
                _toolTip.Dispose();
                _toolTip = null;
            }
        }

        private void ShowFromTray()
        {
            Show();
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }
            Activate();
            BringToFront();
            RefreshDeviceRows(false);
        }

        private void OnMonitorStateChanged(MonitorSnapshot snap)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    if (IsDisposed) return;
                    _latestSnapshot = snap;
                    UpdateStatusLabels(snap);
                    UpdateRowCurrentBadges(snap);
                    SyncPauseUiState(snap.Paused);
                }));
            }
            catch { }
        }

        private void OnMonitorLogAdded(string line)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    if (IsDisposed) return;
                    _logBuffer.Add(line);
                    if (_logBuffer.Count > MaxLogLines)
                    {
                        _logBuffer.RemoveAt(0);
                    }
                    _txtLog.Lines = _logBuffer.ToArray();
                    _txtLog.SelectionStart = _txtLog.TextLength;
                    _txtLog.ScrollToCaret();
                }));
            }
            catch { }
        }

        private void UpdateStatusLabels(MonitorSnapshot snap)
        {
            if (snap == null) return;

            if (snap.FxSoundRunning)
            {
                _lblFxStatusDot.ForeColor = snap.Paused ? AccentAmber : AccentGreen;
                _lblFxStatus.Text = snap.Paused ? "FxSound：运行中（联动已暂停）" : "FxSound：运行中";
            }
            else
            {
                _lblFxStatusDot.ForeColor = AccentRed;
                _lblFxStatus.Text = "FxSound：未运行";
            }

            if (snap.State != null)
            {
                _lblCurDevice.Text = !string.IsNullOrEmpty(snap.State.OutputDeviceName)
                    ? snap.State.OutputDeviceName
                    : (!string.IsNullOrEmpty(snap.State.OutputDeviceId) ? snap.State.OutputDeviceId : "—");
                _lblCurPreset.Text = !string.IsNullOrEmpty(snap.State.Preset) ? snap.State.Preset : "—";
                _lblPower.Text = snap.State.PowerOn ? "音效已开启" : "音效已关闭";
                _lblPower.ForeColor = snap.State.PowerOn ? AccentGreen : AccentAmber;
            }
            else
            {
                _lblCurDevice.Text = "—";
                _lblCurPreset.Text = "—";
                _lblPower.Text = "未读取到配置";
                _lblPower.ForeColor = TextMuted;
            }

            _lblFxDir.Text = !string.IsNullOrEmpty(snap.FxSoundDir)
                ? snap.FxSoundDir
                : "未定位（请将本程序放入 FxSound 目录，或先启动 FxSound）";

            if (_trayIcon != null)
            {
                string tip;
                if (!snap.FxSoundRunning)
                {
                    tip = "FxSound 联动：等待主程序";
                }
                else if (snap.Paused)
                {
                    tip = "FxSound 联动：已暂停";
                }
                else if (snap.State != null && !string.IsNullOrEmpty(snap.State.Preset))
                {
                    tip = "FxSound 联动 | " + snap.State.Preset;
                }
                else
                {
                    tip = "FxSound 联动：运行中";
                }
                _trayIcon.Text = TruncateTrayText(tip);
            }
        }

        private void RefreshDeviceRows(bool logMessage)
        {
            Dictionary<string, string> currentSelections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (DeviceRowControl r in _rows)
            {
                string sel = GetSelectedPresetFromCombo(r.PresetCombo);
                if (!string.IsNullOrEmpty(r.DeviceId))
                {
                    currentSelections[r.DeviceId] = sel;
                }
                else if (!string.IsNullOrEmpty(r.DeviceName))
                {
                    currentSelections["NAME:" + r.DeviceName] = sel;
                }
            }

            BindingConfig cfg = _monitor.GetConfigCopy();
            string fxDir = _monitor.FxSoundDir;
            FxSoundState st = (_latestSnapshot != null && _latestSnapshot.State != null)
                ? _latestSnapshot.State
                : (!string.IsNullOrEmpty(fxDir) ? FxSoundInterop.ReadSettings(FxSoundInterop.GetSettingsPath(fxDir)) : null);

            List<PlaybackDeviceInfo> activeDevices = FxSoundInterop.EnumeratePlaybackDevices();

            List<DeviceRowControl> newEntries = new List<DeviceRowControl>();
            HashSet<string> addedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> addedNames = new HashSet<string>(StringComparer.Ordinal);

            foreach (PlaybackDeviceInfo dev in activeDevices)
            {
                DeviceRowControl item = new DeviceRowControl();
                item.DeviceId = dev.DeviceId;
                item.DeviceName = dev.FriendlyName;
                item.Connected = true;
                newEntries.Add(item);
                addedIds.Add(dev.DeviceId);
                addedNames.Add(dev.FriendlyName);
            }

            if (st != null && (!string.IsNullOrEmpty(st.OutputDeviceId) || !string.IsNullOrEmpty(st.OutputDeviceName)))
            {
                bool exists = (!string.IsNullOrEmpty(st.OutputDeviceId) && addedIds.Contains(st.OutputDeviceId)) ||
                              (!string.IsNullOrEmpty(st.OutputDeviceName) && addedNames.Contains(st.OutputDeviceName));
                if (!exists)
                {
                    DeviceRowControl item = new DeviceRowControl();
                    item.DeviceId = st.OutputDeviceId;
                    item.DeviceName = !string.IsNullOrEmpty(st.OutputDeviceName) ? st.OutputDeviceName : st.OutputDeviceId;
                    item.Connected = true;
                    newEntries.Add(item);
                    if (!string.IsNullOrEmpty(item.DeviceId)) addedIds.Add(item.DeviceId);
                    if (!string.IsNullOrEmpty(item.DeviceName)) addedNames.Add(item.DeviceName);
                }
            }

            foreach (DeviceBinding b in cfg.Bindings)
            {
                bool exists = (!string.IsNullOrEmpty(b.DeviceId) && addedIds.Contains(b.DeviceId)) ||
                              (!string.IsNullOrEmpty(b.DeviceName) && addedNames.Contains(b.DeviceName));
                if (!exists)
                {
                    DeviceRowControl item = new DeviceRowControl();
                    item.DeviceId = b.DeviceId;
                    item.DeviceName = !string.IsNullOrEmpty(b.DeviceName) ? b.DeviceName : b.DeviceId;
                    item.Connected = false;
                    newEntries.Add(item);
                    if (!string.IsNullOrEmpty(item.DeviceId)) addedIds.Add(item.DeviceId);
                    if (!string.IsNullOrEmpty(item.DeviceName)) addedNames.Add(item.DeviceName);
                }
            }

            List<string> boundPresets = new List<string>();
            foreach (DeviceBinding b in cfg.Bindings)
            {
                if (!string.IsNullOrEmpty(b.PresetName)) boundPresets.Add(b.PresetName);
            }
            foreach (string sel in currentSelections.Values)
            {
                if (!string.IsNullOrEmpty(sel)) boundPresets.Add(sel);
            }
            List<string> presets = FxSoundInterop.LoadAvailablePresets(fxDir, st != null ? st.Preset : string.Empty, boundPresets);

            _pnlDeviceList.SuspendLayout();
            foreach (Control c in _pnlDeviceList.Controls)
            {
                c.Dispose();
            }
            _pnlDeviceList.Controls.Clear();
            _rows.Clear();

            if (newEntries.Count == 0)
            {
                Label empty = new Label();
                empty.Text = "暂未检测到可用的输出设备，请确认耳机/扬声器已连接后点击「刷新列表」。";
                empty.ForeColor = TextMuted;
                empty.AutoSize = true;
                empty.Location = new Point(S(12), S(16));
                _pnlDeviceList.Controls.Add(empty);
            }
            else
            {
                foreach (DeviceRowControl entry in newEntries)
                {
                    string selectedPreset = string.Empty;
                    if (!string.IsNullOrEmpty(entry.DeviceId) && currentSelections.ContainsKey(entry.DeviceId))
                    {
                        selectedPreset = currentSelections[entry.DeviceId];
                    }
                    else if (!string.IsNullOrEmpty(entry.DeviceName) && currentSelections.ContainsKey("NAME:" + entry.DeviceName))
                    {
                        selectedPreset = currentSelections["NAME:" + entry.DeviceName];
                    }
                    else
                    {
                        DeviceBinding existing = ConfigStore.FindBinding(cfg, entry.DeviceId, entry.DeviceName);
                        if (existing != null) selectedPreset = existing.PresetName;
                    }

                    BuildRowControl(entry, presets, selectedPreset);
                    _rows.Add(entry);
                    _pnlDeviceList.Controls.Add(entry.Container);
                }
            }

            UpdateRowCurrentBadges(_latestSnapshot);
            LayoutDeviceRows();
            _pnlDeviceList.ResumeLayout(true);

            if (logMessage)
            {
                AppendLocalLog("已刷新设备与预设（" + newEntries.Count + " 个设备，" + presets.Count + " 个预设）。");
            }
        }

        private void BuildRowControl(DeviceRowControl entry, List<string> presets, string selectedPreset)
        {
            TableLayoutPanel row = new TableLayoutPanel();
            row.Height = S(50);
            row.BackColor = BgRow;
            row.Padding = new Padding(S(10), S(6), S(10), S(6));
            row.Margin = new Padding(0, 0, 0, S(6));
            row.ColumnCount = 3;
            row.RowCount = 1;
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(240)));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            Label badge = new Label();
            badge.AutoSize = true;
            badge.MinimumSize = new Size(S(68), S(24));
            badge.TextAlign = ContentAlignment.MiddleCenter;
            badge.Anchor = AnchorStyles.Left;
            badge.Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold);
            badge.Text = entry.Connected ? "在线" : "未连接";
            badge.ForeColor = entry.Connected ? TextMuted : AccentAmber;
            badge.Margin = new Padding(0, 0, S(4), 0);

            Label nameLabel = new Label();
            nameLabel.AutoSize = false;
            nameLabel.AutoEllipsis = true;
            nameLabel.Dock = DockStyle.Fill;
            nameLabel.TextAlign = ContentAlignment.MiddleLeft;
            nameLabel.ForeColor = entry.Connected ? TextPrimary : TextSecondary;
            nameLabel.Text = entry.DeviceName;
            nameLabel.Margin = new Padding(S(8), 0, S(12), 0);
            string tip = !string.IsNullOrEmpty(entry.DeviceId)
                ? entry.DeviceName + "\nID: " + entry.DeviceId
                : entry.DeviceName;
            _toolTip.SetToolTip(nameLabel, tip);

            ComboBox combo = new ComboBox();
            combo.DropDownStyle = ComboBoxStyle.DropDownList;
            combo.FlatStyle = FlatStyle.Flat;
            combo.DrawMode = DrawMode.OwnerDrawFixed;
            combo.ItemHeight = S(26);
            combo.MaxDropDownItems = 12;
            combo.BackColor = BgCombo;
            combo.ForeColor = TextPrimary;
            combo.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            combo.Dock = DockStyle.Fill;
            combo.Margin = new Padding(0, S(2), 0, S(2));
            combo.Font = new Font("Microsoft YaHei UI", 9.25f);
            combo.DrawItem += OnPresetComboDrawItem;

            combo.Items.Add(NoBindingOption);
            foreach (string p in presets)
            {
                combo.Items.Add(p);
            }

            if (!string.IsNullOrEmpty(selectedPreset))
            {
                int idx = combo.Items.IndexOf(selectedPreset);
                if (idx >= 0)
                {
                    combo.SelectedIndex = idx;
                }
                else
                {
                    combo.Items.Add(selectedPreset);
                    combo.SelectedIndex = combo.Items.Count - 1;
                }
            }
            else
            {
                combo.SelectedIndex = 0;
            }

            row.Controls.Add(badge, 0, 0);
            row.Controls.Add(nameLabel, 1, 0);
            row.Controls.Add(combo, 2, 0);

            entry.Container = row;
            entry.Badge = badge;
            entry.NameLabel = nameLabel;
            entry.PresetCombo = combo;
        }

        private void OnPresetComboDrawItem(object sender, DrawItemEventArgs e)
        {
            ComboBox combo = sender as ComboBox;
            if (combo == null || e.Index < 0 || e.Index >= combo.Items.Count) return;

            bool isEditBox = (e.State & DrawItemState.ComboBoxEdit) != 0;
            bool isSelected = !isEditBox && (e.State & DrawItemState.Selected) != 0;

            Color bg = isSelected ? AccentBlue : BgCombo;
            Color fg = isSelected ? Color.White : TextPrimary;

            using (SolidBrush brush = new SolidBrush(bg))
            {
                e.Graphics.FillRectangle(brush, e.Bounds);
            }

            string text = combo.Items[e.Index].ToString();
            Rectangle textRect = new Rectangle(
                e.Bounds.Left + S(8),
                e.Bounds.Top,
                Math.Max(10, e.Bounds.Width - S(12)),
                e.Bounds.Height);

            TextRenderer.DrawText(
                e.Graphics,
                text,
                combo.Font,
                textRect,
                fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private void LayoutDeviceRows()
        {
            int width = _pnlDeviceList.ClientSize.Width - S(4);
            if (width < S(320)) width = S(320);
            int y = 0;
            foreach (DeviceRowControl row in _rows)
            {
                row.Container.Location = new Point(0, y);
                row.Container.Width = width;
                y += row.Container.Height + S(6);
            }
        }

        private void UpdateRowCurrentBadges(MonitorSnapshot snap)
        {
            string curId = (snap != null && snap.State != null) ? (snap.State.OutputDeviceId ?? string.Empty).Trim() : string.Empty;
            string curName = (snap != null && snap.State != null) ? (snap.State.OutputDeviceName ?? string.Empty).Trim() : string.Empty;

            foreach (DeviceRowControl row in _rows)
            {
                bool isCurrent = (!string.IsNullOrEmpty(curId) && !string.IsNullOrEmpty(row.DeviceId) &&
                                  string.Equals(curId, row.DeviceId, StringComparison.OrdinalIgnoreCase)) ||
                                 (string.IsNullOrEmpty(curId) && !string.IsNullOrEmpty(curName) &&
                                  string.Equals(curName, row.DeviceName, StringComparison.Ordinal));

                if (isCurrent)
                {
                    row.Container.BackColor = BgRowCurrent;
                    row.Badge.Text = "● 当前";
                    row.Badge.ForeColor = AccentGreen;
                    row.NameLabel.ForeColor = TextPrimary;
                }
                else
                {
                    row.Container.BackColor = BgRow;
                    row.Badge.Text = row.Connected ? "在线" : "未连接";
                    row.Badge.ForeColor = row.Connected ? TextMuted : AccentAmber;
                    row.NameLabel.ForeColor = row.Connected ? TextPrimary : TextSecondary;
                }
            }
        }

        private void OnSaveAndApplyClick(object sender, EventArgs e)
        {
            List<DeviceBinding> list = new List<DeviceBinding>();
            foreach (DeviceRowControl row in _rows)
            {
                string preset = GetSelectedPresetFromCombo(row.PresetCombo);
                if (string.IsNullOrEmpty(preset)) continue;
                DeviceBinding b = new DeviceBinding();
                b.DeviceId = row.DeviceId;
                b.DeviceName = row.DeviceName;
                b.PresetName = preset;
                list.Add(b);
            }
            _monitor.UpdateBindings(list, true);
        }

        private void OnTogglePauseClick(object sender, EventArgs e)
        {
            bool curPaused = _monitor.GetConfigCopy().Paused;
            _monitor.SetPaused(!curPaused);
        }

        private void SyncPauseUiState(bool paused)
        {
            if (_btnPause != null)
            {
                _btnPause.Text = paused ? "恢复监听" : "暂停监听";
                _btnPause.ForeColor = paused ? AccentAmber : TextPrimary;
            }
            if (_miPause != null)
            {
                _miPause.Checked = paused;
            }
        }

        private void SyncAutoStartCheckState()
        {
            _suppressAutoStartEvent = true;
            try
            {
                bool enabled = ConfigStore.IsAutoStartEnabled();
                _chkAutoStart.Checked = enabled;
                if (_miAutoStart != null) _miAutoStart.Checked = enabled;
            }
            finally
            {
                _suppressAutoStartEvent = false;
            }
        }

        private bool _suppressAutoStartEvent;

        private void OnAutoStartCheckedChanged(object sender, EventArgs e)
        {
            if (_suppressAutoStartEvent) return;
            bool wantEnable = _chkAutoStart.Checked;
            try
            {
                ConfigStore.SetAutoStart(wantEnable, _exePath);
                if (_miAutoStart != null) _miAutoStart.Checked = wantEnable;
                AppendLocalLog(wantEnable ? "已开启开机自动启动（后台托盘）。" : "已关闭开机自动启动。");
            }
            catch (Exception ex)
            {
                _suppressAutoStartEvent = true;
                _chkAutoStart.Checked = !wantEnable;
                _suppressAutoStartEvent = false;
                if (_miAutoStart != null) _miAutoStart.Checked = !wantEnable;
                MessageBox.Show(this, "设置开机启动失败：" + ex.Message, "FxSound 设备预设联动", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static string GetSelectedPresetFromCombo(ComboBox combo)
        {
            if (combo == null || combo.SelectedItem == null) return string.Empty;
            string s = combo.SelectedItem.ToString();
            if (string.Equals(s, NoBindingOption, StringComparison.Ordinal)) return string.Empty;
            return s.Trim();
        }

        private void AppendLocalLog(string message)
        {
            string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message;
            _logBuffer.Add(line);
            if (_logBuffer.Count > MaxLogLines) _logBuffer.RemoveAt(0);
            if (_txtLog != null && !_txtLog.IsDisposed)
            {
                _txtLog.Lines = _logBuffer.ToArray();
                _txtLog.SelectionStart = _txtLog.TextLength;
                _txtLog.ScrollToCaret();
            }
        }

        private static string TruncateTrayText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "FxSound 联动";
            if (text.Length <= 60) return text;
            return text.Substring(0, 57) + "...";
        }

        private Icon CreateAppIcon()
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);

                    using (GraphicsPath path = CreateRoundedRect(new Rectangle(1, 1, 30, 30), 7))
                    {
                        using (SolidBrush bg = new SolidBrush(Color.FromArgb(26, 30, 40)))
                        {
                            g.FillPath(bg, path);
                        }
                        using (Pen border = new Pen(Color.FromArgb(79, 140, 255), 1.5f))
                        {
                            g.DrawPath(border, path);
                        }
                    }

                    using (SolidBrush barBrush = new SolidBrush(Color.FromArgb(79, 140, 255)))
                    {
                        g.FillRectangle(barBrush, 7, 14, 4, 11);
                        g.FillRectangle(barBrush, 14, 8, 4, 17);
                    }
                    using (SolidBrush greenBrush = new SolidBrush(Color.FromArgb(62, 207, 142)))
                    {
                        g.FillRectangle(greenBrush, 21, 11, 4, 14);
                    }

                    using (SolidBrush dotBrush = new SolidBrush(Color.FromArgb(62, 207, 142)))
                    {
                        g.FillEllipse(dotBrush, 22, 4, 6, 6);
                    }
                }

                _appIconHandle = bmp.GetHicon();
                return Icon.FromHandle(_appIconHandle);
            }
        }

        private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            GraphicsPath path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
