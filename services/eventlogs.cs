using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace SaladXRayPanel
{
    static partial class EventLog
    {
        const int MAX = 300;                       // histórico guardado
        public const int COMPACT_LINES = 3;        // modo mirrado
        public const int EXPANDED_LINES = 24;      // modo syslog
        public const int TV_LINES = 23;            // E aberto na tela L (3 do compacto + 20 que a placa perde)

        record Entry(string Time, string Lvl, string Msg);

        static readonly List<Entry> _buf = new();
        static readonly object _lk = new();

        public enum Filter { All, Err, Wrn }
		public static Filter View { get; private set; } = Filter.All;
		public static bool ShowWrn { get; private set; }   // R: padrão desligado
		public static bool ShowErr { get; private set; }   // R: padrão desligado
		static string _lastLvl = "";
		public static bool ErrorsOnly
		{
			get => View == Filter.Err;
			set => View = value ? Filter.Err : Filter.All;
		}
		public static void CycleView() { lock (_lk) { View = (Filter)(((int)View + 1) % 3); _scroll = 0; } }
		// R: off/off -> WRN -> ERR -> os dois -> off/off
		public static void CycleLevels()
		{
			lock (_lk)
			{
				int s = ((ShowWrn ? 1 : 0) + (ShowErr ? 2 : 0) + 1) % 4;
				ShowWrn = (s & 1) != 0;
				ShowErr = (s & 2) != 0;
				_scroll = 0;
			}
		}
		public static void ToggleWrn() => CycleLevels();   // compatibilidade com o Program.cs atual

        public static SaladXRayPanel.Services.EnvironmentState Env { get; set; }
        public static bool SysInfo { get; private set; }
        public static void ToggleSysInfo() => SysInfo = !SysInfo;		

        // rolagem: 0 = cola no fim (tail); N = N linhas acima
        static int _scroll;
        public static int Scroll => _scroll;
        public static void ScrollUp(int n)   { lock (_lk) _scroll += n; }
        public static void ScrollDown(int n) { lock (_lk) _scroll = Math.Max(0, _scroll - n); }
        public static void ScrollEnd()       { lock (_lk) _scroll = 0; }
        public static void PageUp()   => ScrollUp(Expanded ? TV_LINES - 1 : COMPACT_LINES);
        public static void PageDown() => ScrollDown(Expanded ? TV_LINES - 1 : COMPACT_LINES);
        public enum ViewMode { Compact, Expanded, Deck }
        public static ViewMode Mode { get; private set; } = ViewMode.Compact;
        public static bool Expanded => Mode == ViewMode.Expanded;
        public static bool IsDeck   => Mode == ViewMode.Deck;
        public static void Toggle() => Mode = (ViewMode)(((int)Mode + 1) % 3);
		public const int W4_EXTRA_LINES = 7;
        public static int W4Lines => Expanded ? COMPACT_LINES + W4_EXTRA_LINES : COMPACT_LINES;   // 3 ou 10 de escrita (painel 5 ou 12)
        public static void ToggleW4() => Mode = Expanded ? ViewMode.Compact : ViewMode.Expanded; // na W4 só alterna compacto/expandido
		
        static readonly Regex LogRx = new(
            @"^\d{4}-\d{2}-\d{2}\s+(\d{2}:\d{2}:\d{2})\.\d+\s+[-+]\d{2}:\d{2}\s+\[(\w{3})\]\s+(.*)$",
            RegexOptions.Compiled);

        // substitui o AddLogToScreen do legado
        public static void Push(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            line = line.Replace('\t', ' ').TrimEnd();

            var m = LogRx.Match(line.TrimStart());
            var e = m.Success
                ? new Entry(m.Groups[1].Value, m.Groups[2].Value.ToUpperInvariant(), m.Groups[3].Value)
                : new Entry(DateTime.Now.ToString("HH:mm:ss"), "   ", line.Trim());   // continuação (stack trace)

            lock (_lk)
            {
                _buf.Add(e);
				// rolando: segura a janela no mesmo lugar quando chega log novo
				if (e.Lvl.Trim().Length > 0) _lastLvl = e.Lvl;
				if (_scroll > 0 && Visible(e, _lastLvl)) _scroll++;
                if (_buf.Count > MAX) _buf.RemoveRange(0, _buf.Count - MAX);
            }
        }

        static (List<Entry> rows, int total, int srcCount) Snapshot(int n)
        {
            lock (_lk)
            {
                var src = Filtered();
                _scroll = Math.Clamp(_scroll, 0, Math.Max(0, src.Count - n));
                var rows = src.Skip(Math.Max(0, src.Count - n - _scroll)).Take(n).ToList();
                return (rows, _buf.Count, src.Count);
            }
        }

        public static IRenderable BuildPanel(int width = 0, int lines = 0) => new Box(width, lines);

        // --- contorno com degrau ---
        public static IRenderable BuildRiseLeft(int w)  => new Rise(w, true);    // 1 linha, canto esquerdo (╮)
        public static IRenderable BuildRiseRight(int w) => new Rise(w, false);   // 1 linha, canto direito (╭)
        public static IRenderable BuildPanelStepped(int l, int b, int r, int lines = 0) => new Stepped(l, b, r, lines);

        // expanded
        static readonly Color NEON_C = new Color(0, 255, 230);
        static readonly Color DIM_C  = new Color(0, 110, 120);
        static readonly Style neonS = new Style(NEON_C);
        static readonly Style dimS  = new Style(DIM_C);
        static readonly Style tabS  = new Style(Color.Black, NEON_C, Decoration.Bold);

        static Color LvlC(string l) => l switch
        {
            "ERR" or "FTL" => Color.Red,
            "WRN"          => Color.Yellow,
            "INF"          => Color.Grey,
            _              => Color.Grey35
        };

        // emite uma linha de peças, cortando/completando até W colunas
        static IEnumerable<Segment> Emit(List<(string t, Style s)> parts, int W)
        {
            int used = 0;
            foreach (var (t, s) in parts)
            {
                if (used >= W) break;
                string x = t.Length > W - used ? t.Substring(0, W - used) : t;
                used += x.Length;
                yield return new Segment(x, s);
            }
            if (used < W) yield return new Segment(new string(' ', W - used));
            yield return Segment.LineBreak;
        }

		static string _logFileNameCache = "--";
		static DateTime _logFileNameAt = DateTime.MinValue;

		public static string LogFileName
		{
			get
			{
				if ((DateTime.UtcNow - _logFileNameAt).TotalSeconds < 5) return _logFileNameCache;
				_logFileNameAt = DateTime.UtcNow;

				try
				{
					string dir = ResolveSaladLogDir();
					if (System.IO.Directory.Exists(dir))
					{
						System.IO.FileInfo best = null;
						foreach (var f in new System.IO.DirectoryInfo(dir).GetFiles("log-*.txt"))
							if (best == null || f.LastWriteTime > best.LastWriteTime) best = f;

						if (best != null) _logFileNameCache = best.Name;
					}
				}
				catch { }

				return _logFileNameCache;
			}
		}

		static string ResolveSaladLogDir()
		{
			string candidate = System.IO.Path.Combine(
				Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Salad", "logs");
			if (System.IO.Directory.Exists(candidate)) return candidate;

			try
			{
				using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Salad Technologies\Salad");
				var installPath = key?.GetValue("InstallLocation") as string;
				if (!string.IsNullOrWhiteSpace(installPath))
				{
					var reg = System.IO.Path.Combine(installPath, "logs");
					if (System.IO.Directory.Exists(reg)) return reg;
				}
			}
			catch { }

			return candidate;
		}

        // ------------------------------------------------------------------
        static readonly Style nameS = new Style(NEON_C, null, Decoration.Bold);
        static readonly Style valS  = new Style(Color.White);
        static readonly Style midS  = new Style(Color.Grey);

        // cores do Dashboard legacy (mesmos nomes do markup: [green] [blue] [magenta] [cyan] [yellow bold])
        static readonly Style appS = Style.Parse("green");
        static readonly Style svcS = Style.Parse("blue");
        static readonly Style osS  = Style.Parse("magenta");
        static readonly Style xryS = Style.Parse("yellow bold");
        static readonly Style logS = Style.Parse("cyan");

        // título do meio: SYSLOG = nome do log (cyan) | SYSINFO = Windows (magenta)
        static Style CenterStyle => SysInfo ? osS : logS;

        // " Uptime 12:34:56 ": "Uptime" amarelo bold, hora em branco (SYSINFO); SYSLOG segue igual
        static List<(string t, Style s)> TagParts(string tag, Style dflt)
        {
            if (!SysInfo || tag.Length < 8) return new List<(string t, Style s)> { (tag, dflt) };
            if (tag.Substring(1, 3) == "Os:")
                return new List<(string t, Style s)>
                {
                    (tag.Substring(0, 1), dflt),
                    (tag.Substring(1, 3), osS),     // "Os:" magenta, igual ao título do Windows
                    (tag.Substring(4), valS),       // hora em branco
                };
            return new List<(string t, Style s)>
            {
                (tag.Substring(0, 1), dflt),
                (tag.Substring(1, 6), xryS),
                (tag.Substring(7), valS),
            };
        }

        static string CenterTitle() => SysInfo ? (Env?.OsDisplayName ?? "--") : LogFileName;

		static List<(string t, Style s)> SysBars() => new List<(string t, Style s)>
		{
			(" ", dimS),
			("▰", xryS),   // Xry  amarelo
			("▰", osS),    // Os   magenta
			("▰", appS),   // App  verde
			("▰", svcS),   // Svc  azul
			(" ", dimS),
		};

		static string OsUptime()
				{
					var b = Env?.OsBootTime ?? DateTime.MinValue;
					if (b == DateTime.MinValue) return "--:--:--";
					return SaladXRayPanel.Services.EnvironmentState.Uptime(b);
				}

        static string TagText(int shown, int total) =>
            SysInfo
                ? $" Uptime {OsUptime()} "
                : $" {ViewTag()}{(_scroll > 0 ? "↑" + _scroll + " " : "")}{shown}/{total} ";

		static string ViewTag() =>
			View == Filter.Err ? "ERR ONLY " : View == Filter.Wrn ? "WRN ONLY " : "";

		static bool LvlOn(string lvl) => lvl switch
		{
			"WRN"          => ShowWrn,
			"ERR" or "FTL" => ShowErr,
			_              => true
		};

		// blk = nível do bloco atual (o stack trace herda o nível da linha anterior)
		static bool Visible(Entry e, string blk) => View switch
		{
			Filter.Err => e.Lvl == "ERR" || e.Lvl == "FTL",   // F ignora o R
			Filter.Wrn => e.Lvl == "WRN",                     // F ignora o R
			_          => LvlOn(blk)
		};

		// chamar dentro do lock
		static List<Entry> Filtered()
		{
			if (View == Filter.All && ShowWrn && ShowErr) return _buf;
			var res = new List<Entry>();
			string blk = "";
			foreach (var x in _buf)
			{
				if (x.Lvl.Trim().Length > 0) blk = x.Lvl;
				if (Visible(x, blk)) res.Add(x);
			}
			return res;
		}

		public static (int err, int wrn) Counts()
		{
			lock (_lk)
				return (_buf.Count(x => x.Lvl == "ERR" || x.Lvl == "FTL"), _buf.Count(x => x.Lvl == "WRN"));
		}

		static void Purge(Func<string, bool> drop)
		{
			lock (_lk)
			{
				bool d = false;
				_buf.RemoveAll(x => { if (x.Lvl.Trim().Length > 0) d = drop(x.Lvl); return d; });  // leva o stack junto
				_scroll = 0;
			}
		}
		public static void ClearErrors()   => Purge(l => l == "ERR" || l == "FTL");
		public static void ClearWarnings() => Purge(l => l == "WRN");
		public static void ClearAll()      { lock (_lk) { _buf.Clear(); _scroll = 0; } }
		public static void ClearCurrent()
		{
			if (View == Filter.Err) ClearErrors();
			else if (View == Filter.Wrn) ClearWarnings();      // em ALL não faz nada
		}

		// rodapé: corta por prioridade (F > contadores > R > C) conforme o espaço
		static List<(string t, Style s)> FilterBar(int room)
		{
			var (ne, nw) = Counts();
			var red = new Style(Color.Red, null, Decoration.Bold);
			var yel = new Style(Color.Yellow);
			var items = new List<(string t, Style s, int pri)>
			{
				(View == Filter.Err ? "[F] ERR ONLY " : View == Filter.Wrn ? "[F] WRN ONLY " : "[F] ALL ",
				 View == Filter.Err ? red : View == Filter.Wrn ? yel : dimS, 0),
				("ERR " + ne + " ", ne > 0 ? red : dimS, 1),
				("WRN " + nw + " ", nw > 0 ? yel : dimS, 1),
			};
			if (View != Filter.All) items.Add(("[C] CLEAR ", View == Filter.Err ? red : yel, 3));

			var keep = new bool[items.Count]; int used = 0;
			foreach (int i in Enumerable.Range(0, items.Count).OrderBy(i => items[i].pri))
				if (used + items[i].t.Length <= room) { keep[i] = true; used += items[i].t.Length; }
			return items.Where((_, i) => keep[i]).Select(x => (x.t, x.s)).ToList();
		}

        // traço ───── título ───── centralizado dentro de `fill` colunas
        static List<(string t, Style s)> FilterBadge() => new List<(string t, Style s)>
        {
            (ShowWrn ? "WRN on" : "WRN off", ShowWrn ? new Style(Color.Yellow, null, Decoration.Bold) : dimS),
            ("  ", dimS),
            (ShowErr ? "ERR on" : "ERR off", ShowErr ? new Style(Color.Red, null, Decoration.Bold) : dimS),
            (" [R]", dimS),
        };

        // traço ───── título │ WRN off  ERR off [R] ───── centralizado dentro de `fill` colunas
        static List<(string t, Style s)> TitleFill(int fill, string title, bool uptimeBadge = false)
        {
            var l = new List<(string t, Style s)>();
            if (fill <= 0) return l;
            title ??= "";

            // SYSINFO na W4: título │ ──── Uptime ─── (o "Os: hora" vem no canto direito)
            if (SysInfo && uptimeBadge && title.Length > 0 && title.Length + 15 <= fill)
            {
                int free = fill - (title.Length + 12);
                int g1 = free / 3, g2 = free / 3, g3 = free - g1 - g2;
                l.Add((new string('─', g1), dimS));
                l.Add((" " + title + " ", CenterStyle));
                l.Add(("│ ", dimS));
                l.Add((new string('─', g2), dimS));
                l.Add((" Uptime ", new Style(Color.Grey70)));
                l.Add((new string('─', g3), dimS));
                return l;
            }

            // badge só no SYSLOG e só se couber inteira (senão some e o título volta ao normal)
            var badge = SysInfo ? new List<(string t, Style s)>() : FilterBadge();

            int bw = badge.Sum(x => x.t.Length);
            if (bw > 0 && title.Length + bw + 9 > fill) { badge.Clear(); bw = 0; }

            if (bw == 0 && title.Length > fill - 4)
                title = fill - 4 >= 6 ? title.Substring(0, fill - 5) + "…" : "";
            if (title.Length == 0) { l.Add((new string('─', fill), dimS)); return l; }

            int tw = title.Length + 2 + (bw > 0 ? 2 + bw + 1 : 0);
            int left = (fill - tw) / 2;
            l.Add((new string('─', left), dimS));
            l.Add((" " + title + " ", CenterStyle));
            if (bw > 0) { l.Add(("│ ", dimS)); l.AddRange(badge); l.Add((" ", dimS)); }
            l.Add((new string('─', fill - left - tw), dimS));
            return l;
        }

        // 1 linha do SYSINFO: Salad / SaladBowl / SaladXRay
        static List<(string t, Style s)> InfoParts(int r, int cw)
        {
            var p = new List<(string t, Style s)>();
            var e = Env;
            if (e == null || r > 2) return p;

            string name, ver, net, up, lbl; double cpu, ram; Style rs;
            if (r == 0)      { name = "Salad";     lbl = "App:"; rs = appS; ver = e.SaladVersion;     cpu = e.SaladCpuUsage;     ram = e.SaladRam;     net = e.SaladNetwork;     up = SaladXRayPanel.Services.EnvironmentState.Uptime(e.SaladStartTime); }
            else if (r == 1) { name = "SaladBowl"; lbl = "Svc:"; rs = svcS; ver = e.SaladBowlVersion; cpu = e.SaladBowlCpuUsage; ram = e.SaladBowlRam; net = e.SaladBowlNetwork; up = SaladXRayPanel.Services.EnvironmentState.Uptime(e.SaladBowlStartTime); }
            else             { name = "SaladXRay"; lbl = "Xry:"; rs = xryS; ver = e.XRayVersion;      cpu = e.XRayCpuUsage;      ram = e.XRayRam;      net = "--";               up = SaladXRayPanel.Services.EnvironmentState.Uptime(e.AppStartTime); }

            string v = (ver ?? "").Trim().TrimStart('v', 'V');
            string head = v.Length == 0 ? name + " --" : name + " v" + v;
            string ramTxt = ram >= 1024 ? $"{ram / 1024.0:F2}G" : $"{ram:F0}M";
            up = up ?? "--";

            var left = new List<(string t, Style s)>
            {
                (head.PadRight(20), rs),                      // nome + versão na cor da linha (legacy)
                ($"{cpu:F1}%".PadLeft(6) + "  ", valS),
                (ramTxt.PadLeft(6) + "  ", valS),
                ("NET ", dimS),
                ((net ?? "--").PadLeft(10) + "  ", valS),
            };
            p.AddRange(left);

            // "App: 00:00:00" colado à direita: rótulo colorido, hora em branco
            const int RIGHT_GAP = 2;
            int used = left.Sum(x => x.t.Length);
            int gap = Math.Max(1, cw - RIGHT_GAP - used - (lbl.Length + 1 + up.Length));
            p.Add((new string(' ', gap), valS));
            p.Add((lbl, rs));
            p.Add((" " + up, valS));
            return p;
        }

        static IEnumerable<Segment> InfoSegments(int r, int cw)
        {
            int used = 0;
            foreach (var (t, s) in InfoParts(r, cw))
            {
                if (used >= cw) break;
                string x = t.Length > cw - used ? t.Substring(0, cw - used) : t;
                used += x.Length;
                yield return new Segment(x, s);
            }
            if (used < cw) yield return new Segment(new string(' ', cw - used));
        }

        sealed class Rise : IRenderable
        {
            readonly int _w; readonly bool _left;
            public Rise(int w, bool left) { _w = w; _left = left; }

            public Measurement Measure(RenderOptions o, int maxWidth) => new Measurement(_w, _w);

            public IEnumerable<Segment> Render(RenderOptions o, int maxWidth)
            {
                int W = Math.Min(_w, maxWidth);
                var (rows, total, _) = Snapshot(Expanded ? TV_LINES : COMPACT_LINES);
                var p = new List<(string t, Style s)>();

                if (_left)
                {
                    p.Add(("╱", neonS)); p.Add(("━━", neonS)); p.Add((SysInfo ? " SYSINFO " : " SYSLOG ", tabS));
					if (W >= 16)
					{
						if (SysInfo)
						{
							p.Add(("▰", dimS));
							p.Add(("▰", neonS));
							p.Add(("▰", dimS));
						}
						else
						{
							p.Add(("▰", dimS));
							p.Add(("▰", neonS));
							p.Add(("▰", dimS));
							p.Add(("▰", neonS));
						}
					}
                    int fill = W - p.Sum(x => x.t.Length) - 1;
                    if (fill > 0) p.Add((new string('─', fill), dimS));
                    p.Add(("╲", neonS));
                }
                else
                {
				string tag = SysInfo ? " Uptime " : TagText(rows.Count, total);   // só a palavra, sem hora
                    int fill = W - 1 - tag.Length - 3 - (SysInfo ? 1 : 0);
                    p.Add(("╱", neonS));                      // corte seco, encostado na placa
                    if (fill > 0) p.Add((new string('─', fill), dimS));
                    p.AddRange(TagParts(tag, dimS));
                    if (SysInfo) p.Add(("─", dimS));          // empurra a palavra para cima dos tempos
                    p.Add(("━━", neonS)); p.Add(("╲", neonS));
                }
                foreach (var s in Emit(p, W)) yield return s;
            }
        }
        // ------------------------------------------------------------------
        // resto do painel: linha do degrau (╰───╯ sob a placa) + logs + base
        sealed class Stepped : IRenderable
        {
            readonly int _l, _b, _r, _lines;
            public Stepped(int l, int b, int r, int lines = 0) { _l = l; _b = b; _r = r; _lines = lines; }

            public Measurement Measure(RenderOptions o, int maxWidth) => new Measurement(_l + _b + _r, _l + _b + _r);

            public IEnumerable<Segment> Render(RenderOptions o, int maxWidth)
            {
                int W = _l + _b + _r;
                if (W > maxWidth || _l < 3 || _r < 3)        // sem espaço: cai no painel reto
                {
                    foreach (var s in new Box(maxWidth).Render(o, maxWidth)) yield return s;
                    yield break;
                }

                int n = _lines > 0 ? _lines : COMPACT_LINES;
                var (rows, total, srcCount) = Snapshot(n);

                // linha do degrau
                yield return new Segment("│", dimS);
                yield return new Segment(new string(' ', _l - 1));
                foreach (var (t, s) in TitleFill(_b, CenterTitle())) yield return new Segment(t, s);
                string osUp = OsUptime();
                if (SysInfo && _r - 1 >= osUp.Length + 8)
                {
                    // " Os: hh:mm:ss" na mesma coluna dos tempos (App: / Svc: / Xry:)
                    yield return new Segment(new string(' ', _r - 1 - 8 - osUp.Length));
                    yield return new Segment(" ");
                    yield return new Segment("Os:", osS);
                    yield return new Segment(" " + osUp, valS);
                    yield return new Segment("   ");
                }
                else yield return new Segment(new string(' ', _r - 1));
                yield return new Segment("│", dimS);
                yield return Segment.LineBreak;

                // corpo
                int cw = W - 4;
                int mw = Math.Max(0, cw - 13);
                for (int r = 0; r < n; r++)
                {
                    Entry e = r < rows.Count ? rows[r] : null;

                    if (SysInfo)
                    {
                        yield return new Segment("│", dimS);
                        yield return new Segment(" ");
                        foreach (var seg in InfoSegments(r, cw)) yield return seg;
                        yield return new Segment(" ");
                        yield return new Segment("│", dimS);
                        yield return Segment.LineBreak;
                        continue;
                    }

                    string lb = "│"; Style ls = dimS;
                    if (e != null && (e.Lvl == "ERR" || e.Lvl == "FTL")) { lb = "┃"; ls = new Style(Color.Red); }
                    else if (e != null && e.Lvl == "WRN")                { lb = "┃"; ls = new Style(Color.Yellow); }
                    yield return new Segment(lb, ls);
                    yield return new Segment(" ");

                    if (e != null)
                    {
                        var lc = LvlC(e.Lvl);
                        string msg = e.Msg.Length > mw ? e.Msg.Substring(0, Math.Max(0, mw - 1)) + "…" : e.Msg;
                        yield return new Segment(e.Time.PadRight(8).Substring(0, 8) + " ", dimS);
                        yield return new Segment(e.Lvl.PadRight(3).Substring(0, 3), new Style(lc, null, Decoration.Bold));
                        yield return new Segment(" ");
                        yield return new Segment(msg.PadRight(mw), new Style(e.Lvl == "ERR" || e.Lvl == "WRN" || e.Lvl == "FTL" ? lc : Color.Grey));
                    }
                    else if (r == 0 && rows.Count == 0)
                        yield return new Segment("awaiting logs…".PadRight(cw), dimS);
                    else
                        yield return new Segment(new string(' ', cw));

                    yield return new Segment(" ");
                    yield return new Segment("│", dimS);
                    yield return Segment.LineBreak;
                }

                // base
                var bot = new List<(string t, Style s)> { ("╲", neonS), ("━━", neonS), (Expanded ? " [E] COLLAPSE " : " [E] EXPAND ", dimS) };
                var botR = new List<(string t, Style s)> { (" ╱╱╱╱ ", neonS), ("━━", neonS), ("╱", neonS) };
                string sh = SysInfo ? " [S] SYSLOG " : " [S] SYSINFO ";
				if (W - bot.Sum(x => x.t.Length) - botR.Sum(x => x.t.Length) - sh.Length >= 1) bot.Add((sh, dimS));

				if (!SysInfo)
					botR.InsertRange(0, FilterBar(W - bot.Sum(x => x.t.Length) - botR.Sum(x => x.t.Length) - 2));

                                int bfill = W - bot.Sum(x => x.t.Length) - botR.Sum(x => x.t.Length);
                const string KEYS = " PgUp/PgDn/End ";
                if (!SysInfo && bfill >= KEYS.Length + 2)
                {
                    int bl = (bfill - KEYS.Length) / 2;
                    int br = bfill - KEYS.Length - bl;
                    bot.Add((new string('─', bl), dimS));
                    bot.Add((KEYS, dimS));
                    bot.Add((new string('─', br), dimS));
                }
                else if (bfill > 0) bot.Add((new string('─', bfill), dimS));
                bot.AddRange(botR);
                foreach (var s in Emit(bot, W)) yield return s;
            }
        }

        // ------------------------------------------------------------------
        sealed class Box : IRenderable
        {
            static readonly Color NEON = new Color(0, 255, 230);
            static readonly Color DIM  = new Color(0, 110, 120);

            static readonly Style neon = new Style(NEON);
            static readonly Style dim  = new Style(DIM);
            static readonly Style tab  = new Style(Color.Black, NEON, Decoration.Bold);   // aba preenchida

            static Color LvlColor(string l) => l switch
            {
                "ERR" or "FTL" => Color.Red,
                "WRN"          => Color.Yellow,
                "INF"          => Color.Grey,
                _              => Color.Grey35
            };

            static int Len(List<(string t, Style s)> p) => p.Sum(x => x.t.Length);

            readonly int _w, _lines;
            public Box(int width, int lines = 0) { _w = width; _lines = lines; }

            public Measurement Measure(RenderOptions o, int maxWidth) => new Measurement(20, maxWidth);

            public IEnumerable<Segment> Render(RenderOptions o, int maxWidth)
            {
                int W = _w > 0 ? Math.Min(_w, maxWidth) : maxWidth;
                if (W < 20) yield break;

                bool exp = Expanded;
                int n = _lines > 0 ? _lines : (exp ? EXPANDED_LINES : COMPACT_LINES);
                var (rows, total, srcCount) = Snapshot(n);

                // ---------- topo:  ╱━━ SYSLOG ▰▰ ──────── 3/120 ━━╲ ----------
                var top = new List<(string t, Style s)>
                {
                    ("╱", neon), ("━━", neon),
                    (SysInfo ? " SYSINFO " : " SYSLOG ", tab),
                    (exp ? " ▰▰▰▰ " : " ▰▰ ", neon),
                };
				string tag = SysInfo ? $" Os: {OsUptime()} " : TagText(rows.Count, total);
                var topR = new List<(string t, Style s)> { (tag, dim), ("━━", neon), ("╲", neon) };                int fill = W - Len(top) - Len(topR);
                if (fill < 1) { topR[0] = ("", dim); fill = W - Len(top) - Len(topR); }
                if (fill < 0) fill = 0;
                top.AddRange(TitleFill(fill, CenterTitle()));
                if (topR[0].t.Length > 0) { top.AddRange(TagParts(topR[0].t, dim)); top.AddRange(topR.Skip(1)); }
                else top.AddRange(topR);
                foreach (var p in top) yield return new Segment(p.t, p.s);
                yield return Segment.LineBreak;

                // ---------- corpo ----------
                int cw = W - 4;                       // "│ " + conteúdo + " │"
                int mw = Math.Max(0, cw - 13);        // 8 hora + 1 + 3 nível + 1
                int thumb = (exp && srcCount > n) ? Math.Max(1, n * n / srcCount) : 0;

                for (int r = 0; r < n; r++)
                {
                    Entry e = r < rows.Count ? rows[r] : null;

                    // borda esquerda: marca vermelha/amarela em ERR/WRN
                    if (SysInfo)
                    {
                        yield return new Segment("│", dim);
                        yield return new Segment(" ");
                        foreach (var seg in InfoSegments(r, cw)) yield return seg;
                        yield return new Segment(" ");
                        yield return new Segment("│", dim);
                        yield return Segment.LineBreak;
                        continue;
                    }

                    string lb = "│"; Style ls = dim;
                    if (e != null && (e.Lvl == "ERR" || e.Lvl == "FTL")) { lb = "┃"; ls = new Style(Color.Red); }
                    else if (e != null && e.Lvl == "WRN")                { lb = "┃"; ls = new Style(Color.Yellow); }
                    yield return new Segment(lb, ls);
                    yield return new Segment(" ");

                    if (e != null)
                    {
                        var lc = LvlColor(e.Lvl);
                        string msg = e.Msg.Length > mw ? e.Msg.Substring(0, Math.Max(0, mw - 1)) + "…" : e.Msg;
                        yield return new Segment(e.Time.PadRight(8).Substring(0, 8) + " ", dim);
                        yield return new Segment(e.Lvl.PadRight(3).Substring(0, 3), new Style(lc, null, Decoration.Bold));
                        yield return new Segment(" ");
                        yield return new Segment(msg.PadRight(mw), new Style(e.Lvl == "ERR" || e.Lvl == "WRN" || e.Lvl == "FTL" ? lc : Color.Grey));
                    }
                    else if (r == 0 && rows.Count == 0)
                    {
                        yield return new Segment("awaiting logs…".PadRight(cw), dim);
                    }
                    else
                    {
                        yield return new Segment(new string(' ', cw));
                    }

                    yield return new Segment(" ");
                    // borda direita: barra de rolagem no modo syslog (fica embaixo = tail)
                    bool isThumb = thumb > 0 && r >= n - thumb;
                    yield return new Segment(isThumb ? "┃" : "│", isThumb ? neon : dim);
                    yield return Segment.LineBreak;
                }

                // ---------- base:  ╲━━ [E] EXPAND ──────── ╱╱╱╱ ━━╱ ----------
                var bot = new List<(string t, Style s)>
                {
                    ("╲", neon), ("━━", neon),
                    (exp ? " [E] COLLAPSE " : " [E] EXPAND ", dim),
                };
                var botR = SysInfo
                    ? new List<(string t, Style s)> { (" ╱╱ ", neon), ("Uptime", dimS), (" ╱╱ ", neon), ("━━", neon), ("╱", neon) }
                    : new List<(string t, Style s)> { (" ╱╱╱╱ ", neon), ("━━", neon), ("╱", neon) };
                string KEYS = SysInfo ? " [S] SYSLOG " : " [S] SYSINFO ";
                const string PG = " PgUp/PgDn/End ";
                if (W - Len(bot) - Len(botR) - KEYS.Length >= 1) bot.Add((KEYS, dim));   // só se couber
                if (!SysInfo)
					botR.InsertRange(0, FilterBar(W - Len(bot) - Len(botR) - 2));
				int bfill = W - Len(bot) - Len(botR);
                if (bfill < 1) { botR[0] = (" ", neon); bfill = W - Len(bot) - Len(botR); }
                if (bfill < 0) bfill = 0;
                if (!SysInfo && bfill >= PG.Length + 2)
                {
                    int pl = (bfill - PG.Length) / 2;
                    int pr = bfill - PG.Length - pl;
                    bot.Add((new string('─', pl), dim));
                    bot.Add((PG, dim));
                    bot.Add((new string('─', pr), dim));
                }
                else bot.Add((new string('─', bfill), dim));
                bot.AddRange(botR);
                foreach (var p in bot) yield return new Segment(p.t, p.s);
                yield return Segment.LineBreak;
            }
        }
    }
}
