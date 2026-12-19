// Modo barra de tareas: una tira junto al reloj con el plan de 5 horas y el semanal (o el uso de hoy),
// y el widget de siempre como tarjeta al pasar el mouse. Misma técnica que BatteryHub (reimplementada, sin su código):
// una ventana con transparencia por píxel, dueña la barra (Shell_TrayWnd), a la izquierda del área de notificación
// (TrayNotifyWnd). Se revisa cada 250 ms: sigue a la barra, se oculta con apps a pantalla completa o la barra
// escondida, y se vuelve a crear si Explorer se reinicia. Si no encuentra dónde ponerse, vuelve el ícono de la bandeja.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TokensWidget
{
    static class Bar
    {
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int Cx, Cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct BLEND { public byte Op, Flags, Alpha, Format; }
        [StructLayout(LayoutKind.Sequential)] public struct TRACKMOUSEEVENT { public int Size; public uint Flags; public IntPtr Hwnd; public uint HoverTime; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string s);
        [DllImport("user32.dll")] public static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT e);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref POINT pt, ref SIZE size, IntPtr src, ref POINT srcPt, int key, ref BLEND blend, int flags);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
        [DllImport("shell32.dll")] public static extern int SHQueryUserNotificationState(out int state);

        public static readonly IntPtr Topmost = new IntPtr(-1), NoTopmost = new IntPtr(-2);
        public const uint NoSize = 0x1, NoMove = 0x2, NoActivate = 0x10, ShowWin = 0x40;

        public static Rectangle Rect(IntPtr h)
        {
            RECT r;
            return GetWindowRect(h, out r) ? Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom) : Rectangle.Empty;
        }
        public static string Class(IntPtr h)
        {
            var sb = new StringBuilder(64);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }
        public static void SetTopmost(IntPtr h, bool on) { SetWindowPos(h, on ? Topmost : NoTopmost, 0, 0, 0, 0, NoMove | NoSize | NoActivate); }
    }

    // La tira de la barra de tareas. No toma el foco: clic izquierdo, derecho y paso del mouse se avisan al widget.
    class TaskbarStrip : NativeWindow
    {
        const int WS_POPUP = unchecked((int)0x80000000);
        const int WS_EX_LAYERED = 0x80000, WS_EX_TOOLWINDOW = 0x80, WS_EX_TOPMOST = 0x8, WS_EX_NOACTIVATE = 0x08000000;
        const int WM_MOUSEACTIVATE = 0x21, WM_SETTINGCHANGE = 0x1A, WM_DISPLAYCHANGE = 0x7E, WM_MOUSEMOVE = 0x200;
        const int WM_LBUTTONUP = 0x202, WM_RBUTTONUP = 0x205, WM_MOUSELEAVE = 0x2A3, WM_DPICHANGED = 0x2E0;
        const int FailTicksBeforeTray = 12; // 3 s sin poder ubicarse: vuelve el ícono de la bandeja
        static readonly uint TaskbarCreated = Bar.RegisterWindowMessage("TaskbarCreated");

        readonly WidgetForm host;
        readonly Timer timer = new Timer { Interval = 250 };
        IntPtr taskbar;
        View view;
        bool enabled, shown, hovered, dark, dirty = true, available = true;
        int failTicks;
        Rectangle bounds, barRect;

        public event Action Clicked, RightClicked, HoverStarted, AvailabilityChanged;

        public TaskbarStrip(WidgetForm host)
        {
            this.host = host;
            timer.Tick += (s, e) => Tick();
            dark = ReadDark();
        }

        public bool Shown { get { return shown; } }
        // Disponible: la barra y el área de notificación están donde se esperan (aunque esté oculta por pantalla completa).
        public bool Available { get { return !enabled || available; } }
        public Rectangle Bounds { get { return bounds; } }
        public Rectangle TaskbarRect { get { return barRect; } }

        public void Enable()
        {
            if (enabled) return;
            enabled = true;
            failTicks = 0;
            dirty = true;
            timer.Start();
            Tick();
        }
        public void Disable()
        {
            enabled = false;
            timer.Stop();
            if (Handle != IntPtr.Zero) DestroyHandle();
            shown = hovered = false;
            SetAvailable(true);
        }
        public void SetView(View v)
        {
            view = v;
            dirty = true;
            if (enabled && shown) Render(bounds.Location);
        }
        public bool ContainsCursor() { return shown && bounds.Contains(Cursor.Position); }

        static bool ReadDark()
        {
            // La barra sigue el modo de Windows (no el de las apps): 0 = oscuro.
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    var v = k == null ? null : k.GetValue("SystemUsesLightTheme");
                    return !(v is int) || (int)v == 0;
                }
            }
            catch { return true; }
        }

        void SetAvailable(bool value)
        {
            if (available == value) return;
            available = value;
            if (AvailabilityChanged != null) AvailabilityChanged();
        }

        void Hide()
        {
            if (!shown) return;
            if (Handle != IntPtr.Zero) Bar.ShowWindow(Handle, 0);
            shown = hovered = false;
        }

        void Recreate(IntPtr bar)
        {
            if (Handle != IntPtr.Zero) DestroyHandle();
            // WS_POPUP con la barra como dueña: siempre queda encima de ella, sin ser hija de otro proceso.
            CreateHandle(new CreateParams
            {
                Caption = "Tokens Claude Code · barra",
                Parent = bar,
                Style = WS_POPUP,
                ExStyle = WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE,
            });
            taskbar = bar;
            shown = false;
            dirty = true;
        }

        void Tick()
        {
            if (!enabled) return;
            var bar = Bar.FindWindow("Shell_TrayWnd", null);
            Rectangle br = bar == IntPtr.Zero ? Rectangle.Empty : Bar.Rect(bar);
            Rectangle tray = Rectangle.Empty;
            if (bar != IntPtr.Zero)
            {
                var t = Bar.FindWindowEx(bar, IntPtr.Zero, "TrayNotifyWnd", null);
                if (t != IntPtr.Zero && Bar.IsWindowVisible(t)) tray = Bar.Rect(t);
            }
            bool vertical = br.Height > br.Width;
            bool trayOk = !tray.IsEmpty && br.IntersectsWith(tray) && (vertical ? tray.Top > br.Top : tray.Left > br.Left);
            if (!trayOk)
            {
                Hide();
                if (++failTicks >= FailTicksBeforeTray) SetAvailable(false);
                return;
            }
            failTicks = 0;
            SetAvailable(true);
            if (Handle == IntPtr.Zero || bar != taskbar) Recreate(bar);
            if (br != barRect) { barRect = br; dirty = true; }

            if (!Bar.IsWindowVisible(bar) || SlidAway(br) || Fullscreen(br)) { Hide(); return; }

            var size = Measure(vertical);
            int gap = Px(4);
            var at = vertical
                ? new Point(br.Left + (br.Width - size.Width) / 2, tray.Top - size.Height - gap)
                : new Point(tray.Left - size.Width - gap, br.Top + (br.Height - size.Height) / 2);
            if (dirty || !shown || at != bounds.Location || size != bounds.Size)
            {
                Render(at);
                if (!shown)
                {
                    Bar.SetWindowPos(Handle, Bar.Topmost, 0, 0, 0, 0, Bar.NoMove | Bar.NoSize | Bar.NoActivate | Bar.ShowWin);
                    shown = true;
                }
            }
        }

        // Barra que se oculta sola: mientras no está entera en pantalla, la tira no se muestra.
        static bool SlidAway(Rectangle br)
        {
            var screen = Screen.FromRectangle(br).Bounds;
            var vis = Rectangle.Intersect(br, screen);
            return vis.Width < br.Width - 2 || vis.Height < br.Height - 2;
        }

        // App a pantalla completa en el monitor de la barra (video, juego, presentación): la tira se aparta.
        bool Fullscreen(Rectangle br)
        {
            int state;
            if (Bar.SHQueryUserNotificationState(out state) == 0 && (state == 3 || state == 4)) return true; // D3D a pantalla completa, modo presentación
            var fg = Bar.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == host.Handle) return false;
            var cls = Bar.Class(fg);
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return false;
            var r = Bar.Rect(fg);
            var screen = Screen.FromRectangle(br).Bounds;
            return r.Contains(screen);
        }

        int Px(double v) { return (int)Math.Round(v * host.DpiScale); }

        // --- Dibujo ---
        static readonly string FontFamilyName = PickFamily();
        static string PickFamily()
        {
            using (var ff = new InstalledFontCollection())
            {
                var names = new HashSet<string>();
                foreach (var f in ff.Families) names.Add(f.Name);
                foreach (var name in new[] { "Segoe UI Variable Text", "Segoe UI" }) if (names.Contains(name)) return name;
            }
            return SystemFonts.MessageBoxFont.FontFamily.Name;
        }

        List<Line> Lines()
        {
            return view != null && view.Strip != null && view.Strip.Count > 0 ? view.Strip : new List<Line> { new Line { Label = "Claude", Pct = "…" } };
        }

        // El tamaño solo cambia con los datos, la barra o el DPI (dirty): el Tick de cada 250 ms no vuelve a medir texto.
        Size measured;
        Size Measure(bool vertical)
        {
            if (!dirty && !measured.IsEmpty) return measured;
            using (var bmp = new Bitmap(1, 1))
            using (var g = Graphics.FromImage(bmp))
                return measured = Layout(g, vertical, null);
        }

        // Tiempo que queda de la sesión de 5 h (ej. "4h 29m"), a la izquierda; sin plan no hay.
        string Time() { return view == null || string.IsNullOrEmpty(view.StripTime) ? null : view.StripTime; }

        // Mide y dibuja con el mismo código (g de medición si target es null).
        Size Layout(Graphics g, bool vertical, Graphics target)
        {
            int barH = barRect.IsEmpty ? Px(48) : (vertical ? barRect.Width : barRect.Height);
            int pad = Px(8), rowH = Px(16), meterW = Px(28), meterH = Math.Max(3, Px(4)), sep = Px(10);
            var lines = Lines();
            var time = Time();
            using (var f = new Font(FontFamilyName, 12f * host.DpiScale, GraphicsUnit.Pixel))
            using (var fb = new Font(FontFamilyName, 12f * host.DpiScale, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                var fmt = StringFormat.GenericTypographic;
                float labelW = 0, valueW = g.MeasureString("100%", fb, PointF.Empty, fmt).Width;
                foreach (var l in lines)
                {
                    labelW = Math.Max(labelW, g.MeasureString(l.Label ?? "", f, PointF.Empty, fmt).Width);
                    valueW = Math.Max(valueW, g.MeasureString(l.Pct ?? "", fb, PointF.Empty, fmt).Width);
                }
                int lw = (int)Math.Ceiling(labelW), vw = (int)Math.Ceiling(valueW);
                int tw = time == null ? 0 : (int)Math.Ceiling(g.MeasureString(time, fb, PointF.Empty, fmt).Width);
                Size size;
                if (vertical)
                {
                    // Barra vertical: columna con el tiempo de la sesión arriba y una línea por periodo, sin medidores.
                    int w = Math.Min(barH - Px(4), Math.Max(tw, Math.Max(lw, vw)) + 2 * Px(4));
                    size = new Size(Math.Max(Px(24), w), pad + (time == null ? 0 : rowH + Px(4)) + lines.Count * 2 * rowH + pad / 2);
                }
                else
                    size = new Size(pad + (time == null ? 0 : tw + sep) + lw + Px(6) + meterW + Px(6) + vw + pad, barH);
                if (target == null) return size;

                Color fg = dark ? Color.White : Color.FromArgb(0x1C, 0x1C, 0x1C);
                Color dim = dark ? Color.FromArgb(0xC0, 255, 255, 255) : Color.FromArgb(0xB0, 0, 0, 0);
                Color track = dark ? Color.FromArgb(0x50, 255, 255, 255) : Color.FromArgb(0x38, 0, 0, 0);
                target.SmoothingMode = SmoothingMode.AntiAlias;
                target.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                if (hovered)
                    using (var hb = new SolidBrush(dark ? Color.FromArgb(0x1C, 255, 255, 255) : Color.FromArgb(0x14, 0, 0, 0)))
                    using (var path = Round(new Rectangle(0, Px(4), size.Width, size.Height - Px(8)), Px(4)))
                        target.FillPath(hb, path);

                using (var fgB = new SolidBrush(fg))
                using (var dimB = new SolidBrush(dim))
                {
                    if (vertical)
                    {
                        var center = new StringFormat(fmt) { Alignment = StringAlignment.Center };
                        int y = pad;
                        if (time != null)
                        {
                            target.DrawString(time, fb, fgB, new RectangleF(0, y, size.Width, rowH), center);
                            y += rowH + Px(4);
                        }
                        foreach (var l in lines)
                        {
                            target.DrawString(l.Label ?? "", f, dimB, new RectangleF(0, y, size.Width, rowH), center);
                            using (var vb = new SolidBrush(LevelColor(l.Level, fg)))
                                target.DrawString(l.Pct ?? "", fb, vb, new RectangleF(0, y + rowH, size.Width, rowH), center);
                            y += 2 * rowH;
                        }
                        return size;
                    }
                    int x0 = pad;
                    int top = (size.Height - lines.Count * rowH) / 2;
                    if (time != null)
                    {
                        // El tiempo centrado en alto, y una raya fina que lo separa de los periodos.
                        target.DrawString(time, fb, fgB, pad, (size.Height - fb.GetHeight(target)) / 2, fmt);
                        using (var sp = new Pen(track, Math.Max(1, Px(1))))
                            target.DrawLine(sp, pad + tw + sep / 2, top + Px(2), pad + tw + sep / 2, top + lines.Count * rowH - Px(2));
                        x0 += tw + sep;
                    }
                    var right = new StringFormat(fmt) { Alignment = StringAlignment.Far };
                    for (int i = 0; i < lines.Count; i++)
                    {
                        var l = lines[i];
                        int y = top + i * rowH;
                        float textY = y + (rowH - f.GetHeight(target)) / 2;
                        target.DrawString(l.Label ?? "", f, dimB, x0, textY, fmt);
                        int mx = x0 + lw + Px(6), my = y + (rowH - meterH) / 2;
                        using (var tb = new SolidBrush(track))
                        using (var p = Round(new Rectangle(mx, my, meterW, meterH), meterH / 2)) target.FillPath(tb, p);
                        int fillW = (int)Math.Round(meterW * Math.Max(0, Math.Min(1, l.Fill)));
                        var levelColor = LevelColor(l.Level, fg);
                        if (fillW > 0)
                            using (var lb = new SolidBrush(levelColor))
                            using (var p = Round(new Rectangle(mx, my, Math.Max(fillW, meterH), meterH), meterH / 2)) target.FillPath(lb, p);
                        using (var vb = new SolidBrush(levelColor))
                            target.DrawString(l.Pct ?? "", fb, vb, new RectangleF(mx + meterW + Px(6), textY, vw + 1, rowH), right);
                    }
                }
                return size;
            }
        }

        // Colores de nivel tipo Windows 11, legibles sobre la barra clara u oscura.
        Color LevelColor(string level, Color fg)
        {
            if (level == "ok") return dark ? Color.FromArgb(0x6C, 0xCB, 0x5F) : Color.FromArgb(0x0F, 0x7B, 0x0F);
            if (level == "warn") return dark ? Color.FromArgb(0xFC, 0xE1, 0x00) : Color.FromArgb(0x9D, 0x5D, 0x00);
            if (level == "bad") return dark ? Color.FromArgb(0xFF, 0x99, 0xA4) : Color.FromArgb(0xC4, 0x2B, 0x1C);
            return fg;
        }

        static GraphicsPath Round(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            int d = Math.Max(1, Math.Min(2 * radius, Math.Min(r.Width, r.Height)));
            p.AddArc(r.Left, r.Top, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        void Render(Point at)
        {
            if (Handle == IntPtr.Zero) return;
            bool vertical = barRect.Height > barRect.Width;
            var size = Measure(vertical);
            using (var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.FromArgb(1, 0, 0, 0)); // casi transparente: así toda la tira recibe el mouse
                    Layout(g, vertical, g);
                }
                var screen = Bar.GetDC(IntPtr.Zero);
                var mem = Bar.CreateCompatibleDC(screen);
                var hbmp = bmp.GetHbitmap(Color.FromArgb(0)); // conserva el alfa (premultiplicado)
                var old = Bar.SelectObject(mem, hbmp);
                try
                {
                    var pt = new Bar.POINT { X = at.X, Y = at.Y };
                    var sz = new Bar.SIZE { Cx = size.Width, Cy = size.Height };
                    var src = new Bar.POINT();
                    var blend = new Bar.BLEND { Op = 0, Flags = 0, Alpha = 255, Format = 1 }; // AC_SRC_OVER, AC_SRC_ALPHA
                    Bar.UpdateLayeredWindow(Handle, screen, ref pt, ref sz, mem, ref src, 0, ref blend, 2); // ULW_ALPHA
                }
                finally
                {
                    Bar.SelectObject(mem, old);
                    Bar.DeleteObject(hbmp);
                    Bar.DeleteDC(mem);
                    Bar.ReleaseDC(IntPtr.Zero, screen);
                }
            }
            bounds = new Rectangle(at, size);
            dirty = false;
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case WM_MOUSEACTIVATE:
                    m.Result = (IntPtr)3; // MA_NOACTIVATE: un clic no le quita el foco a la app en uso
                    return;
                case WM_MOUSEMOVE:
                    if (!hovered)
                    {
                        hovered = true;
                        var tme = new Bar.TRACKMOUSEEVENT { Size = Marshal.SizeOf(typeof(Bar.TRACKMOUSEEVENT)), Flags = 2, Hwnd = Handle }; // TME_LEAVE
                        Bar.TrackMouseEvent(ref tme);
                        Render(bounds.Location);
                        if (HoverStarted != null) HoverStarted();
                    }
                    break;
                case WM_MOUSELEAVE:
                    hovered = false;
                    if (shown) Render(bounds.Location);
                    break;
                case WM_LBUTTONUP:
                    if (Clicked != null) Clicked();
                    return;
                case WM_RBUTTONUP:
                    if (RightClicked != null) RightClicked();
                    return;
                case WM_SETTINGCHANGE:
                    dark = ReadDark();
                    dirty = true;
                    break;
                case WM_DISPLAYCHANGE:
                case WM_DPICHANGED:
                    dirty = true;
                    break;
            }
            // Explorer se reinició: la barra es otra ventana; el próximo Tick crea la tira de nuevo sobre ella.
            if (TaskbarCreated != 0 && m.Msg == (int)TaskbarCreated) { taskbar = IntPtr.Zero; dirty = true; }
            base.WndProc(ref m);
        }
    }

    // El widget como tarjeta de la tira: aparece al pasar el mouse, un clic la deja abierta y se cierra al hacer clic afuera.
    partial class WidgetForm
    {
        TaskbarStrip strip;
        readonly System.Windows.Forms.Timer cardTimer = new System.Windows.Forms.Timer { Interval = 100 };
        bool cardOpen, cardStuck, modeTaskbar;
        int hoverWait, leaveTicks;

        bool CardMode { get { return Settings.Taskbar; } }
        public float DpiScale { get { return scale; } }
        protected override bool ShowWithoutActivation { get { return Settings != null && Settings.Taskbar; } }

        void SetupTaskbar(ContextMenuStrip menu)
        {
            strip = new TaskbarStrip(this);
            strip.Clicked += () => { if (cardOpen && cardStuck) HideCard(); else ShowCard(true); };
            strip.RightClicked += () =>
            {
                HideCard();
                Native.SetForegroundWindow(Handle); // sin esto el menú no se cierra al hacer clic afuera
                menu.Show(Cursor.Position);
            };
            strip.HoverStarted += () => { if (!cardOpen) { hoverWait = 4; cardTimer.Start(); } };
            strip.AvailabilityChanged += UpdateTray;
            cardTimer.Tick += (s, e) => CardTick();
            Deactivate += (s, e) => { if (CardMode && cardStuck) HideCard(); };
            strip.SetView(view);
            if (Settings.Taskbar) { modeTaskbar = true; strip.Enable(); }
            UpdateTray();
        }

        // Cambio entre flotante y barra de tareas (desde el menú o Ajustes).
        void ApplyMode()
        {
            if (strip == null) return;
            if (Settings.Taskbar)
            {
                if (!modeTaskbar) { modeTaskbar = true; strip.Enable(); }
                if (!cardOpen) Visible = false;
            }
            else
            {
                if (modeTaskbar)
                {
                    modeTaskbar = false;
                    cardOpen = cardStuck = false;
                    cardTimer.Stop();
                    strip.Disable();
                    var wa = Screen.PrimaryScreen.WorkingArea;
                    Location = new Point(wa.Right - Width - 16, wa.Bottom - Height - 16);
                    if (IsHandleCreated) Bar.SetTopmost(Handle, Settings.Pinned);
                }
                Visible = !Settings.Hidden;
            }
            UpdateTray();
        }

        void UpdateTray() { tray.Visible = strip == null || !Settings.Taskbar || !strip.Available; }

        void CardTick()
        {
            var p = Cursor.Position;
            bool overStrip = strip.ContainsCursor();
            if (!cardOpen)
            {
                if (!overStrip) { cardTimer.Stop(); return; }
                if (--hoverWait <= 0) ShowCard(false);
                return;
            }
            if (cardStuck) { cardTimer.Stop(); return; }
            if (overStrip || Bounds.Contains(p)) leaveTicks = 0;
            else if (++leaveTicks >= 3) HideCard();
        }

        void ShowCard(bool stuck)
        {
            cardStuck = cardStuck || stuck;
            cardOpen = true;
            Relayout();
            PlaceCard();
            if (!Visible) Show();
            Bar.SetTopmost(Handle, true);
            if (cardStuck)
            {
                cardTimer.Stop();
                Activate();
                Native.SetForegroundWindow(Handle);
            }
            else
            {
                leaveTicks = 0;
                cardTimer.Start();
            }
        }

        void HideCard()
        {
            cardOpen = cardStuck = false;
            cardTimer.Stop();
            if (CardMode) Visible = false;
        }

        // Junto a la tira, del lado de la pantalla (arriba de una barra inferior, al lado de una lateral).
        void PlaceCard()
        {
            bool onStrip = strip.Shown;
            var anchor = onStrip ? strip.Bounds : new Rectangle(Cursor.Position, new Size(1, 1));
            var scr = Screen.FromRectangle(anchor);
            var b = scr.Bounds;
            var wa = scr.WorkingArea;
            var bar = onStrip ? strip.TaskbarRect : Rectangle.Empty;
            int m = Px(8), x, y;
            if (bar.IsEmpty)
            {
                x = anchor.Right - Width;
                y = wa.Bottom - Height - m;
            }
            else if (bar.Width >= bar.Height)
            {
                x = anchor.Right - Width;
                y = bar.Top > b.Top + b.Height / 2 ? Math.Min(wa.Bottom, bar.Top) - Height - m : Math.Max(wa.Top, bar.Bottom) + m;
            }
            else
            {
                y = anchor.Bottom - Height;
                x = bar.Left < b.Left + b.Width / 2 ? Math.Max(wa.Left, bar.Right) + m : Math.Min(wa.Right, bar.Left) - Width - m;
            }
            x = Math.Max(b.Left + m, Math.Min(x, b.Right - Width - m));
            y = Math.Max(b.Top + m, Math.Min(y, b.Bottom - Height - m));
            Location = new Point(x, y);
        }
    }
}
