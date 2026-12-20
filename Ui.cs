// How IdleHide's windows look: the theme, and the controls that draw themselves with it.
// Two styles, retro (Windows 95) and modern, and colours that all follow from the window colour and the
// accent colour. Part of IdleHide.exe, IdleHideGuard.exe and the installer.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace IdleHide
{
    static class Ui
    {
        public const int Light = 0, Dark = 1, MatchWindows = 2; // Settings.Mode
        public const int Default = -1;                          // for both colours in Settings

        public static bool Modern { get; private set; }
        public static Color Face { get; private set; }      // windows and buttons
        public static Color Text { get; private set; }
        public static Color Faint { get; private set; }     // disabled text
        public static Color Field { get; private set; }     // inside check boxes and number boxes
        public static Color FieldText { get; private set; }
        public static Color Title { get; private set; }     // title bars
        public static Color Accent { get; private set; }    // sliders, ticks
        public static Color Line { get; private set; }      // thin borders
        public static Color WindowDefault { get; private set; } // what the default colours are right now
        public static Color AccentDefault { get; private set; }
        static Color bright, soft, shadow, deep;            // retro edges, from lightest to darkest

        static Ui() { Use(new Settings()); }

        public static void Use(Settings s)
        {
            bool dark = s.Mode == Dark || (s.Mode == MatchWindows && WindowsIsDark());
            Modern = s.ModernStyle;
            WindowDefault = DefaultWindow(Modern, dark);
            Face = s.WindowColor != Default ? FromRgb(s.WindowColor) : WindowDefault;
            dark = IsDark(Face);
            Text = On(Face);
            Faint = Mix(Text, Face, 0.6);
            Field = dark ? Mix(Face, Color.Black, 0.35) : Modern ? Mix(Face, Color.White, 0.8) : Color.White;
            FieldText = On(Field);
            AccentDefault = DefaultAccent(Modern, dark);
            Accent = s.AccentColor != Default ? FromRgb(s.AccentColor) : AccentDefault;
            Title = s.AccentColor != Default ? Accent : Color.FromArgb(0, 0, 128);
            Line = Mix(Face, Text, 0.22);
            bright = dark ? Mix(Face, Color.White, 0.35) : Color.White;
            soft = Mix(Face, Color.White, dark ? 0.12 : 0.45);
            shadow = dark ? Mix(Face, Color.Black, 0.45) : Mix(Face, Color.Black, 1 / 3.0);
            deep = Color.Black;
        }

        static Color DefaultWindow(bool modern, bool dark)
        {
            return modern ? (dark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(243, 243, 243))
                : (dark ? Color.FromArgb(58, 58, 58) : Color.FromArgb(192, 192, 192));
        }

        static Color DefaultAccent(bool modern, bool dark)
        {
            return !modern ? Color.FromArgb(0, 128, 128) : dark ? Color.FromArgb(76, 194, 255) : Color.FromArgb(0, 103, 192);
        }

        static bool WindowsIsDark()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return k != null && k.GetValue("AppsUseLightTheme") is int && (int)k.GetValue("AppsUseLightTheme") == 0;
            }
            catch { return false; }
        }

        public static Color FromRgb(int rgb) { return Color.FromArgb(255, Color.FromArgb(rgb)); }

        public static Color Mix(Color a, Color b, double part)
        {
            return Color.FromArgb((int)Math.Round(a.R + (b.R - a.R) * part), (int)Math.Round(a.G + (b.G - a.G) * part), (int)Math.Round(a.B + (b.B - a.B) * part));
        }

        static double Luminance(Color c)
        {
            Func<byte, double> linear = v => v <= 10 ? v / 3294.6 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
            return 0.2126 * linear(c.R) + 0.7152 * linear(c.G) + 0.0722 * linear(c.B);
        }

        static bool IsDark(Color c) { return Luminance(c) < 0.179; } // where white text starts to read better than black

        // Text that can be read on this colour.
        public static Color On(Color c) { return IsDark(c) ? Color.White : Color.Black; }

        // ---- text. "MS Sans Serif" is a bitmap font that GDI+ can't draw, so text goes through GDI.
        // The fonts are made once and kept.
        static readonly IntPtr[] retroFonts = { MakeFont(11, 700, false), MakeFont(11, 400, false), MakeFont(11, 700, false), MakeFont(16, 700, false), MakeFont(13, 400, false) };
        static readonly IntPtr[] modernFonts = { MakeFont(12, 400, true), MakeFont(12, 400, true), MakeFont(12, 600, true), MakeFont(16, 600, true), MakeFont(13, 400, true) };
        static IntPtr[] Fonts { get { return Modern ? modernFonts : retroFonts; } }

        public static IntPtr Normal { get { return Fonts[0]; } }
        public static IntPtr Plain { get { return Fonts[1]; } }
        public static IntPtr Heading { get { return Fonts[2]; } }
        public static IntPtr NoteTitle { get { return Fonts[3]; } }
        public static IntPtr NoteBody { get { return Fonts[4]; } }

        static IntPtr MakeFont(int size, int weight, bool modern)
        {
            return CreateFont(-size, 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, modern ? 5u /* ClearType */ : 3u /* not smoothed */, 0,
                !modern ? "MS Sans Serif" : weight == 600 ? "Segoe UI Semibold" : "Segoe UI");
        }

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CreateFont(int height, int width, int escapement, int orientation, int weight, uint italic,
            uint underline, uint strike, uint charset, uint outPrecision, uint clip, uint quality, uint pitch, string face);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern int SetBkMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] static extern int SetTextColor(IntPtr dc, int color);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int DrawText(IntPtr dc, string s, int n, ref Native.RECT r, uint format);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hWnd, int attr, ref int value, int size);

        public const uint Left = 0, Center = 1, Right = 2, Middle = 0x24 /* centred on one line */, Wrap = 0x10, Ellipsis = 0x8000 | 0x2000 /* only whole lines */;

        public static void Write(Graphics g, string s, IntPtr font, Rectangle r, Color color, uint format)
        {
            IntPtr dc = g.GetHdc();
            try
            {
                IntPtr old = SelectObject(dc, font);
                SetBkMode(dc, 1);
                SetTextColor(dc, ColorTranslator.ToWin32(color));
                var rect = new Native.RECT { Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom };
                DrawText(dc, s, s.Length, ref rect, format | 0x800 /* "&" is just a character */);
                SelectObject(dc, old);
            }
            finally { g.ReleaseHdc(dc); }
        }

        static Size Measure(string s, IntPtr font, int width, uint format)
        {
            if (s.Length == 0) return Size.Empty;
            using (var g = Graphics.FromHwnd(IntPtr.Zero))
            {
                IntPtr dc = g.GetHdc(), old = SelectObject(dc, font);
                var rect = new Native.RECT { Right = width };
                DrawText(dc, s, s.Length, ref rect, 0x400 /* only measure */ | 0x800 | format);
                SelectObject(dc, old);
                g.ReleaseHdc(dc);
                return new Size(rect.Right, rect.Bottom);
            }
        }

        public static int Measure(string s, IntPtr font) { return Measure(s, font, 0, 0x20).Width; }
        public static int MeasureWrapped(string s, IntPtr font, int width) { return Measure(s, font, width, Wrap | 0x2000).Height; }

        // ---- shapes
        public static void Fill(Graphics g, Color c, int x, int y, int w, int h) { using (var b = new SolidBrush(c)) g.FillRectangle(b, x, y, w, h); }
        public static void Fill(Graphics g, Color c, Rectangle r) { Fill(g, c, r.X, r.Y, r.Width, r.Height); }
        public static void Draw(Graphics g, Color c, int x1, int y1, int x2, int y2) { using (var p = new Pen(c)) g.DrawLine(p, x1, y1, x2, y2); }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // A filled, outlined shape with smooth round corners.
        public static void Pill(Graphics g, Rectangle r, float radius, Color fill, Color outline)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Round(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), radius))
            using (var b = new SolidBrush(fill))
            using (var p = new Pen(outline)) { g.FillPath(b, path); g.DrawPath(p, path); }
            g.SmoothingMode = old;
        }

        static void Edge(Graphics g, Rectangle r, Color topLeft, Color bottomRight)
        {
            using (var a = new Pen(topLeft))
            using (var b = new Pen(bottomRight))
            {
                g.DrawLine(a, r.Left, r.Top, r.Right - 2, r.Top);
                g.DrawLine(a, r.Left, r.Top, r.Left, r.Bottom - 2);
                g.DrawLine(b, r.Right - 1, r.Top, r.Right - 1, r.Bottom - 1);
                g.DrawLine(b, r.Left, r.Bottom - 1, r.Right - 1, r.Bottom - 1);
            }
        }

        // ---- parts of windows
        public static void Sunken(Graphics g, Rectangle r) { Edge(g, r, shadow, bright); }

        public static void Raised(Graphics g, Rectangle r, bool down)
        {
            Fill(g, Face, r);
            if (down) { Edge(g, r, deep, bright); Edge(g, Rectangle.Inflate(r, -1, -1), shadow, Face); }
            else { Edge(g, r, bright, deep); Edge(g, Rectangle.Inflate(r, -1, -1), soft, shadow); }
        }

        public static void Focus(Graphics g, Rectangle r)
        {
            if (!Modern) { ControlPaint.DrawFocusRectangle(g, r, Text, Face); return; }
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Round(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), 3))
            using (var p = new Pen(Mix(Face, Text, 0.6))) g.DrawPath(p, path);
            g.SmoothingMode = old;
        }

        // A group of options with its title in the top line.
        public static void Group(Graphics g, Rectangle r, string title)
        {
            int w = Measure(title, Heading) + 6;
            if (Modern)
            {
                Draw(g, Line, r.X + w + 4, r.Y + 2, r.Right - 1, r.Y + 2);
                Write(g, title, Heading, new Rectangle(r.X, r.Y - 7, w + 10, 18), Text, Left);
                return;
            }
            using (var p = new Pen(bright)) g.DrawRectangle(p, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
            using (var p = new Pen(shadow)) g.DrawRectangle(p, r.X, r.Y, r.Width - 2, r.Height - 2);
            Fill(g, Face, r.X + 7, r.Y, w, 2);
            Write(g, title, Heading, new Rectangle(r.X + 10, r.Y - 6, w, 14), Text, Left);
        }

        // The raised border of a page.
        public static void Page(Graphics g, Size s)
        {
            if (Modern) return;
            int r = s.Width - 1, b = s.Height - 1;
            Draw(g, bright, 0, 0, 0, b);
            Draw(g, deep, r, 0, r, b); Draw(g, deep, 0, b, r, b);
            Draw(g, shadow, r - 1, 0, r - 1, b - 1); Draw(g, shadow, 1, b - 1, r - 1, b - 1);
        }

        public static void Tab(Graphics g, int x, int y, int r, int b, bool on)
        {
            if (Modern)
            {
                if (on) Fill(g, Accent, x + 14, b - 2, r - x - 28, 3);
                return;
            }
            Fill(g, Face, x, y, r - x + 1, b - y + 1);
            Draw(g, bright, x, y + 2, x, b);
            Fill(g, bright, x + 1, y + 1, 1, 1);
            Draw(g, bright, x + 2, y, r - 2, y);
            Fill(g, deep, r - 1, y + 1, 1, 1);
            Draw(g, deep, r, y + 2, r, b);
            Draw(g, shadow, r - 1, y + 2, r - 1, b);
        }

        public static void TabLine(Graphics g, int width, int y) { Draw(g, Modern ? Line : bright, 0, y, width - 2, y); }

        public static void Divider(Graphics g, int x1, int x2, int y)
        {
            Draw(g, Modern ? Line : shadow, x1, y, x2, y);
            if (!Modern) Draw(g, bright, x1, y + 1, x2, y + 1);
        }

        // The background and title bar of a window. The title bar is 21 pixels high.
        public static void Window(Graphics g, Size s, Image icon, string title, bool active)
        {
            var bar = new Rectangle(3, 3, s.Width - 6, 18);
            Color text;
            if (Modern) { g.Clear(Face); text = active ? Text : Faint; }
            else
            {
                Raised(g, new Rectangle(Point.Empty, s), false);
                Color c = active ? Title : shadow;
                Fill(g, c, bar);
                text = On(c);
            }
            int x = Modern ? 9 : 5;
            if (icon != null)
            {
                var old = g.InterpolationMode;
                if (icon.Width != 16) g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(icon, x, Modern ? 6 : 4, 16, 16);
                g.InterpolationMode = old;
                x += Modern ? 22 : 20;
            }
            Write(g, title, Normal, new Rectangle(x, Modern ? 5 : 3, s.Width - x - 27, 18), text, Middle | Ellipsis);
        }

        // Round corners and a thin border, from Windows itself.
        public static void Dress(Form f)
        {
            if (!f.IsHandleCreated) return;
            int corners = Modern ? 2 : 1, border = Modern ? ColorTranslator.ToWin32(Line) : unchecked((int)0xFFFFFFFE) /* none */;
            try
            {
                DwmSetWindowAttribute(f.Handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref corners, 4);
                DwmSetWindowAttribute(f.Handle, 34 /* DWMWA_BORDER_COLOR */, ref border, 4);
            }
            catch { }
        }

        // For windows that draw their own title bar, in WndProc: lets it drag the window.
        public static bool IsTitleDoubleClick(Message m) { return m.Msg == 0xA3; /* WM_NCLBUTTONDBLCLK */ }

        public static void DragByTitle(Form f, ref Message m)
        {
            if (m.Msg != 0x84 /* WM_NCHITTEST */ || (int)m.Result != 1 /* HTCLIENT */) return;
            int y = f.PointToClient(new Point(unchecked((int)m.LParam.ToInt64()))).Y;
            if (y >= 0 && y < 21) m.Result = (IntPtr)2; // HTCAPTION
        }

        // After the theme changed.
        public static void Refresh(Control c)
        {
            var spinner = c as UiSpinner;
            if (spinner != null) spinner.TakeColors();
            else if (!(c is TextBox)) c.BackColor = Face;
            foreach (Control child in c.Controls) Refresh(child);
            c.Invalidate();
            var f = c as Form;
            if (f != null) Dress(f);
        }
    }

    // Colours for the tray menu.
    class UiMenuColors : ProfessionalColorTable
    {
        static Color Chosen { get { return Ui.Mix(Ui.Face, Ui.Accent, 0.3); } }
        public override Color ToolStripDropDownBackground { get { return Ui.Face; } }
        public override Color ImageMarginGradientBegin { get { return Ui.Face; } }
        public override Color ImageMarginGradientMiddle { get { return Ui.Face; } }
        public override Color ImageMarginGradientEnd { get { return Ui.Face; } }
        public override Color MenuBorder { get { return Ui.Line; } }
        public override Color MenuItemBorder { get { return Chosen; } }
        public override Color MenuItemSelected { get { return Chosen; } }
        public override Color MenuItemSelectedGradientBegin { get { return Chosen; } }
        public override Color MenuItemSelectedGradientEnd { get { return Chosen; } }
        public override Color SeparatorDark { get { return Ui.Line; } }
        public override Color SeparatorLight { get { return Ui.Face; } }
    }

    class UiMenuRenderer : ToolStripProfessionalRenderer
    {
        public UiMenuRenderer() : base(new UiMenuColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, e.Item.Enabled ? Ui.Text : Ui.Faint, e.TextFormat);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = new Pen(Ui.Text, 1.8f))
                e.Graphics.DrawLines(p, new[] { new PointF(r.X + 3, r.Y + 8), new PointF(r.X + 6.5f, r.Y + 11.5f), new PointF(r.X + 13, r.Y + 4.5f) });
        }
    }

    class UiButton : Button
    {
        readonly bool closeBox;
        bool down, over;

        public UiButton(string text, bool closeBox)
        {
            Text = text;
            this.closeBox = closeBox;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            if (closeBox) { SetStyle(ControlStyles.Selectable, false); TabStop = false; AccessibleName = "Close"; }
            MouseDown += (s, e) => { down = e.Button == MouseButtons.Left; Invalidate(); };
            MouseUp += (s, e) => { down = false; Invalidate(); };
            MouseEnter += (s, e) => { over = true; Invalidate(); };
            MouseLeave += (s, e) => { over = false; Invalidate(); };
        }

        // Puts the close box in the corner of a window this wide.
        public void Place(int width) { Bounds = Ui.Modern ? new Rectangle(width - 36, 0, 36, 25) : new Rectangle(width - 21, 5, 16, 14); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (Ui.Modern) { PaintModern(g); return; }
            Ui.Raised(g, ClientRectangle, down);
            int push = down ? 1 : 0;
            if (closeBox)
            {
                for (int i = 0; i < 7; i++)
                {
                    Ui.Fill(g, Ui.Text, 4 + i + push, 3 + i + push, 2, 1);
                    Ui.Fill(g, Ui.Text, 10 - i + push, 3 + i + push, 2, 1);
                }
                return;
            }
            Ui.Write(g, Text, Ui.Normal, new Rectangle(push, push, Width, Height), Enabled ? Ui.Text : Ui.Faint, Ui.Middle | Ui.Center);
            if (Focused) Ui.Focus(g, Rectangle.Inflate(ClientRectangle, -4, -4));
        }

        void PaintModern(Graphics g)
        {
            g.Clear(Ui.Face);
            if (closeBox)
            {
                if (over) g.Clear(Color.FromArgb(196, 43, 28));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float x = Width / 2f, y = Height / 2f;
                using (var p = new Pen(over ? Color.White : Ui.Text, 1.1f)) { g.DrawLine(p, x - 4, y - 4, x + 4, y + 4); g.DrawLine(p, x + 4, y - 4, x - 4, y + 4); }
                return;
            }
            Color fill = Ui.Mix(Ui.Face, Ui.Text, down ? 0.14 : over ? 0.09 : 0.05);
            Ui.Pill(g, ClientRectangle, 4, fill, Ui.Line);
            Ui.Write(g, Text, Ui.Normal, ClientRectangle, Enabled ? Ui.Text : Ui.Faint, Ui.Middle | Ui.Center);
            if (Focused) Ui.Focus(g, Rectangle.Inflate(ClientRectangle, -2, -2));
        }
    }

    // Retro: a gauge with a raised thumb to drag, and the value inside. Modern: a thin track, and the value next to it.
    class UiSlider : Control
    {
        const int Thumb = 11, ValueWidth = 52;
        int value;
        public string Zero = "Normal", Full = "Invisible"; // shown in place of 0% and 100%
        public event EventHandler ValueChanged;

        public UiSlider(string name, int value)
        {
            this.value = value;
            Text = name;
            AccessibleName = name + " transparency";
            AccessibleRole = AccessibleRole.Slider;
            BackColor = Ui.Face;
            TabStop = true;
            SetStyle(ControlStyles.Selectable | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        public int Value
        {
            get { return value; }
            set
            {
                int v = Math.Max(0, Math.Min(100, value));
                if (v == this.value) return;
                this.value = v;
                Invalidate();
                AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        string Describe() { return value == 0 ? Zero : value == 100 ? Full : value + "%"; }

        int Travel { get { return Width - 2 - Thumb - (Ui.Modern ? ValueWidth : 0); } }

        void FromMouse(int x) { Value = (int)Math.Round((x - 1 - Thumb / 2) * 100.0 / Travel); }

        protected override void OnMouseDown(MouseEventArgs e) { Focus(); if (e.Button == MouseButtons.Left) FromMouse(e.X); base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e) { if (e.Button == MouseButtons.Left) FromMouse(e.X); base.OnMouseMove(e); }
        protected override void OnMouseWheel(MouseEventArgs e) { Value += Math.Sign(e.Delta) * 2; base.OnMouseWheel(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override bool IsInputKey(Keys k)
        {
            return k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || base.IsInputKey(k);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                case Keys.Right: case Keys.Up: Value++; break;
                case Keys.Left: case Keys.Down: Value--; break;
                case Keys.PageUp: Value += 10; break;
                case Keys.PageDown: Value -= 10; break;
                case Keys.Home: Value = 0; break;
                case Keys.End: Value = 100; break;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Ui.Face);
            int x = (int)Math.Round(Travel * value / 100.0);
            if (Ui.Modern)
            {
                int y = Height / 2, end = Travel + Thumb;
                Ui.Pill(g, new Rectangle(1, y - 2, end, 4), 2, Ui.Mix(Ui.Face, Ui.Text, 0.3), Ui.Mix(Ui.Face, Ui.Text, 0.3));
                if (x > 0) Ui.Pill(g, new Rectangle(1, y - 2, x + Thumb / 2, 4), 2, Ui.Accent, Ui.Accent);
                Ui.Pill(g, new Rectangle(1 + x, y - 6, Thumb + 1, Thumb + 1), 6, Ui.Accent, Focused ? Ui.Text : Ui.Accent);
                Ui.Write(g, Describe(), Ui.Normal, new Rectangle(Width - ValueWidth, 0, ValueWidth, Height), Ui.Text, Ui.Middle | Ui.Right);
                return;
            }
            var inside = Rectangle.Inflate(ClientRectangle, -1, -1);
            Ui.Write(g, Describe(), Ui.Normal, inside, Ui.Text, Ui.Middle | Ui.Center);
            if (x > 0)
            {
                // The text changes colour where the bar covers it.
                using (var part = new Bitmap(inside.Width, inside.Height))
                {
                    using (var p = Graphics.FromImage(part))
                    {
                        p.Clear(Ui.Accent);
                        Ui.Write(p, Describe(), Ui.Normal, new Rectangle(0, 0, inside.Width, inside.Height), Ui.On(Ui.Accent), Ui.Middle | Ui.Center);
                    }
                    g.DrawImage(part, new Rectangle(inside.X, inside.Y, x, inside.Height), 0, 0, x, inside.Height, GraphicsUnit.Pixel);
                }
            }
            Ui.Sunken(g, ClientRectangle);
            var thumb = new Rectangle(inside.X + x, inside.Y, Thumb, inside.Height);
            Ui.Raised(g, thumb, false);
            if (Focused) Ui.Focus(g, Rectangle.Inflate(thumb, -3, -3));
        }
    }

    class UiCheck : CheckBox
    {
        public UiCheck(string text, bool on)
        {
            Text = text;
            Checked = on;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Ui.Face);
            if (Ui.Modern)
            {
                var box = new Rectangle(0, (Height - 14) / 2, 14, 14);
                Color fill = !Checked ? Ui.Field : Enabled ? Ui.Accent : Ui.Faint;
                Ui.Pill(g, box, 3, fill, Checked ? fill : Ui.Mix(Ui.Face, Ui.Text, 0.5));
                if (Checked)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var p = new Pen(Ui.On(fill), 1.6f)) g.DrawLines(p, new[] { new PointF(3.5f, box.Y + 7), new PointF(6, box.Y + 9.8f), new PointF(10.8f, box.Y + 4.5f) });
                }
            }
            else
            {
                int y = (Height - 13) / 2;
                Ui.Fill(g, Ui.Field, 0, y, 13, 13);
                Ui.Sunken(g, new Rectangle(0, y, 13, 13));
                Ui.Draw(g, Color.Black, 1, y + 1, 10, y + 1);
                Ui.Draw(g, Color.Black, 1, y + 1, 1, y + 10);
                if (Checked)
                    for (int i = 0; i < 7; i++) Ui.Fill(g, Enabled ? Ui.FieldText : Ui.Faint, 3 + i, y + (i < 3 ? 5 + i : 9 - i), 1, 3);
            }
            Ui.Write(g, Text, Ui.Normal, new Rectangle(Ui.Modern ? 20 : 18, 0, Width - 18, Height), Enabled ? Ui.Text : Ui.Faint, Ui.Middle);
            if (Focused && ShowFocusCues) Ui.Focus(g, new Rectangle(16, 1, Width - 17, Height - 2));
        }
    }

    // A round option button.
    class UiOption : RadioButton
    {
        static readonly string[] Dots = { // # shadow, b black, w field, s face, o where the dot goes
            "    ####    ", "  ##bbbb##  ", " #bbwwwwbbw ", " #bwwwwwwsw ", "#bwwwoowwwsw", "#bwwoooowwsw",
            "#bwwoooowwsw", "#bwwwoowwwsw", " #bwwwwwwsw ", " #sswwwwssw ", "  wwsssswww ", "    wwww    " };

        public UiOption(string text, bool on)
        {
            Text = text;
            Checked = on;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Ui.Face);
            int top = (Height - 12) / 2;
            if (Ui.Modern)
            {
                var ring = new Rectangle(0, top - 1, 14, 14);
                Ui.Pill(g, ring, 7, Checked ? Ui.Accent : Ui.Field, Checked ? Ui.Accent : Ui.Mix(Ui.Face, Ui.Text, 0.5));
                if (Checked) Ui.Pill(g, Rectangle.Inflate(ring, -4, -4), 3, Ui.On(Ui.Accent), Ui.On(Ui.Accent));
            }
            else
                for (int y = 0; y < 12; y++)
                    for (int x = 0; x < 12; x++)
                    {
                        char c = Dots[y][x];
                        if (c == ' ') continue;
                        Ui.Fill(g, c == '#' ? Ui.Faint : c == 'b' ? Color.Black : c == 'o' && Checked ? Ui.FieldText : c == 's' ? Ui.Face : Ui.Field, x, top + y, 1, 1);
                    }
            Ui.Write(g, Text, Ui.Normal, new Rectangle(Ui.Modern ? 20 : 17, 0, Width - 17, Height), Ui.Text, Ui.Middle);
            if (Focused && ShowFocusCues) Ui.Focus(g, new Rectangle(15, 1, Width - 16, Height - 2));
        }
    }

    // A square of colour to choose.
    class UiSwatch : RadioButton
    {
        Color color;

        public UiSwatch(string name, Color color)
        {
            AccessibleName = name;
            this.color = color;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        public Color Color { get { return color; } set { if (value != color) { color = value; Invalidate(); } } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Ui.Face);
            var r = Rectangle.Inflate(ClientRectangle, -3, -3);
            if (Ui.Modern) Ui.Pill(g, r, 4, color, Ui.Line);
            else { Ui.Fill(g, color, r); Ui.Sunken(g, r); }
            if (!Checked) return;
            if (Ui.Modern) Ui.Focus(g, ClientRectangle);
            else using (var p = new Pen(Ui.Text)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }
    }

    // A small (i) that explains something while the mouse is over it.
    class UiInfo : Control
    {
        static readonly string[] Circle = {
            "    #####    ", "  ##     ##  ", " #         # ", " #    i    # ", "#           #", "#    ii     #", "#     i     #",
            "#     i     #", "#     i     #", " #   iii   # ", " #         # ", "  ##     ##  ", "    #####    " };
        readonly ToolTip tip = new ToolTip { OwnerDraw = true, InitialDelay = 100, ReshowDelay = 100, AutoPopDelay = 30000, UseAnimation = false, UseFading = false };

        public UiInfo(string text)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            TabStop = false;
            AccessibleName = text;
            var lines = text.Split('\n');
            tip.Popup += (s, e) =>
            {
                int w = 0;
                foreach (var line in lines) w = Math.Max(w, Ui.Measure(line, Ui.Plain));
                e.ToolTipSize = new Size(w + 12, lines.Length * LineHeight + 8);
            };
            tip.Draw += (s, e) =>
            {
                bool yellow = !Ui.Modern && Ui.Text == Color.Black;
                Ui.Fill(e.Graphics, yellow ? Color.LightYellow : Ui.Field, e.Bounds);
                using (var p = new Pen(yellow ? Color.Black : Ui.Line)) e.Graphics.DrawRectangle(p, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
                for (int i = 0; i < lines.Length; i++)
                    Ui.Write(e.Graphics, lines[i], Ui.Plain, new Rectangle(6, 4 + i * LineHeight, e.Bounds.Width, LineHeight), yellow ? Color.Black : Ui.FieldText, Ui.Middle);
            };
            tip.SetToolTip(this, text);
        }

        static int LineHeight { get { return Ui.Modern ? 17 : 14; } }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tip.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Ui.Face);
            if (Ui.Modern)
            {
                Ui.Pill(g, ClientRectangle, 7, Ui.Face, Ui.Faint);
                Ui.Fill(g, Ui.Text, 6, 3, 1, 1);
                Ui.Fill(g, Ui.Text, 6, 5, 1, 5);
                return;
            }
            var c = Ui.Text == Color.Black ? Color.FromArgb(0, 0, 128) : Ui.Text;
            for (int y = 0; y < 13; y++)
                for (int x = 0; x < 13; x++)
                    if (Circle[y][x] != ' ') Ui.Fill(g, c, x, y, 1, 1);
        }
    }

    // A number box with up and down arrows.
    class UiSpinner : Control
    {
        readonly TextBox box = new TextBox { BorderStyle = BorderStyle.None };
        readonly System.Windows.Forms.Timer repeat = new System.Windows.Forms.Timer();
        readonly int min, max;
        int value, held;
        public event EventHandler ValueChanged;

        public UiSpinner(string name, int value, int min, int max)
        {
            this.min = min; this.max = max; this.value = value;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            TabStop = false; // the box inside takes the focus
            box.AccessibleName = name;
            box.Text = value.ToString();
            box.MaxLength = 4;
            box.HandleCreated += (s, e) => TakeColors();
            box.TextChanged += (s, e) =>
            {
                int v;
                if (int.TryParse(box.Text, out v) && v >= min && v <= max) Change(v);
            };
            box.Leave += (s, e) => box.Text = this.value.ToString();
            box.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Up && e.KeyCode != Keys.Down) return;
                Value += e.KeyCode == Keys.Up ? 1 : -1;
                e.Handled = true;
            };
            box.MouseWheel += (s, e) => Value += Math.Sign(e.Delta);
            Controls.Add(box);
            repeat.Tick += (s, e) => { repeat.Interval = 60; Value += held; };
            TakeColors();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) repeat.Dispose();
            base.Dispose(disposing);
        }

        public void TakeColors()
        {
            BackColor = box.BackColor = Ui.Field;
            box.ForeColor = Ui.FieldText;
            if (box.IsHandleCreated) Native.SendMessage(box.Handle, 0x30 /* WM_SETFONT */, Ui.Normal, (IntPtr)1);
            PerformLayout();
            Invalidate();
        }

        public int Value
        {
            get { return value; }
            set
            {
                int v = Math.Max(min, Math.Min(max, value));
                if (box.Text != v.ToString()) box.Text = v.ToString(); // calls Change
                Change(v);
            }
        }

        void Change(int v)
        {
            if (v == value) return;
            value = v;
            if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
        }

        Rectangle Arrows { get { return new Rectangle(Width - 17, 2, 15, Height - 4); } }

        protected override void OnLayout(LayoutEventArgs e) { box.SetBounds(Ui.Modern ? 7 : 5, Ui.Modern ? 4 : 5, Width - 27, Height - 8); base.OnLayout(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            box.Focus();
            if (!Arrows.Contains(e.Location)) return;
            held = e.Y < Height / 2 ? 1 : -1;
            Value += held;
            repeat.Interval = 350;
            repeat.Start();
        }

        protected override void OnMouseUp(MouseEventArgs e) { repeat.Stop(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var b = Arrows;
            int mid = b.Y + b.Height / 2, cx = b.X + 7;
            if (Ui.Modern)
            {
                g.Clear(Ui.Face);
                Ui.Pill(g, ClientRectangle, 4, Ui.Field, Ui.Line);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var p = new Pen(Ui.FieldText, 1.2f))
                {
                    g.DrawLines(p, new[] { new PointF(cx - 3, mid - 3), new PointF(cx, mid - 6), new PointF(cx + 3, mid - 3) });
                    g.DrawLines(p, new[] { new PointF(cx - 3, mid + 3), new PointF(cx, mid + 6), new PointF(cx + 3, mid + 3) });
                }
                return;
            }
            g.Clear(Ui.Field);
            Ui.Sunken(g, ClientRectangle);
            Ui.Fill(g, Ui.Face, b);
            using (var p = new Pen(Color.Black)) g.DrawRectangle(p, b.X, b.Y, b.Width - 1, b.Height - 1);
            Ui.Draw(g, Color.Black, b.X + 1, mid, b.Right - 2, mid);
            for (int i = 0; i < 4; i++)
            {
                Ui.Fill(g, Ui.Text, cx - i, mid - 6 + i, 2 * i + 1, 1);
                Ui.Fill(g, Ui.Text, cx - i, mid + 6 - i, 2 * i + 1, 1);
            }
        }
    }

    // One tab's contents, or a part of one: controls, plus groups and text that are only drawn.
    class UiPage : Panel
    {
        public readonly string Title; // null for a part, which has no border
        readonly Dictionary<string, Rectangle> groups = new Dictionary<string, Rectangle>();
        readonly List<KeyValuePair<Rectangle, string>> labels = new List<KeyValuePair<Rectangle, string>>();

        public UiPage(string title)
        {
            Title = title;
            BackColor = Ui.Face;
            DoubleBuffered = true;
        }

        public void Group(string text, int x, int y, int w, int h) { groups[text] = new Rectangle(x, y, w, h); Invalidate(); }
        public void Label(string text, int x, int y, int w, int h) { labels.Add(new KeyValuePair<Rectangle, string>(new Rectangle(x, y, w, h), text)); }

        public T Put<T>(T control, int x, int y, int w, int h) where T : Control
        {
            control.SetBounds(x, y, w, h);
            Controls.Add(control);
            return control;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (Title != null) Ui.Page(g, Size);
            foreach (var f in groups) Ui.Group(g, f.Value, f.Key);
            foreach (var l in labels) Ui.Write(g, l.Value, Ui.Normal, l.Key, Ui.Text, Ui.Middle);
        }
    }

    // The row of tabs; shows the chosen page under it.
    class UiTabs : Control
    {
        const int TabWidth = 78;
        readonly UiPage[] pages;
        int selected;
        public event EventHandler Chosen;
        public UiPage Page { get { return pages[selected]; } }

        public UiTabs(UiPage[] pages)
        {
            this.pages = pages;
            SetStyle(ControlStyles.Selectable | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            TabStop = true;
            Text = AccessibleName = "Pages";
            AccessibleRole = AccessibleRole.PageTabList;
            Choose(0);
        }

        void Choose(int i)
        {
            selected = Math.Max(0, Math.Min(pages.Length - 1, i));
            pages[selected].Visible = true;
            for (int k = 0; k < pages.Length; k++) if (k != selected) pages[k].Visible = false;
            Invalidate();
            if (Chosen != null) Chosen(this, EventArgs.Empty);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            int i = (e.X - 2) / TabWidth;
            if (i >= 0 && i < pages.Length) Choose(i);
        }

        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left) Choose(selected - 1);
            if (e.KeyCode == Keys.Right) Choose(selected + 1);
            base.OnKeyDown(e);
        }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Ui.Face);
            int bottom = Height - 1;
            Ui.TabLine(g, Width, bottom);
            for (int i = 0; i < pages.Length; i++) if (i != selected) DrawTab(g, i, bottom);
            DrawTab(g, selected, bottom);
        }

        void DrawTab(Graphics g, int i, int bottom)
        {
            bool on = i == selected;
            // The chosen retro tab is a little larger and open at the bottom.
            int x = 2 + i * TabWidth - (on ? 2 : 0), y = on ? 0 : 2, r = x + TabWidth - 1 + (on ? 4 : 0), b = on ? bottom : bottom - 1;
            Ui.Tab(g, x, y, r, b, on);
            var text = Ui.Modern ? new Rectangle(2 + i * TabWidth, 0, TabWidth, bottom - 2) : new Rectangle(x, y + 1, r - x, bottom - y - 1);
            Ui.Write(g, pages[i].Title, on ? Ui.Heading : Ui.Normal, text, Ui.Text, Ui.Middle | Ui.Center);
            if (on && Focused && !Ui.Modern) Ui.Focus(g, Rectangle.Inflate(text, -5, -3));
        }
    }
}
