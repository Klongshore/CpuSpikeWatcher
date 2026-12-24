using CpuSpikeWatcher.Core.Settings;

namespace CpuSpikeWatcher.App.Ui;

internal sealed class SettingsForm : Form
{
    private readonly NumericUpDown _threshold = Number(1, 100, 0);
    private readonly NumericUpDown _seconds = Number(1, 3600, 0);
    private readonly NumericUpDown _grace = Number(0, 60, 0);
    private readonly NumericUpDown _perfSeconds = Number(1, 3600, 0);
    private readonly NumericUpDown _keepDays = Number(1, 3650, 0);
    private readonly NumericUpDown _traceSeconds = Number(3, 60, 0);
    private readonly CheckBox _trace = new() { Text = "Trace drivers when System interrupts is busy (needs administrator)", AutoSize = true };
    private readonly CheckBox _notify = new() { Text = "Show a notification for each spike", AutoSize = true };
    private readonly CheckBox _thermal = new() { Text = "Read temperatures and fan speeds", AutoSize = true };
    private readonly NumericUpDown _hotC = Number(40, 120, 0);
    private readonly NumericUpDown _riseC = Number(3, 60, 0);
    private readonly NumericUpDown _fanRise = Number(100, 10_000, 0);
    private readonly CheckBox _notifyThermal = new() { Text = "Notify for fan and heat events with no busy program (at most every 10 minutes)", AutoSize = true };
    private readonly CheckBox _startup = new() { AutoSize = true };
    private readonly TextBox _ignored = new() { Multiline = true, Height = 80, Width = 360, ScrollBars = ScrollBars.Vertical };

    public SettingsForm(WatcherSettings settings, bool isAdministrator, bool startsWithWindows)
    {
        Text = "CPU Spike Watcher settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        _threshold.Value = (decimal)settings.ThresholdPercent;
        _seconds.Value = (decimal)settings.MinimumSeconds;
        _grace.Value = (decimal)settings.GraceSeconds;
        _perfSeconds.Value = settings.PerformanceLogSeconds;
        _keepDays.Value = settings.KeepLogsDays;
        _traceSeconds.Value = settings.InterruptTraceSeconds;
        _trace.Checked = settings.TraceInterrupts;
        _notify.Checked = settings.Notify;
        _thermal.Checked = settings.ThermalEnabled;
        _hotC.Value = (decimal)settings.HighTemperatureC;
        _riseC.Value = (decimal)settings.TemperatureRiseC;
        _fanRise.Value = (decimal)settings.FanRiseRpm;
        _fanRise.Increment = 100;
        _notifyThermal.Checked = settings.NotifyThermal;
        _startup.Checked = startsWithWindows;
        _startup.Text = isAdministrator
            ? "Start when I sign in to Windows, as administrator, without asking (Task Scheduler)"
            : "Start when I sign in to Windows (without administrator; drivers can't be named)";
        _ignored.Text = string.Join(Environment.NewLine, settings.IgnoredProcesses);

        var table = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        Row(table, "Log a program using more than (% of the whole PC)", _threshold);
        Row(table, "for more than (seconds)", _seconds);
        Row(table, "A dip below the line this short doesn't end it (seconds)", _grace);
        Row(table, "Write a performance log row every (seconds)", _perfSeconds);
        Row(table, "Keep logs for (days)", _keepDays);
        Row(table, "Trace drivers for (seconds)", _traceSeconds);
        Wide(table, _trace);
        Wide(table, _thermal);
        Row(table, "Log running hot at or above (°C)", _hotC);
        Row(table, "Log warming up by at least (°C within a minute)", _riseC);
        Row(table, "Log fans speeding up by at least (RPM)", _fanRise);
        Wide(table, _notifyThermal);
        Wide(table, _notify);
        Wide(table, _startup);
        if (!isAdministrator)
        {
            Wide(table, new Label
            {
                AutoSize = true,
                MaximumSize = new Size(460, 0),
                ForeColor = SystemColors.GrayText,
                Text = "To start as administrator without a prompt each time, use Restart as administrator first, then tick this box.",
            });
        }

        Wide(table, new Label { Text = "Never log these programs (one name per line, e.g. a game):", AutoSize = true, Margin = new Padding(3, 10, 3, 3) });
        Wide(table, _ignored);

        var ok = new Button { Text = "Save", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        Wide(table, buttons);
        AcceptButton = ok;
        CancelButton = cancel;
        Controls.Add(table);

        ok.Click += (_, _) =>
        {
            Result = settings with
            {
                ThresholdPercent = (double)_threshold.Value,
                MinimumSeconds = (double)_seconds.Value,
                GraceSeconds = (double)_grace.Value,
                PerformanceLogSeconds = (int)_perfSeconds.Value,
                KeepLogsDays = (int)_keepDays.Value,
                InterruptTraceSeconds = (int)_traceSeconds.Value,
                TraceInterrupts = _trace.Checked,
                Notify = _notify.Checked,
                ThermalEnabled = _thermal.Checked,
                HighTemperatureC = (double)_hotC.Value,
                TemperatureRiseC = (double)_riseC.Value,
                FanRiseRpm = (double)_fanRise.Value,
                NotifyThermal = _notifyThermal.Checked,
                StartWithWindows = _startup.Checked,
                IgnoredProcesses = _ignored.Lines.Select(l => l.Trim()).Where(l => l.Length > 0).ToList(),
            };
        };
    }

    public WatcherSettings? Result { get; private set; }

    private static NumericUpDown Number(int min, int max, int decimals) =>
        new() { Minimum = min, Maximum = max, DecimalPlaces = decimals, Width = 80 };

    private static void Row(TableLayoutPanel table, string label, Control control)
    {
        table.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 7, 12, 3) });
        table.Controls.Add(control);
    }

    private static void Wide(TableLayoutPanel table, Control control)
    {
        table.Controls.Add(control);
        table.SetColumnSpan(control, 2);
    }
}
