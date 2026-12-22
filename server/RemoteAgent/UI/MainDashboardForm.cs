using System.Diagnostics;
using System.Drawing;
using System.Media;
using System.Net.NetworkInformation;
using System.Windows.Forms;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using QRCoder;
using RemoteAgent.Configuration;
using RemoteAgent.Core;
using RemoteAgent.Network;
using RemoteAgent.Security;

namespace RemoteAgent.UI;

public class MainDashboardForm : Form
{
    private sealed record PairedDeviceListItem(string DeviceId, string DisplayText)
    {
        public override string ToString() => DisplayText;
    }

    private readonly AgentOptions _options;
    private readonly AgentWebSocketManager _wsManager;
    private readonly PairingManager _pairingManager;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly UpdateCheckerService? _updateChecker;

    private readonly bool _startInTray;
    private bool _allowVisible = true;
    private bool _isExplicitExit = false;
    private bool _isTurkish = true;
    private bool _qrUseRemote = false;
    private bool _suppressElevatedCheckEvent = false;
    private bool _isRunningAsAdmin = false;
    private UpdateStatus? _latestUpdateStatus;

    private readonly CancellationTokenSource _formCts = new();
    private readonly SemaphoreSlim _approvalLock = new(1, 1);

    private Icon? _appIcon;
    private bool _ownsAppIcon = false;
    private ToolTip _toolTip = null!;

    private NotifyIcon _notifyIcon = null!;
    private ContextMenuStrip _trayContextMenu = null!;
    private ToolStripMenuItem _trayOpenItem = null!;
    private ToolStripMenuItem _trayCopyLocalItem = null!;
    private ToolStripMenuItem _trayCopyRemoteItem = null!;
    private ToolStripMenuItem _trayPinItem = null!;
    private ToolStripMenuItem _trayExitItem = null!;

    private TableLayoutPanel _mainLayout = null!;
    private Label _statusLabel = null!;
    private Label _adminBadgeLabel = null!;
    private Button _langToggleBtn = null!;
    private Panel _updateBannerPanel = null!;
    private LinkLabel _updateLinkLabel = null!;

    private Label _localUrlTitleLabel = null!;
    private TextBox _urlTextBox = null!;
    private Button _copyLocalBtn = null!;

    private Label _remoteUrlTitleLabel = null!;
    private TextBox _remoteUrlTextBox = null!;
    private Button _copyRemoteBtn = null!;

    private Label _pinTitleLabel = null!;
    private Label _pinLabel = null!;
    private Button _newPinBtn = null!;

    private Label _hintLabel = null!;
    private Label _macLabel = null!;
    private Button _copyMacBtn = null!;
    private CheckBox _startupCheck = null!;
    private CheckBox _elevatedStartupCheck = null!;
    private Label _securityInfoLabel = null!;

    private Label _qrTitleLabel = null!;
    private Button _qrLocalBtn = null!;
    private Button _qrRemoteBtn = null!;
    private PictureBox _qrPictureBox = null!;
    private Label _qrCaptionLabel = null!;

    private GroupBox _clientsGroup = null!;
    private Label _clientsCountLabel = null!;
    private ListBox _clientsListBox = null!;

    private GroupBox _pairedGroup = null!;
    private Button _revokeBtn = null!;
    private Button _revokeAllBtn = null!;
    private ListBox _pairedListBox = null!;

    private GroupBox _logsGroup = null!;
    private ListBox _logListBox = null!;

    private Button _minimizeBtn = null!;
    private Button _exitBtn = null!;

    private string _lastPrimaryIp = string.Empty;
    private List<string> _lastIps = new();
    private string? _lastMacAddress;
    private TailscaleInfo _tailscaleInfo = new(false, null, null, null);
    private string _lastTailscaleSignature = string.Empty;
    private string _lastQrPayload = string.Empty;
    private int _activeClientCount = 0;
    private int _authenticatedClientCount = 0;
    private int _refreshTailscaleRunning = 0;

    private static readonly Color BgPrimary = Color.FromArgb(15, 23, 42);     // slate-900
    private static readonly Color BgCard = Color.FromArgb(30, 41, 59);        // slate-800
    private static readonly Color BgButton = Color.FromArgb(51, 65, 85);      // slate-700
    private static readonly Color BgButtonActive = Color.FromArgb(2, 132, 199); // sky-600
    private static readonly Color BgDanger = Color.FromArgb(225, 29, 72);     // rose-600
    private static readonly Color BgDangerMuted = Color.FromArgb(159, 18, 57); // rose-800
    private static readonly Color BgSuccess = Color.FromArgb(5, 150, 105);    // emerald-600
    private static readonly Color TextPrimary = Color.FromArgb(248, 250, 252); // slate-50
    private static readonly Color TextSecondary = Color.FromArgb(148, 163, 184); // slate-400
    private static readonly Color TextMuted = Color.FromArgb(100, 116, 139);  // slate-500
    private static readonly Color AccentSky = Color.FromArgb(56, 189, 248);   // sky-400
    private static readonly Color AccentEmerald = Color.FromArgb(52, 211, 153); // emerald-400
    private static readonly Color AccentAmber = Color.FromArgb(250, 204, 21); // amber-400
    private static readonly Color AccentRose = Color.FromArgb(244, 63, 94);   // rose-400

    public MainDashboardForm(
        IOptions<AgentOptions> options,
        AgentWebSocketManager wsManager,
        PairingManager pairingManager,
        IHostApplicationLifetime lifetime,
        bool startInTray = false,
        UpdateCheckerService? updateChecker = null)
    {
        _options = options.Value;
        _wsManager = wsManager;
        _pairingManager = pairingManager;
        _lifetime = lifetime;
        _startInTray = startInTray;
        _updateChecker = updateChecker;
        _allowVisible = !startInTray;
        _isRunningAsAdmin = ElevatedStartupHelper.IsRunningAsAdmin();
        _latestUpdateStatus = _updateChecker?.Status;

        var configuredLang = (_options.Language ?? "tr").Trim().ToLowerInvariant();
        _isTurkish = !configuredLang.StartsWith("en", StringComparison.Ordinal);

        LoadAppIcon();
        InitializeComponent();
        SetupTrayIcon();
        ApplyLocalization();

        _wsManager.ActiveConnectionsChanged += OnActiveConnectionsChanged;
        _pairingManager.PairingStateChanged += OnPairingStateChanged;
        _pairingManager.ApprovalHandler = HandleApprovalRequestAsync;
        if (_updateChecker != null)
        {
            _updateChecker.StatusChanged += OnUpdateStatusChanged;
        }
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;

        UpdatePairingDisplay();
        AddLog(T(
            $"Ajan v{UpdateCheckerService.CurrentVersion} {_options.Port} portunda başlatıldı. Kalıcı URL: {SystemInfoHelper.GetPermanentUrl(_options.Port)}",
            $"Agent v{UpdateCheckerService.CurrentVersion} started on port {_options.Port}. Permanent URL: {SystemInfoHelper.GetPermanentUrl(_options.Port)}"));

        // Run slow OS/CLI probes asynchronously so UI startup never blocks
        _ = RefreshTailscaleAsync();
        _ = RefreshElevatedStartupStateAsync();

        if (_startInTray)
        {
            WindowState = FormWindowState.Minimized;
            ShowInTaskbar = false;
        }
    }

    private string T(string tr, string en) => _isTurkish ? tr : en;

    private void LoadAppIcon()
    {
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(iconPath))
            {
                _appIcon = new Icon(iconPath);
                _ownsAppIcon = true;
                return;
            }
        }
        catch
        {
            // Fall back cleanly to system icon
        }

        _appIcon = SystemIcons.Application;
        _ownsAppIcon = false;
    }

    protected override void SetVisibleCore(bool value)
    {
        if (!_allowVisible && !IsHandleCreated)
        {
            value = false;
            CreateHandle();
        }
        base.SetVisibleCore(value);
    }

    private void InitializeComponent()
    {
        _toolTip = new ToolTip
        {
            AutoPopDelay = 8000,
            InitialDelay = 300,
            ReshowDelay = 200
        };

        Size = new Size(920, 810);
        MinimumSize = new Size(840, 700);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = BgPrimary;
        ForeColor = TextPrimary;
        Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
        Icon = _appIcon ?? SystemIcons.Application;

        _mainLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6,
            Padding = new Padding(16),
            BackColor = BgPrimary
        };
        _mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));  // Header
        _mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));   // Passive Update Banner (auto-expanded)
        _mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 300)); // Connection Info + QR Card
        _mainLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 42));   // Devices
        _mainLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 58));   // Logs
        _mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));  // Footer
        Controls.Add(_mainLayout);

        // 1. Header Panel
        var headerLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 6)
        };
        headerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        headerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        headerLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var titleStack = new Panel { Dock = DockStyle.Fill };
        var titleLabel = new Label
        {
            Text = $"Remote Control Suite v{UpdateCheckerService.CurrentVersion}",
            Font = new Font("Segoe UI", 15f, FontStyle.Bold),
            ForeColor = AccentSky,
            AutoSize = true,
            Location = new Point(0, 0)
        };
        _statusLabel = new Label
        {
            Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
            ForeColor = AccentEmerald,
            AutoSize = true,
            Location = new Point(2, 30)
        };
        titleStack.Controls.Add(titleLabel);
        titleStack.Controls.Add(_statusLabel);
        headerLayout.Controls.Add(titleStack, 0, 0);

        var headerRight = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(8, 10, 0, 0)
        };

        _langToggleBtn = CreateStyledButton(string.Empty, BgButton, 92, 30);
        _langToggleBtn.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        _langToggleBtn.Margin = Padding.Empty;
        _langToggleBtn.Click += (s, e) =>
        {
            _isTurkish = !_isTurkish;
            ApplyLocalization();
            RefreshQrCode(force: true);
            AddLog(T("Arayüz dili Türkçe olarak değiştirildi.", "UI language switched to English."));
        };

        _adminBadgeLabel = new Label
        {
            AutoSize = false,
            Size = new Size(92, 30),
            Font = new Font("Segoe UI", 8f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter,
            BackColor = _isRunningAsAdmin ? BgSuccess : BgCard,
            ForeColor = _isRunningAsAdmin ? Color.White : TextSecondary,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 0, 8, 0)
        };

        headerRight.Controls.Add(_langToggleBtn);
        headerRight.Controls.Add(_adminBadgeLabel);
        headerLayout.Controls.Add(headerRight, 1, 0);

        _mainLayout.Controls.Add(headerLayout, 0, 0);

        // 1b. Passive GitHub Releases Update Banner (hidden unless updateAvailable)
        _updateBannerPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(12, 74, 110), // sky-900
            Padding = new Padding(10, 2, 10, 2),
            Margin = new Padding(0, 0, 0, 6),
            Visible = false
        };
        _updateLinkLabel = new LinkLabel
        {
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 8.75f, FontStyle.Bold),
            LinkColor = AccentSky,
            ActiveLinkColor = Color.White,
            VisitedLinkColor = AccentSky,
            ForeColor = TextPrimary,
            TextAlign = ContentAlignment.MiddleLeft
        };
        _updateLinkLabel.LinkClicked += (s, e) => OpenUpdateReleaseUrl();
        _updateBannerPanel.Controls.Add(_updateLinkLabel);
        _mainLayout.Controls.Add(_updateBannerPanel, 0, 1);

        // 2. Info Card + Live QR Card
        _lastIps = SystemInfoHelper.GetLocalIpAddresses();
        _lastPrimaryIp = _lastIps.FirstOrDefault() ?? "127.0.0.1";
        _lastMacAddress = SystemInfoHelper.GetPrimaryMacAddress();
        var permanentUrl = SystemInfoHelper.GetPermanentUrl(_options.Port);

        var infoCard = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = BgCard,
            Padding = new Padding(12),
            Margin = new Padding(0, 0, 0, 8)
        };
        infoCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        infoCard.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 232));

        // 2a. Left Details Column
        var leftDetails = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 7,
            Margin = new Padding(0, 0, 14, 0)
        };
        leftDetails.RowStyles.Add(new RowStyle(SizeType.Absolute, 52)); // Local URL
        leftDetails.RowStyles.Add(new RowStyle(SizeType.Absolute, 52)); // Tailscale URL
        leftDetails.RowStyles.Add(new RowStyle(SizeType.Absolute, 54)); // PIN
        leftDetails.RowStyles.Add(new RowStyle(SizeType.Absolute, 22)); // Fallback IPs
        leftDetails.RowStyles.Add(new RowStyle(SizeType.Absolute, 28)); // WoL MAC
        leftDetails.RowStyles.Add(new RowStyle(SizeType.Absolute, 26)); // Startup checkboxes
        leftDetails.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); // Security note

        // Local URL Row
        var localRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        localRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        localRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 114));
        localRow.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        localRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _localUrlTitleLabel = new Label
        {
            Font = new Font("Segoe UI", 8.25f, FontStyle.Bold),
            ForeColor = TextSecondary,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.BottomLeft
        };
        localRow.SetColumnSpan(_localUrlTitleLabel, 2);
        localRow.Controls.Add(_localUrlTitleLabel, 0, 0);

        _urlTextBox = new TextBox
        {
            Text = permanentUrl,
            ReadOnly = true,
            Dock = DockStyle.Fill,
            BackColor = BgPrimary,
            ForeColor = AccentRose,
            Font = new Font("Consolas", 9.75f, FontStyle.Bold),
            Margin = new Padding(0, 2, 8, 2)
        };
        localRow.Controls.Add(_urlTextBox, 0, 1);

        _copyLocalBtn = CreateStyledButton(string.Empty, BgButton, 106, 26);
        _copyLocalBtn.Dock = DockStyle.Fill;
        _copyLocalBtn.Margin = new Padding(0, 1, 0, 2);
        _copyLocalBtn.Click += (s, e) => CopyLocalUrl();
        localRow.Controls.Add(_copyLocalBtn, 1, 1);
        leftDetails.Controls.Add(localRow, 0, 0);

        // Tailscale Remote URL Row
        var remoteRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        remoteRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        remoteRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 114));
        remoteRow.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        remoteRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _remoteUrlTitleLabel = new Label
        {
            Font = new Font("Segoe UI", 8.25f, FontStyle.Bold),
            ForeColor = TextSecondary,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.BottomLeft
        };
        remoteRow.SetColumnSpan(_remoteUrlTitleLabel, 2);
        remoteRow.Controls.Add(_remoteUrlTitleLabel, 0, 0);

        _remoteUrlTextBox = new TextBox
        {
            ReadOnly = true,
            Dock = DockStyle.Fill,
            BackColor = BgPrimary,
            ForeColor = TextMuted,
            Font = new Font("Consolas", 9.25f, FontStyle.Regular),
            Margin = new Padding(0, 2, 8, 2)
        };
        remoteRow.Controls.Add(_remoteUrlTextBox, 0, 1);

        _copyRemoteBtn = CreateStyledButton(string.Empty, BgButton, 106, 26);
        _copyRemoteBtn.Dock = DockStyle.Fill;
        _copyRemoteBtn.Margin = new Padding(0, 1, 0, 2);
        _copyRemoteBtn.Enabled = false;
        _copyRemoteBtn.Click += (s, e) => CopyRemoteUrl();
        remoteRow.Controls.Add(_copyRemoteBtn, 1, 1);
        leftDetails.Controls.Add(remoteRow, 0, 1);

        // PIN Row
        var pinRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
        pinRow.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        pinRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _pinTitleLabel = new Label
        {
            Font = new Font("Segoe UI", 8.25f, FontStyle.Bold),
            ForeColor = TextSecondary,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.BottomLeft
        };
        pinRow.Controls.Add(_pinTitleLabel, 0, 0);

        var pinControls = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = Padding.Empty,
            Padding = new Padding(0, 2, 0, 0)
        };
        _pinLabel = new Label
        {
            Text = FormatPin(_pairingManager.CurrentPairingCode),
            Font = new Font("Consolas", 14.5f, FontStyle.Bold),
            ForeColor = AccentAmber,
            BackColor = BgPrimary,
            Size = new Size(140, 30),
            TextAlign = ContentAlignment.MiddleCenter,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 0, 8, 0)
        };
        _newPinBtn = CreateStyledButton(string.Empty, BgButton, 114, 30);
        _newPinBtn.Margin = Padding.Empty;
        _newPinBtn.Click += (s, e) =>
        {
            _pairingManager.GenerateNewPairingCode();
            AddLog(T("Kullanıcı tarafından yeni eşleştirme PIN'i oluşturuldu.", "New pairing PIN generated by user."));
        };
        pinControls.Controls.Add(_pinLabel);
        pinControls.Controls.Add(_newPinBtn);
        pinRow.Controls.Add(pinControls, 0, 1);
        leftDetails.Controls.Add(pinRow, 0, 2);

        // Fallback IP Hint Row
        _hintLabel = new Label
        {
            Font = new Font("Segoe UI", 8f),
            ForeColor = TextMuted,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true
        };
        leftDetails.Controls.Add(_hintLabel, 0, 3);

        // Wake-on-LAN MAC Row
        var macRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        macRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        macRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 114));

        _macLabel = new Label
        {
            Font = new Font("Consolas", 8f),
            ForeColor = AccentSky,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true
        };
        macRow.Controls.Add(_macLabel, 0, 0);

        _copyMacBtn = CreateStyledButton(string.Empty, BgButton, 106, 24);
        _copyMacBtn.Dock = DockStyle.Fill;
        _copyMacBtn.Font = new Font("Segoe UI", 8f);
        _copyMacBtn.Margin = new Padding(0, 2, 0, 2);
        _copyMacBtn.Enabled = !string.IsNullOrWhiteSpace(_lastMacAddress);
        _copyMacBtn.Click += (s, e) => CopyMacAddress();
        macRow.Controls.Add(_copyMacBtn, 1, 0);
        leftDetails.Controls.Add(macRow, 0, 4);

        // Startup Checkboxes Row (Standard + Optional UAC Elevated Scheduled Task)
        var startupRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = Padding.Empty,
            Padding = new Padding(0, 2, 0, 0)
        };

        _startupCheck = new CheckBox
        {
            ForeColor = TextSecondary,
            Font = new Font("Segoe UI", 8f),
            AutoSize = true,
            Checked = IsStartWithWindowsEnabled(),
            Margin = new Padding(0, 2, 16, 0)
        };
        _startupCheck.CheckedChanged += (s, e) => SetStartWithWindows(_startupCheck.Checked);
        startupRow.Controls.Add(_startupCheck);

        _elevatedStartupCheck = new CheckBox
        {
            ForeColor = AccentAmber,
            Font = new Font("Segoe UI", 8f),
            AutoSize = true,
            Margin = new Padding(0, 2, 0, 0)
        };
        _elevatedStartupCheck.CheckedChanged += (s, e) => OnElevatedStartupCheckedChanged();
        startupRow.Controls.Add(_elevatedStartupCheck);
        leftDetails.Controls.Add(startupRow, 0, 5);

        _securityInfoLabel = new Label
        {
            ForeColor = AccentEmerald,
            Font = new Font("Segoe UI", 8f),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true
        };
        leftDetails.Controls.Add(_securityInfoLabel, 0, 6);

        infoCard.Controls.Add(leftDetails, 0, 0);

        // 2b. Right QR Card
        var qrCard = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = BgPrimary,
            Padding = new Padding(10),
            Margin = Padding.Empty
        };

        var qrLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Margin = Padding.Empty
        };
        qrLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        qrLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        qrLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        qrLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));

        _qrTitleLabel = new Label
        {
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
            ForeColor = AccentSky,
            TextAlign = ContentAlignment.MiddleCenter
        };
        qrLayout.Controls.Add(_qrTitleLabel, 0, 0);

        var qrToggleRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 2, 0, 2)
        };
        qrToggleRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        qrToggleRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));

        _qrLocalBtn = CreateStyledButton(string.Empty, BgButtonActive, 90, 24);
        _qrLocalBtn.Dock = DockStyle.Fill;
        _qrLocalBtn.Font = new Font("Segoe UI", 7.75f, FontStyle.Bold);
        _qrLocalBtn.Margin = new Padding(0, 0, 2, 0);
        _qrLocalBtn.Click += (s, e) =>
        {
            _qrUseRemote = false;
            UpdateQrModeButtons();
            RefreshQrCode(force: true);
        };
        qrToggleRow.Controls.Add(_qrLocalBtn, 0, 0);

        _qrRemoteBtn = CreateStyledButton(string.Empty, BgButton, 90, 24);
        _qrRemoteBtn.Dock = DockStyle.Fill;
        _qrRemoteBtn.Font = new Font("Segoe UI", 7.75f, FontStyle.Bold);
        _qrRemoteBtn.Margin = new Padding(2, 0, 0, 0);
        _qrRemoteBtn.Enabled = false;
        _qrRemoteBtn.Click += (s, e) =>
        {
            if (!_tailscaleInfo.IsConnected || string.IsNullOrWhiteSpace(_tailscaleInfo.RemoteUrl))
            {
                return;
            }
            _qrUseRemote = true;
            UpdateQrModeButtons();
            RefreshQrCode(force: true);
        };
        qrToggleRow.Controls.Add(_qrRemoteBtn, 1, 0);
        qrLayout.Controls.Add(qrToggleRow, 0, 1);

        var qrFrame = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Padding = new Padding(4),
            Margin = new Padding(12, 2, 12, 2)
        };
        _qrPictureBox = new PictureBox
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            SizeMode = PictureBoxSizeMode.Zoom
        };
        qrFrame.Controls.Add(_qrPictureBox);
        qrLayout.Controls.Add(qrFrame, 0, 2);

        _qrCaptionLabel = new Label
        {
            Dock = DockStyle.Fill,
            Font = new Font("Consolas", 7.5f),
            ForeColor = TextSecondary,
            TextAlign = ContentAlignment.MiddleCenter,
            AutoEllipsis = true
        };
        qrLayout.Controls.Add(_qrCaptionLabel, 0, 3);

        qrCard.Controls.Add(qrLayout);
        infoCard.Controls.Add(qrCard, 1, 0);

        _mainLayout.Controls.Add(infoCard, 0, 2);

        // 3. Devices Container
        var devicesContainer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = Padding.Empty,
            Margin = new Padding(0, 0, 0, 8)
        };
        devicesContainer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
        devicesContainer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));

        // 3a. Active Clients
        _clientsGroup = new GroupBox
        {
            Dock = DockStyle.Fill,
            ForeColor = TextSecondary,
            Padding = new Padding(6),
            Margin = new Padding(0, 0, 6, 0)
        };
        _clientsCountLabel = new Label
        {
            Dock = DockStyle.Top,
            ForeColor = TextPrimary,
            Height = 24,
            Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        };
        _clientsListBox = new ListBox
        {
            Dock = DockStyle.Fill,
            BackColor = BgPrimary,
            ForeColor = AccentEmerald,
            Font = new Font("Consolas", 8.5f),
            BorderStyle = BorderStyle.FixedSingle
        };
        _clientsGroup.Controls.Add(_clientsListBox);
        _clientsGroup.Controls.Add(_clientsCountLabel);
        devicesContainer.Controls.Add(_clientsGroup, 0, 0);

        // 3b. Paired Devices
        _pairedGroup = new GroupBox
        {
            Dock = DockStyle.Fill,
            ForeColor = TextSecondary,
            Padding = new Padding(6),
            Margin = new Padding(6, 0, 0, 0)
        };
        var pairedHeader = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 28,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Padding = new Padding(0, 0, 0, 4)
        };
        _revokeAllBtn = CreateStyledButton(string.Empty, BgDangerMuted, 152, 23);
        _revokeAllBtn.Font = new Font("Segoe UI", 8f, FontStyle.Bold);
        _revokeAllBtn.Margin = new Padding(6, 0, 0, 0);
        _revokeAllBtn.Click += (s, e) => ConfirmAndRevokeAll();

        _revokeBtn = CreateStyledButton(string.Empty, Color.FromArgb(71, 85, 105), 124, 23);
        _revokeBtn.Font = new Font("Segoe UI", 8f);
        _revokeBtn.Margin = Padding.Empty;
        _revokeBtn.Click += (s, e) => RevokeSelectedDevice();

        pairedHeader.Controls.Add(_revokeAllBtn);
        pairedHeader.Controls.Add(_revokeBtn);

        _pairedListBox = new ListBox
        {
            Dock = DockStyle.Fill,
            BackColor = BgPrimary,
            ForeColor = AccentSky,
            Font = new Font("Consolas", 8.25f),
            BorderStyle = BorderStyle.FixedSingle,
            HorizontalScrollbar = true
        };
        _pairedGroup.Controls.Add(_pairedListBox);
        _pairedGroup.Controls.Add(pairedHeader);
        devicesContainer.Controls.Add(_pairedGroup, 1, 0);

        _mainLayout.Controls.Add(devicesContainer, 0, 3);

        // 4. Activity Log Group
        _logsGroup = new GroupBox
        {
            Dock = DockStyle.Fill,
            ForeColor = TextSecondary,
            Padding = new Padding(6),
            Margin = new Padding(0, 0, 0, 6)
        };
        _logListBox = new ListBox
        {
            Dock = DockStyle.Fill,
            BackColor = BgPrimary,
            ForeColor = Color.FromArgb(203, 213, 225),
            Font = new Font("Consolas", 8.5f),
            BorderStyle = BorderStyle.FixedSingle,
            HorizontalScrollbar = true
        };
        _logsGroup.Controls.Add(_logListBox);
        _mainLayout.Controls.Add(_logsGroup, 0, 4);

        // 5. Footer Buttons
        var footerPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(0, 6, 0, 0)
        };
        _exitBtn = CreateStyledButton(string.Empty, BgDanger, 120, 32);
        _exitBtn.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
        _exitBtn.Margin = new Padding(8, 0, 0, 0);
        _exitBtn.Click += (s, e) => ExitApplication();

        _minimizeBtn = CreateStyledButton(string.Empty, BgButton, 152, 32);
        _minimizeBtn.Font = new Font("Segoe UI", 9f);
        _minimizeBtn.Margin = Padding.Empty;
        _minimizeBtn.Click += (s, e) => MinimizeToTray();

        footerPanel.Controls.Add(_exitBtn);
        footerPanel.Controls.Add(_minimizeBtn);
        _mainLayout.Controls.Add(footerPanel, 0, 5);

        Resize += (s, e) =>
        {
            if (WindowState == FormWindowState.Minimized)
            {
                Hide();
            }
        };

        FormClosing += (s, e) =>
        {
            if (!_isExplicitExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                MinimizeToTray();
                return;
            }

            _notifyIcon.Visible = false;
            _lifetime.StopApplication();
        };
    }

    private static Button CreateStyledButton(string text, Color backColor, int width, int height)
    {
        var btn = new Button
        {
            Text = text,
            Size = new Size(width, height),
            BackColor = backColor,
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderColor = Color.FromArgb(71, 85, 105);
        btn.FlatAppearance.BorderSize = 1;
        return btn;
    }

    private void SetupTrayIcon()
    {
        _trayContextMenu = new ContextMenuStrip();
        _trayOpenItem = new ToolStripMenuItem(string.Empty, null, (s, e) => ShowAndRestore());
        _trayCopyLocalItem = new ToolStripMenuItem(string.Empty, null, (s, e) => CopyLocalUrl(showBalloonOnly: true));
        _trayCopyRemoteItem = new ToolStripMenuItem(string.Empty, null, (s, e) => CopyRemoteUrl(showBalloonOnly: true))
        {
            Visible = false
        };
        _trayPinItem = new ToolStripMenuItem(string.Empty, null, (s, e) =>
        {
            TryCopyToClipboard(
                _pairingManager.CurrentPairingCode,
                T("Eşleştirme PIN'i panoya kopyalandı.", "Pairing PIN copied to clipboard."),
                showBalloonOnly: true);
        });
        _trayExitItem = new ToolStripMenuItem(string.Empty, null, (s, e) => ExitApplication());

        _trayContextMenu.Items.Add(_trayOpenItem);
        _trayContextMenu.Items.Add(_trayCopyLocalItem);
        _trayContextMenu.Items.Add(_trayCopyRemoteItem);
        _trayContextMenu.Items.Add(_trayPinItem);
        _trayContextMenu.Items.Add(new ToolStripSeparator());
        _trayContextMenu.Items.Add(_trayExitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _appIcon ?? SystemIcons.Application,
            Text = TruncateNotifyText($"Remote Suite - Port {_options.Port}"),
            ContextMenuStrip = _trayContextMenu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (s, e) => ShowAndRestore();
    }

    private void ApplyLocalization()
    {
        Text = T("Remote Control Suite - Windows Sunucu", "Remote Control Suite - Windows Host");
        _statusLabel.Text = T(
            $"● GÜVENLİ LAN SUNUCU • PORT {_options.Port}",
            $"● SECURED LAN HOST • PORT {_options.Port}");
        _adminBadgeLabel.Text = _isRunningAsAdmin
            ? T("● Yönetici", "● Admin")
            : T("Standart", "Standard");
        _toolTip.SetToolTip(
            _adminBadgeLabel,
            _isRunningAsAdmin
                ? T("Ajan yükseltilmiş (UAC) yetkiyle çalışıyor — yönetici pencereleri kontrol edilebilir.",
                    "Agent is running elevated (admin) — elevated windows can be controlled.")
                : T("Standart kullanıcı modu — UAC pencereleri için isteğe bağlı yüksek yetkili başlatmayı açabilirsiniz.",
                    "Standard user mode — enable optional elevated startup task to control UAC windows."));
        _langToggleBtn.Text = _isTurkish ? "TR  /  en" : "tr  /  EN";
        _toolTip.SetToolTip(_langToggleBtn, T("Dili İngilizceye çevir", "Switch language to Turkish"));

        _localUrlTitleLabel.Text = T(
            "Yerel Kalıcı URL (.local — değişmez):",
            "iPhone Safari Permanent URL (.local — never changes):");
        _copyLocalBtn.Text = T("URL Kopyala", "Copy URL");

        _remoteUrlTitleLabel.Text = T(
            "Uzaktan Erişim URL (Tailscale):",
            "Remote Access URL (Tailscale):");
        _copyRemoteBtn.Text = T("Kopyala", "Copy");

        _pinTitleLabel.Text = T(
            "Eşleştirme PIN'i (iPhone'a girin veya QR okutun):",
            "Pairing PIN (enter on iPhone or scan QR):");
        _newPinBtn.Text = T("Yeni PIN", "New PIN");

        _copyMacBtn.Text = T("MAC Kopyala", "Copy MAC");
        _startupCheck.Text = T("Windows ile başlat", "Start with Windows");
        _elevatedStartupCheck.Text = T("Yüksek yetkiyle başlat (UAC)", "Start elevated (UAC Task)");
        _toolTip.SetToolTip(
            _elevatedStartupCheck,
            T("Oturum açılışında Görev Zamanlayıcı ile UAC/yönetici pencerelerini de kontrol edebilmek için yüksek yetkili başlatır.",
              "Creates a logon Scheduled Task (RL HIGHEST) so the agent can control elevated/UAC windows."));
        _securityInfoLabel.Text = T(
            "🔒 Yetkisiz bağlantılar fare, klavye, güç veya ekran erişimi yapamaz.",
            "🔒 Unauthenticated connections cannot send input, power, or view screen.");

        _qrTitleLabel.Text = T("QR ile Hızlı Eşleştir", "Scan QR to Pair");
        _qrLocalBtn.Text = T("Yerel (.local)", "Local (.local)");
        _qrRemoteBtn.Text = T("Uzaktan (TS)", "Remote (TS)");

        _clientsGroup.Text = T("Aktif WebSocket Oturumları", "Active WebSocket Sessions");
        _pairedGroup.Text = T(
            "Eşleşmiş Cihazlar (Kayıtlı Kimlik Bilgileri)",
            "Paired Devices (Saved Cryptographic Credentials)");
        _revokeBtn.Text = T("Seçiliyi İptal Et", "Revoke Selected");
        _revokeAllBtn.Text = T("Tüm Oturumları Kes", "Revoke All");
        _logsGroup.Text = T("Canlı Etkinlik ve Güvenlik Günlüğü", "Real-Time Activity & Security Log");

        _minimizeBtn.Text = T("Tepsiye Küçült", "Minimize to Tray");
        _exitBtn.Text = T("Ajanı Kapat", "Exit Agent");

        _hintLabel.Text = BuildHintText(_lastIps, _lastPrimaryIp);
        UpdateBannerUi();
        UpdateRemoteUi();
        UpdateMacUi();
        UpdateQrModeButtons();
        UpdateActiveClientsUi();
        UpdatePairedDevicesUi();
        UpdateTrayLabels();
    }

    private void UpdateTrayLabels()
    {
        _trayOpenItem.Text = T("Kontrol Panelini Aç", "Open Dashboard");
        _trayCopyLocalItem.Text = T("Kalıcı URL Kopyala (.local)", "Copy Permanent URL (.local)");
        _trayCopyRemoteItem.Text = T("Tailscale URL Kopyala", "Copy Tailscale URL");
        _trayCopyRemoteItem.Visible = _tailscaleInfo.IsConnected && !string.IsNullOrWhiteSpace(_tailscaleInfo.RemoteUrl);
        _trayPinItem.Text = T(
            $"Eşleştirme PIN: {FormatPin(_pairingManager.CurrentPairingCode)}",
            $"Pairing PIN: {FormatPin(_pairingManager.CurrentPairingCode)}");
        _trayExitItem.Text = T("Çıkış", "Exit");

        var trayText = _activeClientCount == 0
            ? T($"Remote Suite - Port {_options.Port}", $"Remote Suite - Port {_options.Port}")
            : T($"Remote Suite - {_activeClientCount} istemci", $"Remote Suite - {_activeClientCount} client(s)");
        _notifyIcon.Text = TruncateNotifyText(trayText);
    }

    private void UpdateRemoteUi()
    {
        bool connected = _tailscaleInfo.IsConnected && !string.IsNullOrWhiteSpace(_tailscaleInfo.RemoteUrl);
        if (connected)
        {
            _remoteUrlTextBox.Text = _tailscaleInfo.RemoteUrl!;
            _remoteUrlTextBox.ForeColor = AccentSky;
            _copyRemoteBtn.Enabled = true;
            var tsTip = string.IsNullOrWhiteSpace(_tailscaleInfo.IpAddress)
                ? _tailscaleInfo.RemoteUrl!
                : $"{_tailscaleInfo.RemoteUrl} ({_tailscaleInfo.IpAddress})";
            _toolTip.SetToolTip(_remoteUrlTextBox, tsTip);
        }
        else
        {
            _remoteUrlTextBox.Text = T("Tailscale algılanmadı (isteğe bağlı)", "Tailscale not detected (optional)");
            _remoteUrlTextBox.ForeColor = TextMuted;
            _copyRemoteBtn.Enabled = false;
            _toolTip.SetToolTip(
                _remoteUrlTextBox,
                T("Dış ağ erişimi için docs/REMOTE_ACCESS_TAILSCALE.md dosyasına bakın.",
                  "See docs/REMOTE_ACCESS_TAILSCALE.md for zero-port-forward remote access."));
            if (_qrUseRemote)
            {
                _qrUseRemote = false;
            }
        }

        _qrRemoteBtn.Enabled = connected;
        _toolTip.SetToolTip(
            _qrRemoteBtn,
            connected
                ? T("Tailscale uzaktan erişim QR kodu", "Tailscale remote access QR code")
                : T("Tailscale algılanmadı — önce PC'de Tailscale'i açın", "Tailscale not detected — enable Tailscale on this PC first"));
    }

    private void UpdateMacUi()
    {
        if (!string.IsNullOrWhiteSpace(_lastMacAddress))
        {
            _macLabel.Text = T(
                $"WoL MAC: {_lastMacAddress}  •  BIOS/NIC WoL + iOS Kestirmeler",
                $"WoL MAC: {_lastMacAddress}  •  BIOS/NIC WoL + iOS Shortcuts");
            _macLabel.ForeColor = AccentSky;
            _copyMacBtn.Enabled = true;
        }
        else
        {
            _macLabel.Text = T(
                "WoL MAC: Algılanamadı  •  BIOS/NIC WoL + iOS Kestirmeler",
                "WoL MAC: Unavailable  •  BIOS/NIC WoL + iOS Shortcuts");
            _macLabel.ForeColor = TextMuted;
            _copyMacBtn.Enabled = false;
        }

        _toolTip.SetToolTip(
            _macLabel,
            T("Wake-on-LAN yalnızca ev ağında çalışır; iOS Safari UDP gönderemediği için iOS Kestirmeler kullanın.",
              "Wake-on-LAN is LAN-only; use iOS Shortcuts since Safari cannot send raw UDP magic packets."));
    }

    private void UpdateQrModeButtons()
    {
        bool remoteActive = _qrUseRemote && _tailscaleInfo.IsConnected && !string.IsNullOrWhiteSpace(_tailscaleInfo.RemoteUrl);
        _qrLocalBtn.BackColor = remoteActive ? BgButton : BgButtonActive;
        _qrRemoteBtn.BackColor = remoteActive ? BgButtonActive : BgButton;
    }

    private string BuildHintText(List<string> ips, string primaryIp)
    {
        return T(
            $"Yedek IP: http://{primaryIp}:{_options.Port} • PC: {Environment.MachineName} • IP'ler: {string.Join(", ", ips)}",
            $"Fallback IP: http://{primaryIp}:{_options.Port} • PC: {Environment.MachineName} • IPs: {string.Join(", ", ips)}");
    }

    private void CopyLocalUrl(bool showBalloonOnly = false)
    {
        var url = SystemInfoHelper.GetPermanentUrl(_options.Port);
        TryCopyToClipboard(
            url,
            T($"Kalıcı URL kopyalandı:\n\n{url}", $"Permanent URL copied to clipboard:\n\n{url}"),
            showBalloonOnly);
    }

    private void CopyRemoteUrl(bool showBalloonOnly = false)
    {
        if (!_tailscaleInfo.IsConnected || string.IsNullOrWhiteSpace(_tailscaleInfo.RemoteUrl))
        {
            return;
        }

        var url = _tailscaleInfo.RemoteUrl!;
        TryCopyToClipboard(
            url,
            T($"Tailscale URL kopyalandı:\n\n{url}", $"Tailscale URL copied to clipboard:\n\n{url}"),
            showBalloonOnly);
    }

    private void CopyMacAddress()
    {
        if (string.IsNullOrWhiteSpace(_lastMacAddress))
        {
            return;
        }

        TryCopyToClipboard(
            _lastMacAddress,
            T($"WoL MAC adresi kopyalandı:\n\n{_lastMacAddress}", $"WoL MAC address copied:\n\n{_lastMacAddress}"),
            showBalloonOnly: false);
    }

    private void TryCopyToClipboard(string text, string message, bool showBalloonOnly)
    {
        try
        {
            Clipboard.SetText(text);
            if (showBalloonOnly)
            {
                _notifyIcon.ShowBalloonTip(2000, "Remote Control Suite", message.Replace("\n\n", " "), ToolTipIcon.Info);
            }
            else
            {
                MessageBox.Show(message, T("Kopyalandı", "Copied"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        catch (Exception ex)
        {
            AddLog(T($"Pano kopyalama başarısız: {ex.Message}", $"Clipboard copy failed: {ex.Message}"));
        }
    }

    private void RevokeSelectedDevice()
    {
        if (_pairedListBox.SelectedItem is not PairedDeviceListItem item)
        {
            return;
        }

        _pairingManager.RevokeDevice(item.DeviceId);
        AddLog(T($"Cihaz iptal edildi: {item.DeviceId}", $"Device revoked by user: {item.DeviceId}"));
    }

    private void ConfirmAndRevokeAll()
    {
        var result = MessageBox.Show(
            this,
            T(
                "Tüm eşleşmiş cihazların erişimi kaldırılacak, aktif WebSocket oturumları hemen kesilecek ve yeni PIN oluşturulacak.\n\nDevam etmek istiyor musunuz?",
                "All paired devices will lose access, active WebSocket sessions will be disconnected immediately, and a new PIN will be generated.\n\nDo you want to continue?"),
            T("Tüm Oturumları Kes", "Revoke All Devices"),
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);

        if (result == DialogResult.Yes)
        {
            _pairingManager.RevokeAllDevices();
            AddLog(T("Tüm eşleşmiş cihazlar ve aktif oturumlar iptal edildi.", "All paired devices and sessions revoked by user."));
        }
    }

    private void RefreshQrCode(bool force = false)
    {
        if (IsDisposed)
        {
            return;
        }

        if (_qrUseRemote && (!_tailscaleInfo.IsConnected || string.IsNullOrWhiteSpace(_tailscaleInfo.RemoteUrl)))
        {
            _qrUseRemote = false;
        }

        bool useRemote = _qrUseRemote && _tailscaleInfo.IsConnected && !string.IsNullOrWhiteSpace(_tailscaleInfo.RemoteUrl);
        string baseUrl = (useRemote
                ? _tailscaleInfo.RemoteUrl!
                : SystemInfoHelper.GetPermanentUrl(_options.Port))
            .TrimEnd('/');
        string pin = _pairingManager.CurrentPairingCode;
        string payload = $"{baseUrl}/?pair={pin}";

        UpdateQrModeButtons();

        var modeTag = useRemote ? "Tailscale" : ".local";
        _qrCaptionLabel.Text = $"{modeTag} • {baseUrl.Replace("https://", string.Empty).Replace("http://", string.Empty)}";
        _toolTip.SetToolTip(_qrPictureBox, payload);

        if (!force && string.Equals(payload, _lastQrPayload, StringComparison.Ordinal) && _qrPictureBox.Image != null)
        {
            return;
        }

        try
        {
            using var qrGenerator = new QRCodeGenerator();
            using var qrData = qrGenerator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
            using var pngQrCode = new PngByteQRCode(qrData);
            byte[] pngBytes = pngQrCode.GetGraphic(8, true);

            using var ms = new MemoryStream(pngBytes);
            using var tempImage = Image.FromStream(ms);
            var newBitmap = new Bitmap(tempImage);

            var oldImage = _qrPictureBox.Image;
            _qrPictureBox.Image = newBitmap;
            oldImage?.Dispose();

            _lastQrPayload = payload;
        }
        catch (Exception ex)
        {
            AddLog(T($"QR kod oluşturulamadı: {ex.Message}", $"Failed to generate QR code: {ex.Message}"));
        }
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        try
        {
            BeginInvoke(new Action(RefreshNetworkAddresses));
        }
        catch
        {
            // Form may be closing
        }
    }

    private void RefreshNetworkAddresses()
    {
        if (IsDisposed)
        {
            return;
        }

        _lastIps = SystemInfoHelper.GetLocalIpAddresses();
        var primaryIp = _lastIps.FirstOrDefault() ?? "127.0.0.1";
        _hintLabel.Text = BuildHintText(_lastIps, primaryIp);

        var mac = SystemInfoHelper.GetPrimaryMacAddress();
        if (!string.Equals(mac, _lastMacAddress, StringComparison.OrdinalIgnoreCase))
        {
            _lastMacAddress = mac;
            UpdateMacUi();
        }

        if (!string.Equals(primaryIp, _lastPrimaryIp, StringComparison.Ordinal))
        {
            _lastPrimaryIp = primaryIp;
            AddLog(T(
                $"Ağ IP güncellendi: http://{primaryIp}:{_options.Port} (Kalıcı URL değişmedi: {SystemInfoHelper.GetPermanentUrl(_options.Port)})",
                $"Network IP updated: http://{primaryIp}:{_options.Port} (Permanent URL unchanged: {SystemInfoHelper.GetPermanentUrl(_options.Port)})"));
        }

        RefreshQrCode();
        _ = RefreshTailscaleAsync();
    }

    private async Task RefreshTailscaleAsync()
    {
        if (Interlocked.CompareExchange(ref _refreshTailscaleRunning, 1, 0) != 0)
        {
            return;
        }

        try
        {
            var info = await Task.Run(() => SystemInfoHelper.GetTailscaleInfo(_options.Port), _formCts.Token)
                .ConfigureAwait(false);

            if (IsDisposed || Disposing || !IsHandleCreated || _formCts.IsCancellationRequested)
            {
                return;
            }

            BeginInvoke(new Action(() =>
            {
                if (IsDisposed)
                {
                    return;
                }

                _tailscaleInfo = info;
                var sig = $"{info.IsConnected}|{info.IpAddress}|{info.DnsName}|{info.RemoteUrl}";
                bool changed = !string.Equals(sig, _lastTailscaleSignature, StringComparison.Ordinal);
                _lastTailscaleSignature = sig;

                UpdateRemoteUi();
                UpdateQrModeButtons();
                UpdateTrayLabels();
                RefreshQrCode();

                if (changed && info.IsConnected && !string.IsNullOrWhiteSpace(info.RemoteUrl))
                {
                    AddLog(T(
                        $"Tailscale algılandı: {info.RemoteUrl}",
                        $"Tailscale detected: {info.RemoteUrl}"));
                }
            }));
        }
        catch (OperationCanceledException)
        {
            // Form closing
        }
        catch
        {
            // Non-fatal; Tailscale is optional
        }
        finally
        {
            Interlocked.Exchange(ref _refreshTailscaleRunning, 0);
        }
    }

    private async Task<bool> HandleApprovalRequestAsync(string deviceName, string clientIp, CancellationToken cancellationToken)
    {
        if (IsDisposed || Disposing || !IsHandleCreated || _formCts.IsCancellationRequested)
        {
            return false;
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _formCts.Token);
        bool acquired = false;
        try
        {
            await _approvalLock.WaitAsync(linkedCts.Token).ConfigureAwait(false);
            acquired = true;

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            BeginInvoke(new Action(() =>
            {
                if (IsDisposed || Disposing || linkedCts.IsCancellationRequested)
                {
                    tcs.TrySetResult(false);
                    return;
                }

                ShowApprovalDialog(deviceName, clientIp, linkedCts.Token, tcs);
            }));

            bool approved = await tcs.Task.ConfigureAwait(false);
            AddLog(approved
                ? T($"Cihaz onaylandı: {deviceName} ({clientIp})", $"Device approved: {deviceName} ({clientIp})")
                : T($"Cihaz reddedildi veya zaman aşımına uğradı: {deviceName} ({clientIp})", $"Device denied or timed out: {deviceName} ({clientIp})"));
            return approved;
        }
        catch (OperationCanceledException)
        {
            AddLog(T(
                $"Cihaz onay isteği iptal edildi: {deviceName} ({clientIp})",
                $"Device approval request cancelled: {deviceName} ({clientIp})"));
            return false;
        }
        catch (Exception ex)
        {
            AddLog(T($"Cihaz onay iletişim kutusu hatası: {ex.Message}", $"Device approval dialog error: {ex.Message}"));
            return false;
        }
        finally
        {
            if (acquired)
            {
                try
                {
                    _approvalLock.Release();
                }
                catch (ObjectDisposedException)
                {
                    // Shutting down
                }
            }
        }
    }

    private void ShowApprovalDialog(
        string deviceName,
        string clientIp,
        CancellationToken cancellationToken,
        TaskCompletionSource<bool> tcs)
    {
        const int timeoutSeconds = 30;
        int remaining = timeoutSeconds;
        bool decided = false;

        var dialog = new Form
        {
            Text = T("Yeni Cihaz Onayı / New Device Approval", "New Device Approval / Yeni Cihaz Onayı"),
            Size = new Size(460, 240),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            StartPosition = FormStartPosition.CenterScreen,
            TopMost = true,
            ShowInTaskbar = true,
            BackColor = BgPrimary,
            ForeColor = TextPrimary,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
            Icon = _appIcon ?? SystemIcons.Application
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(16)
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));

        var heading = new Label
        {
            Text = "Yeni cihaz bağlanmak istiyor / New device wants to connect",
            Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
            ForeColor = AccentAmber,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft
        };
        layout.Controls.Add(heading, 0, 0);

        var detailCard = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = BgCard,
            Padding = new Padding(12),
            Margin = new Padding(0, 4, 0, 6)
        };
        var deviceLabel = new Label
        {
            Text = $"{T("Cihaz", "Device")}: {deviceName}",
            Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            ForeColor = AccentSky,
            AutoSize = false,
            AutoEllipsis = true,
            Dock = DockStyle.Top,
            Height = 24
        };
        var ipLabel = new Label
        {
            Text = $"{T("IP Adresi", "Client IP")}: {clientIp}",
            Font = new Font("Consolas", 9.5f, FontStyle.Bold),
            ForeColor = TextPrimary,
            AutoSize = false,
            Dock = DockStyle.Top,
            Height = 24
        };
        detailCard.Controls.Add(ipLabel);
        detailCard.Controls.Add(deviceLabel);
        layout.Controls.Add(detailCard, 0, 1);

        var countdownLabel = new Label
        {
            Text = T(
                $"Yanıt verilmezse {remaining} saniye içinde otomatik reddedilir.",
                $"Auto-denies in {remaining} seconds if no action is taken."),
            Font = new Font("Segoe UI", 8.25f),
            ForeColor = TextSecondary,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft
        };
        layout.Controls.Add(countdownLabel, 0, 2);

        var buttonRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Padding = new Padding(0, 6, 0, 0)
        };

        var allowBtn = CreateStyledButton(T("İzin Ver (Allow)", "Allow (İzin Ver)"), BgSuccess, 152, 32);
        allowBtn.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
        allowBtn.Margin = new Padding(8, 0, 0, 0);

        var denyBtn = CreateStyledButton(
            T($"Reddet (Deny) ({remaining}s)", $"Deny (Reddet) ({remaining}s)"),
            BgDanger,
            168,
            32);
        denyBtn.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
        denyBtn.Margin = Padding.Empty;

        buttonRow.Controls.Add(allowBtn);
        buttonRow.Controls.Add(denyBtn);
        layout.Controls.Add(buttonRow, 0, 3);
        dialog.Controls.Add(layout);

        // Intentionally do not set AcceptButton so stray Enter keystrokes cannot approve a device
        dialog.CancelButton = denyBtn;

        var timer = new System.Windows.Forms.Timer { Interval = 1000 };
        int cancelled = 0;

        void CompleteAndClose(bool allow)
        {
            if (decided)
            {
                return;
            }
            decided = true;
            timer.Stop();
            tcs.TrySetResult(allow);
            if (!dialog.IsDisposed)
            {
                dialog.Close();
            }
        }

        allowBtn.Click += (s, e) => CompleteAndClose(true);
        denyBtn.Click += (s, e) => CompleteAndClose(false);

        timer.Tick += (s, e) =>
        {
            remaining--;
            if (remaining <= 0)
            {
                CompleteAndClose(false);
                return;
            }

            denyBtn.Text = T($"Reddet (Deny) ({remaining}s)", $"Deny (Reddet) ({remaining}s)");
            countdownLabel.Text = T(
                $"Yanıt verilmezse {remaining} saniye içinde otomatik reddedilir.",
                $"Auto-denies in {remaining} seconds if no action is taken.");
        };

        var cancelRegistration = cancellationToken.Register(() =>
        {
            Interlocked.Exchange(ref cancelled, 1);
            if (dialog.IsDisposed || !dialog.IsHandleCreated)
            {
                tcs.TrySetResult(false);
                return;
            }
            try
            {
                dialog.BeginInvoke(new Action(() => CompleteAndClose(false)));
            }
            catch
            {
                tcs.TrySetResult(false);
            }
        });

        dialog.FormClosed += (s, e) =>
        {
            timer.Stop();
            timer.Dispose();
            cancelRegistration.Dispose();
            if (!decided)
            {
                decided = true;
                tcs.TrySetResult(false);
            }
        };

        if (Volatile.Read(ref cancelled) != 0 || cancellationToken.IsCancellationRequested || IsDisposed || Disposing)
        {
            timer.Dispose();
            cancelRegistration.Dispose();
            dialog.Dispose();
            tcs.TrySetResult(false);
            return;
        }

        try
        {
            SystemSounds.Exclamation.Play();
        }
        catch
        {
            // Ignore audio errors
        }

        timer.Start();
        dialog.Show();
        dialog.BringToFront();
        dialog.Activate();
    }

    private static string FormatPin(string pin)
    {
        if (pin.Length == 6)
        {
            return $"{pin[..3]} {pin[3..]}";
        }
        return pin;
    }

    private static string TruncateNotifyText(string text)
    {
        return text.Length <= 63 ? text : text[..63];
    }

    public void MinimizeToTray()
    {
        Hide();
    }

    public void ExitApplication()
    {
        _isExplicitExit = true;
        Close();
    }

    public void ShowAndRestore()
    {
        _allowVisible = true;
        ShowInTaskbar = true;
        Show();
        WindowState = FormWindowState.Normal;
        BringToFront();
        Activate();
    }

    public void AddLog(string message)
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            if (!IsHandleCreated)
            {
                return;
            }
            try
            {
                BeginInvoke(new Action(() => AddLog(message)));
            }
            catch
            {
                // Form may be closing
            }
            return;
        }

        var entry = $"[{DateTime.Now:HH:mm:ss}] {message}";
        _logListBox.Items.Insert(0, entry);
        if (_logListBox.Items.Count > 100)
        {
            _logListBox.Items.RemoveAt(_logListBox.Items.Count - 1);
        }
    }

    private void UpdatePairingDisplay()
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            if (!IsHandleCreated)
            {
                return;
            }
            try
            {
                BeginInvoke(new Action(UpdatePairingDisplay));
            }
            catch
            {
                // Form may be closing
            }
            return;
        }

        _pinLabel.Text = FormatPin(_pairingManager.CurrentPairingCode);
        UpdateTrayLabels();
        UpdatePairedDevicesUi();
        RefreshQrCode();
    }

    private void UpdatePairedDevicesUi()
    {
        _pairedListBox.Items.Clear();
        var paired = _pairingManager.GetPairedDevices();
        if (paired.Count == 0)
        {
            _pairedListBox.Items.Add(T(
                "Eşleşmiş cihaz yok (ilk eşleştirme bekleniyor...)",
                "No paired devices (awaiting first pair...)"));
            _revokeBtn.Enabled = false;
            return;
        }

        _revokeBtn.Enabled = true;
        foreach (var dev in paired)
        {
            var ipText = string.IsNullOrWhiteSpace(dev.LastIp) ? "-" : dev.LastIp;
            var display = $"{dev.DeviceName} [{dev.DeviceId}] • {ipText} • {dev.LastUsedAt.ToLocalTime():g}";
            _pairedListBox.Items.Add(new PairedDeviceListItem(dev.DeviceId, display));
        }
    }

    private void UpdateActiveClientsUi()
    {
        _clientsCountLabel.Text = T(
            $"Bağlı: {_activeClientCount} (Doğrulanmış: {_authenticatedClientCount})",
            $"Connected: {_activeClientCount} (Authenticated: {_authenticatedClientCount})");

        _clientsListBox.Items.Clear();
        if (_activeClientCount == 0)
        {
            _clientsListBox.Items.Add(T(
                "Aktif bağlantı yok (iPhone bekleniyor...)",
                "No active connections (waiting for iPhone...)"));
        }
        else
        {
            _clientsListBox.Items.Add(T(
                $"● Aktif WebSocket Oturumu ({DateTime.Now:HH:mm:ss})",
                $"● Active WebSocket Session ({DateTime.Now:HH:mm:ss})"));
        }
    }

    private void OnPairingStateChanged()
    {
        UpdatePairingDisplay();
    }

    private void OnActiveConnectionsChanged(int count)
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            if (!IsHandleCreated)
            {
                return;
            }
            try
            {
                BeginInvoke(new Action(() => OnActiveConnectionsChanged(count)));
            }
            catch
            {
                // Form may be closing
            }
            return;
        }

        _activeClientCount = count;
        _authenticatedClientCount = _wsManager.AuthenticatedConnectionCount;
        UpdateActiveClientsUi();
        UpdateTrayLabels();

        AddLog(T(
            $"Bağlantı durumu değişti. Aktif: {_activeClientCount}, Doğrulanmış: {_authenticatedClientCount}",
            $"Connection state changed. Active: {_activeClientCount}, Authenticated: {_authenticatedClientCount}"));
    }

    private const string StartupRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppName = "RemoteControlSuite";

    private static bool IsStartWithWindowsEnabled()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(StartupRegistryKey, false);
            return key?.GetValue(AppName) != null;
        }
        catch
        {
            return false;
        }
    }

    private static void SetStartWithWindows(bool enable)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(StartupRegistryKey, true);
            if (key == null) return;

            if (enable)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath))
                {
                    key.SetValue(AppName, $"\"{exePath}\" --tray");
                }
            }
            else
            {
                key.DeleteValue(AppName, false);
            }
        }
        catch
        {
            // Ignore registry errors
        }
    }

    private void OnUpdateStatusChanged(UpdateStatus status)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        try
        {
            BeginInvoke(new Action(() =>
            {
                if (IsDisposed)
                {
                    return;
                }
                _latestUpdateStatus = status;
                UpdateBannerUi();
            }));
        }
        catch
        {
            // Form may be closing
        }
    }

    private void UpdateBannerUi()
    {
        bool show = _latestUpdateStatus is { UpdateAvailable: true, LatestVersion: not null };
        _updateBannerPanel.Visible = show;
        _mainLayout.RowStyles[1].Height = show ? 34 : 0;

        if (!show)
        {
            return;
        }

        var latest = _latestUpdateStatus!.LatestVersion!;
        _updateLinkLabel.Text = T(
            $"Yeni sürüm mevcut: v{latest} (mevcut: v{UpdateCheckerService.CurrentVersion}) — GitHub Releases'ta görüntüle",
            $"Update available: v{latest} (current: v{UpdateCheckerService.CurrentVersion}) — View on GitHub Releases");
    }

    private void OpenUpdateReleaseUrl()
    {
        var url = _latestUpdateStatus?.ReleaseUrl;
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AddLog(T($"Güncelleme bağlantısı açılamadı: {ex.Message}", $"Could not open update URL: {ex.Message}"));
        }
    }

    private async Task RefreshElevatedStartupStateAsync()
    {
        try
        {
            bool enabled = await Task.Run(ElevatedStartupHelper.IsElevatedTaskEnabled, _formCts.Token)
                .ConfigureAwait(false);
            if (IsDisposed || Disposing || !IsHandleCreated || _formCts.IsCancellationRequested)
            {
                return;
            }

            BeginInvoke(new Action(() =>
            {
                if (IsDisposed)
                {
                    return;
                }
                _suppressElevatedCheckEvent = true;
                try
                {
                    _elevatedStartupCheck.Checked = enabled;
                }
                finally
                {
                    _suppressElevatedCheckEvent = false;
                }
            }));
        }
        catch
        {
            // Non-fatal
        }
    }

    private async void OnElevatedStartupCheckedChanged()
    {
        if (_suppressElevatedCheckEvent || IsDisposed)
        {
            return;
        }

        bool enable = _elevatedStartupCheck.Checked;
        _elevatedStartupCheck.Enabled = false;

        try
        {
            var result = await Task.Run(() => enable
                ? ElevatedStartupHelper.EnableElevatedTask()
                : ElevatedStartupHelper.DisableElevatedTask());

            if (IsDisposed)
            {
                return;
            }

            if (result.Success)
            {
                AddLog(enable
                    ? T("Yüksek yetkili başlangıç görevi (UAC) etkinleştirildi.", "Elevated startup task (UAC) enabled.")
                    : T("Yüksek yetkili başlangıç görevi (UAC) devre dışı bırakıldı.", "Elevated startup task (UAC) disabled."));
                return;
            }

            // Revert checkbox state on failure or user UAC cancel
            _suppressElevatedCheckEvent = true;
            try
            {
                _elevatedStartupCheck.Checked = !enable;
            }
            finally
            {
                _suppressElevatedCheckEvent = false;
            }

            if (result.ErrorMessage == "UAC_CANCELLED")
            {
                AddLog(T("UAC onayı kullanıcı tarafından iptal edildi.", "UAC prompt was cancelled by user."));
            }
            else
            {
                AddLog(T(
                    $"Görev Zamanlayıcı işlemi başarısız: {result.ErrorMessage}",
                    $"Scheduled task update failed: {result.ErrorMessage}"));
                MessageBox.Show(
                    this,
                    T($"İşlem tamamlanamadı:\n\n{result.ErrorMessage}", $"Operation failed:\n\n{result.ErrorMessage}"),
                    T("Yüksek Yetkili Başlangıç", "Elevated Startup"),
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }
        finally
        {
            if (!IsDisposed)
            {
                _elevatedStartupCheck.Enabled = true;
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
            _wsManager.ActiveConnectionsChanged -= OnActiveConnectionsChanged;
            _pairingManager.PairingStateChanged -= OnPairingStateChanged;
            if (_updateChecker != null)
            {
                _updateChecker.StatusChanged -= OnUpdateStatusChanged;
            }
            _pairingManager.ApprovalHandler = null;

            _formCts.Cancel();

            var qrImg = _qrPictureBox?.Image;
            if (_qrPictureBox != null)
            {
                _qrPictureBox.Image = null;
            }
            qrImg?.Dispose();

            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _trayContextMenu.Dispose();
            _toolTip.Dispose();

            if (_ownsAppIcon)
            {
                _appIcon?.Dispose();
            }

            _formCts.Dispose();
        }
        base.Dispose(disposing);
    }
}
