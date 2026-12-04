using System.Drawing.Drawing2D;
using System.Drawing.Text;
using Lifeweaver.Native;

namespace Lifeweaver.UI;

/// <summary>
/// A short non-activating notice at the bottom-right of the monitor under the cursor. It never takes focus,
/// outlives the window that raised it, and replaces any toast still on screen. Call on the UI thread.
/// </summary>
public static class Toast
{
    const int VisibleMs = 1200;
    const int FadeMs = 200;
    const int FadeStepMs = 20;

    static ToastWindow? _current;

    public static void Show(string text, bool error = false)
    {
        _current?.Close();
        var screen = Screen.FromPoint(Cursor.Position);
        var window = new ToastWindow(text, error, screen.WorkingArea, DpiOf(screen));
        // Close() of a modeless form also disposes it.
        window.FormClosed += (_, _) => { if (_current == window) _current = null; };
        _current = window;
        window.Show();
    }

    static int DpiOf(Screen screen)
    {
        var c = screen.Bounds.Location + new Size(screen.Bounds.Width / 2, screen.Bounds.Height / 2);
        IntPtr monitor = Win32.MonitorFromPoint(new Win32.POINT(c.X, c.Y), Win32.MONITOR_DEFAULTTONEAREST);
        return Win32.GetDpiForMonitor(monitor, Win32.MDT_EFFECTIVE_DPI, out uint dpi, out _) == 0 ? (int)dpi : 96;
    }

    sealed class ToastWindow : Form
    {
        readonly string _text;
        readonly bool _error;
        readonly int _dpi;
        readonly Font _font;
        readonly System.Windows.Forms.Timer _timer = new();
        readonly Region _region;
        int _fadeElapsed = -1; // -1 while fully visible

        public ToastWindow(string text, bool error, Rectangle workArea, int dpi)
        {
            _text = text;
            _error = error;
            _dpi = dpi;
            _font = new Font("Segoe UI", Theme.Scale(14, dpi), FontStyle.Regular, GraphicsUnit.Pixel);

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            // No TopMost = true: its setter activates the window. WS_EX_TOPMOST in CreateParams keeps it on top without taking focus.
            BackColor = Color.FromArgb(0x1F, 0x1F, 0x23);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

            Size textSize = TextRenderer.MeasureText(text, _font);
            int padX = Theme.Scale(16, dpi), padY = Theme.Scale(9, dpi), margin = Theme.Scale(20, dpi);
            var size = new Size(textSize.Width + 2 * padX, textSize.Height + 2 * padY);
            Bounds = new Rectangle(workArea.Right - margin - size.Width, workArea.Bottom - margin - size.Height, size.Width, size.Height);

            using (var path = Theme.RoundedRect(new Rectangle(Point.Empty, size), Theme.Scale(10, dpi)))
                _region = new Region(path);
            Region = _region; // Control does not dispose an assigned Region: we do, in Dispose

            _timer.Interval = VisibleMs;
            _timer.Tick += OnTick;
            _timer.Start();
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TOPMOST;
                return cp;
            }
        }

        void OnTick(object? sender, EventArgs e)
        {
            if (_fadeElapsed < 0)
            {
                _fadeElapsed = 0;
                _timer.Interval = FadeStepMs;
                return;
            }
            _fadeElapsed += FadeStepMs;
            if (_fadeElapsed >= FadeMs) Close();
            else Opacity = 1.0 - (double)_fadeElapsed / FadeMs;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var r = ClientRectangle;
            using (var border = new Pen(Theme.PillBorder, 1))
            using (var path = Theme.RoundedRect(new Rectangle(0, 0, r.Width - 1, r.Height - 1), Theme.Scale(10, _dpi)))
                g.DrawPath(border, path);
            using var brush = new SolidBrush(_error ? Theme.Error : Color.FromArgb(0xF2, 0xF2, 0xF2));
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(_text, _font, brush, r, format);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                _font.Dispose();
            }
            base.Dispose(disposing);
            if (disposing) _region.Dispose(); // after the window that uses it is gone
        }
    }
}
