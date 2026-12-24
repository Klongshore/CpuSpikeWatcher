using CpuSpikeWatcher.App.Windows;
using CpuSpikeWatcher.Core.Engine;
using CpuSpikeWatcher.Core.Investigation;
using CpuSpikeWatcher.Core.Reporting;
using CpuSpikeWatcher.Core.Sampling;
using CpuSpikeWatcher.Core.Thermal;

namespace CpuSpikeWatcher.App.Ui;

internal sealed class MainForm : Form
{
    private const int LiveRows = 30;

    private readonly AppServices _services;
    private readonly SpikeWatcher _watcher;
    private readonly NotifyIcon _tray = new() { Text = "CPU Spike Watcher" };
    private readonly ToolStripMenuItem _pauseItem = new("Pause notifications for 1 hour");
    private readonly System.Threading.Timer _sampleTimer;
    private readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 1000 };
    private readonly System.Threading.Timer _thermalTimer;
    private int _thermalBusy;
    private readonly EventWaitHandle _showEvent;
    private readonly RegisteredWaitHandle _showWait;

    private Font? _boldListFont;
    private readonly Label _cpuNow = BigLabel();
    private readonly Label _interruptsNow = BigLabel();
    private readonly Label _heatNow = BigLabel();
    private readonly Label _thermalInfo = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6), MaximumSize = new Size(1100, 0) };
    private readonly ThermalChart _thermalChart = new() { Dock = DockStyle.Top, Height = 200 };
    private readonly ListView _sensors = NewList();
    private readonly ListView _thermalEvents = NewList();
    private readonly TextBox _thermalReport = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Both,
        WordWrap = false,
        Dock = DockStyle.Fill,
        Font = new Font(FontFamily.GenericMonospace, 9f),
        BackColor = SystemColors.Window,
    };

    private readonly Dictionary<string, (double Low, double High)> _sensorRange = [];
    private ThermalSummary? _shownThermal;
    private bool _thermalDirty = true;
    private bool _balloonIsThermal;
    private DateTimeOffset _lastThermalBalloon = DateTimeOffset.MinValue;
    private readonly Label _adminInfo = new() { AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(16, 10, 3, 3) };
    private readonly Button _adminButton = new() { Text = "Restart as administrator", AutoSize = true, Margin = new Padding(6, 6, 3, 3) };
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly CpuChart _chart = new() { Dock = DockStyle.Top, Height = 200 };
    private readonly ListView _live = NewList();
    private readonly ListView _spikes = NewList();
    private readonly TextBox _report = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Both,
        WordWrap = false,
        Dock = DockStyle.Fill,
        Font = new Font(FontFamily.GenericMonospace, 9f),
        BackColor = SystemColors.Window,
    };

    private readonly Button _copyButton = new() { Text = "Copy report", AutoSize = true, Enabled = false };
    private readonly Button _ignoreButton = new() { Text = "Never log this program", AutoSize = true, Enabled = false };
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };

    private UsageSample? _shownSample;
    private Guid? _balloonSpike;
    private DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;
    private bool _startHidden;
    private bool _exiting;
    private bool _toldAboutTray;
    private bool _spikesDirty = true;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.Now;

    public MainForm(AppServices services, bool startMinimized)
    {
        _services = services;
        _watcher = services.Watcher;
        _startHidden = startMinimized;

        Text = "CPU Spike Watcher" + (services.IsAdministrator ? " (administrator)" : "");
        Size = new Size(1180, 760);
        MinimumSize = new Size(820, 520);
        StartPosition = FormStartPosition.CenterScreen;
        using (var stream = typeof(MainForm).Assembly.GetManifestResourceStream("app.ico"))
        {
            if (stream is not null)
            {
                Icon = new Icon(stream);
            }
        }

        Controls.Add(_tabs);
        Controls.Add(BuildHeader());
        var statusStrip = new StatusStrip();
        statusStrip.Items.Add(_status);
        Controls.Add(statusStrip);
        BuildLiveTab();
        BuildSpikesTab();
        BuildThermalTab();
        BuildTray();

        _watcher.SpikeDetected += r => BeginInvokeSafe(() => OnSpikeDetected(r));
        _watcher.SpikeEnded += _ => BeginInvokeSafe(() => _spikesDirty = true);
        _watcher.SpikeUpdated += _ => BeginInvokeSafe(() => _spikesDirty = true);
        _watcher.ThermalEventDetected += e => BeginInvokeSafe(() => OnThermalEvent(e));
        _watcher.ThermalEventEnded += _ => BeginInvokeSafe(() => _thermalDirty = true);
        _uiTimer.Tick += (_, _) => OnUiTick();
        _uiTimer.Start();
        _sampleTimer = new System.Threading.Timer(_ => _watcher.Tick(), null, 0, _watcher.Settings.SampleIntervalMilliseconds);
        _thermalTimer = new System.Threading.Timer(_ => ReadThermal(), null, 500, ThermalPeriod());

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) => BeginInvokeSafe(ShowFromTray), null, -1, false);
        UpdateAdminInfo();
        RefreshSpikes();
    }

    protected override void SetVisibleCore(bool value)
    {
        if (_startHidden)
        {
            _startHidden = false;
            if (!IsHandleCreated)
            {
                CreateHandle();
            }

            base.SetVisibleCore(false);
            return;
        }

        base.SetVisibleCore(value);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            if (!_toldAboutTray)
            {
                _toldAboutTray = true;
                _balloonSpike = null;
                _balloonIsThermal = false;
                _tray.ShowBalloonTip(4000, "Still watching", "CPU Spike Watcher keeps running in the tray. Right-click its icon to exit.", ToolTipIcon.Info);
            }

            return;
        }

        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _uiTimer.Stop();

        // Let a sample that is still running finish: once this returns, Main disposes the snapshot source, whose
        // native buffer that sample would still be reading. The handle is only disposed once it has been signalled.
        var timerDone = new ManualResetEvent(false);
        if (_sampleTimer.Dispose(timerDone) && timerDone.WaitOne(TimeSpan.FromSeconds(10)))
        {
            timerDone.Dispose();
        }

        // The same for a sensor read, which uses the sensor library that Main disposes next.
        var thermalDone = new ManualResetEvent(false);
        if (_thermalTimer.Dispose(thermalDone) && thermalDone.WaitOne(TimeSpan.FromSeconds(10)))
        {
            thermalDone.Dispose();
        }

        _showWait.Unregister(null);
        _showEvent.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _boldListFont?.Dispose();
        base.OnFormClosed(e);
    }

    private Control BuildHeader()
    {
        var header = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 6, 8, 4), WrapContents = true };
        var settings = new Button { Text = "Settings…", AutoSize = true, Margin = new Padding(16, 6, 3, 3) };
        var logs = new Button { Text = "Open log folder", AutoSize = true, Margin = new Padding(6, 6, 3, 3) };
        settings.Click += (_, _) => OpenSettings();
        logs.Click += (_, _) => WindowsSystem.OpenFolder(_services.LogFolder);
        _adminButton.Click += (_, _) => RestartAsAdmin();
        header.Controls.Add(_cpuNow);
        header.Controls.Add(_interruptsNow);
        header.Controls.Add(_heatNow);
        header.Controls.Add(settings);
        header.Controls.Add(logs);
        header.Controls.Add(_adminButton);
        header.Controls.Add(_adminInfo);
        return header;
    }

    private void BuildLiveTab()
    {
        var page = new TabPage("Right now");
        _live.Columns.Add("Program", 260);
        _live.Columns.Add("PID", 70, HorizontalAlignment.Right);
        _live.Columns.Add("CPU", 80, HorizontalAlignment.Right);
        _live.Columns.Add("In Windows (kernel)", 140, HorizontalAlignment.Right);
        _live.Columns.Add("About it", 520);
        page.Controls.Add(_live);
        page.Controls.Add(_chart);
        _tabs.TabPages.Add(page);
    }

    private void BuildSpikesTab()
    {
        var page = new TabPage("Spikes");
        _spikes.Columns.Add("Started", 150);
        _spikes.Columns.Add("Program", 170);
        _spikes.Columns.Add("Peak", 60, HorizontalAlignment.Right);
        _spikes.Columns.Add("Average", 70, HorizontalAlignment.Right);
        _spikes.Columns.Add("Lasted", 90, HorizontalAlignment.Right);
        _spikes.Columns.Add("What it was", 600);
        _spikes.SelectedIndexChanged += (_, _) => ShowSelectedReport();

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        buttons.Controls.Add(_copyButton);
        buttons.Controls.Add(_ignoreButton);
        _copyButton.Click += (_, _) =>
        {
            if (_report.TextLength > 0)
            {
                Clipboard.SetText(_report.Text);
            }
        };
        _ignoreButton.Click += (_, _) => IgnoreSelected();

        var reportPanel = new Panel { Dock = DockStyle.Fill };
        reportPanel.Controls.Add(_report);
        reportPanel.Controls.Add(buttons);

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 250 };
        split.Panel1.Controls.Add(_spikes);
        split.Panel2.Controls.Add(reportPanel);
        page.Controls.Add(split);
        _tabs.TabPages.Add(page);
    }

    private void BuildThermalTab()
    {
        var page = new TabPage("Heat & fans");
        _sensors.Columns.Add("Sensor", 220);
        _sensors.Columns.Add("Part", 220);
        _sensors.Columns.Add("Now", 90, HorizontalAlignment.Right);
        _sensors.Columns.Add("Lowest", 90, HorizontalAlignment.Right);
        _sensors.Columns.Add("Highest", 90, HorizontalAlignment.Right);

        _thermalEvents.Columns.Add("Started", 150);
        _thermalEvents.Columns.Add("What", 140);
        _thermalEvents.Columns.Add("Peak", 120, HorizontalAlignment.Right);
        _thermalEvents.Columns.Add("Lasted", 90, HorizontalAlignment.Right);
        _thermalEvents.Columns.Add("Busiest at the time", 600);
        _thermalEvents.SelectedIndexChanged += (_, _) => ShowSelectedThermal();

        var eventsSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 140 };
        eventsSplit.Panel1.Controls.Add(_thermalEvents);
        eventsSplit.Panel2.Controls.Add(_thermalReport);

        var lower = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 520 };
        lower.Panel1.Controls.Add(_sensors);
        var eventsLabel = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(4),
            Text = "Fans speeding up or the PC running hot while no program was over the CPU limit:",
        };
        lower.Panel2.Controls.Add(eventsSplit);
        lower.Panel2.Controls.Add(eventsLabel);

        page.Controls.Add(lower);
        page.Controls.Add(_thermalChart);
        page.Controls.Add(_thermalInfo);
        _tabs.TabPages.Add(page);
        _tabs.SelectedIndexChanged += (_, _) => _thermalDirty = true;
    }

    private int ThermalPeriod() => Math.Max(1, _watcher.Settings.ThermalSampleSeconds) * 1000;

    /// <summary>Runs on its own timer, apart from the CPU samples, because a sensor read can take a moment.</summary>
    private void ReadThermal()
    {
        if (Interlocked.Exchange(ref _thermalBusy, 1) == 1)
        {
            return;
        }

        try
        {
            if (_watcher.Settings.ThermalEnabled)
            {
                var readings = _services.Thermal.Read();
                _watcher.RecordThermal(DateTimeOffset.Now, readings);
            }
        }
#pragma warning disable CA1031 // A sensor that fails must not stop the CPU watching; the problem shows in the window.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _thermalReadError = ex.Message;
        }
        finally
        {
            Volatile.Write(ref _thermalBusy, 0);
        }
    }

    private volatile string? _thermalReadError;

    private void RefreshHeatHeader()
    {
        if (!_watcher.Settings.ThermalEnabled)
        {
            _heatNow.Text = "Heat & fans: off";
            return;
        }

        var s = _watcher.LatestThermal;
        if (s is null)
        {
            _heatNow.Text = "Heat: …";
            return;
        }

        var heat = s.CpuC is not null ? "CPU " + Formats.Celsius(s.CpuC)
            : s.ZoneC is not null ? "Heat " + Formats.Celsius(s.ZoneC)
            : "Heat: can't read";
        var fans = s.FanMaxRpm is not null ? "fan " + Formats.Rpm(s.FanMaxRpm) : "fan speed can't be read";
        _heatNow.Text = $"{heat} · {fans}";
    }

    private void RefreshThermalTab(ThermalSummary? latest)
    {
        var source = _services.Thermal;
        var info = !_watcher.Settings.ThermalEnabled
            ? "Reading temperatures and fans is turned off in Settings."
            : $"Reading: {source.Description}.";
        if (_watcher.Settings.ThermalEnabled && source.Problem is { } problem)
        {
            info += " " + problem;
        }

        if (_thermalReadError is { } error)
        {
            info += " Last read failed: " + error;
        }

        _thermalInfo.Text = info;
        _thermalInfo.ForeColor = source.Problem is null && _thermalReadError is null ? SystemColors.ControlText : Color.DarkGoldenrod;
        _thermalChart.SetData(_watcher.ThermalHistory, _watcher.Settings.HighTemperatureC);

        if (latest is not null)
        {
            _sensors.BeginUpdate();
            _sensors.Items.Clear();
            foreach (var reading in _watcher.LatestReadings
                         .OrderBy(x => x.Kind)
                         .ThenBy(x => x.Group)
                         .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var (low, high) = _sensorRange.TryGetValue(reading.Id, out var range) ? range : (reading.Value, reading.Value);
                var item = new ListViewItem(reading.Name);
                item.SubItems.Add(reading.Hardware);
                item.SubItems.Add(Show(reading.Kind, reading.Value));
                item.SubItems.Add(Show(reading.Kind, low));
                item.SubItems.Add(Show(reading.Kind, high));
                if (reading.Kind == SensorKind.Temperature && reading.Value >= _watcher.Settings.HighTemperatureC)
                {
                    item.ForeColor = Color.Firebrick;
                }

                _sensors.Items.Add(item);
            }

            if (_sensors.Items.Count == 0)
            {
                _sensors.Items.Add(new ListViewItem("No temperature or fan sensor could be read."));
            }

            _sensors.EndUpdate();
        }

        if (_thermalDirty)
        {
            _thermalDirty = false;
            RefreshThermalEvents();
        }
    }

    private static string Show(SensorKind kind, double value) =>
        kind == SensorKind.Fan ? Formats.Rpm(value) : Formats.Celsius(value);

    private void RememberSensorRanges()
    {
        foreach (var reading in _watcher.LatestReadings)
        {
            _sensorRange[reading.Id] = _sensorRange.TryGetValue(reading.Id, out var range)
                ? (Math.Min(range.Low, reading.Value), Math.Max(range.High, reading.Value))
                : (reading.Value, reading.Value);
        }
    }

    private void RefreshThermalEvents()
    {
        var selected = SelectedThermal()?.Id;
        var threshold = _watcher.Settings.ThresholdPercent;
        _thermalEvents.BeginUpdate();
        _thermalEvents.Items.Clear();
        foreach (var e in _watcher.RecentThermal.OrderByDescending(x => x.StartedAt))
        {
            var item = new ListViewItem(Formats.Time(e.StartedAt)) { Tag = e };
            item.SubItems.Add(ThermalText.KindName(e.Kind));
            var peak = new List<string>();
            if (e.PeakC is not null)
            {
                peak.Add(Formats.Celsius(e.PeakC));
            }

            if (e.PeakFanRpm is not null)
            {
                peak.Add(Formats.Rpm(e.PeakFanRpm));
            }

            item.SubItems.Add(string.Join(", ", peak));
            item.SubItems.Add(Formats.Duration(e.Duration) + (e.Ongoing && e.EndedAt is null ? " +" : ""));
            item.SubItems.Add(ThermalText.EventSummary(e, threshold));
            _thermalEvents.Items.Add(item);
        }

        _thermalEvents.EndUpdate();
        if (selected is { } id)
        {
            SelectThermal(id);
        }
        else if (_thermalEvents.Items.Count > 0 && _thermalReport.TextLength == 0)
        {
            _thermalEvents.Items[0].Selected = true;
        }
    }

    private void SelectThermal(Guid id)
    {
        foreach (ListViewItem item in _thermalEvents.Items)
        {
            if (item.Tag is ThermalEvent e && e.Id == id)
            {
                item.Selected = true;
                item.EnsureVisible();
                return;
            }
        }
    }

    private ThermalEvent? SelectedThermal() =>
        _thermalEvents.SelectedItems.Count > 0 ? _thermalEvents.SelectedItems[0].Tag as ThermalEvent : null;

    private void ShowSelectedThermal()
    {
        var e = SelectedThermal();
        _thermalReport.Text = e is null ? "" : ThermalText.Format(e).Replace("\n", Environment.NewLine).Replace("\r\r", "\r");
    }

    private void OnThermalEvent(ThermalEvent e)
    {
        _thermalDirty = true;
        var now = DateTimeOffset.Now;
        if (!_watcher.Settings.NotifyThermal || _pausedUntil > now || now - _lastThermalBalloon < TimeSpan.FromMinutes(10))
        {
            return;
        }

        _lastThermalBalloon = now;
        _balloonSpike = null;
        _balloonIsThermal = true;
        _tray.ShowBalloonTip(
            8000,
            Truncate($"{ThermalText.KindName(e.Kind)} with no busy program", 63),
            Truncate(ThermalText.EventSummary(e, _watcher.Settings.ThresholdPercent), 250),
            ToolTipIcon.Info);
    }

    private void BuildTray()
    {
        _tray.Icon = Icon ?? SystemIcons.Application;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open CPU Spike Watcher", null, (_, _) => ShowFromTray());
        menu.Items.Add(_pauseItem);
        menu.Items.Add("Open log folder", null, (_, _) => WindowsSystem.OpenFolder(_services.LogFolder));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) =>
        {
            _exiting = true;
            Close();
        });
        _pauseItem.Click += (_, _) =>
        {
            _pausedUntil = _pausedUntil > DateTimeOffset.Now ? DateTimeOffset.MinValue : DateTimeOffset.Now.AddHours(1);
            _pauseItem.Checked = _pausedUntil > DateTimeOffset.Now;
        };
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ShowFromTray();
        _tray.BalloonTipClicked += (_, _) =>
        {
            ShowFromTray();
            if (_balloonIsThermal)
            {
                _tabs.SelectedIndex = 2;
                _thermalDirty = true;
            }
            else if (_balloonSpike is { } id)
            {
                _tabs.SelectedIndex = 1;
                RefreshSpikes();
                SelectSpike(id);
            }
        };
        _tray.Visible = true;
    }

    private void OnUiTick()
    {
        if (_pauseItem.Checked && _pausedUntil <= DateTimeOffset.Now)
        {
            _pauseItem.Checked = false;
        }

        var sample = _watcher.Latest;
        if (sample is not null && !ReferenceEquals(sample, _shownSample))
        {
            _shownSample = sample;
            _chart.Threshold = _watcher.Settings.ThresholdPercent;
            _chart.Add(sample);
            _cpuNow.Text = $"Whole PC: {Formats.Percent(sample.TotalPercent)}";
            _interruptsNow.Text = $"System interrupts: {Formats.Percent(sample.InterruptPercent)}";
            var heat = _watcher.LatestThermal?.WatchC is { } c ? $", {Formats.Celsius(c)}" : "";
            _tray.Text = Truncate($"CPU Spike Watcher: PC {Formats.Percent(sample.TotalPercent)}, interrupts {Formats.Percent(sample.InterruptPercent)}{heat}", 63);
            if (Visible && _tabs.SelectedIndex == 0)
            {
                RefreshLive(sample);
            }
        }

        if (_spikesDirty && Visible)
        {
            RefreshSpikes();
        }

        var thermal = _watcher.LatestThermal;
        var newThermal = thermal is not null && !ReferenceEquals(thermal, _shownThermal);
        if (newThermal)
        {
            _shownThermal = thermal;
            RememberSensorRanges();
        }

        RefreshHeatHeader();
        if (Visible && _tabs.SelectedIndex == 2 && (newThermal || _thermalDirty))
        {
            RefreshThermalTab(newThermal ? thermal : null);
        }

        var problem = _watcher.LastError ?? _watcher.LastLogError;
        _status.Text = problem is not null
            ? "Problem: " + problem
            : $"Watching since {Formats.Time(_startedAt)}. Spikes logged: {_watcher.Recent.Count}. Logs: {_services.LogFolder}";
    }

    private void RefreshLive(UsageSample sample)
    {
        var threshold = _watcher.Settings.ThresholdPercent;
        _live.BeginUpdate();
        _live.Items.Clear();
        foreach (var p in sample.Processes.Take(LiveRows))
        {
            var item = new ListViewItem(p.Name);
            item.SubItems.Add(p.ProcessId < 0 ? "" : p.ProcessId.ToString());
            item.SubItems.Add(Formats.Percent(p.Percent));
            item.SubItems.Add(Formats.Percent(p.KernelPercent));
            item.SubItems.Add(Core.Knowledge.KnownCulprits.ForProcess(p.Name) ?? "");
            if (p.Percent > threshold)
            {
                item.ForeColor = Color.Firebrick;
                item.Font = _boldListFont ??= new Font(_live.Font, FontStyle.Bold);
            }

            _live.Items.Add(item);
        }

        _live.EndUpdate();
    }

    private void RefreshSpikes()
    {
        _spikesDirty = false;
        var selected = SelectedSpike()?.Id;
        _spikes.BeginUpdate();
        _spikes.Items.Clear();
        foreach (var r in _watcher.Recent)
        {
            var item = new ListViewItem(Formats.Time(r.StartedAt)) { Tag = r };
            item.SubItems.Add(r.ProcessName);
            item.SubItems.Add(Formats.Percent(r.PeakPercent));
            item.SubItems.Add(Formats.Percent(r.AveragePercent));
            item.SubItems.Add(Formats.Duration(r.Duration) + (r.Ongoing && r.EndedAt is null ? " +" : ""));
            item.SubItems.Add(r.Summary);
            _spikes.Items.Add(item);
        }

        _spikes.EndUpdate();
        if (selected is { } id)
        {
            SelectSpike(id);
        }
        else if (_spikes.Items.Count > 0 && _report.TextLength == 0)
        {
            _spikes.Items[0].Selected = true;
        }
    }

    private void SelectSpike(Guid id)
    {
        foreach (ListViewItem item in _spikes.Items)
        {
            if (item.Tag is SpikeRecord r && r.Id == id)
            {
                item.Selected = true;
                item.EnsureVisible();
                return;
            }
        }
    }

    private SpikeRecord? SelectedSpike() =>
        _spikes.SelectedItems.Count > 0 ? _spikes.SelectedItems[0].Tag as SpikeRecord : null;

    private void ShowSelectedReport()
    {
        var r = SelectedSpike();
        _report.Text = r is null ? "" : ReportFormatter.Format(r).Replace("\n", Environment.NewLine).Replace("\r\r", "\r");
        _copyButton.Enabled = r is not null;
        _ignoreButton.Enabled = r is { Kind: SpikeKind.Process };
    }

    private void OnSpikeDetected(SpikeRecord record)
    {
        _spikesDirty = true;
        if (!_watcher.Settings.Notify || _pausedUntil > DateTimeOffset.Now)
        {
            return;
        }

        _balloonSpike = record.Id;
        _balloonIsThermal = false;
        _tray.ShowBalloonTip(
            8000,
            Truncate($"CPU spike: {record.ProcessName} at {Formats.Percent(record.PeakPercent)}", 63),
            Truncate(record.Summary, 250),
            ToolTipIcon.Warning);
    }

    private void IgnoreSelected()
    {
        if (SelectedSpike() is not { Kind: SpikeKind.Process } r)
        {
            return;
        }

        var answer = MessageBox.Show(
            this,
            $"Stop logging spikes from {r.ProcessName}? You can undo this in Settings.",
            "CPU Spike Watcher",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);
        if (answer == DialogResult.Yes)
        {
            var s = _watcher.Settings;
            _services.SaveSettings(s with { IgnoredProcesses = s.IgnoredProcesses.Append(r.ProcessName).ToList() });
        }
    }

    private void OpenSettings()
    {
        var startsWithWindows = _services.IsAdministrator ? WindowsSystem.IsStartupTaskInstalled() : WindowsSystem.IsRunKeySet() || WindowsSystem.IsStartupTaskInstalled();
        using var form = new SettingsForm(_watcher.Settings, _services.IsAdministrator, startsWithWindows);
        if (form.ShowDialog(this) != DialogResult.OK || form.Result is not { } result)
        {
            return;
        }

        var oldInterval = _watcher.Settings.SampleIntervalMilliseconds;
        _services.SaveSettings(result);
        if (_watcher.Settings.SampleIntervalMilliseconds != oldInterval)
        {
            _sampleTimer.Change(0, _watcher.Settings.SampleIntervalMilliseconds);
        }

        _thermalTimer.Change(500, ThermalPeriod());
        _thermalDirty = true;

        if (result.StartWithWindows != startsWithWindows)
        {
            var problem = WindowsSystem.SetStartWithWindows(result.StartWithWindows);
            if (problem is not null)
            {
                MessageBox.Show(this, problem, "CPU Spike Watcher", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        _spikesDirty = true;
    }

    private void RestartAsAdmin()
    {
        if (!WindowsSystem.RestartAsAdministrator())
        {
            return;
        }

        _exiting = true;
        Close();
    }

    private void UpdateAdminInfo()
    {
        _adminButton.Visible = !_services.IsAdministrator;
        _adminInfo.Text = _services.IsAdministrator
            ? "Running as administrator: System interrupts and the System process are traced to the driver and device."
            : "Not administrator: busy programs are logged in full, but the driver behind System interrupts can't be named.";
        _adminInfo.ForeColor = _services.IsAdministrator ? SystemColors.GrayText : Color.DarkGoldenrod;
    }

    private void ShowFromTray()
    {
        Show();
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Activate();
        _spikesDirty = true;
    }

    private void BeginInvokeSafe(Action action)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        try
        {
            BeginInvoke(action);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    private static Label BigLabel() => new()
    {
        AutoSize = true,
        Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 13f, FontStyle.Bold),
        Margin = new Padding(3, 6, 18, 3),
        Text = "…",
    };

    private static ListView NewList() => new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        HideSelection = false,
        MultiSelect = false,
    };
}
