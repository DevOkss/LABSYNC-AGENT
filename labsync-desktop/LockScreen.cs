using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ReaLTaiizor.Colors;
using ReaLTaiizor.Controls;
using ReaLTaiizor.Manager;
using ReaLTaiizor.Util;
using WinButton = System.Windows.Forms.Button;
using WinPanel = System.Windows.Forms.Panel;

namespace labsync_desktop
{
    /// <summary>
    /// Fullscreen, topmost lock overlay shown while the PC is locked.
    /// Provides an entry point for a student access code or an emergency admin unlock.
    ///
    /// Visual design ported from the reference "LabSyncLoginForm" mockup: a wavy maroon
    /// background (bg.png), GDI+ shield logo, a translucent card with a white input pill
    /// (ReaLTaiizor MaterialTextBox) and maroon Material buttons. The layout is scaled to
    /// fit any screen resolution.
    /// </summary>
    public partial class LockScreen : Form
    {
        // Palette pulled from the mockup.
        private static readonly Color ColBgTop = Color.FromArgb(255, 40, 8, 14);
        private static readonly Color ColBgBottom = Color.FromArgb(255, 18, 3, 6);
        private static readonly Color ColCard = Color.FromArgb(235, 46, 10, 16);
        private static readonly Color ColCardBorder = Color.FromArgb(255, 90, 24, 32);
        private static readonly Color ColAccent = Color.FromArgb(255, 122, 20, 30);
        private static readonly Color ColAccentDark = Color.FromArgb(255, 96, 14, 22);
        private static readonly Color ColMuted = Color.FromArgb(255, 205, 170, 175);
        private static readonly Color ColWhite = Color.White;
        private static readonly Color TextColor = Color.FromArgb(40, 40, 40);
        private static readonly Color HintColor = Color.FromArgb(150, 150, 150);
        private const string HintText = "Enter Student Access Key";

        private static LockScreen _instance;
        private static readonly object Sync = new object();

private RoundedPanel _cardPanel;
        private RoundedPanel _inputPill;
        private TextBox _codeBox;
        private WinButton _submitButton;
        private MaterialButton _adminButton;
        private Label _feedback;
        private LoadingOverlay _overlay;
        private Label _internetStatus;
        private Timer _internetTimer;
        private MaterialButton _creditsButton;
        private WinPanel _creditsOverlay;
        private WinPanel _creditsHeader;
        private Label _creditsTitle;
        private PictureBox _creditsImage;
        private Label _creditsFallback;
        private WinButton _creditsCloseButton;
        private bool _creditsOpen;

        private float _scale = 1f;

        /// <summary>Raised when the user submits a student access code for validation.</summary>
        public static event Func<string, Task<bool>> AccessCodeSubmitted;

        /// <summary>Raised when an emergency admin unlock credential is submitted.</summary>
        public static event Func<string, bool> AdminUnlockRequested;

        public static void Open()
        {
            lock (Sync)
            {
                if (_instance == null || _instance.IsDisposed)
                {
                    _instance = new LockScreen();
                }

                _instance.InvokeIfNeeded(() =>
                {
                    LockStateStore.SetLocked();
                    KeyboardGuard.Enable();
                    _instance.ResetState();
                    _instance.Show();
                    _instance.Activate();
                    _instance.TopMost = true;
                    _instance.BringToFront();
                    _instance._codeBox?.Focus();
                    _instance.StartInternetMonitor();
                });
            }
        }

        public static void CloseOverlay()
        {
            lock (Sync)
            {
                _instance?.InvokeIfNeeded(() =>
                {
                    LockStateStore.Clear();
                    KeyboardGuard.Disable();
                    _instance.StopInternetMonitor();
                    _instance.Hide();
                });
            }
        }

        public static void ShowMessage(string message, bool isError)
        {
            lock (Sync)
            {
                if (_instance == null || _instance.IsDisposed)
                {
                    return;
                }

                _instance.InvokeIfNeeded(() =>
                {
                    _instance._feedback.ForeColor = isError ? Color.FromArgb(255, 255, 200, 120) : Color.FromArgb(255, 180, 255, 180);
                    _instance._feedback.Text = message;
                    _instance._feedback.Visible = true;
                    _instance._feedback.Location = new Point(
                        (_instance._cardPanel.Width - _instance._feedback.Width) / 2,
                        (int)(335 * _instance._scale));
                });
            }
        }

        /// <summary>
        /// The current overlay instance (used as the owner for modals so dialogs
        /// appear in front of the topmost lock screen).
        /// </summary>
        internal static Form Current
        {
            get
            {
                lock (Sync)
                {
                    return _instance != null && !_instance.IsDisposed ? _instance : null;
                }
            }
        }

        private LockScreen()
        {
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Maximized;
            StartPosition = FormStartPosition.Manual;
            Bounds = Screen.PrimaryScreen.Bounds;
            Icon = Properties.Resources.icon;
            TopMost = true;
            ShowInTaskbar = false;
            ControlBox = false;
            BackColor = Color.Black;
            DoubleBuffered = true;
            KeyPreview = true;

            ConfigureMaterialSkin();

            // Scale relative to the reference 1456x1082 mockup canvas so the design
            // fits lab PCs from 1366x768 up to 1920x1080.
            _scale = Math.Max(0.75f, Math.Min(ClientSize.Width / 1456f, ClientSize.Height / 1082f));

            BuildBackground();
            BuildHeader();
            BuildCard();
            BuildFooter();

            _overlay = new LoadingOverlay();
            Controls.Add(_overlay);
            _overlay.Location = Point.Empty;
            _overlay.Size = ClientSize;
            _overlay.BringToFront();

            BuildCreditsOverlay();

            Resize += (s, e) => ApplyLayout();

            KeyDown += (s, e) =>
            {
                if (_creditsOpen)
                {
                    if (e.KeyCode == Keys.Escape || e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
                    {
                        CloseCredits();
                    }
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    return;
                }

                if (e.KeyCode == Keys.Enter)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    SubmitCode();
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
                if (e.Control && e.KeyCode == Keys.Escape)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            };
        }

        // ------------------------------------------------------------------
        // Lock screen hardening: swallow close (WM_CLOSE) and Alt+F4
        // (SC_CLOSE). A real system shutdown / restart (WM_QUERYENDSESSION) is
        // left to the default handler so a rebooted locked PC re-locks instead
        // of trapping the machine mid-shutdown.
        // ------------------------------------------------------------------
        protected override void WndProc(ref Message m)
        {
            const int WM_CLOSE = 0x0010;
            const int WM_SYSCOMMAND = 0x0112;
            const int SC_CLOSE = 0xF060;
            const int SC_TASKLIST = 0xF130;
            const int SC_KEYMENU = 0xF100;

            switch (m.Msg)
            {
                case WM_CLOSE:
                    return;
                case WM_SYSCOMMAND:
                    var cmd = m.WParam.ToInt32() & 0xFFF0;
                    if (cmd == SC_CLOSE || cmd == SC_TASKLIST || cmd == SC_KEYMENU)
                    {
                        return;
                    }
                    break;
            }
            base.WndProc(ref m);
        }

        // ------------------------------------------------------------------
        // Material skin: maroon palette. Buttons use the accent color with a
        // WHITE text shade so the arrow / admin labels read white on maroon;
        // the input keeps LIGHT-theme dark text on its white pill.
        // ------------------------------------------------------------------
        private static void ConfigureMaterialSkin()
        {
            MaroonSkin.Apply();
        }

        // ------------------------------------------------------------------
        // Background: embedded bg.png stretched to fill, gradient fallback.
        // ------------------------------------------------------------------
        private void BuildBackground()
        {
            var bg = Properties.Resources.bg;
            if (bg != null)
            {
                BackgroundImage = bg;
                BackgroundImageLayout = ImageLayout.Stretch;
                return;
            }

            var bmp = new Bitmap(ClientSize.Width, ClientSize.Height);
            using (var g = Graphics.FromImage(bmp))
            using (var brush = new LinearGradientBrush(
                new Rectangle(0, 0, bmp.Width, bmp.Height), ColBgTop, ColBgBottom, 60f))
            {
                g.FillRectangle(brush, 0, 0, bmp.Width, bmp.Height);
            }
            BackgroundImage = bmp;
            BackgroundImageLayout = ImageLayout.Stretch;
        }

        // ------------------------------------------------------------------
        // Shield logo + "LABSYNC" title + letterspaced subtitle + divider.
        // ------------------------------------------------------------------
        private void BuildHeader()
        {
            var shield = new PictureBox
            {
                Image = Properties.Resources.logo,
                SizeMode = PictureBoxSizeMode.Zoom,
                Size = new Size((int)(110 * _scale), (int)(110 * _scale)),
                BackColor = Color.Transparent,
            };
            Controls.Add(shield);

            var title = new Label
            {
                Text = "LABSYNC",
                Font = new Font("Segoe UI", 40f * _scale, FontStyle.Bold),
                ForeColor = ColWhite,
                BackColor = Color.Transparent,
                AutoSize = true,
            };
            Controls.Add(title);

            var subtitle = new Label
            {
                Text = LetterSpace("LABORATORY ACCESS SYSTEM", 4),
                Font = new Font("Segoe UI", 12f * _scale),
                ForeColor = ColMuted,
                BackColor = Color.Transparent,
                AutoSize = true,
            };
            Controls.Add(subtitle);

            var leftLine = new WinPanel { BackColor = ColAccent, Size = new Size((int)(160 * _scale), 1) };
            var rightLine = new WinPanel { BackColor = ColAccent, Size = new Size((int)(160 * _scale), 1) };
            var miniShield = new Label
            {
                Text = "\uD83D\uDEE1",
                Font = new Font("Segoe UI Emoji", 11f * _scale),
                ForeColor = ColAccent,
                BackColor = Color.Transparent,
                AutoSize = true,
            };
            Controls.Add(leftLine);
            Controls.Add(rightLine);
            Controls.Add(miniShield);

            _headerShield = shield;
            _headerTitle = title;
            _headerSubtitle = subtitle;
            _dividerLeft = leftLine;
            _dividerRight = rightLine;
            _dividerGlyph = miniShield;
        }

        // ------------------------------------------------------------------
        // Center card: "STUDENT ACCESS" header, white input pill, instructions.
        // ------------------------------------------------------------------
        private void BuildCard()
        {
            var cardWidth = (int)Math.Min(650 * _scale, ClientSize.Width - 40);
            var cardHeight = (int)(397 * _scale);

            _cardPanel = new RoundedPanel
            {
                Size = new Size(cardWidth, cardHeight),
                BackColor = ColCard,
                BorderColor = ColCardBorder,
                CornerRadius = 16,
            };
            Controls.Add(_cardPanel);

            // --- header row: lock glyph + "STUDENT ACCESS" ---
            var lockGlyph = new Label
            {
                Text = "\uD83D\uDD12",
                Font = new Font("Segoe UI Emoji", 16f * _scale),
                ForeColor = ColWhite,
                BackColor = Color.Transparent,
                AutoSize = true,
            };
            var headerText = new Label
            {
                Text = "STUDENT ACCESS",
                Font = new Font("Segoe UI", 18f * _scale, FontStyle.Bold),
                ForeColor = ColWhite,
                BackColor = Color.Transparent,
                AutoSize = true,
            };

int headerWidth = (int)(34 * _scale) + headerText.PreferredWidth;
            lockGlyph.Location = new Point(
                (cardWidth - headerWidth) / 2,
                (int)(55 * _scale) + (headerText.PreferredHeight - lockGlyph.PreferredHeight) / 2);
            headerText.Location = new Point((cardWidth - headerWidth) / 2 + (int)(34 * _scale), (int)(58 * _scale));
            _cardPanel.Controls.Add(lockGlyph);
            _cardPanel.Controls.Add(headerText);

            // --- subtitle ---
            var cardSubtitle = new Label
            {
                Text = "Enter your access key to unlock this computer",
                Font = new Font("Segoe UI", 10.5f * _scale),
                ForeColor = ColMuted,
                BackColor = Color.Transparent,
                AutoSize = true,
            };
            _cardPanel.Controls.Add(cardSubtitle);
            cardSubtitle.Location = new Point((cardWidth - cardSubtitle.PreferredWidth) / 2, (int)(100 * _scale));

            // --- white input pill with key icon, textbox, arrow button ---
            int pillWidth = cardWidth - (int)(95 * _scale);
            int pillHeight = (int)(60 * _scale);
            int pillX = (cardWidth - pillWidth) / 2;
            int pillY = (int)(160 * _scale);

            _inputPill = new RoundedPanel
            {
                Size = new Size(pillWidth, pillHeight),
                Location = new Point(pillX, pillY),
                BackColor = ColWhite,
                CornerRadius = 10,
            };
            _cardPanel.Controls.Add(_inputPill);

            // key glyph (vertically centered)
            var keyGlyph = new Label
            {
                Text = "\uD83D\uDD11",
                Font = new Font("Segoe UI Emoji", 15f * _scale),
                ForeColor = ColAccent,
                BackColor = Color.Transparent,
                AutoSize = true,
            };
            keyGlyph.Location = new Point((int)(17 * _scale), (pillHeight - keyGlyph.Height) / 2);
            _inputPill.Controls.Add(keyGlyph);

            // vertical divider
            var separator = new WinPanel
            {
                BackColor = Color.FromArgb(225, 225, 225),
                Size = new Size(1, pillHeight - (int)(18 * _scale)),
                Location = new Point((int)(50 * _scale), (int)(9 * _scale)),
            };
            _inputPill.Controls.Add(separator);

            // input field: plain white borderless textbox, vertically centered in
            // the pill (single-line TextBoxes lock their height to the font).
            int buttonWidth = (int)(64 * _scale);
            int inputX = (int)(58 * _scale);

            _codeBox = new TextBox
            {
                Text = HintText,
                ForeColor = HintColor,
                BorderStyle = BorderStyle.None,
                BackColor = ColWhite,
                Font = new Font("Segoe UI", 12f * _scale),
                MaxLength = 24,
            };
            var boxHeight = _codeBox.PreferredHeight;
            _codeBox.SetBounds(inputX, (pillHeight - boxHeight) / 2, pillWidth - inputX - buttonWidth, boxHeight);
            _codeBox.GotFocus += (s, e) => ShowHint(false);
            _codeBox.LostFocus += (s, e) => ShowHint(true);
            _codeBox.TextChanged += (s, e) =>
            {
                if (!string.IsNullOrEmpty(_codeBox.Text) && !string.Equals(_codeBox.Text, HintText, StringComparison.OrdinalIgnoreCase))
                {
                    _codeBox.ForeColor = TextColor;
                }
            };
            _inputPill.Controls.Add(_codeBox);

            // arrow button: full pill height, thick chevron drawn with GDI+ (a plain
            // "→" glyph falls back to a font that renders too small).
            _submitButton = new WinButton
            {
                FlatStyle = FlatStyle.Flat,
                BackColor = ColAccentDark,
                Cursor = Cursors.Hand,
                TabStop = false,
            };
            _submitButton.FlatAppearance.BorderSize = 0;
            _submitButton.SetBounds(pillWidth - buttonWidth, 0, buttonWidth, pillHeight);
            _submitButton.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                var cx = _submitButton.Width / 2f;
                var cy = _submitButton.Height / 2f;
                var size = Math.Min(_submitButton.Width, _submitButton.Height) * 0.34f;
                using (var pen = new Pen(ColWhite, Math.Max(2.5f, size * 0.30f))
                {
                    StartCap = System.Drawing.Drawing2D.LineCap.Round,
                    EndCap = System.Drawing.Drawing2D.LineCap.Round,
                })
                {
                    g.DrawLine(pen, cx - size * 0.4f, cy - size, cx + size * 0.4f, cy);
                    g.DrawLine(pen, cx + size * 0.4f, cy, cx - size * 0.4f, cy + size);
                }
            };
            RoundRightCorners(_submitButton, (int)(10 * _scale));
            _submitButton.Click += (s, e) => SubmitCode();
            _inputPill.Controls.Add(_submitButton);

            // --- divider ---
            var innerDivider = new WinPanel
            {
                BackColor = Color.FromArgb(60, 255, 255, 255),
                Size = new Size(pillWidth, 1),
                Location = new Point(pillX, (int)(250 * _scale)),
            };
            _cardPanel.Controls.Add(innerDivider);

            // --- instructions (two centered lines) ---
            var line1 = new Label
            {
                Text = "Please enter the access key provided by your instructor",
                Font = new Font("Segoe UI", 9.5f * _scale),
                ForeColor = ColMuted,
                BackColor = Color.Transparent,
                AutoSize = true,
            };
            var line2 = new Label
            {
                Text = "to access the laboratory computer.",
                Font = new Font("Segoe UI", 9.5f * _scale),
                ForeColor = ColMuted,
                BackColor = Color.Transparent,
                AutoSize = true,
            };
            _cardPanel.Controls.Add(line1);
            _cardPanel.Controls.Add(line2);
            line1.Location = new Point((cardWidth - line1.PreferredWidth) / 2, (int)(278 * _scale));
            line2.Location = new Point((cardWidth - line2.PreferredWidth) / 2, (int)(300 * _scale));

            // --- feedback (shown via ShowMessage) ---
            _feedback = new Label
            {
                Font = new Font("Segoe UI", 12f * _scale),
                ForeColor = ColWhite,
                BackColor = Color.Transparent,
                AutoSize = true,
                Visible = false,
            };
            _cardPanel.Controls.Add(_feedback);
        }

        // ------------------------------------------------------------------
        // Footer: bottom-left brand mark, bottom-right admin sign-in.
        // ------------------------------------------------------------------
        private void BuildFooter()
        {
            var footerShield = new PictureBox
            {
                Image = Properties.Resources.logo,
                SizeMode = PictureBoxSizeMode.Zoom,
                Size = new Size((int)(44 * _scale), (int)(44 * _scale)),
                BackColor = Color.Transparent,
            };
            Controls.Add(footerShield);

            var footerTitle = new Label
            {
                Text = "LABSYNC",
                Font = new Font("Segoe UI", 12f * _scale, FontStyle.Bold),
                ForeColor = ColWhite,
                BackColor = Color.Transparent,
                AutoSize = true,
            };
            var footerTag = new Label
            {
                Text = LetterSpace("SECURE. ACCESS. LEARN.", 1),
                Font = new Font("Segoe UI", 8.5f * _scale),
                ForeColor = ColMuted,
                BackColor = Color.Transparent,
                AutoSize = true,
            };
            Controls.Add(footerTitle);
            Controls.Add(footerTag);

            var adminPanel = new RoundedPanel
            {
                Size = new Size((int)(278 * _scale), (int)(62 * _scale)),
                BackColor = ColCard,
                BorderColor = ColCardBorder,
                CornerRadius = 12,
            };
            Controls.Add(adminPanel);

            var personGlyph = new Label
            {
                Text = "\uD83D\uDC64",
                Font = new Font("Segoe UI Emoji", 13f * _scale),
                ForeColor = ColWhite,
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point((int)(28 * _scale), (int)(20 * _scale)),
            };
            adminPanel.Controls.Add(personGlyph);

            _adminButton = new MaterialButton
            {
                Text = "SIGN IN ADMIN",
                Size = new Size((int)(190 * _scale), (int)(40 * _scale)),
                Location = new Point((int)(68 * _scale), (int)(11 * _scale)),
                UseAccentColor = true,
                Type = MaterialButton.MaterialButtonType.Contained,
                DrawShadows = false,
                Cursor = Cursors.Hand,
            };
_adminButton.Click += (s, e) => AdminUnlockRequested?.Invoke(null);
            adminPanel.Controls.Add(_adminButton);

            _creditsButton = new MaterialButton
            {
                Text = "CREDITS",
                Size = new Size((int)(150 * _scale), (int)(40 * _scale)),
                AutoSize = false,
                UseAccentColor = true,
                Type = MaterialButton.MaterialButtonType.Contained,
                DrawShadows = false,
                Cursor = Cursors.Hand,
                TabStop = true,
                AccessibleName = "View study credits",
                AccessibleDescription = "Shows the LABSYNC research team credits and acknowledgements.",
            };
            _creditsButton.Click += (s, e) => ShowCredits();
            Controls.Add(_creditsButton);

            _internetStatus = new Label
            {
                Text = "\u25CF Checking...",
                Font = new Font("Segoe UI", 9f * _scale, FontStyle.Bold),
                ForeColor = Color.FromArgb(255, 205, 170, 175),
                BackColor = Color.Transparent,
                AutoSize = true,
            };
            Controls.Add(_internetStatus);

            _internetTimer = new Timer { Interval = 5000 };
            _internetTimer.Tick += (s, e) => CheckInternet();

            _footerShield = footerShield;
            _footerTitle = footerTitle;
            _footerTag = footerTag;
            _adminPanel = adminPanel;
        }

        private void BuildCreditsOverlay()
        {
            _creditsOverlay = new WinPanel
            {
                BackColor = Color.FromArgb(255, 10, 3, 6),
                Visible = false,
            };
            Controls.Add(_creditsOverlay);

            _creditsHeader = new WinPanel
            {
                BackColor = Color.FromArgb(255, 30, 6, 12),
            };
            _creditsHeader.Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(255, 205, 170, 100)))
                {
                    e.Graphics.DrawLine(pen, 0, _creditsHeader.Height - 1,
                        _creditsHeader.Width, _creditsHeader.Height - 1);
                }
            };
            _creditsOverlay.Controls.Add(_creditsHeader);

            _creditsTitle = new Label
            {
                Text = "LABSYNC  \u00B7  CREDITS & ACKNOWLEDGEMENT",
                Font = new Font("Segoe UI", 11f * _scale, FontStyle.Bold),
                ForeColor = Color.FromArgb(255, 235, 205, 140),
                BackColor = Color.Transparent,
                AutoSize = true,
                UseMnemonic = false,
            };
            _creditsHeader.Controls.Add(_creditsTitle);

            _creditsCloseButton = new WinButton
            {
                Text = "CLOSE  \u2715",
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(255, 90, 16, 26),
                ForeColor = ColWhite,
                Font = new Font("Segoe UI", 9.5f * _scale, FontStyle.Bold),
                Size = new Size((int)(118 * _scale), (int)(34 * _scale)),
                Cursor = Cursors.Hand,
                TabStop = true,
                AccessibleName = "Close credits",
            };
            _creditsCloseButton.FlatAppearance.BorderColor = Color.FromArgb(255, 205, 170, 100);
            _creditsCloseButton.FlatAppearance.BorderSize = 1;
            _creditsCloseButton.Click += (s, e) => CloseCredits();
            _creditsHeader.Controls.Add(_creditsCloseButton);

            _creditsImage = new PictureBox
            {
                Image = Properties.Resources.credits,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.FromArgb(255, 10, 3, 6),
            };
            _creditsOverlay.Controls.Add(_creditsImage);

            _creditsFallback = new Label
            {
                Text = "Credits image is unavailable.",
                Font = new Font("Segoe UI", 12f * _scale),
                ForeColor = ColMuted,
                BackColor = Color.Transparent,
                TextAlign = ContentAlignment.MiddleCenter,
                Visible = _creditsImage.Image == null,
            };
            _creditsOverlay.Controls.Add(_creditsFallback);

            _creditsOverlay.Click += (s, e) => CloseCredits();
        }

        private void ShowCredits()
        {
            if (_creditsOpen || _creditsOverlay == null || _creditsOverlay.IsDisposed)
            {
                return;
            }

            _creditsOpen = true;
            _creditsOverlay.Visible = true;
            _creditsOverlay.BringToFront();
            _creditsCloseButton?.Focus();
        }

        private void CloseCredits()
        {
            if (!_creditsOpen)
            {
                return;
            }

            _creditsOpen = false;
            if (_creditsOverlay != null && !_creditsOverlay.IsDisposed)
            {
                _creditsOverlay.Visible = false;
            }
            if (_codeBox != null && !_codeBox.IsDisposed)
            {
                _codeBox.Focus();
            }
        }

        /// <summary>
        /// Starts the periodic internet reachability check shown in the footer.
        /// </summary>
        private void StartInternetMonitor()
        {
            _internetTimer?.Start();
            CheckInternet();
        }

        private void StopInternetMonitor()
        {
            _internetTimer?.Stop();
        }

        private void CheckInternet()
        {
            Task.Run(() =>
            {
                var ok = InternetIsReachable();
                this.InvokeIfNeeded(() =>
                {
                    _internetStatus.ForeColor = ok
                        ? Color.FromArgb(255, 120, 220, 120)
                        : Color.FromArgb(255, 240, 90, 90);
                    _internetStatus.Text = ok ? "\u25CF Connected" : "\u25CF Offline";
                    ApplyLayout();
                });
            });
        }

        private static bool InternetIsReachable()
        {
            try
            {
                using (var client = new System.Net.Sockets.TcpClient())
                {
                    var result = client.BeginConnect("1.1.1.1", 443, null, null);
                    if (!result.AsyncWaitHandle.WaitOne(3000))
                    {
                        return false;
                    }
                    client.EndConnect(result);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        // ------------------------------------------------------------------
        // Layout: center everything horizontally; scale Y by the reference
        // proportions so the design adapts to any screen size.
        // ------------------------------------------------------------------
        private void ApplyLayout()
        {
            var w = ClientSize.Width;
            var h = ClientSize.Height;

            // Header
            _headerShield.Location = new Point((w - _headerShield.Width) / 2, (int)(h * 0.12f));
            _headerTitle.Location = new Point((w - _headerTitle.PreferredWidth) / 2, _headerShield.Bottom + (int)(15 * _scale));
            _headerSubtitle.Location = new Point((w - _headerSubtitle.PreferredWidth) / 2, _headerTitle.Bottom + (int)(30 * _scale));

            int dividerY = _headerSubtitle.Bottom + (int)(25 * _scale);
            int dividerWidth = _dividerLeft.Width;
            _dividerLeft.Location = new Point(w / 2 - dividerWidth - (int)(14 * _scale), dividerY);
            _dividerRight.Location = new Point(w / 2 + (int)(14 * _scale), dividerY);
            _dividerGlyph.Location = new Point(w / 2 - (int)(8 * _scale), dividerY - (int)(10 * _scale));

            // Card (clamped so it never pushes past the bottom of short screens)
            int cardY = _dividerLeft.Bottom + (int)(34 * _scale);
            cardY = Math.Min(cardY, h - _cardPanel.Height - (int)(85 * _scale));
            cardY = Math.Max(cardY, (int)(8 * _scale));
            _cardPanel.Location = new Point((w - _cardPanel.Width) / 2, cardY);

            // Feedback re-centers when its text changes size.
            if (_feedback.Visible)
            {
                _feedback.Location = new Point((_cardPanel.Width - _feedback.Width) / 2, (int)(335 * _scale));
            }

            // Footer brand (bottom-left)
            _footerShield.Location = new Point((int)(30 * _scale), h - _footerShield.Height - (int)(25 * _scale));
            _footerTitle.Location = new Point(_footerShield.Right + (int)(10 * _scale), _footerShield.Top + (int)(2 * _scale));
            _footerTag.Location = new Point(_footerShield.Right + (int)(10 * _scale), _footerShield.Top + (int)(26 * _scale));

// Admin pill (bottom-right)
            _adminPanel.Location = new Point(w - _adminPanel.Width - (int)(30 * _scale), h - _adminPanel.Height - (int)(30 * _scale));

            if (_creditsButton != null)
            {
                _creditsButton.Location = new Point(
                    (w - _creditsButton.Width) / 2,
                    _adminPanel.Top + (_adminPanel.Height - _creditsButton.Height) / 2);
            }

            // Internet status pill (just left of the admin sign-in)
            if (_internetStatus != null)
            {
                _internetStatus.Location = new Point(
                    _adminPanel.Left - _internetStatus.Width - (int)(16 * _scale),
                    _adminPanel.Top + (_adminPanel.Height - _internetStatus.Height) / 2);
            }

            if (_creditsOverlay != null)
            {
                _creditsOverlay.Bounds = new Rectangle(0, 0, w, h);
                var headerHeight = Math.Max(38, (int)(58 * _scale));
                _creditsHeader.Bounds = new Rectangle(0, 0, w, headerHeight);
                _creditsTitle.Location = new Point(
                    (int)(24 * _scale),
                    (headerHeight - _creditsTitle.PreferredHeight) / 2);
                _creditsCloseButton.Location = new Point(
                    w - _creditsCloseButton.Width - (int)(20 * _scale),
                    (headerHeight - _creditsCloseButton.Height) / 2);

                var marginX = Math.Max(8, (int)(24 * _scale));
                var marginBottom = Math.Max(8, (int)(20 * _scale));
                var imageTop = headerHeight + Math.Max(8, (int)(16 * _scale));
                _creditsImage.Bounds = new Rectangle(
                    marginX,
                    imageTop,
                    Math.Max(40, w - marginX * 2),
                    Math.Max(40, h - imageTop - marginBottom));
                _creditsFallback.Bounds = _creditsImage.Bounds;
            }
        }

        // ------------------------------------------------------------------
        // Access code submission wiring.
        // ------------------------------------------------------------------
        /// <summary>
        /// Clears the previous session's state so the overlay can be shown again
        /// (re-enabled input, empty field, hidden feedback / loading overlay).
        /// </summary>
        private void ResetState()
        {
            CloseCredits();
            _codeBox.Enabled = true;
            _submitButton.Enabled = true;
            _codeBox.Text = HintText;
            _codeBox.ForeColor = HintColor;
            _feedback.Visible = false;
            _overlay.Hide();
        }

        private async void SubmitCode()
        {
            var code = _codeBox.Text.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(code) || code == HintText.ToUpperInvariant())
            {
                return;
            }

            _codeBox.Enabled = false;
            _submitButton.Enabled = false;
            _overlay.Show("Validating access key...");

            try
            {
                var handler = AccessCodeSubmitted;
                var ok = handler != null && await handler(code);
                if (!ok)
                {
                    _codeBox.Enabled = true;
                    _submitButton.Enabled = true;
                    _codeBox.SelectAll();
                    _codeBox.Focus();
                }
            }
            finally
            {
                _overlay.Hide();
            }
        }

        private void ShowHint(bool hint)
        {
            if (hint && string.IsNullOrEmpty(_codeBox.Text))
            {
                _codeBox.Text = HintText;
                _codeBox.ForeColor = HintColor;
            }
            else if (!hint && string.Equals(_codeBox.Text, HintText, StringComparison.OrdinalIgnoreCase))
            {
                _codeBox.Text = string.Empty;
                _codeBox.ForeColor = TextColor;
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // Block Tab so focus stays on the access-key field, but let normal
            // character input through (Alt+F4 is handled in WndProc).
            if ((keyData & Keys.KeyCode) == Keys.Tab)
            {
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private static string LetterSpace(string text, int spaces)
        {
            var gap = new string(' ', spaces);
            return string.Join(gap, text.ToCharArray().Select(c => c.ToString()));
        }

        private static void RoundRightCorners(Control control, int radius)
        {
            if (radius <= 0)
            {
                return;
            }

            var d = radius * 2;
            var w = control.Width;
            var h = control.Height;
            using (var path = new GraphicsPath())
            {
                path.AddLine(0, 0, w - radius, 0);
                path.AddArc(w - d, 0, d, d, 270, 90);
                path.AddArc(w - d, h - d, d, d, 0, 90);
                path.AddLine(w - radius, h, 0, h);
                path.CloseFigure();
                control.Region = new Region(path);
            }
        }

        // Layout element references (populated by the Build* methods).
        private PictureBox _headerShield;
        private Label _headerTitle;
        private Label _headerSubtitle;
        private WinPanel _dividerLeft;
        private WinPanel _dividerRight;
        private Label _dividerGlyph;
        private PictureBox _footerShield;
        private Label _footerTitle;
        private Label _footerTag;
        private RoundedPanel _adminPanel;
    }

    // ----------------------------------------------------------------------
    // Shared ReaLTaiizor Material skin: maroon palette. Contained accent
    // buttons render white text on maroon (WHITE text shade) while the input
    // keeps LIGHT-theme dark text on its white pill.
    // ----------------------------------------------------------------------
    internal static class MaroonSkin
    {
        public static void Apply()
        {
            var skin = MaterialSkinManager.Instance;
            skin.Theme = MaterialSkinManager.Themes.LIGHT;
            skin.ColorScheme = new MaterialColorScheme(
                Color.FromArgb(255, 128, 0, 0),
                Color.FromArgb(255, 90, 0, 0),
                Color.FromArgb(255, 160, 40, 40),
                Color.FromArgb(255, 96, 14, 22),
                MaterialTextShade.WHITE);
        }
    }

    // ----------------------------------------------------------------------
    // A Panel that clips itself to a rounded-rectangle region and can draw
    // a soft border. Used for the login card and the white input pill.
    // ----------------------------------------------------------------------
    public class RoundedPanel : WinPanel
    {
        public int CornerRadius { get; set; } = 14;
        public Color BorderColor { get; set; } = Color.Transparent;
        public int BorderThickness { get; set; } = 1;

        public RoundedPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                      ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = RoundedRect(rect, CornerRadius))
            {
                Region = new Region(path);
                using (var fill = new SolidBrush(BackColor))
                {
                    e.Graphics.FillPath(fill, path);
                }

                if (BorderColor != Color.Transparent && BorderThickness > 0)
                {
                    using (var pen = new Pen(BorderColor, BorderThickness))
                    {
                        e.Graphics.DrawPath(pen, path);
                    }
                }
            }
            base.OnPaint(e);
        }
    }

    // ----------------------------------------------------------------------
    // Lightweight GDI+ shield-with-padlock icon, drawn to match the logo
    // mark in the mockup (no external image required).
    // ----------------------------------------------------------------------
    public class ShieldIcon : Control
    {
        public Color ShieldColor { get; set; } = Color.White;

        public ShieldIcon()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                      ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float w = Width, h = Height;

            using (var shieldPath = new GraphicsPath())
            {
                shieldPath.AddLines(new[]
                {
                    new PointF(w * 0.5f, 0),
                    new PointF(w * 0.95f, h * 0.18f),
                    new PointF(w * 0.95f, h * 0.55f),
                    new PointF(w * 0.5f, h),
                    new PointF(w * 0.05f, h * 0.55f),
                    new PointF(w * 0.05f, h * 0.18f),
                });
                shieldPath.CloseFigure();

                using (var pen = new Pen(ShieldColor, 3f))
                {
                    g.DrawPath(pen, shieldPath);
                }
            }

            // padlock body
            float lockW = w * 0.34f, lockH = h * 0.28f;
            float lockX = (w - lockW) / 2f, lockY = h * 0.5f;
            using (var lockBrush = new SolidBrush(ShieldColor))
            {
                g.FillRectangle(lockBrush, lockX, lockY, lockW, lockH);
            }

            // padlock shackle
            float shackleW = lockW * 0.6f;
            var shackleRect = new RectangleF(lockX + (lockW - shackleW) / 2f, lockY - shackleW * 0.55f, shackleW, shackleW);
            using (var pen = new Pen(ShieldColor, 3f))
            {
                g.DrawArc(pen, shackleRect, 180, 180);
            }
        }
    }

    internal static class ControlExtensions
    {
        public static void InvokeIfNeeded(this Control control, Action action)
        {
            if (control.InvokeRequired)
            {
                control.BeginInvoke(action);
            }
            else
            {
                action();
            }
        }
    }
}

