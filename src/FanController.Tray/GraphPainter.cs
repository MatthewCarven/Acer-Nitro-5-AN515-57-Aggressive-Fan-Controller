using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using FanController.Display;

namespace FanController.Tray;

/// <summary>
/// Draws the graph: a header with the latest readings and the span buttons, temperatures on
/// top, fan speeds below, the heat guard's line and the stretches it held turbo off. Pens and
/// fonts are made once per DPI, not per frame.
/// </summary>
internal sealed class GraphPainter : IDisposable
{
    public static readonly Color Back = Color.FromArgb(0x1E, 0x1E, 0x1E);
    private static readonly Color Grid = Color.FromArgb(0x38, 0x38, 0x38);
    private static readonly Color Muted = Color.FromArgb(0x9A, 0x9A, 0x9A);
    private static readonly Color Text = Color.FromArgb(0xE0, 0xE0, 0xE0);
    private static readonly Color CpuColor = Color.FromArgb(0xF5, 0xA1, 0x42); // orange
    private static readonly Color GpuColor = Color.FromArgb(0x4F, 0xA3, 0xF7); // blue
    private static readonly Color GuardColor = Color.FromArgb(0xE0, 0x52, 0x52);
    private static readonly Color ButtonBack = Color.FromArgb(0x3A, 0x3A, 0x3A);

    private readonly float _scale;
    private readonly Font _font;
    private readonly Font _bold;
    private readonly Font _small;
    private readonly Pen _grid = new(Grid);
    private readonly Pen _cpu;
    private readonly Pen _gpu;
    private readonly Pen _guard;
    private readonly SolidBrush _cpuBrush = new(CpuColor);
    private readonly SolidBrush _gpuBrush = new(GpuColor);
    private readonly SolidBrush _capped = new(Color.FromArgb(0x30, GuardColor));
    private readonly SolidBrush _buttonBack = new(ButtonBack);
    private readonly SolidBrush _back = new(Back);

    public GraphPainter(float scale)
    {
        _scale = scale;
        // In pixels, scaled here: points would be scaled again by whatever DPI the Graphics reports.
        _font = new Font("Segoe UI", Px(9.5f), GraphicsUnit.Pixel);
        _bold = new Font("Segoe UI Semibold", Px(10f), GraphicsUnit.Pixel);
        _small = new Font("Segoe UI", Px(8.5f), GraphicsUnit.Pixel);
        _cpu = new Pen(CpuColor, 1.7f * scale) { LineJoin = LineJoin.Round };
        _gpu = new Pen(GpuColor, 1.7f * scale) { LineJoin = LineJoin.Round };
        _guard = new Pen(GuardColor, Math.Max(2, 2 * scale)) { DashPattern = [4, 2] }; // in pen widths
    }

    public float Scale => _scale;

    public void Dispose()
    {
        _font.Dispose();
        _bold.Dispose();
        _small.Dispose();
        _grid.Dispose();
        _cpu.Dispose();
        _gpu.Dispose();
        _guard.Dispose();
        _cpuBrush.Dispose();
        _gpuBrush.Dispose();
        _capped.Dispose();
        _buttonBack.Dispose();
        _back.Dispose();
    }

    /// <param name="readings">Oldest first, from <paramref name="now"/> minus <paramref name="span"/> on.</param>
    /// <param name="spanButtons">Filled with where each of <see cref="Graph.Spans"/>' buttons was drawn, for clicks.</param>
    public void Paint(Graphics g, Size size, List<Reading> readings, DateTimeOffset now, TimeSpan span,
        double? guardC, TimeSpan maxGap, Rectangle[] spanButtons)
    {
        g.Clear(Back);
        ReadOnlySpan<Reading> data = CollectionsMarshal.AsSpan(readings);
        int pad = S(10);

        // ---- header: the latest readings (which double as the key) and the span buttons ----
        Reading? latest = data.Length > 0 ? data[^1] : null;
        int x = pad;
        int headerHeight = TextRenderer.MeasureText(g, "CPU", _bold).Height + S(8);
        x += Draw(g, Graph.Headline("CPU", latest?.CpuC ?? float.NaN, latest?.CpuRpm ?? float.NaN), _bold, CpuColor, x, pad + S(4)) + S(18);
        x += Draw(g, Graph.Headline("GPU", latest?.GpuC ?? float.NaN, latest?.GpuRpm ?? float.NaN), _bold, GpuColor, x, pad + S(4)) + S(18);
        if (latest is { TurboCapped: true })
            Draw(g, "turbo off: heat guard", _bold, GuardColor, x, pad + S(4));

        int right = size.Width - pad;
        for (int i = Graph.Spans.Length - 1; i >= 0; i--)
        {
            string label = Graph.SpanLabel(Graph.Spans[i]);
            Size text = TextRenderer.MeasureText(g, label, _font);
            var button = new Rectangle(right - text.Width - S(10), pad, text.Width + S(10), headerHeight);
            bool chosen = Graph.Spans[i] == span;
            if (chosen)
                g.FillRectangle(_buttonBack, button);
            TextRenderer.DrawText(g, label, _font, button, chosen ? Text : Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            spanButtons[i] = button;
            right = button.Left - S(4);
        }

        // ---- the two panels ----
        int titleHeight = TextRenderer.MeasureText(g, "°C", _small).Height;
        int axisWidth = TextRenderer.MeasureText(g, "7000", _small).Width + S(6);
        int left = pad + axisWidth;
        int plotRight = size.Width - pad - S(2);
        int top = pad + headerHeight + S(6);
        int bottom = size.Height - pad - titleHeight - S(2); // room for the time labels
        int between = titleHeight + S(10);
        int usable = bottom - top - 2 * titleHeight - between;
        if (plotRight - left < S(40) || usable < S(60))
            return; // too small to say anything useful
        var temps = new Rectangle(left, top + titleHeight, plotRight - left, (int)(usable * 0.58));
        var fans = new Rectangle(left, temps.Bottom + between + titleHeight, plotRight - left, bottom - (temps.Bottom + between + titleHeight));

        DateTimeOffset from = now - span;
        float lowest = float.NaN, highest = float.NaN, fastest = float.NaN;
        foreach (Reading r in data)
        {
            lowest = MinOf(lowest, r.CpuC, r.GpuC);
            highest = MaxOf(highest, r.CpuC, r.GpuC);
            fastest = MaxOf(fastest, r.CpuRpm, r.GpuRpm);
        }
        (float low, float high) = Graph.TemperatureAxis(lowest, highest);
        float rpmTop = Graph.RpmAxis(fastest);

        // The heat guard's stretches, across both panels, under everything else.
        foreach ((float a, float b) in Graph.Stretches(data, r => r.TurboCapped, from, now, maxGap))
        {
            int x0 = temps.Left + (int)(a * temps.Width);
            int x1 = Math.Max(x0 + S(2), temps.Left + (int)(b * temps.Width));
            g.FillRectangle(_capped, x0, temps.Top, x1 - x0, fans.Bottom - temps.Top);
        }

        Draw(g, "Temperature (°C)", _small, Muted, left, temps.Top - titleHeight);
        Draw(g, "Fan speed (rpm)", _small, Muted, left, fans.Top - titleHeight);
        for (float c = low; c <= high; c += 10)
            Gridline(g, temps, (c - low) / (high - low), c.ToString("0"));
        for (float rpm = 0; rpm <= rpmTop; rpm += 1000)
            Gridline(g, fans, rpm / rpmTop, rpm.ToString("0"));

        TimeSpan step = Graph.TimeStep(span);
        for (TimeSpan before = TimeSpan.Zero; before <= span; before += step)
        {
            int gx = temps.Right - (int)(before / span * temps.Width);
            g.DrawLine(_grid, gx, temps.Top, gx, temps.Bottom);
            g.DrawLine(_grid, gx, fans.Top, gx, fans.Bottom);
            string label = Graph.TimeLabel(before);
            Size text = TextRenderer.MeasureText(g, label, _small);
            int lx = Math.Clamp(gx - text.Width / 2, temps.Left - axisWidth, temps.Right - text.Width);
            Draw(g, label, _small, Muted, lx, fans.Bottom + S(2));
        }

        if (guardC is double guard && guard >= low && guard <= high)
        {
            int gy = temps.Bottom - (int)((guard - low) / (high - low) * temps.Height);
            g.DrawLine(_guard, temps.Left, gy, temps.Right, gy);
            string label = $"heat guard {guard:0} °C";
            Size text = TextRenderer.MeasureText(g, label, _small, Size.Empty, TextFormatFlags.NoPadding);
            // On a patch of background, so the 100 °C gridline doesn't run through it.
            g.FillRectangle(_back, temps.Left + S(2), gy - text.Height - S(2), text.Width + S(4), text.Height + S(1));
            Draw(g, label, _small, GuardColor, temps.Left + S(4), gy - text.Height - S(1));
        }

        if (data.Length == 0)
        {
            TextRenderer.DrawText(g, "No readings yet: they start a few seconds after fantray does.", _font, temps, Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        int columns = Math.Max(1, temps.Width);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Plot(g, temps, Graph.Line(data, r => r.GpuC, from, now, columns, maxGap), low, high, _gpu, _gpuBrush);
        Plot(g, temps, Graph.Line(data, r => r.CpuC, from, now, columns, maxGap), low, high, _cpu, _cpuBrush);
        Plot(g, fans, Graph.Line(data, r => r.GpuRpm, from, now, columns, maxGap), 0, rpmTop, _gpu, _gpuBrush);
        Plot(g, fans, Graph.Line(data, r => r.CpuRpm, from, now, columns, maxGap), 0, rpmTop, _cpu, _cpuBrush);
        g.SmoothingMode = SmoothingMode.None;
    }

    private void Gridline(Graphics g, Rectangle panel, float fraction, string label)
    {
        int y = panel.Bottom - (int)(fraction * panel.Height);
        g.DrawLine(_grid, panel.Left, y, panel.Right, y);
        Size text = TextRenderer.MeasureText(g, label, _small);
        Draw(g, label, _small, Muted, panel.Left - text.Width - S(4), y - text.Height / 2);
    }

    private void Plot(Graphics g, Rectangle panel, List<List<GraphPoint>> runs, float low, float high, Pen pen, Brush dot)
    {
        foreach (List<GraphPoint> run in runs)
        {
            var points = new PointF[run.Count];
            for (int i = 0; i < run.Count; i++)
            {
                float y = panel.Bottom - Math.Clamp((run[i].Value - low) / (high - low), 0, 1) * panel.Height;
                points[i] = new PointF(panel.Left + run[i].X * panel.Width, y);
            }
            if (points.Length >= 2)
                g.DrawLines(pen, points);
            else
                g.FillEllipse(dot, points[0].X - pen.Width, points[0].Y - pen.Width, 2 * pen.Width, 2 * pen.Width);
        }
    }

    private static int Draw(Graphics g, string text, Font font, Color color, int x, int y)
    {
        TextRenderer.DrawText(g, text, font, new Point(x, y), color, TextFormatFlags.NoPadding);
        return TextRenderer.MeasureText(g, text, font, Size.Empty, TextFormatFlags.NoPadding).Width;
    }

    private int S(float pixels) => (int)Math.Round(pixels * _scale);

    private float Px(float points) => points * 96 / 72 * _scale;

    private static float MinOf(float acc, float a, float b) => Min(Min(acc, a), b);
    private static float MaxOf(float acc, float a, float b) => Max(Max(acc, a), b);
    private static float Min(float acc, float v) => !float.IsFinite(v) ? acc : float.IsNaN(acc) ? v : Math.Min(acc, v);
    private static float Max(float acc, float v) => !float.IsFinite(v) ? acc : float.IsNaN(acc) ? v : Math.Max(acc, v);
}
