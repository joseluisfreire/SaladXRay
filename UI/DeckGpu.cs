using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Spectre.Console;

namespace SaladXRayPanel
{
    static partial class EventLog
    {
        sealed partial class DeckFrame
        {
            static string GpuMem(double bytes)
            {
                double mb = bytes / (1024.0 * 1024.0);
                return mb >= 1024
                    ? (mb / 1024.0).ToString("0.00", CultureInfo.InvariantCulture) + "G"
                    : mb.ToString("0", CultureInfo.InvariantCulture) + "M";
            }

            static string GpuPct(double? v) => v is null or < 0.5 ? "" : v.Value.ToString("0", CultureInfo.InvariantCulture);

            static string GpuKind(string k) => k switch
            {
                "compositor" => "dwm",
                "browser" => "web",
                "system" => "sys",
                "kernel" => "krnl",
                _ => k
            };

            static void DrawGpu((string ch, Style st)[,] g, int W, int pl, int pr, int pt, int pb)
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

                var sApp = new Style(Color.DeepSkyBlue1);
                var sBrw = new Style(Color.Blue);
                var sShr = new Style(Color.Orange1);
                var sGrn = new Style(Color.Green);
                var sErr = new Style(Color.Red);

                int r0 = pt + 2;
                int last = pb - 2;

                if (!GpuXRay.Snapshot(out var data, out var vram, out var err))
                {
                    Txt(r0, cx0, "GPU XRAY unavailable: " + (err ?? ""), sErr, cw);
                    Txt(pb - 1, cx0, "T tabs", gridLabel, cw);
                    return;
                }

                // ---- resumo de VRAM (1 linha se couber, senão 2) ----
                var segs = new (string l, string v, Style s)[]
                {
                    ("ADAPTER", GpuMem(vram.Adapter), gridLabel),
                    ("APP", GpuMem(vram.App), sApp),
                    ("DWM", GpuMem(vram.Compositor), gridLabel),
                    ("BROWSER", GpuMem(vram.Browser), sBrw),
                    ("SYS", GpuMem(vram.System), gridLabel),
                    ("KERNEL", GpuMem(vram.Kernel), gridLabel),
                    ("SHARED", GpuMem(vram.Shared), sShr),
                    ("UNATTR", GpuMem(vram.Unattributed), gridLabel),
                };
                int total = segs.Sum(s => s.l.Length + 1 + s.v.Length) + 2 * (segs.Length - 1);
                int perLine = total <= cw ? segs.Length : 4;
                int row = r0, x0 = cx0;
                for (int i = 0; i < segs.Length; i++)
                {
                    if (i > 0 && i % perLine == 0) { row++; x0 = cx0; }
                    Txt(row, x0, segs[i].l, segs[i].s, cw);
                    x0 += segs[i].l.Length + 1;
                    Txt(row, x0, segs[i].v, gridVal, cw);
                    x0 += segs[i].v.Length + 2;
                }

                int hdr = row + 1;
                int first = hdr + 2;
                int vis = last - first + 1;
                if (vis < 1) return;

                // ---- colunas (w = 0 é a coluna flexível do nome; pri maior = some por último) ----
                var all = new List<(string h, int w, int pri, bool left, Func<GpuXRaySampler.Row, (string, Style)> f)>
                {
                    ("PID",     6, 100, true,  r => (r.Pid.ToString(), gridLabel)),
                    ("PROCESS", 0, 100, true,  r => (r.Name, gridVal)),
                    ("KIND",    4,  40, true,  r => (GpuKind(r.Kind), r.Kind == "app" ? sApp : r.Kind == "browser" ? sBrw : gridLabel)),
                    ("RT",      6,  30, true,  r => (r.Runtime, gridLabel)),
                    ("VRAM",    7,  90, false, r => (GpuMem(r.Vram), gridVal)),
                    ("SHARED",  7,  50, false, r => (r.Shared > 0 ? GpuMem(r.Shared) : "", sShr)),
                    ("PAGED",   7,  20, false, r => (r.Paged > 0 ? GpuMem(r.Paged) : "", gridLabel)),
                    ("GPU",     4,  80, false, r => (r.Gpu is >= 0.5 ? GpuPct(r.Gpu) : "", sGrn)),
                    ("3D",      4,  15, false, r => (GpuPct(r.D3), gridVal)),
                    ("COPY",    4,  10, false, r => (GpuPct(r.Copy), gridVal)),
                    ("VIDEO",   5,   5, false, r => (GpuPct(r.Video), gridVal)),
                    ("RAM",     7,  70, false, r => (r.Ram is > 0 ? GpuMem(r.Ram.Value) : "", gridVal)),
                    ("CPU",     5,  60, false, r => (GpuPct(r.Cpu), gridVal)),
                };

                var cols = new List<(string h, int w, int pri, bool left, Func<GpuXRaySampler.Row, (string, Style)> f)>(all);
                int Fixed() => cols.Where(c => c.w > 0).Sum(c => c.w);
                while (Fixed() + (cols.Count - 1) + 12 > cw)
                {
                    int worst = -1, wp = int.MaxValue;
                    for (int i = 0; i < cols.Count; i++)
                        if (cols[i].w > 0 && cols[i].pri < wp) { wp = cols[i].pri; worst = i; }
                    if (worst < 0) break;
                    cols.RemoveAt(worst);
                }

                int nameW = cw - Fixed() - (cols.Count - 1);
                var xs = new int[cols.Count];
                var ws = new int[cols.Count];
                int x = cx0;
                for (int i = 0; i < cols.Count; i++)
                {
                    ws[i] = cols[i].w > 0 ? cols[i].w : nameW;
                    xs[i] = x;
                    x += ws[i] + 1;
                }

                // ---- cabeçalho + régua ----
                for (int i = 0; i < cols.Count; i++)
                {
                    if (cols[i].left) Txt(hdr, xs[i], cols[i].h, gridLabel, ws[i]);
                    else Right(hdr, xs[i], ws[i], cols[i].h, gridLabel);
                }
                for (int c = cx0; c <= cx1; c++) P(hdr + 1, c, "─", gridRule);

                // ---- linhas ----
                int shown = 0;
                for (int k = 0; k < vis && k < data.Length; k++)
                {
                    var d = data[k];
                    int r = first + k;
                    for (int i = 0; i < cols.Count; i++)
                    {
                        var (t, st) = cols[i].f(d);
                        if (cols[i].w == 0 && t.Length > ws[i]) t = ws[i] > 1 ? t.Substring(0, ws[i] - 1) + "…" : "";
                        if (cols[i].left) Txt(r, xs[i], t, st, ws[i]);
                        else Right(r, xs[i], ws[i], t, st);
                    }
                    shown++;
                }

                // ---- linha "unattributed" ----
                if (shown < vis)
                {
                    int r = first + shown;
                    for (int i = 0; i < cols.Count; i++)
                    {
                        if (cols[i].h == "PROCESS") Txt(r, xs[i], "unattributed", gridLabel, ws[i]);
                        else if (cols[i].h == "VRAM") Right(r, xs[i], ws[i], GpuMem(vram.Unattributed), gridVal);
                    }
                }

                Txt(pb - 1, cx0, $"T tabs · {shown}/{data.Length} processes by VRAM", gridLabel, cw);
            }
        }
    }
}
