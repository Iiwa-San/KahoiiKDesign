using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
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

        private Label lblStatus;
        private Label lblError;
        private ModernButton btnConnect;
        private ModernButton btnMock;
        private ModernButton btnDisconnect;
        private ModernButton btnScanHid;

        // Navigation
        private readonly List<Button> navButtons = new List<Button>();
        private readonly List<Panel> pages = new List<Panel>();
        private int activeTabIndex = 0;

        // Tab 1: Solid & Rust Animations
        private Panel pnlColorPreview;
        private ModernSlider slRed, slGreen, slBlue, slBrightness, slSpeed;
        private Label lblRedVal, lblGreenVal, lblBlueVal, lblHex, lblBriVal, lblSpdVal;
        private ComboBox cbRustAnim;
        private ModernButton btnPlayPause;
        private bool isPlaying;

        // Tab 2: Per-Key 75% Layout
        private readonly Color[] perKeyColors = new Color[80];
        private readonly List<KeyCapControl> keyButtons = new List<KeyCapControl>();
        private Color activeBrushColor = Color.FromArgb(0, 180, 255);
        private Panel pnlBrushPreview;

        // Tab 3: Live Preview & Packet Inspector
        private readonly List<KeyCapControl> previewKeys = new List<KeyCapControl>();
        private Label lblPacketHex;
        private Timer previewTimer;
        private readonly byte[] frameBuf = new byte[80 * 3];

        // Tab 4: Audio + YouTube Thumbnail Gradient Sync
        private TextBox txtYoutubeUrl;
        private PictureBox picThumbnail;
        private GradientPreviewPanel pnlGradientBar;
        private Panel pnlGradStop1, pnlGradStop2;
        private Label lblGradHex1, lblGradHex2;
        private Color gradColor1 = Color.FromArgb(255, 50, 120);
        private Color gradColor2 = Color.FromArgb(40, 180, 255);
        private ComboBox cbAudioStyle;
        private Panel pnlEqDirection;
        private ComboBox cbGradDir;
        private ModernSlider slAudioSens, slAudioBri;
        private Label lblAudioSensVal, lblAudioBriVal;
        private AudioMeterControl audioMeter;
        private ModernButton btnAudioPlayPause;
        private CheckBox chkAutoMediaSync;
        private Label lblNowPlaying;
        private Timer mediaPollTimer;
        private string lastMediaTitle = string.Empty;
        private bool isPollingMedia;
        private bool isAudioPlaying;

        private bool updatingSliders;

        private const string AppBrandName = "Kahoii K Design";
        private Timer hotPlugTimer;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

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

        public MainForm()
        {
            Text = $"{AppBrandName} - Chưa kết nối";
            Size = new Size(1020, 690);
            MinimumSize = new Size(980, 650);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = BgDark;
            ForeColor = TextPrimary;
            Font = new Font("Segoe UI", 9.5f);

            for (int i = 0; i < perKeyColors.Length; i++)
                perKeyColors[i] = Color.FromArgb(0, 180, 255);

            BuildUi();
            TryConnect();

            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch { }

            hotPlugTimer = new Timer { Interval = 2500 };
            hotPlugTimer.Tick += (s, e) =>
            {
                var mode = (ConnectionMode)RustBridge.aula_get_connection_mode();
                if (mode == ConnectionMode.Disconnected
                    || mode == ConnectionMode.BluetoothReadOnly
                    || mode == ConnectionMode.OtherDeviceReadOnly)
                {
                    int res = RustBridge.aula_connect();
                    if (res > 0) UpdateConnectionStatus();
                }
            };
            hotPlugTimer.Start();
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
                Font = new Font("Segoe UI Semibold", 9.5f),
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
            btnConnect.Click += (s, e) => TryConnect();

            btnMock = MakeButton("Giả Lập (Mock)", Color.FromArgb(115, 85, 210), 124, 34);
            btnMock.Margin = new Padding(0, 0, 8, 0);
            btnMock.Click += (s, e) =>
            {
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

            string[] tabTitles = { "Màu Tĩnh & Hiệu Ứng", "Tùy Chỉnh Từng Phím (75%)", "Live Preview (Giả Lập)", "Audio + YouTube Sync" };
            for (int i = 0; i < tabTitles.Length; i++)
            {
                int idx = i;
                var nb = new ModernButton
                {
                    Text = tabTitles[i],
                    Size = new Size(idx == 1 ? 210 : 185, 34),
                    Margin = new Padding(0, 0, 8, 0),
                    CornerRadius = 8,
                    Font = new Font("Segoe UI Semibold", 9.2f),
                    BaseColor = idx == 0 ? Accent : BgCard,
                    ForeColor = TextPrimary
                };
                nb.Click += (s, e) => SwitchTab(idx);
                navButtons.Add(nb);
                navFlow.Controls.Add(nb);
            }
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
            var page4 = new Panel { Dock = DockStyle.Fill, BackColor = BgDark, Visible = false };

            BuildTabSolidAndAnim(page1);
            BuildTabPerKey(page2);
            BuildTabLivePreview(page3);
            BuildTabAudioYoutube(page4);

            pages.AddRange(new[] { page1, page2, page3, page4 });
            contentHost.Controls.AddRange(new Control[] { page1, page2, page3, page4 });

            Controls.Add(contentHost);
            Controls.Add(navBar);
            Controls.Add(topBar);
            Controls.Add(bottomBar);

            previewTimer = new Timer { Interval = 22 }; // ~45 FPS Live Preview
            previewTimer.Tick += (s, e) => RefreshLivePreview();
            previewTimer.Start();

            mediaPollTimer = new Timer { Interval = 1500 };
            mediaPollTimer.Tick += async (s, e) => await PollMediaThumbnailAsync();
            mediaPollTimer.Start();
        }

        private void SwitchTab(int index)
        {
            activeTabIndex = index;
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

        private void BuildTabSolidAndAnim(Panel page)
        {
            var leftCard = MakeCard(new Point(22, 18), new Size(465, 480));
            var rightCard = MakeCard(new Point(505, 18), new Size(470, 480));

            // Left Card: Color Picker & Modern RGB Sliders
            leftCard.Controls.Add(MakeSectionLabel("CHỌN MÀU SẮC", new Point(22, 18)));

            pnlColorPreview = new RoundedPanel
            {
                Location = new Point(22, 52),
                Size = new Size(92, 54),
                BackColor = Color.FromArgb(0, 180, 255),
                CornerRadius = 10,
                BorderColor = BorderSubtle
            };

            lblHex = new Label
            {
                Location = new Point(128, 52),
                AutoSize = true,
                Font = new Font("Consolas", 14f, FontStyle.Bold),
                Text = "#00B4FF"
            };

            var btnPickDialog = MakeButton("Bảng màu...", BgCard, 118, 28);
            btnPickDialog.Location = new Point(128, 80);
            btnPickDialog.Click += (s, e) =>
            {
                using (var dlg = new ColorDialog { Color = pnlColorPreview.BackColor, FullOpen = true })
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                        SetRgbSliders(dlg.Color);
                }
            };

            (slRed, lblRedVal) = AddSliderRow(leftCard, "Red (R)", 128, 0, 255, 0, Color.FromArgb(235, 95, 95));
            (slGreen, lblGreenVal) = AddSliderRow(leftCard, "Green (G)", 186, 0, 255, 180, Color.FromArgb(75, 200, 130));
            (slBlue, lblBlueVal) = AddSliderRow(leftCard, "Blue (B)", 244, 0, 255, 255, Color.FromArgb(95, 155, 255));

            EventHandler rgbChanged = (s, e) =>
            {
                if (updatingSliders) return;
                var c = Color.FromArgb(slRed.Value, slGreen.Value, slBlue.Value);
                pnlColorPreview.BackColor = c;
                lblHex.Text = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
                lblRedVal.Text = c.R.ToString();
                lblGreenVal.Text = c.G.ToString();
                lblBlueVal.Text = c.B.ToString();
                activeBrushColor = c;
                if (pnlBrushPreview != null) pnlBrushPreview.BackColor = c;
            };
            slRed.ValueChanged += rgbChanged;
            slGreen.ValueChanged += rgbChanged;
            slBlue.ValueChanged += rgbChanged;

            leftCard.Controls.Add(MakeMutedLabel("Màu nhanh:", new Point(22, 306)));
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
                    Location = new Point(22 + (i % 5) * 44, 330 + (i / 5) * 34),
                    BaseColor = swColor,
                    CornerRadius = 6,
                    Text = swColor == Color.Black ? "Off" : "",
                    ForeColor = Color.Gray,
                    Font = new Font("Segoe UI", 7.5f)
                };
                sw.Click += (s, e) => SetRgbSliders(swColor);
                leftCard.Controls.Add(sw);
            }

            var btnApplySolid = MakeButton("Áp dụng Màu Tĩnh", Accent, 421, 40);
            btnApplySolid.Location = new Point(22, 418);
            btnApplySolid.Font = new Font("Segoe UI Semibold", 10f);
            btnApplySolid.Click += (s, e) =>
            {
                SetPlayingState(false);
                var c = pnlColorPreview.BackColor;
                CheckResult(RustBridge.aula_set_solid_color(c.R, c.G, c.B), $"Đã đặt màu tĩnh #{c.R:X2}{c.G:X2}{c.B:X2}");
            };

            leftCard.Controls.AddRange(new Control[] { pnlColorPreview, lblHex, btnPickDialog, btnApplySolid });

            // Right Card: Rust Real-Time Animation Engine (Single Play/Pause Button)
            rightCard.Controls.Add(MakeSectionLabel("HIỆU ỨNG ĐỘNG (RUST ENGINE)", new Point(22, 18)));
            rightCard.Controls.Add(MakeMutedLabel(
                "Chạy trực tiếp trên luồng Rust (21 FPS Wired / 10 FPS 2.4GHz), giữ an toàn cho key-scan.",
                new Point(22, 46), new Size(424, 36)));

            rightCard.Controls.Add(MakeMutedLabel("Chọn hiệu ứng:", new Point(22, 94)));
            cbRustAnim = new ComboBox
            {
                Location = new Point(22, 118),
                Size = new Size(424, 30),
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                BackColor = BgCard,
                ForeColor = TextPrimary
            };
            cbRustAnim.Items.AddRange(new object[]
            {
                "1. Rainbow Wave (Sóng cầu vồng ngang)",
                "2. Breathing (Nhịp thở theo màu đã chọn)",
                "3. Spectrum Cycle (Đổi màu toàn bàn phím)",
                "4. Diagonal Neon Wave (Sóng chéo Neon)",
                "5. Center Pulse (Sóng tỏa từ giữa)"
            });
            cbRustAnim.SelectedIndex = 0;
            cbRustAnim.SelectedIndexChanged += (s, e) => { if (isPlaying) StartCurrentAnimation(); };

            (slBrightness, lblBriVal) = AddSliderRow(rightCard, "Độ sáng (%)", 172, 0, 100, 85, Accent);
            slBrightness.ValueChanged += (s, e) =>
            {
                lblBriVal.Text = slBrightness.Value + "%";
                if (isPlaying) StartCurrentAnimation();
            };

            (slSpeed, lblSpdVal) = AddSliderRow(rightCard, "Tốc độ (1 - 10)", 236, 1, 10, 5, Accent);
            slSpeed.ValueChanged += (s, e) =>
            {
                lblSpdVal.Text = slSpeed.Value.ToString();
                if (isPlaying) StartCurrentAnimation();
            };

            btnPlayPause = MakeButton("▶  Play Hiệu Ứng", AccentGreen, 424, 46);
            btnPlayPause.Location = new Point(22, 412);
            btnPlayPause.Font = new Font("Segoe UI Semibold", 10.5f);
            btnPlayPause.Click += (s, e) =>
            {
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

            rightCard.Controls.AddRange(new Control[] { cbRustAnim, btnPlayPause });

            page.Controls.Add(leftCard);
            page.Controls.Add(rightCard);
        }

        private void StartCurrentAnimation()
        {
            byte animId = (byte)(cbRustAnim.SelectedIndex + 1);
            var c = pnlColorPreview.BackColor;
            int res = RustBridge.aula_start_animation(animId, (byte)slSpeed.Value, (byte)slBrightness.Value, c.R, c.G, c.B);
            if (res == 0)
            {
                SetPlayingState(true);
                SetInfo($"Đang phát: {cbRustAnim.SelectedItem}");
            }
            else
            {
                SetPlayingState(false);
                CheckResult(res, string.Empty);
            }
        }

        private void SetPlayingState(bool playing)
        {
            isPlaying = playing;
            if (playing) isAudioPlaying = false;
            if (btnPlayPause != null)
            {
                if (playing)
                {
                    btnPlayPause.Text = "⏸  Pause Hiệu Ứng";
                    btnPlayPause.BaseColor = AccentPause;
                }
                else
                {
                    btnPlayPause.Text = "▶  Play Hiệu Ứng";
                    btnPlayPause.BaseColor = AccentGreen;
                }
                btnPlayPause.Invalidate();
            }
            UpdateAudioPlayButton();
        }

        private void SetAudioPlayingState(bool playing)
        {
            isAudioPlaying = playing;
            if (playing)
            {
                isPlaying = false;
                if (btnPlayPause != null)
                {
                    btnPlayPause.Text = "▶  Play Hiệu Ứng";
                    btnPlayPause.BaseColor = AccentGreen;
                    btnPlayPause.Invalidate();
                }
            }
            UpdateAudioPlayButton();
        }

        private void UpdateAudioPlayButton()
        {
            if (btnAudioPlayPause == null) return;
            if (isAudioPlaying)
            {
                btnAudioPlayPause.Text = "⏸  Pause Audio Sync";
                btnAudioPlayPause.BaseColor = AccentPause;
            }
            else
            {
                btnAudioPlayPause.Text = "▶  Play Audio Sync";
                btnAudioPlayPause.BaseColor = AccentGreen;
            }
            btnAudioPlayPause.Invalidate();
        }

        private void BuildTabPerKey(Panel page)
        {
            var topTools = MakeCard(new Point(22, 18), new Size(954, 58));

            topTools.Controls.Add(MakeMutedLabel("Màu cọ vẽ:", new Point(16, 19)));
            pnlBrushPreview = new RoundedPanel
            {
                Location = new Point(96, 14),
                Size = new Size(34, 28),
                BackColor = activeBrushColor,
                CornerRadius = 6,
                BorderColor = BorderSubtle,
                Cursor = Cursors.Hand
            };
            pnlBrushPreview.Click += (s, e) => PickBrushColor();

            var btnPickBrush = MakeButton("Đổi màu cọ", BgCard, 102, 30);
            btnPickBrush.Location = new Point(140, 13);
            btnPickBrush.Click += (s, e) => PickBrushColor();

            var btnFillAll = MakeButton("Tô tất cả", BgCard, 96, 30);
            btnFillAll.Location = new Point(250, 13);
            btnFillAll.Click += (s, e) =>
            {
                foreach (var kb in keyButtons)
                {
                    perKeyColors[kb.LedIndex] = activeBrushColor;
                    kb.KeyColor = activeBrushColor;
                }
            };

            var btnClearAll = MakeButton("Tắt hết LED", BgCard, 102, 30);
            btnClearAll.Location = new Point(354, 13);
            btnClearAll.Click += (s, e) =>
            {
                foreach (var kb in keyButtons)
                {
                    perKeyColors[kb.LedIndex] = Color.Black;
                    kb.KeyColor = Color.Black;
                }
            };

            var btnSendPerKey = MakeButton("Gửi Layout lên Bàn Phím", Accent, 196, 32);
            btnSendPerKey.Location = new Point(740, 12);
            btnSendPerKey.Font = new Font("Segoe UI Semibold", 9.5f);
            btnSendPerKey.Click += (s, e) => SendPerKeyColors();

            topTools.Controls.AddRange(new Control[] { pnlBrushPreview, btnPickBrush, btnFillAll, btnClearAll, btnSendPerKey });

            var kbBoard = MakeCard(new Point(22, 90), new Size(954, 405));
            kbBoard.Controls.Add(MakeMutedLabel("Click từng phím để tô màu (Layout 75%):", new Point(18, 14)));

            Build75PercentKeyboard(kbBoard, 24, 44, keyButtons, true);

            page.Controls.Add(topTools);
            page.Controls.Add(kbBoard);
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
            var topInfo = MakeCard(new Point(22, 18), new Size(954, 74));
            topInfo.Controls.Add(MakeSectionLabel("MÔ PHỎNG BÀN PHÍM + GÓI TIN RUST (RAM-ONLY)", new Point(18, 12)));
            lblPacketHex = new Label
            {
                Location = new Point(18, 40),
                Size = new Size(915, 24),
                Font = new Font("Consolas", 9f),
                ForeColor = Color.FromArgb(130, 220, 255),
                UseMnemonic = false,
                Text = "Chưa có dữ liệu packet. Hãy bật 'Giả Lập (Mock)' và chọn màu hoặc bấm Play ở Tab 1."
            };
            topInfo.Controls.Add(lblPacketHex);

            var previewBoard = MakeCard(new Point(22, 106), new Size(954, 389));
            previewBoard.Controls.Add(MakeMutedLabel("Hiển thị trực tiếp trạng thái LED RGB do Rust Backend xuất ra (45 FPS Preview / 22 FPS Wired Safe):", new Point(18, 14)));
            Build75PercentKeyboard(previewBoard, 24, 44, previewKeys, false);

            page.Controls.Add(topInfo);
            page.Controls.Add(previewBoard);
        }

        private void BuildTabAudioYoutube(Panel page)
        {
            var leftCard = MakeCard(new Point(22, 18), new Size(465, 480));
            var rightCard = MakeCard(new Point(505, 18), new Size(470, 480));

            // Left Card: YouTube Thumbnail Gradient Extractor
            leftCard.Controls.Add(MakeSectionLabel("TỰ ĐỘNG LẤY THUMBNAIL ĐANG PHÁT", new Point(22, 18)));

            chkAutoMediaSync = new CheckBox
            {
                Location = new Point(22, 46),
                Size = new Size(420, 22),
                Checked = true,
                ForeColor = TextPrimary,
                Text = "Tự động bắt Thumbnail YouTube / Trình duyệt (Windows SMTC)"
            };

            lblNowPlaying = new Label
            {
                Location = new Point(22, 72),
                Size = new Size(420, 20),
                ForeColor = Color.FromArgb(130, 220, 255),
                UseMnemonic = false,
                Text = "Đang chờ phát video/nhạc trên trình duyệt..."
            };

            txtYoutubeUrl = new TextBox
            {
                Location = new Point(22, 98),
                Size = new Size(276, 28),
                BackColor = BgCard,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 9.2f),
                Text = "https://www.youtube.com/watch?v=jfKfPfyJRdk"
            };

            var btnFetchYt = MakeButton("Lấy URL", Accent, 72, 28);
            btnFetchYt.Location = new Point(304, 98);
            btnFetchYt.Click += (s, e) => FetchYoutubeThumbnailColors();

            var btnPickImg = MakeButton("Ảnh...", BgCard, 62, 28);
            btnPickImg.Location = new Point(382, 98);
            btnPickImg.Click += (s, e) => PickLocalImageColors();

            picThumbnail = new PictureBox
            {
                Location = new Point(22, 136),
                Size = new Size(420, 205),
                BackColor = BgDark,
                SizeMode = PictureBoxSizeMode.Zoom,
                BorderStyle = BorderStyle.FixedSingle
            };

            leftCard.Controls.Add(MakeMutedLabel("Dải Gradient trích xuất (Click vào ô màu để chỉnh tay):", new Point(22, 352)));

            pnlGradStop1 = new RoundedPanel
            {
                Location = new Point(22, 378),
                Size = new Size(42, 36),
                BackColor = gradColor1,
                CornerRadius = 6,
                BorderColor = BorderSubtle,
                Cursor = Cursors.Hand
            };
            pnlGradStop1.Click += (s, e) => PickGradientStop(1);

            pnlGradientBar = new GradientPreviewPanel
            {
                Location = new Point(72, 378),
                Size = new Size(320, 36),
                Color1 = gradColor1,
                Color2 = gradColor2
            };

            pnlGradStop2 = new RoundedPanel
            {
                Location = new Point(400, 378),
                Size = new Size(42, 36),
                BackColor = gradColor2,
                CornerRadius = 6,
                BorderColor = BorderSubtle,
                Cursor = Cursors.Hand
            };
            pnlGradStop2.Click += (s, e) => PickGradientStop(2);

            lblGradHex1 = new Label
            {
                Location = new Point(22, 422),
                AutoSize = true,
                Font = new Font("Consolas", 9.5f, FontStyle.Bold),
                ForeColor = TextMuted,
                Text = $"Stop 1: #{gradColor1.R:X2}{gradColor1.G:X2}{gradColor1.B:X2}"
            };

            lblGradHex2 = new Label
            {
                Location = new Point(310, 422),
                Size = new Size(132, 20),
                TextAlign = ContentAlignment.MiddleRight,
                Font = new Font("Consolas", 9.5f, FontStyle.Bold),
                ForeColor = TextMuted,
                Text = $"Stop 2: #{gradColor2.R:X2}{gradColor2.G:X2}{gradColor2.B:X2}"
            };

            leftCard.Controls.AddRange(new Control[]
            {
                chkAutoMediaSync, lblNowPlaying,
                txtYoutubeUrl, btnFetchYt, btnPickImg, picThumbnail,
                pnlGradStop1, pnlGradientBar, pnlGradStop2, lblGradHex1, lblGradHex2
            });

            // Right Card: WASAPI Audio Sync
            rightCard.Controls.Add(MakeSectionLabel("AUDIO SYNC (WASAPI LOOPBACK)", new Point(22, 18)));
            rightCard.Controls.Add(MakeMutedLabel(
                "Bắt trực tiếp âm thanh hệ thống (nhạc YouTube, Spotify, game...) từ Rust và nháy LED theo nhịp Bass + dải màu Gradient.",
                new Point(22, 46), new Size(424, 38)));

            rightCard.Controls.Add(MakeMutedLabel("Kiểu hiệu ứng Audio Gradient:", new Point(22, 94)));
            cbAudioStyle = new ComboBox
            {
                Location = new Point(22, 118),
                Size = new Size(424, 30),
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                BackColor = BgCard,
                ForeColor = TextPrimary
            };
            cbAudioStyle.Items.AddRange(new object[]
            {
                "1. Gradient VU Meter",
                "2. Gradient Center Pulse",
                "3. Gradient Beat Wave",
                "4. Spectrum Equalizer"
            });
            cbAudioStyle.SelectedIndex = 3;

            pnlEqDirection = new Panel
            {
                Location = new Point(22, 154),
                Size = new Size(424, 34),
                BackColor = Color.Transparent,
                Visible = true
            };
            pnlEqDirection.Controls.Add(new Label
            {
                Text = "Hướng màu Gradient:",
                Location = new Point(0, 7),
                AutoSize = true,
                ForeColor = TextMuted
            });
            cbGradDir = new ComboBox
            {
                Location = new Point(150, 3),
                Size = new Size(274, 28),
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                BackColor = BgCard,
                ForeColor = TextPrimary
            };
            cbGradDir.Items.AddRange(new object[]
            {
                "Trái → Phải",
                "Dưới → Trên",
                "Từ giữa tỏa ra",
                "Chéo (Trái dưới → Phải trên)"
            });
            cbGradDir.SelectedIndex = 0;
            cbGradDir.SelectedIndexChanged += (s, e) => { if (isAudioPlaying) StartCurrentAudioSync(); };
            pnlEqDirection.Controls.Add(cbGradDir);

            cbAudioStyle.SelectedIndexChanged += (s, e) =>
            {
                pnlEqDirection.Visible = (cbAudioStyle.SelectedIndex == 3);
                if (isAudioPlaying) StartCurrentAudioSync();
            };

            (slAudioSens, lblAudioSensVal) = AddSliderRow(rightCard, "Độ nhạy Beat (1 - 10)", 196, 1, 10, 5, Accent);
            slAudioSens.ValueChanged += (s, e) =>
            {
                lblAudioSensVal.Text = slAudioSens.Value.ToString();
                if (isAudioPlaying) StartCurrentAudioSync();
            };

            (slAudioBri, lblAudioBriVal) = AddSliderRow(rightCard, "Độ sáng (%)", 256, 0, 100, 90, Accent);
            slAudioBri.ValueChanged += (s, e) =>
            {
                lblAudioBriVal.Text = slAudioBri.Value + "%";
                if (isAudioPlaying) StartCurrentAudioSync();
            };

            rightCard.Controls.Add(MakeMutedLabel("Mức âm thanh (Live Audio Level):", new Point(22, 320)));
            audioMeter = new AudioMeterControl
            {
                Location = new Point(22, 346),
                Size = new Size(424, 22),
                Color1 = gradColor1,
                Color2 = gradColor2
            };

            btnAudioPlayPause = MakeButton("▶  Play Audio Sync", AccentGreen, 424, 46);
            btnAudioPlayPause.Location = new Point(22, 412);
            btnAudioPlayPause.Font = new Font("Segoe UI Semibold", 10.5f);
            btnAudioPlayPause.Click += (s, e) =>
            {
                if (isAudioPlaying)
                {
                    RustBridge.aula_stop_animation();
                    SetAudioPlayingState(false);
                    SetInfo("Đã tạm dừng Audio Sync.");
                }
                else
                {
                    StartCurrentAudioSync();
                }
            };

            rightCard.Controls.AddRange(new Control[] { cbAudioStyle, pnlEqDirection, audioMeter, btnAudioPlayPause });

            page.Controls.Add(leftCard);
            page.Controls.Add(rightCard);
        }

        private void StartCurrentAudioSync()
        {
            byte style = (byte)(cbAudioStyle.SelectedIndex + 1);
            byte gradDir = (byte)Math.Max(0, cbGradDir.SelectedIndex);
            int res = RustBridge.aula_start_audio_gradient(
                style,
                gradDir,
                (byte)slAudioSens.Value,
                (byte)slAudioBri.Value,
                gradColor1.R, gradColor1.G, gradColor1.B,
                gradColor2.R, gradColor2.G, gradColor2.B
            );
            if (res == 0)
            {
                SetAudioPlayingState(true);
                SetInfo($"Đang chạy Audio + YouTube Gradient Sync ({cbAudioStyle.SelectedItem})");
            }
            else
            {
                SetAudioPlayingState(false);
                CheckResult(res, string.Empty);
            }
        }

        private void PickGradientStop(int stopIndex)
        {
            var initial = stopIndex == 1 ? gradColor1 : gradColor2;
            using (var dlg = new ColorDialog { Color = initial, FullOpen = true })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    if (stopIndex == 1) ApplyGradientColors(dlg.Color, gradColor2);
                    else ApplyGradientColors(gradColor1, dlg.Color);
                }
            }
        }

        private void ApplyGradientColors(Color c1, Color c2)
        {
            gradColor1 = c1;
            gradColor2 = c2;
            pnlGradStop1.BackColor = c1;
            pnlGradStop2.BackColor = c2;
            pnlGradientBar.Color1 = c1;
            pnlGradientBar.Color2 = c2;
            pnlGradientBar.Invalidate();
            if (audioMeter != null)
            {
                audioMeter.Color1 = c1;
                audioMeter.Color2 = c2;
                audioMeter.Invalidate();
            }
            lblGradHex1.Text = $"Stop 1: #{c1.R:X2}{c1.G:X2}{c1.B:X2}";
            lblGradHex2.Text = $"Stop 2: #{c2.R:X2}{c2.G:X2}{c2.B:X2}";
            if (isAudioPlaying) StartCurrentAudioSync();
        }

        private void FetchYoutubeThumbnailColors()
        {
            string input = txtYoutubeUrl.Text.Trim();
            string videoId = ExtractYoutubeVideoId(input);
            if (string.IsNullOrEmpty(videoId))
            {
                SetError("Link hoặc Video ID YouTube không hợp lệ.");
                return;
            }

            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                string url = $"https://i.ytimg.com/vi/{videoId}/hqdefault.jpg";
                using (var wc = new WebClient())
                {
                    byte[] bytes = wc.DownloadData(url);
                    using (var ms = new MemoryStream(bytes))
                    using (var rawBmp = new Bitmap(ms))
                    using (var bmp = CropThumbnailBorders(rawBmp))
                    {
                        var clone = new Bitmap(bmp);
                        picThumbnail.Image?.Dispose();
                        picThumbnail.Image = clone;
                        var (c1, c2) = ExtractGradientFromBitmap(bmp);
                        ApplyGradientColors(c1, c2);
                        SetInfo($"Đã trích xuất màu Gradient từ YouTube thumbnail ({videoId}).");
                    }
                }
            }
            catch (Exception ex)
            {
                SetError("Không tải được thumbnail YouTube: " + ex.Message);
            }
        }

        private void PickLocalImageColors()
        {
            using (var dlg = new OpenFileDialog
            {
                Filter = "Image Files|*.jpg;*.jpeg;*.png;*.bmp;*.webp",
                Title = "Chọn ảnh để trích xuất màu Gradient"
            })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    using (var bmp = new Bitmap(dlg.FileName))
                    {
                        var clone = new Bitmap(bmp);
                        picThumbnail.Image?.Dispose();
                        picThumbnail.Image = clone;
                        var (c1, c2) = ExtractGradientFromBitmap(bmp);
                        ApplyGradientColors(c1, c2);
                        SetInfo("Đã trích xuất màu Gradient từ ảnh.");
                    }
                }
            }
        }

        private static string ExtractYoutubeVideoId(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            if (Regex.IsMatch(input, @"^[a-zA-Z0-9_-]{11}$")) return input;
            var m = Regex.Match(input, @"(?:v=|youtu\.be/|shorts/|embed/)([a-zA-Z0-9_-]{11})");
            return m.Success ? m.Groups[1].Value : null;
        }

        private static Bitmap CropThumbnailBorders(Bitmap src)
        {
            int w = src.Width;
            int h = src.Height;
            if (w < 16 || h < 16) return new Bitmap(src);

            bool IsUniformRow(int y)
            {
                long sr = 0, sg = 0, sb = 0;
                int samples = 0;
                int step = Math.Max(1, w / 32);
                for (int x = 0; x < w; x += step)
                {
                    var p = src.GetPixel(x, y);
                    sr += p.R; sg += p.G; sb += p.B;
                    samples++;
                }
                double mr = (double)sr / samples, mg = (double)sg / samples, mb = (double)sb / samples;
                double diff = 0;
                for (int x = 0; x < w; x += step)
                {
                    var p = src.GetPixel(x, y);
                    diff += Math.Abs(p.R - mr) + Math.Abs(p.G - mg) + Math.Abs(p.B - mb);
                }
                return (diff / samples) < 16.0;
            }

            bool IsUniformCol(int x, int yStart, int yEnd)
            {
                long sr = 0, sg = 0, sb = 0;
                int samples = 0;
                int step = Math.Max(1, (yEnd - yStart) / 32);
                for (int y = yStart; y <= yEnd; y += step)
                {
                    var p = src.GetPixel(x, y);
                    sr += p.R; sg += p.G; sb += p.B;
                    samples++;
                }
                if (samples == 0) return false;
                double mr = (double)sr / samples, mg = (double)sg / samples, mb = (double)sb / samples;
                double diff = 0;
                for (int y = yStart; y <= yEnd; y += step)
                {
                    var p = src.GetPixel(x, y);
                    diff += Math.Abs(p.R - mr) + Math.Abs(p.G - mg) + Math.Abs(p.B - mb);
                }
                return (diff / samples) < 18.0;
            }

            int top = 0;
            while (top < h / 3 && IsUniformRow(top)) top++;
            int bottom = h - 1;
            while (bottom > (h * 2) / 3 && IsUniformRow(bottom)) bottom--;
            if (bottom - top < h / 3) { top = 0; bottom = h - 1; }

            int left = 0;
            while (left < w / 3 && IsUniformCol(left, top, bottom)) left++;
            int right = w - 1;
            while (right > (w * 2) / 3 && IsUniformCol(right, top, bottom)) right--;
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
            if (chkAutoMediaSync == null || !chkAutoMediaSync.Checked || isPollingMedia) return;
            isPollingMedia = true;
            try
            {
                var result = await Task.Run(() =>
                {
                    bool ok = RustBridge.PollNowPlaying(out string title, out byte[] bytes);
                    return (ok, title, bytes);
                });

                if (!result.ok)
                {
                    if (!string.IsNullOrEmpty(lastMediaTitle))
                    {
                        lastMediaTitle = string.Empty;
                        lblNowPlaying.Text = "Chưa phát video/nhạc trên trình duyệt...";
                    }
                    return;
                }

                if (result.title == lastMediaTitle && result.bytes.Length == 0) return;
                if (result.title == lastMediaTitle) return;

                lastMediaTitle = result.title;
                lblNowPlaying.Text = "Đang phát: " + result.title;

                if (result.bytes.Length > 0)
                {
                    using (var ms = new MemoryStream(result.bytes))
                    using (var rawBmp = new Bitmap(ms))
                    using (var bmp = CropThumbnailBorders(rawBmp))
                    {
                        var clone = new Bitmap(bmp);
                        picThumbnail.Image?.Dispose();
                        picThumbnail.Image = clone;
                        var (c1, c2) = ExtractGradientFromBitmap(bmp);
                        ApplyGradientColors(c1, c2);
                        SetInfo($"Tự động nạp màu Gradient từ: {result.title}");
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
            if (RustBridge.aula_get_connection_mode() == (int)ConnectionMode.Disconnected) return;
            int count = RustBridge.aula_get_frame_buffer(frameBuf, 80);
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

            string hex = RustBridge.GetLastPacketHex();
            if (!string.IsNullOrEmpty(hex) && lblPacketHex != null && lblPacketHex.Text != hex)
                lblPacketHex.Text = hex;

            if (audioMeter != null && isAudioPlaying)
            {
                audioMeter.Level = RustBridge.aula_get_audio_level();
            }
        }

        private void Build75PercentKeyboard(Panel container, int startX, int startY, List<KeyCapControl> targetList, bool interactive)
        {
            string[,] labels = new string[6, 16]
            {
                { "Esc", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12", "Del", "PgUp", "Knob" },
                { "`",   "1",  "2",  "3",  "4",  "5",  "6",  "7",  "8",  "9",  "0",   "-",   "=",   "Bksp", "Home", "" },
                { "Tab", "Q",  "W",  "E",  "R",  "T",  "Y",  "U",  "I",  "O",  "P",   "[",   "]",   "\\",   "PgDn", "" },
                { "Caps","A",  "S",  "D",  "F",  "G",  "H",  "J",  "K",  "L",  ";",   "'",   "Enter","",     "End",  "" },
                { "LShf","Z",  "X",  "C",  "V",  "B",  "N",  "M",  ",",  ".",  "/",   "RShf","↑",   "",     "",     "" },
                { "LCtl","Win","Alt","Space","","",    "RAlt","Fn", "RCtl","←", "↓",  "→",   "",    "",     "",     "" }
            };

            const int cellW = 51;
            const int cellH = 49;
            const int gap = 5;

            for (int r = 0; r < 6; r++)
            {
                for (int c = 0; c < 16; c++)
                {
                    string text = labels[r, c];
                    if (string.IsNullOrEmpty(text)) continue;

                    int ledIdx = c * 6 + r;
                    if (ledIdx >= perKeyColors.Length) ledIdx = perKeyColors.Length - 1;

                    int widthUnits = text == "Space" ? 3 : 1;

                    var cap = new KeyCapControl
                    {
                        Text = text,
                        LedIndex = ledIdx,
                        KeyColor = perKeyColors[ledIdx],
                        Location = new Point(startX + c * (cellW + gap), startY + r * (cellH + gap)),
                        Size = new Size(cellW * widthUnits + (widthUnits - 1) * gap, cellH)
                    };
                    if (interactive)
                    {
                        cap.Click += (s, e) =>
                        {
                            perKeyColors[cap.LedIndex] = activeBrushColor;
                            cap.KeyColor = activeBrushColor;
                        };
                    }
                    else
                    {
                        cap.Cursor = Cursors.Default;
                    }
                    targetList.Add(cap);
                    container.Controls.Add(cap);
                }
            }
        }

        private void SendPerKeyColors()
        {
            SetPlayingState(false);
            byte[] payload = new byte[perKeyColors.Length * 3];
            for (int i = 0; i < perKeyColors.Length; i++)
            {
                payload[i * 3] = perKeyColors[i].R;
                payload[i * 3 + 1] = perKeyColors[i].G;
                payload[i * 3 + 2] = perKeyColors[i].B;
            }
            CheckResult(RustBridge.aula_set_per_key_colors(payload, perKeyColors.Length), "Đã gửi màu từng phím xuống bàn phím!");
        }

        private void SetRgbSliders(Color c)
        {
            updatingSliders = true;
            slRed.Value = c.R;
            slGreen.Value = c.G;
            slBlue.Value = c.B;
            updatingSliders = false;

            pnlColorPreview.BackColor = c;
            lblHex.Text = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            lblRedVal.Text = c.R.ToString();
            lblGreenVal.Text = c.G.ToString();
            lblBlueVal.Text = c.B.ToString();
            activeBrushColor = c;
            if (pnlBrushPreview != null) pnlBrushPreview.BackColor = c;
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
            else
            {
                SetInfo(res == 1
                    ? $"Đã kết nối: {RustBridge.GetDeviceName()}"
                    : $"Đã kết nối: {RustBridge.GetDeviceName()}");
            }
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
                case ConnectionMode.BluetoothReadOnly:
                case ConnectionMode.OtherDeviceReadOnly:
                    lblStatus.Text = $"● {devName}";
                    lblStatus.ForeColor = Color.FromArgb(255, 195, 75);
                    break;
                default:
                    lblStatus.Text = "● Chưa kết nối";
                    lblStatus.ForeColor = Color.FromArgb(245, 160, 70);
                    break;
            }
        }

        private void CheckResult(int code, string okMsg)
        {
            if (code == 0) SetInfo(okMsg);
            else
            {
                string err = RustBridge.GetLastError();
                SetError(string.IsNullOrEmpty(err) ? "Thao tác thất bại." : err);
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
                var tb = new TextBox
                {
                    Dock = DockStyle.Fill,
                    Multiline = true,
                    ReadOnly = true,
                    ScrollBars = ScrollBars.Both,
                    WordWrap = false,
                    BackColor = BgPanel,
                    ForeColor = TextPrimary,
                    Font = new Font("Consolas", 9.5f),
                    Text = string.IsNullOrWhiteSpace(list) ? "(Không tìm thấy thiết bị HID nào)" : list
                };
                dlg.Controls.Add(tb);
                dlg.ShowDialog(this);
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
            Font = new Font("Segoe UI Semibold", 10f),
            ForeColor = TextPrimary
        };

        private static Label MakeMutedLabel(string text, Point loc, Size? size = null)
        {
            var l = new Label
            {
                Text = text,
                Location = loc,
                ForeColor = TextMuted,
                UseMnemonic = false
            };
            if (size.HasValue) l.Size = size.Value;
            else l.AutoSize = true;
            return l;
        }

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
                Font = new Font("Consolas", 10f, FontStyle.Bold)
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

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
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
                e.Graphics.Clear(Parent?.BackColor ?? BgPanel);

                Color fill = hovered
                    ? Color.FromArgb(Math.Min(255, baseColor.R + 18), Math.Min(255, baseColor.G + 18), Math.Min(255, baseColor.B + 18))
                    : baseColor;

                var rect = new Rectangle(0, 0, Width - 1, Height - 1);
                using (var path = RoundedRect(rect, CornerRadius))
                using (var brush = new SolidBrush(fill))
                {
                    e.Graphics.FillPath(brush, path);
                }

                TextRenderer.DrawText(e.Graphics, Text, Font, rect, ForeColor,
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

            public GradientPreviewPanel()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var rect = new Rectangle(0, 0, Width - 1, Height - 1);
                using (var path = RoundedRect(rect, 8))
                using (var grad = new LinearGradientBrush(rect, Color1, Color2, 0f))
                using (var pen = new Pen(BorderSubtle, 1f))
                {
                    e.Graphics.FillPath(grad, path);
                    e.Graphics.DrawPath(pen, path);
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
                    if (fillW > 6)
                    {
                        var fillRect = new Rectangle(2, 2, fillW, Height - 4);
                        using (var fillPath = RoundedRect(fillRect, 5))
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
            public int LedIndex { get; set; }
            public Color KeyColor
            {
                get => keyColor;
                set { keyColor = value; Invalidate(); }
            }

            public KeyCapControl()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
                Cursor = Cursors.Hand;
                Font = new Font("Segoe UI Semibold", 8f);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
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
            }
        }
    }
}
