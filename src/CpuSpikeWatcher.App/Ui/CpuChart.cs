using CpuSpikeWatcher.Core.Sampling;

namespace CpuSpikeWatcher.App.Ui;

/// <summary>The last ten minutes of the whole PC's CPU and System interrupts, with the spike threshold marked.</summary>
internal sealed class CpuChart : Control
{
    private const int Capacity = 600;
    private readonly Queue<(double Total, double Interrupts)> _points = new();

    public CpuChart()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
    }

    [System.ComponentModel.Browsable(false)]
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public double Threshold { get; set; } = 25;

    public void Add(UsageSample sample)
    {
        _points.Enqueue((sample.TotalPercent, sample.InterruptPercent));
        while (_points.Count > Capacity)
        {
            _points.Dequeue();
        }

        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(SystemColors.Window);
        var font = SystemFonts.SmallCaptionFont ?? Font;
        var left = 36;
        var plot = new Rectangle(left, 8, Math.Max(10, Width - left - 10), Math.Max(10, Height - 30));
        using var grid = new Pen(Color.FromArgb(225, 225, 225));
        using var text = new SolidBrush(SystemColors.GrayText);
        foreach (var level in new[] { 0, 25, 50, 75, 100 })
        {
            var y = plot.Bottom - (int)(plot.Height * level / 100.0);
            g.DrawLine(grid, plot.Left, y, plot.Right, y);
            g.DrawString(level + "%", font, text, 2, y - 7);
        }

        var ty = plot.Bottom - (float)(plot.Height * Threshold / 100.0);
        using (var threshold = new Pen(Color.FromArgb(220, 120, 0)) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
        {
            g.DrawLine(threshold, plot.Left, ty, plot.Right, ty);
        }

        var points = _points.ToArray();
        DrawLine(g, plot, points.Select(p => p.Total).ToArray(), Color.FromArgb(30, 110, 200));
        DrawLine(g, plot, points.Select(p => p.Interrupts).ToArray(), Color.FromArgb(200, 40, 40));

        var legendY = plot.Bottom + 6;
        DrawLegend(g, font, plot.Left, legendY, Color.FromArgb(30, 110, 200), "Whole PC");
        DrawLegend(g, font, plot.Left + 110, legendY, Color.FromArgb(200, 40, 40), "System interrupts");
        DrawLegend(g, font, plot.Left + 260, legendY, Color.FromArgb(220, 120, 0), "Spike threshold");
        g.DrawString("last 10 minutes", font, text, plot.Right - 90, legendY);
    }

    private static void DrawLine(Graphics g, Rectangle plot, double[] values, Color color)
    {
        if (values.Length < 2)
        {
            return;
        }

        var step = plot.Width / (double)(Capacity - 1);
        var start = Capacity - values.Length;
        var pts = values.Select((v, i) => new PointF(
            plot.Left + (float)((start + i) * step),
            plot.Bottom - (float)(plot.Height * Math.Clamp(v, 0, 100) / 100.0))).ToArray();
        using var pen = new Pen(color, 1.6f);
        g.DrawLines(pen, pts);
    }

    private static void DrawLegend(Graphics g, Font font, int x, int y, Color color, string label)
    {
        using var brush = new SolidBrush(color);
        g.FillRectangle(brush, x, y + 4, 12, 4);
        g.DrawString(label, font, SystemBrushes.ControlText, x + 16, y);
    }
}
