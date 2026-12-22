using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using AgentSessionMonitor.Core;

namespace AgentSessionMonitor;

public sealed class MonitorForm : Form
{
    private static readonly Color Background = Color.FromArgb(13, 23, 38);
    private static readonly Color Surface = Color.FromArgb(21, 36, 54);
    private static readonly Color SurfaceAlternate = Color.FromArgb(25, 42, 61);
    private static readonly Color Foreground = Color.FromArgb(229, 239, 248);
    private static readonly Color Muted = Color.FromArgb(158, 179, 200);
    private static readonly Color Teal = Color.FromArgb(77, 222, 193);
    private static readonly Color Amber = Color.FromArgb(255, 201, 112);
    private static readonly Color Red = Color.FromArgb(255, 151, 151);
    private readonly ChatMonitor _monitor;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly System.Windows.Forms.Timer _pollTimer = new() { Interval = 2000 };
    private readonly System.Windows.Forms.Timer _completionTimer = new() { Interval = 100 };
    private readonly System.Windows.Forms.Timer _smokeTimer = new() { Interval = 25000 };
    private readonly ToolTip _toolTip = new() { AutoPopDelay = 20000, InitialDelay = 400 };
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _trayMenu;
    private readonly Icon _appIcon;
    private readonly MiniMonitorForm _miniWindow;
    private readonly AttentionForm _attentionWindow;
    private readonly AttentionTracker _attention;
    private readonly AttentionStore? _attentionStore;
    private readonly AttentionSounds? _sounds;
    private readonly Button _attentionButton;
    private readonly ToolStripMenuItem _attentionMenu;
    private readonly ToolStripMenuItem _soundMenu;
    private bool _soundsEnabled = true;
    private readonly bool _silent;
    private string? _soundWarning;
    private readonly bool _startMini;
    private bool _miniMode;
    private bool _switchingSession;
    private readonly string? _smokeOutputDirectory;
    private readonly TableLayoutPanel _layout;
    private readonly Label _source;
    private readonly Label _refreshStatus;
    private readonly Label _error;
    private readonly Label _runningValue;
    private readonly Label _waitingValue;
    private readonly Label _idleValue;
    private readonly Label _footer;
    private readonly Label _empty;
    private readonly TextBox _search;
    private readonly CheckBox _activeOnly;
    private readonly SessionRunHistory _history;
    private readonly RunHistoryStore? _historyStore;
    private readonly Label _title;
    private readonly Label _subtitle;
    private readonly Button _historyButton;
    private readonly Button _backButton;
    private bool _showingHistory;
    private string _otherSearch = "";
    private readonly CheckBox _alwaysOnTop;
    private readonly Button _refresh;
    private readonly Button _openApp;
    private readonly MetadataGrid _grid;
    private readonly TextBox _details;
    private readonly List<Font> _ownedFonts = [];
    private MonitorSnapshot? _snapshot;
    private Task<MonitorSnapshot>? _pollWorker;
    private bool _polling;
    private bool _closing;
    private bool _monitorDisposed;
    private bool _resourcesDisposed;
    private bool _rebuildingRows;
    private bool _smokeFinishing;
    private bool _layoutInitialized;
    private FormWindowState _restoreState = FormWindowState.Normal;

    public int ExitCode { get; private set; }

    public MonitorForm(string? rootPath = null, string? smokeOutputDirectory = null, string? vsCodeRoot = null,
        string? copilotRoot = null, bool startMini = false, bool silent = false)
    {
        SuspendLayout();
        _monitor = new ChatMonitor(rootPath, vsCodeRoot, copilotRoot);
        _smokeOutputDirectory = smokeOutputDirectory;
        if (smokeOutputDirectory is null)
        {
            _historyStore = new RunHistoryStore(rootPath, vsCodeRoot, copilotRoot);
            _attentionStore = new AttentionStore(rootPath, vsCodeRoot, copilotRoot);
        }
        _history = _historyStore?.Load() ?? new SessionRunHistory();
        (_attention, _soundsEnabled) = _attentionStore?.Load() ?? (new AttentionTracker(), true);
        _silent = silent || smokeOutputDirectory is not null;
        if (!_silent)
        {
            _sounds = new AttentionSounds();
            _sounds.SetEnabled(_soundsEnabled);
            _sounds.PlaybackFailed += warning =>
            {
                if (_closing || !IsHandleCreated)
                    return;
                try
                {
                    BeginInvoke(() => { if (!_closing) { _soundWarning = warning; UpdateAttention(); } });
                }
                catch (InvalidOperationException) when (_closing || IsDisposed) { }
            };
        }
        _startMini = startMini;
        Text = Program.AppName;
        AccessibleName = Text;
        AutoScaleMode = AutoScaleMode.None;
        Font = CreateFont(9.5f);
        BackColor = Background;
        ForeColor = Foreground;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1120, 720);
        MinimumSize = new Size(850, 550);
        _appIcon = CreateAppIcon();
        Icon = _appIcon;

        _layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8,
            Padding = new Padding(16), BackColor = Background
        };
        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var height in new float[] { 60, 36, 0, 62, 42 })
            _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 93));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        Controls.Add(_layout);

        var heading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
        heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        heading.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _title = MakeLabel(Program.AppName, Foreground);
        _toolTip.SetToolTip(_title, StatusPalette.Legend);
        _title.Font = CreateFont(21, FontStyle.Bold);
        var headingBar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty };
        headingBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        headingBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        headingBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 158));
        headingBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        headingBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 124));
        headingBar.Controls.Add(_title, 0, 0);
        var navigation = new Panel { Dock = DockStyle.Fill, Margin = new Padding(3, 5, 0, 5) };
        _historyButton = MakeButton("Session &history");
        _historyButton.AccessibleName = "Session history";
        _historyButton.Click += (_, _) => SetHistoryView(true);
        _backButton = MakeButton("&Back to dashboard");
        _backButton.AccessibleName = "Back to dashboard";
        _backButton.Visible = false;
        _backButton.Click += (_, _) => SetHistoryView(false);
        navigation.Controls.AddRange([_historyButton, _backButton]);
        headingBar.Controls.Add(navigation, 1, 0);
        var miniButton = MakeButton("&Mini window");
        miniButton.Click += (_, _) => ShowMiniWindow();
        headingBar.Controls.Add(miniButton, 2, 0);
        _attentionButton = MakeButton("Attention (0)");
        _attentionButton.AccessibleName = "Attention";
        _attentionButton.Click += (_, _) => ShowAttention();
        headingBar.Controls.Add(_attentionButton, 3, 0);
        heading.Controls.Add(headingBar, 0, 0);
        _subtitle = MakeLabel(DashboardSubtitle, Muted);
        heading.Controls.Add(_subtitle, 0, 1);
        _layout.Controls.Add(heading, 0, 0);

        var sourceBar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        sourceBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        sourceBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        sourceBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, _monitor.IncludesCopilot ? 510 : _monitor.IncludesVsCode ? 370 : 237));
        _source = MakeLabel($"Source: {rootPath ?? ScoutMonitor.DefaultRootPath}", Muted);
        _source.AutoEllipsis = true;
        _refreshStatus = new RefreshStatusLabel
        {
            Name = "RefreshStatus", Text = "Connecting to local source…", ForeColor = Teal,
            Dock = DockStyle.Fill, Margin = Padding.Empty, UseMnemonic = false
        };
        _refreshStatus.TextAlign = ContentAlignment.MiddleRight;
        _refreshStatus.Font = CreateFont(8.5f);
        sourceBar.Controls.Add(_source, 0, 0);
        sourceBar.Controls.Add(_refreshStatus, 1, 0);
        _layout.Controls.Add(sourceBar, 0, 1);

        _error = MakeLabel("", Red);
        _error.BackColor = Color.FromArgb(61, 35, 47);
        _error.Padding = new Padding(9, 3, 9, 3);
        _error.AutoEllipsis = true;
        _error.Visible = false;
        _error.AccessibleName = "Source error";
        _layout.Controls.Add(_error, 0, 2);

        var counts = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        counts.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (var index = 0; index < 3; index++)
            counts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
        counts.Controls.Add(CreateCountCard("Running", "Running + using tools", Teal, out _runningValue), 0, 0);
        counts.Controls.Add(CreateCountCard("Waiting", "Approval · input · quiet", Amber, out _waitingValue), 1, 0);
        counts.Controls.Add(CreateCountCard("Idle", "Idle · stopped · unknown", Muted, out _idleValue), 2, 0);
        _layout.Controls.Add(counts, 0, 3);

        var filters = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 1, Margin = Padding.Empty };
        filters.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 38));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var width in new float[] { 105, 124, 84, 107 })
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
        var findLabel = MakeLabel("Find", Muted);
        filters.Controls.Add(findLabel, 0, 0);
        _search = new TextBox
        {
            Dock = DockStyle.Fill, Margin = new Padding(0, 8, 12, 6),
            BackColor = Surface, ForeColor = Foreground, BorderStyle = BorderStyle.FixedSingle,
            PlaceholderText = "Search titles, source, workspace or model", AccessibleName = "Search chat metadata"
        };
        _search.TextChanged += (_, _) => RebuildRows();
        filters.Controls.Add(_search, 1, 0);
        _activeOnly = MakeCheckBox("&Active only", true);
        _activeOnly.CheckedChanged += (_, _) => RebuildRows();
        _toolTip.SetToolTip(_activeOnly, "Show active chats and chats needing attention. Errors and data warnings remain visible. Clear this filter to show all idle, stopped and unknown chats. Counts above include all chats.");
        filters.Controls.Add(_activeOnly, 2, 0);
        _alwaysOnTop = MakeCheckBox("Always on &top", false);
        _alwaysOnTop.CheckedChanged += (_, _) => TopMost = _alwaysOnTop.Checked;
        filters.Controls.Add(_alwaysOnTop, 3, 0);
        _refresh = MakeButton("&Refresh");
        _refresh.Click += (_, _) => StartPoll(userInitiated: true);
        filters.Controls.Add(_refresh, 4, 0);
        _openApp = MakeButton("&Open Scout");
        _openApp.Click += async (_, _) => await OpenSessionAsync(RowChat(_grid?.CurrentRow), this);
        _toolTip.SetToolTip(_openApp, "Activate the selected chat's app. Copilot CLI rows open their session folder instead of creating a new terminal session. Does not switch to a specific chat. Only runs when you click.");
        filters.Controls.Add(_openApp, 5, 0);
        _layout.Controls.Add(filters, 0, 4);

        var gridHost = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Margin = Padding.Empty };
        _grid = new MetadataGrid
        {
            Dock = DockStyle.Fill, BackgroundColor = Surface, BorderStyle = BorderStyle.None,
            ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false, MultiSelect = false, RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoGenerateColumns = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, EnableHeadersVisualStyles = false,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            ColumnHeadersHeight = 36, GridColor = Color.FromArgb(42, 61, 80),
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
            AccessibleName = "Monitored chats", AccessibleDescription = "Scout, VS Code and GitHub Copilot chats, active first. Select a row for source evidence and warnings.",
            RowTemplate = { Height = 36 }
        };
        _grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = SurfaceAlternate, ForeColor = Muted, SelectionBackColor = SurfaceAlternate,
            SelectionForeColor = Foreground, Font = CreateFont(9, FontStyle.Bold),
            Padding = new Padding(7, 0, 7, 0)
        };
        _grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Surface, ForeColor = Foreground, SelectionBackColor = Color.FromArgb(32, 78, 91),
            SelectionForeColor = Color.White, Padding = new Padding(7, 0, 7, 0),
            NullValue = "—", WrapMode = DataGridViewTriState.False
        };
        _grid.AlternatingRowsDefaultCellStyle.BackColor = SurfaceAlternate;
        AddColumn("Status", 110, 13);
        AddColumn("Chat title", 180, 29);
        AddColumn("Activity", 155, 24);
        AddColumn("Model", 100, 11);
        AddColumn("Updated", 105, 12);
        AddColumn("Source", 135, 14);
        _grid.Columns[5].DisplayIndex = 0;
        _grid.SelectionChanged += (_, _) => UpdateDetails();
        _grid.CellDoubleClick += async (_, e) =>
        {
            if (e.RowIndex >= 0)
                await OpenSessionAsync(RowChat(_grid.Rows[e.RowIndex]), this);
        };
        gridHost.Controls.Add(_grid);
        _empty = MakeLabel("Reading local Scout metadata…", Muted);
        _empty.Dock = DockStyle.None;
        _empty.TextAlign = ContentAlignment.MiddleCenter;
        _empty.BackColor = Surface;
        gridHost.Controls.Add(_empty);
        _empty.BringToFront();
        gridHost.Resize += (_, _) =>
            _empty.SetBounds(8, _grid.ColumnHeadersHeight + 3, Math.Max(0, gridHost.ClientSize.Width - 16),
                Math.Max(0, gridHost.ClientSize.Height - _grid.ColumnHeadersHeight - 6));
        _layout.Controls.Add(gridHost, 0, 5);

        var detailHost = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Surface,
            Margin = new Padding(0, 8, 0, 0), Padding = new Padding(10, 4, 10, 4)
        };
        detailHost.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        detailHost.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var detailHeading = MakeLabel("CHAT EVIDENCE", Muted);
        detailHeading.Font = CreateFont(8, FontStyle.Bold);
        detailHost.Controls.Add(detailHeading, 0, 0);
        _details = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None,
            BackColor = Surface, ForeColor = Foreground, ScrollBars = ScrollBars.Vertical,
            Margin = Padding.Empty, AccessibleName = "Selected chat ID and evidence",
            Text = "Select a chat to see its ID, activity evidence and data warnings."
        };
        detailHost.Controls.Add(_details, 0, 1);
        _layout.Controls.Add(detailHost, 0, 6);
        _footer = MakeLabel("Metadata only · Refreshes every 2 seconds · Minimize to notification area", Muted);
        _footer.Font = CreateFont(8.5f);
        _footer.AutoEllipsis = true;
        _layout.Controls.Add(_footer, 0, 7);

        _miniWindow = new MiniMonitorForm(_appIcon);
        _miniWindow.SetOpenAction(SessionNavigation.Describe);
        _miniWindow.OpenSessionRequested += async chat => await OpenSessionAsync(chat, _miniWindow);
        _miniWindow.DashboardRequested += () => ShowDashboard();
        _miniWindow.HistoryRequested += () => ShowDashboard(history: true);
        _miniWindow.AttentionRequested += ShowAttention;
        _miniWindow.HideRequested += () => _miniMode = true;
        _attentionWindow = new AttentionForm(_appIcon);
        _attentionWindow.OpenSessionRequested += async chat => await OpenSessionAsync(chat, _attentionWindow);
        _attentionWindow.MarkSeenRequested += key =>
        {
            _attention.MarkSeen(key);
            SaveAttention();
            UpdateAttention();
        };
        _attentionWindow.MarkAllSeenRequested += () =>
        {
            _attention.MarkAllSeen();
            SaveAttention();
            UpdateAttention();
        };
        _attentionWindow.SoundsEnabledChanged += SetSoundsEnabled;
        _attentionWindow.ReturnRequested += RestoreFromTray;
        _trayMenu = new ContextMenuStrip { BackColor = Surface, ForeColor = Foreground };
        _trayMenu.Items.Add($"Show {Program.AppName}", null, (_, _) => RestoreFromTray());
        _trayMenu.Items.Add("Floating mini window", null, (_, _) => ShowMiniWindow());
        _trayMenu.Items.Add("Full dashboard", null, (_, _) => ShowDashboard());
        _trayMenu.Items.Add("Session history", null, (_, _) => ShowDashboard(history: true));
        _attentionMenu = new ToolStripMenuItem("Attention (0)", null, (_, _) => ShowAttention());
        _trayMenu.Items.Add(_attentionMenu);
        _soundMenu = new ToolStripMenuItem("Sound alerts") { CheckOnClick = true, Checked = _soundsEnabled };
        _soundMenu.CheckedChanged += (_, _) =>
        {
            if (_soundMenu.Checked != _soundsEnabled)
                SetSoundsEnabled(_soundMenu.Checked);
        };
        _trayMenu.Items.Add(_soundMenu);
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add("Quit", null, (_, _) => Close());
        _tray = new NotifyIcon
        {
            Icon = _appIcon, Text = Program.AppName, ContextMenuStrip = _trayMenu, Visible = true
        };
        _tray.DoubleClick += (_, _) => RestoreFromTray();
        UpdateAttention();
        _pollTimer.Tick += (_, _) => StartPoll();
        _completionTimer.Tick += (_, _) => CollectPoll();
        _smokeTimer.Tick += (_, _) => FinishSmokeTest("Initial poll did not complete within 25 seconds.");
        Shown += (_, _) =>
        {
            ApplyDpiScale(DeviceDpi / 96f);
            _layoutInitialized = true;
            _pollTimer.Start();
            if (_smokeOutputDirectory is not null)
                _smokeTimer.Start();
            StartPoll();
            if (_startMini)
                ShowMiniWindow();
        };
        ResumeLayout(false);
        PerformLayout();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        // Build at 96-DPI logical dimensions, then scale against the actual monitor,
        // not the system DPI reported before this window has a handle.
        e.Cancel = true;
        base.OnDpiChanged(e);
        if (!_layoutInitialized)
            return;
        ApplyDpiScale(e.DeviceDpiNew / (float)e.DeviceDpiOld);
        Bounds = e.SuggestedRectangle;
    }

    private void ApplyDpiScale(float factor)
    {
        if (Math.Abs(factor - 1f) < .001f)
            return;
        SuspendLayout();
        Scale(new SizeF(factor, factor));
        MinimumSize = new Size((int)(850 * DeviceDpi / 96f), (int)(550 * DeviceDpi / 96f));
        ResumeLayout(true);
    }

    private Font CreateFont(float size, FontStyle style = FontStyle.Regular)
    {
        var font = new Font("Segoe UI", size, style, GraphicsUnit.Point);
        _ownedFonts.Add(font);
        return font;
    }

    private static Label MakeLabel(string text, Color color) => new()
    {
        Text = text, ForeColor = color, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        Margin = Padding.Empty, UseMnemonic = false
    };

    private static CheckBox MakeCheckBox(string text, bool isChecked) => new()
    {
        Text = text, Checked = isChecked, Dock = DockStyle.Fill, ForeColor = Foreground,
        Margin = new Padding(0, 0, 5, 0), AutoSize = false
    };

    private static Button MakeButton(string text)
    {
        var button = new Button
        {
            Text = text, Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat,
            BackColor = SurfaceAlternate, ForeColor = Foreground, Margin = new Padding(3, 5, 0, 5),
            Cursor = Cursors.Hand, UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderColor = Color.FromArgb(55, 90, 110);
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(38, 73, 88);
        return button;
    }

    private Control CreateCountCard(string title, string caption, Color accent, out Label value)
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill, BackColor = Surface, Margin = new Padding(0, 3, 6, 3)
        };
        value = MakeLabel("—", accent);
        value.Font = CreateFont(25, FontStyle.Bold);
        value.Dock = DockStyle.Left;
        value.Width = 76;
        value.Padding = new Padding(12, 0, 0, 0);
        value.AutoEllipsis = true;
        value.AccessibleName = $"{title} chat count";
        var text = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 6, 5, 4) };
        var label = MakeLabel(title, Foreground);
        label.Font = CreateFont(10, FontStyle.Bold);
        label.Dock = DockStyle.Top;
        label.Height = 24;
        var sublabel = MakeLabel(caption, Muted);
        sublabel.Font = CreateFont(8.25f);
        sublabel.TextAlign = ContentAlignment.TopLeft;
        sublabel.AutoEllipsis = true;
        text.Controls.Add(sublabel);
        text.Controls.Add(label);
        card.Controls.Add(text);
        card.Controls.Add(value);
        return card;
    }

    private void AddColumn(string name, int minimumWidth, float fillWeight) =>
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = name, HeaderText = name, MinimumWidth = minimumWidth,
            FillWeight = fillWeight, SortMode = DataGridViewColumnSortMode.NotSortable
        });

    private void StartPoll(bool userInitiated = false)
    {
        if (_closing)
            return;
        if (userInitiated)
        {
            _refresh.Enabled = false;
            _refreshStatus.Text = "Refreshing local metadata…";
        }
        // A manual request can use an in-flight poll without starting a second reader.
        if (_polling)
            return;
        _polling = true;
        _pollWorker = Task.Run(() => _monitor.Poll(), _lifetime.Token);
        _completionTimer.Start();
    }

    private void CollectPoll()
    {
        if (_closing || _pollWorker is not { IsCompleted: true } worker)
            return;
        _completionTimer.Stop();
        try
        {
            // Only completed work is collected on the UI thread. No worker continuation
            // posts back to a window that might have been closed in the meantime.
            var snapshot = worker.GetAwaiter().GetResult();
            _snapshot = snapshot;
            _history.Update(snapshot);
            _historyStore?.Save(_history);
            var alerts = _attention.Update(snapshot);
            SaveAttention();
            _sounds?.Enqueue(alerts);
            var sourceError = snapshot.Error;
            if (string.IsNullOrWhiteSpace(snapshot.RootPath))
                sourceError = "The monitor did not report a source directory.";
            ShowSourceError(sourceError, snapshot.Sessions.Count(chat => !string.IsNullOrWhiteSpace(chat.DataWarning)),
                snapshot.TitleWarning, snapshot.VsCodeWarning, snapshot.CopilotWarning);
            _source.Text = snapshot.IncludesVsCode || snapshot.IncludesCopilot
                ? $"Sources: Scout{(snapshot.IncludesVsCode ? " + VS Code" : "")}{(snapshot.IncludesCopilot ? " + Copilot" : "")}"
                : $"Source: {snapshot.RootPath}";
            _toolTip.SetToolTip(_source, $"Scout: {snapshot.RootPath}" +
                (snapshot.IncludesVsCode ? "\nVS Code: saved title indices and local session state; updates may lag the editor." : "") +
                (snapshot.IncludesCopilot ? "\nGitHub Copilot: local desktop/CLI titles, lifecycle records and per-session owner locks." : ""));
            var codeStatus = snapshot.IncludesVsCode ? $" · VS Code {(snapshot.IsVsCodeRunning ? "detected" : "not detected")}" : "";
            var copilotStatus = snapshot.IncludesCopilot ? $" · Copilot owner {(snapshot.HasLiveCopilotOwner ? "live" : "absent")}" : "";
            _refreshStatus.Text = $"{(snapshot.IsScoutRunning ? "Scout detected" : "Scout not detected")}{codeStatus}{copilotStatus} · {snapshot.ObservedAt.ToLocalTime():HH:mm:ss}";
            _refreshStatus.ForeColor = !string.IsNullOrWhiteSpace(sourceError) ? Red
                : snapshot.TitleWarning is not null || snapshot.VsCodeWarning is not null || snapshot.CopilotWarning is not null ? Amber
                : snapshot.IsScoutRunning || snapshot.IsVsCodeRunning || snapshot.HasLiveCopilotOwner ? Teal : Muted;
            UpdateCounts(snapshot);
            RebuildRows();
            _miniWindow.UpdateSnapshot(snapshot);
            UpdateAttention();
            if (_smokeOutputDirectory is not null)
                FinishSmokeTest(string.IsNullOrWhiteSpace(sourceError)
                    ? snapshot.TitleWarning ?? snapshot.VsCodeWarning ?? snapshot.CopilotWarning : sourceError);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // Closing does not dispose the monitor while its disk read is still running.
        }
        catch (Exception exception)
        {
            if (_closing || IsDisposed)
                return;
            var message = $"Could not read chat metadata: {exception.Message}";
            var failedAt = DateTimeOffset.UtcNow;
            _miniWindow.ShowSourceError(message, failedAt);
            _history.MarkSourceUnavailable(failedAt);
            _historyStore?.Save(_history);
            UpdateAttention();
            ShowSourceError(message);
            _refreshStatus.Text = "Refresh failed · retrying every 2 s";
            _refreshStatus.ForeColor = Red;
            if (_showingHistory)
                RebuildRows();
            else if (_snapshot is null)
            {
                _empty.Text = "No source data is available. See the error above.";
                _empty.Visible = true;
            }
            else
                _footer.Text = "Refresh failed — showing the last successful metadata. Rows may be out of date.";
            if (_smokeOutputDirectory is not null)
                FinishSmokeTest(message);
        }
        finally
        {
            _polling = false;
            if (!_closing && !IsDisposed)
                _refresh.Enabled = true;
        }
    }

    private void ShowSourceError(string? message, int warningCount = 0, string? titleWarning = null,
        string? vsCodeWarning = null, string? copilotWarning = null)
    {
        var hasError = !string.IsNullOrWhiteSpace(message);
        var showAlert = hasError || warningCount > 0 || titleWarning is not null || vsCodeWarning is not null || copilotWarning is not null
            || _historyStore?.Warning is not null || _attentionStore?.Warning is not null || _soundWarning is not null;
        _error.Text = hasError
            ? $"SOURCE ERROR — {message}"
            : string.Join(" ", new[]
            {
                titleWarning is null ? "" : $"TITLE WARNING — {titleWarning}",
                vsCodeWarning is null ? "" : $"VS CODE WARNING — {vsCodeWarning}",
                copilotWarning is null ? "" : $"COPILOT WARNING — {copilotWarning}",
                warningCount > 0
                    ? $"DATA WARNINGS — {warningCount} chat(s) have incomplete or uncertain evidence. Select a flagged row for details."
                    : ""
            }.Where(text => text.Length > 0));
        if (_historyStore?.Warning is { } historyWarning)
            _error.Text = $"HISTORY — {historyWarning} {_error.Text}".TrimEnd();
        if (_attentionStore?.Warning is { } attentionWarning)
            _error.Text = $"ATTENTION — {attentionWarning} {_error.Text}".TrimEnd();
        if (_soundWarning is not null)
            _error.Text = $"SOUND — {_soundWarning} {_error.Text}".TrimEnd();
        _error.ForeColor = hasError ? Red : Amber;
        _error.BackColor = hasError ? Color.FromArgb(61, 35, 47) : Color.FromArgb(53, 43, 39);
        _toolTip.SetToolTip(_error, _error.Text);
        _error.Visible = showAlert;
        _layout.RowStyles[2].Height = showAlert ? 44f * DeviceDpi / 96f : 0;
    }

    private void UpdateCounts(MonitorSnapshot snapshot)
    {
        _runningValue.Text = snapshot.Sessions.Count(chat => chat.Status is ChatStatus.Running or ChatStatus.UsingTools).ToString();
        _waitingValue.Text = snapshot.Sessions.Count(chat => chat.Status is ChatStatus.WaitingForApproval or ChatStatus.WaitingForInput or ChatStatus.Quiet).ToString();
        _idleValue.Text = snapshot.Sessions.Count(chat => chat.Status is ChatStatus.Idle or ChatStatus.Stopped or ChatStatus.Unknown).ToString();
        _tray.Text = $"{Program.AppName}: {_attention.UnreadCount} new · {_runningValue.Text} running";
    }

    private const string DashboardSubtitle = "Scout, VS Code and GitHub Copilot activity, from read-only local metadata.";

    private void SetHistoryView(bool history)
    {
        if (_showingHistory == history)
            return;
        _showingHistory = history;
        Text = AccessibleName = history ? "Agent Session Monitor — Session history" : Program.AppName;
        _title.Text = history ? "Session history" : Program.AppName;
        _subtitle.Text = history ? "Run times and outcomes across restarts. Counts below show current chats." : DashboardSubtitle;
        _historyButton.Visible = !history;
        _backButton.Visible = history;
        _activeOnly.Visible = !history;
        _search.PlaceholderText = history ? "Search runs by title, source or outcome" : "Search titles, source, workspace or model";
        var previous = _search.Text;
        if (previous == _otherSearch)
            RebuildRows();
        else
            _search.Text = _otherSearch;
        _otherSearch = previous;
        UpdateAttention();
        (history ? _backButton : _historyButton).Focus();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_showingHistory && keyData == Keys.Escape)
        {
            SetHistoryView(false);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void RebuildRows()
    {
        if (_closing)
            return;
        ConfigureColumns();
        if (_showingHistory)
        {
            RebuildHistoryRows();
            return;
        }
        if (_snapshot is null)
        {
            _grid.Rows.Clear();
            _empty.Text = "Waiting for current chat metadata.";
            _empty.Visible = true;
            _footer.Text = "Waiting for current chats";
            UpdateDetails();
            return;
        }
        var selectedId = (_grid.CurrentRow?.Tag as ChatSnapshot)?.Id;
        var scrollRow = _grid.FirstDisplayedScrollingRowIndex;
        var query = _search.Text.Trim();
        var rows = _snapshot.Sessions
            .Where(chat => !_activeOnly.Checked || chat.IsActive || chat.NeedsAttention || !string.IsNullOrWhiteSpace(chat.DataWarning))
            .Where(chat => query.Length == 0 || Matches(chat, query))
            .OrderByDescending(chat => chat.IsActive)
            .ThenByDescending(chat => chat.NeedsAttention)
            .ThenByDescending(chat => chat.LastActivity ?? DateTimeOffset.MinValue)
            .ThenBy(chat => chat.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(chat => chat.Id, StringComparer.Ordinal)
            .ToList();

        _rebuildingRows = true;
        _grid.SuspendLayout();
        try
        {
            _grid.Rows.Clear();
            DataGridViewRow? selected = null;
            foreach (var chat in rows)
            {
                var warning = !string.IsNullOrWhiteSpace(chat.DataWarning);
                var index = _grid.Rows.Add(
                    $"{(warning ? "⚠ " : "")}{StatusText(chat)}",
                    string.IsNullOrWhiteSpace(chat.Title) ? "Untitled chat" : chat.Title,
                    chat.Activity,
                    string.IsNullOrWhiteSpace(chat.Model) ? "—" : chat.Model,
                    FormatUpdated(chat.LastActivity),
                    chat.Source);
                var row = _grid.Rows[index];
                row.Tag = chat;
                var appearance = StatusPalette.For(chat.Status);
                row.DefaultCellStyle.ForeColor = appearance.Foreground;
                row.DefaultCellStyle.SelectionForeColor = appearance.Foreground;
                row.DefaultCellStyle.BackColor = appearance.Background;
                row.DefaultCellStyle.SelectionBackColor = appearance.SelectedBackground;
                foreach (DataGridViewCell cell in row.Cells)
                    cell.ToolTipText = warning ? $"{cell.Value}\n\nData warning: {chat.DataWarning}" : cell.Value?.ToString() ?? "";
                row.Cells[1].ToolTipText += $"\n\nTitle source: {chat.TitleSource}";
                row.Cells[4].ToolTipText = chat.LastActivity?.ToLocalTime().ToString("F") ?? "No activity timestamp was observed.";
                if (chat.Id == selectedId)
                    selected = row;
            }
            if (selected is not null)
            {
                _grid.CurrentCell = selected.Cells[0];
                selected.Selected = true;
            }
            if (scrollRow >= 0 && scrollRow < _grid.RowCount)
                _grid.FirstDisplayedScrollingRowIndex = scrollRow;
        }
        finally
        {
            _grid.ResumeLayout();
            _rebuildingRows = false;
        }
        _empty.Text = !string.IsNullOrWhiteSpace(_snapshot.Error)
            ? "Source data is unavailable or incomplete. See the error above."
            : _snapshot.Sessions.Count == 0
                ? "No chats found in this source."
                : query.Length > 0
                    ? "No chats match your search."
                    : "No active chats. Clear “Active only” to see idle and stopped chats.";
        _empty.Visible = rows.Count == 0;
        var errors = _snapshot.Sessions.Count(chat => chat.Status == ChatStatus.Error);
        _footer.Text = $"Showing {rows.Count} of {_snapshot.Sessions.Count} chats · {errors} errors · Metadata only · Refresh every 2 s · Minimize to tray";
        _toolTip.SetToolTip(_footer, _footer.Text);
        UpdateDetails();
    }

    private void ConfigureColumns()
    {
        var history = _showingHistory;
        var headers = history
            ? new[] { "Outcome", "Chat title", "Started", "Ended", "Record", "Source" }
            : new[] { "Status", "Chat title", "Activity", "Model", "Updated", "Source" };
        for (var index = 0; index < headers.Length; index++)
            _grid.Columns[index].HeaderText = headers[index];
        _grid.Columns[3].MinimumWidth = history ? 145 : 100;
        _grid.Columns[2].FillWeight = history ? 19 : 24;
        _grid.Columns[3].FillWeight = history ? 19 : 11;
        _grid.AccessibleDescription = history
            ? "Latest 200 session runs across restarts. Stale runs last. Double-click a run to open its session."
            : "Scout, VS Code and GitHub Copilot chats, active first. Select a row for source evidence and warnings.";
    }

    private void RebuildHistoryRows()
    {
        var selectedKey = (_grid.CurrentRow?.Tag as SessionRunRecord)?.Key;
        var scrollRow = _grid.FirstDisplayedScrollingRowIndex;
        var query = _search.Text.Trim();
        var records = _history.Records.Where(record => query.Length == 0 || Matches(record.Chat, query)
            || RunOutcomeText(record).Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
        _rebuildingRows = true;
        _grid.SuspendLayout();
        try
        {
            _grid.Rows.Clear();
            DataGridViewRow? selected = null;
            foreach (var record in records)
            {
                var chat = record.Chat;
                var index = _grid.Rows.Add(RunOutcomeText(record), chat.Title,
                    FormatRunTime(record.StartedAt), FormatRunTime(record.EndedAt),
                    record.FromSavedMetadata ? "Last saved" : "Observed", chat.Source);
                var row = _grid.Rows[index];
                row.Tag = record;
                var status = record.IsStale ? ChatStatus.Unknown : record.Outcome switch
                {
                    SessionRunOutcome.Completed => ChatStatus.Idle,
                    SessionRunOutcome.Failed => ChatStatus.Error,
                    SessionRunOutcome.Cancelled => ChatStatus.Stopped,
                    SessionRunOutcome.Unconfirmed => ChatStatus.Unknown,
                    _ => chat.Status
                };
                var appearance = StatusPalette.For(status);
                row.DefaultCellStyle.ForeColor = appearance.Foreground;
                row.DefaultCellStyle.SelectionForeColor = appearance.Foreground;
                row.DefaultCellStyle.BackColor = appearance.Background;
                row.DefaultCellStyle.SelectionBackColor = appearance.SelectedBackground;
                foreach (DataGridViewCell cell in row.Cells)
                    cell.ToolTipText = RunDetails(record);
                if (record.Key == selectedKey)
                    selected = row;
            }
            if (selected is not null)
            {
                _grid.CurrentCell = selected.Cells[0];
                selected.Selected = true;
            }
            if (scrollRow >= 0 && scrollRow < _grid.RowCount)
                _grid.FirstDisplayedScrollingRowIndex = scrollRow;
        }
        finally
        {
            _grid.ResumeLayout();
            _rebuildingRows = false;
        }
        _empty.Text = query.Length > 0 ? "No runs match your search."
            : "No runs yet. New runs will appear here automatically.";
        _empty.Visible = records.Count == 0;
        var storage = _historyStore is { Warning: null } ? "Saved on this PC" : "In memory only";
        _footer.Text = $"{records.Count} of {_history.Records.Count} runs · Latest {SessionRunHistory.MaximumRecords} · {storage} · Esc to return to dashboard";
        _toolTip.SetToolTip(_footer, _footer.Text + "\r\nCounts above describe current chats. Start/end times are only shown when present in source metadata. Missing sessions are never inferred completed.");
        UpdateDetails();
    }

    private static ChatSnapshot? RowChat(DataGridViewRow? row) => row?.Tag switch
    {
        ChatSnapshot chat => chat,
        SessionRunRecord record => record.Chat,
        _ => null
    };

    private static string FormatRunTime(DateTimeOffset? time) =>
        time?.ToLocalTime().ToString("MMM d HH:mm:ss") ?? "Not observed";

    private static string RunOutcomeText(SessionRunRecord record) => record.IsStale ? "Stale"
        : record.Outcome == SessionRunOutcome.InProgress ? StatusText(record.Chat)
        : record.Outcome.ToString();

    private static string RunDetails(SessionRunRecord record) =>
        $"Run #{record.Key} · {RunOutcomeText(record)} · {(record.FromSavedMetadata ? "Last saved turn" : "Observed by Agent Session Monitor")}\r\n" +
        $"Started: {record.StartedAt?.ToLocalTime().ToString("F") ?? "not observed"} · " +
        $"Ended: {record.EndedAt?.ToLocalTime().ToString("F") ?? "not observed — no explicit outcome"}\r\n" +
        $"First observed: {record.FirstObservedAt.ToLocalTime():F} · Last seen: {record.LastSeenAt.ToLocalTime():F}" +
        (record.StaleSince is { } since
            ? $"\r\nSTALE since {since.ToLocalTime():F}; hidden at {(since + SessionRunHistory.StaleRetention).ToLocalTime():F}. No completion inferred." : "") +
        "\r\nOpen selects this session, not an individual historical turn.";

    private static bool Matches(ChatSnapshot chat, string query) =>
        new[] { chat.Id, chat.Title, chat.Activity, chat.Model, StatusText(chat), chat.Source, chat.Workspace }
            .Any(value => value?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true);

    private void UpdateDetails()
    {
        if (_rebuildingRows)
            return;
        if (RowChat(_grid.CurrentRow) is not { } chat)
        {
            _openApp.Text = "&Open Scout";
            _details.ForeColor = Muted;
            _details.Text = _showingHistory
                ? "Select a run for start/end evidence and its session ID."
                : "Select a chat to see its ID, activity evidence and data warnings.";
            return;
        }
        _openApp.Text = chat.Source switch
        {
            "Scout" when chat.ScoutSessionId is not null => "&Switch chat",
            "Scout" => "&Open Scout",
            "GitHub Copilot" => "&Open Copilot",
            "Copilot CLI" => "&Show files",
            _ => "&Open Code"
        };
        _toolTip.SetToolTip(_openApp, SessionNavigation.Describe(chat).Description);
        _details.ForeColor = string.IsNullOrWhiteSpace(chat.DataWarning) ? Foreground : Amber;
        var started = chat.TurnStarted?.ToLocalTime().ToString("g") ?? "not observed";
        var warning = string.IsNullOrWhiteSpace(chat.DataWarning) ? "No data warnings reported." : $"WARNING: {chat.DataWarning}";
        var identity = chat.Source == "Scout"
            ? $"Scout chat ID: {chat.ScoutSessionId ?? "not mapped"} · Runtime ID: {chat.Id}"
            : $"{chat.Source} chat ID: {chat.SourceSessionId} · Workspace: {chat.Workspace}";
        var processKind = chat.Source.StartsWith("VS Code", StringComparison.Ordinal)
            ? "App process (window ownership unverified)" : "Owner process";
        var text = $"Title: {chat.Title} · {chat.TitleSource}\r\n" +
                   $"{identity}\r\n" +
                   $"{processKind}: {(chat.OwnerRunning ? "detected" : "not detected")} · Turn began: {started}\r\n" +
                   $"{chat.Activity} · {warning}" +
                   (chat.EvidenceNote is null ? "" : $"\r\n{chat.EvidenceNote}");
        if (_grid.CurrentRow?.Tag is SessionRunRecord record)
            text = RunDetails(record) + "\r\n" + text;
        if (_details.Text == text)
            return;
        _details.Text = text;
        _details.SelectionStart = 0;
        _details.SelectionLength = 0;
    }

    private static string FormatUpdated(DateTimeOffset? timestamp)
    {
        if (timestamp is null)
            return "Not observed";
        var local = timestamp.Value.ToLocalTime();
        return local.Date == DateTime.Now.Date ? local.ToString("HH:mm:ss") : local.ToString("MMM d HH:mm");
    }

    private static string StatusText(ChatStatus status) => status switch
    {
        ChatStatus.UsingTools => "Using tools",
        ChatStatus.WaitingForApproval => "Approval",
        ChatStatus.WaitingForInput => "Waiting for input",
        _ => status.ToString()
    };

    private static string StatusText(ChatSnapshot chat) =>
        chat.PendingBackgroundCommands > 0 && chat.Status is ChatStatus.UsingTools or ChatStatus.Quiet
            ? "Background work" : StatusText(chat.Status);

    private void RestoreFromTray()
    {
        if (_closing)
            return;
        if (_miniMode)
            ShowMiniWindow();
        else
            ShowDashboard(_showingHistory);
    }

    private void SaveAttention() => _attentionStore?.Save(_attention, _soundsEnabled);

    private void SetSoundsEnabled(bool enabled)
    {
        _soundsEnabled = enabled;
        _sounds?.SetEnabled(enabled);
        _soundMenu.Checked = enabled;
        SaveAttention();
        UpdateAttention();
    }

    private void UpdateAttention()
    {
        var count = _attention.UnreadCount;
        _attentionButton.Text = $"Attention ({count})";
        _attentionMenu.Text = $"Attention ({count})";
        var capacityWarning = _attention.CapacityExceeded
            ? "Attention tracking reached its 512-session limit. Some additional sessions cannot produce alerts until capacity becomes available."
            : null;
        var warning = string.Join(" ", new[] { _attentionStore?.Warning, _historyStore?.Warning, _soundWarning, capacityWarning }
            .Where(text => !string.IsNullOrWhiteSpace(text)));
        var latest = _attention.Records.FirstOrDefault(alert => !alert.Seen);
        _subtitle.Text = latest is null
            ? _showingHistory ? "Run times and outcomes across restarts. Counts below show current chats." : DashboardSubtitle
            : $"NEW: {latest.Chat.Title} — {AttentionForm.Reason(latest.Kind)} · {latest.OccurredAt.ToLocalTime():HH:mm:ss}";
        _subtitle.AutoEllipsis = true;
        _toolTip.SetToolTip(_subtitle, latest is null ? _subtitle.Text :
            $"{latest.Chat.Source}: {latest.Chat.Title}\r\n{AttentionForm.Reason(latest.Kind)} at {latest.OccurredAt.ToLocalTime():F}\r\nOpen Attention to review or mark seen.");
        _toolTip.SetToolTip(_attentionButton, latest is null ? "No unread attention events." :
            $"{latest.Chat.Title} — {AttentionForm.Reason(latest.Kind)} at {latest.OccurredAt.ToLocalTime():T}");
        _attentionButton.AccessibleDescription = latest is null ? "No unread attention events." :
            $"{count} unread events. {latest.Chat.Source}: {latest.Chat.Title}. {AttentionForm.Reason(latest.Kind)}.";
        _miniWindow.SetAttention(_attention.Records, warning.Length == 0 ? null : warning);
        _attentionWindow.UpdateAlerts(_attention.Records, _soundsEnabled,
            warning.Length > 0 ? warning : _silent ? "Sound playback is disabled for this diagnostic launch. Alerts are still listed." : null);
        if (_tray is not null)
            _tray.Text = $"{Program.AppName}: {count} unread attention event(s)";
    }

    private void ShowAttention()
    {
        if (_closing)
            return;
        _miniWindow.Hide();
        _attentionWindow.TopMost = _miniMode || TopMost;
        UpdateAttention();
        _attentionWindow.Show();
        _attentionWindow.Activate();
    }

    internal bool ActivateExistingInstance()
    {
        if (_closing || Disposing || IsDisposed)
            return false;
        RestoreFromTray();
        var window = _miniMode ? _miniWindow.Handle : Handle;
        NativeMethods.SetForegroundWindow(window);
        return true;
    }

    private void ShowMiniWindow()
    {
        if (_closing)
            return;
        _miniMode = true;
        _attentionWindow.Hide();
        Hide();
        if (_miniWindow.WindowState == FormWindowState.Minimized)
            _miniWindow.WindowState = FormWindowState.Normal;
        _miniWindow.Show();
        _miniWindow.Activate();
    }

    private void ShowDashboard(bool history = false)
    {
        if (_closing)
            return;
        _miniMode = false;
        _attentionWindow.Hide();
        _miniWindow.Hide();
        SetHistoryView(history);
        Show();
        WindowState = _restoreState;
        Activate();
        NativeMethods.SetForegroundWindow(Handle);
    }

    private async Task OpenSessionAsync(ChatSnapshot? chat, Form owner)
    {
        if (_switchingSession || _closing)
            return;
        _switchingSession = true;
        try
        {
            if (chat?.Source == "Scout" && chat.ScoutSessionId is not null)
                await SessionSwitcher.SwitchScoutAsync(chat);
            else
            {
                OpenApplication(chat);
            }
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException
            or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or JsonException
            or System.Runtime.InteropServices.COMException)
        {
            if (_closing || owner.IsDisposed)
                return;
            MessageBox.Show(owner, exception.Message, "Could not switch session", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { _switchingSession = false; }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_closing || _tray is null)
            return;
        if (WindowState == FormWindowState.Minimized)
            Hide();
        else
            _restoreState = WindowState;
    }

    private void OpenApplication(ChatSnapshot? chat)
    {
        var source = chat?.Source ?? "Scout";
        var isCode = source.StartsWith("VS Code", StringComparison.Ordinal);
        var isCopilot = source == "GitHub Copilot";
        var insiders = source == "VS Code Insiders";
        var appName = source;
        var names = isCopilot ? new[] { "github" } : isCode ? new[] { insiders ? "Code - Insiders" : "Code" }
            : new[] { "Microsoft Scout", "Scout", "ms-scout", "MicrosoftScout" };
        try
        {
            if (source == "Copilot CLI")
            {
                var directory = chat?.LocalSessionDirectory;
                if (directory is null || !Directory.Exists(directory))
                    throw new DirectoryNotFoundException("The selected Copilot CLI session folder is no longer available.");
                var openFolder = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
                openFolder.ArgumentList.Add(directory);
                using var opened = Process.Start(openFolder);
                if (opened is null)
                    throw new InvalidOperationException("Windows did not confirm opening the Copilot CLI session folder.");
                return;
            }
            foreach (var name in names)
            {
                var processes = Process.GetProcessesByName(name);
                try
                {
                    foreach (var process in processes)
                    {
                        if (process.HasExited)
                            continue;
                        var window = process.MainWindowHandle;
                        if (window == IntPtr.Zero)
                            continue;
                        NativeMethods.ShowWindow(window, NativeMethods.IsIconic(window) ? 9 : 5);
                        if (!NativeMethods.SetForegroundWindow(window))
                            throw new InvalidOperationException($"{appName} is open, but Windows did not allow it to be brought forward. Select it from the taskbar.");
                        return;
                    }
                }
                finally { foreach (var process in processes) process.Dispose(); }
            }

            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var candidates = isCopilot ? new[]
            {
                Path.Combine(local, "Programs", "GitHub Copilot", "github.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GitHub Copilot", "github.exe")
            } : isCode ? new[]
            {
                Path.Combine(local, "Programs", insiders ? "Microsoft VS Code Insiders" : "Microsoft VS Code", insiders ? "Code - Insiders.exe" : "Code.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), insiders ? "Microsoft VS Code Insiders" : "Microsoft VS Code", insiders ? "Code - Insiders.exe" : "Code.exe")
            } : new[]
            {
                Path.Combine(local, "Programs", "Microsoft Scout", "Microsoft Scout.exe"),
                Path.Combine(local, "Programs", "Microsoft Scout", "Scout.exe"),
                Path.Combine(local, "Programs", "microsoft-scout", "Microsoft Scout.exe"),
                Path.Combine(local, "Programs", "Scout", "Scout.exe"),
                Path.Combine(local, "Microsoft", "Scout", "Microsoft Scout.exe"),
                Path.Combine(local, "Microsoft Scout", "Microsoft Scout.exe")
            };
            var executable = candidates.FirstOrDefault(File.Exists);
            if (executable is null)
                throw new FileNotFoundException($"No running {appName} window or recognized installation was found. Open it from the Start menu, then try again.");
            using var launched = Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true });
            if (launched is null)
                throw new InvalidOperationException($"Windows did not confirm launching {appName}. Open it from the Start menu.");
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Could not open {appName}: {exception.Message}", exception);
        }
    }

    private void FinishSmokeTest(string? error)
    {
        if (_smokeFinishing || _closing || _smokeOutputDirectory is null)
            return;
        _smokeFinishing = true;
        _smokeTimer.Stop();
        ExitCode = error is null ? 0 : 1;
        try
        {
            Directory.CreateDirectory(_smokeOutputDirectory);
            if (error is null)
            {
                _refresh.Enabled = true;
                var capture = _miniMode ? (Form)_miniWindow : this;
                capture.PerformLayout();
                capture.Refresh();
                using var bitmap = new Bitmap(capture.Width, capture.Height);
                capture.DrawToBitmap(bitmap, new Rectangle(Point.Empty, capture.Size));
                bitmap.Save(Path.Combine(_smokeOutputDirectory, "agent-session-monitor.png"), ImageFormat.Png);
            }
            var stateCounts = Enum.GetValues<ChatStatus>().ToDictionary(status => status.ToString(),
                status => _snapshot?.Sessions.Count(chat => chat.Status == status) ?? 0);
            var summary = new
            {
                success = error is null,
                miniMode = _miniMode,
                miniSize = new
                {
                    width = _miniWindow.Width, height = _miniWindow.Height,
                    clientWidth = _miniWindow.ClientSize.Width, clientHeight = _miniWindow.ClientSize.Height,
                    dpi = _miniWindow.DeviceDpi, topMost = _miniWindow.TopMost
                },
                visibleRowCount = _grid.RowCount,
                visibleRows = _grid.Rows.Cast<DataGridViewRow>()
                    .Select(row => (ChatSnapshot)row.Tag!)
                    .Select(chat => new
                    {
                        chat.Id,
                        chat.Title,
                        chat.TitleSource,
                        chat.ScoutSessionId,
                        chat.Source,
                        chat.SourceSessionId,
                        chat.Workspace,
                        chat.EvidenceNote,
                        chat.Status,
                        chat.PendingBackgroundCommands,
                        chat.IsActive,
                        chat.NeedsAttention,
                        chat.OwnerRunning,
                        hasDataWarning = !string.IsNullOrWhiteSpace(chat.DataWarning)
                    }).ToArray(),
                totalRowCount = _snapshot?.Sessions.Count ?? 0,
                stateCounts,
                sourceError = error ?? _snapshot?.Error,
                titleWarning = _snapshot?.TitleWarning,
                vsCodeWarning = _snapshot?.VsCodeWarning,
                copilotWarning = _snapshot?.CopilotWarning,
                rootPath = _snapshot?.RootPath,
                observedAt = _snapshot?.ObservedAt,
                isScoutRunning = _snapshot?.IsScoutRunning ?? false,
                includesVsCode = _snapshot?.IncludesVsCode ?? false,
                isVsCodeRunning = _snapshot?.IsVsCodeRunning ?? false,
                includesCopilot = _snapshot?.IncludesCopilot ?? false,
                hasLiveCopilotOwner = _snapshot?.HasLiveCopilotOwner ?? false,
                activeOnly = _activeOnly.Checked,
                alwaysOnTop = TopMost,
                countLayout = new[] { _runningValue, _waitingValue, _idleValue }
                    .Select(label => new
                    {
                        label.AccessibleName,
                        bounds = new { label.Left, label.Top, label.Width, label.Height },
                        parentHeight = label.Parent?.Height,
                        fontHeight = label.Font.Height,
                        preferredHeight = label.PreferredHeight
                    }).ToArray(),
                size = new { width = Width, height = Height, clientWidth = ClientSize.Width, clientHeight = ClientSize.Height, dpi = DeviceDpi }
            };
            File.WriteAllText(Path.Combine(_smokeOutputDirectory, "agent-session-monitor.json"),
                JsonSerializer.Serialize(summary, Program.JsonOptions));
            if (error is not null)
                Console.Error.WriteLine(error);
        }
        catch (Exception exception)
        {
            ExitCode = 1;
            Console.Error.WriteLine($"Smoke test output failed: {exception}");
        }
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel)
            return;
        _closing = true;
        _historyStore?.Save(_history, closing: true);
        SaveAttention();
        _attentionWindow.AllowClose = true;
        _attentionWindow.Close();
        _miniWindow.AllowClose = true;
        _miniWindow.Close();
        _pollTimer.Stop();
        _completionTimer.Stop();
        _smokeTimer.Stop();
        _lifetime.Cancel();
        _tray.Visible = false;
    }

    protected override void Dispose(bool disposing)
    {
        var releaseResources = disposing && !_resourcesDisposed;
        if (releaseResources)
        {
            _resourcesDisposed = true;
            _closing = true;
            _sounds?.Dispose();
            _attentionWindow.Dispose();
            _miniWindow.Dispose();
            _closing = true;
            _lifetime.Cancel();
            _pollTimer.Dispose();
            _completionTimer.Dispose();
            _smokeTimer.Dispose();
            _tray?.Dispose();
            _trayMenu?.Dispose();
            _toolTip.Dispose();
            if (!_monitorDisposed)
            {
                _monitorDisposed = true;
                if (_pollWorker is { IsCompleted: false } worker)
                {
                    // Disk I/O cannot be cancelled mid-read. Release its owner after it finishes,
                    // without leaving a continuation that touches the disposed window.
                    _ = worker.ContinueWith(completed =>
                    {
                        _ = completed.Exception;
                        _monitor.Dispose();
                    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
                else
                {
                    _ = _pollWorker?.Exception;
                    _monitor.Dispose();
                }
            }
            _lifetime.Dispose();
        }
        base.Dispose(disposing);
        if (releaseResources)
        {
            _appIcon?.Dispose();
            foreach (var font in _ownedFonts)
                font.Dispose();
            _ownedFonts.Clear();
        }
    }

    private static Icon CreateAppIcon()
    {
        using var stream = typeof(MonitorForm).Assembly.GetManifestResourceStream("AgentSessionMonitor.AppIcon")
            ?? throw new InvalidOperationException($"The {Program.AppName} icon resource is missing.");
        using var icon = new Icon(stream);
        return (Icon)icon.Clone();
    }

    private sealed class MetadataGrid : DataGridView
    {
        public MetadataGrid() => DoubleBuffered = true;
    }

    private sealed class RefreshStatusLabel : Label
    {
        public RefreshStatusLabel() => DoubleBuffered = true;
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetForegroundWindow(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool IsIconic(IntPtr window);

    }
}
