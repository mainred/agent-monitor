using System.Collections;
using System.ComponentModel;
using AgentSessionMonitor.Core;

namespace AgentSessionMonitor;

/// <summary>A passive mini view. The application owns polling, navigation and the supplied icon.</summary>
public sealed class MiniMonitorForm : Form
{
    private static readonly Color Background = Color.FromArgb(13, 23, 38);
    private static readonly Color Surface = Color.FromArgb(21, 36, 54);
    private static readonly Color SurfaceAlternate = Color.FromArgb(25, 42, 61);
    private static readonly Color Foreground = Color.FromArgb(229, 239, 248);
    private static readonly Color Muted = Color.FromArgb(158, 179, 200);
    private static readonly Color Teal = Color.FromArgb(77, 222, 193);
    private static readonly Color Amber = Color.FromArgb(255, 201, 112);
    private static readonly Color Red = Color.FromArgb(255, 151, 151);
    private readonly MiniSessionTracker _tracker = new();
    private readonly Dictionary<string, DataGridViewRow> _rows = new(StringComparer.Ordinal);
    private readonly ToolTip _toolTip = new() { AutoPopDelay = 20000, InitialDelay = 400 };
    private readonly Font _bodyFont = new("Segoe UI", 9f);
    private readonly Font _headingFont = new("Segoe UI", 12f, FontStyle.Bold);
    private readonly TableLayoutPanel _layout;
    private readonly MiniSessionGrid _grid;
    private readonly Label _summary;
    private readonly Button _attentionButton;
    private readonly Label _attentionNotice;
    private string? _localWarning;
    private readonly Label _lastObserved;
    private readonly Label _empty;
    private readonly TextBox _warnings;
    private readonly Button _open;
    private readonly Button _dismiss;
    private Func<ChatSnapshot, (string Label, string Description)> _describe =
        chat => ("Open session", $"Open {chat.Title} in {chat.Source}. Only opens when requested.");
    private MonitorSnapshot? _snapshot;
    private string? _sourceError;
    private bool _updatingRows;
    private bool _resourcesDisposed;

    public event Action<ChatSnapshot>? OpenSessionRequested;
    public event Action? DashboardRequested;
    public event Action? HistoryRequested;
    public event Action? AttentionRequested;
    public event Action? HideRequested;

    /// <summary>Set before Close when the application intends to dispose instead of hide.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool AllowClose { get; set; }

    public MiniMonitorForm(Icon icon)
    {
        ArgumentNullException.ThrowIfNull(icon);
        SuspendLayout();
        Text = "Agent Session Monitor — Mini";
        AccessibleName = "Agent Session Monitor mini window";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = _bodyFont;
        BackColor = Background;
        ForeColor = Foreground;
        Icon = icon;
        FormBorderStyle = FormBorderStyle.SizableToolWindow;
        ClientSize = new Size(420, 360);
        MinimumSize = new Size(350, 220);
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = false;

        _layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7,
            Padding = new Padding(10), BackColor = Background
        };
        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var height in new[] { 27f, 22f, 0f, 0f })
            _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
        Controls.Add(_layout);

        var heading = MakeLabel("Agent sessions", Foreground);
        heading.Font = _headingFont;
        heading.AccessibleName = "Mini monitor heading";
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 118));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        var history = MakeButton("Session history", "Session history");
        history.Margin = Padding.Empty;
        history.Click += (_, _) => HistoryRequested?.Invoke();
        header.Controls.Add(heading, 0, 0);
        header.Controls.Add(history, 1, 0);
        _attentionButton = MakeButton("Attention (0)", "Attention");
        _attentionButton.Margin = Padding.Empty;
        _attentionButton.Click += (_, _) => AttentionRequested?.Invoke();
        header.Controls.Add(_attentionButton, 2, 0);
        _layout.Controls.Add(header, 0, 0);
        _summary = MakeLabel("No active · No completed", Muted);
        _summary.AccessibleName = "Mini session counts";
        _toolTip.SetToolTip(heading, StatusPalette.Legend);
        _layout.Controls.Add(_summary, 0, 1);
        _attentionNotice = MakeLabel("", Amber);
        _attentionNotice.AccessibleName = "Latest unread attention";
        _attentionNotice.BackColor = Color.FromArgb(53, 43, 39);
        _attentionNotice.Cursor = Cursors.Hand;
        _attentionNotice.Visible = false;
        _attentionNotice.Click += (_, _) => AttentionRequested?.Invoke();
        _layout.Controls.Add(_attentionNotice, 0, 2);
        _warnings = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
            BackColor = Color.FromArgb(61, 35, 47), ForeColor = Amber,
            BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.Vertical,
            Margin = new Padding(0, 0, 0, 4), Visible = false,
            AccessibleName = "Mini source warnings",
            AccessibleDescription = "Source errors and warnings. Missing sessions are stale, shown last for one hour, and never marked completed without evidence."
        };
        _layout.Controls.Add(_warnings, 0, 3);

        var gridHost = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Margin = Padding.Empty };
        _grid = new MiniSessionGrid
        {
            Dock = DockStyle.Fill, BackgroundColor = Surface, BorderStyle = BorderStyle.None,
            ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false, AllowUserToOrderColumns = false,
            MultiSelect = false, RowHeadersVisible = false, AutoGenerateColumns = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            EnableHeadersVisualStyles = false, ColumnHeadersHeight = 28,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
            GridColor = Color.FromArgb(42, 61, 80),
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            AccessibleName = "Mini agent sessions",
            AccessibleDescription = "Active, attention and recent successful sessions. Enter, Space or double-click opens the selected session.",
            RowTemplate = { Height = 34 },
            TabIndex = 0
        };
        _grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = SurfaceAlternate, ForeColor = Muted,
            SelectionBackColor = SurfaceAlternate, SelectionForeColor = Foreground,
            Padding = new Padding(5, 0, 5, 0)
        };
        _grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Surface, ForeColor = Foreground,
            SelectionBackColor = Color.FromArgb(32, 78, 91), SelectionForeColor = Color.White,
            Padding = new Padding(5, 0, 5, 0), WrapMode = DataGridViewTriState.False
        };
        AddColumn("Source", 60, 22);
        AddColumn("Session", 80, 43);
        AddColumn("Status", 90, 35);
        _grid.SelectionChanged += (_, _) => { if (!_updatingRows) UpdateAction(); };
        _grid.OpenSelectionRequested += OpenSelected;
        _grid.CellDoubleClick += (_, args) => { if (args.RowIndex >= 0) OpenSelected(); };
        gridHost.Controls.Add(_grid);
        _empty = MakeLabel("Waiting for the first snapshot…\r\nNo active sessions. No recent completed sessions.", Muted);
        _empty.Dock = DockStyle.None;
        _empty.TextAlign = ContentAlignment.MiddleCenter;
        _empty.BackColor = Surface;
        _empty.AccessibleName = "Mini session empty state";
        gridHost.Controls.Add(_empty);
        _empty.BringToFront();
        gridHost.Resize += (_, _) => PositionEmpty(gridHost);
        _layout.Controls.Add(gridHost, 0, 4);

        _lastObserved = MakeLabel("Waiting for metadata", Muted);
        _lastObserved.AccessibleName = "Mini last snapshot";
        _layout.Controls.Add(_lastObserved, 0, 5);

        var actions = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1,
            Margin = Padding.Empty, BackColor = Background
        };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var width in new[] { 68f, 83f, 48f })
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
        _open = MakeButton("Open session", "Open session");
        _open.Enabled = false;
        _open.Click += (_, _) => OpenSelected();
        _dismiss = MakeButton("Dismiss", "Dismiss completed");
        _dismiss.Enabled = false;
        _dismiss.Click += (_, _) =>
        {
            if (SelectedRow() is { Kind: MiniSessionKind.Completed } selected && _tracker.Dismiss(selected.Chat.Id))
                RenderRows();
        };
        _toolTip.SetToolTip(_dismiss, "Dismiss this completed turn. It can appear again after a new active turn finishes.");
        var dashboard = MakeButton("Dashboard", "Dashboard");
        dashboard.Click += (_, _) => DashboardRequested?.Invoke();
        var hide = MakeButton("Hide", "Hide mini window");
        hide.Click += (_, _) => HideMini();
        actions.Controls.Add(_open, 0, 0);
        actions.Controls.Add(_dismiss, 1, 0);
        actions.Controls.Add(dashboard, 2, 0);
        actions.Controls.Add(hide, 3, 0);
        _layout.Controls.Add(actions, 0, 6);
        ResumeLayout(true);
        PositionEmpty(gridHost);
    }

    /// <summary>Call on the UI thread. Updating metadata never shows, activates or opens a window.</summary>
    public void UpdateSnapshot(MonitorSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (IsDisposed || (_snapshot is not null && snapshot.ObservedAt < _snapshot.ObservedAt))
            return;
        _snapshot = snapshot;
        _sourceError = null;
        _tracker.Update(snapshot);
        UpdateWarnings();
        RenderRows();
    }

    /// <summary>Retains last-known rows as stale for one hour from the first failed observation.</summary>
    public void ShowSourceError(string message, DateTimeOffset? observedAt = null)
    {
        if (IsDisposed)
            return;
        _sourceError = string.IsNullOrWhiteSpace(message) ? "Source metadata is unavailable." : message;
        var now = observedAt ?? DateTimeOffset.UtcNow;
        _tracker.MarkSourceUnavailable(now < _snapshot?.ObservedAt ? _snapshot.ObservedAt : now);
        UpdateWarnings();
        RenderRows();
    }

    public void SetOpenAction(Func<ChatSnapshot, (string Label, string Description)> describe)
    {
        ArgumentNullException.ThrowIfNull(describe);
        _describe = describe;
        UpdateAction();
    }

    public void SetAttention(IReadOnlyList<AttentionEvent> alerts, string? localWarning)
    {
        if (IsDisposed)
            return;
        var unread = alerts.Where(alert => !alert.Seen).ToArray();
        SetText(_attentionButton, $"Attention ({unread.Length})");
        var latest = unread.FirstOrDefault();
        var text = latest is null ? "" : $"NEW: {latest.Chat.Title} — {AttentionForm.Reason(latest.Kind)}";
        SetText(_attentionNotice, text);
        _attentionNotice.AccessibleDescription = text;
        _attentionButton.AccessibleDescription = $"{unread.Length} unread attention event(s). {text}";
        _attentionNotice.Visible = latest is not null;
        _layout.RowStyles[2].Height = latest is null ? 0 : LogicalToDeviceUnits(36);
        _toolTip.SetToolTip(_attentionNotice, latest is null ? "" :
            $"{latest.Chat.Source}: {latest.Chat.Title}\n{AttentionForm.Reason(latest.Kind)} at {latest.OccurredAt.ToLocalTime():F}\nClick to review all alerts.");
        _toolTip.SetToolTip(_attentionButton, latest is null ? "No unread attention events." : text);
        _localWarning = localWarning;
        UpdateWarnings();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!AllowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HideMini();
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_resourcesDisposed)
        {
            _resourcesDisposed = true;
            _toolTip.Dispose();
            // The supplied icon belongs to the parent, not this view.
            Icon = null;
            base.Dispose(true);
            _headingFont.Dispose();
            _bodyFont.Dispose();
            return;
        }
        base.Dispose(disposing);
    }

    private void HideMini()
    {
        Hide();
        HideRequested?.Invoke();
    }

    private void OpenSelected()
    {
        if (SelectedRow() is { } selected)
            OpenSessionRequested?.Invoke(selected.Chat);
    }

    private MiniSessionRow? SelectedRow() => _grid.CurrentRow?.Tag as MiniSessionRow;

    private void UpdateAction()
    {
        // Disposing a populated grid can raise SelectionChanged after the tooltip is disposed.
        if (_resourcesDisposed || Disposing || IsDisposed)
            return;
        var selected = SelectedRow();
        _open.Enabled = selected is not null;
        _dismiss.Enabled = selected?.Kind == MiniSessionKind.Completed;
        var action = selected is null ? ("Open session", "Select a session to open.") : _describe(selected.Chat);
        if (_open.Text != action.Item1)
            _open.Text = action.Item1;
        _open.AccessibleDescription = action.Item2;
        _toolTip.SetToolTip(_open, action.Item2);
        _grid.AccessibleDescription = selected is null
            ? "No session selected. Active, attention and recent successful sessions."
            : DescribeRow(selected) + "\r\nEnter, Space or double-click opens this session.";
    }

    private void RenderRows()
    {
        var visible = _tracker.VisibleRows;
        var hiddenCount = _tracker.Rows.Count - visible.Count;
        var desired = visible.Select((row, index) => (row.Chat.Id, index))
            .ToDictionary(pair => pair.Id, pair => pair.index, StringComparer.Ordinal);
        var selectedId = SelectedRow()?.Chat.Id;
        var selectedIndex = _grid.CurrentRow?.Index ?? 0;
        var column = _grid.CurrentCell?.ColumnIndex ?? 1;
        var firstIndex = _grid.FirstDisplayedScrollingRowIndex;
        var firstId = firstIndex >= 0 ? (_grid.Rows[firstIndex].Tag as MiniSessionRow)?.Chat.Id : null;
        _updatingRows = true;
        _grid.SuspendLayout();
        try
        {
            foreach (var id in _rows.Keys.Where(id => !desired.ContainsKey(id)).ToArray())
            {
                _grid.Rows.Remove(_rows[id]);
                _rows.Remove(id);
            }
            foreach (var item in visible)
            {
                if (!_rows.TryGetValue(item.Chat.Id, out var row))
                {
                    row = (DataGridViewRow)_grid.RowTemplate.Clone();
                    row.CreateCells(_grid);
                    var index = _grid.Rows.Add(row);
                    // Add can leave the supplied row shared (Index == -1). Indexing unshares it.
                    row = _grid.Rows[index];
                    _rows.Add(item.Chat.Id, row);
                }
                row.Tag = item;
                var stale = item.IsStale || _sourceError is not null;
                var status = item.Kind == MiniSessionKind.Completed ? "Completed" : StatusText(item.Chat);
                SetCell(row.Cells[0], item.Chat.Source);
                SetCell(row.Cells[1], item.Chat.Title);
                SetCell(row.Cells[2], status + (stale ? " · stale"
                    : !string.IsNullOrWhiteSpace(item.Chat.DataWarning) ? " · warning" : ""));
                var appearance = StatusPalette.For(stale ? ChatStatus.Unknown : item.Chat.Status);
                var style = row.DefaultCellStyle;
                if (style.ForeColor != appearance.Foreground)
                    style.ForeColor = appearance.Foreground;
                if (style.SelectionForeColor != appearance.Foreground)
                    style.SelectionForeColor = appearance.Foreground;
                if (style.BackColor != appearance.Background)
                    style.BackColor = appearance.Background;
                if (style.SelectionBackColor != appearance.SelectedBackground)
                    style.SelectionBackColor = appearance.SelectedBackground;
                var detail = DescribeRow(item);
                foreach (DataGridViewCell cell in row.Cells)
                    if (cell.ToolTipText != detail)
                        cell.ToolTipText = detail;
            }
            if (_grid.Rows.Cast<DataGridViewRow>()
                .Select(row => ((MiniSessionRow)row.Tag!).Chat.Id)
                .Where((id, index) => desired[id] != index).Any())
                _grid.Sort(new RowOrder(desired));

            DataGridViewRow? selection = null;
            if (selectedId is not null)
                _rows.TryGetValue(selectedId, out selection);
            if (selection is null && _grid.Rows.Count > 0)
                selection = _grid.Rows[Math.Min(selectedIndex, _grid.Rows.Count - 1)];
            if (selection is not null)
            {
                if (_grid.CurrentCell != selection.Cells[column])
                    _grid.CurrentCell = selection.Cells[column];
                if (!selection.Selected)
                    selection.Selected = true;
            }
            if (firstId is not null && _rows.TryGetValue(firstId, out var firstRow)
                && _grid.FirstDisplayedScrollingRowIndex != firstRow.Index)
                _grid.FirstDisplayedScrollingRowIndex = firstRow.Index;
        }
        finally
        {
            _grid.ResumeLayout();
            _updatingRows = false;
        }

        var active = visible.Count(row => !row.IsStale && row.Kind == MiniSessionKind.Active);
        var attention = visible.Count(row => !row.IsStale && row.Kind == MiniSessionKind.Attention);
        var completed = visible.Count(row => !row.IsStale && row.Kind == MiniSessionKind.Completed);
        var staleCount = visible.Count(row => row.IsStale);
        var summary = $"{(active == 0 ? "No active" : $"{active} active")} · "
            + (attention == 0 ? "" : $"{attention} attention · ")
            + (completed == 0 ? "No completed" : $"{completed} completed")
            + (staleCount == 0 ? "" : $" · {staleCount} stale");
        SetText(_summary, summary);
        _toolTip.SetToolTip(_summary, $"{summary}\r\n{hiddenCount} fresh unknown session(s) hidden. Stale sessions appear last for one hour from first missing observation.\r\n{StatusPalette.Legend}");
        _empty.Visible = visible.Count == 0;
        SetText(_empty, _snapshot is null && _sourceError is null
            ? "Waiting for the first snapshot…\r\nNo active sessions. No recent completed sessions."
            : "No active sessions.\r\nNo recent completed sessions."
                + (hiddenCount > 0 ? "\r\nFresh unknown sessions are hidden." : "")
                + (_warnings.Text.Length > 0 ? "\r\nSource warnings may limit available metadata." : ""));
        UpdateAction();
    }

    private string DescribeRow(MiniSessionRow row)
    {
        var chat = row.Chat;
        var status = row.Kind == MiniSessionKind.Completed ? "Completed" : StatusText(chat);
        return $"{chat.Source}: {chat.Title}\r\n{status} — {chat.Activity}\r\nSession ID: {chat.Id}"
            + $"\r\nLast activity: {FormatTime(chat.LastActivity)}"
            + (row.CompletedAt is { } completed ? $"\r\nCompleted: {FormatTime(completed)}" : "")
            + $"\r\nLast seen: {FormatTime(row.LastSeenAt)}"
            + (row.IsStale || _sourceError is not null ? "\r\nSTALE — last-known metadata; current status is unconfirmed." : "")
            + (row.StaleSince is { } since
                ? $"\r\nStale since: {FormatTime(since)} · Hidden at: {FormatTime(since + MiniSessionTracker.Retention)}" : "")
            + (!string.IsNullOrWhiteSpace(chat.DataWarning) ? $"\r\nWarning: {chat.DataWarning}" : "")
            + (!string.IsNullOrWhiteSpace(chat.EvidenceNote) ? $"\r\n{chat.EvidenceNote}" : "");
    }

    private void UpdateWarnings()
    {
        var warnings = new List<string>();
        if (_sourceError is not null)
            warnings.Add("Source error: " + _sourceError);
        if (!string.IsNullOrWhiteSpace(_localWarning))
            warnings.Add(_localWarning);
        if (_snapshot is { } snapshot)
        {
            AddWarning("Scout", snapshot.Error);
            AddWarning("Titles", snapshot.TitleWarning);
            AddWarning("VS Code", snapshot.VsCodeWarning);
            AddWarning("Copilot", snapshot.CopilotWarning);
        }
        var message = string.Join(Environment.NewLine, warnings);
        SetText(_warnings, message);
        _toolTip.SetToolTip(_warnings, message);
        _warnings.ForeColor = _sourceError is not null || !string.IsNullOrWhiteSpace(_snapshot?.Error) ? Red : Amber;
        _warnings.Visible = warnings.Count > 0;
        _layout.RowStyles[3].Height = warnings.Count > 0 ? LogicalToDeviceUnits(45) : 0;
        var observed = _snapshot is null ? "No snapshot yet"
            : $"Snapshot {_snapshot.ObservedAt.ToLocalTime():HH:mm:ss}";
        SetText(_lastObserved, observed + (warnings.Count > 0 ? " · Source warnings; metadata may be stale" : " · Metadata only"));
        _toolTip.SetToolTip(_lastObserved, _snapshot is null ? observed
            : $"Last snapshot: {FormatTime(_snapshot.ObservedAt)}. Missing records never imply completion.");
        return;

        void AddWarning(string source, string? warning)
        {
            if (!string.IsNullOrWhiteSpace(warning))
                warnings.Add(source + ": " + warning);
        }
    }

    private void PositionEmpty(Control host) =>
        _empty.SetBounds(6, _grid.ColumnHeadersHeight + 2, Math.Max(0, host.ClientSize.Width - 12),
            Math.Max(0, host.ClientSize.Height - _grid.ColumnHeadersHeight - 4));

    private void AddColumn(string name, int minimum, float weight) =>
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = name, HeaderText = name, MinimumWidth = minimum, FillWeight = weight,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });

    private static Label MakeLabel(string text, Color color) => new()
    {
        Dock = DockStyle.Fill, Text = text, ForeColor = color, Margin = Padding.Empty,
        TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false
    };

    private static Button MakeButton(string text, string name)
    {
        var button = new Button
        {
            Text = text, AccessibleName = name, Dock = DockStyle.Fill,
            BackColor = SurfaceAlternate, ForeColor = Foreground, FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 3, 4, 0), UseMnemonic = false, AutoEllipsis = true
        };
        button.FlatAppearance.BorderColor = Color.FromArgb(42, 61, 80);
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(32, 78, 91);
        return button;
    }

    private static void SetCell(DataGridViewCell cell, string text)
    {
        if (!Equals(cell.Value, text))
            cell.Value = text;
    }

    private static void SetText(Control control, string text)
    {
        if (control.Text != text)
            control.Text = text;
    }

    private static string FormatTime(DateTimeOffset? time) =>
        time?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz") ?? "Unknown";

    private static string StatusText(ChatStatus status) => status switch
    {
        ChatStatus.UsingTools => "Using tools",
        ChatStatus.WaitingForApproval => "Waiting for approval",
        ChatStatus.WaitingForInput => "Waiting for input",
        _ => status.ToString()
    };

    private static string StatusText(ChatSnapshot chat) =>
        chat.PendingBackgroundCommands > 0 && chat.Status is ChatStatus.UsingTools or ChatStatus.Quiet
            ? "Background work" : StatusText(chat.Status);

    private sealed class RowOrder(IReadOnlyDictionary<string, int> order) : IComparer
    {
        public int Compare(object? x, object? y) =>
            order[((MiniSessionRow)((DataGridViewRow)x!).Tag!).Chat.Id]
                .CompareTo(order[((MiniSessionRow)((DataGridViewRow)y!).Tag!).Chat.Id]);
    }

    private sealed class MiniSessionGrid : DataGridView
    {
        public event Action? OpenSelectionRequested;

        public MiniSessionGrid() => DoubleBuffered = true;

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData is Keys.Enter or Keys.Space)
            {
                OpenSelectionRequested?.Invoke();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
