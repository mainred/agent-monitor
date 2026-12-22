using System.ComponentModel;
using AgentSessionMonitor.Core;

namespace AgentSessionMonitor;

public sealed class AttentionForm : Form
{
    private readonly DataGridView grid;
    private readonly Label summary;
    private readonly Label soundStatus;
    private readonly Button open;
    private readonly Button seen;
    private readonly Button seenAll;
    private readonly CheckBox sounds;
    private readonly Font bodyFont = new("Segoe UI", 9.5f);
    private bool updating;
    private Func<ChatSnapshot, (string Label, string Description)> describe = SessionNavigation.Describe;

    public event Action<ChatSnapshot>? OpenSessionRequested;
    public event Action<long>? MarkSeenRequested;
    public event Action? MarkAllSeenRequested;
    public event Action<bool>? SoundsEnabledChanged;
    public event Action? ReturnRequested;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool AllowClose { get; set; }

    public AttentionForm(Icon icon)
    {
        Text = "Agent Session Monitor - Attention";
        AccessibleName = "Agent Session Monitor attention";
        Icon = icon;
        Font = bodyFont;
        BackColor = Color.FromArgb(13, 23, 38);
        ForeColor = Color.FromArgb(229, 239, 248);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(760, 390);
        MinimumSize = new Size(560, 300);
        StartPosition = FormStartPosition.CenterScreen;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 5 };
        foreach (var height in new[] { 32f, 38f })
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        Controls.Add(layout);
        summary = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AccessibleName = "Attention summary" };
        layout.Controls.Add(summary);
        var legend = new Label
        {
            Dock = DockStyle.Fill, AutoEllipsis = true,
            Text = "Completed: rising chime | Approval: two high notes | Input: three notes | Failed: falling tones\r\nAlerts stay unread until you mark them seen. Opening a session does not answer or approve anything."
        };
        layout.Controls.Add(legend);
        grid = new AttentionGrid
        {
            Dock = DockStyle.Fill, AccessibleName = "Attention events", ReadOnly = true,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            RowHeadersVisible = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = Color.FromArgb(21, 36, 54),
            BorderStyle = BorderStyle.None, EnableHeadersVisualStyles = false, ColumnHeadersHeight = 30,
            RowTemplate = { Height = 32 }, GridColor = Color.FromArgb(42, 61, 80)
        };
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.FromArgb(25, 42, 61), ForeColor = ForeColor, SelectionBackColor = Color.FromArgb(25, 42, 61)
        };
        foreach (var (name, weight) in new[] { ("Read", 10), ("Session", 32), ("Reason", 18), ("Time", 20), ("Source", 20) })
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = name, HeaderText = name, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.SelectionChanged += (_, _) => UpdateActions();
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) OpenSelected(); };
        layout.Controls.Add(grid);
        soundStatus = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = Color.FromArgb(255, 201, 112), AccessibleName = "Attention sound status" };
        layout.Controls.Add(soundStatus);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        open = Button("Open session", "Open alerted session", (_, _) => OpenSelected());
        seen = Button("Mark seen", "Mark alert seen", (_, _) => { if (Selected is { } alert) MarkSeenRequested?.Invoke(alert.Key); });
        seenAll = Button("Mark all seen", "Mark all alerts seen", (_, _) => MarkAllSeenRequested?.Invoke());
        sounds = new CheckBox { Text = "Sound alerts", AccessibleName = "Sound alerts", AutoSize = true, Checked = true, Margin = new Padding(8, 8, 5, 0) };
        sounds.CheckedChanged += (_, _) => { if (!updating) SoundsEnabledChanged?.Invoke(sounds.Checked); };
        actions.Controls.AddRange([open, seen, seenAll, sounds, Button("Back", "Back from attention", (_, _) => ReturnToMonitor())]);
        layout.Controls.Add(actions);
    }

    public void UpdateAlerts(IReadOnlyList<AttentionEvent> alerts, bool enabled, string? warning)
    {
        if (IsDisposed)
            return;
        var selected = Selected?.Key;
        updating = true;
        try
        {
            var displayed = grid.Rows.Cast<DataGridViewRow>().Select(row => (AttentionEvent)row.Tag!).ToArray();
            if (!displayed.SequenceEqual(alerts))
            {
                grid.Rows.Clear();
                foreach (var alert in alerts)
                {
                    var index = grid.Rows.Add(alert.Seen ? "Seen" : "NEW", alert.Chat.Title,
                        Reason(alert.Kind), alert.OccurredAt.ToLocalTime().ToString("MMM d HH:mm:ss"), alert.Chat.Source);
                    var row = grid.Rows[index];
                    row.Tag = alert;
                    var appearance = StatusPalette.For(Status(alert.Kind));
                    row.DefaultCellStyle.BackColor = appearance.Background;
                    row.DefaultCellStyle.ForeColor = appearance.Foreground;
                    row.DefaultCellStyle.SelectionBackColor = appearance.SelectedBackground;
                    row.DefaultCellStyle.SelectionForeColor = appearance.Foreground;
                    foreach (DataGridViewCell cell in row.Cells)
                        cell.ToolTipText = $"{alert.Chat.Title}\n{Reason(alert.Kind)} at {alert.OccurredAt.ToLocalTime():F}\nSession: {alert.Chat.Id}";
                    if (alert.Key == selected)
                        grid.CurrentCell = row.Cells[1];
                }
            }
            var count = alerts.Count(alert => !alert.Seen);
            summary.Text = $"{count} unread attention event(s) - {alerts.Count} recent alerts";
            seenAll.Enabled = count > 0;
            sounds.Checked = enabled;
            soundStatus.Text = warning ?? (enabled ? "Sounds on. Simultaneous alerts of the same kind share a chime." : "Sounds muted. New alerts are still recorded.");
        }
        finally { updating = false; }
        UpdateActions();
    }

    public static string Reason(AttentionKind kind) => kind switch
    {
        AttentionKind.Completed => "Completed",
        AttentionKind.Approval => "Needs approval",
        AttentionKind.Input => "Needs your input",
        AttentionKind.Failed => "Failed",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static ChatStatus Status(AttentionKind kind) => kind switch
    {
        AttentionKind.Completed => ChatStatus.Idle,
        AttentionKind.Approval => ChatStatus.WaitingForApproval,
        AttentionKind.Input => ChatStatus.WaitingForInput,
        _ => ChatStatus.Error
    };

    private AttentionEvent? Selected => grid.CurrentRow?.Tag as AttentionEvent;

    private void UpdateActions()
    {
        if (updating || Disposing || IsDisposed)
            return;
        open.Enabled = Selected is not null;
        seen.Enabled = Selected is { Seen: false };
        open.Text = Selected is { } alert ? describe(alert.Chat).Label : "Open session";
    }

    private void OpenSelected()
    {
        if (Selected is { } alert)
            OpenSessionRequested?.Invoke(alert.Chat);
    }

    private void ReturnToMonitor()
    {
        Hide();
        ReturnRequested?.Invoke();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!AllowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            ReturnToMonitor();
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            Icon = null;
        base.Dispose(disposing);
        if (disposing)
            bodyFont.Dispose();
    }

    private static Button Button(string text, string name, EventHandler click)
    {
        var button = new Button
        {
            Text = text, AccessibleName = name, AutoSize = true, Height = 30,
            BackColor = Color.FromArgb(25, 42, 61), ForeColor = Color.FromArgb(229, 239, 248), FlatStyle = FlatStyle.Flat
        };
        button.Click += click;
        return button;
    }

    private sealed class AttentionGrid : DataGridView
    {
        public AttentionGrid() => DoubleBuffered = true;
    }
}
