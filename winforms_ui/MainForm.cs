using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AulaRgbApp
{
    public class MainForm : Form
    {
        private static readonly Color BgDark = Color.FromArgb(16, 17, 22);
        private static readonly Color BgPanel = Color.FromArgb(24, 26, 33);
        private static readonly Color BgCard = Color.FromArgb(33, 36, 46);
        private static readonly Color BorderSubtle = Color.FromArgb(48, 52, 66);
        private static readonly Color Accent = Color.FromArgb(88, 130, 255);
        private static readonly Color AccentGreen = Color.FromArgb(46, 178, 108);
        private static readonly Color AccentPause = Color.FromArgb(228, 125, 58);
        private static readonly Color TextPrimary = Color.FromArgb(242, 244, 248);
        private static readonly Color TextMuted = Color.FromArgb(152, 158, 176);

        private static readonly Font FontRegular = new Font("Segoe UI", 9.5f);
        private static readonly Font FontSmall = new Font("Segoe UI", 8.5f);
        private static readonly Font FontQuickSwatch = new Font("Segoe UI", 7.5f);
        private static readonly Font FontTinyBold = new Font("Segoe UI", 6.5f, FontStyle.Bold);
        private static readonly Font FontKeyCap = new Font("Segoe UI Semibold", 8f);
        private static readonly Font FontSemibold9 = new Font("Segoe UI Semibold", 9f);
        private static readonly Font FontSemibold95 = new Font("Segoe UI Semibold", 9.5f);
        private static readonly Font FontSemibold10 = new Font("Segoe UI Semibold", 10f);
        private static readonly Font FontMono = new Font("Consolas", 10f, FontStyle.Bold);
        private static readonly Font FontMonoLarge = new Font("Consolas", 13f, FontStyle.Bold);

        private const int AnimIdxEqualizer = 11;
        private const int AnimIdxSnowfall = 12;
        private const int AnimIdxReactiveStart = 13;
        private const int AnimIdxReactiveEnd = 15;
        private const int AnimIdxLaser = 15;
        private const int MaxAnimIdx = 25;
        private const int MaxWaveDirIdx = 4;
        private static readonly byte[] AudioStyleMap = { 4, 1, 2, 3 };

        private Label lblStatus;
        private Label lblError;
        private ModernButton btnConnect;
        private ModernButton btnMock;
        private ModernButton btnDisconnect;
        private ModernButton btnScanHid;

        // Navigation
        private readonly List<Button> navButtons = new List<Button>();
        private readonly List<Panel> pages = new List<Panel>();

        // Tab 1: Tùy Chỉnh (Solid + Rust Animations + Audio/YouTube Sync)
        private Panel pnlLeftSolid;
        private Panel pnlRightNormalAnim;
        private Panel pnlRightAudioEq;
        private Panel pnlColorPreview;
        private Panel pnlColorStop2;
        private Panel pnlColorPickers;
        private GradientPreviewPanel pnlColorGradBar;
        private ModernButton btnModeSingle, btnModeGradient, btnPickDialog;
        private CheckBox chkColorSync;
        private byte activeColorMode = 0; // 0 = Single, 1 = Gradient, 2 = Colorful
        private int activeStopEdit = 1;
        private Color solidColor1 = Color.FromArgb(0, 180, 255);
        private Color solidColor2 = Color.FromArgb(255, 60, 160);
        private DateTime lastLiveApply = DateTime.MinValue;
        private ModernSlider slRed, slGreen, slBlue, slBrightness, slSpeed;
        private Label lblRedVal, lblGreenVal, lblBlueVal, lblHex, lblBriVal, lblSpdVal;
        private ModernDropdown cbRustAnim;
        private ModernDropdown cbWaveDir;
        private ModernDropdown cbLaserMode;
        private Label lblLaserMode;
        private ModernButton btnPlayPause;
        private ModernButton btnStopEffect;
        private ModernButton btnSendPerKey;
        private bool isPlaying;

        // Tab 2: Multi-Layer Per-Key Layout (4 independent priority layers)
        private const int LayerCount = 4;
        private readonly Color[,] layerColors = new Color[LayerCount, 96];
        private readonly byte[] layerEffects = new byte[LayerCount];
        private readonly byte[] layerMotions = new byte[LayerCount];
        private readonly byte[] layerSpeeds = { 5, 5, 5, 5 };
        private readonly byte[] layerOrder = { 0, 1, 2, 3 };
        private byte layerScheduleMode = 0; // 0 = Simultaneous, 1 = Sequential, 2 = Staggered cascade
        private int layerIntervalHalfSec = 4; // 1..30 => 0.5s .. 15.0s
        private int activeLayer = 0;
        private readonly List<KeyCapControl> keyButtons = new List<KeyCapControl>();
        private Color activeBrushColor = Color.FromArgb(0, 180, 255);
        private Panel pnlBrushPreview;
        private Panel kbBoardHost;
        private Panel previewBoardHost;
        private ModernDropdown cbActiveLayer;
        private ModernDropdown cbKeyLayout;
        private ModernDropdown cbLayerEffect;
        private ModernDropdown cbLayerMotion;
        private ModernDropdown cbLayerSchedule;
        private readonly ModernDropdown[] cbLayerOrderSlots = new ModernDropdown[LayerCount];
        private ModernSlider slPerKeySpeed;
        private ModernSlider slLayerInterval;
        private Label lblPerKeySpdVal;
        private Label lblLayerIntervalVal;
        private bool syncingLayerUi;
        private int activeLayoutIndex = 0; // 0=75%, 1=65%, 2=60%, 3=TKL 80%

        // Tab 3: Live Preview
        private readonly List<KeyCapControl> previewKeys = new List<KeyCapControl>();
        private Timer previewTimer;
        private readonly byte[] frameBuf = new byte[96 * 3];

        // Audio + YouTube Thumbnail Gradient Sync
        private ModernDropdown cbAudioStyle;
        private ModernDropdown cbAudioFocus;
        private ModernDropdown cbGradDir;
        private Label lblWaveDir;
        private Label lblGradDir;
        private ModernSlider slAudioSens, slAudioBri;
        private Label lblAudioSensVal, lblAudioBriVal;
        private AudioMeterControl audioMeter;
        private Label lblNowPlaying;
        private Timer mediaPollTimer;
        private string lastMediaTitle = string.Empty;
        private bool isPollingMedia;

        private bool updatingSliders;

        private const string AppBrandName = "Kahoii K Design";
        private Timer hotPlugTimer;
        private Timer animDebounceTimer;
        private Timer welcomeTimer;
        private DateTime lastButtonActionUtc = DateTime.MinValue;
        private NotifyIcon trayIcon;
        private ContextMenuStrip trayMenu;
        private bool shownTrayTip;
        private bool isShowingConflictPopup;
        private string lastConflictWarnedProc;
        private bool isAudioStreamActive;
        private int activeProfileIndex;
        private ModernDropdown cbProfile;
        private CheckBox chkAutoStart;
        private string activeRunMode = "effect"; // "none", "static", "effect", "perkey"
        private bool isLoadingSettings;
        private static string AppDataDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "KahoiiKDesign");
        private static string GetProfilePath(int profileIdx) => Path.Combine(
            AppDataDir,
            profileIdx <= 0 ? "settings.ini" : $"profile_{profileIdx}.ini");

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("kernel32.dll")]
        private static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);

        private void ApplyTitleBarTheme()
        {
            try
            {
                int dark = 1;
                DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
                // COLORREF is 0x00BBGGRR -> BgPanel (24, 26, 33)
                int captionColor = (BgPanel.B << 16) | (BgPanel.G << 8) | BgPanel.R;
                DwmSetWindowAttribute(Handle, 35, ref captionColor, sizeof(int)); // DWMWA_CAPTION_COLOR
                int textColor = (TextPrimary.B << 16) | (TextPrimary.G << 8) | TextPrimary.R;
                DwmSetWindowAttribute(Handle, 36, ref textColor, sizeof(int)); // DWMWA_TEXT_COLOR
            }
            catch
            {
                // Older Windows versions ignore DWM caption coloring
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyTitleBarTheme();
        }

        public MainForm(bool startMinimized = false)
        {
            Text = $"{AppBrandName} - Chưa kết nối";
            Size = new Size(1020, 732);
            MinimumSize = new Size(1000, 710);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = BgDark;
            ForeColor = TextPrimary;
            Font = FontRegular;

            for (int l = 0; l < LayerCount; l++)
                for (int i = 0; i < 96; i++)
                    layerColors[l, i] = Color.Black;

            BuildUi();
            TryConnect();
            LoadSettings(startMinimized);

            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch { }

            InitializeTray();
            if (startMinimized)
            {
                Shown += (s, e) => MinimizeToTray(showTip: false);
            }
            Shown += (s, e) => CheckAndWarnVendorConflict(showPopup: true);
            Shown += async (s, e) => await CheckForUpdatesAsync();

            hotPlugTimer = new Timer { Interval = 2500 };
            hotPlugTimer.Tick += (s, e) =>
            {
                var mode = (ConnectionMode)RustBridge.aula_get_connection_mode();
                bool hasConflict = CheckAndWarnVendorConflict(showPopup: true);

                if (mode == ConnectionMode.Disconnected)
                {
                    if (isPlaying) SetPlayingState(false);
                    UpdateConnectionStatus();
                    if (!hasConflict)
                    {
                        string prevErr = RustBridge.GetLastError();
                        if (!string.IsNullOrEmpty(prevErr)) SetError(prevErr);
                    }

                    int res = RustBridge.aula_connect();
                    if (res > 0)
                    {
                        UpdateConnectionStatus();
                        if (!hasConflict && (res == (int)ConnectionMode.Wired || res == (int)ConnectionMode.Wireless24G))
                            ApplyActiveRunMode();
                    }
                }
                else if (mode == ConnectionMode.Wired || mode == ConnectionMode.Wireless24G)
                {
                    if (hasConflict && isPlaying)
                    {
                        RustBridge.aula_stop_animation();
                        SetPlayingState(false);
                    }
                    else if (isPlaying)
                    {
                        string err = RustBridge.GetLastError();
                        if (!string.IsNullOrEmpty(err) && err.Contains("app hãng"))
                        {
                            RustBridge.aula_stop_animation();
                            SetPlayingState(false);
                            SetError(err);
                        }
                    }
                }
            };
            hotPlugTimer.Start();

            animDebounceTimer = new Timer { Interval = 75 };
            animDebounceTimer.Tick += (s, e) =>
            {
                animDebounceTimer.Stop();
                if (isPlaying) StartCurrentAnimation();
            };
        }

        private bool CanTriggerAction(int cooldownMs = 220)
        {
            var now = DateTime.UtcNow;
            if ((now - lastButtonActionUtc).TotalMilliseconds < cooldownMs) return false;
            lastButtonActionUtc = now;
            return true;
        }

        private void ScheduleAnimationRestart()
        {
            if (animDebounceTimer == null) return;
            animDebounceTimer.Stop();
            animDebounceTimer.Start();
        }

        private void InitializeTray()
        {
            trayMenu = new ContextMenuStrip
            {
                Renderer = new DarkMenuRenderer(),
                ShowImageMargin = false,
                Font = Font,
                BackColor = BgCard,
                ForeColor = TextPrimary
            };

            var miOpen = new ToolStripMenuItem("Mở Kahoii K Design") { BackColor = BgCard, ForeColor = TextPrimary };
            miOpen.Click += (s, e) => RestoreFromTray();

            var miStopLed = new ToolStripMenuItem("Dừng hiệu ứng LED") { BackColor = BgCard, ForeColor = TextPrimary };
            miStopLed.Click += (s, e) => RustBridge.aula_stop_animation();

            var miExit = new ToolStripMenuItem("Thoát hẳn") { BackColor = BgCard, ForeColor = Color.FromArgb(245, 110, 110) };
            miExit.Click += (s, e) => Close();

            trayMenu.Items.Add(miOpen);
            trayMenu.Items.Add(miStopLed);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(miExit);

            trayIcon = new NotifyIcon
            {
                Icon = Icon ?? SystemIcons.Application,
                Text = AppBrandName,
                ContextMenuStrip = trayMenu,
                Visible = true
            };
            trayIcon.DoubleClick += (s, e) => RestoreFromTray();
        }

        private void MinimizeToTray(bool showTip = true)
        {
            ShowInTaskbar = false;
            Hide();
            try
            {
                GC.Collect(1, GCCollectionMode.Optimized, false);
                SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1));
            }
            catch { }
            if (showTip && !shownTrayTip)
            {
                shownTrayTip = true;
                trayIcon?.ShowBalloonTip(2000, AppBrandName, "Ứng dụng đang chạy thu gọn ở khay hệ thống để duy trì LED.", ToolTipIcon.Info);
            }
        }

        private void RestoreFromTray()
        {
            Show();
            WindowState = FormWindowState.Normal;
            ShowInTaskbar = true;
            TopMost = true;
            TopMost = false;
            Activate();
        }

        public void WakeupFromTray() => RestoreFromTray();

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Minimized)
            {
                MinimizeToTray();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SaveSettings();
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            hotPlugTimer?.Stop();
            hotPlugTimer?.Dispose();
            animDebounceTimer?.Stop();
            animDebounceTimer?.Dispose();
            welcomeTimer?.Stop();
            welcomeTimer?.Dispose();
            previewTimer?.Stop();
            previewTimer?.Dispose();
            mediaPollTimer?.Stop();
            mediaPollTimer?.Dispose();
            if (trayIcon != null)
            {
                trayIcon.Visible = false;
                trayIcon.Dispose();
            }
            trayMenu?.Dispose();
            base.OnFormClosed(e);
        }

        private void BuildUi()
        {
            // Top Bar
            var topBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 64,
                BackColor = BgPanel,
                Padding = new Padding(18, 14, 18, 12)
            };

            var picLogoIcon = new PictureBox
            {
                Size = new Size(38, 38),
                Location = new Point(18, 13),
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.Transparent
            };
            var picWordmark = new PictureBox
            {
                Size = new Size(162, 32),
                Location = new Point(64, 16),
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.Transparent
            };

            try
            {
                var asm = Assembly.GetExecutingAssembly();
                using (var s1 = asm.GetManifestResourceStream("logo_icon.png"))
                    if (s1 != null) picLogoIcon.Image = new Bitmap(s1);
                using (var s2 = asm.GetManifestResourceStream("logo_wordmark.png"))
                    if (s2 != null) picWordmark.Image = new Bitmap(s2);
            }
            catch { }

            lblStatus = new Label
            {
                Text = "● Chưa kết nối",
                Font = FontSemibold95,
                ForeColor = Color.FromArgb(245, 160, 70),
                AutoSize = true,
                Location = new Point(236, 22)
            };

            var btnFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Padding = new Padding(0, 1, 0, 0),
                BackColor = Color.Transparent
            };

            btnConnect = MakeButton("Kết nối", Accent, 94, 34);
            btnConnect.Margin = new Padding(0, 0, 8, 0);
            btnConnect.Click += (s, e) => { if (CanTriggerAction(350)) TryConnect(); };

            btnMock = MakeButton("Giả Lập (Mock)", Color.FromArgb(115, 85, 210), 124, 34);
            btnMock.Margin = new Padding(0, 0, 8, 0);
            btnMock.Click += (s, e) =>
            {
                if (!CanTriggerAction(300)) return;
                SetPlayingState(false);
                RustBridge.aula_connect_virtual();
                UpdateConnectionStatus();
                SetInfo("Đã bật Chế độ Giả Lập (Mock) — mở tab 'Live Preview' để xem LED chạy trực tiếp.");
            };

            btnDisconnect = MakeButton("Ngắt kết nối", BgCard, 108, 34);
            btnDisconnect.Margin = new Padding(0, 0, 8, 0);
            btnDisconnect.Click += (s, e) =>
            {
                SetPlayingState(false);
                RustBridge.aula_disconnect();
                UpdateConnectionStatus();
            };

            btnScanHid = MakeButton("Quét HID", BgCard, 92, 34);
            btnScanHid.Margin = new Padding(0);
            btnScanHid.Click += (s, e) => ShowHidDiagnostics();

            btnFlow.Controls.AddRange(new Control[] { btnConnect, btnMock, btnDisconnect, btnScanHid });
            topBar.Controls.Add(btnFlow);
            topBar.Controls.Add(lblStatus);
            topBar.Controls.Add(picWordmark);
            topBar.Controls.Add(picLogoIcon);

            // Modern Segmented Nav Bar (replaces classic white-bordered TabControl)
            var navBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 46,
                BackColor = BgPanel,
                Padding = new Padding(18, 0, 18, 8)
            };
            var navBorder = new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = BorderSubtle };
            var navFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                BackColor = Color.Transparent
            };

            string[] tabTitles = { "Tùy Chỉnh", "Tùy Chỉnh Từng Phím", "Live Preview (Giả Lập)" };
            for (int i = 0; i < tabTitles.Length; i++)
            {
                int idx = i;
                var nb = new ModernButton
                {
                    Text = tabTitles[i],
                    Size = new Size(idx == 1 ? 185 : 158, 34),
                    Margin = new Padding(0, 0, 6, 0),
                    CornerRadius = 8,
                    Font = FontSemibold9,
                    BaseColor = idx == 0 ? Accent : BgCard,
                    ForeColor = TextPrimary
                };
                nb.Click += (s, e) => SwitchTab(idx);
                navButtons.Add(nb);
                navFlow.Controls.Add(nb);
            }

            var rightNav = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Padding = new Padding(0, 2, 0, 0),
                BackColor = Color.Transparent
            };

            cbProfile = new ModernDropdown
            {
                Size = new Size(106, 30),
                Margin = new Padding(0, 0, 6, 0)
            };
            cbProfile.SetItems(new[] { "Mặc định", "Profile 1", "Profile 2", "Profile 3" });
            cbProfile.SelectedIndex = 0;
            cbProfile.SelectedIndexChanged += (s, e) => SwitchProfile(cbProfile.SelectedIndex);

            var btnExportPreset = MakeButton("Xuất", BgCard, 56, 30);
            btnExportPreset.Margin = new Padding(0, 0, 6, 0);
            btnExportPreset.Click += (s, e) => ExportPreset();

            var btnImportPreset = MakeButton("Nhập", BgCard, 56, 30);
            btnImportPreset.Margin = new Padding(0, 0, 10, 0);
            btnImportPreset.Click += (s, e) => ImportPreset();

            chkAutoStart = new CheckBox
            {
                Text = "Khởi động cùng Win",
                AutoSize = true,
                ForeColor = TextMuted,
                Font = FontSmall,
                Margin = new Padding(0, 6, 0, 0),
                Checked = IsAutoStartEnabled()
            };
            chkAutoStart.CheckedChanged += (s, e) => SetAutoStartEnabled(chkAutoStart.Checked);

            rightNav.Controls.AddRange(new Control[] { cbProfile, btnExportPreset, btnImportPreset, chkAutoStart });
            navBar.Controls.Add(rightNav);
            navBar.Controls.Add(navFlow);
            navBar.Controls.Add(navBorder);

            // Bottom Status Bar
            var bottomBar = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 36,
                BackColor = BgPanel,
                Padding = new Padding(18, 8, 18, 8)
            };
            var topLine = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = BorderSubtle };
            lblError = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = TextMuted,
                UseMnemonic = false,
                Text = "Chế độ RAM-only (0x08 / 0x88): Tuyệt đối không ghi vào flash/firmware. Tắt app sẽ tự trở về mặc định của phím."
            };
            bottomBar.Controls.Add(lblError);
            bottomBar.Controls.Add(topLine);

            // Content Host
            var contentHost = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = BgDark
            };

            var page1 = new Panel { Dock = DockStyle.Fill, BackColor = BgDark };
            var page2 = new Panel { Dock = DockStyle.Fill, BackColor = BgDark, Visible = false };
            var page3 = new Panel { Dock = DockStyle.Fill, BackColor = BgDark, Visible = false };

            BuildTabSolidAndAnim(page1);
            BuildTabPerKey(page2);
            BuildTabLivePreview(page3);

            pages.AddRange(new[] { page1, page2, page3 });
            contentHost.Controls.AddRange(new Control[] { page1, page2, page3 });

            Controls.Add(contentHost);
            Controls.Add(navBar);
            Controls.Add(topBar);
            Controls.Add(bottomBar);

            previewTimer = new Timer { Interval = 16 }; // ~60 FPS Live Preview & Audio Meter
            previewTimer.Tick += (s, e) =>
            {
                if (Visible && WindowState != FormWindowState.Minimized)
                    RefreshLivePreview();
            };
            previewTimer.Start();

            mediaPollTimer = new Timer { Interval = 1500 };
            mediaPollTimer.Tick += async (s, e) => await PollMediaThumbnailAsync();
            mediaPollTimer.Start();
        }

        private void SwitchTab(int index)
        {
            for (int i = 0; i < pages.Count; i++)
            {
                pages[i].Visible = (i == index);
                if (navButtons[i] is ModernButton mb)
                {
                    mb.BaseColor = (i == index) ? Accent : BgCard;
                    mb.Invalidate();
                }
            }
        }

        private bool IsSpectrumEqualizerSelected() => cbRustAnim != null && cbRustAnim.SelectedIndex == AnimIdxEqualizer;

        private void BuildTabSolidAndAnim(Panel page)
        {
            var leftCard = MakeCard(new Point(22, 18), new Size(465, 480));
            var rightCard = MakeCard(new Point(505, 18), new Size(470, 480));

            // -------- LEFT CARD: Solid / Gradient / Colorful + Color Sync (YouTube) --------
            pnlLeftSolid = new Panel { Location = new Point(2, 2), Size = new Size(461, 476), BackColor = BgPanel };
            pnlLeftSolid.Controls.Add(MakeSectionLabel("CHỌN MÀU SẮC", new Point(20, 14)));

            btnModeSingle = MakeButton("1 Màu", Accent, 84, 28);
            btnModeSingle.Location = new Point(20, 42);
            btnModeSingle.Click += (s, e) => { if (chkColorSync != null) chkColorSync.Checked = false; SetColorMode(0); };

            btnModeGradient = MakeButton("Gradient", BgCard, 92, 28);
            btnModeGradient.Location = new Point(110, 42);
            btnModeGradient.Click += (s, e) => { if (chkColorSync != null) chkColorSync.Checked = false; SetColorMode(1); };

            chkColorSync = new CheckBox
            {
                Location = new Point(214, 45),
                Size = new Size(228, 22),
                Checked = false,
                ForeColor = Color.FromArgb(130, 220, 255),
                Font = FontSemibold9,
                Text = "Color Sync (YouTube)",
                Cursor = Cursors.Hand
            };
            chkColorSync.CheckedChanged += (s, e) =>
            {
                lblNowPlaying.Visible = chkColorSync.Checked;
                if (chkColorSync.Checked && !isLoadingSettings)
                {
                    lastMediaTitle = string.Empty;
                    _ = PollMediaThumbnailAsync();
                }
            };

            pnlColorPreview = new RoundedPanel
            {
                Location = new Point(20, 78),
                Size = new Size(46, 44),
                BackColor = solidColor1,
                CornerRadius = 8,
                BorderColor = Accent,
                Cursor = Cursors.Hand
            };
            pnlColorPreview.Click += (s, e) => SelectColorStopForEdit(1);

            pnlColorGradBar = new GradientPreviewPanel
            {
                Location = new Point(72, 82),
                Size = new Size(140, 36),
                Color1 = solidColor1,
                Color2 = solidColor2,
                Visible = false
            };

            pnlColorStop2 = new RoundedPanel
            {
                Location = new Point(218, 78),
                Size = new Size(46, 44),
                BackColor = solidColor2,
                CornerRadius = 8,
                BorderColor = BorderSubtle,
                Cursor = Cursors.Hand,
                Visible = false
            };
            pnlColorStop2.Click += (s, e) => SelectColorStopForEdit(2);

            lblHex = new Label
            {
                Location = new Point(76, 80),
                AutoSize = true,
                Font = FontMonoLarge,
                Text = "#00B4FF"
            };

            btnPickDialog = MakeButton("Bảng màu...", BgCard, 110, 28);
            btnPickDialog.Location = new Point(332, 86);
            btnPickDialog.Click += (s, e) =>
            {
                if (activeColorMode == 2) SetColorMode(0);
                var cur = (activeColorMode == 1 && activeStopEdit == 2) ? solidColor2 : solidColor1;
                using (var dlg = new ColorDialog { Color = cur, FullOpen = true })
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                        SetRgbSliders(dlg.Color);
                }
            };

            lblNowPlaying = new Label
            {
                Location = new Point(20, 126),
                Size = new Size(421, 18),
                ForeColor = Color.FromArgb(130, 220, 255),
                Font = FontSmall,
                UseMnemonic = false,
                Visible = false,
                Text = "Đang chờ phát video/nhạc trên trình duyệt..."
            };

            pnlColorPickers = new Panel
            {
                Location = new Point(0, 144),
                Size = new Size(461, 268),
                BackColor = BgPanel
            };

            (slRed, lblRedVal) = AddSliderRow(pnlColorPickers, "Red (R)", 0, 0, 255, 0, Color.FromArgb(235, 95, 95));
            (slGreen, lblGreenVal) = AddSliderRow(pnlColorPickers, "Green (G)", 54, 0, 255, 180, Color.FromArgb(75, 200, 130));
            (slBlue, lblBlueVal) = AddSliderRow(pnlColorPickers, "Blue (B)", 108, 0, 255, 255, Color.FromArgb(95, 155, 255));

            EventHandler rgbChanged = (s, e) =>
            {
                if (updatingSliders) return;
                if (activeColorMode == 2) SetColorMode(0, applyLive: false);
                var c = Color.FromArgb(slRed.Value, slGreen.Value, slBlue.Value);
                UpdateColorUiFromColor(c);

                if ((DateTime.UtcNow - lastLiveApply).TotalMilliseconds >= 35)
                {
                    lastLiveApply = DateTime.UtcNow;
                    ApplyColorLive();
                }
            };
            slRed.ValueChanged += rgbChanged;
            slGreen.ValueChanged += rgbChanged;
            slBlue.ValueChanged += rgbChanged;

            pnlColorPickers.Controls.Add(MakeMutedLabel("Màu nhanh:", new Point(20, 166)));
            Color[] presets =
            {
                Color.Red, Color.OrangeRed, Color.Gold, Color.LimeGreen,
                Color.Cyan, Color.DeepSkyBlue, Color.BlueViolet, Color.Magenta, Color.White, Color.Black
            };
            for (int i = 0; i < presets.Length; i++)
            {
                var swColor = presets[i];
                var sw = new ModernButton
                {
                    Size = new Size(36, 28),
                    Location = new Point(20 + (i % 5) * 44, 190 + (i / 5) * 34),
                    BaseColor = swColor,
                    CornerRadius = 6,
                    Text = swColor == Color.Black ? "Off" : "",
                    ForeColor = Color.Gray,
                    Font = FontQuickSwatch
                };
                sw.Click += (s, e) =>
                {
                    if (activeColorMode == 2) SetColorMode(0, applyLive: false);
                    SetRgbSliders(swColor);
                };
                pnlColorPickers.Controls.Add(sw);
            }

            // Colorful quick button placed right next to quick swatches
            var btnQuickColorful = new GradientPreviewPanel
            {
                Location = new Point(242, 190),
                Size = new Size(108, 62),
                IsRainbow = true,
                LabelText = "Colorful",
                Cursor = Cursors.Hand
            };
            btnQuickColorful.Click += (s, e) =>
            {
                if (chkColorSync != null) chkColorSync.Checked = false;
                SetColorMode(2);
            };
            pnlColorPickers.Controls.Add(btnQuickColorful);

            var btnApplySolid = MakeButton("Đặt Màu Tĩnh (Dừng Hiệu Ứng)", Accent, 421, 40);
            btnApplySolid.Location = new Point(20, 418);
            btnApplySolid.Font = FontSemibold10;
            btnApplySolid.Click += (s, e) =>
            {
                SetPlayingState(false);
                ApplyStaticColorNow();
            };

            pnlLeftSolid.Controls.AddRange(new Control[]
            {
                btnModeSingle, btnModeGradient, chkColorSync,
                pnlColorPreview, pnlColorGradBar, pnlColorStop2, lblHex, btnPickDialog,
                lblNowPlaying, pnlColorPickers, btnApplySolid
            });

            leftCard.Controls.Add(pnlLeftSolid);

            // -------- RIGHT CARD: HIỆU ỨNG ĐỘNG (RUST ENGINE) --------
            rightCard.Controls.Add(MakeSectionLabel("HIỆU ỨNG ĐỘNG (RUST ENGINE)", new Point(22, 18)));
            rightCard.Controls.Add(MakeMutedLabel("Chọn hiệu ứng:", new Point(22, 54)));
            cbRustAnim = new ModernDropdown
            {
                Location = new Point(22, 78),
                Size = new Size(424, 34)
            };
            cbRustAnim.SetItems(new[]
            {
                "1. Wave (Sóng chạy 5 hướng)",
                "2. Breathing (Nhịp thở)",
                "3. Spectrum Cycle (Đổi màu toàn phím)",
                "4. Diagonal Neon Wave (Sóng chéo)",
                "5. Center Pulse (Tỏa từ giữa)",
                "6. Twinkle (Sao lấp lánh)",
                "7. Raindrops (Mưa rơi Matrix)",
                "8. Scanner (Quét tia sáng)",
                "9. Fire (Ngọn lửa bập bùng)",
                "10. Aurora (Cực quang)",
                "11. Police Strobe (Đỏ - Xanh)",
                "12. Spectrum Equalizer (Audio Sync)",
                "13. Snowfall (Tuyết rơi xếp lớp)",
                "14. Reactive Ripple (Nhấn phím lan tỏa)",
                "15. Reactive Fade (Nhấn phím sáng tắt dần)",
                "16. Reactive Laser (Nhấn phím bắn tia)",
                "17. Cyber Matrix (Mưa số Neon)",
                "18. Heartbeat ECG (Nhịp tim ECG)",
                "19. Ocean Tide (Sóng biển dạt bờ)",
                "20. Plasma Nebula (Tinh vân Plasma)",
                "21. Lightning Storm (Sấm sét giông bão)",
                "22. Candy Carousel (Vòng quay xoáy màu)",
                "23. Meteor Shower (Mưa sao băng)",
                "24. Candlelight (Ánh nến ấm áp)",
                "25. DNA Helix (Xoắn kép DNA)",
                "26. Water Droplet (Giọt nước nhỏ xuống hồ)"
            });
            cbRustAnim.SelectedIndex = 0;

            // Normal Animation Sub-panel
            pnlRightNormalAnim = new Panel
            {
                Location = new Point(2, 120),
                Size = new Size(466, 280),
                BackColor = BgPanel
            };

            lblWaveDir = new Label
            {
                Text = "Hướng chạy LED:",
                Location = new Point(20, 12),
                AutoSize = true,
                ForeColor = TextMuted
            };
            pnlRightNormalAnim.Controls.Add(lblWaveDir);
            cbWaveDir = new ModernDropdown
            {
                Location = new Point(148, 6),
                Size = new Size(296, 30)
            };
            cbWaveDir.SetItems(new[]
            {
                "Trái → Phải",
                "Phải → Trái",
                "Trên → Dưới",
                "Dưới → Trên",
                "Từ giữa → Tỏa ra"
            });
            cbWaveDir.SelectedIndex = 0;
            cbWaveDir.SelectedIndexChanged += (s, e) =>
            {
                if (isPlaying && !IsSpectrumEqualizerSelected()) StartCurrentAnimation();
            };
            pnlRightNormalAnim.Controls.Add(cbWaveDir);

            lblLaserMode = new Label
            {
                Text = "Kiểu tia:",
                Location = new Point(20, 12),
                AutoSize = true,
                ForeColor = TextMuted,
                Visible = false
            };
            pnlRightNormalAnim.Controls.Add(lblLaserMode);
            cbLaserMode = new ModernDropdown
            {
                Location = new Point(148, 6),
                Size = new Size(296, 30),
                Visible = false
            };
            cbLaserMode.SetItems(new[]
            {
                "Tia ngang",
                "Tia dọc",
                "Tia chữ thập"
            });
            cbLaserMode.SelectedIndex = 2;
            cbLaserMode.SelectedIndexChanged += (s, e) =>
            {
                if (isPlaying && !IsSpectrumEqualizerSelected()) StartCurrentAnimation();
            };
            pnlRightNormalAnim.Controls.Add(cbLaserMode);

            (slBrightness, lblBriVal) = AddSliderRow(pnlRightNormalAnim, "Độ sáng (%)", 56, 0, 100, 85, Accent);
            slBrightness.ValueChanged += (s, e) =>
            {
                lblBriVal.Text = slBrightness.Value + "%";
                ApplyColorLive();
            };

            (slSpeed, lblSpdVal) = AddSliderRow(pnlRightNormalAnim, "Tốc độ (1 - 10)", 122, 1, 10, 5, Accent);
            slSpeed.ValueChanged += (s, e) =>
            {
                lblSpdVal.Text = slSpeed.Value.ToString();
                if (isPlaying && !IsSpectrumEqualizerSelected()) ScheduleAnimationRestart();
            };

            // Audio Sync / Spectrum Equalizer Sub-panel (only visible when Spectrum Equalizer is selected)
            pnlRightAudioEq = new Panel
            {
                Location = new Point(2, 120),
                Size = new Size(466, 280),
                BackColor = BgPanel,
                Visible = false
            };

            pnlRightAudioEq.Controls.Add(new Label
            {
                Text = "Kiểu sóng Audio:",
                Location = new Point(20, 8),
                AutoSize = true,
                ForeColor = TextMuted
            });
            cbAudioStyle = new ModernDropdown
            {
                Location = new Point(156, 2),
                Size = new Size(288, 30)
            };
            cbAudioStyle.SetItems(new[]
            {
                "Spectrum Equalizer (16-Band)",
                "Gradient VU Meter",
                "Gradient Center Pulse",
                "Gradient Beat Wave"
            });
            cbAudioStyle.SelectedIndex = 0;
            cbAudioStyle.SelectedIndexChanged += (s, e) =>
            {
                UpdateDirectionVisibility();
                if (isPlaying && IsSpectrumEqualizerSelected()) HotUpdateAudioParams();
            };

            pnlRightAudioEq.Controls.Add(new Label
            {
                Text = "Nhạy theo dải:",
                Location = new Point(20, 44),
                AutoSize = true,
                ForeColor = TextMuted
            });
            cbAudioFocus = new ModernDropdown
            {
                Location = new Point(156, 38),
                Size = new Size(288, 30)
            };
            cbAudioFocus.SetItems(new[]
            {
                "Cân bằng (Full)",
                "Bass / Trống (20–250Hz)",
                "Vocal / Giọng hát (300–3kHz)",
                "Treble / Hi-hat (3k–8kHz)"
            });
            cbAudioFocus.SelectedIndex = 0;
            cbAudioFocus.SelectedIndexChanged += (s, e) =>
            {
                RustBridge.aula_set_audio_focus((byte)Math.Max(0, cbAudioFocus.SelectedIndex));
                SaveSettings();
            };

            lblGradDir = new Label
            {
                Text = "Hướng màu:",
                Location = new Point(20, 80),
                AutoSize = true,
                ForeColor = TextMuted
            };
            pnlRightAudioEq.Controls.Add(lblGradDir);
            cbGradDir = new ModernDropdown
            {
                Location = new Point(156, 74),
                Size = new Size(288, 30)
            };
            cbGradDir.SetItems(new[]
            {
                "Trái → Phải",
                "Dưới → Trên",
                "Từ giữa tỏa ra",
                "Chéo (Trái dưới → Phải trên)"
            });
            cbGradDir.SelectedIndex = 0;
            cbGradDir.SelectedIndexChanged += (s, e) =>
            {
                if (isPlaying && IsSpectrumEqualizerSelected()) HotUpdateAudioParams();
            };

            (slAudioSens, lblAudioSensVal) = AddSliderRow(pnlRightAudioEq, "Độ nhạy Beat (1 - 10)", 112, 1, 10, 5, Accent);
            slAudioSens.ValueChanged += (s, e) =>
            {
                lblAudioSensVal.Text = slAudioSens.Value.ToString();
                if (isPlaying && IsSpectrumEqualizerSelected()) HotUpdateAudioParams();
            };

            (slAudioBri, lblAudioBriVal) = AddSliderRow(pnlRightAudioEq, "Độ sáng (%)", 166, 0, 100, 90, Accent);
            slAudioBri.ValueChanged += (s, e) =>
            {
                lblAudioBriVal.Text = slAudioBri.Value + "%";
                if (isPlaying && IsSpectrumEqualizerSelected()) HotUpdateAudioParams();
            };

            pnlRightAudioEq.Controls.Add(MakeMutedLabel("Mức âm thanh (Live Audio Level):", new Point(20, 222)));
            audioMeter = new AudioMeterControl
            {
                Location = new Point(20, 244),
                Size = new Size(424, 20),
                Color1 = solidColor1,
                Color2 = solidColor2
            };

            pnlRightAudioEq.Controls.AddRange(new Control[] { cbAudioStyle, cbAudioFocus, cbGradDir, audioMeter });

            cbRustAnim.SelectedIndexChanged += (s, e) =>
            {
                bool eqMode = IsSpectrumEqualizerSelected();
                pnlRightNormalAnim.Visible = !eqMode;
                pnlRightAudioEq.Visible = eqMode;
                UpdateDirectionVisibility();
                if (isPlaying) StartCurrentAnimation();
            };
            UpdateDirectionVisibility();

            btnPlayPause = MakeButton("▶  Áp dụng / Chạy ngay", AccentGreen, 286, 46);
            btnPlayPause.Location = new Point(22, 412);
            btnPlayPause.Font = FontSemibold10;
            btnPlayPause.Click += (s, e) =>
            {
                if (!CanTriggerAction(220)) return;
                if (isPlaying)
                {
                    RustBridge.aula_stop_animation();
                    SetPlayingState(false);
                    SetInfo("Đã tạm dừng hiệu ứng động (Pause).");
                }
                else
                {
                    StartCurrentAnimation();
                }
            };

            btnStopEffect = MakeButton("■  Ngắt", Color.FromArgb(185, 62, 68), 126, 46);
            btnStopEffect.Location = new Point(320, 412);
            btnStopEffect.Font = FontSemibold10;
            btnStopEffect.Click += (s, e) => StopAllLighting("Đã ngắt hiệu ứng và tắt LED.");

            rightCard.Controls.AddRange(new Control[] { cbRustAnim, pnlRightNormalAnim, pnlRightAudioEq, btnPlayPause, btnStopEffect });

            page.Controls.Add(leftCard);
            page.Controls.Add(rightCard);
        }

        private void StopAllLighting(string infoMessage)
        {
            RustBridge.aula_stop_animation();
            SetPlayingState(false);
            if (RustBridge.aula_get_connection_mode() != (int)ConnectionMode.Disconnected)
                RustBridge.aula_set_solid_color(0, 0, 0);
            activeRunMode = "none";
            SaveSettings();
            SetInfo(infoMessage);
        }

        private void HotUpdateAudioParams()
        {
            if (!isAudioStreamActive)
            {
                StartCurrentAnimation();
                return;
            }
            int sIdx = Math.Max(0, Math.Min(3, cbAudioStyle.SelectedIndex));
            RustBridge.aula_update_audio_params(
                AudioStyleMap[sIdx],
                (byte)Math.Max(0, cbGradDir.SelectedIndex),
                activeColorMode,
                (byte)slAudioSens.Value,
                (byte)slAudioBri.Value,
                solidColor1.R, solidColor1.G, solidColor1.B,
                solidColor2.R, solidColor2.G, solidColor2.B
            );
            SaveSettings();
        }

        private void StartCurrentAnimation()
        {
            welcomeTimer?.Stop();
            if (IsSpectrumEqualizerSelected())
            {
                int sIdx = Math.Max(0, Math.Min(3, cbAudioStyle.SelectedIndex));
                byte style = AudioStyleMap[sIdx];
                byte gradDir = (byte)Math.Max(0, cbGradDir.SelectedIndex);
                int res = RustBridge.aula_start_audio_gradient(
                    style,
                    gradDir,
                    activeColorMode,
                    (byte)slAudioSens.Value,
                    (byte)slAudioBri.Value,
                    solidColor1.R, solidColor1.G, solidColor1.B,
                    solidColor2.R, solidColor2.G, solidColor2.B
                );
                if (res == 0)
                {
                    isAudioStreamActive = true;
                    SetPlayingState(true);
                    activeRunMode = "effect";
                    SaveSettings();
                    SetInfo($"Đang phát: {cbAudioStyle.SelectedItem} ({cbGradDir.SelectedItem})");
                }
                else
                {
                    isAudioStreamActive = false;
                    SetPlayingState(false);
                    CheckResult(res, string.Empty);
                }
                return;
            }

            isAudioStreamActive = false;
            byte animId = (byte)(cbRustAnim.SelectedIndex + 1);
            byte waveDir = animId == (AnimIdxLaser + 1)
                ? (byte)Math.Max(0, cbLaserMode.SelectedIndex)
                : (byte)Math.Max(0, cbWaveDir.SelectedIndex);
            int animRes = RustBridge.aula_start_effect_ex(
                animId,
                activeColorMode,
                waveDir,
                (byte)slSpeed.Value,
                (byte)slBrightness.Value,
                solidColor1.R, solidColor1.G, solidColor1.B,
                solidColor2.R, solidColor2.G, solidColor2.B
            );
            if (animRes == 0)
            {
                SetPlayingState(true);
                activeRunMode = "effect";
                SaveSettings();
                SetInfo($"Đang phát: {cbRustAnim.SelectedItem}");
            }
            else
            {
                SetPlayingState(false);
                CheckResult(animRes, string.Empty);
            }
        }

        private void SetColorMode(byte mode, bool applyLive = true)
        {
            activeColorMode = mode;
            btnModeSingle.BaseColor = mode == 0 ? Accent : BgCard;
            btnModeGradient.BaseColor = mode == 1 ? Accent : BgCard;
            btnModeSingle.Invalidate();
            btnModeGradient.Invalidate();

            bool isColorful = (mode == 2);
            pnlColorPreview.Visible = !isColorful;
            pnlColorStop2.Visible = (mode == 1);

            if (isColorful)
            {
                pnlColorGradBar.IsRainbow = true;
                pnlColorGradBar.Visible = true;
                pnlColorGradBar.Location = new Point(20, 82);
                pnlColorGradBar.Size = new Size(300, 36);
                lblHex.Visible = false;
            }
            else
            {
                pnlColorGradBar.IsRainbow = false;
                pnlColorGradBar.Color1 = solidColor1;
                pnlColorGradBar.Color2 = solidColor2;
                pnlColorGradBar.Visible = (mode == 1);
                pnlColorGradBar.Location = new Point(72, 82);
                pnlColorGradBar.Size = new Size(140, 36);
                lblHex.Visible = (mode == 0);
                lblHex.Location = new Point(76, 80);
                var cur = (mode == 1 && activeStopEdit == 2) ? solidColor2 : solidColor1;
                lblHex.Text = $"#{cur.R:X2}{cur.G:X2}{cur.B:X2}";
            }
            SyncAudioMeterColors();
            pnlColorGradBar.Invalidate();
            UpdateDirectionVisibility();
            if (applyLive) ApplyColorLive();
        }

        private void SyncAudioMeterColors()
        {
            if (audioMeter == null) return;
            if (activeColorMode == 2)
            {
                audioMeter.Color1 = Color.Magenta;
                audioMeter.Color2 = Color.Cyan;
            }
            else if (activeColorMode == 1)
            {
                audioMeter.Color1 = solidColor1;
                audioMeter.Color2 = solidColor2;
            }
            else
            {
                audioMeter.Color1 = solidColor1;
                audioMeter.Color2 = solidColor1;
            }
            audioMeter.Invalidate();
        }

        private void UpdateDirectionVisibility()
        {
            if (cbRustAnim != null && lblWaveDir != null && cbWaveDir != null)
            {
                int idx = cbRustAnim.SelectedIndex;
                // Wave (0), Diagonal Neon Wave (3), Center Pulse (4), Scanner (7), Ocean Tide (18), Candy Carousel (21)
                bool showWaveDir = (idx == 0 || idx == 3 || idx == 4 || idx == 7 || idx == 18 || idx == 21);
                lblWaveDir.Visible = showWaveDir;
                cbWaveDir.Visible = showWaveDir;

                bool showLaserMode = (idx == AnimIdxLaser);
                if (lblLaserMode != null) lblLaserMode.Visible = showLaserMode;
                if (cbLaserMode != null) cbLaserMode.Visible = showLaserMode;
            }
            if (cbAudioStyle != null && lblGradDir != null && cbGradDir != null)
            {
                // Gradient Beat Wave (3) and Single-Color mode (0) do not use gradient direction
                bool showGradDir = cbAudioStyle.SelectedIndex != 3 && activeColorMode != 0;
                lblGradDir.Visible = showGradDir;
                cbGradDir.Visible = showGradDir;
            }
        }

        private void SelectColorStopForEdit(int stop)
        {
            activeStopEdit = stop;
            ((RoundedPanel)pnlColorPreview).BorderColor = stop == 1 ? Accent : BorderSubtle;
            ((RoundedPanel)pnlColorStop2).BorderColor = stop == 2 ? Accent : BorderSubtle;
            pnlColorPreview.Invalidate();
            pnlColorStop2.Invalidate();
            SetRgbSliders(stop == 2 ? solidColor2 : solidColor1, applyLive: false);
        }

        private void ApplyColorLive()
        {
            if (RustBridge.aula_get_connection_mode() == (int)ConnectionMode.Disconnected) return;
            if (welcomeTimer != null && welcomeTimer.Enabled) return;
            if (isPlaying)
            {
                if (isAudioStreamActive && IsSpectrumEqualizerSelected()) HotUpdateAudioParams();
                else ScheduleAnimationRestart();
            }
            else if (!IsSpectrumEqualizerSelected())
            {
                ApplyStaticColorNow();
            }
        }

        private void ApplyStaticColorNow()
        {
            welcomeTimer?.Stop();
            int bri = slBrightness != null ? slBrightness.Value : 100;
            int res = RustBridge.aula_set_static_ex(
                activeColorMode,
                (byte)bri,
                solidColor1.R, solidColor1.G, solidColor1.B,
                solidColor2.R, solidColor2.G, solidColor2.B
            );
            if (res == 0)
            {
                activeRunMode = "static";
                SaveSettings();
            }
            string label = activeColorMode == 0
                ? $"#{solidColor1.R:X2}{solidColor1.G:X2}{solidColor1.B:X2}"
                : (activeColorMode == 1 ? "Gradient" : "Colorful");
            CheckResult(res, $"Đã áp dụng màu: {label}");
        }

        private void SetPlayingState(bool playing)
        {
            isPlaying = playing;
            if (!playing) isAudioStreamActive = false;
            if (btnPlayPause == null) return;
            if (playing)
            {
                btnPlayPause.Text = "⏸  Pause Hiệu Ứng";
                btnPlayPause.BaseColor = AccentPause;
            }
            else
            {
                btnPlayPause.Text = "▶  Áp dụng / Chạy ngay";
                btnPlayPause.BaseColor = AccentGreen;
            }
            btnPlayPause.Invalidate();
        }

        private void BuildTabPerKey(Panel page)
        {
            var topTools = MakeCard(new Point(22, 16), new Size(954, 124));

            cbActiveLayer = new ModernDropdown
            {
                Location = new Point(14, 11),
                Size = new Size(146, 30)
            };
            cbActiveLayer.SetItems(new[]
            {
                "Lớp 1 (Ưu tiên)",
                "Lớp 2",
                "Lớp 3",
                "Lớp 4 (Nền)"
            });
            cbActiveLayer.SelectedIndex = 0;
            cbActiveLayer.SelectedIndexChanged += (s, e) =>
            {
                activeLayer = Math.Max(0, cbActiveLayer.SelectedIndex);
                SyncLayerControlsFromState();
                RefreshLayerKeyVisuals();
            };

            topTools.Controls.Add(MakeMutedLabel("Cọ:", new Point(168, 17)));
            pnlBrushPreview = new RoundedPanel
            {
                Location = new Point(194, 11),
                Size = new Size(32, 30),
                BackColor = activeBrushColor,
                CornerRadius = 6,
                BorderColor = BorderSubtle,
                Cursor = Cursors.Hand
            };
            pnlBrushPreview.Click += (s, e) => PickBrushColor();

            var btnFillAll = MakeButton("Tô lớp", BgCard, 70, 30);
            btnFillAll.Location = new Point(234, 11);
            btnFillAll.Click += (s, e) =>
            {
                foreach (var kb in keyButtons)
                    layerColors[activeLayer, kb.LedIndex] = activeBrushColor;
                RefreshLayerKeyVisuals();
            };

            var btnClearAll = MakeButton("Xóa lớp", BgCard, 74, 30);
            btnClearAll.Location = new Point(310, 11);
            btnClearAll.Click += (s, e) =>
            {
                for (int i = 0; i < 96; i++)
                    layerColors[activeLayer, i] = Color.Black;
                RefreshLayerKeyVisuals();
            };

            cbKeyLayout = new ModernDropdown
            {
                Location = new Point(392, 11),
                Size = new Size(192, 30)
            };
            cbKeyLayout.SetItems(new[]
            {
                "Layout: 75% ANSI + Knob",
                "Layout: 65% Compact",
                "Layout: 60% Standard",
                "Layout: TKL 80%"
            });
            cbKeyLayout.SelectedIndex = 0;
            cbKeyLayout.SelectedIndexChanged += (s, e) =>
            {
                activeLayoutIndex = Math.Max(0, cbKeyLayout.SelectedIndex);
                RebuildAllKeyboards();
            };

            btnSendPerKey = MakeButton("▶  Áp dụng / Chạy", AccentGreen, 164, 32);
            btnSendPerKey.Location = new Point(668, 10);
            btnSendPerKey.Font = FontSemibold95;
            btnSendPerKey.Click += (s, e) => SendPerKeyColors();

            var btnStopPerKey = MakeButton("■  Ngắt", Color.FromArgb(185, 62, 68), 96, 32);
            btnStopPerKey.Location = new Point(840, 10);
            btnStopPerKey.Font = FontSemibold95;
            btnStopPerKey.Click += (s, e) => StopAllLighting("Đã ngắt hiệu ứng Per-Key.");

            // Row 2: Per-Layer Effect + Per-Layer Motion + Speed
            topTools.Controls.Add(MakeMutedLabel("Hiệu ứng:", new Point(14, 54)));
            cbLayerEffect = new ModernDropdown
            {
                Location = new Point(84, 48),
                Size = new Size(176, 30)
            };
            cbLayerEffect.SetItems(new[]
            {
                "Đứng yên",
                "Breath (Fade In/Out)",
                "Fade In (Sáng dần)",
                "Fade Out (Tắt dần)",
                "Nhấp nháy (Blink)",
                "Rainbow (Cầu vồng)",
                "Twinkle (Lấp lánh)",
                "Strobe (Chớp nhanh)",
                "Heartbeat (Nhịp tim)",
                "Glitch (Nhiễu Cyber)"
            });
            cbLayerEffect.SelectedIndex = 0;
            cbLayerEffect.SelectedIndexChanged += (s, e) =>
            {
                if (!syncingLayerUi) layerEffects[activeLayer] = (byte)Math.Max(0, cbLayerEffect.SelectedIndex);
            };

            topTools.Controls.Add(MakeMutedLabel("Chuyển động:", new Point(270, 54)));
            cbLayerMotion = new ModernDropdown
            {
                Location = new Point(366, 48),
                Size = new Size(192, 30)
            };
            cbLayerMotion.SetItems(new[]
            {
                "Đứng yên tại chỗ",
                "Chạy: Trái → Phải",
                "Chạy: Phải → Trái",
                "Chạy: Trên → Dưới",
                "Chạy: Dưới → Trên",
                "Scanner (Quét vệt sáng)",
                "Ping-Pong (Dội 2 đầu)",
                "Đổ mưa (Rơi theo cột)"
            });
            cbLayerMotion.SelectedIndex = 0;
            cbLayerMotion.SelectedIndexChanged += (s, e) =>
            {
                if (!syncingLayerUi) layerMotions[activeLayer] = (byte)Math.Max(0, cbLayerMotion.SelectedIndex);
            };

            topTools.Controls.Add(MakeMutedLabel("Tốc độ:", new Point(568, 54)));
            lblPerKeySpdVal = new Label
            {
                Text = "5",
                Location = new Point(774, 54),
                Size = new Size(28, 20),
                TextAlign = ContentAlignment.MiddleRight,
                ForeColor = Accent,
                Font = FontMono
            };
            slPerKeySpeed = new ModernSlider
            {
                Location = new Point(622, 51),
                Size = new Size(150, 24),
                Minimum = 1,
                Maximum = 10,
                Value = 5,
                AccentColor = Accent
            };
            slPerKeySpeed.ValueChanged += (s, e) =>
            {
                lblPerKeySpdVal.Text = slPerKeySpeed.Value.ToString();
                if (!syncingLayerUi) layerSpeeds[activeLayer] = (byte)slPerKeySpeed.Value;
            };

            topTools.Controls.Add(MakeMutedLabel("Chuột phải: xóa phím", new Point(810, 54)));

            // Row 3: Layer schedule mode, execution order (first -> last), and time interval
            topTools.Controls.Add(MakeMutedLabel("Kiểu chạy:", new Point(14, 90)));
            cbLayerSchedule = new ModernDropdown
            {
                Location = new Point(84, 85),
                Size = new Size(176, 28)
            };
            cbLayerSchedule.SetItems(new[]
            {
                "Chồng lớp cùng lúc",
                "Tuần tự từng lớp",
                "Vào nối tiếp (Giữ lớp)"
            });
            cbLayerSchedule.SelectedIndex = 0;
            cbLayerSchedule.SelectedIndexChanged += (s, e) =>
            {
                if (syncingLayerUi) return;
                layerScheduleMode = (byte)Math.Max(0, Math.Min(2, cbLayerSchedule.SelectedIndex));
                UpdateLayerScheduleLabelColor();
                SaveSettings();
                if (activeRunMode == "perkey") SendPerKeyColors();
            };
            topTools.Controls.Add(cbLayerSchedule);

            topTools.Controls.Add(MakeMutedLabel("Trước → sau:", new Point(270, 90)));
            for (int slot = 0; slot < LayerCount; slot++)
            {
                int slotIdx = slot;
                var cbSlot = new ModernDropdown
                {
                    Location = new Point(366 + slot * 57, 85),
                    Size = new Size(53, 28)
                };
                cbSlot.SetItems(new[] { "L1", "L2", "L3", "L4" });
                cbSlot.SelectedIndex = slot;
                cbSlot.SelectedIndexChanged += (s, e) => OnLayerOrderSlotChanged(slotIdx);
                cbLayerOrderSlots[slot] = cbSlot;
                topTools.Controls.Add(cbSlot);
            }

            topTools.Controls.Add(MakeMutedLabel("Giãn cách:", new Point(602, 90)));
            lblLayerIntervalVal = new Label
            {
                Text = FormatIntervalSeconds(layerIntervalHalfSec),
                Location = new Point(868, 90),
                Size = new Size(64, 20),
                TextAlign = ContentAlignment.MiddleRight,
                ForeColor = TextMuted,
                Font = FontMono
            };
            slLayerInterval = new ModernSlider
            {
                Location = new Point(674, 87),
                Size = new Size(190, 24),
                Minimum = 1,
                Maximum = 30,
                Value = layerIntervalHalfSec,
                AccentColor = Accent
            };
            slLayerInterval.ValueChanged += (s, e) =>
            {
                layerIntervalHalfSec = slLayerInterval.Value;
                lblLayerIntervalVal.Text = FormatIntervalSeconds(layerIntervalHalfSec);
                if (!syncingLayerUi)
                {
                    SaveSettings();
                    if (activeRunMode == "perkey" && layerScheduleMode != 0) SendPerKeyColors();
                }
            };
            topTools.Controls.Add(slLayerInterval);
            topTools.Controls.Add(lblLayerIntervalVal);

            topTools.Controls.AddRange(new Control[]
            {
                cbActiveLayer, pnlBrushPreview, btnFillAll, btnClearAll, cbKeyLayout,
                btnSendPerKey, btnStopPerKey, cbLayerEffect, cbLayerMotion, slPerKeySpeed, lblPerKeySpdVal
            });

            kbBoardHost = MakeCard(new Point(22, 148), new Size(954, 348));
            BuildKeyboardForLayout(kbBoardHost, 24, 17, keyButtons, true, activeLayoutIndex);
            RefreshLayerKeyVisuals();

            page.Controls.Add(topTools);
            page.Controls.Add(kbBoardHost);
        }

        private static string FormatIntervalSeconds(int halfSec) => $"{(halfSec * 0.5):0.0}s";

        private void UpdateLayerScheduleLabelColor()
        {
            if (lblLayerIntervalVal != null)
                lblLayerIntervalVal.ForeColor = layerScheduleMode == 0 ? TextMuted : Accent;
        }

        private void OnLayerOrderSlotChanged(int changedSlot)
        {
            if (syncingLayerUi) return;
            byte chosen = (byte)Math.Max(0, Math.Min(LayerCount - 1, cbLayerOrderSlots[changedSlot].SelectedIndex));
            byte prev = layerOrder[changedSlot];
            if (chosen == prev) return;

            int otherSlot = Array.IndexOf(layerOrder, chosen);
            layerOrder[changedSlot] = chosen;
            if (otherSlot >= 0 && otherSlot != changedSlot)
            {
                layerOrder[otherSlot] = prev;
                syncingLayerUi = true;
                cbLayerOrderSlots[otherSlot].SelectedIndex = prev;
                syncingLayerUi = false;
            }
            RefreshLayerKeyVisuals();
            SaveSettings();
            if (activeRunMode == "perkey") SendPerKeyColors();
        }

        private void SyncLayerControlsFromState()
        {
            syncingLayerUi = true;
            cbLayerEffect.SelectedIndex = layerEffects[activeLayer];
            cbLayerMotion.SelectedIndex = layerMotions[activeLayer];
            slPerKeySpeed.Value = layerSpeeds[activeLayer];
            lblPerKeySpdVal.Text = layerSpeeds[activeLayer].ToString();
            if (cbLayerSchedule != null) cbLayerSchedule.SelectedIndex = Math.Min(2, (int)layerScheduleMode);
            for (int slot = 0; slot < LayerCount; slot++)
            {
                if (cbLayerOrderSlots[slot] != null)
                    cbLayerOrderSlots[slot].SelectedIndex = layerOrder[slot];
            }
            if (slLayerInterval != null) slLayerInterval.Value = Math.Max(1, Math.Min(30, layerIntervalHalfSec));
            if (lblLayerIntervalVal != null) lblLayerIntervalVal.Text = FormatIntervalSeconds(layerIntervalHalfSec);
            UpdateLayerScheduleLabelColor();
            syncingLayerUi = false;
        }

        private static bool IsKeyLit(Color c) => c.R != 0 || c.G != 0 || c.B != 0;

        private void RefreshLayerKeyVisuals()
        {
            foreach (var kb in keyButtons)
            {
                int idx = kb.LedIndex;
                Color curCol = layerColors[activeLayer, idx];
                if (IsKeyLit(curCol))
                {
                    kb.KeyColor = curCol;
                    kb.LayerBadge = $"L{activeLayer + 1}";
                    kb.IsDimmedOtherLayer = false;
                }
                else
                {
                    // Show highest-priority other layer owning this key (dimmed) according to layerOrder
                    int owner = -1;
                    foreach (int l in layerOrder)
                    {
                        if (IsKeyLit(layerColors[l, idx])) { owner = l; break; }
                    }
                    if (owner >= 0)
                    {
                        Color oc = layerColors[owner, idx];
                        kb.KeyColor = Color.FromArgb(oc.R / 2, oc.G / 2, oc.B / 2);
                        kb.LayerBadge = $"L{owner + 1}";
                        kb.IsDimmedOtherLayer = true;
                    }
                    else
                    {
                        kb.KeyColor = Color.Black;
                        kb.LayerBadge = string.Empty;
                        kb.IsDimmedOtherLayer = false;
                    }
                }
            }
        }

        private static void DisposeChildren(Control container)
        {
            while (container.Controls.Count > 0)
            {
                var child = container.Controls[0];
                container.Controls.RemoveAt(0);
                child.Dispose();
            }
        }

        private void RebuildAllKeyboards()
        {
            if (kbBoardHost != null)
            {
                DisposeChildren(kbBoardHost);
                keyButtons.Clear();
                BuildKeyboardForLayout(kbBoardHost, 24, 17, keyButtons, true, activeLayoutIndex);
                RefreshLayerKeyVisuals();
            }
            if (previewBoardHost != null)
            {
                DisposeChildren(previewBoardHost);
                previewKeys.Clear();
                BuildKeyboardForLayout(previewBoardHost, 24, 64, previewKeys, false, activeLayoutIndex);
            }
        }

        private void PickBrushColor()
        {
            using (var dlg = new ColorDialog { Color = activeBrushColor, FullOpen = true })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    activeBrushColor = dlg.Color;
                    pnlBrushPreview.BackColor = activeBrushColor;
                }
            }
        }

        private void BuildTabLivePreview(Panel page)
        {
            previewBoardHost = MakeCard(new Point(22, 18), new Size(954, 477));
            BuildKeyboardForLayout(previewBoardHost, 24, 64, previewKeys, false, activeLayoutIndex);
            page.Controls.Add(previewBoardHost);
        }

        private void ApplyGradientColors(Color c1, Color c2)
        {
            solidColor1 = c1;
            solidColor2 = c2;
            pnlColorPreview.BackColor = c1;
            pnlColorStop2.BackColor = c2;
            SetColorMode(1, applyLive: false);
            SetRgbSliders(activeStopEdit == 2 ? c2 : c1, applyLive: true);
        }

        private static Bitmap CropThumbnailBorders(Bitmap src)
        {
            int w = src.Width;
            int h = src.Height;
            if (w < 16 || h < 16) return new Bitmap(src);

            bool IsUniformLine(int count, Func<int, Color> pixelAt, double threshold)
            {
                long sr = 0, sg = 0, sb = 0;
                int samples = 0;
                int step = Math.Max(1, count / 32);
                for (int i = 0; i < count; i += step)
                {
                    var p = pixelAt(i);
                    sr += p.R; sg += p.G; sb += p.B;
                    samples++;
                }
                if (samples == 0) return false;
                double mr = (double)sr / samples, mg = (double)sg / samples, mb = (double)sb / samples;
                double diff = 0;
                for (int i = 0; i < count; i += step)
                {
                    var p = pixelAt(i);
                    diff += Math.Abs(p.R - mr) + Math.Abs(p.G - mg) + Math.Abs(p.B - mb);
                }
                return (diff / samples) < threshold;
            }

            int top = 0;
            while (top < h / 3 && IsUniformLine(w, x => src.GetPixel(x, top), 16.0)) top++;
            int bottom = h - 1;
            while (bottom > (h * 2) / 3 && IsUniformLine(w, x => src.GetPixel(x, bottom), 16.0)) bottom--;
            if (bottom - top < h / 3) { top = 0; bottom = h - 1; }

            int lineH = bottom - top + 1;
            int left = 0;
            while (left < w / 3 && IsUniformLine(lineH, i => src.GetPixel(left, top + i), 18.0)) left++;
            int right = w - 1;
            while (right > (w * 2) / 3 && IsUniformLine(lineH, i => src.GetPixel(right, top + i), 18.0)) right--;
            if (right - left < w / 3) { left = 0; right = w - 1; }

            int cropW = right - left + 1;
            int cropH = bottom - top + 1;
            if (cropW <= 0 || cropH <= 0 || (left == 0 && top == 0 && cropW == w && cropH == h))
                return new Bitmap(src);

            var rect = new Rectangle(left, top, cropW, cropH);
            return src.Clone(rect, src.PixelFormat);
        }

        private static (Color c1, Color c2) ExtractGradientFromBitmap(Bitmap bmp)
        {
            // Quantize into 12 hue buckets + saturation weighting to pick 2 vibrant distinct colors
            var buckets = new (double weight, double r, double g, double b)[12];
            int stepX = Math.Max(1, bmp.Width / 48);
            int stepY = Math.Max(1, bmp.Height / 36);

            for (int y = 0; y < bmp.Height; y += stepY)
            {
                for (int x = 0; x < bmp.Width; x += stepX)
                {
                    Color p = bmp.GetPixel(x, y);
                    float sat = p.GetSaturation();
                    float bri = p.GetBrightness();
                    if (bri < 0.12f || bri > 0.94f || sat < 0.2f) continue;

                    int bIdx = Math.Min(11, (int)(p.GetHue() / 30f));
                    double w = sat * (0.4 + bri);
                    buckets[bIdx].weight += w;
                    buckets[bIdx].r += p.R * w;
                    buckets[bIdx].g += p.G * w;
                    buckets[bIdx].b += p.B * w;
                }
            }

            int best1 = -1;
            double maxW1 = -1;
            for (int i = 0; i < 12; i++)
            {
                if (buckets[i].weight > maxW1)
                {
                    maxW1 = buckets[i].weight;
                    best1 = i;
                }
            }

            if (best1 < 0 || maxW1 <= 0)
                return (Color.FromArgb(255, 60, 130), Color.FromArgb(40, 180, 255));

            int best2 = -1;
            double maxW2 = -1;
            for (int i = 0; i < 12; i++)
            {
                int dist = Math.Min(Math.Abs(i - best1), 12 - Math.Abs(i - best1));
                if (dist < 2) continue; // Ensure distinct hue for gradient
                if (buckets[i].weight > maxW2)
                {
                    maxW2 = buckets[i].weight;
                    best2 = i;
                }
            }

            Color c1 = Color.FromArgb(
                (int)(buckets[best1].r / buckets[best1].weight),
                (int)(buckets[best1].g / buckets[best1].weight),
                (int)(buckets[best1].b / buckets[best1].weight));

            Color c2;
            if (best2 >= 0 && maxW2 > 0)
            {
                c2 = Color.FromArgb(
                    (int)(buckets[best2].r / buckets[best2].weight),
                    (int)(buckets[best2].g / buckets[best2].weight),
                    (int)(buckets[best2].b / buckets[best2].weight));
            }
            else
            {
                c2 = Color.FromArgb(
                    Math.Min(255, c1.B + 40),
                    Math.Min(255, c1.R + 40),
                    Math.Min(255, c1.G + 40));
            }
            return (c1, c2);
        }

        private async Task PollMediaThumbnailAsync()
        {
            if (chkColorSync == null || !chkColorSync.Checked || isPollingMedia) return;
            if (welcomeTimer != null && welcomeTimer.Enabled) return;
            isPollingMedia = true;
            try
            {
                var result = await Task.Run(() =>
                {
                    bool ok = RustBridge.PollNowPlaying(out string title, out byte[] bytes);
                    return (ok, title, bytes);
                });

                if (welcomeTimer != null && welcomeTimer.Enabled) return;

                if (!result.ok)
                {
                    if (!string.IsNullOrEmpty(lastMediaTitle))
                    {
                        lastMediaTitle = string.Empty;
                        lblNowPlaying.Text = "Chưa phát video/nhạc trên trình duyệt...";
                    }
                    return;
                }

                if (result.title == lastMediaTitle) return;

                lastMediaTitle = result.title;
                lblNowPlaying.Text = "♫ " + result.title;

                if (result.bytes.Length > 0)
                {
                    using (var ms = new MemoryStream(result.bytes))
                    using (var rawBmp = new Bitmap(ms))
                    using (var bmp = CropThumbnailBorders(rawBmp))
                    {
                        var (c1, c2) = ExtractGradientFromBitmap(bmp);
                        ApplyGradientColors(c1, c2);
                        SetInfo($"Color Sync (YouTube): {result.title}");
                    }
                }
            }
            catch
            {
                // Ignore transient SMTC read errors
            }
            finally
            {
                isPollingMedia = false;
            }
        }

        private void RefreshLivePreview()
        {
            if (audioMeter != null)
            {
                audioMeter.Level = (isPlaying && IsSpectrumEqualizerSelected())
                    ? RustBridge.aula_get_audio_level()
                    : 0f;
            }

            if (pages.Count > 2 && !pages[2].Visible) return;
            if (RustBridge.aula_get_connection_mode() == (int)ConnectionMode.Disconnected) return;
            int count = RustBridge.aula_get_frame_buffer(frameBuf, 96);
            if (count <= 0) return;

            for (int i = 0; i < previewKeys.Count; i++)
            {
                int idx = previewKeys[i].LedIndex;
                if (idx >= 0 && idx < count)
                {
                    var c = Color.FromArgb(frameBuf[idx * 3], frameBuf[idx * 3 + 1], frameBuf[idx * 3 + 2]);
                    if (previewKeys[i].KeyColor != c)
                        previewKeys[i].KeyColor = c;
                }
            }
        }

        private void BuildKeyboardForLayout(Panel container, int startX, int startY, List<KeyCapControl> targetList, bool interactive, int layoutIdx)
        {
            float uStep = layoutIdx == 3 ? 47.5f : 53f;
            int keyH = interactive ? 47 : 49;
            const int gap = 4;
            float totalUnits = layoutIdx == 3 ? 18.25f : (layoutIdx == 0 ? 16.5f : (layoutIdx == 1 ? 16.0f : 15.0f));
            int rowCount = (layoutIdx == 1 || layoutIdx == 2) ? 5 : 6;
            int bezelOffsetX = startX + (int)((900 - totalUnits * uStep) / 2) - 10;
            if (layoutIdx == 0 || layoutIdx == 3) bezelOffsetX = startX - 10;
            int bezelY = rowCount == 5 ? startY + 24 : startY - 10;

            var bezel = new RoundedPanel
            {
                Location = new Point(bezelOffsetX, bezelY),
                Size = new Size((int)Math.Ceiling(totalUnits * uStep) + 16, rowCount * (keyH + gap) + 16),
                BackColor = Color.FromArgb(18, 20, 26),
                CornerRadius = 12,
                BorderColor = Color.FromArgb(62, 66, 82)
            };
            container.Controls.Add(bezel);

            var keys = new List<(int row, float x, float w, string text, int colIdx, bool isKnob)>();

            if (layoutIdx == 0 || layoutIdx == 3)
            {
                keys.Add((0, 0.00f, 1.00f, "Esc", 0, false));
                keys.Add((0, 1.50f, 1.00f, "F1", 1, false)); keys.Add((0, 2.50f, 1.00f, "F2", 2, false));
                keys.Add((0, 3.50f, 1.00f, "F3", 3, false)); keys.Add((0, 4.50f, 1.00f, "F4", 4, false));
                keys.Add((0, 5.75f, 1.00f, "F5", 5, false)); keys.Add((0, 6.75f, 1.00f, "F6", 6, false));
                keys.Add((0, 7.75f, 1.00f, "F7", 7, false)); keys.Add((0, 8.75f, 1.00f, "F8", 8, false));
                keys.Add((0, 10.00f, 1.00f, "F9", 9, false)); keys.Add((0, 11.00f, 1.00f, "F10", 10, false));
                keys.Add((0, 12.00f, 1.00f, "F11", 11, false)); keys.Add((0, 13.00f, 1.00f, "F12", 12, false));
                if (layoutIdx == 0)
                {
                    keys.Add((0, 14.25f, 1.00f, "Del", 13, false));
                    keys.Add((0, 15.50f, 1.00f, "Knob", 15, true));
                }
                else
                {
                    keys.Add((0, 15.25f, 1.00f, "Prt", 13, false));
                    keys.Add((0, 16.25f, 1.00f, "Scr", 14, false));
                    keys.Add((0, 17.25f, 1.00f, "Pau", 15, false));
                }
            }

            int rOff = (layoutIdx == 1 || layoutIdx == 2) ? 0 : 1;

            string numFirst = (layoutIdx == 1 || layoutIdx == 2) ? "Esc" : "`";
            keys.Add((rOff, 0.00f, 1.00f, numFirst, 0, false));
            string[] nums = { "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=" };
            for (int i = 0; i < nums.Length; i++) keys.Add((rOff, 1.00f + i, 1.00f, nums[i], i + 1, false));
            keys.Add((rOff, 13.00f, 2.00f, "Backspace", 13, false));
            if (layoutIdx == 0) keys.Add((rOff, 15.50f, 1.00f, "Home", 15, false));
            else if (layoutIdx == 1) keys.Add((rOff, 15.00f, 1.00f, "Del", 15, false));
            else if (layoutIdx == 3)
            {
                keys.Add((rOff, 15.25f, 1.00f, "Ins", 13, false));
                keys.Add((rOff, 16.25f, 1.00f, "Hom", 14, false));
                keys.Add((rOff, 17.25f, 1.00f, "PgU", 15, false));
            }

            keys.Add((rOff + 1, 0.00f, 1.50f, "Tab", 0, false));
            string[] qrow = { "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P", "[", "]" };
            for (int i = 0; i < qrow.Length; i++) keys.Add((rOff + 1, 1.50f + i, 1.00f, qrow[i], i + 1, false));
            keys.Add((rOff + 1, 13.50f, 1.50f, "\\", 13, false));
            if (layoutIdx == 0) keys.Add((rOff + 1, 15.50f, 1.00f, "PgUp", 15, false));
            else if (layoutIdx == 1) keys.Add((rOff + 1, 15.00f, 1.00f, "PgU", 15, false));
            else if (layoutIdx == 3)
            {
                keys.Add((rOff + 1, 15.25f, 1.00f, "Del", 13, false));
                keys.Add((rOff + 1, 16.25f, 1.00f, "End", 14, false));
                keys.Add((rOff + 1, 17.25f, 1.00f, "PgD", 15, false));
            }

            keys.Add((rOff + 2, 0.00f, 1.75f, "Caps", 0, false));
            string[] arow = { "A", "S", "D", "F", "G", "H", "J", "K", "L", ";", "'" };
            for (int i = 0; i < arow.Length; i++) keys.Add((rOff + 2, 1.75f + i, 1.00f, arow[i], i + 1, false));
            keys.Add((rOff + 2, 12.75f, 2.25f, "Enter", 13, false));
            if (layoutIdx == 0) keys.Add((rOff + 2, 15.50f, 1.00f, "PgDn", 15, false));
            else if (layoutIdx == 1) keys.Add((rOff + 2, 15.00f, 1.00f, "PgD", 15, false));

            keys.Add((rOff + 3, 0.00f, 2.25f, "Shift", 0, false));
            string[] zrow = { "Z", "X", "C", "V", "B", "N", "M", ",", ".", "/" };
            for (int i = 0; i < zrow.Length; i++) keys.Add((rOff + 3, 2.25f + i, 1.00f, zrow[i], i + 1, false));
            if (layoutIdx == 2)
            {
                keys.Add((rOff + 3, 12.25f, 2.75f, "Shift", 13, false));
            }
            else if (layoutIdx == 3)
            {
                keys.Add((rOff + 3, 12.25f, 2.75f, "Shift", 13, false));
                keys.Add((rOff + 3, 16.25f, 1.00f, "↑", 14, false));
            }
            else
            {
                keys.Add((rOff + 3, 12.25f, 1.75f, "Shift", 12, false));
                if (layoutIdx == 0)
                {
                    keys.Add((rOff + 3, 14.25f, 1.00f, "↑", 14, false));
                    keys.Add((rOff + 3, 15.50f, 1.00f, "End", 15, false));
                }
                else
                {
                    keys.Add((rOff + 3, 14.00f, 1.00f, "↑", 14, false));
                    keys.Add((rOff + 3, 15.00f, 1.00f, "End", 15, false));
                }
            }

            keys.Add((rOff + 4, 0.00f, 1.25f, "Ctrl", 0, false));
            keys.Add((rOff + 4, 1.25f, 1.25f, "Win", 1, false));
            keys.Add((rOff + 4, 2.50f, 1.25f, "Alt", 2, false));
            keys.Add((rOff + 4, 3.75f, 6.25f, "Space", 6, false));
            if (layoutIdx == 2 || layoutIdx == 3)
            {
                keys.Add((rOff + 4, 10.00f, 1.25f, "Alt", 10, false));
                keys.Add((rOff + 4, 11.25f, 1.25f, "Fn", 11, false));
                keys.Add((rOff + 4, 12.50f, 1.25f, "Menu", 12, false));
                keys.Add((rOff + 4, 13.75f, 1.25f, "Ctrl", 13, false));
                if (layoutIdx == 3)
                {
                    keys.Add((rOff + 4, 15.25f, 1.00f, "←", 13, false));
                    keys.Add((rOff + 4, 16.25f, 1.00f, "↓", 14, false));
                    keys.Add((rOff + 4, 17.25f, 1.00f, "→", 15, false));
                }
            }
            else if (layoutIdx == 1)
            {
                keys.Add((rOff + 4, 10.00f, 1.00f, "Alt", 10, false));
                keys.Add((rOff + 4, 11.00f, 1.00f, "Fn", 11, false));
                keys.Add((rOff + 4, 12.00f, 1.00f, "Ctrl", 12, false));
                keys.Add((rOff + 4, 13.00f, 1.00f, "←", 13, false));
                keys.Add((rOff + 4, 14.00f, 1.00f, "↓", 14, false));
                keys.Add((rOff + 4, 15.00f, 1.00f, "→", 15, false));
            }
            else
            {
                keys.Add((rOff + 4, 10.00f, 1.00f, "Alt", 10, false));
                keys.Add((rOff + 4, 11.00f, 1.00f, "Fn", 11, false));
                keys.Add((rOff + 4, 12.00f, 1.00f, "Ctrl", 12, false));
                keys.Add((rOff + 4, 13.25f, 1.00f, "←", 13, false));
                keys.Add((rOff + 4, 14.25f, 1.00f, "↓", 14, false));
                keys.Add((rOff + 4, 15.25f, 1.00f, "→", 15, false));
            }

            foreach (var k in keys)
            {
                int ledIdx = Math.Min(95, k.colIdx * 6 + k.row);
                var cap = new KeyCapControl
                {
                    Text = k.text,
                    LedIndex = ledIdx,
                    IsKnob = k.isKnob,
                    KeyColor = Color.Black,
                    Location = new Point(10 + (int)Math.Round(k.x * uStep), 10 + k.row * (keyH + gap)),
                    Size = new Size((int)Math.Round(k.w * uStep) - gap, keyH)
                };
                if (interactive)
                {
                    cap.MouseDown += (s, e) =>
                    {
                        bool erase = (e.Button == MouseButtons.Right);
                        layerColors[activeLayer, cap.LedIndex] = erase ? Color.Black : activeBrushColor;
                        RefreshLayerKeyVisuals();
                    };
                }
                else
                {
                    cap.Cursor = Cursors.Hand;
                    cap.MouseDown += (s, e) =>
                    {
                        if (cbRustAnim == null) return;
                        int animIdx = cbRustAnim.SelectedIndex;
                        if (animIdx == AnimIdxSnowfall)
                            RustBridge.aula_snow_clear_key(cap.LedIndex);
                        else if (animIdx >= AnimIdxReactiveStart && animIdx <= AnimIdxReactiveEnd)
                            RustBridge.aula_trigger_reactive_key(cap.LedIndex);
                    };
                }
                targetList.Add(cap);
                bezel.Controls.Add(cap);
            }
        }

        private void SendPerKeyColors()
        {
            welcomeTimer?.Stop();
            SetPlayingState(false);
            const int keysPerLayer = 96;
            byte[] payload = new byte[LayerCount * keysPerLayer * 3];
            // Only export visible keys on the active layout per layer so unused matrix slots stay black
            for (int l = 0; l < LayerCount; l++)
            {
                foreach (var kb in keyButtons)
                {
                    int i = kb.LedIndex;
                    if (i >= 0 && i < keysPerLayer)
                    {
                        Color c = layerColors[l, i];
                        int off = (l * keysPerLayer + i) * 3;
                        payload[off] = c.R;
                        payload[off + 1] = c.G;
                        payload[off + 2] = c.B;
                    }
                }
            }
            uint intervalMs = (uint)(Math.Max(1, layerIntervalHalfSec) * 500);
            int res = RustBridge.aula_start_multi_layers(
                payload, LayerCount, keysPerLayer,
                layerEffects, layerMotions, layerSpeeds,
                layerOrder, layerScheduleMode, intervalMs);
            if (res == 0)
            {
                activeRunMode = "perkey";
                SaveSettings();
            }
            string orderText = $"L{layerOrder[0] + 1}→L{layerOrder[1] + 1}→L{layerOrder[2] + 1}→L{layerOrder[3] + 1}";
            string msg = layerScheduleMode == 1
                ? $"Đang chạy tuần tự từng lớp ({orderText}), mỗi lớp {FormatIntervalSeconds(layerIntervalHalfSec)}!"
                : layerScheduleMode == 2
                    ? $"Đang chạy vào nối tiếp ({orderText}), cách nhau {FormatIntervalSeconds(layerIntervalHalfSec)}!"
                    : $"Đã áp dụng 4 lớp Per-Key (Ưu tiên: {orderText})!";
            CheckResult(res, msg);
        }

        private static string ColorToHex(Color c) => $"{c.R:X2}{c.G:X2}{c.B:X2}";

        private static Color HexToColor(string hex, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex) || hex.Length != 6) return fallback;
            if (int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out int rgb))
            {
                int r = (rgb >> 16) & 0xFF, g = (rgb >> 8) & 0xFF, b = rgb & 0xFF;
                return (r == 0 && g == 0 && b == 0) ? Color.Black : Color.FromArgb(r, g, b);
            }
            return fallback;
        }

        private const string AutoStartRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

        private static bool IsAutoStartEnabled()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(AutoStartRegPath, false))
                {
                    return key?.GetValue("KahoiiKDesign") != null;
                }
            }
            catch { return false; }
        }

        private void SetAutoStartEnabled(bool enable)
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(AutoStartRegPath, true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        key.SetValue("KahoiiKDesign", $"\"{Application.ExecutablePath}\" --minimized");
                        SetInfo("Đã bật tự khởi động cùng Windows (ẩn dưới khay hệ thống).");
                    }
                    else
                    {
                        key.DeleteValue("KahoiiKDesign", false);
                        SetInfo("Đã tắt tự khởi động cùng Windows.");
                    }
                }
            }
            catch (Exception ex)
            {
                SetError($"Không thể cập nhật khởi động cùng Windows: {ex.Message}");
            }
        }

        private void SwitchProfile(int newIdx)
        {
            if (isLoadingSettings || newIdx < 0 || newIdx > 3 || newIdx == activeProfileIndex) return;
            SaveSettings();
            activeProfileIndex = newIdx;
            try
            {
                Directory.CreateDirectory(AppDataDir);
                File.WriteAllText(Path.Combine(AppDataDir, "active_profile.txt"), activeProfileIndex.ToString());
            }
            catch { }

            string path = GetProfilePath(activeProfileIndex);
            if (File.Exists(path))
            {
                LoadPresetFromFile(path);
                SetInfo($"Đã chuyển sang {cbProfile.SelectedItem}.");
            }
            else
            {
                SavePresetToFile(path);
                SetInfo($"Đã tạo {cbProfile.SelectedItem} từ cấu hình hiện tại.");
            }
        }

        private void ExportPreset()
        {
            using (var dlg = new SaveFileDialog
            {
                Title = "Xuất Preset Kahoii K Design",
                Filter = "Kahoii Preset (*.ini)|*.ini|All files (*.*)|*.*",
                FileName = $"KahoiiPreset_{DateTime.Now:yyyyMMdd}.ini"
            })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    SavePresetToFile(dlg.FileName);
                    SetInfo($"Đã xuất preset: {Path.GetFileName(dlg.FileName)}");
                }
            }
        }

        private void ImportPreset()
        {
            using (var dlg = new OpenFileDialog
            {
                Title = "Nhập Preset Kahoii K Design",
                Filter = "Kahoii Preset (*.ini)|*.ini|All files (*.*)|*.*"
            })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    LoadPresetFromFile(dlg.FileName);
                    SaveSettings();
                    SetInfo($"Đã nhập preset: {Path.GetFileName(dlg.FileName)}");
                }
            }
        }

        private void SaveSettings() => SavePresetToFile(GetProfilePath(activeProfileIndex));

        private void SavePresetToFile(string filePath)
        {
            if (isLoadingSettings) return;
            try
            {
                string dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                var lines = new List<string>
                {
                    $"RunMode={activeRunMode}",
                    $"UseMock={(RustBridge.aula_get_connection_mode() == (int)ConnectionMode.VirtualMock ? 1 : 0)}",
                    $"ColorMode={activeColorMode}",
                    $"Color1={ColorToHex(solidColor1)}",
                    $"Color2={ColorToHex(solidColor2)}",
                    $"ColorSync={(chkColorSync != null && chkColorSync.Checked ? 1 : 0)}",
                    $"Brightness={(slBrightness != null ? slBrightness.Value : 100)}",
                    $"Speed={(slSpeed != null ? slSpeed.Value : 5)}",
                    $"AnimIndex={(cbRustAnim != null ? cbRustAnim.SelectedIndex : 0)}",
                    $"WaveDirIndex={(cbWaveDir != null ? cbWaveDir.SelectedIndex : 0)}",
                    $"LaserModeIndex={(cbLaserMode != null ? cbLaserMode.SelectedIndex : 2)}",
                    $"AudioStyleIndex={(cbAudioStyle != null ? cbAudioStyle.SelectedIndex : 0)}",
                    $"AudioFocusIndex={(cbAudioFocus != null ? cbAudioFocus.SelectedIndex : 0)}",
                    $"GradDirIndex={(cbGradDir != null ? cbGradDir.SelectedIndex : 0)}",
                    $"AudioSens={(slAudioSens != null ? slAudioSens.Value : 70)}",
                    $"AudioBri={(slAudioBri != null ? slAudioBri.Value : 100)}",
                    $"LayoutIndex={activeLayoutIndex}",
                    $"ActiveLayer={activeLayer}",
                    $"BrushColor={ColorToHex(activeBrushColor)}",
                    $"LayerEffects={string.Join(",", layerEffects)}",
                    $"LayerMotions={string.Join(",", layerMotions)}",
                    $"LayerSpeeds={string.Join(",", layerSpeeds)}",
                    $"LayerOrder={string.Join(",", layerOrder)}",
                    $"LayerScheduleMode={layerScheduleMode}",
                    $"LayerIntervalHalfSec={layerIntervalHalfSec}"
                };

                for (int l = 0; l < LayerCount; l++)
                {
                    var row = new string[96];
                    for (int i = 0; i < 96; i++) row[i] = ColorToHex(layerColors[l, i]);
                    lines.Add($"LayerColors{l}={string.Join(",", row)}");
                }

                File.WriteAllLines(filePath, lines);
            }
            catch { }
        }

        private void LoadSettings(bool startMinimized = false)
        {
            try
            {
                string profFile = Path.Combine(AppDataDir, "active_profile.txt");
                if (File.Exists(profFile) && int.TryParse(File.ReadAllText(profFile).Trim(), out int idx))
                    activeProfileIndex = Math.Max(0, Math.Min(3, idx));
            }
            catch { }

            if (cbProfile != null)
            {
                isLoadingSettings = true;
                cbProfile.SelectedIndex = activeProfileIndex;
                isLoadingSettings = false;
            }
            LoadPresetFromFile(GetProfilePath(activeProfileIndex), applyNow: startMinimized);
            if (activeRunMode != "perkey") activeRunMode = "effect";

            if (!startMinimized && RustBridge.aula_get_connection_mode() != (int)ConnectionMode.Disconnected)
            {
                if (RustBridge.aula_play_welcome_smiley() == 0)
                {
                    SetInfo("Kahoii K Design — Xin chào!");
                    welcomeTimer?.Stop();
                    welcomeTimer?.Dispose();
                    welcomeTimer = new Timer { Interval = 5050 };
                    welcomeTimer.Tick += (s, e) =>
                    {
                        welcomeTimer.Stop();
                        ApplyActiveRunMode();
                    };
                    welcomeTimer.Start();
                }
            }
        }

        private void ApplyActiveRunMode()
        {
            if (RustBridge.aula_get_connection_mode() == (int)ConnectionMode.Disconnected) return;
            if (activeRunMode == "static") ApplyStaticColorNow();
            else if (activeRunMode == "effect") StartCurrentAnimation();
            else if (activeRunMode == "perkey") SendPerKeyColors();
            else RustBridge.aula_stop_animation();
        }

        private void LoadPresetFromFile(string filePath, bool applyNow = true)
        {
            if (!File.Exists(filePath)) return;
            isLoadingSettings = true;
            bool useMock = false;
            try
            {
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string raw in File.ReadAllLines(filePath))
                {
                    int eq = raw.IndexOf('=');
                    if (eq > 0) map[raw.Substring(0, eq).Trim()] = raw.Substring(eq + 1).Trim();
                }

                int GetInt(string key, int def, int min, int max) =>
                    map.TryGetValue(key, out string v) && int.TryParse(v, out int n)
                        ? Math.Max(min, Math.Min(max, n))
                        : def;

                if (map.TryGetValue("RunMode", out string rm)) activeRunMode = rm;
                useMock = GetInt("UseMock", 0, 0, 1) == 1;

                if (map.TryGetValue("Color1", out string c1)) solidColor1 = HexToColor(c1, solidColor1);
                if (map.TryGetValue("Color2", out string c2)) solidColor2 = HexToColor(c2, solidColor2);
                byte cm = (byte)GetInt("ColorMode", 0, 0, 2);

                if (slBrightness != null) slBrightness.Value = GetInt("Brightness", 85, 0, 100);
                if (slSpeed != null) slSpeed.Value = GetInt("Speed", 5, 1, 10);
                if (cbWaveDir != null) cbWaveDir.SelectedIndex = GetInt("WaveDirIndex", 0, 0, MaxWaveDirIdx);
                if (cbLaserMode != null) cbLaserMode.SelectedIndex = GetInt("LaserModeIndex", 2, 0, 2);
                if (cbAudioStyle != null) cbAudioStyle.SelectedIndex = GetInt("AudioStyleIndex", 0, 0, 3);
                if (cbAudioFocus != null)
                {
                    cbAudioFocus.SelectedIndex = GetInt("AudioFocusIndex", 0, 0, 3);
                    RustBridge.aula_set_audio_focus((byte)cbAudioFocus.SelectedIndex);
                }
                if (cbGradDir != null) cbGradDir.SelectedIndex = GetInt("GradDirIndex", 0, 0, 3);
                if (slAudioSens != null) slAudioSens.Value = GetInt("AudioSens", 70, 1, 100);
                if (slAudioBri != null) slAudioBri.Value = GetInt("AudioBri", 100, 0, 100);
                if (cbRustAnim != null) cbRustAnim.SelectedIndex = GetInt("AnimIndex", 0, 0, MaxAnimIdx);
                if (chkColorSync != null) chkColorSync.Checked = GetInt("ColorSync", 0, 0, 1) == 1;

                SetColorMode(cm, applyLive: false);
                if (pnlColorStop2 != null) pnlColorStop2.BackColor = solidColor2;
                SetRgbSliders(solidColor1, applyLive: false);

                activeLayoutIndex = GetInt("LayoutIndex", 0, 0, 3);
                if (cbKeyLayout != null) cbKeyLayout.SelectedIndex = activeLayoutIndex;

                if (map.TryGetValue("BrushColor", out string bc)) activeBrushColor = HexToColor(bc, activeBrushColor);
                if (pnlBrushPreview != null) pnlBrushPreview.BackColor = activeBrushColor;

                if (map.TryGetValue("LayerEffects", out string le))
                {
                    var parts = le.Split(',');
                    for (int l = 0; l < Math.Min(LayerCount, parts.Length); l++)
                        if (byte.TryParse(parts[l], out byte val)) layerEffects[l] = Math.Min((byte)9, val);
                }
                if (map.TryGetValue("LayerMotions", out string lm))
                {
                    var parts = lm.Split(',');
                    for (int l = 0; l < Math.Min(LayerCount, parts.Length); l++)
                        if (byte.TryParse(parts[l], out byte val)) layerMotions[l] = Math.Min((byte)7, val);
                }
                if (map.TryGetValue("LayerSpeeds", out string ls))
                {
                    var parts = ls.Split(',');
                    for (int l = 0; l < Math.Min(LayerCount, parts.Length); l++)
                        if (byte.TryParse(parts[l], out byte val)) layerSpeeds[l] = Math.Max((byte)1, Math.Min((byte)10, val));
                }
                if (map.TryGetValue("LayerOrder", out string lo))
                {
                    var parts = lo.Split(',');
                    var parsed = new List<byte>();
                    for (int s = 0; s < parts.Length && parsed.Count < LayerCount; s++)
                    {
                        if (byte.TryParse(parts[s], out byte val) && val < LayerCount && !parsed.Contains(val))
                            parsed.Add(val);
                    }
                    for (byte l = 0; l < LayerCount; l++)
                        if (!parsed.Contains(l)) parsed.Add(l);
                    for (int s = 0; s < LayerCount; s++) layerOrder[s] = parsed[s];
                }
                layerScheduleMode = (byte)GetInt("LayerScheduleMode", 0, 0, 2);
                layerIntervalHalfSec = GetInt("LayerIntervalHalfSec", 4, 1, 30);
                for (int l = 0; l < LayerCount; l++)
                {
                    if (map.TryGetValue($"LayerColors{l}", out string lc))
                    {
                        var parts = lc.Split(',');
                        for (int i = 0; i < Math.Min(96, parts.Length); i++)
                            layerColors[l, i] = HexToColor(parts[i], Color.Black);
                    }
                }

                activeLayer = GetInt("ActiveLayer", 0, 0, LayerCount - 1);
                if (cbActiveLayer != null) cbActiveLayer.SelectedIndex = activeLayer;
                SyncLayerControlsFromState();
                RefreshLayerKeyVisuals();
            }
            catch { }
            finally
            {
                isLoadingSettings = false;
            }

            if (RustBridge.aula_get_connection_mode() == (int)ConnectionMode.Disconnected && useMock)
            {
                RustBridge.aula_connect_virtual();
                UpdateConnectionStatus();
            }

            if (applyNow) ApplyActiveRunMode();
        }

        private void UpdateColorUiFromColor(Color c)
        {
            if (activeColorMode == 1 && activeStopEdit == 2)
            {
                solidColor2 = c;
                pnlColorStop2.BackColor = c;
            }
            else
            {
                solidColor1 = c;
                pnlColorPreview.BackColor = c;
            }
            pnlColorGradBar.Color1 = solidColor1;
            pnlColorGradBar.Color2 = solidColor2;
            pnlColorGradBar.Invalidate();
            lblHex.Text = activeColorMode == 2 ? "Colorful (Đa sắc)" : $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            lblRedVal.Text = c.R.ToString();
            lblGreenVal.Text = c.G.ToString();
            lblBlueVal.Text = c.B.ToString();
            activeBrushColor = c;
            if (pnlBrushPreview != null) pnlBrushPreview.BackColor = c;
        }

        private void SetRgbSliders(Color c, bool applyLive = true)
        {
            updatingSliders = true;
            slRed.Value = c.R;
            slGreen.Value = c.G;
            slBlue.Value = c.B;
            updatingSliders = false;

            UpdateColorUiFromColor(c);
            SyncAudioMeterColors();
            if (applyLive) ApplyColorLive();
        }

        private void TryConnect()
        {
            SetPlayingState(false);
            int res = RustBridge.aula_connect();
            UpdateConnectionStatus();
            if (res <= 0)
            {
                string err = RustBridge.GetLastError();
                if (!string.IsNullOrEmpty(err)) SetError(err);
            }
            else if (res == (int)ConnectionMode.UnsupportedMock)
            {
                string err = RustBridge.GetLastError();
                SetError(string.IsNullOrEmpty(err) ? "Bàn phím chưa được hỗ trợ — đang chạy Giả lập." : err);
            }
            else
            {
                SetInfo($"Đã kết nối: {RustBridge.GetDeviceName()}");
            }

            CheckAndWarnVendorConflict(showPopup: IsHandleCreated);
        }

        private bool CheckAndWarnVendorConflict(bool showPopup)
        {
            string proc = RustBridge.CheckVendorConflict();
            if (string.IsNullOrEmpty(proc))
            {
                lastConflictWarnedProc = null;
                return false;
            }

            string msg = $"Xung đột: App hãng ({proc}) đang chạy nền! Hãy tắt hẳn {proc} (kể cả dưới khay hệ thống) để tránh xung đột LED.";
            SetError(msg);
            if (showPopup && !isShowingConflictPopup && !string.Equals(lastConflictWarnedProc, proc, StringComparison.OrdinalIgnoreCase))
            {
                lastConflictWarnedProc = proc;
                if (Visible && !IsDisposed)
                {
                    isShowingConflictPopup = true;
                    try
                    {
                        MessageBox.Show(this, msg, $"{AppBrandName} — Cảnh báo xung đột", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    finally
                    {
                        isShowingConflictPopup = false;
                    }
                }
                else
                {
                    trayIcon?.ShowBalloonTip(4000, $"{AppBrandName} — Cảnh báo xung đột", msg, ToolTipIcon.Warning);
                }
            }
            return true;
        }

        private void UpdateConnectionStatus()
        {
            var mode = (ConnectionMode)RustBridge.aula_get_connection_mode();
            string devName = RustBridge.GetDeviceName();
            Text = $"{AppBrandName} - {devName}";

            switch (mode)
            {
                case ConnectionMode.Wired:
                    lblStatus.Text = $"● {devName}";
                    lblStatus.ForeColor = Color.FromArgb(80, 220, 120);
                    break;
                case ConnectionMode.Wireless24G:
                    lblStatus.Text = $"● {devName}";
                    lblStatus.ForeColor = Color.FromArgb(80, 200, 255);
                    break;
                case ConnectionMode.VirtualMock:
                    lblStatus.Text = $"● {devName}";
                    lblStatus.ForeColor = Color.FromArgb(185, 145, 255);
                    break;
                case ConnectionMode.UnsupportedMock:
                    lblStatus.Text = $"● {devName}";
                    lblStatus.ForeColor = Color.FromArgb(255, 185, 70);
                    break;
                default:
                    lblStatus.Text = "● Chưa kết nối";
                    lblStatus.ForeColor = Color.FromArgb(245, 160, 70);
                    break;
            }
        }

        private static string ExtractJsonString(string json, string key)
        {
            var m = System.Text.RegularExpressions.Regex.Match(
                json, $"\"{key}\"\\s*:\\s*\"([^\"]+)\"");
            return m.Success ? m.Groups[1].Value : null;
        }

        private async Task CheckForUpdatesAsync()
        {
            try
            {
                await Task.Delay(2500);
                if (IsDisposed) return;

                string json = await Task.Run(() =>
                {
                    System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
                    using (var wc = new System.Net.WebClient())
                    {
                        wc.Headers.Add("User-Agent", "KahoiiKDesign-Updater");
                        wc.Encoding = System.Text.Encoding.UTF8;
                        return wc.DownloadString("https://api.github.com/repos/Iiwa-San/KahoiiKDesign/releases/latest");
                    }
                });

                string tag = ExtractJsonString(json, "tag_name");
                string htmlUrl = ExtractJsonString(json, "html_url") ?? "https://github.com/Iiwa-San/KahoiiKDesign/releases";
                if (string.IsNullOrWhiteSpace(tag)) return;

                var vCur = Assembly.GetExecutingAssembly().GetName().Version;
                var curNorm = new Version(vCur.Major, vCur.Minor, Math.Max(0, vCur.Build));
                if (!Version.TryParse(tag.TrimStart('v', 'V'), out Version latestVer)) return;
                var latNorm = new Version(latestVer.Major, latestVer.Minor, Math.Max(0, latestVer.Build));
                if (latNorm <= curNorm) return;

                var dlMatch = System.Text.RegularExpressions.Regex.Match(
                    json, "\"browser_download_url\"\\s*:\\s*\"([^\"]*KahoiiKDesign\\.exe)\"");
                string exeUrl = dlMatch.Success ? dlMatch.Groups[1].Value : null;

                if (IsDisposed) return;
                var ans = MessageBox.Show(
                    this,
                    $"Đã có phiên bản mới {tag} (hiện tại v{curNorm}).\nBạn có muốn tải và tự cập nhật ngay không?",
                    $"{AppBrandName} — Cập nhật mới",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information);
                if (ans != DialogResult.Yes) return;

                if (string.IsNullOrEmpty(exeUrl))
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(htmlUrl) { UseShellExecute = true });
                    return;
                }

                await DownloadAndApplyUpdateAsync(exeUrl, htmlUrl, tag);
            }
            catch { }
        }

        private async Task DownloadAndApplyUpdateAsync(string exeUrl, string fallbackUrl, string tag)
        {
            try
            {
                SetInfo($"Đang tải bản cập nhật {tag}...");
                string curExe = Application.ExecutablePath;
                string newExe = curExe + ".new";

                await Task.Run(() =>
                {
                    System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
                    using (var wc = new System.Net.WebClient())
                    {
                        wc.Headers.Add("User-Agent", "KahoiiKDesign-Updater");
                        wc.DownloadFile(exeUrl, newExe);
                    }
                });

                string cmd = $"/c ping -n 2 127.0.0.1 >nul & move /y \"{newExe}\" \"{curExe}\" & start \"\" \"{curExe}\"";
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", cmd)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
                Close();
            }
            catch
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(fallbackUrl) { UseShellExecute = true }); }
                catch { }
            }
        }

        private void CheckResult(int code, string okMsg)
        {
            if (code == 0) SetInfo(okMsg);
            else
            {
                string err = RustBridge.GetLastError();
                string msg = string.IsNullOrEmpty(err) ? "Thao tác thất bại." : err;
                SetError(msg);
                if (code == -2)
                {
                    lastConflictWarnedProc = RustBridge.CheckVendorConflict() ?? lastConflictWarnedProc;
                    MessageBox.Show(this, msg, $"{AppBrandName} — Cảnh báo xung đột", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private void SetInfo(string msg)
        {
            lblError.ForeColor = Color.FromArgb(140, 220, 160);
            lblError.Text = msg;
        }

        private void SetError(string msg)
        {
            lblError.ForeColor = Color.FromArgb(255, 115, 115);
            lblError.Text = msg;
        }

        private void ShowHidDiagnostics()
        {
            string list = RustBridge.ListHidDevices();
            using (var dlg = new Form
            {
                Text = "Danh sách thiết bị HID đang kết nối",
                Size = new Size(760, 480),
                StartPosition = FormStartPosition.CenterParent,
                BackColor = BgDark,
                ForeColor = TextPrimary
            })
            {
                using (var dlgFont = new Font("Consolas", 9.5f))
                using (var tb = new TextBox
                {
                    Dock = DockStyle.Fill,
                    Multiline = true,
                    ReadOnly = true,
                    ScrollBars = ScrollBars.Both,
                    WordWrap = false,
                    BackColor = BgPanel,
                    ForeColor = TextPrimary,
                    Font = dlgFont,
                    Text = string.IsNullOrWhiteSpace(list) ? "(Không tìm thấy thiết bị HID nào)" : list
                })
                {
                    dlg.Controls.Add(tb);
                    dlg.ShowDialog(this);
                }
            }
        }

        // Modern UI Helpers
        private static RoundedPanel MakeCard(Point loc, Size size) => new RoundedPanel
        {
            Location = loc,
            Size = size,
            BackColor = BgPanel,
            CornerRadius = 12,
            BorderColor = BorderSubtle
        };

        private static Label MakeSectionLabel(string text, Point loc) => new Label
        {
            Text = text,
            Location = loc,
            AutoSize = true,
            UseMnemonic = false,
            Font = FontSemibold10,
            ForeColor = TextPrimary
        };

        private static Label MakeMutedLabel(string text, Point loc) => new Label
        {
            Text = text,
            Location = loc,
            AutoSize = true,
            ForeColor = TextMuted,
            UseMnemonic = false
        };

        private static ModernButton MakeButton(string text, Color bg, int w, int h) => new ModernButton
        {
            Text = text,
            Size = new Size(w, h),
            BaseColor = bg,
            ForeColor = TextPrimary,
            CornerRadius = 8
        };

        private static (ModernSlider bar, Label val) AddSliderRow(
            Control parent, string title, int y, int min, int max, int initial, Color accentColor)
        {
            var lblTitle = new Label
            {
                Text = title,
                Location = new Point(22, y),
                AutoSize = true,
                ForeColor = TextMuted
            };
            var lblVal = new Label
            {
                Text = initial.ToString(),
                Location = new Point(parent.Width - 74, y),
                Size = new Size(52, 20),
                TextAlign = ContentAlignment.MiddleRight,
                ForeColor = accentColor,
                Font = FontMono
            };
            var slider = new ModernSlider
            {
                Location = new Point(20, y + 22),
                Size = new Size(parent.Width - 42, 24),
                Minimum = min,
                Maximum = max,
                Value = initial,
                AccentColor = accentColor
            };
            parent.Controls.AddRange(new Control[] { lblTitle, lblVal, slider });
            return (slider, lblVal);
        }

        private static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            int d = Math.Max(1, radius * 2);
            var path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private class RoundedPanel : Panel
        {
            public int CornerRadius { get; set; } = 10;
            public Color BorderColor { get; set; } = BorderSubtle;

            public RoundedPanel()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            }

            protected override void OnPaintBackground(PaintEventArgs e) { }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.Clear(GetOpaqueParentColor(this));
                var rect = new Rectangle(0, 0, Width - 1, Height - 1);
                using (var path = RoundedRect(rect, CornerRadius))
                using (var bg = new SolidBrush(BackColor))
                using (var pen = new Pen(BorderColor, 1f))
                {
                    e.Graphics.FillPath(bg, path);
                    e.Graphics.DrawPath(pen, path);
                }
            }
        }

        private static Color GetOpaqueParentColor(Control c)
        {
            Control p = c?.Parent;
            while (p != null && p.BackColor.A < 255) p = p.Parent;
            return p != null ? p.BackColor : BgPanel;
        }

        private sealed class ModernButton : Button
        {
            private Color baseColor = Accent;
            private bool hovered;
            public int CornerRadius { get; set; } = 8;
            public Color BaseColor
            {
                get => baseColor;
                set { baseColor = value; Invalidate(); }
            }

            public ModernButton()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                Cursor = Cursors.Hand;
            }

            protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.Clear(GetOpaqueParentColor(this));

                Color fill = !Enabled
                    ? Color.FromArgb(42, 46, 58)
                    : hovered
                        ? Color.FromArgb(Math.Min(255, baseColor.R + 18), Math.Min(255, baseColor.G + 18), Math.Min(255, baseColor.B + 18))
                        : baseColor;

                var rect = new Rectangle(0, 0, Width - 1, Height - 1);
                using (var path = RoundedRect(rect, CornerRadius))
                using (var brush = new SolidBrush(fill))
                {
                    e.Graphics.FillPath(brush, path);
                }

                TextRenderer.DrawText(e.Graphics, Text, Font, rect, Enabled ? ForeColor : TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        private sealed class ModernSlider : Control
        {
            private int min = 0;
            private int max = 100;
            private int val = 50;
            private bool dragging;

            public int Minimum { get => min; set { min = value; Invalidate(); } }
            public int Maximum { get => max; set { max = value; Invalidate(); } }
            public Color AccentColor { get; set; } = Accent;
            public event EventHandler ValueChanged;

            public int Value
            {
                get => val;
                set
                {
                    int clamped = Math.Max(min, Math.Min(max, value));
                    if (clamped != val)
                    {
                        val = clamped;
                        Invalidate();
                        ValueChanged?.Invoke(this, EventArgs.Empty);
                    }
                }
            }

            public ModernSlider()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
                Cursor = Cursors.Hand;
            }

            private void UpdateFromX(int x)
            {
                const int pad = 9;
                float usable = Math.Max(1, Width - pad * 2);
                float ratio = Math.Max(0f, Math.Min(1f, (x - pad) / usable));
                Value = min + (int)Math.Round(ratio * (max - min));
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) { dragging = true; UpdateFromX(e.X); }
                base.OnMouseDown(e);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (dragging) UpdateFromX(e.X);
                base.OnMouseMove(e);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                dragging = false;
                base.OnMouseUp(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.Clear(BgPanel);
                const int pad = 9;
                int trackY = Height / 2 - 3;
                int trackW = Width - pad * 2;
                float ratio = (max > min) ? (float)(val - min) / (max - min) : 0f;
                int fillW = (int)(trackW * ratio);

                using (var bg = new SolidBrush(Color.FromArgb(48, 52, 66)))
                using (var bgPath = RoundedRect(new Rectangle(pad, trackY, trackW, 6), 3))
                    e.Graphics.FillPath(bg, bgPath);

                if (fillW > 3)
                {
                    using (var fg = new SolidBrush(AccentColor))
                    using (var fgPath = RoundedRect(new Rectangle(pad, trackY, fillW, 6), 3))
                        e.Graphics.FillPath(fg, fgPath);
                }

                int thumbX = pad + fillW - 7;
                int thumbY = Height / 2 - 7;
                using (var thumb = new SolidBrush(Color.White))
                using (var ring = new Pen(AccentColor, 2f))
                {
                    e.Graphics.FillEllipse(thumb, thumbX, thumbY, 14, 14);
                    e.Graphics.DrawEllipse(ring, thumbX, thumbY, 14, 14);
                }
            }
        }

        private sealed class GradientPreviewPanel : Control
        {
            public Color Color1 { get; set; } = Color.Magenta;
            public Color Color2 { get; set; } = Color.Cyan;
            public bool IsRainbow { get; set; }
            public string LabelText { get; set; }

            public GradientPreviewPanel()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.Clear(BgPanel);
                var rect = new Rectangle(0, 0, Width - 1, Height - 1);
                using (var path = RoundedRect(rect, 8))
                using (var grad = new LinearGradientBrush(rect, Color1, Color2, 0f))
                using (var pen = new Pen(BorderSubtle, 1f))
                {
                    if (IsRainbow)
                    {
                        var cb = new ColorBlend
                        {
                            Colors = new[] { Color.Red, Color.Yellow, Color.Lime, Color.Cyan, Color.DodgerBlue, Color.Magenta },
                            Positions = new[] { 0f, 0.2f, 0.4f, 0.6f, 0.8f, 1f }
                        };
                        grad.InterpolationColors = cb;
                    }
                    e.Graphics.FillPath(grad, path);
                    e.Graphics.DrawPath(pen, path);
                }

                if (!string.IsNullOrEmpty(LabelText))
                {
                    TextRenderer.DrawText(e.Graphics, LabelText, FontSemibold95, rect, Color.White,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
            }
        }

        private sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
        {
            public DarkMenuRenderer() : base(new DarkColorTable()) { }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = TextPrimary;
                base.OnRenderItemText(e);
            }
        }

        private sealed class DarkColorTable : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => BgCard;
            public override Color MenuBorder => BorderSubtle;
            public override Color MenuItemBorder => Accent;
            public override Color MenuItemSelected => Color.FromArgb(52, 58, 76);
            public override Color ImageMarginGradientBegin => BgCard;
            public override Color ImageMarginGradientMiddle => BgCard;
            public override Color ImageMarginGradientEnd => BgCard;
        }

        private sealed class ModernDropdown : Control
        {
            private readonly List<string> items = new List<string>();
            private int selectedIndex = -1;
            private bool hovered;
            private ToolStripDropDown activeMenu;

            public event EventHandler SelectedIndexChanged;

            public ModernDropdown()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
                Cursor = Cursors.Hand;
                Font = FontRegular;
                ForeColor = TextPrimary;
            }

            public void SetItems(IEnumerable<string> newItems)
            {
                items.Clear();
                items.AddRange(newItems);
                if (items.Count > 0 && selectedIndex < 0) selectedIndex = 0;
                Invalidate();
            }

            public object SelectedItem => (selectedIndex >= 0 && selectedIndex < items.Count) ? items[selectedIndex] : null;

            public int SelectedIndex
            {
                get => selectedIndex;
                set
                {
                    if (value >= -1 && value < items.Count && value != selectedIndex)
                    {
                        selectedIndex = value;
                        Invalidate();
                        SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
                    }
                }
            }

            protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }

            private sealed class DarkScrollList : Control
            {
                private readonly List<string> rows;
                private readonly int itemH;
                private readonly int maxVis;
                private int selIdx;
                private int hoverIdx = -1;
                private int topIdx;
                private bool draggingBar;
                private int dragStartY;
                private int dragStartTop;
                public Action<int> OnPick;

                public DarkScrollList(List<string> rows, int selectedIndex, int itemH, int maxVis, int width, Font font)
                {
                    this.rows = rows;
                    selIdx = selectedIndex;
                    this.itemH = itemH;
                    this.maxVis = maxVis;
                    Font = font;
                    int vis = Math.Min(rows.Count, maxVis);
                    Size = new Size(width, vis * itemH + 8);
                    if (selIdx >= 0) topIdx = Math.Max(0, Math.Min(rows.Count - vis, selIdx - vis / 2));
                    SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
                    Cursor = Cursors.Hand;
                }

                private int MaxTop => Math.Max(0, rows.Count - Math.Min(rows.Count, maxVis));

                protected override void OnMouseWheel(MouseEventArgs e)
                {
                    base.OnMouseWheel(e);
                    if (MaxTop <= 0) return;
                    topIdx = Math.Max(0, Math.Min(MaxTop, topIdx + (e.Delta > 0 ? -2 : 2)));
                    Invalidate();
                }

                protected override void OnMouseDown(MouseEventArgs e)
                {
                    base.OnMouseDown(e);
                    if (MaxTop > 0 && e.X >= Width - 16)
                    {
                        draggingBar = true;
                        dragStartY = e.Y;
                        dragStartTop = topIdx;
                        Capture = true;
                        return;
                    }
                    int idx = topIdx + (e.Y - 4) / itemH;
                    if (idx >= 0 && idx < rows.Count) OnPick?.Invoke(idx);
                }

                protected override void OnMouseMove(MouseEventArgs e)
                {
                    base.OnMouseMove(e);
                    if (draggingBar && MaxTop > 0)
                    {
                        int trackH = Math.Max(1, Height - 16);
                        int deltaTop = (int)Math.Round((e.Y - dragStartY) * (double)MaxTop / trackH);
                        topIdx = Math.Max(0, Math.Min(MaxTop, dragStartTop + deltaTop));
                        Invalidate();
                        return;
                    }
                    int idx = (e.X < Width - (MaxTop > 0 ? 14 : 0)) ? topIdx + (e.Y - 4) / itemH : -1;
                    if (idx < 0 || idx >= rows.Count) idx = -1;
                    if (idx != hoverIdx) { hoverIdx = idx; Invalidate(); }
                }

                protected override void OnMouseUp(MouseEventArgs e)
                {
                    base.OnMouseUp(e);
                    draggingBar = false;
                    Capture = false;
                }

                protected override void OnMouseLeave(EventArgs e)
                {
                    base.OnMouseLeave(e);
                    hoverIdx = -1;
                    Invalidate();
                }

                protected override void OnPaint(PaintEventArgs e)
                {
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    e.Graphics.Clear(BgCard);
                    int vis = Math.Min(rows.Count, maxVis);
                    int rightPad = MaxTop > 0 ? 16 : 6;

                    for (int v = 0; v < vis; v++)
                    {
                        int i = topIdx + v;
                        if (i >= rows.Count) break;
                        var rowRect = new Rectangle(5, 4 + v * itemH + 1, Width - 5 - rightPad, itemH - 2);
                        bool isSel = i == selIdx;
                        bool isHov = i == hoverIdx;

                        if (isHov || isSel)
                        {
                            Color pill = isHov ? Color.FromArgb(52, 62, 86) : Color.FromArgb(40, 48, 68);
                            using (var p = RoundedRect(rowRect, 6))
                            using (var br = new SolidBrush(pill))
                                e.Graphics.FillPath(br, p);
                        }
                        if (isSel)
                        {
                            using (var acc = new SolidBrush(Accent))
                                e.Graphics.FillRectangle(acc, rowRect.X + 3, rowRect.Y + 6, 3, rowRect.Height - 12);
                        }

                        var txtRect = new Rectangle(rowRect.X + 12, rowRect.Y, rowRect.Width - 16, rowRect.Height);
                        Color fg = isSel ? Color.White : TextPrimary;
                        TextRenderer.DrawText(e.Graphics, rows[i], Font, txtRect, fg,
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    }

                    if (MaxTop > 0)
                    {
                        int trackH = Height - 12;
                        int thumbH = Math.Max(26, trackH * vis / rows.Count);
                        int thumbY = 6 + (int)((trackH - thumbH) * (topIdx / (double)MaxTop));
                        var thumbRect = new Rectangle(Width - 10, thumbY, 5, thumbH);
                        using (var p = RoundedRect(thumbRect, 3))
                        using (var br = new SolidBrush(Color.FromArgb(95, 108, 138)))
                            e.Graphics.FillPath(br, p);
                    }
                }
            }

            protected override void OnClick(EventArgs e)
            {
                base.OnClick(e);
                if (items.Count == 0) return;
                activeMenu?.Dispose();

                int dropW = Math.Max(190, Width);
                var drop = new ToolStripDropDown
                {
                    Padding = new Padding(1),
                    Margin = Padding.Empty,
                    BackColor = BorderSubtle,
                    AutoSize = true
                };

                var list = new DarkScrollList(items, selectedIndex, 30, 10, dropW, Font);
                list.OnPick = idx =>
                {
                    SelectedIndex = idx;
                    drop.Close();
                };

                var host = new ToolStripControlHost(list)
                {
                    Margin = Padding.Empty,
                    Padding = Padding.Empty,
                    AutoSize = false,
                    Size = list.Size
                };
                drop.Items.Add(host);

                activeMenu = drop;
                drop.Closed += (s, args) =>
                {
                    if (IsHandleCreated && !IsDisposed)
                    {
                        BeginInvoke((Action)(() =>
                        {
                            if (ReferenceEquals(activeMenu, drop)) activeMenu = null;
                            drop.Dispose();
                        }));
                    }
                };
                drop.Show(this, new Point(0, Height + 2));
                list.Focus();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    activeMenu?.Dispose();
                    activeMenu = null;
                }
                base.Dispose(disposing);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.Clear(BgPanel);
                var rect = new Rectangle(0, 0, Width - 1, Height - 1);
                Color fill = hovered ? Color.FromArgb(40, 44, 56) : BgCard;
                Color border = hovered ? Accent : BorderSubtle;

                using (var path = RoundedRect(rect, 8))
                using (var bg = new SolidBrush(fill))
                using (var pen = new Pen(border, 1f))
                {
                    e.Graphics.FillPath(bg, path);
                    e.Graphics.DrawPath(pen, path);
                }

                string text = SelectedItem?.ToString() ?? string.Empty;
                var textRect = new Rectangle(12, 0, Math.Max(10, Width - 36), Height);
                TextRenderer.DrawText(e.Graphics, text, Font, textRect, TextPrimary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                // Sleek chevron arrow
                int cx = Width - 18;
                int cy = Height / 2 - 2;
                using (var arrowPen = new Pen(TextMuted, 1.8f))
                {
                    e.Graphics.DrawLine(arrowPen, cx - 4, cy, cx, cy + 4);
                    e.Graphics.DrawLine(arrowPen, cx, cy + 4, cx + 4, cy);
                }
            }
        }

        private sealed class AudioMeterControl : Control
        {
            private float level;
            public Color Color1 { get; set; } = Color.Magenta;
            public Color Color2 { get; set; } = Color.Cyan;

            public float Level
            {
                get => level;
                set
                {
                    float clamped = Math.Max(0f, Math.Min(1f, value));
                    if (Math.Abs(clamped - level) > 0.01f)
                    {
                        level = clamped;
                        Invalidate();
                    }
                }
            }

            public AudioMeterControl()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var rect = new Rectangle(0, 0, Width - 1, Height - 1);
                using (var path = RoundedRect(rect, 6))
                using (var bg = new SolidBrush(BgCard))
                using (var pen = new Pen(BorderSubtle, 1f))
                {
                    e.Graphics.FillPath(bg, path);
                    int fillW = (int)((Width - 4) * level);
                    if (fillW > 2)
                    {
                        var fillRect = new Rectangle(2, 2, fillW, Height - 4);
                        using (var fillPath = RoundedRect(fillRect, Math.Min(5, fillW / 2)))
                        using (var grad = new LinearGradientBrush(rect, Color1, Color2, 0f))
                        {
                            e.Graphics.FillPath(grad, fillPath);
                        }
                    }
                    e.Graphics.DrawPath(pen, path);
                }
            }
        }

        private sealed class KeyCapControl : Control
        {
            private Color keyColor = Color.FromArgb(0, 180, 255);
            private string layerBadge = string.Empty;
            private bool isDimmedOtherLayer;
            public int LedIndex { get; set; }
            public bool IsKnob { get; set; }
            public Color KeyColor
            {
                get => keyColor;
                set { keyColor = value; Invalidate(); }
            }
            public string LayerBadge
            {
                get => layerBadge;
                set { layerBadge = value ?? string.Empty; Invalidate(); }
            }
            public bool IsDimmedOtherLayer
            {
                get => isDimmedOtherLayer;
                set { isDimmedOtherLayer = value; Invalidate(); }
            }

            public KeyCapControl()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
                Cursor = Cursors.Hand;
                Font = FontKeyCap;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.Clear(Color.FromArgb(18, 20, 26));

                if (IsKnob)
                {
                    int d = Math.Min(Width, Height) - 6;
                    var circle = new Rectangle((Width - d) / 2, (Height - d) / 2, d, d);
                    using (var bg = new SolidBrush(Color.FromArgb(34, 37, 48)))
                    using (var pen = new Pen(keyColor, 2.4f))
                    {
                        e.Graphics.FillEllipse(bg, circle);
                        e.Graphics.DrawEllipse(pen, circle);
                    }
                    TextRenderer.DrawText(e.Graphics, Text, Font, circle,
                        Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    return;
                }

                var rect = new Rectangle(1, 1, Width - 3, Height - 3);
                using (var path = RoundedRect(rect, 6))
                using (var bg = new SolidBrush(Color.FromArgb(26, 28, 36)))
                using (var pen = new Pen(keyColor, 2f))
                {
                    e.Graphics.FillPath(bg, path);
                    e.Graphics.DrawPath(pen, path);
                }

                var strip = new Rectangle(6, Height - 8, Width - 13, 3);
                using (var sb = new SolidBrush(keyColor))
                    e.Graphics.FillRectangle(sb, strip);

                TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(2, 2, Width - 4, Height - 10),
                    Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

                if (!string.IsNullOrEmpty(layerBadge))
                {
                    Color bc = isDimmedOtherLayer ? Color.FromArgb(160, 170, 195) : Color.FromArgb(255, 215, 100);
                    TextRenderer.DrawText(e.Graphics, layerBadge, FontTinyBold, new Rectangle(2, 2, Width - 5, 12),
                        bc, TextFormatFlags.Right | TextFormatFlags.Top | TextFormatFlags.NoPrefix);
                }
            }
        }
    }
}
