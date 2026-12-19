// Ajustes, permisos y temas del clon. Viven en %APPDATA%\claude-tokens-widget-csharp: no tocan los del widget principal.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace TokensWidget
{
    static class Paths
    {
        // Igual que tokens.js: respeta la variable APPDATA (permite probar con una carpeta aislada).
        static readonly string AppData = Environment.GetEnvironmentVariable("APPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        public static readonly string Conf = Path.Combine(AppData, "claude-tokens-widget-csharp");
        public static readonly string MainConf = Path.Combine(AppData, "claude-tokens-widget");
        public static string In(string name) { return Path.Combine(Conf, name); }
    }

    // Mismos temas que tokens.js. Orden de colores: bg, fg, bar, accent, ok, warn, bad.
    static class Themes
    {
        public static readonly string[] Keys = { "bg", "fg", "bar", "accent", "ok", "warn", "bad" };
        public static readonly List<KeyValuePair<string, string[]>> All = new List<KeyValuePair<string, string[]>>
        {
            T("Turquesa", "#003437", "#FFFFFF", "#009CA6", "#B3E600", "#81C784", "#FFB74D", "#F48282"),
            T("Turquesa claro", "#FFFFFF", "#212121", "#00686F", "#00686F", "#036642", "#DFA00A", "#AB1A1A"),
            T("Oscuro", "#1E1E1E", "#DCDCDC", "#4EA1FF", "#4EA1FF", "#7BD88F", "#E6C35C", "#F07178"),
            T("Claro", "#F6F8FA", "#1F2328", "#0969DA", "#0969DA", "#1A7F37", "#9A6700", "#CF222E"),
            T("Nord", "#2E3440", "#ECEFF4", "#88C0D0", "#88C0D0", "#A3BE8C", "#EBCB8B", "#BF616A"),
            T("Solarizado", "#002B36", "#EEE8D5", "#268BD2", "#2AA198", "#859900", "#B58900", "#DC322F"),
            T("Alto contraste", "#000000", "#FFFFFF", "#00B7FF", "#FFD400", "#00FF6A", "#FFD400", "#FF4D4D"),
        };
        static KeyValuePair<string, string[]> T(string name, params string[] colors) { return new KeyValuePair<string, string[]>(name, colors); }
        public static string[] Get(string name) { return All.Where(t => t.Key == name).Select(t => t.Value).FirstOrDefault(); }
    }

    // Mismo formato y reglas que settings.json del widget principal (por eso se puede importar tal cual).
    class Settings
    {
        public string Style = "moderno", Theme = "Turquesa", Font = "Consolas";
        public float FontSize = 9;
        public double Opacity = 0.9;
        public bool Pinned = true, Minimized, Hidden, Taskbar; // Taskbar: tira junto al reloj en vez de ventana flotante
        public readonly Dictionary<string, string> Colors = new Dictionary<string, string>();
        public List<string> Favorites = new List<string>();
        static readonly Regex Hex = new Regex("^#[0-9A-Fa-f]{6}$");

        public Settings() { SetTheme("Turquesa"); }
        public void SetTheme(string name)
        {
            var t = Themes.Get(name);
            if (t == null) return;
            Theme = name;
            for (int i = 0; i < Themes.Keys.Length; i++) Colors[Themes.Keys[i]] = t[i];
        }
        // Un color suelto deja el tema como personalizado (null), igual que en el widget principal.
        public void SetColor(string key, string hex) { Colors[key] = hex.ToUpperInvariant(); Theme = null; }
        public Color Get(string key) { return ColorTranslator.FromHtml(Colors[key]); }
        public static bool IsHex(string v) { return v != null && Hex.IsMatch(v); }

        public static Settings Load(string file)
        {
            var s = new Settings();
            Dictionary<string, object> d;
            try { d = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(file)) as Dictionary<string, object>; } catch { d = null; }
            if (d == null) return s;
            var style = Data.Get(d, "style") as string;
            if (style == "moderno" || style == "clasico") s.Style = style;
            var theme = Data.Get(d, "theme") as string;
            if (Themes.Get(theme) != null) s.SetTheme(theme);
            foreach (var k in Themes.Keys)
            {
                var v = Data.Get(d, k) as string;
                if (IsHex(v)) s.Colors[k] = v.ToUpperInvariant();
            }
            if (d.ContainsKey("theme") && d["theme"] == null) s.Theme = null;
            var font = Data.Get(d, "font") as string;
            if (!string.IsNullOrEmpty(font) && font.Length <= 64) s.Font = font;
            s.FontSize = (float)Num(Data.Get(d, "fontSize"), 6, 48, s.FontSize);
            s.Opacity = Num(Data.Get(d, "opacity"), 0.3, 1, s.Opacity);
            if (Data.Get(d, "pinned") is bool) s.Pinned = (bool)d["pinned"];
            if (Data.Get(d, "minimized") is bool) s.Minimized = (bool)d["minimized"];
            if (Data.Get(d, "hidden") is bool) s.Hidden = (bool)d["hidden"];
            if (Data.Get(d, "taskbar") is bool) s.Taskbar = (bool)d["taskbar"];
            var favs = Data.Get(d, "favorites") as object[];
            if (favs != null) s.Favorites = favs.OfType<string>().Where(IsHex).Select(h => h.ToUpperInvariant()).Distinct().Take(24).ToList();
            return s;
        }
        static double Num(object v, double min, double max, double def)
        {
            if (v == null || v is string || v is bool) return def;
            double n = Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture);
            return n >= min && n <= max ? n : def;
        }
        public void Save(string file)
        {
            var d = new Dictionary<string, object>
            {
                { "style", Style }, { "theme", Theme }, { "font", Font }, { "fontSize", FontSize }, { "opacity", Opacity },
                { "pinned", Pinned }, { "minimized", Minimized }, { "hidden", Hidden }, { "taskbar", Taskbar }, { "favorites", Favorites.ToArray() },
            };
            foreach (var kv in Colors) d[kv.Key] = kv.Value;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, new JavaScriptSerializer().Serialize(d));
        }
    }

    class Consent
    {
        public bool Usage, Account, Plan;
        static readonly string File_ = Paths.In("consent.json");
        public static readonly string ClaudeDir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

        public static readonly string NoticeUsage = "Leer el uso de tokens de Claude Code en este equipo (" + Path.Combine(ClaudeDir, "projects") + "). Solo se usan contadores de tokens y fechas: el contenido de tus conversaciones se descarta sin mostrarse ni guardarse, y nada se envía a internet.";
        public static readonly string NoticeAccount = "Mostrar tu cuenta de Claude (email, nombre y organización) de la sesión de Claude Code de este equipo. Solo se usan esos campos.";
        public static readonly string NoticePlan = "Mostrar los límites reales de tu plan (5 horas y semanal) de la cuenta conectada en Claude Code. Para eso se lee el token de sesión de " + Path.Combine(ClaudeDir, ".credentials.json") + " y se consulta api.anthropic.com, igual que /usage. El token solo se usa en memoria para esa consulta: nunca se guarda, se muestra ni se envía a otro sitio. Es un servicio interno de Claude Code y podría dejar de responder sin aviso.";

        public static Consent Load()
        {
            var c = new Consent();
            var d = Data.ReadJson(File_);
            c.Usage = true.Equals(Data.Get(d, "usage"));
            c.Account = true.Equals(Data.Get(d, "account"));
            c.Plan = true.Equals(Data.Get(d, "plan"));
            return c;
        }
        public void Save()
        {
            Directory.CreateDirectory(Paths.Conf);
            File.WriteAllText(File_, new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "usage", Usage }, { "account", Account }, { "plan", Plan }, { "at", DateTime.UtcNow.ToString("o") } }));
        }
        // Sin permiso no queda nada derivado: permisos y cachés fuera.
        public static void Revoke()
        {
            foreach (var f in new[] { "consent.json", "usage-cache-csharp.bin", "plan-cache.json" })
                try { File.Delete(Paths.In(f)); } catch { }
        }
    }

    // Abrir al iniciar sesión: entrada en HKCU\...\Run con --startup (así respeta "oculto en la bandeja").
    // Windows además omite la entrada si no está aprobada en Aplicaciones de inicio (StartupApproved\Run):
    // al activarla aquí se aprueba igual que con el interruptor de Configuración › Aplicaciones › Inicio.
    static class Startup
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "TokensClaudeCodeCsharp";
        const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        // Activo solo si Windows la va a ejecutar: entrada presente y aprobada (primer byte par; 03 = desactivada en Inicio).
        public static bool Enabled
        {
            get
            {
                using (var k = Registry.CurrentUser.OpenSubKey(Key))
                using (var a = Registry.CurrentUser.OpenSubKey(Approved))
                {
                    var state = a == null ? null : a.GetValue(Name) as byte[];
                    return k != null && k.GetValue(Name) != null && state != null && state.Length > 0 && (state[0] & 1) == 0;
                }
            }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(Key))
                using (var a = Registry.CurrentUser.CreateSubKey(Approved))
                {
                    if (value)
                    {
                        k.SetValue(Name, "\"" + System.Windows.Forms.Application.ExecutablePath + "\" --startup");
                        a.SetValue(Name, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary); // mismo valor que escribe Windows al activarla
                    }
                    else
                    {
                        k.DeleteValue(Name, false);
                        a.DeleteValue(Name, false);
                    }
                }
            }
        }
    }
}
