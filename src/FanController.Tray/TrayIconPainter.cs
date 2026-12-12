using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using FanController.Display;

namespace FanController.Tray;

/// <summary>
/// Draws the notification-area icon: the CPU temperature on a square coloured by heat, with a
/// light-blue bar along the bottom while turbo is off. Returns a raw HICON; the caller destroys
/// the old one after swapping it out (an Icon made from a handle doesn't own it).
/// </summary>
internal static class TrayIconPainter
{
    private static readonly Color Bar = Color.FromArgb(0x4F, 0xC3, 0xF7);

    public static IntPtr Paint(string text, Heat heat, bool turboOff, Size size)
    {
        (Color back, Color fore) = heat switch
        {
            Heat.Cool => (Color.FromArgb(0x2E, 0x7D, 0x32), Color.White),
            Heat.Warm => (Color.FromArgb(0xEF, 0x6C, 0x00), Color.White),
            Heat.Hot => (Color.FromArgb(0xC6, 0x28, 0x28), Color.White),
            Heat.Error => (Color.Black, Color.Yellow),
            _ => (Color.FromArgb(0x61, 0x61, 0x61), Color.White),
        };
        using var bitmap = new Bitmap(size.Width, size.Height);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.None; // square edges, no fringe; the text is smoothed on its own
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            int bar = turboOff ? Math.Max(2, size.Height / 7) : 0;
            var face = new Rectangle(0, 0, size.Width, size.Height - bar);
            using (var brush = new SolidBrush(back))
                g.FillRectangle(brush, face);
            if (bar > 0)
            {
                using var barBrush = new SolidBrush(Bar);
                g.FillRectangle(barBrush, 0, size.Height - bar, size.Width, bar);
            }

            // The biggest bold font whose text fits the face.
            float px = face.Height * 0.85f;
            Font font = new("Segoe UI", px, FontStyle.Bold, GraphicsUnit.Pixel);
            while (px > 6 && g.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic).Width > face.Width)
            {
                font.Dispose();
                px -= 0.5f;
                font = new Font("Segoe UI", px, FontStyle.Bold, GraphicsUnit.Pixel);
            }
            using (font)
            using (var textBrush = new SolidBrush(fore))
            using (var format = new StringFormat(StringFormat.GenericTypographic)
                { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.DrawString(text, font, textBrush, face, format);
            }
        }
        return bitmap.GetHicon();
    }

    public static void Destroy(IntPtr icon)
    {
        if (icon != IntPtr.Zero)
            DestroyIcon(icon);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}
