// Ventana de Ajustes del clon, con el diseño de la configuración de la app de Claude (como ajustes-windows.ps1):
// oscura, barra lateral con búsqueda, filas con título + descripción + control, interruptores, segmentados,
// rueda de color con barra de brillo y favoritos aparte. Todos los controles se dibujan a mano.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace TokensWidget
{
    static class Sk
    {
        public static readonly Color Bg = Hex("#262624"), Side = Hex("#1F1E1D"), Text = Hex("#F5F4EF"), Muted = Hex("#A3A3A3"),
            Line = Hex("#3A3A38"), Accent = Hex("#009CA6"), Ctrl = Hex("#30302E"), Hover = Hex("#3A3A37"), Active = Hex("#45453F"),
            Off = Hex("#5A5A55"), Danger = Hex("#E5484D"), Lime = Hex("#B3E600");
        public static readonly Font Title = new Font("Segoe UI", 15, FontStyle.Bold), Group = new Font("Segoe UI Semibold", 11),
            RowTitle = new Font("Segoe UI Semibold", 10), Desc = new Font("Segoe UI", 9), Body = new Font("Segoe UI", 9.5f),
            Mono = new Font("Consolas", 10), Glyph = new Font("Segoe MDL2 Assets", 11), Small = new Font("Segoe UI", 8.5f);
        public static Color Hex(string h) { return ColorTranslator.FromHtml(h); }
        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d < 1) { p.AddRectangle(r); return p; } // GDI+ falla con arcos de tamaño 0 ("El parámetro no es válido")
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
        public static void Fill(Graphics g, Color c, RectangleF r, float radius, Color? border = null, float width = 1)
        {
            if (r.Width < 1 || r.Height < 1) return; // p. ej. el relleno del deslizador en 0 %
            using (var p = Round(r, radius))
            {
                using (var b = new SolidBrush(c)) g.FillPath(b, p);
                if (border != null) using (var pen = new Pen(border.Value, width)) g.DrawPath(pen, p);
            }
        }
    }

    static class ColorMath
    {
        public static Color FromHsv(double h, double s, double v)
        {
            double c = v * s, x = c * (1 - Math.Abs((h / 60) % 2 - 1)), m = v - c, r, g, b;
            switch (((int)Math.Floor(h / 60)) % 6)
            {
                case 0: r = c; g = x; b = 0; break;
                case 1: r = x; g = c; b = 0; break;
                case 2: r = 0; g = c; b = x; break;
                case 3: r = 0; g = x; b = c; break;
                case 4: r = x; g = 0; b = c; break;
                default: r = c; g = 0; b = x; break;
            }
            return Color.FromArgb((int)Math.Round((r + m) * 255), (int)Math.Round((g + m) * 255), (int)Math.Round((b + m) * 255));
        }
        public static void ToHsv(Color c, out double h, out double s, out double v)
        {
            double max = Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0, min = Math.Min(c.R, Math.Min(c.G, c.B)) / 255.0;
            h = c.GetHue();
            s = max > 0 ? (max - min) / max : 0;
            v = max;
        }
        public static string Hex(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }
    }

    // Base de los controles dibujados: doble búfer, hover y foco con teclado.
    abstract class Painted : Control
    {
        protected bool hover;
        protected readonly float k;
        protected Painted(float k)
        {
            this.k = k;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Sk.Bg;
            Cursor = Cursors.Hand;
            TabStop = true;
        }
        protected int Px(double v) { return (int)Math.Round(v * k); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnMouseDown(MouseEventArgs e) { Focus(); base.OnMouseDown(e); }
        protected Graphics Begin(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            return g;
        }
        protected void FocusRing(Graphics g, float radius)
        {
            if (Focused && ShowFocusCues) Sk.Fill(g, Color.Transparent, new RectangleF(1, 1, Width - 3, Height - 3), radius, Sk.Accent, 2);
        }
    }

    class Toggle : Painted
    {
        bool on;
        public event EventHandler Changed;
        public Toggle(float k) : base(k) { Size = new Size(Px(42), Px(24)); }
        public bool Checked { get { return on; } set { if (on != value) { on = value; Invalidate(); } } }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Begin(e);
            var r = new RectangleF(1, 1, Width - 3, Height - 3);
            // Deshabilitado y activo (permiso necesario): teal atenuado, se lee como "activado, no editable".
            Sk.Fill(g, on ? (Enabled ? Sk.Accent : Color.FromArgb(120, Sk.Accent)) : Enabled ? Sk.Off : Sk.Line, r, r.Height / 2);
            float d = r.Height - Px(6), x = on ? r.Right - d - Px(3) : r.X + Px(3);
            using (var b = new SolidBrush(Enabled ? Color.White : Sk.Muted)) g.FillEllipse(b, x, r.Y + Px(3), d, d);
            FocusRing(g, r.Height / 2);
        }
        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (!Enabled) return;
            Checked = !on;
            if (Changed != null) Changed(this, e);
        }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space) OnClick(e); base.OnKeyDown(e); }
    }

    class Segmented : Painted
    {
        readonly string[] items;
        int sel;
        public Color[] Dots;
        public event EventHandler Changed;
        public Segmented(string[] items, float k, int segW) : base(k)
        {
            this.items = items;
            Size = new Size(Px(6) + segW * items.Length, Px(36));
        }
        public int Selected { get { return sel; } set { if (sel != value) { sel = value; Invalidate(); } } }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Begin(e);
            Sk.Fill(g, Sk.Ctrl, new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), Px(8), Sk.Line);
            float w = (Width - Px(6)) / (float)items.Length;
            for (int i = 0; i < items.Length; i++)
            {
                var r = new RectangleF(Px(3) + i * w, Px(3), w, Height - Px(6));
                if (i == sel) Sk.Fill(g, Sk.Active, r, Px(6));
                var text = Rectangle.Round(r);
                if (Dots != null)
                {
                    int dot = Px(10), tw = TextRenderer.MeasureText(items[i], Sk.Body).Width, start = (int)(r.X + (r.Width - dot - Px(6) - tw) / 2);
                    using (var b = new SolidBrush(Dots[i])) g.FillEllipse(b, start, r.Y + (r.Height - dot) / 2, dot, dot);
                    using (var pen = new Pen(Sk.Muted)) g.DrawEllipse(pen, start, r.Y + (r.Height - dot) / 2, dot, dot);
                    text = new Rectangle(start + dot + Px(6), (int)r.Y, tw + Px(2), (int)r.Height);
                }
                TextRenderer.DrawText(g, items[i], Sk.Body, text, i == sel ? Sk.Text : Sk.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            FocusRing(g, Px(8));
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Pick((int)((e.X - Px(3)) / ((Width - Px(6)) / (float)items.Length)));
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left) Pick(sel - 1);
            if (e.KeyCode == Keys.Right) Pick(sel + 1);
            base.OnKeyDown(e);
        }
        protected override bool IsInputKey(Keys key) { return key == Keys.Left || key == Keys.Right || base.IsInputKey(key); }
        void Pick(int i)
        {
            i = Math.Max(0, Math.Min(items.Length - 1, i));
            if (i == sel) return;
            Selected = i;
            if (Changed != null) Changed(this, EventArgs.Empty);
        }
    }

    class Slider : Painted
    {
        int value;
        public int Max = 7;
        public event EventHandler Changed;
        public Slider(float k, int width) : base(k) { Size = new Size(width, Px(26)); }
        public int Value { get { return value; } set { if (this.value != value) { this.value = value; Invalidate(); } } }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Begin(e);
            float pad = Px(9), y = Height / 2f, w = Width - 2 * pad, x = pad + w * value / Max;
            Sk.Fill(g, Sk.Off, new RectangleF(pad, y - Px(2), w, Px(4)), Px(2));
            Sk.Fill(g, Sk.Accent, new RectangleF(pad, y - Px(2), x - pad, Px(4)), Px(2));
            using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, x - Px(8), y - Px(8), Px(16), Px(16));
            if (Focused && ShowFocusCues) using (var pen = new Pen(Sk.Accent, 2)) g.DrawEllipse(pen, x - Px(10), y - Px(10), Px(20), Px(20));
        }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Track(e.X); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (e.Button == MouseButtons.Left) Track(e.X); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left) Set(value - 1);
            if (e.KeyCode == Keys.Right) Set(value + 1);
            base.OnKeyDown(e);
        }
        protected override bool IsInputKey(Keys key) { return key == Keys.Left || key == Keys.Right || base.IsInputKey(key); }
        void Track(int x) { float pad = Px(9); Set((int)Math.Round((x - pad) / (Width - 2 * pad) * Max)); }
        void Set(int v)
        {
            v = Math.Max(0, Math.Min(Max, v));
            if (v == value) return;
            Value = v;
            if (Changed != null) Changed(this, EventArgs.Empty);
        }
    }

    class FlatButton : Painted
    {
        public string Glyph;
        public bool Danger, Dropdown;
        public FlatButton(string text, float k, int width, string glyph) : base(k)
        {
            Text = text;
            Glyph = glyph;
            Font = Sk.Body;
            Size = new Size(width, Px(36));
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Begin(e);
            var border = Danger ? Color.FromArgb(110, Sk.Danger) : Sk.Line;
            Sk.Fill(g, hover ? Sk.Hover : Sk.Ctrl, new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), Px(8), border);
            var color = Danger ? Sk.Danger : Sk.Text;
            if (Dropdown)
            {
                TextRenderer.DrawText(g, Text, Font, new Rectangle(Px(14), 0, Width - Px(44), Height), color, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, Glyph ?? "", Sk.Glyph, new Rectangle(Width - Px(36), 0, Px(24), Height), Sk.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            else
            {
                int gw = Glyph == null ? 0 : TextRenderer.MeasureText(Glyph, Sk.Glyph).Width + Px(4);
                int tw = TextRenderer.MeasureText(Text, Font).Width, x = (Width - gw - tw) / 2;
                if (Glyph != null) TextRenderer.DrawText(g, Glyph, Sk.Glyph, new Rectangle(x, 0, gw, Height), color, TextFormatFlags.VerticalCenter);
                TextRenderer.DrawText(g, Text, Font, new Rectangle(x + gw, 0, tw + Px(2), Height), color, TextFormatFlags.VerticalCenter);
            }
            FocusRing(g, Px(8));
        }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) OnClick(e); base.OnKeyDown(e); }
    }

    class NavItem : Painted
    {
        readonly string glyph;
        public bool Active;
        public NavItem(string text, string glyph, float k, int width) : base(k)
        {
            Text = text;
            this.glyph = glyph;
            BackColor = Sk.Side;
            Size = new Size(width, Px(38));
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Begin(e);
            if (Active || hover) Sk.Fill(g, Active ? Sk.Hover : Color.FromArgb(42, 42, 40), new RectangleF(0, 0, Width, Height), Px(8));
            TextRenderer.DrawText(g, glyph, Sk.Glyph, new Rectangle(Px(12), 0, Px(24), Height), Active ? Sk.Text : Sk.Muted, TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, Text, Sk.Body, new Rectangle(Px(44), 0, Width - Px(48), Height), Active ? Sk.Text : Color.FromArgb(220, 220, 214), TextFormatFlags.VerticalCenter);
            FocusRing(g, Px(8));
        }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) OnClick(e); base.OnKeyDown(e); }
    }

    // Rueda de color: tono por ángulo y saturación por radio. Se calcula una vez en un bitmap; el marcador se dibuja encima.
    class ColorWheel : Painted
    {
        Bitmap cache;
        public double H, S;
        public event EventHandler Changed;
        int M { get { return Px(10); } } // margen para que el marcador no se corte en el borde de la rueda
        public ColorWheel(float k, int size) : base(k) { Size = new Size(size + 2 * Px(10), size + 2 * Px(10)); Cursor = Cursors.Cross; TabStop = false; }
        Bitmap Build()
        {
            int n = Width - 2 * M;
            var px = new int[n * n];
            double r = n / 2.0;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    double dx = x + 0.5 - r, dy = y + 0.5 - r, dist = Math.Sqrt(dx * dx + dy * dy), alpha = Math.Max(0, Math.Min(1, r - dist));
                    if (alpha <= 0) continue;
                    var c = ColorMath.FromHsv((Math.Atan2(-dy, dx) * 180 / Math.PI + 360) % 360, Math.Min(1, dist / r), 1);
                    px[y * n + x] = ((int)(alpha * 255) << 24) | (c.R << 16) | (c.G << 8) | c.B;
                }
            var bmp = new Bitmap(n, n, PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, n, n), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(px, 0, data.Scan0, px.Length);
            bmp.UnlockBits(data);
            return bmp;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Begin(e);
            if (cache == null || cache.Width != Width - 2 * M) { if (cache != null) cache.Dispose(); cache = Build(); }
            g.DrawImageUnscaled(cache, M, M);
            double r = (Width - 2 * M) / 2.0, a = H * Math.PI / 180;
            float x = (float)(M + r + Math.Cos(a) * S * r), y = (float)(M + r - Math.Sin(a) * S * r), m = Px(8);
            using (var pen = new Pen(Color.Black, 1)) g.DrawEllipse(pen, x - m - 1, y - m - 1, 2 * m + 2, 2 * m + 2);
            using (var pen = new Pen(Color.White, Px(2.5))) g.DrawEllipse(pen, x - m, y - m, 2 * m, 2 * m);
        }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Track(e.Location); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (e.Button == MouseButtons.Left) Track(e.Location); }
        void Track(Point p)
        {
            double r = (Width - 2 * M) / 2.0, dx = p.X - M - r, dy = p.Y - M - r;
            H = (Math.Atan2(-dy, dx) * 180 / Math.PI + 360) % 360;
            S = Math.Min(1, Math.Sqrt(dx * dx + dy * dy) / r);
            Invalidate();
            if (Changed != null) Changed(this, EventArgs.Empty);
        }
    }

    // Barra vertical de brillo: arriba el color pleno de la rueda, abajo negro.
    class BrightBar : Painted
    {
        public double H, S, V = 1;
        public event EventHandler Changed;
        public BrightBar(float k, int height) : base(k) { Size = new Size(Px(24), height); TabStop = false; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Begin(e);
            var r = new RectangleF(Px(4), Px(4), Width - Px(8), Height - Px(8));
            using (var p = Sk.Round(r, r.Width / 2))
            using (var b = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), ColorMath.FromHsv(H, S, 1), Color.Black, LinearGradientMode.Vertical))
                g.FillPath(b, p);
            float y = r.Y + (float)(1 - V) * r.Height;
            Sk.Fill(g, Color.White, new RectangleF(1, y - Px(4), Width - 2, Px(8)), Px(4), Color.Black);
        }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Track(e.Y); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (e.Button == MouseButtons.Left) Track(e.Y); }
        void Track(int y)
        {
            V = 1 - Math.Max(0, Math.Min(1, (y - Px(4)) / (double)(Height - Px(8))));
            Invalidate();
            if (Changed != null) Changed(this, EventArgs.Empty);
        }
    }

    class Swatch : Painted
    {
        public Color Color_ = Color.Black;
        public Swatch(float k, Size size) : base(k) { Size = size; TabStop = false; Cursor = Cursors.Default; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Begin(e);
            Sk.Fill(g, Color_, new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), Px(8), Sk.Line);
        }
    }

    // Favoritos: cuadros redondeados en filas; clic aplica, clic derecho quita.
    class SwatchStrip : Painted
    {
        List<string> colors = new List<string>();
        public event Action<string, MouseButtons> Picked;
        public SwatchStrip(float k, int width) : base(k) { Size = new Size(width, Px(40)); TabStop = false; }
        int Cell { get { return Px(30); } }
        int PerRow { get { return Math.Max(1, (Width + Px(10)) / (Cell + Px(10))); } }
        // Devuelve true si cambió el alto (hay que reacomodar la página).
        public bool SetColors(List<string> list)
        {
            colors = list.ToList();
            int rows = Math.Max(1, (colors.Count + PerRow - 1) / PerRow), h = rows * (Cell + Px(10)) + Px(8);
            Invalidate();
            if (h == Height) return false;
            Height = h;
            return true;
        }
        Rectangle CellAt(int i) { return new Rectangle(i % PerRow * (Cell + Px(10)), Px(4) + i / PerRow * (Cell + Px(10)), Cell, Cell); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Begin(e);
            if (colors.Count == 0) TextRenderer.DrawText(g, "Todavía no hay favoritos: elige un color y guárdalo.", Sk.Desc, new Point(0, Px(10)), Sk.Muted);
            for (int i = 0; i < colors.Count; i++) Sk.Fill(g, Sk.Hex(colors[i]), CellAt(i), Px(7), Sk.Line);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            for (int i = 0; i < colors.Count; i++)
                if (CellAt(i).Contains(e.Location) && Picked != null) { Picked(colors[i], e.Button); return; }
        }
    }

    // Fila de opción: título y descripción a la izquierda, control a la derecha, separador abajo.
    class OptionRow : Control
    {
        public readonly string Title, Desc, Keywords;
        public Control Companion; // bloque que acompaña a la fila en la búsqueda (rueda de color, favoritos)
        readonly bool line;
        readonly int textW, top, titleH;
        public OptionRow(string title, string desc, Control value, int width, float k, bool line, string keywords)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            BackColor = Sk.Bg;
            Title = title;
            Desc = desc;
            Keywords = keywords ?? "";
            this.line = line;
            Width = width;
            textW = width - (value == null ? 0 : value.Width) - (int)(40 * k);
            top = (int)(16 * k);
            titleH = TextRenderer.MeasureText(title, Sk.RowTitle).Height;
            int descH = desc == null ? 0 : TextRenderer.MeasureText(desc, Sk.Desc, new Size(textW, 1000), TextFormatFlags.WordBreak).Height;
            Height = Math.Max(top * 2 + titleH + (int)(3 * k) + descH, value == null ? 0 : value.Height + top * 2);
            if (value != null)
            {
                value.Location = new Point(width - value.Width, (Height - value.Height) / 2);
                Controls.Add(value);
            }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            TextRenderer.DrawText(g, Title, Sk.RowTitle, new Point(0, top), Sk.Text);
            if (Desc != null) TextRenderer.DrawText(g, Desc, Sk.Desc, new Rectangle(0, top + titleH + 3, textW, Height), Sk.Muted, TextFormatFlags.WordBreak);
            if (line) using (var pen = new Pen(Sk.Line)) g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
        }
    }

    class TextBlock : Control
    {
        readonly Font font;
        readonly Color color;
        readonly int padTop;
        public TextBlock(string text, Font font, Color color, int width, int padTop, int padBottom)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            BackColor = Sk.Bg;
            Text = text;
            this.font = font;
            this.color = color;
            this.padTop = padTop;
            Size = new Size(width, padTop + TextRenderer.MeasureText(text, font).Height + padBottom);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            TextRenderer.DrawText(e.Graphics, Text, font, new Point(0, padTop), color);
        }
    }

    class DarkColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Sk.Ctrl; } }
        public override Color ImageMarginGradientBegin { get { return Sk.Ctrl; } }
        public override Color ImageMarginGradientMiddle { get { return Sk.Ctrl; } }
        public override Color ImageMarginGradientEnd { get { return Sk.Ctrl; } }
        public override Color MenuBorder { get { return Sk.Line; } }
        public override Color MenuItemBorder { get { return Sk.Hover; } }
        public override Color MenuItemSelected { get { return Sk.Hover; } }
        public override Color SeparatorDark { get { return Sk.Line; } }
    }

    class AjustesForm : Form
    {
        readonly WidgetForm host;
        readonly float k;
        readonly Panel side, content;
        readonly TextBox search;
        readonly List<NavItem> nav = new List<NavItem>();
        readonly List<List<Control>> pages = new List<List<Control>>();
        readonly List<OptionRow> rows = new List<OptionRow>();
        readonly string[] colorKeys = { "fg", "bg", "bar" };
        int page;
        bool syncing;
        string editKey = "bg", lastHex, fontKey;
        Segmented style, target;
        FlatButton theme, font;
        Slider opacity;
        Label opacityText, rgb;
        Toggle taskbar, pinned, minimized, startup, account, plan;
        ColorWheel wheel;
        BrightBar bright;
        Swatch preview;
        TextBox hex;
        SwatchStrip favs;
        ContextMenuStrip themeMenu;

        int Px(double v) { return (int)Math.Round(v * k); }
        int RowW { get { return content.ClientSize.Width - Px(96); } }

        public AjustesForm(WidgetForm host)
        {
            this.host = host;
            using (var g = CreateGraphics()) k = g.DpiX / 96f;
            Text = "Ajustes · Tokens Claude Code";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(Px(920), Px(640));
            BackColor = Sk.Bg;
            ForeColor = Sk.Text;
            Font = Sk.Body;
            Icon = host.AppIcon;
            TopMost = true;
            KeyPreview = true;

            content = new Panel { Location = new Point(Px(220), 0), Size = new Size(ClientSize.Width - Px(220), ClientSize.Height), AutoScroll = true, BackColor = Sk.Bg };
            side = new Panel { Location = Point.Empty, Size = new Size(Px(220), ClientSize.Height), BackColor = Sk.Side };
            Controls.Add(content);
            Controls.Add(side);
            search = BuildSide();
            BuildPages();
            SelectPage(0);
            Sync();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark = 1; // barra de título oscura (Windows 10 20H1+ / 11)
            if (Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4) != 0) Native.DwmSetWindowAttribute(Handle, 19, ref dark, 4);
        }

        // --- Barra lateral: búsqueda, páginas y pie con la marca ---
        TextBox BuildSide()
        {
            int w = side.Width - Px(32);
            var box = new Panel { Location = new Point(Px(16), Px(16)), Size = new Size(w, Px(38)), BackColor = Sk.Side };
            box.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                Sk.Fill(e.Graphics, Sk.Ctrl, new RectangleF(0.5f, 0.5f, box.Width - 1, box.Height - 1), Px(8), Sk.Line);
                TextRenderer.DrawText(e.Graphics, "", Sk.Glyph, new Rectangle(Px(10), 0, Px(20), box.Height), Sk.Muted, TextFormatFlags.VerticalCenter);
            };
            var tb = new TextBox { BorderStyle = BorderStyle.None, BackColor = Sk.Ctrl, ForeColor = Sk.Text, Font = Sk.Body, Location = new Point(Px(36), Px(10)), Width = w - Px(46) };
            box.Controls.Add(tb);
            tb.HandleCreated += (s, e) => Native.SendMessage(tb.Handle, 0x1501, (IntPtr)1, "Buscar"); // EM_SETCUEBANNER
            tb.TextChanged += (s, e) => ApplySearch();
            side.Controls.Add(box);

            int y = Px(70);
            string[][] groups = { new[] { "Preferencias" }, new[] { "Privacidad" } };
            var items = new[] { Tuple.Create("Apariencia", "", 0), Tuple.Create("Colores", "", 0), Tuple.Create("Ventana", "", 0), Tuple.Create("Permisos", "", 1) };
            int lastGroup = -1;
            for (int i = 0; i < items.Length; i++)
            {
                if (items[i].Item3 != lastGroup)
                {
                    lastGroup = items[i].Item3;
                    if (i > 0) y += Px(10);
                    var gl = new Label { Text = groups[lastGroup][0], ForeColor = Sk.Muted, Font = Sk.Small, AutoSize = true, Location = new Point(Px(20), y), BackColor = Sk.Side };
                    side.Controls.Add(gl);
                    y += Px(26);
                }
                var item = new NavItem(items[i].Item1, items[i].Item2, k, w) { Location = new Point(Px(16), y), Tag = i };
                item.Click += (s, e) => { search.Text = ""; SelectPage((int)((Control)s).Tag); };
                nav.Add(item);
                side.Controls.Add(item);
                y += Px(40);
            }

            var close = new FlatButton("Cerrar", k, w, null) { BackColor = Sk.Side, Location = new Point(Px(16), side.Height - Px(56)) };
            close.Click += (s, e) => Close();
            side.Controls.Add(close);
            side.Controls.Add(new Label { Text = "Tokens Claude Code", ForeColor = Sk.Muted, Font = Sk.Small, AutoSize = true, BackColor = Sk.Side, Location = new Point(Px(20), side.Height - Px(82)) });
            return tb;
        }

        OptionRow Row(List<Control> pageBlocks, string title, string desc, Control value, bool line = true, string keywords = null)
        {
            var r = new OptionRow(title, desc, value, RowW, k, line, keywords);
            pageBlocks.Add(r);
            rows.Add(r);
            return r;
        }
        void Head(List<Control> blocks, string text) { blocks.Add(new TextBlock(text, Sk.Title, Sk.Text, RowW, Px(4), Px(14))); }
        void Group(List<Control> blocks, string text) { blocks.Add(new TextBlock(text, Sk.Group, Sk.Text, RowW, Px(26), Px(2))); }
        Panel Holder(int w, int h) { return new Panel { Size = new Size(w, h), BackColor = Sk.Bg }; }

        void BuildPages()
        {
            // Apariencia
            var p = new List<Control>();
            Head(p, "Apariencia");
            style = new Segmented(new[] { "Moderno", "Clásico" }, k, Px(96));
            style.Changed += (s, e) => { if (!syncing) host.Change(x => x.Style = style.Selected == 1 ? "clasico" : "moderno"); };
            Row(p, "Estilo", "Moderno: una línea por periodo con barra contra tu promedio. Clásico: tabla con el output.", style);
            theme = new FlatButton("", k, Px(240), null) { Dropdown = true };
            themeMenu = new ContextMenuStrip { Renderer = new ToolStripProfessionalRenderer(new DarkColors()), ShowImageMargin = false, Font = Sk.Body };
            foreach (var t in Themes.All)
            {
                var name = t.Key;
                var item = themeMenu.Items.Add(name);
                item.ForeColor = Sk.Text;
                item.Click += (s, e) => host.Change(x => x.SetTheme(name));
            }
            theme.Click += (s, e) => { themeMenu.MinimumSize = new Size(theme.Width, 0); themeMenu.Show(theme, new Point(0, theme.Height + Px(4))); };
            Row(p, "Tema", "Colores del widget. Si cambias un color a mano, el tema pasa a Personalizado.", theme);
            font = new FlatButton("", k, Px(240), "") { Dropdown = true };
            font.Click += (s, e) => PickFont();
            Row(p, "Fuente", "Familia y tamaño del texto del widget. Una monoespaciada alinea mejor las columnas.", font, true, "letra tipografia");
            var op = Holder(Px(240), Px(26));
            opacity = new Slider(k, Px(180));
            opacityText = new Label { AutoSize = false, Size = new Size(Px(56), Px(26)), Location = new Point(Px(184), 0), ForeColor = Sk.Text, BackColor = Sk.Bg, TextAlign = ContentAlignment.MiddleRight };
            opacity.Changed += (s, e) =>
            {
                opacityText.Text = opacity.Value * 10 + " %";
                if (!syncing) host.Change(x => x.Opacity = Math.Round(1 - opacity.Value / 10.0, 1));
            };
            op.Controls.Add(opacity);
            op.Controls.Add(opacityText);
            Row(p, "Transparencia", "Deja ver lo que hay detrás del widget.", op, true, "opacidad");
            Group(p, "Restablecer");
            var reset = new FlatButton("Restablecer", k, Px(150), "");
            reset.Click += (s, e) => host.ResetLook();
            Row(p, "Restablecer apariencia", "Vuelve al estilo y al tema por defecto. No toca fijar, minimizar ni tus favoritos.", reset, false);
            pages.Add(p);

            // Colores
            p = new List<Control>();
            Head(p, "Colores");
            target = new Segmented(new[] { "Texto", "Fondo", "Barras" }, k, Px(100)) { Dots = new Color[3] };
            target.Changed += (s, e) => { editKey = colorKeys[target.Selected]; lastHex = null; Sync(); };
            var editRow = Row(p, "Color que editas", "Tono y saturación en la rueda, brillo en la barra. Un color propio deja el tema como Personalizado.", target, true, "texto fondo barras rueda hex rgb");
            editRow.Companion = BuildEditor();
            p.Add(editRow.Companion);
            var save = new FlatButton("Guardar color", k, Px(170), "");
            save.Click += (s, e) =>
            {
                var hexv = host.Settings.Colors[editKey];
                if (!host.Settings.Favorites.Contains(hexv)) host.Change(x => { x.Favorites.Add(hexv); if (x.Favorites.Count > 24) x.Favorites.RemoveAt(0); });
            };
            var favRow = Row(p, "Favoritos", "Clic aplica el favorito al color que editas; clic derecho lo quita. Hasta 24.", save, false, "guardar");
            favs = new SwatchStrip(k, RowW);
            favs.Picked += (hexv, button) =>
            {
                if (button == MouseButtons.Right) host.Change(x => x.Favorites.Remove(hexv));
                else host.Change(x => x.SetColor(editKey, hexv));
            };
            favRow.Companion = favs;
            p.Add(favs);
            pages.Add(p);

            // Ventana
            p = new List<Control>();
            Head(p, "Ventana");
            taskbar = new Toggle(k);
            taskbar.Changed += (s, e) => { if (!syncing) host.Change(x => x.Taskbar = taskbar.Checked); };
            Row(p, "Mostrar en la barra de tareas", "Una tira junto al reloj con el plan de 5 horas y el semanal (o el uso de hoy). Al pasar el mouse muestra el widget; un clic lo deja abierto; clic derecho abre el menú.", taskbar, true, "taskbar barra reloj bandeja");
            pinned = new Toggle(k);
            pinned.Changed += (s, e) => { if (!syncing) host.Change(x => x.Pinned = pinned.Checked); };
            Row(p, "Fijar encima de otras ventanas", "El widget queda sobre las demás ventanas. Para ocultarlo en la bandeja hay que soltarlo.", pinned);
            minimized = new Toggle(k);
            minimized.Changed += (s, e) => { if (!syncing) host.Change(x => x.Minimized = minimized.Checked); };
            Row(p, "Mostrar minimizado", "Una sola línea con el plan de 5 horas y el semanal, o el total de hoy.", minimized, false);
            Group(p, "Inicio");
            startup = new Toggle(k);
            startup.Changed += (s, e) => { if (!syncing) Startup.Enabled = startup.Checked; };
            Row(p, "Abrir al iniciar sesión", "Abre el widget al entrar a Windows y lo aprueba en Aplicaciones de inicio. Si lo dejaste oculto, arranca en la bandeja.", startup, false, "arranque windows");
            pages.Add(p);

            // Permisos
            p = new List<Control>();
            Head(p, "Permisos");
            var usage = new Toggle(k) { Checked = true, Enabled = false };
            Row(p, "Uso de tokens de este PC", "Necesario. Solo lee contadores de tokens y fechas; el contenido de tus conversaciones se descarta.", usage);
            account = new Toggle(k);
            account.Changed += (s, e) => { if (!syncing) host.SetConsent(account.Checked, plan.Checked); };
            Row(p, "Mostrar mi cuenta", "Email y organización de la cuenta de Claude conectada en este equipo.", account, true, "email");
            plan = new Toggle(k);
            plan.Changed += (s, e) =>
            {
                if (syncing) return;
                if (plan.Checked && MessageBox.Show(this, Consent.NoticePlan + "\n\n¿Permitir?", "Tokens Claude Code", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    syncing = true; plan.Checked = false; syncing = false;
                    return;
                }
                host.SetConsent(account.Checked, plan.Checked);
            };
            Row(p, "Límites reales del plan", "Usa el token de sesión de Claude Code solo en memoria para consultar api.anthropic.com, igual que /usage.", plan, false, "token limite");
            Group(p, "Zona de riesgo");
            var revoke = new FlatButton("Revocar", k, Px(130), "") { Danger = true };
            revoke.Click += (s, e) =>
            {
                if (MessageBox.Show(this, "¿Revocar todos los permisos? El clon se cerrará y al abrirlo de nuevo te volverá a preguntar.", "Tokens Claude Code", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes) host.Revoke();
            };
            Row(p, "Revocar todos los permisos", "Borra permisos y cachés del clon y lo cierra. Al abrirlo de nuevo te volverá a preguntar.", revoke, false);
            pages.Add(p);
        }

        // Rueda, barra de brillo, muestra del resultado, código hex editable y RGB.
        Control BuildEditor()
        {
            int size = Px(220);
            var box = Holder(RowW, size + Px(78));
            wheel = new ColorWheel(k, size) { Location = new Point(0, Px(6)) };
            bright = new BrightBar(k, size) { Location = new Point(size + Px(40), Px(16)) };
            preview = new Swatch(k, new Size(Px(56), size - Px(8))) { Location = new Point(size + Px(82), Px(20)) };
            wheel.Changed += (s, e) => ApplyEditor();
            bright.Changed += (s, e) => ApplyEditor();
            var hexLabel = new Label { Text = "Hex", ForeColor = Sk.Muted, AutoSize = true, BackColor = Sk.Bg, Location = new Point(0, size + Px(40)) };
            var field = new Panel { Location = new Point(Px(40), size + Px(30)), Size = new Size(Px(120), Px(36)), BackColor = Sk.Bg };
            field.Paint += (s, e) => { e.Graphics.SmoothingMode = SmoothingMode.AntiAlias; Sk.Fill(e.Graphics, Sk.Ctrl, new RectangleF(0.5f, 0.5f, field.Width - 1, field.Height - 1), Px(8), Sk.Line); };
            hex = new TextBox { BorderStyle = BorderStyle.None, BackColor = Sk.Ctrl, ForeColor = Sk.Text, Font = Sk.Mono, CharacterCasing = CharacterCasing.Upper, MaxLength = 7, Location = new Point(Px(12), Px(9)), Width = Px(96) };
            hex.Leave += (s, e) => ApplyHex();
            hex.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ApplyHex(); } };
            field.Controls.Add(hex);
            var rgbLabel = new Label { Text = "RGB", ForeColor = Sk.Muted, AutoSize = true, BackColor = Sk.Bg, Location = new Point(Px(184), size + Px(40)) };
            rgb = new Label { AutoSize = true, ForeColor = Sk.Text, Font = Sk.Mono, BackColor = Sk.Bg, Location = new Point(Px(222), size + Px(39)) };
            box.Controls.AddRange(new Control[] { wheel, bright, preview, hexLabel, field, rgbLabel, rgb });
            return box;
        }
        void ApplyEditor()
        {
            bright.H = wheel.H;
            bright.S = wheel.S;
            bright.Invalidate();
            var hexv = ColorMath.Hex(ColorMath.FromHsv(wheel.H, wheel.S, bright.V));
            lastHex = hexv; // así Sync no reubica la rueda que el usuario está moviendo
            host.Change(x => x.SetColor(editKey, hexv));
        }
        void ApplyHex()
        {
            var v = hex.Text.Trim();
            if (!v.StartsWith("#")) v = "#" + v;
            if (Settings.IsHex(v)) { if (v != host.Settings.Colors[editKey]) host.Change(x => x.SetColor(editKey, v)); }
            else Sync();
        }
        void PickFont()
        {
            using (var dlg = new FontDialog { Font = new Font(host.Settings.Font, host.Settings.FontSize), ShowEffects = false, FontMustExist = true })
            {
                try
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                        host.Change(x => { x.Font = dlg.Font.Name; x.FontSize = (float)Math.Round(dlg.Font.SizeInPoints); });
                }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "Tokens Claude Code"); }
            }
        }

        // --- Páginas y búsqueda ---
        public void SelectPage(int i)
        {
            page = i;
            for (int n = 0; n < nav.Count; n++) { nav[n].Active = n == i && search.Text.Length == 0; nav[n].Invalidate(); }
            ShowBlocks(pages[i]);
        }
        void ShowBlocks(List<Control> blocks)
        {
            content.SuspendLayout();
            content.AutoScrollPosition = Point.Empty;
            content.Controls.Clear(); // no se destruyen: cada bloque se reutiliza entre páginas y búsqueda
            foreach (var b in blocks) content.Controls.Add(b);
            Reflow();
            content.ResumeLayout();
        }
        void Reflow()
        {
            int y = Px(28) + content.AutoScrollPosition.Y;
            foreach (Control b in content.Controls)
            {
                if (b.Tag as string == "spacer") continue;
                b.Location = new Point(Px(48), y);
                y += b.Height;
            }
            var spacer = content.Controls.Cast<Control>().FirstOrDefault(c => c.Tag as string == "spacer");
            if (spacer == null) { spacer = new Panel { Size = new Size(1, Px(24)), Tag = "spacer", BackColor = Sk.Bg }; content.Controls.Add(spacer); }
            spacer.Location = new Point(Px(48), y);
        }
        static string Fold(string s)
        {
            var sb = new StringBuilder();
            foreach (var ch in (s ?? "").ToLowerInvariant().Normalize(NormalizationForm.FormD))
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
            return sb.ToString();
        }
        // Filtra las opciones de todas las páginas, sin distinguir mayúsculas ni tildes.
        void ApplySearch()
        {
            var q = Fold(search.Text.Trim());
            if (q.Length == 0) { SelectPage(page); return; }
            foreach (var n in nav) { n.Active = false; n.Invalidate(); }
            var blocks = new List<Control> { new TextBlock("Resultados", Sk.Title, Sk.Text, RowW, Px(4), Px(14)) };
            foreach (var r in rows.Where(r => Fold(r.Title + " " + r.Desc + " " + r.Keywords).Contains(q)))
            {
                blocks.Add(r);
                if (r.Companion != null) blocks.Add(r.Companion);
            }
            if (blocks.Count == 1) blocks.Add(new TextBlock("Sin resultados para «" + search.Text.Trim() + "».", Sk.Body, Sk.Muted, RowW, Px(8), 0));
            ShowBlocks(blocks);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { if (search.Text.Length > 0) search.Text = ""; else Close(); e.Handled = true; }
            base.OnKeyDown(e);
        }

        // Refleja el estado actual sin disparar eventos. Barato: no recrea controles.
        public void Sync()
        {
            syncing = true;
            try
            {
                var s = host.Settings;
                style.Selected = s.Style == "clasico" ? 1 : 0;
                theme.Text = s.Theme ?? "Personalizado";
                theme.Invalidate();
                var key = s.Font + "|" + s.FontSize;
                if (key != fontKey)
                {
                    fontKey = key;
                    font.Text = s.Font + " · " + s.FontSize.ToString(CultureInfo.InvariantCulture) + " pt";
                    var old = font.Font;
                    font.Font = new Font(s.Font, 10);
                    if (old != Sk.Body) old.Dispose();
                }
                opacity.Value = Math.Max(0, Math.Min(7, (int)Math.Round((1 - s.Opacity) * 10)));
                opacityText.Text = opacity.Value * 10 + " %";
                for (int i = 0; i < 3; i++) target.Dots[i] = s.Get(colorKeys[i]);
                target.Selected = Array.IndexOf(colorKeys, editKey);
                target.Invalidate();
                var cur = s.Colors[editKey];
                if (cur != lastHex)
                {
                    // El color cambió por fuera de la rueda (tema, favorito, código): la rueda se reubica en él.
                    double h, sat, v;
                    ColorMath.ToHsv(Sk.Hex(cur), out h, out sat, out v);
                    wheel.H = h; wheel.S = sat; bright.H = h; bright.S = sat; bright.V = v;
                    wheel.Invalidate();
                    bright.Invalidate();
                    lastHex = cur;
                }
                preview.Color_ = Sk.Hex(cur);
                preview.Invalidate();
                if (!hex.Focused) hex.Text = cur;
                var c = Sk.Hex(cur);
                rgb.Text = c.R + ", " + c.G + ", " + c.B;
                if (favs.SetColors(s.Favorites) && content.Controls.Contains(favs)) Reflow();
                taskbar.Checked = s.Taskbar;
                pinned.Checked = s.Pinned;
                minimized.Checked = s.Minimized;
                startup.Checked = Startup.Enabled;
                account.Checked = host.Consent.Account;
                plan.Checked = host.Consent.Plan;
            }
            finally { syncing = false; }
        }
    }
}
