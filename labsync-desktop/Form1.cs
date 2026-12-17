using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows.Forms;
using ReaLTaiizor.Controls;
using WinCheckBox = System.Windows.Forms.CheckBox;
using WinPanel = System.Windows.Forms.Panel;

namespace labsync_desktop
{
    public partial class Form1 : Form
    {
        private static readonly Color ColGreen = Color.FromArgb(46, 160, 67);
        private static readonly Color ColRed = Color.FromArgb(200, 40, 40);
        private static readonly Color ColGray = Color.FromArgb(120, 120, 120);

        private AgentWorker _worker;
        private readonly bool _autoStart;

        private MaterialButton _lockButton;
        private MaterialButton _adminPasswordButton;
        private MaterialButton _registerButton;
        private MaterialButton _unregisterButton;
        private MaterialButton _reconnectButton;
        private MaterialButton _autoLockButton;
        private MaterialButton _lanButton;
        private LoadingOverlay _overlay;
        private WinCheckBox _autoStartCheck;
        private TextBox _logBox;

        private RoundedPanel _deviceCard;
        private RoundedPanel _internetCard;
        private RoundedPanel _serverCard;
        private RoundedPanel _lockCard;
        private Label _deviceValue;
        private Label _deviceSub;
        private Label _internetValue;
        private Label _serverValue;
        private Label _lockValue;
        private Label _lockSub;

        private readonly Timer _uiTimer;
        private readonly Timer _internetTimer;
        private bool _internetAvailable;
        private bool _internetChecked;
        private NotifyIcon _trayIcon;
        private bool _exiting;
        private bool _suppressAutoStartCheck;
        private DateTime _nextUpdateCheckUtc = DateTime.UtcNow.AddHours(6);
        private readonly List<string> _pendingFileNotices = new List<string>();

        public Form1(bool autoStart = false)
        {
            _autoStart = autoStart;

            MaroonSkin.Apply();

            Text = "LABSYNC Agent";
            Icon = Properties.Resources.icon;
            ClientSize = new Size(1000, 640);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 10);
            MinimumSize = new Size(800, 560);
            BackColor = Color.FromArgb(240, 240, 240);
            FormClosing += Form1_FormClosing;

            BuildLog();
            BuildActions();
            BuildStatusCards();
            BuildHeader();
            BuildTray();
            AttachOverlay();

            LanService.Log += OnLanLog;
            LanService.StatusChanged += OnLanStatusChanged;
            LanService.FileReceived += OnLanFileReceived;

            _uiTimer = new Timer { Interval = 1000 };
            _uiTimer.Tick += (s, e) =>
            {
                RefreshStatus();
                CheckAutoLock();

                if (DateTime.UtcNow >= _nextUpdateCheckUtc)
                {
                    _nextUpdateCheckUtc = DateTime.UtcNow.AddHours(6);
                    _ = CheckForUpdatesAsync();
                }
            };
            _uiTimer.Start();

            _internetTimer = new Timer { Interval = 15000 };
            _internetTimer.Tick += (s, e) => CheckInternet();
            _internetTimer.Start();

            Shown += Form1_Shown;
        }

        // ------------------------------------------------------------------
        // UI construction
        // ------------------------------------------------------------------
        private void BuildHeader()
        {
            var header = new WinPanel
            {
                Dock = DockStyle.Top,
                Height = 68,
                BackColor = Color.FromArgb(128, 0, 0),
            };

            var logoBox = new PictureBox
            {
                Image = Properties.Resources.logo,
                SizeMode = PictureBoxSizeMode.Zoom,
                Size = new Size(40, 40),
                Location = new Point(14, 14),
                BackColor = Color.Transparent,
            };

            var title = new Label
            {
                Text = "LABSYNC AGENT",
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 18, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(62, 12),
            };

            var subtitle = new Label
            {
                Text = "Laboratory PC Dashboard",
                ForeColor = Color.FromArgb(220, 220, 220),
                Font = new Font("Segoe UI", 10),
                AutoSize = true,
                Location = new Point(63, 42),
            };

            var version = new Label
            {
                Text = "Version " + AgentConfig.AgentVersion,
                ForeColor = Color.FromArgb(220, 220, 220),
                Font = new Font("Segoe UI", 10, FontStyle.Bold),
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleRight,
                Size = new Size(140, 24),
                Location = new Point(header.Width - 154, 22),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
            };

            header.Controls.Add(logoBox);
            header.Controls.Add(title);
            header.Controls.Add(subtitle);
            header.Controls.Add(version);
            Controls.Add(header);
        }

        private void BuildStatusCards()
        {
            var flow = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 118,
                Padding = new Padding(16, 14, 16, 0),
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                BackColor = Color.FromArgb(240, 240, 240),
            };

            _deviceCard = CreateCard("DEVICE", AgentConfig.DeviceIdentifier, out _deviceValue, out _deviceSub);
            _internetCard = CreateCard("INTERNET", "Checking...", out _internetValue, out var internetSub);
            _serverCard = CreateCard("SERVER", "Unregistered", out _serverValue, out var serverSub);
            _lockCard = CreateCard("LOCK", "Unlocked", out _lockValue, out _lockSub);
            internetSub.Text = "Public network probe";
            serverSub.Text = "Registration / connection";

            flow.Controls.Add(_deviceCard);
            flow.Controls.Add(_internetCard);
            flow.Controls.Add(_serverCard);
            flow.Controls.Add(_lockCard);

            flow.Resize += (s, e) => ApplyCardWidths(flow);
            ApplyCardWidths(flow);

            Controls.Add(flow);
        }

        private void ApplyCardWidths(FlowLayoutPanel flow)
        {
            const int gap = 14;
            var width = (flow.ClientSize.Width - flow.Padding.Horizontal - 3 * gap) / 4;
            if (width < 150)
            {
                width = 150;
            }
            foreach (Control card in flow.Controls)
            {
                card.Width = width;
            }
        }

        private RoundedPanel CreateCard(string title, string value, out Label valueLabel, out Label subLabel)
        {
            var card = new RoundedPanel
            {
                Size = new Size(220, 92),
                Margin = new Padding(0, 0, 14, 0),
                BackColor = Color.White,
                BorderColor = Color.FromArgb(230, 230, 230),
                BorderThickness = 1,
                CornerRadius = 10,
            };

            var t = new Label
            {
                Text = title,
                Font = new Font("Segoe UI", 9, FontStyle.Bold),
                ForeColor = Color.FromArgb(150, 150, 150),
                AutoSize = true,
                Location = new Point(14, 10),
            };

            valueLabel = new Label
            {
                Text = value,
                Font = new Font("Segoe UI", 13, FontStyle.Bold),
                ForeColor = Color.FromArgb(60, 60, 60),
                AutoSize = true,
                Location = new Point(14, 30),
            };

            subLabel = new Label
            {
                Text = string.Empty,
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Color.FromArgb(130, 130, 130),
                AutoSize = true,
                Location = new Point(14, 58),
            };

            card.Controls.Add(t);
            card.Controls.Add(valueLabel);
            card.Controls.Add(subLabel);
            return card;
        }

        private void BuildActions()
        {
            var panel = new WinPanel
            {
                Dock = DockStyle.Top,
                Height = 104,
                BackColor = Color.White,
            };

            // Row 2 (added first so row 1 docks on top).
            var row2 = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 52,
                Padding = new Padding(16, 10, 16, 0),
                WrapContents = false,
                BackColor = Color.White,
            };

            _adminPasswordButton = MakeActionButton("Change Admin Password", 200);
            _adminPasswordButton.Click += (s, e) => ChangeAdminPassword();

            _autoStartCheck = new WinCheckBox
            {
                Text = "Start with Windows (auto-lock after restart)",
                AutoSize = true,
                Margin = new Padding(14, 12, 0, 0),
                Checked = AutoStart.IsEnabled(),
                ForeColor = Color.FromArgb(60, 60, 60),
                Cursor = Cursors.Hand,
            };
            _autoStartCheck.CheckedChanged += (s, e) =>
            {
                if (_suppressAutoStartCheck) return;
                var desired = _autoStartCheck.Checked;
                // Revert UI until admin authenticates.
                _suppressAutoStartCheck = true;
                _autoStartCheck.Checked = !desired;
                _suppressAutoStartCheck = false;

                // If no local admin password, force creation first.
                if (!AdminCredentialStore.HasLocalHash())
                {
                    if (MessageBox.Show(this,
                            "No admin password is set. An admin password must be set before changing Start with Windows.\r\n\r\nSet it now?",
                            "LABSYNC", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    {
                        return;
                    }
                    using (var dlg = new AdminPasswordForm())
                    {
                        if (dlg.ShowDialog(this) != DialogResult.OK) return;
                        var newHash = OfflineUnlock.CreateHash(dlg.NewPassword);
                        AdminCredentialStore.SaveHash(newHash, true);
                        Log("Admin password set.");
                        if (_worker != null && !string.IsNullOrEmpty(_worker.DeviceToken))
                            _worker.SetAdminPassword(newHash);
                        else
                            Log("Agent is offline; the password will sync when the agent reconnects.");
                    }
                    // Password now set — apply the pending toggle directly (user already proved ownership by setting it).
                    _suppressAutoStartCheck = true;
                    _autoStartCheck.Checked = desired;
                    _suppressAutoStartCheck = false;
                    if (desired)
                    {
                        AutoStart.Enable();
                        Log("Auto-start enabled.");
                    }
                    else
                    {
                        AutoStart.Disable();
                        Log("Auto-start disabled.");
                    }
                    RefreshStatus();
                    return;
                }

                // Require admin password for the toggle itself.
                var hash = AdminCredentialStore.LoadHash();
                using (var prompt = new OfflineUnlockPrompt(
                    "Enter the admin password to " + (desired ? "enable" : "disable") + " Start with Windows:",
                    "LABSYNC", desired ? "Enable" : "Disable"))
                {
                    if (prompt.ShowDialog(this) != DialogResult.OK) return;
                    if (string.IsNullOrWhiteSpace(hash) || !OfflineUnlock.Verify(prompt.Credential, hash))
                    {
                        MessageBox.Show(this, "Incorrect admin password.",
                            "LABSYNC", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                }

                _suppressAutoStartCheck = true;
                _autoStartCheck.Checked = desired;
                _suppressAutoStartCheck = false;
                if (desired)
                {
                    AutoStart.Enable();
                    Log("Auto-start enabled.");
                }
                else
                {
                    AutoStart.Disable();
                    Log("Auto-start disabled.");
                }
                RefreshStatus();
            };

            _lanButton = MakeActionButton("LAN Settings", 150);
            _lanButton.Click += (s, e) => OpenLanSettings();

            row2.Controls.Add(_adminPasswordButton);
            row2.Controls.Add(_lanButton);
            row2.Controls.Add(_autoStartCheck);

            // Row 1: action buttons (uniform width) + loading spinner.
            var row1 = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 52,
                Padding = new Padding(16, 12, 16, 0),
                WrapContents = false,
                BackColor = Color.White,
            };

            _lockButton = MakeActionButton("Enable Lock", 150);
            _lockButton.Click += (s, e) => EnableLock();

            _registerButton = MakeActionButton("Register PC", 150);
            _registerButton.Click += async (s, e) => await RegisterDeviceAsync(showOnError: true);

            _unregisterButton = MakeActionButton("Unregister", 150);
            _unregisterButton.Click += async (s, e) => await UnregisterDeviceAsync();

            _reconnectButton = MakeActionButton("Reconnect", 150);
            _reconnectButton.Click += async (s, e) => await ReconnectAsync();

            _autoLockButton = MakeActionButton("Auto-Lock", 150);
            _autoLockButton.Click += (s, e) => OpenAutoLockSettings();

            row1.Controls.Add(_lockButton);
            row1.Controls.Add(_registerButton);
            row1.Controls.Add(_unregisterButton);
            row1.Controls.Add(_reconnectButton);
            row1.Controls.Add(_autoLockButton);

            panel.Controls.Add(row2);
            panel.Controls.Add(row1);
            Controls.Add(panel);
        }

        private void AttachOverlay()
        {
            _overlay = new LoadingOverlay();
            Controls.Add(_overlay);
            _overlay.Location = Point.Empty;
            _overlay.Size = ClientSize;
            _overlay.BringToFront();
        }

        private MaterialButton MakeActionButton(string text, int width)
        {
            return new MaterialButton
            {
                Text = text,
                Size = new Size(width, 40),
                AutoSize = false,
                UseAccentColor = true,
                Type = MaterialButton.MaterialButtonType.Contained,
                DrawShadows = false,
                Cursor = Cursors.Hand,
            };
        }

        private void ShowBusy(string message)
        {
            if (IsDisposed)
            {
                return;
            }
            _overlay.Show(message);
            _lockButton.Enabled = false;
            _adminPasswordButton.Enabled = false;
            _lanButton.Enabled = false;
            _registerButton.Enabled = false;
            _unregisterButton.Enabled = false;
            _reconnectButton.Enabled = false;
        }

        private void HideBusy()
        {
            if (IsDisposed)
            {
                return;
            }
            _overlay.Hide();
            _lockButton.Enabled = true;
            _adminPasswordButton.Enabled = true;
            _lanButton.Enabled = true;
            _registerButton.Enabled = true;
            _unregisterButton.Enabled = true;
            _reconnectButton.Enabled = true;
        }

        private void BuildLog()
        {
            var logLabel = new Label
            {
                Text = "Activity log",
                AutoSize = true,
                ForeColor = Color.FromArgb(150, 150, 150),
                Location = new Point(20, 4),
            };

            _logBox = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Font = new Font("Consolas", 9),
                BackColor = Color.FromArgb(28, 28, 28),
                ForeColor = Color.FromArgb(230, 230, 230),
                Dock = DockStyle.Fill,
            };

            var content = new WinPanel { Dock = DockStyle.Fill, Padding = new Padding(16, 28, 16, 16) };
            content.Controls.Add(_logBox);
            content.Controls.Add(logLabel);
            logLabel.BringToFront();
            Controls.Add(content);
        }

        // ------------------------------------------------------------------
        // System tray
        // ------------------------------------------------------------------
        private void BuildTray()
        {
            _trayIcon = new NotifyIcon
            {
                Icon = Properties.Resources.icon,
                Text = "LABSYNC Agent",
                Visible = true,
            };

            var menu = new ContextMenuStrip();
            menu.Items.Add("Open Dashboard", null, (s, e) => ShowDashboard());
            menu.Items.Add("Lock PC", null, (s, e) => EnableLock());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("LAN Settings", null, (s, e) => OpenLanSettings());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Check for Updates", null, async (s, e) => await CheckForUpdatesAsync(manual: true));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, (s, e) => ExitApplication());
            _trayIcon.ContextMenuStrip = menu;

            _trayIcon.DoubleClick += (s, e) => ShowDashboard();
        }

        private void ShowDashboard()
        {
            if (IsDisposed)
            {
                return;
            }
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
        }

        // ------------------------------------------------------------------
        // Self-update
        // ------------------------------------------------------------------
        private async Task CheckForUpdatesAsync(bool manual = false)
        {
            try
            {
                if (manual)
                {
                    Log("Checking for updates...");
                    if (!Visible)
                    {
                        _trayIcon?.ShowBalloonTip(2000, "LABSYNC", "Checking for updates...", ToolTipIcon.Info);
                    }
                    else
                    {
                        ShowBusy("Checking for updates...");
                    }
                }

                var info = await Updater.CheckForUpdateAsync();
                if (manual && Visible)
                {
                    try { HideBusy(); } catch { }
                }
                if (info == null)
                {
                    if (manual)
                    {
                        // Could be up-to-date or a transient/API error (Updater logs to error.log).
                        var msg = $"You are up to date.\nCurrent version: {AgentConfig.AgentVersion}";
                        string lastError = null;
                        try
                        {
                            if (File.Exists(ErrorLogPath) && (DateTime.Now - File.GetLastWriteTime(ErrorLogPath)).TotalSeconds < 60)
                            {
                                var lines = File.ReadAllLines(ErrorLogPath);
                                for (int i = lines.Length - 1; i >= 0; i--)
                                {
                                    var l = lines[i];
                                    if (l.IndexOf("GitHub", StringComparison.OrdinalIgnoreCase) >= 0
                                        || l.IndexOf("Update check failed", StringComparison.OrdinalIgnoreCase) >= 0
                                        || l.IndexOf("release check failed", StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        lastError = l.Trim();
                                        // include timestamp + message, limit length
                                        if (lastError.Length > 300) lastError = lastError.Substring(0, 300) + "...";
                                        break;
                                    }
                                }
                            }
                        }
                        catch { /* best effort */ }
                        if (!string.IsNullOrEmpty(lastError))
                        {
                            msg = $"Update check finished with a warning:\n{lastError}\n\nCurrent version: {AgentConfig.AgentVersion}\n\nIf you expected an update, check {ErrorLogPath} for details.";
                            MessageBox.Show(msg, "LABSYNC", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                        else
                        {
                            MessageBox.Show(msg, "LABSYNC", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        }
                    }
                    return;
                }

                Log("Update available: v" + info.Version);
                if (LockStateStore.WasLocked())
                {
                    Log("PC is locked; update deferred.");
                    if (manual)
                    {
                        MessageBox.Show(
                            $"Update v{info.Version} is available but the PC is locked.\nUnlock the PC to apply the update.",
                            "LABSYNC", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    return;
                }

                Log("Downloading update v" + info.Version + "...");
                if (manual)
                {
                    // Give immediate feedback; the overlay is only visible when dashboard is open.
                    if (Visible) ShowBusy($"Downloading update v{info.Version}...");
                    else
                    {
                        _trayIcon?.ShowBalloonTip(3000, "LABSYNC", $"Downloading update v{info.Version}...", ToolTipIcon.Info);
                    }
                }

                var staging = await Updater.DownloadAndStageAsync(info);
                if (staging == null)
                {
                    Log("Update download failed.");
                    if (manual)
                    {
                        if (Visible) HideBusy();
                        MessageBox.Show(
                            $"Update download failed.\nSee {ErrorLogPath} for details.",
                            "LABSYNC", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                    return;
                }

                Log("Applying update v" + info.Version + "...");
                if (manual && Visible) HideBusy();
                if (manual)
                {
                    _trayIcon?.ShowBalloonTip(3000, "LABSYNC", $"Applying update v{info.Version}...", ToolTipIcon.Info);
                }

                var install = Path.GetDirectoryName(Application.ExecutablePath) ?? string.Empty;
                var mode = _autoStart ? "--autostart" : "";

                Process.Start(new ProcessStartInfo
                {
                    FileName = Path.Combine(staging, "labsync-desktop.exe"),
                    Arguments = "--selfupdate \"" + staging + "\" \"" + install + "\" " + mode,
                    UseShellExecute = true,
                });

                _exiting = true;
                Close();
            }
            catch (Exception ex)
            {
                LogError(ex);
                if (manual)
                {
                    try { if (Visible) HideBusy(); } catch { }
                    MessageBox.Show(
                        $"Update check failed: {ex.Message}\nSee {ErrorLogPath} for details.",
                        "LABSYNC", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void ExitApplication()
        {
            try
            {
                var hash = AdminCredentialStore.LoadHash();
                if (string.IsNullOrWhiteSpace(hash))
                {
                    if (MessageBox.Show(this,
                            "No admin password is set.\r\n\r\nStop the agent anyway?",
                            "LABSYNC", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    {
                        return;
                    }
                }
                else
                {
                    using (var prompt = new OfflineUnlockPrompt(
                        "Enter the admin password to stop the agent:", "Stop Agent", "Stop"))
                    {
                        if (prompt.ShowDialog(this) != DialogResult.OK)
                        {
                            return;
                        }
                        if (!OfflineUnlock.Verify(prompt.Credential, hash))
                        {
                            MessageBox.Show(this, "Incorrect admin password.",
                                "LABSYNC", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            return;
                        }
                    }
                }

                _exiting = true;
                Close();
            }
            catch (Exception ex)
            {
                LogError(ex);
                MessageBox.Show(this,
                    "Could not stop the agent. See " + ErrorLogPath,
                    "LABSYNC", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // ------------------------------------------------------------------
        // Behavior
        // ------------------------------------------------------------------
        private async void Form1_Shown(object sender, EventArgs e)
        {
            Log("Agent ready. Hostname: " + Environment.MachineName);
            StartLanService();
            CheckInternet();
            _ = CheckForUpdatesAsync();

            var registered = !string.IsNullOrEmpty(TokenStore.Load());

            if (_autoStart)
            {
                await EnsureConnectedAsync();
                if (LockStateStore.WasLocked())
                {
                    Log("Locked state detected from the previous session; re-locking.");
                    CommandExecutor.Lock(null);
                    _worker?.SetLockState("locked");
                    RefreshStatus();
                }
                else
                {
                    var autoMin = AutoLock.Minutes;
                    if (autoMin > 0)
                    {
                        Log("Auto-start auto-lock: " + autoMin + " min policy active; locking immediately after restart.");
                        CommandExecutor.Lock(null);
                        _worker?.SetLockState("locked");
                        RefreshStatus();
                    }
                }
                return;
            }

            if (!registered)
            {
                if (MessageBox.Show(this,
                        "This PC is not registered with LabSync.\r\n\r\nRegister it now?",
                        "LABSYNC", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    var ok = await RegisterDeviceAsync(showOnError: true);
                    if (ok && !AdminCredentialStore.HasLocalHash())
                    {
                        if (MessageBox.Show(this,
                                "PC registered. Set the lock screen admin password now?",
                                "LABSYNC", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                        {
                            ChangeAdminPassword();
                        }
                    }
                }
                RefreshStatus();
                return;
            }

            await EnsureConnectedAsync();
            if (LockStateStore.WasLocked())
            {
                Log("Locked state detected from the previous session; re-locking.");
                CommandExecutor.Lock(null);
                _worker?.SetLockState("locked");
                RefreshStatus();
            }
        }

        private async Task EnsureConnectedAsync()
        {
            if (string.IsNullOrEmpty(TokenStore.Load()))
            {
                return;
            }

            if (_worker == null)
            {
                _worker = new AgentWorker();
                _worker.Log += Log;
                _worker.StateChanged += status => SafeInvoke(RefreshStatus);
            }

            if (_worker.IsRunning)
            {
                return;
            }

            ShowBusy("Connecting...");
            try
            {
                await _worker.StartAsync();
                Log("Agent connected.");
            }
            catch (LabSyncApiException ex) when (ex.StatusCode == 401)
            {
                Log("Stored device registration was rejected by the server. Re-register this PC.");
                TokenStore.Clear();
                RefreshStatus();
                if (!_autoStart)
                {
                    await PromptReRegisterAsync();
                }
            }
            catch (Exception ex)
            {
                Log("Connection failed: " + ex.Message);
            }
            finally
            {
                HideBusy();
                RefreshStatus();
            }
        }

        private async Task PromptReRegisterAsync()
        {
            if (!string.IsNullOrEmpty(TokenStore.Load()))
            {
                return;
            }

            if (MessageBox.Show(this,
                    "This PC's registration is no longer valid on the server.\r\n\r\nRegister it again now?",
                    "LABSYNC", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                await RegisterDeviceAsync(showOnError: true);
            }
        }

        private async Task ReconnectAsync()
        {
            Log("Reconnecting...");
            ShowBusy("Reconnecting...");
            try
            {
                if (_worker != null && _worker.IsRunning)
                {
                    try
                    {
                        await _worker.StopAsync();
                    }
                    catch
                    {
                        // Best effort.
                    }
                }
                await EnsureConnectedAsync();
            }
            finally
            {
                HideBusy();
            }
        }

        private async Task<bool> RegisterDeviceAsync(bool showOnError)
        {
            using (var dialog = new RegistrationForm())
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return false;
                }

                try
                {
                    ShowBusy("Registering...");
                    if (_worker == null)
                    {
                        _worker = new AgentWorker();
                        _worker.Log += Log;
                        _worker.StateChanged += status => SafeInvoke(RefreshStatus);
                    }

                    await _worker.RegisterAsync(dialog.DeviceIdentifier, dialog.LaboratoryCode, dialog.UnitNumber, dialog.Specs);
                    Log($"Registered {dialog.DeviceIdentifier} as {dialog.LaboratoryCode} unit {dialog.UnitNumber}.");
                    await EnsureConnectedAsync();
                    return true;
                }
                catch (Exception ex)
                {
                    Log("Registration failed: " + ex.Message);
                    if (showOnError)
                    {
                        MessageBox.Show(this, "Registration failed: " + ex.Message,
                            "LABSYNC", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                    return false;
                }
                finally
                {
                    HideBusy();
                    RefreshStatus();
                }
            }
        }

        private async Task UnregisterDeviceAsync()
        {
            using (var prompt = new OfflineUnlockPrompt("Enter the admin password to unregister this PC:", "Unregister PC"))
            {
                if (prompt.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                try
                {
                    ShowBusy("Unregistering...");
                    if (_worker == null)
                    {
                        _worker = new AgentWorker();
                        _worker.Log += Log;
                        _worker.StateChanged += status => SafeInvoke(RefreshStatus);
                    }
                    else if (_worker.IsRunning)
                    {
                        await _worker.StopAsync();
                    }

                    await _worker.UnregisterAsync(prompt.Credential);
                    Log("Device unregistered.");
                }
                catch (Exception ex)
                {
                    Log("Unregister failed: " + ex.Message);
                    MessageBox.Show(this, ex.Message,
                        "LABSYNC", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                finally
                {
                    HideBusy();
                    RefreshStatus();
                }
            }
        }

        private void EnableLock()
        {
            Log("Locking PC...");
            CommandExecutor.Lock(null);
            _worker?.SetLockState("locked");
            RefreshStatus();
        }

        /// <summary>
        /// Locks the PC automatically when the user has been idle for the configured
        /// timeout (checked every second by the UI timer).
        /// </summary>
        private void CheckAutoLock()
        {
            if (IsDisposed || LockStateStore.WasLocked())
            {
                return;
            }

            var minutes = AutoLock.Minutes;
            if (minutes <= 0)
            {
                return;
            }

            if (AutoLock.IdleSeconds() >= minutes * 60)
            {
                Log("Auto-lock: no activity for " + minutes + " minute(s). Locking...");
                CommandExecutor.Lock(null);
                _worker?.SetLockState("locked");
                RefreshStatus();
            }
        }

        private void OpenAutoLockSettings()
        {
            using (var dialog = new AutoLockSettingsForm(AutoLock.Minutes))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                AutoLock.Minutes = dialog.Minutes;
                Log("Auto-lock timeout set to " + (dialog.Minutes > 0 ? dialog.Minutes + " minute(s)." : "off."));
                RefreshStatus();
            }
        }

        private void StartLanService()
        {
            try
            {
                var settings = LanSettingsStore.Load();
                LanService.Start(settings);
                if (!settings.IsEnabled)
                {
                    Log("LAN mode is off.");
                }
            }
            catch (Exception ex)
            {
                Log("LAN start failed: " + ex.Message);
                if (!_autoStart)
                {
                    MessageBox.Show(this, "LAN start failed: " + ex.Message,
                        "LABSYNC", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private void OnLanLog(string message)
        {
            Log(message);
        }

        private void OnLanStatusChanged()
        {
            SafeInvoke(RefreshStatus);
        }

        private void OnLanFileReceived(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            var fileName = Path.GetFileName(path);
            SafeInvoke(() =>
            {
                if (LockStateStore.WasLocked() || _trayIcon == null || !_trayIcon.Visible)
                {
                    _pendingFileNotices.Add(fileName);
                    if (_pendingFileNotices.Count > 5)
                    {
                        _pendingFileNotices.RemoveAt(0);
                    }
                    return;
                }

                ShowFileNotice(fileName);
            });
        }

        private void ShowFileNotice(string fileName)
        {
            try
            {
                _trayIcon?.ShowBalloonTip(
                    4000,
                    "LABSYNC",
                    "File received: " + fileName + "\r\nSaved to Downloads\\LabSync",
                    ToolTipIcon.Info);
            }
            catch
            {
            }
        }

        private bool RequireAdmin(string action)
        {
            var justSet = false;
            if (!AdminCredentialStore.HasLocalHash())
            {
                if (MessageBox.Show(this,
                        "No admin password is set. An admin password is required to " + action + ".\r\n\r\nSet it now?",
                        "LABSYNC", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                {
                    return false;
                }

                ChangeAdminPassword();
                if (!AdminCredentialStore.HasLocalHash())
                {
                    return false;
                }
                justSet = true;
            }

            if (justSet)
            {
                return true;
            }

            var hash = AdminCredentialStore.LoadHash();
            using (var prompt = new OfflineUnlockPrompt(
                "Enter the admin password to " + action + ":", "LABSYNC", "Continue"))
            {
                if (prompt.ShowDialog(this) != DialogResult.OK)
                {
                    return false;
                }
                if (string.IsNullOrWhiteSpace(hash) || !OfflineUnlock.Verify(prompt.Credential, hash))
                {
                    MessageBox.Show(this, "Incorrect admin password.",
                        "LABSYNC", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
            }

            return true;
        }

        private void OpenLanSettings()
        {
            if (!RequireAdmin("change LAN settings"))
            {
                return;
            }

            using (var dialog = new LanSettingsForm(LanSettingsStore.Load()))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                try
                {
                    LanSettingsStore.Save(dialog.Settings);
                    LanService.Start(dialog.Settings);
                    Log("LAN settings saved. Mode: " + dialog.Settings.Role + ".");
                }
                catch (Exception ex)
                {
                    Log("LAN settings could not be applied: " + ex.Message);
                    MessageBox.Show(this, "LAN settings could not be applied: " + ex.Message,
                        "LABSYNC", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void ChangeAdminPassword()
        {
            using (var dialog = new AdminPasswordForm())
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                var hash = OfflineUnlock.CreateHash(dialog.NewPassword);
                AdminCredentialStore.SaveHash(hash, true);
                Log("Admin password updated locally.");

                if (_worker != null && !string.IsNullOrEmpty(_worker.DeviceToken))
                {
                    _worker.SetAdminPassword(hash);
                }
                else
                {
                    Log("Agent is offline; the password will sync when the agent reconnects.");
                }
            }
        }

        private void CheckInternet()
        {
            Task.Run(() =>
            {
                var ok = InternetIsReachable();
                SafeInvoke(() =>
                {
                    _internetAvailable = ok;
                    _internetChecked = true;
                    RefreshStatus();
                });
            });
        }

        private static bool InternetIsReachable()
        {
            try
            {
                using (var client = new TcpClient())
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

        private void RefreshStatus()
        {
            if (IsDisposed)
            {
                return;
            }

            var registered = !string.IsNullOrEmpty(TokenStore.Load());
            var status = _worker?.Status ?? "Stopped";

            if (!registered)
            {
                _serverValue.Text = "Unregistered";
                _serverValue.ForeColor = ColGray;
            }
            else if (status == "Online")
            {
                _serverValue.Text = "Connected";
                _serverValue.ForeColor = ColGreen;
            }
            else if (status == "Offline" || status == "Error" || status == "Stopped")
            {
                _serverValue.Text = "Error";
                _serverValue.ForeColor = ColRed;
            }
            else
            {
                _serverValue.Text = "Connecting...";
                _serverValue.ForeColor = ColGray;
            }

            if (_internetChecked)
            {
                _internetValue.Text = _internetAvailable ? "Connected" : "Offline";
                _internetValue.ForeColor = _internetAvailable ? ColGreen : ColRed;
            }
            else
            {
                _internetValue.Text = "Checking...";
                _internetValue.ForeColor = ColGray;
            }

            var identifier = TokenStore.LoadIdentifier() ?? AgentConfig.DeviceIdentifier;
            _deviceValue.Text = identifier;
            _deviceSub.Text = _worker != null && _worker.LaboratoryCode != null
                ? _worker.LaboratoryCode + " unit " + _worker.UnitNumber + (registered ? "  -  registered" : "  -  not registered")
                : (registered ? "registered" : "not registered");
            _deviceValue.ForeColor = registered ? ColGreen : ColGray;

            var locked = LockStateStore.WasLocked();
            _lockValue.Text = locked ? "Locked" : "Unlocked";
            _lockValue.ForeColor = locked ? ColRed : ColGreen;
            var autoMin = AutoLock.Minutes;
            _lockSub.Text = autoMin > 0 ? "Auto-lock: " + autoMin + " min idle" : "Auto-lock: off";

            _registerButton.Visible = !registered;
            _unregisterButton.Visible = registered;
            _reconnectButton.Visible = registered;

            // While locked: hide the dashboard and the tray so students can only
            // see the lock overlay. On unlock the window stays hidden in the tray.
            if (_trayIcon != null)
            {
                if (locked)
                {
                    _trayIcon.Visible = false;
                    if (Visible)
                    {
                        Hide();
                    }
                }
                else
                {
                    _trayIcon.Visible = true;
                    if (_pendingFileNotices.Count > 0)
                    {
                        var latest = _pendingFileNotices[_pendingFileNotices.Count - 1];
                        _pendingFileNotices.Clear();
                        ShowFileNotice(latest);
                    }
                }
            }
        }

        private void Form1_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_exiting)
            {
                // Closing the window only hides it to the tray; the agent keeps running.
                e.Cancel = true;
                Hide();
                return;
            }

            try
            {
                _uiTimer.Stop();
                _internetTimer.Stop();

                LanService.Log -= OnLanLog;
                LanService.StatusChanged -= OnLanStatusChanged;
                LanService.FileReceived -= OnLanFileReceived;
                LanService.Stop();

                var tray = _trayIcon;
                _trayIcon = null;
                if (tray != null)
                {
                    tray.Visible = false;
                    tray.Dispose();
                }

                if (_worker != null)
                {
                    // Run the offline report + worker stop off the UI thread with a
                    // timeout so closing never blocks on a socket disconnect.
                    var worker = _worker;
                    var cleanup = Task.Run(() =>
                    {
                        try
                        {
                            worker.ReportOfflineAsync().GetAwaiter().GetResult();
                        }
                        catch
                        {
                            // Best effort; the server's scheduler catches stale devices.
                        }
                        try
                        {
                            worker.Dispose();
                        }
                        catch
                        {
                            // Best effort.
                        }
                    });
                    cleanup.Wait(TimeSpan.FromSeconds(5));
                }

                Watchdog.SetStopFlag();
                Watchdog.StopWatchdog();
                LockHarden.RestoreTaskManager();
            }
            catch (Exception ex)
            {
                // Never crash during shutdown; record the failure for diagnosis.
                LogError(ex);
            }
        }

        private static readonly string ErrorLogPath = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LABSYNC", "error.log");

        private static void LogError(Exception ex)
        {
            try
            {
                System.IO.File.AppendAllText(
                    ErrorLogPath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}{Environment.NewLine}");
            }
            catch
            {
                // Best effort.
            }
        }

        /// <summary>
        /// On a Windows shutdown / restart, report the PC offline before the
        /// process is terminated (best-effort; the server's scheduler catches
        /// hard kills and power loss anyway). Shutdown is allowed to proceed.
        /// </summary>
        protected override void WndProc(ref Message m)
        {
            const int WM_QUERYENDSESSION = 0x0011;
            if (m.Msg == WM_QUERYENDSESSION)
            {
                ReportOfflineOnShutdown();
            }
            base.WndProc(ref m);
        }

        private void ReportOfflineOnShutdown()
        {
            if (_worker == null)
            {
                return;
            }

            try
            {
                var report = Task.Run(() => _worker.ReportOfflineAsync());
                report.Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // Best effort; the scheduler marks the PC offline shortly after.
            }
        }

        private void Log(string message)
        {
            SafeInvoke(() => _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}"));
        }

        private void SafeInvoke(Action action)
        {
            if (IsDisposed)
            {
                return;
            }

            if (InvokeRequired)
            {
                try
                {
                    BeginInvoke(action);
                }
                catch (InvalidOperationException)
                {
                    // Form is closing.
                }
            }
            else
            {
                action();
            }
        }
    }
}
