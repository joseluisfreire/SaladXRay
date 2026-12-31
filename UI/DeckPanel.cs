using System;
using System.Collections.Generic;
using System.Linq;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace SaladXRayPanel
{
    static partial class EventLog
    {
        public static IRenderable BuildPanelDeck(int l, int b, int r, int lines = 0) => new DeckFrame(l, b, r, lines);

        // cyber
        static readonly Style deckS    = new Style(new Color(140, 215, 45));                       // verde-limão (bordas)
        static readonly Style deckBold = new Style(new Color(160, 235, 40), null, Decoration.Bold); // ciano (abas grossas)
        static readonly Style deckDim  = new Style(new Color(55, 120, 40));                        // verde escuro (linhas internas)
        static readonly Style cyanS    = new Style(new Color(0, 255, 230));                       // barras ▄ ▀ e quadradinhos
        static readonly Style cyanDim  = new Style(new Color(0, 140, 160));

        sealed partial class DeckFrame : IRenderable
        {
            readonly int _l, _b, _r, _lines;
            public DeckFrame(int l, int b, int r, int lines) { _l = l; _b = b; _r = r; _lines = lines; }

            public Measurement Measure(RenderOptions o, int maxWidth) => new Measurement(_l + _b + _r, _l + _b + _r);

			//	(redefine só para o deck; os outros painéis não mudam) ----------
            const int FOLD_IN = 8;   // linhas retas dentro da dobra lateral

            static readonly Style neonS = new Style(new Color(160, 235, 40));                          // ╱━━ dos cantos
            static readonly Style tabS  = new Style(new Color(0, 0, 0), new Color(140, 215, 45), Decoration.Bold); // SYSLOG
            static readonly Style dimS  = new Style(new Color(95, 170, 35));                           // [T] LOG, [E], ─

            static readonly Style hazardS = new Style(new Color(0, 0, 0), new Color(18, 168, 232), Decoration.Bold);

            static readonly Style[] saladGreens = new[]
            {
                new Color(214, 236, 190),   // quase branco esverdeado
                new Color(190, 222, 58),    // limão
                new Color(140, 198, 63),    // verde claro
                new Color(86, 168, 62),     // verde médio
                new Color(48, 120, 52),     // verde escuro
                new Color(30, 84, 48),      // verde profundo
            }.Select(c => new Style(new Color(0, 0, 0), c, Decoration.Bold)).ToArray();

			// rows x cols de "╱" preto sobre fundo azul; shift = 0 mantém as mesmas colunas em todas as linhas
			static void Hazard(Action<int, int, string, Style> put, int r0, int c0, int rows = 4, int cols = 3, int shift = 0)
			{
				for (int r = 0; r < rows; r++)
					for (int c = 0; c < cols; c++)
						put(r0 + r, c0 + c + (r * shift) % cols, "╱", hazardS);
			}
			
			static IEnumerable<Segment> DeckRow((string ch, Style st)[,] g, int r, int c0, int c1)
            {
                var sb  = new System.Text.StringBuilder();
                Style cur = Style.Plain;
                bool has = false;

                for (int c = c0; c < c1; c++)
                {
                    var cell = g[r, c];
                    Style st = cell.st;

                    if (has && !cur.Equals(st))
                    {
                        yield return new Segment(sb.ToString(), cur);
                        sb.Clear();
                    }
                    cur = st;
                    has = true;
                    sb.Append(cell.ch);
                }
                if (sb.Length > 0) yield return new Segment(sb.ToString(), cur);
            }

            public IEnumerable<Segment> Render(RenderOptions o, int maxWidth)
            {
                int W = Math.Min(_l + _b + _r, maxWidth);
                if (W < 40) yield break;

                // colunas do encaixe: esquerda | placa | direita
                int lw = _l, rw = _r;
                if (lw + rw + 4 > W) { lw = W / 4; rw = W / 4; }
                int bw = W - lw - rw;
                int rc = lw + bw;                                   // 1ª coluna da parte direita

                int n = _lines > 0 ? _lines : EXPANDED_LINES;
                int H = n + 2;
                int bodyH = n - 6;                                  // linhas úteis do painel (4 .. H-5)
                bool soft = CurTab == DeckTab.Soft;
				bool gpu  = CurTab == DeckTab.Gpu;
                var (gridH, logs) = soft || gpu ? (0, 0) : GridPlan(bodyH);   // gridH = 0: grade desligada; SOFT usa o painel todo

                int tblH = gridH > 0 ? 2 * gridH + 3 : 0;
                var (rows, total, _) = Snapshot(logs);

                var g = new (string ch, Style st)[H, W];
                for (int r = 0; r < H; r++) for (int c = 0; c < W; c++) g[r, c] = (" ", Style.Plain);

                void P(int r, int c, string ch, Style st) { if (r >= 0 && r < H && c >= 0 && c < W) g[r, c] = (ch, st); }
                void Hl(int r, int c0, int c1, string ch, Style st) { for (int c = c0; c <= c1; c++) P(r, c, ch, st); }
                void Vl(int c, int r0, int r1, string ch, Style st) { for (int r = r0; r <= r1; r++) P(r, c, ch, st); }
                void T(int r, int c, string s, Style st) { for (int i = 0; i < s.Length; i++) P(r, c + i, s[i].ToString(), st); }

                const int D = 3;   // chanfro grande embaixo à direita

                // dobra lateral centralizada
                int span = FOLD_IN + 2;
                int fa = (H - span) / 2;
                int fb = fa + span - 1;
                bool fold = fa >= 6 && fb <= H - 8;

                const int TAB = 22;                                  // largura da aba grossa
                int pl = 4;                                          // borda esquerda do painel
                int pr = (rc - 2 - pl >= 30) ? rc - 2 : W - 5;       // borda direita (sobra espaço à direita)
                bool tabs = lw >= 8 && rw >= 8 && lw + TAB + 3 < pr && pr - TAB - 3 > pl + 8;
                int tt = lw + TAB;                                   // ╱ da aba do topo
                int br = rc - 1;                                     // ╲ da aba da base
                int bl = br - TAB - 1;                               // ╱ da aba da base

                // =====================  BORDA EXTERNA  =====================

                // ---- linha 0: ╱━━ SYSLOG ▰▰ ───╲ [placa] ╱─── 23/300 ━━╲ ----
                P(0, 0, "╱", cyanS);
                T(0, 1, "━━", cyanS);
                const string BADGE = " SALADECK ";
                T(0, 3, BADGE, tabS);
                int lp = 3 + BADGE.Length;                       // logo depois da badge
                if (lw >= lp + 5) { T(0, lp, " ▰▰ ", cyanS); lp += 4; }
                Hl(0, lp, lw - 2, "─", dimS);
                P(0, lw - 1, "╲", cyanS);
				
                string tag = $" [T] {NextTabName} · {(ErrorsOnly ? "ERR ONLY " : "")}{rows.Count}/{total} ";
                P(0, rc, "╱", cyanS);
                T(0, W - 3, "━━", cyanS);
                P(0, W - 1, "╲", cyanS);
                int tagC = W - 3 - tag.Length;
                if (tagC > rc + 1) { Hl(0, rc + 1, tagC - 1, "─", dimS); T(0, tagC, tag, dimS); }
                else Hl(0, rc + 1, W - 4, "─", dimS);

                // ---- linha 1: o degrau sob a placa ----
                P(1, 0, "│", deckS);
                Hl(1, lw, rc - 1, "─", deckDim);
                P(1, W - 1, "│", deckS);

                // ---- laterais externas ----
                if (!fold)
                {
                    Vl(0, 2, H - 2, "│", deckS);
                    Vl(W - 1, 2, H - D - 1, "│", deckS);
                }
                else
                {
                    Vl(0, 2, fa - 1, "│", deckS);
                    P(fa, 0, "╲", deckS);
                    Vl(1, fa + 1, fb - 1, "│", deckS);
                    P(fb, 0, "╱", deckS);
                    Vl(0, fb + 1, H - 2, "│", deckS);

                    Vl(W - 1, 2, fa - 1, "│", deckS);
                    P(fa, W - 1, "╱", deckS);
                    Vl(W - 2, fa + 1, fb - 1, "│", deckS);
                    P(fb, W - 1, "╲", deckS);
                    Vl(W - 1, fb + 1, H - D - 1, "│", deckS);
                }

                // ---- base com dobra ----
                int room = lw - 5;
                string lbl = " [E] COLLAPSE ".Length <= room ? " [E] COLLAPSE "
                           : " [E] ".Length <= room ? " [E] " : "";
                P(H - 1, 0, "╲", cyanS);
                T(H - 1, 1, "━━", cyanS);
                T(H - 1, 3, lbl, dimS);
                Hl(H - 1, 3 + lbl.Length, lw - 2, "─", dimS);
                P(H - 1, lw - 1, "╱", cyanS);

                Hl(H - 2, lw, rc - 1, "─", deckDim);                 // linha elevada, sob a placa

                int bx = W - D;                                      // coluna do ╱ final (chanfro)
                P(H - 1, rc, "╲", cyanS);
                if (bx - 8 > rc)
                {
                    Hl(H - 1, rc + 1, bx - 8, "─", dimS);
                    T(H - 1, bx - 7, "╱╱╱╱", cyanS);
                    T(H - 1, bx - 2, "━━", cyanS);
                }
                else Hl(H - 1, rc + 1, bx - 1, "─", dimS);
                for (int k = 0; k < D; k++) P(H - D + k, W - 1 - k, "╱", deckS);

                // =====================  BORDA INTERNA (cópia deslocada)  =====================
                if (lw >= 8 && rw >= 8)
                {
                    // topo: desce 1 linha e 1 coluna a menos no degrau
                    P(1, 2, "╱", deckDim);
                    Hl(1, 3, lw - 3, "─", deckDim);
                    P(1, lw - 2, "╲", deckDim);
                    if (tabs)
                    {
                        P(2, lw - 1, "╲", deckS);                    // desce até a aba grossa
                        P(2, tt, "┌", deckS);                        // desce até o ┛ da aba e segue pra direita
                        Hl(2, tt + 1, rc, "─", deckDim);
                    }
                    else Hl(2, lw - 1, rc, "─", deckDim);
                    P(1, rc + 1, "╱", deckDim);
                    Hl(1, rc + 2, W - 4, "─", deckDim);
                    P(1, W - 3, "╲", deckDim);

                    // base: sobe 1 linha
                    P(H - 2, 2, "╲", deckDim);
                    Hl(H - 2, 3, lw - 3, "─", deckDim);
                    P(H - 2, lw - 2, "╱", deckDim);
                    if (tabs)
                    {
                        Hl(H - 3, lw - 1, bl - 1, "─", deckDim);
                        P(H - 3, bl, "┘", deckS);                    // sobe até a aba grossa
                        Hl(H - 3, br + 1, rc, "─", deckDim);
                    }
                    else Hl(H - 3, lw - 1, rc, "─", deckDim);
                    P(H - 2, rc + 1, "╲", deckDim);
                    Hl(H - 2, rc + 2, W - 6, "─", deckDim);
                    for (int k = 0; k < D; k++) P(H - D - 1 + k, W - 3 - k, "╱", deckDim);   // chanfro interno

                    // laterais internas: 2 colunas para dentro; a dobra acompanha a externa
                    if (!fold)
                    {
                        Vl(2, 2, H - 3, "│", deckDim);
                        Vl(W - 3, 2, H - 5, "│", deckDim);
                    }
                    else
                    {
                        Vl(2, 2, fa - 1, "│", deckDim);
                        P(fa, 2, "╲", deckDim);
                        Vl(3, fa + 1, fb - 1, "│", deckDim);
                        P(fb, 2, "╱", deckDim);
                        Vl(2, fb + 1, H - 3, "│", deckDim);

                        Vl(W - 3, 2, fa - 1, "│", deckDim);
                        P(fa, W - 3, "╱", deckDim);
                        Vl(W - 4, fa + 1, fb - 1, "│", deckDim);
                        P(fb, W - 3, "╲", deckDim);
                        Vl(W - 3, fb + 1, H - 5, "│", deckDim);
                    }

                    // pontos
                    P(5, 2, "●", deckS);
                    P(H - 7, W - 3, "●", deckS);
                }

                // ---- painel do log: contorno incompleto + bolinhas ----
                int pt = 3, pb = H - 4;

                // topo: cantos com braços curtos
                P(pt, pl, "┌", deckS); Hl(pt, pl + 1, pl + 2, "─", deckS); P(pt, pl + 3, "●", deckS);
                P(pt, pr, "┐", deckS); Hl(pt, pr - 2, pr - 1, "─", deckS); P(pt, pr - 3, "●", deckS);
                Vl(pl, pt + 1, pt + 2, "│", cyanS); P(pt + 3, pl, "●", cyanS);
                Vl(pr, pt + 1, pt + 2, "│", cyanS); P(pt + 3, pr, "●", cyanS);

                // base
                P(pb, pl, "└", deckS); Hl(pb, pl + 1, pl + 2, "─", deckS); P(pb, pl + 3, "●", deckS);
                Vl(pl, pb - 2, pb - 1, "│", cyanS); P(pb - 3, pl, "●", cyanS);
                Vl(pr, pb - 2, pb - 1, "│", cyanS); P(pb - 3, pr, "●", cyanS);

                if (tabs)
                {
					Hl(pt, lw, tt - 1, "━", deckBold);               // aba grossa do topo (borda do painel)
					P(pt, tt, "┛", deckBold);                    // fim da aba: ━ vem da esquerda, ┃ sobe
                    P(pb, bl, "┏", deckBold);                        // começo da aba (┛ girado)
                    Hl(pb, bl + 1, pr - 1, "━", deckBold);           // aba grossa da base
                    P(pb, pr, "┛", deckBold);
                }
                else
                {
                    P(pb, pr, "┘", cyanS); Hl(pb, pr - 2, pr - 1, "─", deckS); P(pb, pr - 3, "●", deckS);
                }

                // ---- faixa leve SÓ nas duas linhas paralelas ----
				const int STRIP = 11;    // largura da barra (meia altura)
				const int STEP  = 2;     // um quadradinho sim, um não
				if (lw >= 8 && rw >= 8)
				{
					// TOPO: barra ▄ na linha 1 (fora), quadradinhos na linha 2 (dentro)
					int ta = (tabs ? tt + 1 : lw) + 1;
					int tb = rc - 2;
					int tlen = tb - ta + 1;
					if (tlen >= STRIP + 4)
					{
						for (int c = ta; c <= tb; c++)
							P(2, c, (c - ta) % STEP == 0 ? "▪" : " ", (c - ta) % STEP == 0 ? cyanS : cyanDim);

						int tx0 = ta + (tlen - STRIP) / 2;
						Hl(1, tx0, tx0 + STRIP - 1, "▄", cyanDim);
						Hl(2, tx0, tx0 + STRIP - 1, "▮", cyanDim);     // só sob a barra, sem espaços
					}

					// BASE: barra ▀ na linha H-2 (fora), quadradinhos na linha H-3 (dentro) — igual ao original
					int ba = lw + 2;
					int bb = (tabs ? bl : rc) - 2;
					int blen = bb - ba + 1;
					if (blen >= STRIP + 4)
					{
						int x0 = ba + (blen - STRIP) / 2;

						for (int c = ba; c <= bb; c++)
						{
							if (c >= x0 && c < x0 + STRIP)
								P(H - 3, c, "▮", cyanDim);             // sob a barra: sólido, sem espaços
							else
								P(H - 3, c, (c - ba) % STEP == 0 ? "▪" : " ", (c - ba) % STEP == 0 ? cyanS : cyanDim);
						}

						Hl(H - 2, x0, x0 + STRIP - 1, "▀", cyanDim);
					}
				}

                // ---- painel direito: RAM / CPU / ETHERNET / HD ----
                if (lw >= 8 && rw >= 8 && pr == rc - 2)
                {
                    int dv  = rc;                       // divisória
                    int x0  = dv + 2;
                    int x1  = W - 6;                    // folga para a dobra lateral
                    int avail = x1 - x0 + 1;
                    int top = pt + 1;
                    int bh  = pb - pt - 1;              // linhas úteis
                    int barH = Math.Min(3, (bh - 11) / 2);

                    if (avail >= 8 && barH >= 1)
                    {
                        Vl(dv, pt, pb, "│", deckS);
                        P(pt - 1, dv, "╱", deckS);
                        P(pb + 1, dv, "╲", deckS);

                        var ruleS  = new Style(new Color(140, 198, 63));
                        var titleS = new Style(new Color(200, 235, 80), null, Decoration.Bold);
                        var onS    = new Style(new Color(32, 224, 232));
                        var headS  = new Style(Color.White);
                        var offS   = new Style(new Color(0, 70, 80));
                        var valS   = new Style(new Color(32, 224, 232));
                        var valDim = new Style(new Color(0, 140, 160));
                        var ledOn  = new Style(new Color(0, 230, 118));

                        // ---------- valores ----------
                        bool   vmOn   = VmTelemetryService.IsRunning;
                        double usedGB = vmOn ? VmTelemetryService.WslRamMB / 1024.0 : 0;
                        var (ceilMB, vCores) = SaladXRayPanel.Program.GetWslConfigLimits();
                        double totGB = ceilMB / 1024.0;
                        double cpuPct = vmOn ? VmTelemetryService.WslCpuUsage : 0;

                        double ramFrac = totGB > 0 ? Math.Min(1, usedGB / totGB) : 0;
                        double cpuFrac = Math.Min(1, cpuPct / 100.0);

                        string Spd(double k) => k >= 1024 ? $"{k / 1024.0:F1} MB/s" : $"{k:F1} KB/s";
                        string upTxt = vmOn ? "▲ " + Spd(VmTelemetryService.CurrentVmUpKbps)   : "▲ --";
                        string dnTxt = vmOn ? "▼ " + Spd(VmTelemetryService.CurrentVmDownKbps) : "▼ --";
                        string hdTxt = VmTelemetryService.LastVhdxSize > 0
                            ? $"{VmTelemetryService.LastVhdxSize / 1073741824.0:F2}G" : "--";

                        // ---------- helpers ----------
                        void Rule(int r) => Hl(r, x0, x1, "─", ruleS);
                        void Title(int r, string t)
                        {
                            if (t.Length > avail) t = t.Substring(0, avail);
                            T(r, x0 + (avail - t.Length) / 2, t, titleS);
                        }
                        
						void Val(int r, string t, Style st) => T(r, x0 + 1, t.Length > avail - 1 ? t.Substring(0, avail - 1) : t, st);

						// título da VM sobre a borda interna do deck (igual ao legacy, sem o distroname)
void VmHeader()
{
    bool up = VmTelemetryService.WslStatusStr.Contains("Running");
    var arS = new Style(up ? new Color(0, 255, 0) : new Color(175, 175, 175));
    var tmS = new Style(new Color(175, 175, 175));
    string tm = up ? (VmTelemetryService.WorkTime ?? "") : "Offline";

    // " " + 🐧(2) + " " + ▲ + " " + tempo + " "
    int lineW = avail + 2;                         // a linha 1 vai de x0 até W-4
    int wTot  = 1 + 2 + 1 + 1 + 1 + tm.Length + 1;

    int hx0 = x0 + Math.Max(0, (lineW - wTot) / 2);
    int hy  = 1;                                   // linha da borda interna

    P(hy, hx0, " ", tmS);                          hx0 += 1;
    P(hy, hx0, "🐧", headS); P(hy, hx0 + 1, "", headS); hx0 += 2;   // emoji inteiro, 2 colunas
    P(hy, hx0, " ", tmS);                          hx0 += 1;
    P(hy, hx0, up ? "▲" : "▼", arS);               hx0 += 1;
    if (tm.Length > 0)
    {
        P(hy, hx0, " ", tmS);                      hx0 += 1;
        T(hy, hx0, tm, tmS);                       hx0 += tm.Length;
    }
    P(hy, hx0, " ", tmS);
}

                        // fatias do cyberdeck: 2 col de largura, 1 de vão, meia fatia por passo
                        void Slices(int r0, double frac)
                        {
                            const int SW = 2, GAP = 1;
                            int cnt   = Math.Max(2, (avail + GAP) / (SW + GAP));
                            int gw    = cnt * SW + (cnt - 1) * GAP;
                            int sx    = x0 + (avail - gw) / 2;
                            int steps = cnt * 2;                                   // meia fatia = 1 passo

                            // zero é zero: abaixo de meio passo, tudo apagado
                            int lit  = frac <= 0 ? 0 : (int)Math.Round(frac * steps, MidpointRounding.AwayFromZero);
                            int headK = lit > 0 ? (lit - 1) / 2 : -1;              // fatia da ponta

                            for (int k = 0; k < cnt; k++)
                            {
                                bool leftOn  = lit > 2 * k;
                                bool rightOn = lit > 2 * k + 1;
                                bool isHead  = k == headK && headK >= 1;           // ponta branca (não na 1ª fatia)

                                var stL = !leftOn  ? offS : (isHead ? headS : onS);
                                var stR = !rightOn ? offS : (isHead ? headS : onS);

                                for (int h = 0; h < barH; h++)
                                {
                                    // última linha: canto de cima à esquerda vazio (efeito cyberpunk)
                                    string left = (h == barH - 1 && barH >= 2) ? "▟" : "█";
                                    int cx = sx + k * (SW + GAP);
                                    T(r0 + h, cx,     left, stL);
                                    T(r0 + h, cx + 1, "█",  stR);
                                }
                            }
                        }

                        // ------- cabeçalho vm call
						VmHeader();
						
						// ---------- desenho: 11 + 2*barH linhas, centrado ----------
                        int y = top + (bh - (11 + 2 * barH)) / 2;

                        // RAM sobe 1 linha (pode usar a linha pt, logo acima da faixa útil)
                        int ry = Math.Max(pt, y - 1);
                        Title(ry++, vmOn ? $"vmRAM {usedGB:F1}/{totGB:F0}G" : "RAM --");
                        Rule(ry++); Slices(ry, ramFrac);
                        y += 2 + barH;                      // o resto continua onde estava

                        Title(y++, "vETHERNET");
                        Rule(y++);
                        Val(y++, upTxt, vmOn && VmTelemetryService.IsTxLedActive ? valS : valDim);
                        Val(y++, dnTxt, vmOn && VmTelemetryService.IsRxLedActive ? valS : valDim);

                        y++;                                // CPU desce 1 linha
                        Title(y++, vmOn ? $"vCPU {cpuPct:F0}% {vCores}vC" : $"CPU -- {vCores}vC");
                        Rule(y++); Slices(y, cpuFrac); y += barH;

                        string vhdxName = Path.GetFileName(VmTelemetryService.VhdxPath ?? "");
                        if (string.IsNullOrEmpty(vhdxName)) vhdxName = "vDSK";
                        Title(y++, vhdxName);               // título do HD = nome do arquivo
                        Rule(y++);                        int hdW = 2 + hdTxt.Length;                    // "●" + espaço + valor
                        int hx  = x0 + Math.Max(0, (avail - hdW) / 2); // mesma largura da linha vermelha (x0..x1)
                        T(y, hx,     "●", VmTelemetryService.IsDiskLedActive ? ledOn : offS);
                        T(y, hx + 2, hdTxt, valS);
                    }
                }

                // ---- enfeites azuis ----
                                // faixa de perigo: 3 colunas coladas (0..2), célula na cor da borda e ╱ preto
var hazS = new Style(new Color(0, 0, 0), new Color(0, 140, 160), Decoration.Bold);
int hzEnd = fold ? Math.Min(5, fa - 1) : 5;
for (int hr = 3; hr <= hzEnd; hr++)
    for (int hc = 0; hc < 3; hc++)
        P(hr, hc, "╱", hazS);

				//faixa perigo logo salad
				/*int hzEnd = fold ? Math.Min(7, fa - 1) : 7;
                var hzPick = new int[hzEnd + 1, 3];
                for (int hr = 4; hr <= hzEnd; hr++)
                    for (int hc = 0; hc < 3; hc++)
                    {
                        // "sorteio" fixo por posição (não muda a cada frame)
                        uint hh = (uint)(hr * 73856093) ^ (uint)(hc * 19349663);
                        hh ^= hh >> 7;
                        int k = (int)(hh % (uint)saladGreens.Length);

                        // não repete o tom da esquerda nem o de cima
                        if (hc > 0 && k == hzPick[hr, hc - 1]) k = (k + 1) % saladGreens.Length;
                        if (hr > 4 && k == hzPick[hr - 1, hc]) k = (k + 1) % saladGreens.Length;
                        if (hc > 0 && k == hzPick[hr, hc - 1]) k = (k + 1) % saladGreens.Length;

                        hzPick[hr, hc] = k;
                        P(hr, hc, "╱", saladGreens[k]);
                    }*/
					
                if (W * 53 / 100 > rc + 1 && W * 72 / 100 + 5 < bx - 9)
                {
                    Hl(H - 1, W * 53 / 100, W * 69 / 100, "━", deckBold);
                    Hl(H - 1, W * 72 / 100, W * 72 / 100 + 5, "╹", deckBold);
                }

                if (tabs) DrawTabs(P, 2, lw + 1);
				if (tabs)
				{
					// botão GPUXRAY na aba grossa da base (linha H-3, dentro do vão bl..br)
					var gpuOffS = new Style(new Color(190, 222, 58), new Color(30, 84, 48), Decoration.Bold);
					T(H - 3, bl + 2, " GPUXRAY ", gpu ? tabS : gpuOffS);
				}                    // HARD / SOFT / LOG na linha 2, sob a aba grossa
                if (soft) DrawSoft(g, W, pl, pr, pt, pb);
                if (gpu) DrawGpu(g, W, pl, pr, pt, pb);

                if (gridH > 0)
                {
                    // log escondido: a grade é centralizada no que sobrou

                    int ty0 = pt + 1 + (logs == 0 ? (bodyH - tblH) / 2 : 0);
                    DrawGrid(g, W, pl, pr, pt, pb, ty0, gridH, logs == 0);
                }

                // ---- emissão: moldura + logs no miolo (colunas 4 .. W-5) ----
                int cw = pr - pl - 3;                                // texto: colunas pl+2 .. pr-2
                int mw = Math.Max(0, cw - 13);

				
                for (int r = 0; r < H; r++)
                {
                    bool body = r >= pt + 1 && r <= pb - 1;
                    if (!body)
                    {
                        foreach (var s in DeckRow(g, r, 0, W)) yield return s;
                        yield return Segment.LineBreak;
                        continue;
                    }

                    
// linhas da grade (ou todas, se o log sumiu): sai direto da matriz
                    if (soft || gpu || (gridH > 0 && (logs == 0 || r < 4 + tblH)))
                    {
                        foreach (var s in DeckRow(g, r, 0, W)) yield return s;
                        yield return Segment.LineBreak;
                        continue;
                    }

                    foreach (var s in DeckRow(g, r, 0, pl + 2)) yield return s;

                    int i = r - 4 - (gridH > 0 ? tblH : 0);
                    Entry e = i < rows.Count ? rows[i] : null;
                    if (e != null)
                    {
                        var lc = LvlC(e.Lvl);
                        string msg = e.Msg.Length > mw ? e.Msg.Substring(0, Math.Max(0, mw - 1)) + "…" : e.Msg;
                        yield return new Segment(e.Time.PadRight(8).Substring(0, 8) + " ", dimS);
                        yield return new Segment(e.Lvl.PadRight(3).Substring(0, 3), new Style(lc, null, Decoration.Bold));
                        yield return new Segment(" ");
                        yield return new Segment(msg.PadRight(mw), new Style(e.Lvl == "ERR" || e.Lvl == "WRN" || e.Lvl == "FTL" ? lc : Color.Grey));
                    }
                    else if (i == 0 && rows.Count == 0)
                        yield return new Segment("awaiting logs…".PadRight(cw), dimS);
                    else
                        yield return new Segment(new string(' ', cw));

                    foreach (var s in DeckRow(g, r, pr - 1, W)) yield return s;
                    yield return Segment.LineBreak;
                }
            }
        }
    }
}
