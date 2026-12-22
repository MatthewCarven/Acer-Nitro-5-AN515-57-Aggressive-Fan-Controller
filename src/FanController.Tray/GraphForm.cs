using System.Runtime.InteropServices;
using FanController.Display;

namespace FanController.Tray;

/// <summary>
/// Temperatures and fan speeds over the last 5, 15 or 60 minutes. It draws the readings the fan
/// loop takes anyway, so it asks the firmware for nothing more. It redraws once a second, and
/// only while it's on screen; closing it hides it, and then nothing of it runs.
/// </summary>
internal sealed class GraphForm : Form
{
    private readonly ReadingHistory _history;
    private readonly List<Reading> _readings = [];
    private readonly System.Windows.Forms.Timer _redraw = new() { Interval = 1000 };
    private readonly Rectangle[] _spanButtons = new Rectangle[Graph.Spans.Length];
    private GraphPainter? _painter;
    private TimeSpan _span = Graph.Spans[1];
    private bool _closing;
    private double? _guardC;
    private TimeSpan _maxGap = TimeSpan.FromSeconds(5);

    public GraphForm(ReadingHistory history)
    {
        _history = history;
        Text = "fantray: temperatures and fans";
        ShowIcon = false;
        BackColor = GraphPainter.Back;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        ClientSize = new Size(LogicalToDeviceUnits(760), LogicalToDeviceUnits(440));
        MinimumSize = new Size(LogicalToDeviceUnits(620), LogicalToDeviceUnits(340));
        // Above the notification area, where the icon is.
        StartPosition = FormStartPosition.Manual;
        Rectangle area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        Location = new Point(Math.Max(area.Left, area.Right - Width - 16), Math.Max(area.Top, area.Bottom - Height - 16));
        _redraw.Tick += (_, _) =>
        {
            if (WindowState != FormWindowState.Minimized)
                Invalidate();
        };
    }

    /// <param name="guardC">Where the dashed line goes: the heat guard's trigger, or null when it's off.</param>
    /// <param name="maxGap">A longer wait than this between readings shows as a gap.</param>
    public void Configure(double? guardC, TimeSpan maxGap)
    {
        _guardC = guardC;
        _maxGap = maxGap;
        Invalidate();
    }

    /// <summary>Closes it for good, rather than hiding it.</summary>
    public void CloseForGood()
    {
        _closing = true;
        Close();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // A dark title bar, to match the dark graph (Windows 11, and 10 from 20H1).
        int on = 1;
        _ = DwmSetWindowAttribute(Handle, DwmUseImmersiveDarkMode, ref on, sizeof(int));
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        _redraw.Enabled = Visible;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_closing && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true; // keep the span, size and place for next time
            Hide();
        }
        base.OnFormClosing(e);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        _painter?.Dispose();
        _painter = null; // remade at the new size on the next paint
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        float scale = DeviceDpi / 96f;
        if (_painter is null || _painter.Scale != scale)
        {
            _painter?.Dispose();
            _painter = new GraphPainter(scale);
        }
        DateTimeOffset now = DateTimeOffset.Now;
        _history.CopySince(now - _span, _readings);
        _painter.Paint(e.Graphics, ClientSize, _readings, now, _span, _guardC, _maxGap, _spanButtons);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        int i = Array.FindIndex(_spanButtons, b => b.Contains(e.Location));
        if (i >= 0 && Graph.Spans[i] != _span)
        {
            _span = Graph.Spans[i];
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Cursor = Array.Exists(_spanButtons, b => b.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _redraw.Dispose();
            _painter?.Dispose();
        }
        base.Dispose(disposing);
    }

    private const int DwmUseImmersiveDarkMode = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
