// ============================================================
// 1) DeckSoft.cs  (ARQUIVO NOVO)
// ============================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Threading;
using Spectre.Console;

namespace SaladXRayPanel
{
    static partial class EventLog
    {
        public enum DeckTab { Hard, Soft, Log, Gpu }

        // mesmo começo de antes: grade desligada (LOG). O T gira HARD > SOFT > LOG
        public static DeckTab CurTab { get; private set; } = DeckTab.Log;
        public static bool GridOn => CurTab == DeckTab.Hard;
        public static string NextTabName => CurTab switch { DeckTab.Hard => "SOFT", DeckTab.Soft => "LOG", DeckTab.Log => "GPU", _ => "HARD" };

        public static void ToggleGrid()
        {
CurTab = CurTab switch { DeckTab.Hard => DeckTab.Soft, DeckTab.Soft => DeckTab.Log, DeckTab.Log => DeckTab.Gpu, _ => DeckTab.Hard };
            if (CurTab == DeckTab.Soft) SoftStart(); else SoftStop();
        }

        // ---------------- dados ----------------
        sealed class SoftProc
        {
            public int Pid, Parent, Count;
            public string Name, Grp;
            public double Cpu, Ram, Net;        // próprio
            public double TCpu, TRam, TNet;     // com os filhos (como o Task Manager)
            public List<SoftProc> Kids = new List<SoftProc>();
        }

        sealed class SoftGroup
        {
            public string Key, Title;
            public List<SoftProc> Roots = new List<SoftProc>();
            public double Cpu, Ram, Net;
            public int Count;
        }

        sealed class SoftRow
        {
            public string Key, Label;
            public int Depth;
            public bool Group, HasKids, Open;
            public double Cpu, Ram, Net;
        }

        static SoftGroup[] _soft = Array.Empty<SoftGroup>();
        static Dictionary<int, (ulong cpu, ulong ts, ulong io)> _softPrev = new Dictionary<int, (ulong cpu, ulong ts, ulong io)>();
        static Timer _softTimer;
        static int _softBusy;

        static readonly HashSet<string> _softOpen = new HashSet<string>();
        static string _softSelKey = "g:app";
        static int _softTop;

        static void SoftStart()
        {
            if (_softTimer != null) return;
            _softPrev = new Dictionary<int, (ulong cpu, ulong ts, ulong io)>();   // 1ª amostra não mede delta velho
            _softTimer = new Timer(_ => SoftSample(), null, 0, 2000);
        }

        static void SoftStop()
        {
            _softTimer?.Dispose();
            _softTimer = null;
        }

        static string SoftGroupOf(string wmiName)
        {
            string n = wmiName.ToLowerInvariant();
            int h = n.IndexOf('#');
            if (h > 0) n = n.Substring(0, h);
            if (n.Contains("xray")) return null;
            if (n == "salad" || n == "salad (amd edition)") return "app";
            if (n.Contains("bootstrapper") || n.Contains("salad bowl") || n.Contains("saladbowl")) return "bts";
            if (n.Contains("bowl")) return "svc";
            return null;
        }

        static string SoftClean(string wmiName)
        {
            int h = wmiName.IndexOf('#');
            return (h > 0 ? wmiName.Substring(0, h) : wmiName) + ".exe";
        }

        static void SoftTotals(SoftProc p, int depth)
        {
            p.TCpu = p.Cpu; p.TRam = p.Ram; p.TNet = p.Net; p.Count = 1;
            if (depth > 64) return;
            foreach (var k in p.Kids)
            {
                SoftTotals(k, depth + 1);
                p.TCpu += k.TCpu; p.TRam += k.TRam; p.TNet += k.TNet; p.Count += k.Count;
            }
            p.Kids.Sort((a, b) => b.TRam.CompareTo(a.TRam));
        }

        static void SoftSample()
        {
            if (Interlocked.Exchange(ref _softBusy, 1) == 1) return;
            try
            {
                int cores = Math.Max(1, Environment.ProcessorCount);
                var prev = _softPrev;
                var raw = new Dictionary<int, (ulong cpu, ulong ts, ulong io)>();
                var all = new Dictionary<int, SoftProc>();

                using (var s = new ManagementObjectSearcher(
                    "SELECT Name, IDProcess, CreatingProcessID, PercentProcessorTime, Timestamp_Sys100NS, WorkingSetPrivate, IOOtherBytesPersec FROM Win32_PerfRawData_PerfProc_Process"))
                using (var col = s.Get())
                {
                    foreach (ManagementObject o in col)
                    {
                        using (o)
                        {
                            string name = o["Name"]?.ToString();
                            if (string.IsNullOrEmpty(name) || name == "_Total" || name == "Idle") continue;
                            int pid = Convert.ToInt32(o["IDProcess"] ?? 0);
                            if (pid <= 0) continue;

                            ulong cpu = Convert.ToUInt64(o["PercentProcessorTime"] ?? 0);
                            ulong ts  = Convert.ToUInt64(o["Timestamp_Sys100NS"] ?? 0);
                            ulong ws  = Convert.ToUInt64(o["WorkingSetPrivate"] ?? 0);
                            ulong io  = Convert.ToUInt64(o["IOOtherBytesPersec"] ?? 0);

                            var p = new SoftProc
                            {
                                Pid = pid,
                                Parent = Convert.ToInt32(o["CreatingProcessID"] ?? 0),
                                Name = SoftClean(name),
                                Grp = SoftGroupOf(name),
                                Ram = ws / (1024.0 * 1024.0),
                            };

                            raw[pid] = (cpu, ts, io);
                            if (prev.TryGetValue(pid, out var pv))
                            {
                                long dT = (long)ts - (long)pv.ts;
                                if (dT > 0)
                                {
                                    long dC = (long)cpu - (long)pv.cpu;
                                    if (dC >= 0) p.Cpu = Math.Clamp(dC / (double)dT * 100.0 / cores, 0, 100);
                                    long dI = (long)io - (long)pv.io;
                                    if (dI >= 0) p.Net = dI / (dT / 1e7) * 8.0;     // bits/s
                                }
                            }
                            all[pid] = p;
                        }
                    }
                }
                _softPrev = raw;

                // quem não é Salad herda o grupo do pai (filhos, netos...)
                foreach (var p in all.Values)
                {
                    if (p.Grp != null) continue;
                    int cur = p.Parent, hop = 0;
                    while (hop++ < 32 && all.TryGetValue(cur, out var a))
                    {
                        if (a.Grp != null) { p.Grp = a.Grp; break; }
                        cur = a.Parent;
                    }
                }

                var groups = new[]
                {
                    new SoftGroup { Key = "app", Title = "Salad (App)" },
                    new SoftGroup { Key = "svc", Title = "SaladBowl (Svc)" },
                    new SoftGroup { Key = "bts", Title = "Bootstrapper (Bts)" },
                };

                foreach (var p in all.Values)
                {
                    if (p.Grp == null) continue;
                    if (all.TryGetValue(p.Parent, out var par) && par.Pid != p.Pid && par.Grp == p.Grp)
                        par.Kids.Add(p);
                    else
                        groups.First(x => x.Key == p.Grp).Roots.Add(p);
                }

                foreach (var gp in groups)
                {
                    foreach (var r in gp.Roots)
                    {
                        SoftTotals(r, 0);
                        gp.Cpu += r.TCpu; gp.Ram += r.TRam; gp.Net += r.TNet; gp.Count += r.Count;
                    }
                    gp.Cpu = Math.Min(100, gp.Cpu);
                    gp.Roots.Sort((a, b) => b.TRam.CompareTo(a.TRam));
                }

                _soft = groups;
            }
            catch { }
            finally { Interlocked.Exchange(ref _softBusy, 0); }
        }

        static void SoftAdd(List<SoftRow> rows, SoftProc p, int depth)
        {
            string k = "p:" + p.Pid;
            bool has = p.Kids.Count > 0;
            bool open = has && _softOpen.Contains(k);
            rows.Add(new SoftRow
            {
                Key = k, Label = $"{p.Name} [{p.Pid}]", Depth = depth, HasKids = has, Open = open,
                Cpu = p.TCpu, Ram = p.TRam, Net = p.TNet,
            });
            if (open && depth < 16) foreach (var c in p.Kids) SoftAdd(rows, c, depth + 1);
        }

        static List<SoftRow> SoftRows()
        {
            var gs = _soft;
            var rows = new List<SoftRow>();
            foreach (var gp in gs)
            {
                string gk = "g:" + gp.Key;
                bool has = gp.Roots.Count > 0;
                bool open = has && _softOpen.Contains(gk);
                rows.Add(new SoftRow
                {
                    Key = gk, Label = has ? $"{gp.Title} · {gp.Count}" : $"{gp.Title} · offline",
                    Depth = 0, Group = true, HasKids = has, Open = open,
                    Cpu = gp.Cpu, Ram = gp.Ram, Net = gp.Net,
                });
                if (open) foreach (var r in gp.Roots) SoftAdd(rows, r, 1);
            }
            return rows;
        }

        static int SoftSelIndex(List<SoftRow> rows)
        {
            int i = rows.FindIndex(r => r.Key == _softSelKey);
            if (i < 0 && rows.Count > 0) { i = 0; _softSelKey = rows[0].Key; }
            return i;
        }

        // ↑ ↓ move, Enter / Espaço abre e fecha. Só age na aba SOFT; devolve true quando consumiu a tecla
        public static bool SoftKey(ConsoleKey k)
        {
            if (CurTab != DeckTab.Soft) return false;
            if (k != ConsoleKey.UpArrow && k != ConsoleKey.DownArrow && k != ConsoleKey.Enter && k != ConsoleKey.Spacebar)
                return false;

            var rows = SoftRows();
            if (rows.Count == 0) return true;
            int i = SoftSelIndex(rows);

            if (k == ConsoleKey.UpArrow) { i = Math.Max(0, i - 1); _softSelKey = rows[i].Key; }
            else if (k == ConsoleKey.DownArrow) { i = Math.Min(rows.Count - 1, i + 1); _softSelKey = rows[i].Key; }
            else if (rows[i].HasKids)
            {
                string key = rows[i].Key;
                if (!_softOpen.Remove(key)) _softOpen.Add(key);
            }
            return true;
        }

        sealed partial class DeckFrame
        {
            static void DrawTabs(Action<int, int, string, Style> put, int row, int c0)
            {
                var off = new Style(new Color(190, 222, 58), new Color(30, 84, 48), Decoration.Bold);
                var items = new (string t, DeckTab id)[] { (" HARD ", DeckTab.Hard), (" SOFT ", DeckTab.Soft), (" LOG ", DeckTab.Log) };
                int c = c0;
                foreach (var (t, id) in items)
                {
                    var st = CurTab == id ? tabS : off;
                    for (int i = 0; i < t.Length; i++) put(row, c + i, t[i].ToString(), st);
                    c += t.Length + 1;
                }
            }

            static string SoftRam(double mb) => mb >= 1024 ? $"{mb / 1024.0:F2}G" : $"{mb:F0}M";

            static string SoftNet(double bps)
            {
                if (bps < 1000) return $"{bps:F0} bps";
                if (bps < 1000000) return $"{bps / 1000.0:F1} Kbps";
                return $"{bps / 1000000.0:F1} Mbps";
            }

            static void DrawSoft((string ch, Style st)[,] g, int W, int pl, int pr, int pt, int pb)
            {
                int cx0 = pl + 2, cx1 = pr - 2, cw = cx1 - cx0 + 1;
                int H = g.GetLength(0);
                if (cw < 40) return;

                void P(int r, int c, string ch, Style st) { if (r >= 0 && r < H && c >= 0 && c < W) g[r, c] = (ch, st); }
                void Txt(int r, int c, string s, Style st, int max) { for (int i = 0; i < s.Length && i < max; i++) P(r, c + i, s[i].ToString(), st); }
                void Right(int r, int x, int w, string s, Style st)
                {
                    if (s.Length > w) s = s.Substring(0, w);
                    Txt(r, x + w - s.Length, s, st, w);
                }

                // colunas: nome | CPU(6) | RAM(8) | NET(11)
                int nameW = cw - 28;
                int xCpu = cx0 + nameW + 1, xRam = xCpu + 7, xNet = xRam + 9;

                int r0 = pt + 2;
                int first = r0 + 2, last = pb - 2;
                int vis = last - first + 1;
                if (vis < 1) return;

                Txt(r0, cx0, "PROCESS", gridLabel, nameW);
                Right(r0, xCpu, 6, "CPU", gridLabel);
                Right(r0, xRam, 8, "RAM", gridLabel);
                Right(r0, xNet, 11, "NET", gridLabel);
                for (int c = cx0; c <= cx1; c++) P(r0 + 1, c, "─", gridRule);

                var rows = SoftRows();
                if (rows.Count == 0)
                {
                    Txt(first, cx0, "sampling processes…", gridLabel, cw);
                }
                else
                {
                    int sel = SoftSelIndex(rows);
                    if (sel < _softTop) _softTop = sel;
                    if (sel >= _softTop + vis) _softTop = sel - vis + 1;
                    _softTop = Math.Max(0, Math.Min(_softTop, Math.Max(0, rows.Count - vis)));

                    var selBg = new Color(0, 70, 80);
                    Style S(Style s, bool on) => on ? new Style(s.Foreground, selBg, s.Decoration) : s;

                    for (int k = 0; k < vis && _softTop + k < rows.Count; k++)
                    {
                        int idx = _softTop + k;
                        var row = rows[idx];
                        int r = first + k;
                        bool on = idx == sel;

                        if (on) for (int c = cx0; c <= cx1; c++) P(r, c, " ", S(gridLabel, true));

                        string mark = row.HasKids ? (row.Open ? "▾ " : "▸ ") : "  ";
                        string name = new string(' ', row.Depth * 2) + mark + row.Label;
                        if (name.Length > nameW) name = nameW > 1 ? name.Substring(0, nameW - 1) + "…" : "";

                        Txt(r, cx0, name, S(row.Group ? gridTitle : gridLabel, on), nameW);

                        bool live = !(row.Group && !row.HasKids);
                        Style vs = S(gridVal, on);
                        Right(r, xCpu, 6, live ? $"{row.Cpu:F1}%" : "--", row.Cpu >= 90 ? S(gridWarn, on) : vs);
                        Right(r, xRam, 8, live ? SoftRam(row.Ram) : "--", vs);
                        Right(r, xNet, 11, live ? SoftNet(row.Net) : "--", vs);
                    }

                    string hint = $"↑↓ select · Enter open/close · T tabs · {sel + 1}/{rows.Count}";
                    Txt(pb - 1, cx0, hint, gridLabel, cw);
                    return;
                }

                Txt(pb - 1, cx0, "↑↓ select · Enter open/close · T tabs", gridLabel, cw);
            }
        }
    }
}



