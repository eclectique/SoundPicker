using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SoundPicker
{
    // A short notice above the taskbar after a shortcut, the mouse wheel or an automatic switch changed something.
    // It never takes the focus and lets clicks through.
    class OsdForm : Form
    {
        readonly Timer timer = new Timer { Interval = 30 };
        readonly Font titleFont = new Font("Segoe UI Semibold", 10.5f);
        readonly Font detailFont = new Font("Segoe UI", 9f);
        readonly Font glyphFont = new Font("Segoe MDL2 Assets", 20f);
        readonly float scale;
        Palette palette;
        Bitmap image;
        string glyph, title, detail;
        float level = -1;
        bool muted;
        DateTime hideAt;

        public OsdForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            DoubleBuffered = true;
            Text = "SoundPicker notice";
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
            timer.Tick += delegate { Fade(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x08000000 | 0x20 | 0x8;   // TOOLWINDOW | NOACTIVATE | TRANSPARENT | TOPMOST
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int round = NativeMethods.DWMWCP_ROUND;
                NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            }
            catch (Exception) { }
        }

        int S(int value) { return (int)Math.Round(value * scale); }

        // image or glyph on the left; level 0..1 draws a volume bar, below 0 none
        public void ShowNotice(Bitmap image, string glyph, string title, string detail, float level, bool muted, bool accent)
        {
            palette = Palette.Current(null, accent);
            this.image = image;
            this.glyph = glyph;
            this.title = title;
            this.detail = detail;
            this.level = level;
            this.muted = muted;

            int textWidth = Math.Max(TextRenderer.MeasureText(title ?? "", titleFont).Width, TextRenderer.MeasureText(detail ?? "", detailFont).Width);
            int width = Math.Max(S(260), Math.Min(S(420), S(16) + S(36) + S(14) + textWidth + S(20)));
            int height = S(level >= 0 ? 78 : 64);
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            Bounds = new Rectangle(area.Left + (area.Width - width) / 2, area.Bottom - height - S(56), width, height);
            Opacity = 0.97;
            hideAt = DateTime.Now.AddMilliseconds(1500);
            if (!Visible) Show();
            Invalidate();
            timer.Start();
        }

        void Fade()
        {
            if (DateTime.Now < hideAt) return;
            if (Opacity > 0.1) { Opacity -= 0.12; return; }
            timer.Stop();
            Hide();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var p = palette;
            g.Clear(p.Header);
            using (var pen = new Pen(p.Border)) g.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);

            int top = level >= 0 ? S(10) : (ClientSize.Height - S(36)) / 2;
            var iconRect = new Rectangle(S(16), top, S(36), S(36));
            if (image != null) g.DrawImage(image, iconRect);
            else if (glyph != null)
                TextRenderer.DrawText(g, glyph, glyphFont, iconRect, muted ? p.SubText : p.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            int left = iconRect.Right + S(14), width = ClientSize.Width - left - S(16);
            const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            int textHeight = titleFont.Height + (string.IsNullOrEmpty(detail) ? 0 : detailFont.Height);
            int textTop = iconRect.Top + (iconRect.Height - textHeight) / 2;
            TextRenderer.DrawText(g, title, titleFont, new Rectangle(left, textTop, width, titleFont.Height), p.Text, flags);
            if (!string.IsNullOrEmpty(detail))
                TextRenderer.DrawText(g, detail, detailFont, new Rectangle(left, textTop + titleFont.Height, width, detailFont.Height), p.SubText, flags);

            if (level >= 0)
            {
                var track = new Rectangle(S(16), ClientSize.Height - S(20), ClientSize.Width - S(32), S(6));
                FillRounded(g, track, p.Track);
                int filled = (int)Math.Round(track.Width * Math.Max(0f, Math.Min(1f, level)));
                if (filled > 0) FillRounded(g, new Rectangle(track.Left, track.Top, Math.Max(track.Height, filled), track.Height), muted ? p.SubText : p.Accent);
            }
        }

        static void FillRounded(Graphics g, Rectangle r, Color color)
        {
            using (var path = new GraphicsPath())
            using (var brush = new SolidBrush(color))
            {
                int d = r.Height;
                path.AddArc(r.X, r.Y, d, d, 90, 180);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 180);
                path.CloseFigure();
                var oldMode = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillPath(brush, path);
                g.SmoothingMode = oldMode;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
                foreach (var font in new[] { titleFont, detailFont, glyphFont }) font.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // Turns wheel messages into whole notches (120 each): touchpads and smooth-scrolling mice send many small parts
    class WheelNotches
    {
        int rest;

        public int Add(int delta)
        {
            if (Math.Sign(delta) != Math.Sign(rest)) rest = 0;
            rest += delta;
            int notches = rest / 120;
            rest -= notches * 120;
            return notches;
        }

        public void Reset() { rest = 0; }
    }

    // Watches the mouse wheel everywhere so that scrolling over the tray icon can change the volume.
    // The hook only notes the event and passes it on; the check happens later on the UI thread.
    class WheelHook : IDisposable
    {
        const int WH_MOUSE_LL = 14, WM_MOUSEWHEEL = 0x20A;
        readonly NativeMethods.HookProc proc;
        readonly Action<Point, int> wheel;
        IntPtr hook;

        public WheelHook(Action<Point, int> wheel)
        {
            this.wheel = wheel;
            proc = Callback;
            hook = NativeMethods.SetWindowsHookEx(WH_MOUSE_LL, proc, NativeMethods.GetModuleHandle(null), 0);
        }

        public bool Installed { get { return hook != IntPtr.Zero; } }

        IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0 && wParam.ToInt32() == WM_MOUSEWHEEL)
            {
                var info = (MouseHookInfo)System.Runtime.InteropServices.Marshal.PtrToStructure(lParam, typeof(MouseHookInfo));
                wheel(new Point(info.X, info.Y), (short)(info.MouseData >> 16));
            }
            return NativeMethods.CallNextHookEx(hook, code, wParam, lParam);
        }

        public void Dispose()
        {
            if (hook != IntPtr.Zero) NativeMethods.UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }
    }
}
