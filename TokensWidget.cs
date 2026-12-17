// Tokens Claude Code en C# compilado, como prueba de rendimiento.
// Misma lógica que tokens.js + widget-windows.ps1, sin node ni PowerShell: un solo .exe.
// Permisos y ajustes propios en %APPDATA%\claude-tokens-widget-csharp (Config.cs); Ajustes en Ajustes.cs.
// Compilar: build.cmd (csc de .NET Framework 4.8, incluido en Windows; C# 5).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// Sin esto .NET usa el manejo de rutas antiguo: no acepta \\?\ ni rutas de más de 260 caracteres.
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: System.Reflection.AssemblyTitle("Tokens Claude Code")] // nombre que muestra Windows en Aplicaciones de inicio

namespace TokensWidget
{
    // Una respuesta del modelo: hora (ms UTC), sesión, clave de deduplicación y [input, output, cache W, cache R].
    class Rec { public long T; public string S; public string K; public long[] U; }

    // Lo que dibuja la ventana; se arma en segundo plano y se cambia de una vez en el hilo de la interfaz.
    class Line { public string Label, Pct, Right, Hint, Level, Total, Avg, Output, AvgOutput; public double Fill; }
    class View
    {
        public List<Line> Plan = new List<Line>();
        public List<Line> Local = new List<Line>();
        public bool HasPlan;
        public string PlanError, PlanNote, Context, Footer, Mini, MiniPct, MiniLevel, Tray;
        public List<Line> Strip = new List<Line>(); // modo barra de tareas: hasta dos líneas cortas
        public string StripTime; // modo barra de tareas: tiempo que queda de la sesión de 5 h (null sin plan)
        public bool PlanStale;
        public double BuildMs;
    }

    static class Native
    {
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, int w, int l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
    }

    static class Data
    {
        static readonly string Root = Path.Combine(Consent.ClaudeDir, "projects");
        static readonly string CacheFile = Paths.In("usage-cache-csharp.bin");
        const int CacheVersion = 2; // 2: guarda la copia final de cada respuesta (la 1 guardaba la primera, a veces parcial)
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 512 };
        static readonly byte[] UsageTag = Encoding.ASCII.GetBytes("\"usage\"");
        static readonly string[] Fields = { "input_tokens", "output_tokens", "cache_creation_input_tokens", "cache_read_input_tokens" };

        class FileState { public long Offset; public List<Rec> Recs = new List<Rec>(); }
        static readonly Dictionary<string, FileState> files = new Dictionary<string, FileState>();
        static bool cacheRead;

        public static Dictionary<string, object> ReadJson(string file)
        {
            try { return Json.DeserializeObject(File.ReadAllText(file)) as Dictionary<string, object>; } catch { return null; }
        }
        public static object Get(Dictionary<string, object> d, string k)
        {
            object v;
            return d != null && k != null && d.TryGetValue(k, out v) ? v : null;
        }

        // Lectura incremental como tokens.js: los .jsonl solo crecen; se guarda hasta qué byte se leyó cada uno.
        public static List<Rec> LoadRecords()
        {
            lock (files)
            {
                if (!cacheRead) { ReadCache(); cacheRead = true; }
                bool changed = false;
                var present = new HashSet<string>();
                // \\?\ permite rutas de más de 260 caracteres (las carpetas de subagentes las superan).
                string root = @"\\?\" + Root;
                if (Directory.Exists(root))
                {
                    foreach (var path in Directory.EnumerateFiles(root, "*.jsonl", SearchOption.AllDirectories))
                    {
                        long size;
                        try { size = new FileInfo(path).Length; } catch { continue; }
                        present.Add(path);
                        FileState st;
                        if (!files.TryGetValue(path, out st) || size < st.Offset) { st = new FileState(); files[path] = st; changed = true; }
                        if (size > st.Offset && ReadNew(path, st, size)) changed = true;
                    }
                }
                foreach (var gone in files.Keys.Where(k => !present.Contains(k)).ToList()) { files.Remove(gone); changed = true; }
                if (changed) WriteCache();

                // Deduplicación entre archivos (una sesión reanudada copia mensajes de la anterior): gana la copia con más output.
                var best = new Dictionary<string, Rec>();
                var all = new List<Rec>();
                foreach (var st in files.Values)
                    foreach (var r in st.Recs)
                    {
                        if (r.K == null) { all.Add(r); continue; }
                        Rec cur;
                        if (!best.TryGetValue(r.K, out cur) || r.U[1] > cur.U[1]) best[r.K] = r;
                    }
                all.AddRange(best.Values);
                all.Sort((a, b) => a.T.CompareTo(b.T));
                return all;
            }
        }

        static bool ReadNew(string path, FileState st, long size)
        {
            var buf = new byte[size - st.Offset];
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                fs.Seek(st.Offset, SeekOrigin.Begin);
                int read = 0;
                while (read < buf.Length) { int n = fs.Read(buf, read, buf.Length - read); if (n <= 0) break; read += n; }
            }
            int end = Array.LastIndexOf(buf, (byte)10); // solo líneas completas; la última puede estar a medio escribir
            if (end < 0) return false;
            var index = new Dictionary<string, int>();
            for (int i = 0; i < st.Recs.Count; i++) if (st.Recs[i].K != null) index[st.Recs[i].K] = i;
            int start = 0;
            for (int i = 0; i <= end; i++)
            {
                if (buf[i] != 10) continue;
                ParseLine(buf, start, i - start, index, st.Recs);
                start = i + 1;
            }
            st.Offset += end + 1;
            return true;
        }

        // Solo se decodifican las líneas que contienen "usage": el resto (texto, imágenes) se salta sin convertir.
        static void ParseLine(byte[] buf, int start, int len, Dictionary<string, int> index, List<Rec> outList)
        {
            if (len <= 0 || !Contains(buf, start, len, UsageTag)) return;
            Dictionary<string, object> o;
            try { o = Json.DeserializeObject(Encoding.UTF8.GetString(buf, start, len)) as Dictionary<string, object>; } catch { return; }
            if (o == null || !"assistant".Equals(Get(o, "type"))) return;
            var msg = Get(o, "message") as Dictionary<string, object>;
            var u = Get(msg, "usage") as Dictionary<string, object>;
            var ts = Get(o, "timestamp") as string;
            if (u == null || ts == null) return;
            var id = Get(msg, "id") as string;
            string key = id == null ? null : id + ":" + Get(o, "requestId");
            var uses = new long[4];
            for (int i = 0; i < 4; i++)
            {
                var v = Get(u, Fields[i]);
                uses[i] = v == null ? 0 : Convert.ToInt64(v, CultureInfo.InvariantCulture);
            }
            int at;
            if (key != null && index.TryGetValue(key, out at))
            {
                // La respuesta se escribe varias veces mientras se genera; la primera copia puede traer el output a medias.
                if (uses[1] > outList[at].U[1]) outList[at].U = uses;
                return;
            }
            if (key != null) index[key] = outList.Count;
            outList.Add(new Rec { T = DateTimeOffset.Parse(ts, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds(), S = Get(o, "sessionId") as string, K = key, U = uses });
        }

        static bool Contains(byte[] buf, int start, int len, byte[] pat)
        {
            int last = start + len - pat.Length;
            for (int i = start; i <= last; i++)
            {
                if (buf[i] != pat[0]) continue;
                int j = 1;
                while (j < pat.Length && buf[i + j] == pat[j]) j++;
                if (j == pat.Length) return true;
            }
            return false;
        }

        // Caché binaria propia: contadores, sesión y clave; nunca contenido de conversaciones.
        static void ReadCache()
        {
            try
            {
                using (var br = new BinaryReader(File.OpenRead(CacheFile), Encoding.UTF8))
                {
                    if (br.ReadInt32() != CacheVersion) return; // otra versión: se relee todo una vez
                    int n = br.ReadInt32();
                    for (int i = 0; i < n; i++)
                    {
                        var path = br.ReadString();
                        var st = new FileState { Offset = br.ReadInt64() };
                        int m = br.ReadInt32();
                        for (int j = 0; j < m; j++)
                        {
                            var r = new Rec { T = br.ReadInt64(), S = ReadText(br), K = ReadText(br), U = new long[4] };
                            for (int k = 0; k < 4; k++) r.U[k] = br.ReadInt64();
                            st.Recs.Add(r);
                        }
                        files[path] = st;
                    }
                }
            }
            catch { files.Clear(); }
        }
        static string ReadText(BinaryReader br) { return br.ReadBoolean() ? br.ReadString() : null; }
        static void WriteText(BinaryWriter bw, string s) { bw.Write(s != null); if (s != null) bw.Write(s); }
        static void WriteCache()
        {
            try
            {
                Directory.CreateDirectory(Paths.Conf);
                var tmp = CacheFile + ".tmp";
                using (var bw = new BinaryWriter(File.Create(tmp), Encoding.UTF8))
                {
                    bw.Write(CacheVersion);
                    bw.Write(files.Count);
                    foreach (var kv in files)
                    {
                        bw.Write(kv.Key);
                        bw.Write(kv.Value.Offset);
                        bw.Write(kv.Value.Recs.Count);
                        foreach (var r in kv.Value.Recs)
                        {
                            bw.Write(r.T);
                            WriteText(bw, r.S);
                            WriteText(bw, r.K);
                            foreach (var x in r.U) bw.Write(x);
                        }
                    }
                }
                if (File.Exists(CacheFile)) File.Delete(CacheFile);
                File.Move(tmp, CacheFile);
            }
            catch { }
        }
        public static void Forget() { lock (files) { files.Clear(); cacheRead = true; } }
    }

    // Límites del plan como /usage de Claude Code. Es un servicio interno con límite de consultas (429), así que:
    // uso cada 3 min, perfil una vez al día; ante un 429 se espera lo que pida la API (o el doble cada vez, hasta 30 min)
    // y se sigue mostrando el último dato bueno con su antigüedad. La caché nunca guarda el token.
    static class Plan
    {
        class RateLimited : Exception { public long Wait; public RateLimited(long wait) { Wait = wait; } }
        static readonly string CacheFile = Paths.In("plan-cache.json");
        const long Every = 3 * 60000, Day = 24 * 3600000L, MaxWait = 30 * 60000;
        static long fetchedAt, emailAt, nextAt, wait, lastTry;
        static Dictionary<string, object> usage;
        static string email, error;
        static bool loaded;

        static long Now() { return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); }

        public static void Fetch(bool fresh)
        {
            long now = Now();
            if (!loaded) { Load(); loaded = true; }
            // "Actualizar" adelanta la consulta normal, pero nunca salta una espera pedida por la API.
            if (now < nextAt && !(fresh && wait == 0 && now - lastTry > 30000)) return;
            lastTry = now;
            try
            {
                string token = Token(now);
                // El token solo vive en esta llamada; nunca se guarda ni se muestra.
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) })
                {
                    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    http.DefaultRequestHeaders.Add("anthropic-beta", "oauth-2025-04-20");
                    usage = GetJson(http, "usage");
                    fetchedAt = now;
                    if (email == null || now - emailAt > Day)
                    {
                        try
                        {
                            email = Data.Get(Data.Get(GetJson(http, "profile"), "account") as Dictionary<string, object>, "email_address") as string;
                            emailAt = now;
                        }
                        catch (RateLimited) { } // el perfil puede esperar a la próxima vuelta
                    }
                }
                error = null;
                wait = 0;
                nextAt = now + Every;
            }
            catch (Exception ex)
            {
                var inner = ex is AggregateException && ex.InnerException != null ? ex.InnerException : ex;
                var limited = inner as RateLimited;
                if (limited != null)
                {
                    wait = limited.Wait > 0 ? Math.Min(MaxWait, limited.Wait) : Math.Min(MaxWait, Math.Max(4 * 60000, wait * 2));
                    error = "límite de consultas de Anthropic, reintento en " + Math.Ceiling(wait / 60000.0) + " min";
                }
                else
                {
                    wait = 0;
                    error = inner is HttpRequestException || inner is TaskCanceledException ? "no se pudo contactar api.anthropic.com" : inner.Message;
                }
                nextAt = now + Math.Max(Every, wait);
            }
            Save();
        }

        static string Token(long now)
        {
            string token = Environment.GetEnvironmentVariable("CLAUDE_CODE_OAUTH_TOKEN");
            if (token != null) return token;
            var oauth = Data.Get(Data.ReadJson(Path.Combine(Consent.ClaudeDir, ".credentials.json")), "claudeAiOauth") as Dictionary<string, object>;
            token = Data.Get(oauth, "accessToken") as string;
            var exp = Data.Get(oauth, "expiresAt");
            if (exp != null && Convert.ToInt64(exp) < now) throw new Exception("la sesión de Claude Code venció: abre `claude` en una terminal");
            if (token == null) throw new Exception("no hay sesión de Claude Code en este equipo");
            return token;
        }
        static Dictionary<string, object> GetJson(HttpClient http, string name)
        {
            var res = http.GetAsync("https://api.anthropic.com/api/oauth/" + name).Result;
            if ((int)res.StatusCode == 429)
            {
                var retry = res.Headers.RetryAfter;
                long ms = retry == null ? 0 : retry.Delta.HasValue ? (long)retry.Delta.Value.TotalMilliseconds
                    : retry.Date.HasValue ? (long)(retry.Date.Value - DateTimeOffset.UtcNow).TotalMilliseconds : 0;
                throw new RateLimited(ms);
            }
            if (res.StatusCode == HttpStatusCode.Unauthorized) throw new Exception("la sesión de Claude Code venció: abre `claude` en una terminal");
            if (!res.IsSuccessStatusCode) throw new Exception("api.anthropic.com respondió " + (int)res.StatusCode);
            return new JavaScriptSerializer().DeserializeObject(res.Content.ReadAsStringAsync().Result) as Dictionary<string, object>;
        }

        static void Load()
        {
            var c = Data.ReadJson(CacheFile);
            if (c == null) return;
            usage = Data.Get(c, "usage") as Dictionary<string, object>;
            email = Data.Get(c, "email") as string;
            error = Data.Get(c, "error") as string;
            fetchedAt = Long(c, "at"); emailAt = Long(c, "emailAt"); nextAt = Long(c, "nextAt"); wait = Long(c, "wait");
        }
        static long Long(Dictionary<string, object> c, string k) { var v = Data.Get(c, k); return v == null ? 0 : Convert.ToInt64(v); }
        static void Save()
        {
            try
            {
                Directory.CreateDirectory(Paths.Conf);
                // Se escribe aparte y se reemplaza de una vez: si el proceso se corta a medias, el último dato bueno no se pierde.
                File.WriteAllText(CacheFile + ".tmp", new JavaScriptSerializer().Serialize(new Dictionary<string, object>
                {
                    { "at", fetchedAt }, { "usage", usage }, { "email", email }, { "emailAt", emailAt }, { "nextAt", nextAt }, { "wait", wait }, { "error", error }
                }));
                if (File.Exists(CacheFile)) File.Replace(CacheFile + ".tmp", CacheFile, null); else File.Move(CacheFile + ".tmp", CacheFile);
            }
            catch { }
        }

        public static string Error { get { return error; } }
        public static Dictionary<string, object> Usage { get { return usage; } }
        public static string Email { get { return email; } }
        public static long AgeMinutes { get { return fetchedAt == 0 ? 0 : (Now() - fetchedAt) / 60000; } }
        public static void Forget() { fetchedAt = emailAt = nextAt = wait = 0; usage = null; email = error = null; loaded = true; }
    }

    static class Model
    {
        static readonly long[] Zero = new long[4];
        public static string Fmt(double n)
        {
            var ci = CultureInfo.InvariantCulture;
            if (n >= 1e9) return (n / 1e9).ToString("0.#", ci) + "B";
            if (n >= 1e6) return (n / 1e6).ToString("0.#", ci) + "M";
            if (n >= 1e3) return (n / 1e3).ToString("0.#", ci) + "K";
            return Math.Round(n).ToString(ci);
        }
        static long Sum(long[] u) { return u[0] + u[1] + u[2] + u[3]; }
        static string DayKey(DateTime d) { return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
        static string WeekKey(DateTime d) { return DayKey(d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7))); } // lunes
        static void Add(Dictionary<string, long[]> m, string k, long[] u)
        {
            long[] t;
            if (k == null) k = "";
            if (!m.TryGetValue(k, out t)) { t = new long[4]; m[k] = t; }
            for (int i = 0; i < 4; i++) t[i] += u[i];
        }
        // Promedio de periodos cerrados: el periodo en curso queda fuera para no bajar la media.
        static double[] Avg(Dictionary<string, long[]> m, string current)
        {
            var closed = m.Where(kv => kv.Key != current).Select(kv => kv.Value).ToList();
            if (closed.Count == 0) return null;
            var t = new double[4];
            foreach (var v in closed) for (int i = 0; i < 4; i++) t[i] += (double)v[i] / closed.Count;
            return t;
        }
        static string Level(double? p, double ok, double warn) { return p == null ? null : p < ok ? "ok" : p <= warn ? "warn" : "bad"; }

        // Validación (--dump archivo): totales crudos por día y semana (input/output/cacheW/cacheR) y contexto de la última sesión.
        public static void Dump(string file)
        {
            var recs = Data.LoadRecords();
            var days = new SortedDictionary<string, long[]>();
            var weeks = new SortedDictionary<string, long[]>();
            foreach (var r in recs)
            {
                var local = DateTimeOffset.FromUnixTimeMilliseconds(r.T).LocalDateTime;
                foreach (var m in new[] { Tuple.Create((IDictionary<string, long[]>)days, DayKey(local)), Tuple.Create((IDictionary<string, long[]>)weeks, WeekKey(local)) })
                {
                    long[] t;
                    if (!m.Item1.TryGetValue(m.Item2, out t)) { t = new long[4]; m.Item1[m.Item2] = t; }
                    for (int i = 0; i < 4; i++) t[i] += r.U[i];
                }
            }
            var sb = new StringBuilder();
            sb.AppendLine("respuestas=" + recs.Count);
            foreach (var kv in days) sb.AppendLine("dia " + kv.Key + " " + string.Join(" ", kv.Value));
            foreach (var kv in weeks) sb.AppendLine("semana " + kv.Key + " " + string.Join(" ", kv.Value));
            var last = recs.LastOrDefault();
            if (last != null) sb.AppendLine("contexto " + last.S + " " + (last.U[0] + last.U[2] + last.U[3]));
            File.WriteAllText(file, sb.ToString());
        }

        public static View Build(Consent consent, bool fresh)
        {
            var sw = Stopwatch.StartNew();
            var v = new View();
            var recs = Data.LoadRecords();
            var now = DateTime.Now;
            string today = DayKey(now), week = WeekKey(now);
            string sid = recs.Count > 0 ? recs[recs.Count - 1].S : null;
            var days = new Dictionary<string, long[]>();
            var weeks = new Dictionary<string, long[]>();
            var sessions = new Dictionary<string, long[]>();
            foreach (var r in recs)
            {
                var local = DateTimeOffset.FromUnixTimeMilliseconds(r.T).LocalDateTime;
                Add(days, DayKey(local), r.U);
                Add(weeks, WeekKey(local), r.U);
                Add(sessions, r.S, r.U);
            }
            var periods = new[] { Tuple.Create("Sesión", sessions, sid ?? ""), Tuple.Create("Hoy", days, today), Tuple.Create("Semana", weeks, week) };
            foreach (var p in periods)
            {
                long[] cur;
                if (!p.Item2.TryGetValue(p.Item3, out cur)) cur = Zero;
                var a = Avg(p.Item2, p.Item3);
                double at = a == null ? 0 : a.Sum();
                double? pct = at > 0 ? Math.Round(100.0 * Sum(cur) / at) : (double?)null;
                v.Local.Add(new Line
                {
                    Label = p.Item1, Pct = pct == null ? "-" : pct + "%", Level = Level(pct, 80, 100), Fill = Math.Min(100, pct ?? 0) / 100,
                    Total = Fmt(Sum(cur)), Avg = a == null ? "-" : Fmt(at), Output = Fmt(cur[1]), AvgOutput = a == null ? "-" : Fmt(a[1]),
                    Right = Fmt(Sum(cur)) + " / " + (a == null ? "-" : Fmt(at)),
                    Hint = "Output " + Fmt(cur[1]) + " · prom " + (a == null ? "-" : Fmt(a[1]))
                });
            }

            // Contexto de la sesión actual: lo que se reenvía en cada respuesta (input + caché de la última respuesta).
            // Es lo que la app muestra como "tokens usados" de la ventana de contexto; el Total de la sesión lo suma en cada vuelta.
            var lastOfSession = recs.LastOrDefault(r => r.S == sid);
            if (lastOfSession != null) v.Context = "Contexto de la sesión: " + Fmt(lastOfSession.U[0] + lastOfSession.U[2] + lastOfSession.U[3]) + " tokens";

            string email = null;
            if (consent.Plan)
            {
                v.HasPlan = true;
                Plan.Fetch(fresh);
                // Con un error se sigue mostrando el último dato bueno, avisando su antigüedad.
                if (Plan.Usage == null) v.PlanError = "Sin datos del plan: " + (Plan.Error ?? "todavía no se consulta") + ".";
                else
                {
                    long age = Plan.AgeMinutes;
                    if (Plan.Error != null) { v.PlanNote = "de hace " + age + " min · " + Plan.Error; v.PlanStale = true; }
                    else if (age >= 4) v.PlanNote = "act. hace " + age + " min";
                    if (consent.Account) email = Plan.Email; // la cuenta solo se muestra con su propio permiso
                    var windows = new[] { Tuple.Create("5 horas", "five_hour", 5 * 3600e3), Tuple.Create("Semanal", "seven_day", 7 * 86400e3) };
                    foreach (var w in windows)
                    {
                        var win = Data.Get(Plan.Usage, w.Item2) as Dictionary<string, object>;
                        var util = Data.Get(win, "utilization");
                        if (util == null) continue;
                        double pct = Convert.ToDouble(util, CultureInfo.InvariantCulture);
                        var resetText = Data.Get(win, "resets_at") as string;
                        long reset = resetText == null ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : DateTimeOffset.Parse(resetText, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
                        // Dato vencido (sin token): se estima la ventana actual con los registros locales.
                        // 5 h: empieza con el primer mensaje después del reinicio y dura 5 h; semanal: ciclo fijo de 7 días.
                        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        bool estimated = resetText != null && reset <= nowMs, idle = false;
                        // ponytail: recorre recs una vez por ventana encadenada; si el dato queda vencido semanas, filtrar recs una sola vez.
                        while (estimated && reset <= nowMs)
                        {
                            if (w.Item2 == "seven_day") { reset += (long)w.Item3; continue; }
                            long start = recs.Where(r => r.T >= reset).Select(r => r.T).DefaultIfEmpty(long.MaxValue).Min();
                            if (start > nowMs) { idle = true; break; }
                            reset = start + (long)w.Item3;
                        }
                        long from = reset - (long)w.Item3, to = nowMs;
                        long used = idle ? 0 : recs.Where(r => r.T >= from && r.T <= to).Sum(r => Sum(r.U));
                        // La fila de 5 h muestra como etiqueta el tiempo que queda hasta el reinicio (ej. "1h 20m").
                        var left = TimeSpan.FromMilliseconds(Math.Max(0, reset - to));
                        string leftText = idle ? "sin uso" : (estimated ? "~" : "") + left.Hours + "h " + left.Minutes.ToString("00") + "m";
                        v.Plan.Add(new Line
                        {
                            Label = w.Item2 == "five_hour" ? leftText : w.Item1, Pct = Math.Round(pct) + "%", Level = Level(pct, 60, 84.999), Fill = Math.Min(100, pct) / 100,
                            Right = "quedan " + (pct > 0 && used > 0 ? "~" + Fmt(used * (100 - pct) / pct) : "-"),
                            Hint = (w.Item2 == "five_hour" ? "Ventana de 5 horas · " : "") + (estimated ? "reinicio estimado con tus registros · " : "") + "Reinicia " + DateTimeOffset.FromUnixTimeMilliseconds(reset).LocalDateTime.ToString("ddd HH:mm", new CultureInfo("es-CL")) + " · usados en este PC " + Fmt(used)
                        });
                    }
                }
            }
            if (consent.Account && email == null)
            {
                var claudeJson = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") != null ? Path.Combine(Consent.ClaudeDir, ".claude.json") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json");
                email = Data.Get(Data.Get(Data.ReadJson(claudeJson), "oauthAccount") as Dictionary<string, object>, "emailAddress") as string;
            }
            v.Footer = (email != null ? email + " · " : "") + "act. " + now.ToString("HH:mm");
            if (v.Plan.Count > 0)
            {
                v.Mini = "Plan " + v.Plan[0].Label;
                v.MiniPct = v.Plan[0].Pct + (v.Plan.Count > 1 ? " · sem " + v.Plan[1].Pct : "");
                v.MiniLevel = v.Plan[0].Level;
                v.Tray = v.Mini + " " + v.MiniPct;
                v.StripTime = v.Plan[0].Label;
                var labels = new[] { "5h", "Sem" };
                for (int i = 0; i < v.Plan.Count && i < 2; i++)
                    v.Strip.Add(new Line { Label = labels[i], Pct = v.Plan[i].Pct, Level = v.Plan[i].Level, Fill = v.Plan[i].Fill });
            }
            else
            {
                v.Mini = "Tokens hoy  " + v.Local[1].Total;
                v.MiniPct = v.Local[1].Pct;
                v.MiniLevel = v.Local[1].Level;
                v.Tray = "Hoy " + v.Local[1].Total + " · " + v.Local[1].Pct + " vs prom";
                v.Strip.Add(new Line { Label = "Hoy", Pct = v.Local[1].Total, Level = v.Local[1].Level, Fill = v.Local[1].Fill });
                v.Strip.Add(new Line { Label = "Sem", Pct = v.Local[2].Total, Level = v.Local[2].Level, Fill = v.Local[2].Fill });
            }
            v.BuildMs = sw.Elapsed.TotalMilliseconds;
            return v;
        }
    }

    // Colores derivados de los ajustes (atenuado y pista de barra salen del texto y el fondo).
    class Look
    {
        public Color Fg, Bg, Bar, Accent, Ok, Warn, Bad, Dim, Track;
        public static Look From(Settings s)
        {
            var l = new Look { Fg = s.Get("fg"), Bg = s.Get("bg"), Bar = s.Get("bar"), Accent = s.Get("accent"), Ok = s.Get("ok"), Warn = s.Get("warn"), Bad = s.Get("bad") };
            l.Dim = Mix(l.Fg, l.Bg, 0.4);
            l.Track = Mix(l.Bg, l.Fg, 0.15);
            return l;
        }
        public static Color Mix(Color a, Color b, double t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }
        public Color LevelColor(string level) { return level == "ok" ? Ok : level == "warn" ? Warn : level == "bad" ? Bad : Fg; }
    }

    // Toda la ventana se dibuja a mano en un solo control: sin decenas de etiquetas ni layouts que recalcular.
    partial class WidgetForm : Form
    {
        const string AppName = "Tokens Claude Code";
        public readonly Settings Settings;
        public readonly Consent Consent;
        readonly string benchFile;
        readonly DateTime started = Process.GetCurrentProcess().StartTime;
        readonly NotifyIcon tray = new NotifyIcon();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 60000 };
        readonly System.Windows.Forms.Timer saveTimer = new System.Windows.Forms.Timer { Interval = 400 };
        readonly ToolTip tip = new ToolTip();
        readonly List<Tuple<Rectangle, string>> hits = new List<Tuple<Rectangle, string>>();
        View view;
        Look look;
        Font f, fb, fs, icon;
        string fontKey;
        float scale;
        bool busy, firstPaint = true, placed;
        string lastHint;
        AjustesForm ajustes;

        public WidgetForm(Settings settings, Consent consent, View first, string benchFile)
        {
            Settings = settings;
            Consent = consent;
            this.benchFile = benchFile;
            view = first;
            Text = AppName;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            using (var g = CreateGraphics()) scale = g.DpiX / 96f;
            ApplyLook();
            tray.Icon = LoadIcon();
            tray.Visible = true;
            var menu = new ContextMenuStrip();
            menu.Items.Add("Ajustes…", null, (s, e) => ShowAjustes());
            menu.Items.Add("Actualizar", null, (s, e) => RefreshData(true));
            var pinItem = (ToolStripMenuItem)menu.Items.Add("Fijar encima de otras ventanas", null, (s, e) => Change(x => x.Pinned = !x.Pinned));
            var hideItem = menu.Items.Add("Ocultar en la bandeja", null, (s, e) => ToggleHidden());
            var barItem = (ToolStripMenuItem)menu.Items.Add("Mostrar en la barra de tareas", null, (s, e) => Change(x => x.Taskbar = !x.Taskbar));
            menu.Items.Add("-");
            menu.Items.Add("Cerrar", null, (s, e) => Close());
            menu.Opening += (s, e) =>
            {
                pinItem.Checked = Settings.Pinned;
                hideItem.Text = Settings.Hidden ? "Mostrar widget" : "Ocultar en la bandeja";
                barItem.Checked = Settings.Taskbar;
                pinItem.Visible = hideItem.Visible = !Settings.Taskbar; // en la barra el widget es una tarjeta: no se fija ni se oculta
            };
            tray.ContextMenuStrip = menu;
            ContextMenuStrip = menu;
            // Un clic siempre lo muestra y lo trae al frente (alternar ocultaba el widget si estaba tapado por otras ventanas).
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowFront(); };
            timer.Tick += (s, e) => RefreshData(false);
            timer.Start();
            saveTimer.Tick += (s, e) => SaveNow();
            Relayout();
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 16, wa.Bottom - Height - 16);
            placed = true;
            SetupTaskbar(menu);
        }

        int Px(double v) { return (int)Math.Round(v * scale); }

        // --- Ajustes: se aplican al instante y se guardan en disco 400 ms después del último cambio ---
        public void Change(Action<Settings> act)
        {
            act(Settings);
            ApplyLook();
            Relayout();
            ApplyMode();
            saveTimer.Stop();
            saveTimer.Start();
            if (ajustes != null && !ajustes.IsDisposed) ajustes.Sync();
        }
        void SaveNow()
        {
            saveTimer.Stop();
            try { Settings.Save(Paths.In("settings.json")); } catch { }
        }
        public void ResetLook()
        {
            var fresh = new Settings();
            Change(s =>
            {
                s.Style = fresh.Style; s.Font = fresh.Font; s.FontSize = fresh.FontSize; s.Opacity = fresh.Opacity;
                s.SetTheme(fresh.Theme); // no toca fijar, minimizar, ocultar ni favoritos
            });
        }
        public void SetConsent(bool account, bool plan)
        {
            Consent.Account = account;
            Consent.Plan = plan;
            Consent.Save();
            RefreshData(true);
        }
        public void Revoke()
        {
            Consent.Revoke();
            Data.Forget();
            Plan.Forget();
            Close();
        }

        public void ShowAjustes()
        {
            if (ajustes == null || ajustes.IsDisposed) ajustes = new AjustesForm(this);
            ajustes.Show();
            ajustes.Activate();
        }

        void ApplyLook()
        {
            look = Look.From(Settings);
            var key = Settings.Font + "|" + Settings.FontSize;
            if (key != fontKey)
            {
                fontKey = key;
                if (f != null) { f.Dispose(); fb.Dispose(); fs.Dispose(); icon.Dispose(); }
                f = new Font(Settings.Font, Settings.FontSize);
                fb = new Font(f, FontStyle.Bold);
                fs = new Font(Settings.Font, Settings.FontSize * 0.85f);
                icon = new Font("Segoe MDL2 Assets", Settings.FontSize);
            }
            BackColor = look.Bg;
            if (Math.Abs(Opacity - Settings.Opacity) > 0.01) Opacity = Settings.Opacity;
            if (!Settings.Taskbar && TopMost != Settings.Pinned) TopMost = Settings.Pinned; // la tarjeta de la barra maneja su propio "encima"
        }

        static Icon LoadIcon()
        {
            // El icono va dentro del exe (/win32icon), así no depende de que icon.ico esté al lado.
            try { return Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { return SystemIcons.Application; }
        }
        public Icon AppIcon { get { return tray.Icon; } }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int round = 2; // DWMWCP_ROUND: bordes redondeados en Windows 11
            Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);
        }

        // Actualización en segundo plano: lee lo nuevo y arma la vista; la interfaz solo la reemplaza.
        public void RefreshData(bool fresh)
        {
            if (busy) return;
            busy = true;
            var consent = Consent;
            Task.Run(() => Model.Build(consent, fresh)).ContinueWith(t =>
            {
                busy = false;
                if (t.Exception == null) { view = t.Result; Relayout(); }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        // Fijado y oculto se contradicen: para ocultarlo en la bandeja hay que quitar el fijado.
        void ToggleHidden()
        {
            if (Settings.Hidden) { Change(s => s.Hidden = false); ShowFront(); return; }
            if (Settings.Pinned)
            {
                var msg = "El widget está fijado encima de otras ventanas.\nPara ocultarlo en la bandeja hay que quitar el fijado.\n\n¿Quitar el fijado y ocultarlo?";
                if (MessageBox.Show(this, msg, AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) Change(s => { s.Pinned = false; s.Hidden = true; });
                return;
            }
            Change(s => s.Hidden = true);
        }
        // Muestra el widget y lo trae al frente aunque no esté fijado (al abrirlo de nuevo).
        public void ShowFront()
        {
            if (Settings.Taskbar) { ShowCard(true); return; }
            if (Settings.Hidden) Change(s => s.Hidden = false);
            Visible = true;
            TopMost = true;
            Native.SetForegroundWindow(Handle);
            TopMost = Settings.Pinned;
        }

        // Calcula el tamaño con el mismo código que dibuja, sin pintar, y mantiene fija la esquina inferior derecha.
        void Relayout()
        {
            var size = Draw(null);
            if (size != ClientSize)
            {
                int right = Right, bottom = Bottom;
                ClientSize = size;
                if (placed) Location = new Point(right - Width, bottom - Height);
            }
            var trayText = AppName + "\n" + view.Tray;
            tray.Text = trayText.Substring(0, Math.Min(63, trayText.Length));
            if (strip != null) strip.SetView(view);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Draw(e.Graphics);
            if (firstPaint)
            {
                firstPaint = false;
                if (benchFile != null) BeginInvoke(new Action(RunBench));
            }
        }

        Size Draw(Graphics g)
        {
            hits.Clear();
            int pad = Px(12), gap = Px(8);
            int lineH = TextRenderer.MeasureText("Ag", f).Height;
            int smallH = TextRenderer.MeasureText("Ag", fs).Height;
            int labelW = new[] { "~4h 59m", "Semanal", "Sesión", "Hoy", "Semana" }.Max(t => TextRenderer.MeasureText(t, f).Width);
            int barW = (int)(f.Height * 8), barH = Math.Max(4, (int)(f.Height / 2.5));
            int pctW = TextRenderer.MeasureText("100%", fb).Width;
            int rightW = TextRenderer.MeasureText("888.8M / 888.8M", f).Width;
            int planRightW = TextRenderer.MeasureText("quedan ~888.8M", f).Width;
            int colW = new[] { "888.8M", "Output", "Total" }.Max(t => TextRenderer.MeasureText(t, f).Width);
            int modernW = pad + labelW + gap + barW + gap + pctW + gap + Math.Max(rightW, planRightW) + pad;
            int classicW = pad + labelW + 5 * (gap + colW) + pad;
            bool classic = Settings.Style == "clasico";
            int width = classic ? Math.Max(classicW, view.HasPlan ? modernW : 0) : modernW;
            int iconW = TextRenderer.MeasureText("\uE718", icon).Width + Px(4);
            int y = Px(8);

            // Cabecera: título o resumen (minimizado) y los íconos fijar / minimizar / ocultar / ajustes.
            // Como tarjeta de la barra de tareas solo queda Ajustes y nunca se muestra minimizado.
            bool mini = Settings.Minimized && !CardMode;
            string[] glyphs = CardMode ? new[] { "\uE713" } : new[] { "\uE718", Settings.Minimized ? "\uE923" : "\uE921", "\uE70D", "\uE713" };
            string[] actions = CardMode ? new[] { "gear" } : new[] { "pin", "min", "hide", "gear" };
            int iconsW = glyphs.Length * iconW;
            if (mini)
            {
                int miniTextW = TextRenderer.MeasureText(view.Mini + "  ", fb).Width;
                width = pad + miniTextW + TextRenderer.MeasureText(view.MiniPct, fb).Width + gap + iconsW + pad;
            }
            for (int i = 0; i < glyphs.Length; i++)
            {
                var r = new Rectangle(width - pad - (glyphs.Length - i) * iconW, y, iconW, lineH + Px(4));
                hits.Add(Tuple.Create(r, actions[i]));
                if (g == null) continue;
                bool lit = actions[i] == "pin" && Settings.Pinned;
                if (lit) TextRenderer.DrawText(g, "", icon, r, look.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter); // relleno del pin: fijado se ve lleno
                TextRenderer.DrawText(g, glyphs[i], icon, r, lit ? look.Accent : look.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            if (mini)
            {
                if (g != null)
                {
                    TextRenderer.DrawText(g, view.Mini, fb, new Point(pad, y + Px(2)), look.Fg);
                    TextRenderer.DrawText(g, view.MiniPct, fb, new Point(pad + TextRenderer.MeasureText(view.Mini + "  ", fb).Width, y + Px(2)), look.LevelColor(view.MiniLevel));
                }
                return new Size(width, y + lineH + Px(12));
            }
            if (g != null)
            {
                TextRenderer.DrawText(g, AppName, fb, new Point(pad, y + Px(2)), look.Fg);
            }
            y += lineH + Px(6);

            if (view.HasPlan)
            {
                y = Section(g, "Límites del plan · cuenta conectada", pad, y);
                var note = view.PlanError ?? view.PlanNote;
                if (note != null)
                {
                    // Aviso del plan (sin datos, datos viejos o espera por límite de consultas), en hasta dos líneas.
                    var flags = TextFormatFlags.WordBreak;
                    int h = TextRenderer.MeasureText(note, fs, new Size(width - 2 * pad, 1000), flags).Height;
                    if (g != null) TextRenderer.DrawText(g, note, fs, new Rectangle(pad, y, width - 2 * pad, h), view.PlanError != null || view.PlanStale ? look.Warn : look.Dim, flags);
                    y += h + Px(2);
                }
                foreach (var l in view.Plan) y = Row(g, l, pad, y, labelW, barW, barH, pctW, width - 2 * pad - labelW - barW - pctW - 3 * gap, gap, lineH);
                y = Section(g, "En este PC · % vs tu promedio", pad, y);
            }
            if (classic) y = Table(g, pad, y, labelW, colW, gap, lineH);
            else foreach (var l in view.Local) y = Row(g, l, pad, y, labelW, barW, barH, pctW, rightW, gap, lineH);
            y += Px(4);
            if (view.Context != null)
            {
                if (g != null) TextRenderer.DrawText(g, view.Context, fs, new Point(pad, y), look.Dim);
                y += smallH;
            }
            if (g != null) TextRenderer.DrawText(g, view.Footer, fs, new Point(pad, y), look.Dim);
            y += smallH + Px(10);
            return new Size(width, y);
        }

        int Section(Graphics g, string text, int x, int y)
        {
            y += Px(6);
            if (g != null) TextRenderer.DrawText(g, text, fs, new Point(x, y), look.Dim);
            return y + TextRenderer.MeasureText(text, fs).Height + Px(2);
        }

        int Row(Graphics g, Line l, int x, int y, int labelW, int barW, int barH, int pctW, int rightW, int gap, int lineH)
        {
            var rowRect = new Rectangle(x, y, labelW + barW + pctW + rightW + 3 * gap, lineH + Px(4));
            hits.Add(Tuple.Create(rowRect, "hint:" + l.Hint));
            if (g != null)
            {
                TextRenderer.DrawText(g, l.Label, f, new Point(x, y + Px(2)), look.Fg);
                int bx = x + labelW + gap, by = y + Px(2) + (lineH - barH) / 2;
                using (var track = new SolidBrush(look.Track)) g.FillRectangle(track, bx, by, barW, barH);
                using (var fill = new SolidBrush(look.Bar)) g.FillRectangle(fill, bx, by, (int)(barW * l.Fill), barH);
                var right = TextFormatFlags.Right | TextFormatFlags.VerticalCenter;
                TextRenderer.DrawText(g, l.Pct, fb, new Rectangle(bx + barW + gap, y, pctW, lineH + Px(4)), look.LevelColor(l.Level), right);
                TextRenderer.DrawText(g, l.Right, f, new Rectangle(bx + barW + gap + pctW + gap, y, rightW, lineH + Px(4)), look.Dim, right);
            }
            return y + lineH + Px(4);
        }

        // Estilo Clásico: tabla con total, promedio, %, output y su promedio.
        int Table(Graphics g, int x, int y, int labelW, int colW, int gap, int lineH)
        {
            var right = TextFormatFlags.Right | TextFormatFlags.VerticalCenter;
            string[] heads = { "Total", "Prom", "%", "Output", "Prom" };
            int h = lineH + Px(4);
            if (g != null)
                for (int c = 0; c < heads.Length; c++)
                    TextRenderer.DrawText(g, heads[c], f, new Rectangle(x + labelW + gap + c * (colW + gap), y, colW, h), look.Dim, right);
            y += h;
            foreach (var l in view.Local)
            {
                hits.Add(Tuple.Create(new Rectangle(x, y, labelW + 5 * (colW + gap), h), "hint:" + l.Hint));
                if (g != null)
                {
                    TextRenderer.DrawText(g, l.Label, f, new Point(x, y + Px(2)), look.Fg);
                    string[] vals = { l.Total, l.Avg, l.Pct, l.Output, l.AvgOutput };
                    for (int c = 0; c < vals.Length; c++)
                        TextRenderer.DrawText(g, vals[c], f, new Rectangle(x + labelW + gap + c * (colW + gap), y, colW, h), c == 2 ? look.LevelColor(l.Level) : look.Fg, right);
                }
                y += h;
            }
            return y;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            var hit = hits.FirstOrDefault(h => h.Item1.Contains(e.Location) && !h.Item2.StartsWith("hint:"));
            if (hit != null)
            {
                if (hit.Item2 == "pin") Change(s => s.Pinned = !s.Pinned);
                else if (hit.Item2 == "min") Change(s => s.Minimized = !s.Minimized);
                else if (hit.Item2 == "hide") ToggleHidden();
                else if (hit.Item2 == "gear") ShowAjustes();
                return;
            }
            if (CardMode) return; // la tarjeta se ubica sola junto a la tira
            Native.ReleaseCapture();
            Native.SendMessage(Handle, 0xA1, 2, 0); // arrastre nativo
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var hit = hits.FirstOrDefault(h => h.Item1.Contains(e.Location));
            string hint = hit == null ? null : hit.Item2.StartsWith("hint:") ? hit.Item2.Substring(5)
                : hit.Item2 == "pin" ? "Fijar o soltar encima de otras ventanas" : hit.Item2 == "min" ? (Settings.Minimized ? "Restaurar" : "Minimizar")
                : hit.Item2 == "hide" ? "Ocultar en la bandeja" : "Ajustes";
            if (hint != lastHint) { lastHint = hint; tip.SetToolTip(this, hint); }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (saveTimer.Enabled) SaveNow();
            if (ajustes != null && !ajustes.IsDisposed) ajustes.Close();
            if (strip != null) strip.Disable();
            tray.Visible = false;
            tray.Dispose();
            base.OnFormClosed(e);
        }

        // Modo medición (--bench archivo): primer dibujo, actualizaciones, cambios de ajustes, Ajustes y memoria.
        void RunBench()
        {
            var sb = new StringBuilder();
            var ci = CultureInfo.InvariantCulture;
            sb.AppendLine("primer_dibujo_ms=" + (DateTime.Now - started).TotalMilliseconds.ToString("0"));
            sb.AppendLine("armar_vista_inicial_ms=" + view.BuildMs.ToString("0"));
            var times = new List<double>();
            for (int i = 0; i < 5; i++)
            {
                var sw = Stopwatch.StartNew();
                view = Model.Build(Consent, false);
                Relayout();
                Update();
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
            sb.AppendLine("actualizar_ms=" + string.Join(",", times.Select(t => t.ToString("0"))));
            var change = Stopwatch.StartNew();
            Change(s => s.SetColor("bar", "#E91E63"));
            Update();
            sb.AppendLine("cambiar_color_ms=" + change.Elapsed.TotalMilliseconds.ToString("0.0", ci));
            var style = Stopwatch.StartNew();
            Change(s => s.Style = "clasico");
            Update();
            sb.AppendLine("cambiar_estilo_ms=" + style.Elapsed.TotalMilliseconds.ToString("0.0", ci));
            using (var bmp = new Bitmap(Width, Height)) { DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height)); bmp.Save(benchFile + "-clasico.png"); }
            Change(s => s.Style = "moderno");
            var open = Stopwatch.StartNew();
            ShowAjustes();
            Application.DoEvents();
            sb.AppendLine("abrir_ajustes_ms=" + open.Elapsed.TotalMilliseconds.ToString("0"));
            var sync = Stopwatch.StartNew();
            for (int i = 0; i < 20; i++) ajustes.Sync();
            sb.AppendLine("sync_ajustes_ms=" + (sync.Elapsed.TotalMilliseconds / 20).ToString("0.00", ci));
            for (int p = 0; p < 4; p++)
            {
                ajustes.SelectPage(p);
                Application.DoEvents();
                using (var bmp = new Bitmap(ajustes.Width, ajustes.Height)) { ajustes.DrawToBitmap(bmp, new Rectangle(0, 0, ajustes.Width, ajustes.Height)); bmp.Save(benchFile + "-ajustes" + p + ".png"); }
            }
            ajustes.Close();
            using (var bmp = new Bitmap(Width, Height)) { DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height)); bmp.Save(benchFile + ".png"); }
            GC.Collect();
            GC.WaitForPendingFinalizers();
            var end = DateTime.Now.AddSeconds(3);
            while (DateTime.Now < end) { Application.DoEvents(); Thread.Sleep(50); }
            var proc = Process.GetCurrentProcess();
            proc.Refresh();
            sb.AppendLine("memoria_ws_mb=" + (proc.WorkingSet64 / 1048576.0).ToString("0.0", ci));
            sb.AppendLine("memoria_privada_mb=" + (proc.PrivateMemorySize64 / 1048576.0).ToString("0.0", ci));
            sb.AppendLine("cpu_total_ms=" + proc.TotalProcessorTime.TotalMilliseconds.ToString("0"));
            File.WriteAllText(benchFile, sb.ToString());
            Close();
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
            AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
            Native.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            // instalar.ps1: --inicio si|no activa o quita el inicio con Windows (con su aprobación) y sale.
            int start = Array.IndexOf(args, "--inicio");
            if (start >= 0 && start + 1 < args.Length) { Startup.Enabled = args[start + 1] == "si"; return; }
            int bench = Array.IndexOf(args, "--bench");
            string benchFile = bench >= 0 && bench + 1 < args.Length ? args[bench + 1] : null;
            bool atStartup = args.Contains("--startup");
            string suffix = benchFile == null ? "" : "Bench";
            bool created;
            // Instancia propia (distinta del widget principal) para poder correr ambos y compararlos.
            using (var wake = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\TokensClaudeCodeCsharpShow" + suffix))
            using (new Mutex(true, @"Local\TokensClaudeCodeCsharp" + suffix, out created))
            {
                if (!created)
                {
                    // La abrió el usuario: este proceso cede el foco para que la instancia abierta pase al frente.
                    Native.AllowSetForegroundWindow(-1);
                    wake.Set();
                    return;
                }
                var consent = Consent.Load();
                if (!consent.Usage)
                {
                    Consent.Revoke(); // sin permiso no queda nada derivado de los transcripts
                    if (!Ask(Consent.NoticeUsage, false)) return;
                    consent.Usage = true;
                    consent.Account = Ask(Consent.NoticeAccount, true);
                    consent.Plan = Ask(Consent.NoticePlan, true);
                    consent.Save();
                }
                // Primera vez: parte con la apariencia del widget principal (solo se copia; nunca se escribe allá).
                var settingsFile = Paths.In("settings.json");
                if (!File.Exists(settingsFile) && File.Exists(Path.Combine(Paths.MainConf, "settings.json")))
                {
                    try { Settings.Load(Path.Combine(Paths.MainConf, "settings.json")).Save(settingsFile); } catch { }
                }
                var settings = Settings.Load(settingsFile);
                if (!atStartup && settings.Hidden) settings.Hidden = false; // abrirlo a mano siempre lo muestra
                int dump = Array.IndexOf(args, "--dump");
                if (dump >= 0 && dump + 1 < args.Length) { Model.Dump(args[dump + 1]); return; }
                var form = new WidgetForm(settings, consent, Model.Build(consent, false), benchFile);
                ThreadPool.RegisterWaitForSingleObject(wake, (s, timedOut) =>
                {
                    if (!form.IsDisposed) form.BeginInvoke(new Action(form.ShowFront));
                }, null, -1, false);
                // En la barra de tareas el widget solo aparece como tarjeta de la tira.
                if (settings.Hidden || (settings.Taskbar && benchFile == null)) Application.Run(new HiddenStart(form));
                else Application.Run(form);
            }
        }

        static bool Ask(string notice, bool optional)
        {
            return MessageBox.Show(notice + "\n\n¿Permitir?" + (optional ? " (opcional)" : ""), "Tokens Claude Code", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        }
    }

    // Arranque oculto (inicio de sesión con "oculto en la bandeja"): el bucle vive aunque la ventana no se muestre.
    class HiddenStart : ApplicationContext
    {
        public HiddenStart(Form form)
        {
            form.FormClosed += (s, e) => ExitThread();
            form.CreateControl();
            var h = form.Handle; // crea la ventana (y el ícono de la bandeja) sin mostrarla
        }
    }
}
