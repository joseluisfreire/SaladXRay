// ============================================================
// DeckGrid.cs (substitui o arquivo inteiro)
// Precisa do DeckHw.cs atualizado (artefato "deck-hw-fields").
// ============================================================
using System;
using System.Linq;
using Spectre.Console;
using SaladXRayPanel.Services;

namespace SaladXRayPanel
{
    static partial class EventLog
    {

        sealed partial class DeckFrame
        {
            const int GRID_WANT = 7;      // linhas por célula (título + 6). CPU e DISK precisam de 6
            const int GRID_MIN_LOG = 3;   // menos que isso de sobra: o log some
            const int GRID_DROP = 1;      // a grade inteira (cruz + 4 cards) desce 1 linha

            static readonly Style gridLine  = new Style(new Color(18, 168, 232), null, Decoration.Bold);
            static readonly Style gridRule  = new Style(new Color(200, 40, 50));
            static readonly Style gridTitle = new Style(new Color(255, 120, 110), null, Decoration.Bold);
            static readonly Style gridLabel = new Style(new Color(0, 140, 160));
            static readonly Style gridVal   = new Style(new Color(32, 224, 232));
            static readonly Style gridBarOn = new Style(new Color(32, 224, 232));
            static readonly Style gridBarOff = new Style(new Color(0, 70, 80));
            static readonly Style gridWarn  = new Style(Color.Red);

            // body = linhas úteis do painel. Devolve (altura de cada célula, linhas de log). cellH = 0: sem grade
            static (int cellH, int logRows) GridPlan(int body)
            {
                if (!GridOn || body < 7 + GRID_DROP) return (0, Math.Max(0, body));
                int avail = body - GRID_DROP;                       // a linha da descida não é da grade
                int cellH = GRID_WANT;
                if (avail - (2 * cellH + 1) < GRID_MIN_LOG) cellH = (avail - 1) / 2;
                int left = avail - (2 * cellH + 1);
                return (cellH, left >= GRID_MIN_LOG ? left : 0);
            }

            static void DrawGrid((string ch, Style st)[,] g, int W, int pl, int pr, int pt, int pb,
                                 int ty0, int cellH, bool full)
            {
                int cx0 = pl + 2, cx1 = pr - 2, cw = cx1 - cx0 + 1;
                if (cw < 40 || cellH < 2) return;
                int H = g.GetLength(0);

                ty0 += GRID_DROP;                                   // tudo desce 1 linha

                void P(int r, int c, string ch, Style st) { if (r >= 0 && r < H && c >= 0 && c < W) g[r, c] = (ch, st); }
                void Txt(int r, int c, string s, Style st, int max)
                {
                    for (int i = 0; i < s.Length && i < max; i++) P(r, c + i, s[i].ToString(), st);
                }
                void Val(int r, int x, int room, string v)
                {
                    v ??= "--";
                    if (room <= 0) return;
                    if (v.Length > room) v = room > 1 ? v.Substring(0, room - 1) + "…" : "";
                    Txt(r, x, v, gridVal, room);
                }

                int tblH = 2 * cellH + 1;
                int v1 = cx0 + (cw - 1) / 2;                    // 1 vertical
                int h1 = ty0 + cellH;                           // 1 horizontal
                int vTop = ty0, vBot = ty0 + tblH - 1;          // fica dentro do painel

                // ---- a cruz (linha grossa) ----
                for (int r = vTop; r <= vBot; r++) P(r, v1, "┃", gridLine);
                for (int c = cx0; c <= cx1; c++)   P(h1, c, "━", gridLine);
                P(h1, v1, "╋", gridLine);

                // ---- uma linha da célula (1 campo, ou 2 quando Label2 != null) ----
                void Field(int r, int c, int w, int labW, DeckField f)
                {
                    if (f.Label2 != null)
                    {
                        int half = w / 2;
                        Txt(r, c, f.Label.PadRight(labW), gridLabel, half);
                        Val(r, c + labW + 1, half - labW - 2, f.Value);
                        Txt(r, c + half, f.Label2, gridLabel, w - half);
                        Val(r, c + half + f.Label2.Length + 1, w - half - f.Label2.Length - 1, f.Value2);
                        return;
                    }

                    Txt(r, c, f.Label, gridLabel, w);
                    int x = c + labW + 1, room = w - labW - 1;
                    if (f.Pct.HasValue && room >= 14)           // mini barra de 6 para campos com %
                    {
                        int on = (int)Math.Round(Math.Clamp(f.Pct.Value, 0, 100) / 100.0 * 6);
                        var st = f.Pct.Value >= 90 ? gridWarn : gridBarOn;
                        for (int i = 0; i < 6; i++) P(r, x + i, i < on ? "▰" : "▱", i < on ? st : gridBarOff);
                        x += 7; room -= 7;
                    }
                    Val(r, x, room, f.Value);
                }

                void Cell(int r0, int c0, int w, string title, DeckField[] f)
                {
                    c0 += 1; w -= 2;                            // 1 de respiro de cada lado
                    for (int i = 0; i < w; i++) P(r0, c0 + i, "─", gridRule);
                    string t = " " + title + " ";
                    Txt(r0, c0 + (w - t.Length) / 2, t, gridTitle, w);

                    int lines = cellH - 1;
                    if (f.Length == 0) { Txt(r0 + 1, c0, "awaiting hardware…", gridLabel, w); return; }

                    int labW = Math.Min(10, f.Max(x => x.Label.Length));
                    int shown = f.Length > lines ? lines - 1 : f.Length;
                    for (int k = 0; k < shown; k++)             // uma coluna só, largura toda
                        Field(r0 + 1 + k, c0, w, labW, f[k]);
                    if (f.Length > shown)
                        Txt(r0 + lines, c0, $"+{f.Length - shown}…", gridLabel, w);
                }

                DeckField[] Get(Func<HardwareService, DeckField[]> fn)
                {
                    var h = DeckHw.Source;
                    return h == null ? Array.Empty<DeckField>() : fn(h);
                }

                int lw = v1 - cx0, rw = cx1 - v1;
                Cell(ty0,     cx0,    lw, "CPU",     Get(DeckHw.Cpu));
                Cell(ty0,     v1 + 1, rw, "NETWORK", Get(DeckHw.Net));
                Cell(h1 + 1,  cx0,    lw, "DISK",    Get(DeckHw.Disk));
                Cell(h1 + 1,  v1 + 1, rw, "MEMORY",  Get(DeckHw.Mem));
            }
        }
    }
}
