using CpuSpikeWatcher.Core.Thermal;

namespace CpuSpikeWatcher.App.Ui;

/// <summary>The last 20 minutes of CPU and GPU temperature (left scale) and the fastest fan (right scale).</summary>
internal sealed class ThermalChart : Control
{
    private static readonly TimeSpan Span = TimeSpan.FromMinutes(20);
    private static readonly Color CpuColor = Color.FromArgb(200, 60, 30);
    private static readonly Color GpuColor = Color.FromArgb(140, 60, 170);
    private static readonly Color FanColor = Color.FromArgb(30, 110, 200);
    private IReadOnlyList<ThermalSummary> _points = [];
    private double _limitC = 85;

    public ThermalChart()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
    }

    public void SetData(IReadOnlyList<ThermalSummary> points, double limitC)
    {
        _points = points;
        _limitC = limitC;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(SystemColors.Window);
        var font = SystemFonts.SmallCaptionFont ?? Font;
        var plot = new Rectangle(44, 8, Math.Max(10, Width - 44 - 64), Math.Max(10, Height - 30));
        using var grid = new Pen(Color.FromArgb(225, 225, 225));
        using var text = new SolidBrush(SystemColors.GrayText);

        const double maxC = 110;
        var fanTop = Math.Max(2000, Math.Ceiling((_points.Max(p => p.FanMaxRpm) ?? 0) / 1000.0) * 1000);
        foreach (var level in new[] { 0, 25, 50, 75, 100 })
        {
            var y = plot.Bottom - (int)(plot.Height * level / 100.0);
            g.DrawLine(grid, plot.Left, y, plot.Right, y);
            g.DrawString($"{maxC * level / 100:0} °C", font, text, 2, y - 7);
            g.DrawString($"{fanTop * level / 100:N0}", font, text, plot.Right + 4, y - 7);
        }

        var ly = plot.Bottom - (float)(plot.Height * Math.Clamp(_limitC / maxC, 0, 1));
        using (var limit = new Pen(Color.FromArgb(220, 120, 0)) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
        {
            g.DrawLine(limit, plot.Left, ly, plot.Right, ly);
        }

        if (_points.Count > 0)
        {
            var end = _points[^1].Timestamp;
            var start = end - Span;
            Draw(g, plot, start, p => p.CpuC ?? p.ZoneC, maxC, CpuColor);
            Draw(g, plot, start, p => p.GpuC, maxC, GpuColor);
            Draw(g, plot, start, p => p.FanMaxRpm, fanTop, FanColor);
        }

        var legendY = plot.Bottom + 6;
        Legend(g, font, plot.Left, legendY, CpuColor, "CPU (or thermal zone)");
        Legend(g, font, plot.Left + 160, legendY, GpuColor, "GPU");
        Legend(g, font, plot.Left + 220, legendY, FanColor, "Fastest fan (RPM, right)");
        Legend(g, font, plot.Left + 400, legendY, Color.FromArgb(220, 120, 0), "Running-hot limit");
        g.DrawString("last 20 minutes", font, text, plot.Right - 90, legendY);
    }

    private void Draw(Graphics g, Rectangle plot, DateTimeOffset start, Func<ThermalSummary, double?> pick, double top, Color color)
    {
        using var pen = new Pen(color, 1.6f);
        var run = new List<PointF>();
        foreach (var p in _points.Where(p => p.Timestamp >= start))
        {
            if (pick(p) is not { } v)
            {
                Flush(g, pen, run);
                continue;
            }

            var x = plot.Left + (float)(plot.Width * ((p.Timestamp - start).TotalSeconds / Span.TotalSeconds));
            var y = plot.Bottom - (float)(plot.Height * Math.Clamp(v / top, 0, 1));
            run.Add(new PointF(x, y));
        }

        Flush(g, pen, run);
    }

    private static void Flush(Graphics g, Pen pen, List<PointF> run)
    {
        if (run.Count >= 2)
        {
            g.DrawLines(pen, run.ToArray());
        }

        run.Clear();
    }

    private static void Legend(Graphics g, Font font, int x, int y, Color color, string label)
    {
        using var brush = new SolidBrush(color);
        g.FillRectangle(brush, x, y + 4, 12, 4);
        g.DrawString(label, font, SystemBrushes.ControlText, x + 16, y);
    }
}
