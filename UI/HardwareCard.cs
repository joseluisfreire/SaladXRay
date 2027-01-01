#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Spectre.Console;
using Spectre.Console.Rendering;
using SaladXRayPanel.Services;
using GB = SaladXRay.Rendering.GraphBuilder;

namespace SaladXRayPanel
{
    static class HardwareCard
    {
        static FigletFont LabelFont => Program.GetFont("miniwi") ?? FigletFont.Default;

		// Prioridades únicas (0 = corta por último). BuildCardsRow e BuildMemDiskRow usam as mesmas.
		const int GPU_COL_W  = 58;   // largura do card GPU / MEM
		const int PRI_CARD   = 0;    // card GPU / MEM
		const int PRI_LEFT   = 1;    // GPU POWER.. / RAM
		const int PRI_SIDE   = 2;    // VRAM.. / VIRT
		const int PRI_CPUSIDE = 3;   // CPU TEMP.. / READ
		const int PRI_RIGHT  = 4;    // CPU POWER.. / WRITE
		const int PRI_FLEX   = 99;   // CPU+NET / DISK: pega o que sobrar, some primeiro
		const int FLEX_MIN   = 36;
		const int CPUMID_MIN = GPU_COL_W;   // CPU (29) + MEM (29) lado a lado

		// ===================== LINHA DA GPU PARA O W4 =====================
        // Devolve card CPu | card GPU | card lan  já montado. O GraphBuilder só recebe o IRenderable.
		public static IRenderable BuildGpuRow(HardwareService hw, SaladXRayPanel.Models.XRayData data)
		{
			if (hw == null) return new Text("");
			return new FixedBox(() => BuildCardsRow(hw, data), 15 + SaladXRayPanel.EventLog.W4Lines + 2);
		}
        
static IRenderable BuildCardsRow(HardwareService hw, SaladXRayPanel.Models.XRayData data)
{
	Color netC = NetBrandColor(hw);

	var gpuLeft = BuildGpuLeft(hw);
	var cpuSide = new Rows(BuildCpuSide(hw),
		NetBox("NET DOWN /s", RateShort(hw.NetDownBps), netC),
		NetBox("NET UP /s",   RateShort(hw.NetUpBps),   netC));
	var right   = new Rows(BuildCpuRight(hw), BuildDiskLeft(hw), BuildDiskRight(hw));
	var cpuMid  = new Rows(BuildCpuMemPair(hw), BuildNetDiskRow(hw, GPU_COL_W));

	// figlets (esq) + card GPU + figlets (dir) no topo; syslog por baixo, na largura dos três
	int groupW = GB.LEFT_COL_W + GPU_COL_W + GB.LEFT_COL_W;
	var gpuGroup = new Rows(
		new PriorityRow(
			new PriorityRow.Col(gpuLeft,            GB.LEFT_COL_W, PRI_LEFT),
			new PriorityRow.Col(GpuMain(hw, data),  GPU_COL_W,     PRI_CARD),
			new PriorityRow.Col(BuildGpuSide(hw),   GB.LEFT_COL_W, PRI_SIDE)),
		SaladXRayPanel.EventLog.BuildPanel(groupW, SaladXRayPanel.EventLog.W4Lines));

	// prioridade: 0 = corta por último
	return new PriorityRow(
		new PriorityRow.Col(gpuGroup, groupW,          PRI_CARD),
		new PriorityRow.Col(cpuSide,  GB.LEFT_COL_W,   PRI_CPUSIDE),
		new PriorityRow.Col(cpuMid,   0, PRI_FLEX, flex: true, flexMin: CPUMID_MIN),
		new PriorityRow.Col(right,    GB.PULSE_COL_W,  PRI_RIGHT));
}

		
		// vCPU: 4 linhas (barra ▌), termina em ╯ com o texto à esquerda
		internal static IRenderable BuildVmCpuBar(float? pct, string info,
			bool running = true, string border = "silver")
		{
			const int W = 19;                // largura fixa entre as bordas (total 21)
			const string BAR_CH = "▌";
			const int M = 4;                 // vão do meio (onde a barra desce e fecha)
			const int R = 7;                 // texto da direita
			const int L = W - M - R - 2;     // texto da esquerda (6)

			if (!running) { pct = null; border = "grey50"; }

			string B(string s) => $"[{border}]{s}[/]";
			string H(int n) => new string('─', Math.Max(0, n));

			string Center(string plain, string markup, int width)
			{
				int left  = Math.Max(0, (width - plain.Length) / 2);
				int right = Math.Max(0, width - plain.Length - left);
				return new string(' ', left) + markup + new string(' ', right);
			}

			string pTxt = pct.HasValue ? pct.Value.ToString("0", CultureInfo.InvariantCulture) + "%" : "--%";
			string pCol = !pct.HasValue ? "grey" : pct.Value >= 90 ? "red" : pct.Value >= 70 ? "yellow" : "springgreen2";

			string inf = string.IsNullOrEmpty(info) ? "" : (info.Length > R ? info.Substring(0, R) : info);

			int full = pct.HasValue ? (int)Math.Round(Math.Clamp(pct.Value, 0, 100) / 100.0 * W) : 0;
			string Cell(int i, string ch) =>
				i < full ? $"[{GradHex((double)i / (W - 1))}]{ch}[/]" : $"[grey23]{ch}[/]";

			// 1) topo com o título "vCPU" em cima da linha
			const string TITLE = " vCPU ";
			int tl = (W - TITLE.Length) / 2;
			int tr = W - TITLE.Length - tl;
			string l1 = B("╭" + H(tl)) + $"[bold deepskyblue1]{TITLE}[/]" + B(H(tr) + "╮");

			// 2) barra de borda a borda
			var sb = new StringBuilder();
			for (int i = 0; i < W; i++) sb.Append(Cell(i, BAR_CH));
			string l2 = B("│") + sb + B("│");

			// 3) a barra desce no vão do meio (▘▌▌▘)
			string[] ext = { "▘", "▌", "▌", "▘" };
			var mid = new StringBuilder();
			for (int k = 0; k < M; k++) mid.Append(Cell(L + 1 + k, ext[k]));
			string l3 = B("╰" + H(L) + "╮") + mid + B("╭" + H(R) + "╯");

			// 4) % à esquerda, info à direita, barra fecha em ╰──╯ no meio
			string l4 = Center(pTxt, $"[bold {pCol}]{pTxt}[/]", L + 1)
					  + B("╰" + H(M) + "╯")
					  + Center(inf, $"[grey70]{Markup.Escape(inf)}[/]", R + 1);

			return new Rows(new Markup(l1), new Markup(l2), new Markup(l3), new Markup(l4));
		}


		// vRAM: 4 linhas (barra ▐), começa em ╭ com o texto à esquerda
		internal static IRenderable BuildVmRamBar(float? pct, string info,
			bool running = true, int W = 21, string border = "silver")
			=> VmBarBox(false, pct, info, " vRAM", "grey70", running, W, border);

		// atalho: as duas juntas (8 linhas), igual ao anterior
		internal static IRenderable BuildVmBars(
			float? cpuPct, string cpuInfo, float? ramPct, string ramInfo,
			bool running = true, int W = 21, string border = "silver")
			=> new Rows(BuildVmCpuBar(cpuPct, cpuInfo, running, border),
						BuildVmRamBar(ramPct, ramInfo, running, W, border));

		static IRenderable VmBarBox(bool top, float? pct, string info, string label, string labelStyle,
			bool running, int W, string border)
		{
			const string BAR_CH  = "▌";
			const string BAR_INV = "▐";
			int A  = W - 9;     // células do trecho 1
			int C  = W - 12;    // coluna do degrau e largura do texto da esquerda
			int Bn = W - C;     // células do trecho 2
			int R  = W - A;     // largura do texto da direita

			if (!running) { pct = null; border = "grey50"; }

			string B(string s) => $"[{border}]{s}[/]";
			string H(int n) => new string('─', Math.Max(0, n));

			string PctCol(float? p) => !p.HasValue ? "grey" : p.Value >= 90 ? "red" : p.Value >= 70 ? "yellow" : "springgreen2";
			string PctTxt(float? p) => p.HasValue ? p.Value.ToString("0", CultureInfo.InvariantCulture) + "%" : "--%";
			int full = pct.HasValue ? (int)Math.Round(Math.Clamp(pct.Value, 0, 100) / 100.0 * W) : 0;

			string Cell(int col, string ch) =>
				col < full ? $"[{GradHex(W <= 1 ? 0 : (double)col / (W - 1))}]{ch}[/]" : $"[grey23]{ch}[/]";

			string Seg(int fromCol, int count, string ch, string first = null, string last = null)
			{
				var sb = new StringBuilder();
				for (int k = 0; k < count; k++)
				{
					string c = k == 0 && first != null ? first
							 : k == count - 1 && last != null ? last
							 : ch;
					sb.Append(Cell(fromCol + k, c));
				}
				return sb.ToString();
			}

			string Cut(string s, int n) => string.IsNullOrEmpty(s) ? "" : (s.Length > n ? s.Substring(0, n) : s);

			string Slot(string plain, string style, int width)
			{
				plain = Cut(plain, width);
				return $"[{style}]{Markup.Escape(plain)}[/]" + new string(' ', Math.Max(0, width - plain.Length));
			}

			string RSlot(string lbl, string lStyle, string p, string pStyle, int width)
			{
				lbl = Cut(lbl, Math.Max(0, width - p.Length - 1));
				int gap = Math.Max(0, width - lbl.Length - p.Length);
				return $"[{lStyle}]{Markup.Escape(lbl)}[/]" + new string(' ', gap) + $"[bold {pStyle}]{p}[/]";
			}

			string txt = PctTxt(pct);
			string info1 = info ?? "";

			if (top)
			{
				string l1 = B("╭" + H(A) + "╮") + RSlot(label, labelStyle, txt, PctCol(pct), R);
				string l2 = B("│") + Seg(0, A, BAR_CH) + B("╰" + H(W - A - 1) + "╮");
				string l3 = B("╰" + H(C - 1) + "╮") + Seg(C, Bn, BAR_CH, "▘") + B("│");
				string l4 = Slot(info1, "grey70", C) + B("╰" + H(W - C) + "╯");
				return new Rows(new Markup(l1), new Markup(l2), new Markup(l3), new Markup(l4));
			}
			else
			{
				// título na borda de cima, igual ao vCPU
				const string TITLE = " vmRAM ";
				int n  = W - C;
				int tl = Math.Max(0, (n - TITLE.Length) / 2);
				int tr = Math.Max(0, n - TITLE.Length - tl);
				string used = Cut(info1, R);

				// % em cima à esquerda, used/total embaixo à direita
				string l5 = Center(txt, $"[bold {PctCol(pct)}]{txt}[/]", C)
						  + B("╭" + H(tl)) + $"[bold deepskyblue1]{TITLE}[/]" + B(H(tr) + "╮");
				string l6 = B("╭" + H(C - 1) + "╯") + Seg(C, Bn, BAR_INV) + B("│");
				string l7 = B("│") + Seg(0, A, BAR_INV, null, "▝") + B("╭" + H(W - A - 1) + "╯");
				string l8 = B("╰" + H(A) + "╯")
						  + Center(used, $"[bold white]{Markup.Escape(used)}[/]", R);
				return new Rows(new Markup(l5), new Markup(l6), new Markup(l7), new Markup(l8));
			}

		}

		public static IRenderable Render(HardwareService hw, SaladXRayPanel.Models.XRayData data) =>
			BuildCardsRow(hw, data);
	
		static Panel Side(string title, string value, Color color, int height = 5, Color? border = null) =>
			new Panel(new FigletText(LabelFont, value).Color(color).Centered())
			{
				Header = new PanelHeader($"[paleturquoise1]{title}[/]", Justify.Center),
				Border = BoxBorder.Square,
				BorderStyle = new Style(border ?? GB.BorderTint(0)),
				Height = height,
				Padding = new Padding(0, 0, 0, 0),
				Expand = true
			};

		static Panel NetBox(string title, string value, Color border) =>
			Side(title, value, Color.DeepSkyBlue1, 5, border);

        static Color TempColor(float? t) =>
            t.HasValue && t.Value >= 95 ? Color.Red :
            t.HasValue && t.Value >= 85 ? Color.Yellow : Color.DeepSkyBlue1;

        static Color UsedColor(float? p) =>
            p.HasValue && p.Value >= 90 ? Color.Red :
            p.HasValue && p.Value >= 80 ? Color.Yellow : Color.SpringGreen2;

        static Color LoadColor(float? p) =>
            p.HasValue && p.Value >= 90 ? Color.Red :
            p.HasValue && p.Value >= 70 ? Color.Yellow : Color.SpringGreen2;

        static string Fmt(float? v, string f, string suffix) =>
            v.HasValue ? v.Value.ToString(f, CultureInfo.InvariantCulture) + suffix : "--" + suffix.Trim();

        static string RateShort(float? bps)
        {
            if (!bps.HasValue) return "--";
            double b = bps.Value;
            return b >= 1048576
                ? (b / 1048576).ToString("0.0", CultureInfo.InvariantCulture) + "M"
                : (b / 1024).ToString("0", CultureInfo.InvariantCulture) + "K";
        }

        static string Short(string n)
        {
            if (string.IsNullOrWhiteSpace(n)) return "--";
            foreach (var p in new[] { "NVIDIA GeForce ", "NVIDIA ", "AMD Ryzen ", "AMD ", "Genuine ", "Intel(R) Core(TM) ", "Intel Core " })
                n = n.Replace(p, "", StringComparison.OrdinalIgnoreCase);
            return n.Trim().ToUpperInvariant();
        }

        static string Cut(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "--";
            return s.Length <= max ? s : s.Substring(0, max - 1) + "…";
        }

		static string Center(string plain, string markup, int width)
		{
			int left  = Math.Max(0, (width - plain.Length) / 2);
			int right = Math.Max(0, width - plain.Length - left);
			return new string(' ', left) + markup + new string(' ', right);
		}

		static string BrailleBar(float? pct, int len = 24)
		{
			const string off = "grey50";
			if (!pct.HasValue) return $"[{off}]{new string('□', len)}[/]";

			double p = Math.Clamp(pct.Value, 0, 100) / 100.0;
			int full = (int)Math.Round(p * len);
			int rest = len - full;
			string c = pct.Value >= 90 ? "red" : pct.Value >= 70 ? "yellow" : "springgreen2";

			return $"[bold {c}]{new string('■', full)}[/][{off}]{new string('□', rest)}[/]";
		}

        static Panel Card(string title, IRenderable content, int? height = 15) =>
            new Panel(content)
            {
                Header = new PanelHeader($"[paleturquoise1]{title}[/]", Justify.Center),
                Border = BoxBorder.Square,
                BorderStyle = new Style(GB.BorderTint(0)),
                Height = height,
                Padding = new Padding(1, 0, 1, 0),
                Expand = true
            };

        // ===================== MARCAS =====================
        static Panel Brand(Panel p, string title, Color c)
        {
            string hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            p.Header = new PanelHeader($"[bold {hex}]{title}[/]", Justify.Center);
            p.BorderStyle = new Style(c);
            return p;
        }

        static bool Has(string s, params string[] k) =>
            s != null && k.Any(x => s.Contains(x, StringComparison.OrdinalIgnoreCase));

		static Panel BrandGpu(Panel p, HardwareService hw, bool active, string id)
		{
			bool nv  = Has(hw.GpuName, "nvidia", "geforce", "rtx", "gtx");
			bool amd = Has(hw.GpuName, "amd", "radeon");
			if (!nv && !amd) return p;

			string name = nv ? "NVIDIA GPU" : "AMD GPU";
			var col = GpuBrandColor(hw);
			string hex = $"#{col.R:X2}{col.G:X2}{col.B:X2}";

			string head;
			if (active)
			{
				string idPart = string.IsNullOrWhiteSpace(id) ? "" : $" [grey70]🆔 {Markup.Escape(id)}[/]";
				head = $"[orange1]🔥[/] [bold {hex}]{name}[/]{idPart}";
			}
			else
			{
				head = $"[grey50]♨ {name}[/]";
			}

			p.Header = new PanelHeader(" " + head + " ", Justify.Center);
			p.BorderStyle = new Style(col);   // borda SEMPRE na cor da marca
			return p;
		}

		static Color GpuBrandColor(HardwareService hw)
		{
			if (Has(hw.GpuName, "nvidia", "geforce", "rtx", "gtx")) return new Color(57, 255, 20);
			if (Has(hw.GpuName, "amd", "radeon")) return new Color(155, 27, 48);
			return GB.BorderTint(0);   // marca desconhecida: cor do tema
		}
		
		static Color CpuBrandColor(HardwareService hw)
		{
			if (Has(hw.CpuName, "intel")) return new Color(0, 113, 197);   // azul Intel
			if (Has(hw.CpuName, "amd", "ryzen")) return Color.Red;
			return GB.BorderTint(0);
		}

		static Color NetBrandColor(HardwareService hw) =>
			hw.NetKind == "WIFI" ? Color.DeepSkyBlue1
			: hw.NetKind == "LAN" ? Color.Orange1 : Color.Grey;
	

        // ===================== CARD GPU =====================
		static IRenderable BuildGpuLeft(HardwareService hw)
		{
			string fnTitle = !hw.FanSupported ? "FAN" : hw.FanManual ? "FAN MANUAL" : "FAN AUTO";
			Color fnColor = hw.FanManual ? Color.Yellow : Color.DeepSkyBlue1;
			Color bc = GpuBrandColor(hw);

			return new Rows(
				Side("GPU POWER", Fmt(hw.GpuPower, "0", " W"), new Color(0xFB, 0x92, 0x3C), 5, bc),
				FanBox(hw, fnTitle, fnColor, bc),
				Side("GPU TEMP",  Fmt(hw.GpuTemp, "0", "°C"),  TempColor(hw.GpuTemp), 5, bc));
		}

        static Panel FanBox(HardwareService hw, string title, Color color, Color border)
        {
            var fig = new FigletText(LabelFont, Fmt(hw.GpuFan, "0", "%")).Color(color).Centered();

            IRenderable content = fig;
            if (hw.FanSupported)
            {
                var help = new Rows(
                    new Markup("[grey70]+[/]"),
                    new Markup("[grey50]or[/]"),
                    new Markup("[grey70]-[/]"));

                var grid = new Grid().Expand();
                grid.AddColumn(new GridColumn().Padding(0, 0, 0, 0));
                grid.AddColumn(new GridColumn().NoWrap().Width(2).Padding(0, 0, 0, 0));
                grid.AddRow(fig, help);
                content = grid;
            }

            return new Panel(content)
            {
                Header = new PanelHeader($"[paleturquoise1]{title}[/]", Justify.Center),
                Border = BoxBorder.Square,
                BorderStyle = new Style(border),
                Height = 5,
                Padding = new Padding(0, 0, 0, 0),
                Expand = true
            };
        }

		static IRenderable BuildGpuSide(HardwareService hw, bool lMode = false)
		{
			float? vrPct = hw.GpuVramUsedGb.HasValue && hw.GpuVramTotalGb.HasValue && hw.GpuVramTotalGb.Value > 0
				? hw.GpuVramUsedGb.Value / hw.GpuVramTotalGb.Value * 100f : (float?)null;
			Color bc = GpuBrandColor(hw);

			Panel vram;
			if (lMode)
			{
				// tela L: título "VRAM ▰▰▰▰▰▰▱▱" + figlet used/total
				const int SEGS = 8;
				Color vc = LoadColor(vrPct);
				string hex = NdHex(vc);
				int on = vrPct.HasValue ? (int)Math.Round(Math.Clamp(vrPct.Value, 0f, 100f) / 100.0 * SEGS) : 0;
				string bar = (on > 0 ? $"[{hex}]{new string('▰', on)}[/]" : "")
						   + (on < SEGS ? $"[grey23]{new string('▱', SEGS - on)}[/]" : "");

				vram = Side("VRAM " + bar, UsedTotalG(hw.GpuVramUsedGb, hw.GpuVramTotalGb), vc, 5, bc);
			}
			else
			{
				// W4: igual a antes
				string vrTitle = hw.GpuVramTotalGb.HasValue ? $"VRAM / {hw.GpuVramTotalGb.Value:0}G" : "VRAM";
				vram = Side(vrTitle, Fmt(hw.GpuVramUsedGb, "0.0", "G"), UsedColor(vrPct), 5, bc);
			}

			return new Rows(
				vram,
				Side("VRAM CLOCK (mhz)",  Fmt(hw.GpuMemClock, "0", ""),  Color.DeepSkyBlue1, 5, bc),
				Side("CORE CLOCK (mhz)", Fmt(hw.GpuCoreClock, "0", ""), Color.Orange1,      5, bc));
		}

		// false = placa (padrão) | true = card de demanda. W4 e L usam o mesmo estado.
		public static bool GpuShowDemand;
		public static void ToggleGpuDemand() => GpuShowDemand = !GpuShowDemand;

		static IRenderable GpuMain(HardwareService hw, SaladXRayPanel.Models.XRayData data) =>
			GpuShowDemand ? BuildGpuCard(hw, data) : BuildGpuBoardCard(hw);
			
		static Panel GpuHint(Panel p, bool demandView)
		{
			const string D = "[bold white]D[/]";
			const string M = "[bold white]M[/]";
			// a animação só existe na placa e com workload ativo
			string anim = !demandView && Program.GpuWorkloadActive
				? "[grey50]·[/] " + M + "[grey70] anim[/] "
				  + (GpuBoardArt.AnimOn ? "[springgreen2]ON[/]" : "[grey50]OFF[/]") + " "
				: "";

			string hint = demandView
				? "[grey50]·[/] " + D + "[grey70] card usage[/] "
				: "[grey50]·[/] " + D + "[grey70] demand[/] " + anim;

			p.Header = new PanelHeader(p.Header.Text + hint, Justify.Center);
			return p;
		}

		// Mede a tinta real do figlet, então vale para qualquer fonte.
		static int FigletInkWidth(string text)
		{
			var fig = new FigletText(LabelFont, text);
			int min = int.MaxValue, max = -1;
			foreach (var line in Segment.SplitLines(((IRenderable)fig).Render(RenderOptions.Create(AnsiConsole.Console), 1000)))
			{
				int pos = 0;
				foreach (var seg in line)
				{
					if (seg.IsLineBreak) continue;
					foreach (char ch in seg.Text)
					{
						if (ch != ' ')
						{
							if (pos < min) min = pos;
							if (pos > max) max = pos;
						}
						pos++;
					}
				}
			}
			return max < 0 ? 0 : max - min + 1;
		}

		// Limita o nome da GPU a maxCols colunas de figlet.
		// 1) nome inteiro; 2) sem NVIDIA/GeForce/GPU, Laptop→LT, Super→S; 3) corta palavras do fim.
		static string FitGpuName(string name, int maxCols)
		{
			if (string.IsNullOrWhiteSpace(name)) return "GPU";
			if (FigletInkWidth(name) <= maxCols) return name;

			var tokens = new System.Collections.Generic.List<string>();
			foreach (var t in name.Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				if (t.Equals("NVIDIA", StringComparison.OrdinalIgnoreCase) ||
					t.Equals("GeForce", StringComparison.OrdinalIgnoreCase) ||
					t.Equals("GPU", StringComparison.OrdinalIgnoreCase)) continue;
				if (t.Equals("Laptop", StringComparison.OrdinalIgnoreCase)) tokens.Add("LT");
				else if (t.Equals("Super", StringComparison.OrdinalIgnoreCase)) tokens.Add("S");
				else tokens.Add(t);
			}
			if (tokens.Count == 0) return name;

			while (tokens.Count > 1 && FigletInkWidth(string.Join(" ", tokens)) > maxCols)
				tokens.RemoveAt(tokens.Count - 1);

			return string.Join(" ", tokens);
		}

		static IRenderable BuildGpuCard(HardwareService hw, SaladXRayPanel.Models.XRayData data)
		{
			int tbl = GB.RateBarWidth;                 // largura real da tabela (42)

			// área útil do card = largura - 2 bordas - 2 padding; a folga é repartida igual dos dois lados
			int inner  = GPU_COL_W - 4;                // 54
			int INDENT = Math.Max(4, (inner - tbl) / 2);   // 6 (mínimo 4: cabem 🔥 + ▷ + espaço)

			IRenderable fig = new ClipLines(
				new FigletText(LabelFont, FitGpuName(Short(hw.GpuName), tbl - 4)).Color(GpuBrandColor(hw)), 3);

			var card = BrandGpu(
				Card(" GPU ", new ClipBox(GB.BuildRateBar(data, fig, INDENT), inner)),
				hw, Program.GpuWorkloadActive, Program.GpuWorkloadId);

			card.Expand = false;
			card.Width = GPU_COL_W;                    // mesma largura de antes (58)

			return GpuHint(card, true);
		}
		
		static IRenderable BuildGpuBoardCard(HardwareService hw)
		{
			_ = GpuBoardArt.AnimOn;   // marca o início e o fim do workload
			IRenderable fig = new ClipLines(
				new FigletText(LabelFont, Short(hw.GpuName)).Color(GpuBrandColor(hw)), 3);

			var card = BrandGpu(
				Card(" GPU ", new GpuBoardArt(fig, Program.GpuWorkloadActive, hw.GpuFan, hw.GpuLoad)),
				hw, Program.GpuWorkloadActive, Program.GpuWorkloadId);

			card.Expand = false;
			card.Width = GPU_COL_W;

			return GpuHint(card, false);
		}

        // ===================== CARD CPU (10 linhas) =====================
        static readonly string[] ClkPalette = { "red", "darkorange", "yellow", "chartreuse1", "springgreen2" }; // base -> topo

		// verde -> amarelo -> vermelho, t = 0..1
		static string GradHex(double t)
		{
			t = Math.Clamp(t, 0, 1);
			int r = t < 0.5 ? (int)(255 * t * 2) : 255;
			int g = t < 0.5 ? 255 : (int)(255 * (1 - (t - 0.5) * 2));
			return $"#{r:X2}{g:X2}00";
		}

		// "AMD Ryzen 7 5800X 8-Core Processor" -> "Ryzen 7 5800X"; "Intel(R) Core(TM) i7-12700K CPU @ 3.60GHz" -> "Core i7-12700K"
		static string CpuModelShort(string n)
		{
			if (string.IsNullOrWhiteSpace(n)) return "CPU";
			n = n.Replace("(R)", "").Replace("(TM)", "").Replace("AMD ", "").Replace("Intel ", "");
			n = System.Text.RegularExpressions.Regex.Replace(n, @"\s+CPU\s*@.*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
			n = System.Text.RegularExpressions.Regex.Replace(n, @"\s+\d+-Core\s+Processor.*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
			n = System.Text.RegularExpressions.Regex.Replace(n, @"\s+Processor.*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
			return n.Trim();
		}

		static string Fit(string s, int w)
		{
			if (w <= 0) return "";
			s = new string((s ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
			return s.Length > w ? s[..w] : s;
		}

		// ===== HardwareCard.cs: SUBSTITUA só o BuildCpuTable =====
		static IRenderable BuildCpuTable(HardwareService hw, string hex)
		{
			const string BAR_CH = "▌";
			const int M = 4;              // célula do meio: exatamente 4 colunas
			const int L = 9, R = 8;       // esquerda + direita
			const int W = L + 1 + M + 1 + R;   // 23 entre as bordas

			string B(string s) => $"[white]{s}[/]";
			string H(int n) => new string('─', n);

			string Pad(string plain, string markup, int width)
			{
				int left  = Math.Max(0, (width - plain.Length) / 2);
				int right = Math.Max(0, width - plain.Length - left);
				return new string(' ', left) + markup + new string(' ', right);
			}
			string Three(string pl, string ml, string pm, string mm, string pr, string mr) =>
				B("│") + Pad(pl, ml, L) + B("│") + Pad(pm, mm, M) + B("│") + Pad(pr, mr, R) + B("│");

			// 1-3) título: MEDE o nome, depois monta a caixa justa (1 de respiro por lado)
			string model = Fit(Cut(CpuModelShort(hw.CpuName), W - 2), W - 2);
			int tblW  = W + 2;                                          // tabela com as bordas
			int boxW  = Math.Min(model.Length + 4, tblW);
			if ((tblW - boxW) % 2 != 0) boxW = Math.Min(boxW + 1, tblW); // mesma paridade = centro exato
			int bl    = (tblW - boxW) / 2;                              // coluna da borda esquerda da caixa
			int br    = bl + boxW - 1;                                  // coluna da borda direita da caixa
			int inner = boxW - 2;
			int padL  = (inner - model.Length) / 2;
			int padR  = inner - model.Length - padL;
			string lead = new string(' ', bl);

			string boxTop  = lead + B("╭" + H(inner) + "╮");
			string boxName = lead + B("│") + new string(' ', padL)
						   + $"[bold {hex}]{Markup.Escape(model)}[/]"
						   + new string(' ', padR) + B("│");

			// topo da tabela = chão da caixa (junções onde a caixa encosta)
			var tc = ("╭" + H(W) + "╮").ToCharArray();
			foreach (int p in new[] { bl, br })
				if (p >= 0 && p < tc.Length)
					tc[p] = tc[p] switch { '╭' => '├', '╮' => '┤', '─' => '┴', _ => tc[p] };
			string tableTop = B(new string(tc));

			// 4) barra isolada, de borda a borda (23 x ▌)
			float? load = hw.CpuLoad;
			int full = load.HasValue ? (int)Math.Round(Math.Clamp(load.Value, 0, 100) / 100.0 * W) : 0;
			var sb = new StringBuilder();
			for (int i = 0; i < W; i++)
				sb.Append(i < full
					? $"[{GradHex(W <= 1 ? 0 : (double)i / (W - 1))}]{BAR_CH}[/]"
					: $"[grey23]{BAR_CH}[/]");
			string bar = B("│") + sb + B("│");

			// valores
			string pTxt = load.HasValue ? load.Value.ToString("0", CultureInfo.InvariantCulture) + "%" : "--%";
			string pCol = !load.HasValue ? "grey" : load.Value >= 90 ? "red" : load.Value >= 70 ? "yellow" : "springgreen2";
			// atual (sensor da lib) e base (WMI, MaxClockSpeed)
			string clk  = hw.CpuClockGhz.HasValue
				? hw.CpuClockGhz.Value.ToString("0.00", CultureInfo.InvariantCulture) + " GHz"
				: "-- GHz";
			string baseClk = hw.CpuBaseGhz.HasValue && hw.CpuBaseGhz.Value > 0
				? hw.CpuBaseGhz.Value.ToString("0.00", CultureInfo.InvariantCulture) + " GHz"
				: "-- GHz";
			string ct    = $"{(hw.CpuCores.HasValue ? hw.CpuCores.Value.ToString() : "--")}C/{hw.CpuThreads}T";
			string vt    = hw.VtEnabled switch { true => "ON", false => "OFF", _ => "N/A" };
			string vtCol = hw.VtEnabled switch { true => "springgreen2", false => "red", _ => "grey" };

			// 6) base | ──── | atual
			string row1 =
				B("│") + Pad(baseClk, $"[deepskyblue1]{baseClk}[/]", L)
				+ B("├" + H(M) + "┤")
				+ Pad(clk, $"[deepskyblue1]{clk}[/]", R) + B("│");

			// 7) cores/threads | % | VT ON/OFF
			string row2 = Three(
				ct,   $"[deepskyblue1]{ct}[/]",
				pTxt, $"[bold {pCol}]{pTxt}[/]",
				"VT " + vt, $"[grey70]VT[/] [bold {vtCol}]{vt}[/]");

			// 8) fundo fechado, com ┴ nas duas divisórias
			string bottom = B("╰" + H(L) + "┴" + H(M) + "┴" + H(R) + "╯");
			
			// 5) divisor: aberto acima do % (barra e % unidos)
			//string split = B("├" + H(L) + "╮") + new string(' ', M) + B("╭" + H(R) + "┤");
				// 5) divisor: aberto acima do % + 2ª linha da barra só nas 4 colunas do meio
			//    pontas mais curtas (▘), duas do meio completas (▌)
			string[] ext = { "▘", "▌", "▌", "▘" };
			var mid = new StringBuilder();
			for (int k = 0; k < M; k++)
			{
				int i = L + 1 + k;   // mesma posição dessas colunas na barra de cima
				mid.Append(i < full
					? $"[{GradHex(W <= 1 ? 0 : (double)i / (W - 1))}]{ext[k]}[/]"
					: $"[grey23]{ext[k]}[/]");
			}
			string split = B("├" + H(L) + "╮") + mid + B("╭" + H(R) + "┤");

			return new Rows(
				new Markup(boxTop),      // 1 topo da caixa do nome
				new Markup(boxName),     // 2 nome
				new Markup(tableTop),    // 3 chão da caixa = topo da tabela
				new Markup(bar),         // 4 barra ▌ de borda a borda
				new Markup(split),       // 5 sem divisor sobre o %
				new Markup(row1),        // 6 clock | load | VT
				new Markup(row2),        // 7 cores | fecha o % | ON
				new Markup(bottom));     // 8
		}

		static Panel BuildCpuCard(HardwareService hw)
		{
			bool intel = Has(hw.CpuName, "intel");
			bool amd   = Has(hw.CpuName, "amd", "ryzen");

			Color c = intel ? new Color(0, 113, 197)
					: amd   ? Color.Red
					: GB.BorderTint(0);

			string brand = intel ? "INTEL CPU" : amd ? "AMD CPU" : "CPU";

			// título do card externo: igual ao que já existia
			bool active = SaladXRayPanel.Program.CpuWorkloadActive;
			string id   = SaladXRayPanel.Program.CpuWorkloadId;
			string hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
			string head;
			if (active)
			{
				string idPart = id.Length > 0 ? $" [grey70]🆔 {Markup.Escape(id)}[/]" : "";
				head = $":gear:  [bold {hex}]{brand}[/]{idPart}";
			}
			else
			{
				head = $"[grey50]\u2699w {brand}[/]";
			}

			// altura 10 = 2 bordas do card + 8 da tabela
			var p = Card(" CPU ", BuildCpuTable(hw, hex), 10);
			p.Header = new PanelHeader(" " + head + " ", Justify.Center);
			p.BorderStyle = new Style(c);

			// metade exata do card da GPU (58 / 2): 29 = 2 bordas + 2 padding + 25 da tabela
			p.Expand = false;
			p.Width = GPU_COL_W / 2;
			return p;
		}		
		// 1) CPU esquerda: TEMP + WATTS (o RPM do fan sai)
		static IRenderable BuildCpuSide(HardwareService hw)
		{
			Color bc = CpuBrandColor(hw);
			return new Rows(
				Side("CPU TEMP",  Fmt(hw.CpuTemp,  "0", "°C"), TempColor(hw.CpuTemp), 5, bc),
				Side("CPU POWER", Fmt(hw.CpuPower, "0", " W"), Color.DeepSkyBlue1,     5, bc));
		}

		// 2) CPU direita: agora são os 2 figlets da memória (LOAD da CPU sai)
		//    mantive o nome BuildCpuRight para não mexer em quem chama
		static string UsedTotalG(float? used, float? total) =>
			(used.HasValue  ? used.Value.ToString("0.0", CI) : "--") + "/" +
			(total.HasValue ? total.Value.ToString("0", CI)  : "--") + "G";

		static IRenderable BuildCpuRight(HardwareService hw)
		{
			float? ramPct  = RamPct(hw);
			float? virtPct = PctOf(hw.PageUsedGb, hw.PageTotalGb);
			Color bc = UsedColor(ramPct);   // borda = cor do card MEM

			return new Rows(
				Side("RAM",     UsedTotalG(hw.RamUsedGb,  hw.RamTotalGb),  UsedColor(ramPct),  5, bc),
				Side("VIRTUAL", UsedTotalG(hw.PageUsedGb, hw.PageTotalGb), UsedColor(virtPct), 5, bc));
		}		
		// ===================== MEM + DISK (5 linhas, mesmas colunas do BuildCardsRow) =====================
		static readonly CultureInfo CI = CultureInfo.InvariantCulture;

		static string Gb(float? v, string f = "0.0") =>
			v.HasValue ? v.Value.ToString(f, CI) + "G" : "--G";

		static float? PctOf(float? used, float? total) =>
			used.HasValue && total.HasValue && total.Value > 0 ? used.Value / total.Value * 100f : (float?)null;

		static string LifeColor(float? p) =>
			!p.HasValue ? "grey" : p.Value < 20 ? "red" : p.Value < 50 ? "yellow" : "springgreen2";

		static string WrittenFmt(float? gb) =>
			!gb.HasValue ? "--"
			: gb.Value >= 1024 ? (gb.Value / 1024f).ToString("0.0", CI) + " TB"
			: gb.Value.ToString("0", CI) + " GB";

		static Markup Mid(string markup) => new Markup(markup) { Justification = Justify.Center };

		/*static IRenderable BarLine(string label, float? pct, int len)
		{
			string txt = pct.HasValue ? pct.Value.ToString("0", CI) + "%" : "--%";
			return Mid($"[grey70]{label}[/] {BrailleBar(pct, len)} [white]{txt.PadLeft(4)}[/]");
		}*/

		static float? RamPct(HardwareService hw) => hw.RamLoad ?? PctOf(hw.RamUsedGb, hw.RamTotalGb);

		static StorageInfo Disk0(HardwareService hw)
		{
			string model = SaladXRayPanel.Program.HostDiskModel;
			var found = hw.Storages.Where(s => string.Equals(s.Name?.Trim(), model, StringComparison.OrdinalIgnoreCase)).ToList();
			return found.Count == 1 ? found[0] : null;   // sem certeza: não mostra dados de outro disco
		}

		// linha de 1 row que nunca quebra: desenha em 'natural' colunas e corta pela direita
		static IRenderable L1(IRenderable r, int natural) => new ClipBox(r, natural, 1);

		// ---------- MEM ----------

		static IRenderable BuildMemTable(HardwareService hw, string hex)
		{
			const string BAR_CH  = "▌";
			const string BAR_INV = "▐";
			const int W  = 23;       // entre as bordas
			const int A  = W - 9;    // 14: células do trecho 1 (colunas 0..A-1)
			const int C  = W - 12;   // 11: coluna do degrau (╮ / ╰) e início do trecho 2
			const int Bn = W - C;    // 12: células do trecho 2 (colunas C..W-1)

			string B(string s) => $"[white]{s}[/]";
			string H(int n) => new string('─', Math.Max(0, n));

			float? ramPct  = RamPct(hw);
			float? virtPct = PctOf(hw.PageUsedGb, hw.PageTotalGb);

			string PctCol(float? p) => !p.HasValue ? "grey" : p.Value >= 90 ? "red" : p.Value >= 70 ? "yellow" : "springgreen2";
			string PctTxt(float? p) => p.HasValue ? p.Value.ToString("0", CultureInfo.InvariantCulture) + "%" : "--%";

			// colunas preenchidas de 0..W (mesma conta da barra do CPU)
			int Full(float? p) => p.HasValue ? (int)Math.Round(Math.Clamp(p.Value, 0, 100) / 100.0 * W) : 0;

			// célula na coluna 'col' (0..W-1): gradiente se col < full, cinza se vazia
			string Cell(int col, int full, string ch) =>
				col < full ? $"[{GradHex(W <= 1 ? 0 : (double)col / (W - 1))}]{ch}[/]" : $"[grey23]{ch}[/]";

			// trecho de 'count' células a partir da coluna 'fromCol'.
			// ch = char padrão; first / last = char especial da 1ª / última célula (opcional)
			string Seg(int fromCol, int count, int full, string ch = BAR_CH, string first = null, string last = null)
			{
				var sb = new StringBuilder();
				for (int k = 0; k < count; k++)
				{
					string c = k == 0 && first != null ? first
							 : k == count - 1 && last != null ? last
							 : ch;
					sb.Append(Cell(fromCol + k, full, c));
				}
				return sb.ToString();
			}

			// texto no espaço livre ao lado do contorno (largura fixa)
			string Slot(string plain, string markup, int width, bool alignRight)
			{
				int gap = Math.Max(0, width - plain.Length);
				return alignRight ? new string(' ', gap) + markup : markup + new string(' ', gap);
			}
				// rótulo à esquerda + % colado na direita do slot (cresce para a esquerda)
			string RSlot(string lPlain, string lMarkup, string rPlain, string rMarkup, int width)
			{
				int gap = Math.Max(0, width - lPlain.Length - rPlain.Length);
				return lMarkup + new string(' ', gap) + rMarkup;
			}

			// GB inteiro: "64GB" / "--GB"
			string GbTxt(float? g) => g.HasValue ? g.Value.ToString("0", CultureInfo.InvariantCulture) + "GB" : "--GB";

			// ---- caixa 1: DDR5 (degrau ▘ na 1ª célula do trecho 2) ----
			int f1 = Full(ramPct);
			string rTxt = PctTxt(ramPct);

			string ddr = SaladXRayPanel.Program.RamType;
			string l1 = B("╭" + H(A) + "╮")
					  + RSlot(" " + ddr, $" [bold {hex}]{ddr}[/]",
							  rTxt, $"[bold {PctCol(ramPct)}]{rTxt}[/]", W - A);
			string l2 = B("│") + Seg(0, A, f1) + B("╰" + H(W - A - 1) + "╮");
			string l3 = B("╰" + H(C - 1) + "╮") + Seg(C, Bn, f1, BAR_CH, "▘") + B("│");
			string l4 = Slot("ALLOCATED", "[grey70]ALLOCATED[/]", C, false)
					  + B("╰" + H(W - C) + "╯");

			// ---- caixa 2: VIRTUAL MEM (barra ▐, degrau ▝ na última célula do trecho 1) ----
			int f2 = Full(virtPct);
			string vTxt = PctTxt(virtPct);

			float? allocGb = hw.RamUsedGb.HasValue ? hw.RamUsedGb.Value + (hw.PageUsedGb ?? 0f) : (float?)null;
			string vUsed = GbTxt(allocGb);
			string l5 = Slot(vUsed, $"[bold white]{vUsed}[/]", C, false)
					  + B("╭" + H(W - C) + "╮");
			string l6 = B("╭" + H(C - 1) + "╯") + Seg(C, Bn, f2, BAR_INV) + B("│");
			string l7 = B("│") + Seg(0, A, f2, BAR_INV, null, "▝") + B("╭" + H(W - A - 1) + "╯");
			string l8 = B("╰" + H(A) + "╯")
					  + RSlot(" VIRT", "[grey70] VIRT[/]",
							  vTxt, $"[bold {PctCol(virtPct)}]{vTxt}[/]", W - A);

			return new Rows(
				new Markup(l1),
				new Markup(l2),
				new Markup(l3),
				new Markup(l4),
				new Markup(l5),
				new Markup(l6),
				new Markup(l7),
				new Markup(l8));
		}

		static Panel BuildMemCard(HardwareService hw)
		{
			float? ramPct = RamPct(hw);
			Color c = UsedColor(ramPct);
			string hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";

			// altura 10 = 2 bordas + 8 linhas da tabela
			string sysTotal = hw.VirtTotalGb.HasValue
				? hw.VirtTotalGb.Value.ToString("0", CultureInfo.InvariantCulture) + "GB"
				: "--GB";
			var p = Brand(Card(" MEM ", BuildMemTable(hw, hex), 10), $" SYS MEMORY {sysTotal} ", c);

			// mesma largura do card da CPU (58 / 2 = 29): 2 bordas + 27 da tabela, sem padding
			p.Padding = new Padding(1, 0, 0, 0);
			p.Expand = false;
			p.Width = GPU_COL_W / 2;
			return p;
		}

		// CPU | MEM, lado a lado, 10 linhas, 58 colunas no total
		static IRenderable BuildCpuMemPair(HardwareService hw)
		{
			var g = new Grid();
			g.AddColumn(new GridColumn().NoWrap().Padding(0, 0, 0, 0));
			g.AddColumn(new GridColumn().NoWrap().Padding(0, 0, 0, 0));
			g.AddRow(BuildCpuCard(hw), BuildMemCard(hw));
			return g;
		}
		// ---------- DISK ----------
		static IRenderable BuildDiskLeft(HardwareService hw)
		{
			var d = Disk0(hw);
			return Side("READ /s", RateShort(d?.ReadBps), Color.DeepSkyBlue1, 5, UsedColor(d?.UsedPct));
		}

		static IRenderable BuildDiskRight(HardwareService hw)
		{
			var d = Disk0(hw);
			return Side("WRITE /s", RateShort(d?.WriteBps), Color.Orange1, 5, UsedColor(d?.UsedPct));
		}


		static string NdHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

		// monta 1 linha de largura exata: corta o que passar e completa com espaços
		static string NdFit(int width, params (string t, string st)[] parts)
		{
			width = Math.Max(0, width);
			var sb = new StringBuilder();
			int used = 0;
			foreach (var (t, st) in parts)
			{
				if (used >= width || string.IsNullOrEmpty(t)) continue;
				string x = used + t.Length > width ? t.Substring(0, width - used) : t;
				sb.Append(string.IsNullOrEmpty(st) ? Markup.Escape(x) : $"[{st}]{Markup.Escape(x)}[/]");
				used += x.Length;
			}
			if (used < width) sb.Append(' ', width - used);
			return sb.ToString();
		}

		// texto centralizado em 'width' colunas (corta com … se não couber)
		static string NdCtr(string text, string style, int width)
		{
			width = Math.Max(0, width);
			text = text ?? "";
			if (text.Length > width) text = width > 1 ? text.Substring(0, width - 1) + "…" : text.Substring(0, width);
			int l = (width - text.Length) / 2;
			string body = text.Length == 0 ? "" : $"[{style}]{Markup.Escape(text)}[/]";
			return new string(' ', l) + body + new string(' ', width - text.Length - l);
		}

		// barra de ▌ (cheia na cor 'on', vazia em grey23)
		static string NdBar(float? frac, int len, string on)
		{
			len = Math.Max(1, len);
			int full = frac.HasValue ? (int)Math.Round(Math.Clamp(frac.Value, 0f, 1f) * len) : 0;
			return (full > 0 ? $"[{on}]{new string('▌', full)}[/]" : "")
				 + (len - full > 0 ? $"[grey23]{new string('▌', len - full)}[/]" : "");
		}

		// barra de ▌ com o degradê verde -> amarelo -> vermelho (mesmo GradHex da CPU / MEM)
		static string NdBarGrad(float? frac, int len)
		{
			len = Math.Max(1, len);
			int full = frac.HasValue ? (int)Math.Round(Math.Clamp(frac.Value, 0f, 1f) * len) : 0;
			var sb = new StringBuilder();
			for (int i = 0; i < len; i++)
				sb.Append(i < full
					? $"[{GradHex(len <= 1 ? 0 : (double)i / (len - 1))}]▌[/]"
					: "[grey23]▌[/]");
			return sb.ToString();
		}

		// escala logarítmica: 1 KB/s = vazio, 125 MB/s (~1 Gbps) = cheio
		static float? NdFrac(float? bps)
		{
			if (!bps.HasValue) return null;
			double kb = bps.Value / 1024.0;
			if (kb <= 1) return 0f;
			return (float)Math.Clamp(Math.Log10(kb) / Math.Log10(125000.0), 0.0, 1.0);
		}

		static string NdGb(double g) =>
			g >= 1000 ? (g / 1024.0).ToString("0.0", CI) + "T" : g.ToString("0", CI) + "G";

	// ---------- NET: 10 linhas (conector RJ45 esticado + barra nos pinos) ----------
	static Panel BuildNetCardTall(HardwareService hw, int width)
	{
		string kind = hw.NetKind ?? "NET";
		Color col = kind == "WIFI" ? Color.DeepSkyBlue1
				  : kind == "LAN"  ? Color.Orange1 : Color.Grey;
		string hex = $"#{col.R:X2}{col.G:X2}{col.B:X2}";

		// ---- título: INTOCÁVEL ----
		bool active = SaladXRayPanel.Program.BandwidthActive;
		string id   = SaladXRayPanel.Program.BandwidthId;
		string head;
		if (active)
		{
			string idPart = id.Length > 0 ? $" [grey70]🆔 {Markup.Escape(id)}[/]" : "";
			head = $":globe_with_meridians:  [bold {hex}]{kind}[/]{idPart}";
		}
		else
		{
			head = $"[grey50]📡 {kind}[/]";
		}

		int n = width - 2;      // largura interna do Panel
		int c = n - 2;          // largura total do conector (recuado 1 coluna de cada lado)
		int b = c - 2;          // largura útil dentro da caixa RJ45

		string W(string x) => $"[white]{x}[/]";
		string H(int k) => new string('─', Math.Max(0, k));
		string Sp(int k) => new string(' ', Math.Max(0, k));
		string Box(string s) => " " + s + " "; // margem de 1 coluna de cada lado

		// Limpa o nome do adaptador para não repetir WIFI/LAN e evitar cortes
		string CleanAdapter(string? raw)
		{
			if (string.IsNullOrWhiteSpace(raw)) return "NO ADAPTER";
			string s = raw
				.Replace("(R)", "", StringComparison.OrdinalIgnoreCase)
				.Replace("(TM)", "", StringComparison.OrdinalIgnoreCase)
				.Replace("Wi-Fi 6E", "", StringComparison.OrdinalIgnoreCase)
				.Replace("Wi-Fi 6", "", StringComparison.OrdinalIgnoreCase)
				.Replace("Wi-Fi 7", "", StringComparison.OrdinalIgnoreCase)
				.Replace("Wi-Fi", "", StringComparison.OrdinalIgnoreCase)
				.Replace("Wireless-AC", "", StringComparison.OrdinalIgnoreCase)
				.Replace("Wireless", "", StringComparison.OrdinalIgnoreCase)
				.Replace("160MHz", "", StringComparison.OrdinalIgnoreCase)
				.Replace("80MHz", "", StringComparison.OrdinalIgnoreCase)
				.Replace("Gigabit", "", StringComparison.OrdinalIgnoreCase)
				.Replace("Ethernet Controller", "", StringComparison.OrdinalIgnoreCase)
				.Replace("Ethernet", "", StringComparison.OrdinalIgnoreCase)
				.Replace("Network Connection", "", StringComparison.OrdinalIgnoreCase)
				.Replace("Adapter", "", StringComparison.OrdinalIgnoreCase)
				.Replace("Family Controller", "", StringComparison.OrdinalIgnoreCase);

			s = string.Join(" ", s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
			return Cut(s, Math.Max(8, n - 2));
		}

		// Centraliza texto colorido em 'fit' colunas
		string Ctr(int fit, params (string t, string st)[] parts)
		{
			int len = 0;
			foreach (var (t, _) in parts) len += (t ?? "").Length;
			int l = Math.Max(0, (fit - len) / 2);
			var all = new List<(string t, string st)>(parts.Length + 1) { (new string(' ', l), "") };
			all.AddRange(parts);
			return NdFit(fit, all.ToArray());
		}

		// Nome do adaptador vai para dentro da tabela (linha 4). Trava: sem controle e máx. b-2 colunas
		string adapterName = CleanAdapter(hw.NetAdapter ?? hw.NetName);
		adapterName = new string(adapterName.Where(ch => !char.IsControl(ch)).ToArray());
		string adapterShort = Cut(adapterName, Math.Max(1, b - 2));

		// Linha 1: definida abaixo (topo do clipe)
		string r1;

		// Linhas 2 e 3: trava superior do conector RJ45
		int tw = Math.Clamp(c / 2, 8, Math.Max(8, c - 6));
		if ((c - tw) % 2 != 0) tw--; // garante simetria perfeita
		tw -= 2;                     // clipe 1 coluna mais estreito de cada lado

		int lm = Math.Max(2, (c - tw) / 2);
		int rm = c - lm - tw;

		r1 = Box(Sp(lm) + W("╭" + H(tw - 2) + "╮") + Sp(rm));
		string r2 = Box(Sp(lm - 2) + W("╭─┤╭" + H(tw - 4) + "╮├─╮") + Sp(rm - 2));
		string r3 = Box(W("╭" + H(lm - 3) + "╯ ╰╯") + Sp(tw - 4) + W("╰╯ ╰" + H(rm - 3) + "╮"));

		// Linha 4: nome do adaptador, logo abaixo da dobra do conector
		var sgs = SaladXRayPanel.Program.SgsNow;

		// Linha 5: % de utilização
		string pctTxt = hw.NetUtil.HasValue
			? Math.Clamp(hw.NetUtil.Value, 0f, 100f).ToString("0", CI) + "%"
			: "--%";
		
		string r4 = Box(W("│") + Ctr(b,
			(sgs.Online ? sgs.Node ?? "--" : "SGS OFFLINE", sgs.Online ? "bold white" : "#475569"),
			(sgs.Online ? "  " + sgs.Speed : "", "grey70")) + W("│"));

		// Linha 5: nome do nó SGS
		string r5 = Box(W("│") + Ctr(b,
			(sgs.Online ? sgs.RemoteIp ?? "--" : "", "grey70")) + W("│"));

		// Linha 6: corpo interno do conector esticado
		string r6 = Box(W("│") + Ctr(b,
			(Cut(adapterName, Math.Max(1, b - pctTxt.Length - 2)), hw.NetAdapter != null ? hex : "#475569"),
			("  " + pctTxt, "bold " + NdHex(LoadColor(hw.NetUtil)))) + W("│"));

		// Linha 7: barra de utilização LHM dourada no lugar dos 8 pinos do RJ45
		float? utilFrac = hw.NetUtil.HasValue ? Math.Clamp(hw.NetUtil.Value / 100f, 0f, 1f) : (float?)null;
		int pinBarW = Math.Max(4, b - 2); // 1 espaço de respiro interno de cada lado dos pinos
		string r7 = Box(W("│") + " " + NdBarGrad(utilFrac, pinBarW) + " " + W("│"));

		// Linha 8: base inferior do conector ocupando até a última linha do card
		string r8 = Box(W("╰" + H(b) + "╯"));

		var p = new Panel(new Rows(
			new Markup(r1), new Markup(r2), new Markup(r3), new Markup(r4),
			new Markup(r5), new Markup(r6), new Markup(r7), new Markup(r8)))
		{
			Border = BoxBorder.Square,
			Height = 10,
			Padding = new Padding(0, 0, 0, 0),
			Expand = false,
			Width = width
		};
		p.Header = new PanelHeader(" " + head + " ", Justify.Center);
		p.BorderStyle = new Style(col);
		return p;
	}


	// ---------- DISK: 10 linhas (placa M.2) ----------
	static Panel BuildDiskCardTall(HardwareService hw, int width)
	{
		var d = Disk0(hw);
		var (totalGb, freeGb) = SaladXRayPanel.Program.DiskSpaceGb();
		bool hasDrive = totalGb > 0;
		double usedGb = totalGb - freeGb;

		float? used = hasDrive ? (float)(usedGb / totalGb * 100.0) : d?.UsedPct;
		float? free = used.HasValue ? 100f - used.Value : (float?)null;
		float? act  = d?.ActivityPct;
		float? life = d?.LifePct;
		Color usedC = UsedColor(used);

		// título: só o modelo (a temperatura foi para a linha 1)
		string model = d == null ? "DISK" : Markup.Escape(Cut(d.Name, Math.Max(8, width - 8)));
		string title = $" {model} ";

		int n = width - 2;
		int u = Math.Max(10, n - 5);   // texto útil: recuo de 4 colunas + │ final

		string W(string x) => $"[white]{x}[/]";
		string H(int k) => new string('─', Math.Max(0, k));

		// DiskKind pode vir com colchetes já escapados ([[932 GB]]): desfaz antes de escapar de novo
		string kindRaw = (SaladXRayPanel.Program.DiskKind ?? "").Replace("[[", "[").Replace("]]", "]");

		string written = WrittenFmt(d?.WrittenGb);
		string lifeTxt = Fmt(life, "0", "%");
		string Pct(float? p) => p.HasValue ? p.Value.ToString("0", CI) + "%" : "--%";

		// centraliza uma linha colorida em 'u' colunas
		string Ctr(int fit, params (string t, string st)[] parts)
		{
			int len = 0;
			foreach (var (t, _) in parts) len += (t ?? "").Length;
			int l = Math.Max(0, (fit - len) / 2);
			var all = new List<(string t, string st)>(parts.Length + 1) { (new string(' ', l), "") };
			all.AddRange(parts);
			return NdFit(fit, all.ToArray());
		}

		// linha 1 (fora da tabela): tipo + capacidade + temperatura
		string tempTxt  = Fmt(d?.Temp, "0", "°C");
		string kindLine = NdFit(u, (kindRaw, "deepskyblue1"), (" · ", "grey50"), (tempTxt, NdHex(TempColor(d?.Temp))));

		// LIFE / WRTN centralizado
		string lifeSep  = 5 + lifeTxt.Length + 3 + 5 + written.Length > u ? " " : " · ";
		string lifeLine = Ctr(u, ("LIFE ", "grey70"), (lifeTxt, LifeColor(life)), (lifeSep, "grey50"),
		                      ("WRTN ", "grey70"), (written, "white"));
		string blankN   = NdFit(u - 1);

		// --- NOVO BLOCO: FREE em cima, USED embaixo | GB colorido à esquerda, % branco à direita ---
		string usedHex = !used.HasValue ? "grey89"
		               : used.Value >= 90f ? "#ff2a6d"   // Crítico (Vermelho/Rosa Choque)
		               : used.Value >= 75f ? "#ff9e00"   // Atenção (Laranja/Âmbar)
		               : "#00e676";                      // Normal (Verde Esmeralda)
		string freeHex = free.HasValue ? "#00e676" : "grey89";

		string freeGbT = (hasDrive ? NdGb(freeGb) : "--").PadLeft(4);
		string usedGbT = (hasDrive ? NdGb(usedGb) : "--").PadLeft(4);
		string freePct = Pct(free).PadLeft(4);
		string usedPct = Pct(used).PadLeft(4);

		// Largura da mini-barra ajustada ao espaço útil (mínimo 4, máximo 10 chars)
		int miniBarLen = Math.Clamp((u - 1) - 19, 4, 10);

		string BuildUsageRow(int fitWidth, string label, string gbStr, float? val, string hexColor, string pctStr)
		{
			int contentLen = 5 + gbStr.Length + 2 + miniBarLen + 2 + pctStr.Length;
			int padLeft = Math.Max(0, (fitWidth - contentLen) / 2);
			int padRight = Math.Max(0, fitWidth - contentLen - padLeft);

			return new string(' ', padLeft)
			     + NdFit(5, (label, "#64748b"))
			     + NdFit(gbStr.Length, (gbStr, "bold " + hexColor))
			     + "  "
			     + NdBar(val.HasValue ? val.Value / 100f : (float?)null, miniBarLen, hexColor)
			     + "  "
			     + NdFit(pctStr.Length, (pctStr, "#e2e8f0"))
			     + new string(' ', padRight);
		}

		string freeLine = BuildUsageRow(u, "FREE ", freeGbT, free, freeHex, freePct);
		string usedLine = BuildUsageRow(u - 1, "USED ", usedGbT, used, usedHex, usedPct);
		// ------------------------------------------------------------------------------------------

		// ACT: rótulo + barra ocupando todo o meio + %
		int bl = Math.Max(3, u - 5 - 1 - 4);
		string actTail = Pct(act).PadLeft(4);
		string actLine = NdFit(5, ("ACT  ", "grey70"))
		               + NdBar(act.HasValue ? act.Value / 100f : (float?)null, bl, NdHex(LoadColor(act)))
		               + " " + NdFit(4, (actTail, "white"));

		// recuo esquerdo (4 colunas): espaço + ☰ dourado bold (2 células) + espaço
		const string LFT = "[bold gold3]☰[/]  ";
		string Body(int r, string inner) => LFT + inner + W("│");
		// parede com degrau: inner tem u-1 colunas; o par final ocupa a última coluna + a borda
		string Notch(int r, string inner, bool top) => LFT + inner + W(top ? "╭┘" : "╰┐");
		// fora da tabela: mesmo recuo do texto interno (4 colunas) e mesma largura
		string Outside(string inner) => "    " + inner + " ";

		var rows = new List<IRenderable>
		{
			new Markup(Outside(kindLine)),                          // 1 nvme [capacidade] · temp
			new Markup(" " + W("┌" + H(n - 3) + "┐")),              // 2 topo da tabela
			new Markup(Body(3, freeLine)),                          // 3 FREE
			new Markup(Notch(4, usedLine, true)),                   // 4 USED  ╭┘
			new Markup(Notch(5, blankN, false)),                    // 5 espaço ╰┐
			new Markup(Body(6, lifeLine)),                          // 6 LIFE / WRTN
			new Markup(" " + W("└" + H(n - 3) + "┘")),              // 7 base da tabela
			new Markup(Outside(actLine))                            // 8 ACT
		};

		var p = new Panel(new Rows(rows))
		{
			Border = BoxBorder.Square,
			Height = 10,
			Padding = new Padding(0, 0, 0, 0),
			Expand = false,
			Width = width
		};
		return Brand(p, title, usedC);
	}


// ---------- NET | DISK lado a lado ----------
// rede >= 24 colunas; disco no máximo 15% mais largo que a rede (w = 58 -> 27 + 31)
static IRenderable BuildNetDiskRow(HardwareService hw, int w)
{
	int netW  = Math.Max(24, (int)Math.Ceiling(w / 2.15));
	int diskW = Math.Max(24, w - netW);

	var g = new Grid();
	g.AddColumn(new GridColumn().NoWrap().Width(netW).Padding(0, 0, 0, 0));
	g.AddColumn(new GridColumn().NoWrap().Width(diskW).Padding(0, 0, 0, 0));
	g.AddRow(BuildNetCardTall(hw, netW), BuildDiskCardTall(hw, diskW));
	return g;
}


public static IRenderable BuildLScreen(HardwareService hw, SaladXRayPanel.Models.XRayData data)
{
    // Expanded e Deck: placa só com GPU + 3 figlets de GPU de cada lado
    bool open = SaladXRayPanel.EventLog.Expanded || SaladXRayPanel.EventLog.IsDeck;
    IRenderable left  = open ? BuildGpuLeft(hw) : BuildLeftSide(hw, 0);
    IRenderable right = open ? BuildGpuSide(hw, true) : BuildRightSide(hw, 0, true);
    return GB.BuildLHeader(data, BuildBoardPanel(hw, data), left, right);
}

// mesma classe, logo abaixo: mantém o tamanho e apaga o conteúdo
sealed class BlankOf : IRenderable
{
    readonly IRenderable _in;
    public BlankOf(IRenderable i) { _in = i; }
    public Measurement Measure(RenderOptions o, int maxWidth) => _in.Measure(o, maxWidth);
    public IEnumerable<Segment> Render(RenderOptions o, int maxWidth)
    {
        foreach (var s in _in.Render(o, maxWidth))
            yield return s.IsLineBreak ? s : new Segment(new string(' ', s.CellCount()), Style.Plain);
    }
}


public static Panel BuildBoardPanel(HardwareService hw, SaladXRayPanel.Models.XRayData data)
{
    string name = string.IsNullOrWhiteSpace(hw.MbName) ? "--" : Markup.Escape(Cut(hw.MbName, 40));

    const float MB_YELLOW = 60f, MB_RED = 75f;
    string tc = !hw.MbTemp.HasValue ? "grey"
              : hw.MbTemp.Value >= MB_RED ? "red"
              : hw.MbTemp.Value >= MB_YELLOW ? "yellow" : "springgreen2";
    string mbTemp = $" · [{tc}]{Fmt(hw.MbTemp, "0", "°C")}[/]";

    // GPU define a largura; os outros cards copiam
    var gpu = (Panel)GpuMain(hw, data);
    int w = gpu.Width ?? 70;

    static Panel Fix(Panel p, int width)
    {
        p.Expand = false;
        p.Width = width;
        return p;
    }

    // syslog aberto: a placa encolhe e fica só com a GPU (o telão vai para fora, embaixo)
    IRenderable stack = (SaladXRayPanel.EventLog.Expanded || SaladXRayPanel.EventLog.IsDeck)
        ? new Rows(
            new Text(""),
            gpu)                                  // 15
        : new Rows(
            new Text(""),
            gpu,                                  // 15
            BuildCpuMemPair(hw),                  // 10
			BuildNetDiskRow(hw, w));

    return new Panel(new Align(stack, HorizontalAlignment.Center))
    {
        Header = new PanelHeader($"[paleturquoise1]{name}[/]{mbTemp}", Justify.Center),
        Border = BoxBorder.Square,
        BorderStyle = new Style(GB.BorderTint(0)),
        Width = GB.L_BOARD_W,
        Padding = new Padding(0, 0, 0, 0),
        Expand = false
    };
}


public static IRenderable BuildLeftSide(HardwareService hw, int gap = 2)
{
    var rows = new List<IRenderable>();
    for (int i = 0; i < gap; i++) rows.Add(new Text(""));

    rows.Add(BuildGpuLeft(hw));                                                         // 15: POWER / FAN / TEMP
    rows.Add(BuildCpuSide(hw));                                                         // 10: CPU TEMP / FAN RPM
rows.Add(NetBox("NET DOWN /s", RateShort(hw.NetDownBps), NetBrandColor(hw)));       //  5
rows.Add(NetBox("NET UP /s",   RateShort(hw.NetUpBps),   NetBrandColor(hw)));       //  5

    return new Rows(rows);
}

public static IRenderable BuildRightSide(HardwareService hw, int gap = 2, bool lMode = false)
{
    var rows = new List<IRenderable>();
    for (int i = 0; i < gap; i++) rows.Add(new Text(""));

    rows.Add(BuildGpuSide(hw, lMode));                                                  // 15: VRAM / MEM / CORE
    rows.Add(BuildCpuRight(hw));                                                        // 10: RAM / VIRTUAL
	rows.Add(BuildDiskLeft(hw));                                                        //  5: READ
	rows.Add(BuildDiskRight(hw));                                                       //  5: WRITE

    return new Rows(rows);
}

 // ===================== CARD PLACA-MÃE (10 linhas) =====================
        static IRenderable MemItem(string label, float? used, float? total, Color c)
        {
            float? pct = used.HasValue && total.HasValue && total.Value > 0 ? used.Value / total.Value * 100f : (float?)null;
            string val = used.HasValue ? $"{used.Value.ToString("0.0", CultureInfo.InvariantCulture)}G" : "--G";
            string t = total.HasValue ? $" / {total.Value.ToString("0", CultureInfo.InvariantCulture)}G" : "";
            return new Rows(
                new Markup($"[paleturquoise1]{Markup.Escape(label + t)}[/]") { Justification = Justify.Center },
                new FigletText(LabelFont, val).Color(c).Centered(),
                new Markup(BrailleBar(pct, 18)) { Justification = Justify.Center });
        }

        static IRenderable BuildBoardRow(HardwareService hw)
        {
            var d = Disk0(hw);
            float? used = d?.UsedPct;
            float? free = used.HasValue ? 100f - used.Value : (float?)null;
            Color diskC = used.HasValue && used.Value >= 90 ? Color.Red
                        : used.HasValue && used.Value >= 80 ? Color.Yellow : Color.SpringGreen2;

            string name = string.IsNullOrWhiteSpace(hw.MbName) ? "" : " · " + Markup.Escape(Cut(hw.MbName, 40));
            const float MB_YELLOW = 60f, MB_RED = 75f;
            string tc = !hw.MbTemp.HasValue ? "grey"
                      : hw.MbTemp.Value >= MB_RED ? "red"
                      : hw.MbTemp.Value >= MB_YELLOW ? "yellow" : "springgreen2";
            string mbTemp = $" · [{tc}]{Fmt(hw.MbTemp, "0", "°C")}[/]";

            // esquerda: DISK (5 + 5 = 10); direita: livre
            var left = new Rows(
                Side("DISK USED", Fmt(used, "0", "%"), diskC),
                Side("DISK FREE", Fmt(free, "0", "%"), Color.SpringGreen2));

            IRenderable right = new Text("");

            IRenderable Item(string label, string value, Color c) => new Rows(
                new Markup($"[paleturquoise1]{Markup.Escape(label)}[/]") { Justification = Justify.Center },
                new FigletText(LabelFont, value).Color(c).Centered());

            var vals = new Grid().Expand();
            for (int i = 0; i < 4; i++) vals.AddColumn(new GridColumn().Padding(0, 0, 0, 0));
            vals.AddRow(
                MemItem("RAM", hw.RamUsedGb, hw.RamTotalGb, Color.SpringGreen2),
                MemItem("VIRT", hw.VirtUsedGb, hw.VirtTotalGb, Color.Orange1),
                Item("VCORE", Fmt(hw.MbVcore, "0.00", "V"), Color.DeepSkyBlue1),
                new Text(""));   // buraco livre

            var center = new Panel(new Rows(new Text(""), vals))
            {
                Header = new PanelHeader($"[paleturquoise1]MOTHERBOARD{name}[/]{mbTemp}", Justify.Center),
                Border = BoxBorder.Square,
                BorderStyle = new Style(GB.BorderTint(0)),
                Height = 10,
                Padding = new Padding(0, 0, 0, 0),
                Expand = true
            };

            var root = new Grid().Expand();
            root.AddColumn(new GridColumn().NoWrap().Width(GB.LEFT_COL_W).Padding(0, 0, 0, 0));
            root.AddColumn(new GridColumn().Padding(0, 0, 0, 0));
            root.AddColumn(new GridColumn().NoWrap().Width(GB.PULSE_COL_W).Padding(0, 0, 0, 0));
            root.AddRow(left, center, right);

            return root;
        }
    }   // <- fecha HardwareCard


sealed class GpuBoardArt : IRenderable
    {
        // ───────────────────────── medidas (tudo derivado daqui) ─────────────────────────
        const int FAN_H = 7;
        const int FAN_W = FAN_H * 2;
        const int JOINT_W = 1;
        const int GAP = 0;

        const int FAN1 = 1 + GAP;
        const int JOINT1 = FAN1 + FAN_W;
        const int FAN2 = JOINT1 + JOINT_W;
        const int JOINT2 = FAN2 + FAN_W;
        const int FAN3 = JOINT2 + JOINT_W;

        const int BW = FAN3 + FAN_W + GAP + 1;   // 40 (borda esquerda = col 0)
        const int W = BW;

        // placa (canvas só dela)
        const int TOP = 0;
        const int FAN_ROW = TOP + 1;
        const int BOT = FAN_ROW + FAN_H;         // 7
        const int H = BOT + 2;                   // 9

        // moldura do figlet: 1 linha de topo + 3 de figlet + 1 de base
        const int BOX_H = 5;
        const int SINK = 2;                      // quantas linhas o figlet afunda na placa (0 = colado, como antes)
        const int BOARD_Y = BOX_H - 1 - SINK;    // linha da grade onde começa a placa (2)
        const int GRID_H = BOARD_Y + H + 2;      // 13

        public const int BoardWidth = W + 1;     // 1 coluna do Lead (═) + 40

        const int FAN_BLADES = 7;
        const double FAN_BLADE_W = 0.45;
        const double FAN_SWIRL = 0.16;
        const double R = FAN_W;
        const double RING_IN = R - 1.8, RING_OUT = R - 0.3;
        const double BLADE_IN = R * 0.32, BLADE_OUT = R - 2.8;
        const double HUB_OUT = R * 0.23;

        const string Cyan = "cyan1";   // só a moldura do figlet

        // 2 estados: sem workload = prata / com workload = colorido
        static bool Live;
        static string ColTeal   => Live ? "#24c88b" : "#b8bec2";
        static string ColSilver => Live ? "#b8bec2" : "#b8bec2";
        static string ColDim    => Live ? "#5b6266" : "#6b7377";
        static string ColGold   => Live ? "#eab308" : "#8a9094";   // dentes de encaixe

        // hélice e anel: degradê ciano -> verde, de cima para baixo
        static string BladeColor(int cr)
        {
            if (!Live) return "#b8bec2";
            double t = FAN_H <= 1 ? 0 : (double)cr / (FAN_H - 1);
            int r = (int)(0x22 + (0x24 - 0x22) * t);
            int g = (int)(0xd3 + (0xc8 - 0xd3) * t);
            int b = (int)(0xee + (0x8b - 0xee) * t);
            return $"#{r:x2}{g:x2}{b:x2}";
        }
        static string RingColor(int cr) => Live ? BladeColor(cr) : "#8a9094";

        // miolo: laranja nas pontas, vermelho no centro
        static string HubColor(int cr)
        {
            if (!Live) return "#5b6266";
            int d = Math.Abs(cr - (FAN_H - 1) / 2);
            return d == 0 ? "#ef4b2b" : d == 1 ? "#f26a1b" : "#ff8a1a";
        }

        static readonly Style FrameStyle = Style.Parse(Cyan);

        // figlet vindo de fora (o mesmo do card da demanda)
        readonly IRenderable _fig;
		readonly bool _active;
		readonly float? _fan;   // % do fan (hw.GpuFan); null = sem sensor
		readonly float? _load;  // % de LOAD (hw.GpuLoad); null = sem sensor
		public GpuBoardArt(IRenderable fig, bool active = false, float? fan = null, float? load = null)
		{ _fig = fig; _active = active; _fan = fan; _load = load; }

		// verde -> amarelo -> vermelho, t = 0..1
		static string LoadHex(double t)
		{
			t = Math.Clamp(t, 0, 1);
			int r = t < 0.5 ? (int)(255 * t * 2) : 255;
			int g = t < 0.5 ? 255 : (int)(255 * (1 - (t - 0.5) * 2));
			return $"#{r:X2}{g:X2}00";
		}

		const double FAN_REV_PER_SEC = 0.6;
		static double _fanNow;                        // maior % usado no último Tick
		static DateTime _lastFrame = DateTime.MinValue;

		public static bool NeedsFrame()
		{
			if (_fanNow <= 0) return false;
			double age = (DateTime.UtcNow - _lastFrame).TotalMilliseconds;
			return age >= 100 && age < 1500;          // >1,5 s sem desenhar = card fora da tela
		}

		// 0 = LOAD, 1 = VRAM, 2 = POWER (preencha _pct antes do Tick)
		static readonly int[] _pct = { 100, 100, 100 };
		static readonly int[] _dir = { 1, -1, 1 };    // 1 = anti-horário, -1 = horário (o do meio inverte)
		static readonly double[] _speed = new double[3];
		static readonly double[] _angle = new double[3];
		static long _lastTs = System.Diagnostics.Stopwatch.GetTimestamp();

		static bool _animManual;              // M: ligada sem prazo (não é gravada)
		static DateTime? _autoStart;          // início da janela automática
		public static bool AnimOn
		{
			get
			{
				if (!Program.GpuWorkloadActive) { _autoStart = null; return _animManual; }
				return _animManual || _autoStart == null || (DateTime.UtcNow - _autoStart.Value).TotalSeconds < 10;
			}
			set
			{
				_animManual = value;
				if (!value) _autoStart = DateTime.MinValue;   // desligou: fica off neste workload

				_lastTs = System.Diagnostics.Stopwatch.GetTimestamp();   // sem salto de tempo ao religar
				_lastFrame = DateTime.UtcNow;                            // NeedsFrame volta a pedir quadros
			}
		}

		// chame UMA vez por quadro, antes dos 3 PutFan
		static void Tick(double fan)
{
	if (!AnimOn) return;
	long now = System.Diagnostics.Stopwatch.GetTimestamp();
	double dt = Math.Min((now - _lastTs) / (double)System.Diagnostics.Stopwatch.Frequency, 0.25);
	_lastTs = now;

	// rad/s alvo, linear com o %: 10% = 0,57 | 50% = 1,65 | 80% = 2,46 | 100% = 3,00
	double target = fan <= 0 ? 0 : 0.3 + fan / 100.0 * 2.7;
	double k = 1 - Math.Exp(-dt * 2.5);                 // acelera / desacelera suave

	// quadro lento não pode dar salto grande: passo máx. 0,33 rad (< meio passo entre pás, 0,449)
	double adv = Math.Min(dt, 0.11);

	for (int i = 0; i < 3; i++)
	{
		_speed[i] += (target - _speed[i]) * k;
		_angle[i] += _dir[i] * Math.Min(_speed[i] * adv, 0.33);
		_angle[i] %= 2 * Math.PI;
	}

	_fanNow = fan;
	_lastFrame = DateTime.UtcNow;
}
		//tick ok lento
		/*static void Tick(double fan)
		{
			long now = System.Diagnostics.Stopwatch.GetTimestamp();
			double dt = Math.Min((now - _lastTs) / (double)System.Diagnostics.Stopwatch.Frequency, 0.25);
			_lastTs = now;

			double k = 1 - Math.Exp(-dt * 1.7);                       // acelera / desacelera suave
			double target = fan <= 0 ? 0 : 0.15 + fan / 100.0 * 0.25;

			for (int i = 0; i < 3; i++)
			{
				_speed[i] += (target - _speed[i]) * k;
				_angle[i] += _dir[i] * Math.Min(_speed[i] * dt * 20, 0.40);   // teto por quadro
			}

			_fanNow = fan;
			_lastFrame = DateTime.UtcNow;
		}*/

        // ───────────────────────── IRenderable ─────────────────────────
        public Measurement Measure(RenderOptions o, int maxWidth) => new Measurement(1, maxWidth);

        static string SafeMarkup()
        {
            try { return BuildMarkup(); }
            catch { return ""; }
        }

        static void Set((string ch, Style st)[][] grid, int row, int col, string ch, Style st)
        {
            if (row < 0 || row >= GRID_H || col < 0 || col >= BoardWidth) return;
            grid[row][col] = (ch, st);
        }

        public IEnumerable<Segment> Render(RenderOptions o, int maxWidth)
        {
            static bool Ink((string ch, Style st) c) => !string.IsNullOrWhiteSpace(c.ch);

            Live = _active;
            if (_active && _fan > 0) _autoStart ??= DateTime.UtcNow;   // carga + fan girando: começam os 10 s

			{
				Tick(_fan.HasValue ? Math.Clamp((double)_fan.Value, 0, 100) : 0);
			}

            // ---------- grade de células (col 0 = Lead da placa) ----------
            var grid = new (string ch, Style st)[GRID_H][];
            for (int r = 0; r < GRID_H; r++)
            {
                grid[r] = new (string ch, Style st)[BoardWidth];
                for (int c = 0; c < BoardWidth; c++) grid[r][c] = (" ", Style.Plain);
            }

            // ---------- 1) camada de baixo: a placa ----------
            string markup = SafeMarkup();
            if (markup.Length > 0)
            {
                var segs = ((IRenderable)new Markup(markup)).Render(o, 80).ToList();
                var brows = Segment.SplitLines(segs).Select(r => r.ToList()).ToList();
                for (int r = 0; r < brows.Count && BOARD_Y + r < GRID_H; r++)
                {
                    int c = 0;
                    foreach (var seg in brows[r])
                    {
                        if (seg.IsLineBreak) continue;
                        foreach (var rune in seg.Text.EnumerateRunes())
                        {
                            if (c >= BoardWidth) break;
                            grid[BOARD_Y + r][c++] = (rune.ToString(), seg.Style);
                        }
                    }
                }
            }

            // ---------- 2) MEDE o figlet (só a tinta, na horizontal) ----------
            var g = new List<List<(string ch, Style st)>>();
            foreach (var line in Segment.SplitLines(_fig.Render(o, 1000)))
            {
                var cells = new List<(string ch, Style st)>();
                foreach (var seg in line)
                {
                    if (seg.IsLineBreak) continue;
                    foreach (var r in seg.Text.EnumerateRunes())
                        cells.Add((r.ToString(), seg.Style));
                }
                g.Add(cells);
            }
            g = g.Take(3).ToList();

            var inked = g.Where(r => r.Any(Ink)).ToList();
            int l = 0, figW = 0;
            if (inked.Count > 0)
            {
                l = inked.Min(r => r.FindIndex(Ink));
                figW = inked.Max(r => r.FindLastIndex(Ink)) + 1 - l;
            }

            // ---------- 3) camada de cima: moldura + figlet (vence a placa, só no espaço dela) ----------
            if (figW > 0)
            {
                int boxW = Math.Min(figW + 4, BW - 4);                              // 1 de respiro + 1 borda de cada lado
                if ((BW - boxW) % 2 != 0) boxW = Math.Min(boxW + 1, BW - 4);        // mesma paridade = centro exato
                int left = (BW - boxW) / 2;
                int inner = boxW - 2;
                int shown = Math.Min(figW, inner - 2);
                int padL = (inner - shown) / 2;
                int x0 = 1 + left;                                                   // 1 = coluna do Lead
                int xr = x0 + boxW - 1;

                // topo
                Set(grid, 0, x0, "╭", FrameStyle);
                for (int k = 1; k <= inner; k++) Set(grid, 0, x0 + k, "─", FrameStyle);
                Set(grid, 0, xr, "╮", FrameStyle);

                // 3 linhas de figlet: apaga o que a placa tinha aqui e escreve por cima
                int offY = (3 - g.Count) / 2;
                for (int i = 0; i < 3; i++)
                {
                    int row = 1 + i;
                    Set(grid, row, x0, "│", FrameStyle);
                    for (int k = 1; k <= inner; k++) Set(grid, row, x0 + k, " ", Style.Plain);

                    int gi = i - offY;
                    for (int c = l; c < l + shown; c++)
                    {
                        var cell = gi >= 0 && gi < g.Count && c < g[gi].Count ? g[gi][c] : (" ", Style.Plain);
                        Set(grid, row, x0 + 1 + padL + (c - l), cell.Item1, cell.Item2);
                    }

                    Set(grid, row, xr, "│", FrameStyle);
                }

                // base
                Set(grid, BOX_H - 1, x0, "╰", FrameStyle);
                for (int k = 1; k <= inner; k++) Set(grid, BOX_H - 1, x0 + k, "─", FrameStyle);
                Set(grid, BOX_H - 1, xr, "╯", FrameStyle);
            }
			
// ---------- 4) emite a grade + barra de LOAD (2 linhas) na parede direita do card ----------
            int pad = Math.Max(0, (maxWidth - BoardWidth) / 2);
            int visible = Math.Max(0, Math.Min(BoardWidth, maxWidth - pad));

            const int SEGS = 5;
            const int BAR_PAD = 1;                                   // colunas livres entre a barra e a parede
            const int RAMP = 4;                                      // quantos segmentos finais crescem
            const string RAMP_CH = "▂▄▆█";                           // altura na linha de cima (RAMP chars)
            int barW = (SEGS - 1) * 2 + 1;
            int barX = maxWidth - BAR_PAD - barW;                    // coluna onde a barra começa
            int on = _load.HasValue
                ? (int)Math.Round(Math.Clamp((double)_load.Value, 0, 100) / 100.0 * SEGS)
                : 0;

            var segStyle = new Style[SEGS];
            for (int i = 0; i < SEGS; i++)
                segStyle[i] = i < on
                    ? Style.Parse(LoadHex((double)i / (SEGS - 1)))
                    : Style.Parse("grey23");

            int topRow = GRID_H - 3;                                 // linha de cima da barra (rampa)
            int barRow = GRID_H - 2;                                 // linha de baixo da barra (▀)

            const string SUP = "⁰¹²³⁴⁵⁶⁷⁸⁹";
            const int NUM_W = 3;                                     // "¹⁰⁰"
            string num = _load.HasValue
                ? string.Concat(((int)Math.Round(Math.Clamp((double)_load.Value, 0, 100)))
                    .ToString().Select(d => SUP[d - '0']))
                : "";
            var numStyle = _load.HasValue
                ? Style.Parse(LoadHex(Math.Clamp((double)_load.Value, 0, 100) / 100.0))
                : Style.Parse("grey23");

            for (int r = 0; r < GRID_H; r++)
            {
                bool overlay = r == topRow || r == barRow;
                int cut = overlay
                    ? Math.Clamp(barX - pad - (r == barRow ? NUM_W + 1 : 0), 0, visible)
                    : visible;

                if (pad > 0) yield return new Segment(new string(' ', pad));

                var sb = new StringBuilder();
                Style run = grid[r][0].st;
                for (int c = 0; c < cut; c++)
                {
                    var cell = grid[r][c];
                    if (sb.Length > 0 && !cell.st.Equals(run))
                    {
                        yield return new Segment(sb.ToString(), run);
                        sb.Clear();
                    }
                    run = cell.st;
                    sb.Append(cell.ch);
                }
                if (sb.Length > 0) yield return new Segment(sb.ToString(), run);

                int used = pad + cut;
                if (overlay && barX >= used)
                {
                    if (r == barRow && num.Length > 0)
                    {
                        int numX = barX - 1 - num.Length;            // alinhado à direita, 1 de espaço até a barra
                        if (numX > used) yield return new Segment(new string(' ', numX - used));
                        yield return new Segment(num + " ", numStyle);
                        used = barX;
                    }
                    if (barX > used) yield return new Segment(new string(' ', barX - used));
					
                    for (int i = 0; i < SEGS; i++)
                    {
                        string ch;
                        if (r == barRow) ch = "▀";
                        else
                        {
                            int j = i - (SEGS - RAMP);
                            ch = j >= 0 ? RAMP_CH[j].ToString() : " ";
                        }
                        yield return new Segment(i < SEGS - 1 ? ch + " " : ch, segStyle[i]);
                    }
                    used = barX + barW;
                }

                if (used < maxWidth) yield return new Segment(new string(' ', maxWidth - used));
                yield return Segment.LineBreak;
            }


		}

        static string BuildMarkup()
        {
            var c = new BoardCanvas();
            DrawShroud(c);
            DrawBottom(c);
            DrawSide(c);
            return c.ToMarkup();
        }

        // ───────────────────────── grade da placa ─────────────────────────
        sealed class BoardCanvas
        {
            readonly string[,] _ch = new string[H, W];
            readonly string[,] _col = new string[H, W];
            readonly bool[,] _bold = new bool[H, W];
            readonly string[] _lead = new string[H];

            public void Lead(int row, string text, string color)
            {
                if (row >= 0 && row < H)
                    _lead[row] = Tag(color, text);
            }

            public void Put(int row, int col, string text, string color = null, bool bold = false)
            {
                if (row < 0 || row >= H)
                    return;

                foreach (var r in text.EnumerateRunes())
                {
                    if (col >= W)
                        break;

                    bool wide = r.Value > 0xFFFF;

                    if (col >= 0)
                    {
                        _ch[row, col] = r.ToString();
                        _col[row, col] = r.Value == 32 ? null : color;
                        _bold[row, col] = r.Value != 32 && bold;

                        if (wide && col + 1 < W)
                        {
                            _ch[row, col + 1] = "";
                            _col[row, col + 1] = null;
                            _bold[row, col + 1] = false;
                        }
                    }

                    col += wide ? 2 : 1;
                }
            }

            public string ToMarkup()
            {
                var sb = new StringBuilder(W * H * 3);

                for (int r = 0; r < H; r++)
                {
                    sb.Append(_lead[r] ?? " ");
                    string runColor = null;
                    bool runBold = false;
                    var run = new StringBuilder(W);

                    for (int c = 0; c < W; c++)
                    {
                        string ch = _ch[r, c] ?? " ";
                        if (ch.Length == 0)
                            continue;

                        string color = _col[r, c];
                        bool bold = _bold[r, c];

                        if (color != runColor || bold != runBold)
                        {
                            Flush(sb, run, runColor, runBold);
                            runColor = color;
                            runBold = bold;
                        }

                        run.Append(ch);
                    }

                    Flush(sb, run, runColor, runBold);
                    if (r < H - 1)
                        sb.Append('\n');
                }

                return sb.ToString();
            }

            static void Flush(StringBuilder sb, StringBuilder run, string color, bool bold)
            {
                if (run.Length == 0)
                    return;

                if (color == null)
                    sb.Append(Markup.Escape(run.ToString()));
                else
                    sb.Append(Tag(color, run.ToString(), bold));

                run.Clear();
            }
        }

        static string Tag(string hexColor, string text, bool bold = false)
        {
            string escaped = Markup.Escape(text);
            return bold
                ? $"[{hexColor} bold]{escaped}[/]"
                : $"[{hexColor}]{escaped}[/]";
        }

        // ───────────────────────── placa ─────────────────────────
		static void DrawSide(BoardCanvas c)
        {
            c.Lead(TOP + 1, "═", ColSilver);
            c.Put(TOP + 1, 0, "╗", ColSilver);

            for (int r = TOP + 2; r <= BOT + 1; r++)
                c.Put(r, 0, "║", ColSilver);
        }

        static void DrawShroud(BoardCanvas c)
        {
            c.Put(TOP, 1, "╱" + new string('─', BW - 4) + "╲", ColSilver);
            c.Put(BOT, 1, "╲" + new string('─', BW - 4) + "╱", ColSilver);

            int tealOff = (FAN_W - 7) / 2;
            int[] gapCols = { FAN1 + tealOff + 3, FAN2 + tealOff + 0 };
            int fi = 0;
            foreach (int fx in new[] { FAN1, FAN2, FAN3 })
            {
                int x = fx + tealOff;
                c.Put(TOP, x, "─── ───", ColTeal);

                if (fi < gapCols.Length)
                {
                    int g = gapCols[fi];
                    c.Put(BOT, x, new string('─', g - x), ColTeal);
                    c.Put(BOT, g, "╭╮", ColTeal);
                    c.Put(BOT, g + 2, new string('─', x + 7 - (g + 2)), ColTeal);
                }
                else
                {
                    c.Put(BOT, x, "─── ───", ColTeal);
                }
                fi++;
            }

            for (int r = FAN_ROW; r < BOT; r++)
            {
                c.Put(r, 0, "│", ColSilver);
                c.Put(r, BW - 1, "│", ColSilver);
            }

            int last = BOT - 1;

            c.Put(FAN_ROW, 1, "▽", ColTeal);
            c.Put(last, 1, "△", ColTeal);
            c.Put(FAN_ROW, BW - 2, "▽", ColTeal);
            c.Put(last, BW - 2, "△", ColTeal);

            DrawJoint(c, FAN_ROW, JOINT1);
            DrawJoint(c, FAN_ROW, JOINT2);

            PutFan(c, FAN_ROW, FAN1, _angle[0], _pct[0]);
            PutFan(c, FAN_ROW, FAN2, _angle[1], _pct[1]);
            PutFan(c, FAN_ROW, FAN3, _angle[2], _pct[2]);
        }

static void DrawJoint(BoardCanvas c, int row0, int col)
{
    // conjunto de 5 linhas, centralizado na altura da ventoinha
    int top = row0 + Math.Max(0, (FAN_H - 5) / 2);

    // em cima: ╲ ╱ e Y
    c.Put(top, col - 1, "╲", ColDim);
    c.Put(top, col + 1, "╱", ColDim);
    c.Put(top + 1, col, "Y", ColSilver);

    // 1 palito só
    c.Put(top + 2, col, "│", ColSilver);

    // embaixo: Ꟛ e ╱ ╲
    c.Put(top + 3, col, "Ꟛ", ColSilver);

    // diagonais continuam abrindo até a última linha
    int lastRow = row0 + FAN_H - 1;
    for (int r = top + 4, k = 1; r <= Math.Max(lastRow, top + 4); r++, k++)
    {
        c.Put(r, col - k, "╱", ColDim);
        c.Put(r, col + k, "╲", ColDim);
    }
	// diagonais continuam abrindo até a primeira linha
    for (int r = top - 1, k = 1; r >= row0; r--, k++)
    {
        c.Put(r, col - 1 - k, "╲", ColDim);
        c.Put(r, col + 1 + k, "╱", ColDim);
    }
}


        static void PutFan(BoardCanvas c, int row0, int col0, double angle, int pct)
        {
            const int PW = FAN_W * 2, PH = FAN_H * 4;
            const double cx = (PW - 1) / 2.0, cy = (PH - 1) / 2.0;
            const double step = 2 * Math.PI / FAN_BLADES;

            pct = Math.Clamp(pct, 0, 100);
            double fill = pct / 100.0;

            var layer = new int[PH, PW];
            var pos = new double[PH, PW];
            for (int y = 0; y < PH; y++)
            {
                for (int x = 0; x < PW; x++)
                {
                    double dx = x - cx, dy = y - cy;
                    double r = Math.Sqrt(dx * dx + dy * dy);

                    if (r >= RING_IN && r <= RING_OUT)
                    {
                        double a = Math.Atan2(dx, -dy);
                        if (a < 0) a += 2 * Math.PI;
                        pos[y, x] = a / (2 * Math.PI);
                        layer[y, x] = pos[y, x] < fill ? 1 : 4;
                    }
                    else if (r <= HUB_OUT)
                    {
                        layer[y, x] = 3;
                    }
                    else if (r >= BLADE_IN && r <= BLADE_OUT)
                    {
                        double t = (Math.Atan2(dy, dx) - FAN_SWIRL * r - angle) / step;
                        t -= Math.Floor(t);
                        if (t < FAN_BLADE_W) layer[y, x] = 2;
                    }
                }
            }

            int[,] bit =
            {
                { 0x01, 0x02, 0x04, 0x40 },
                { 0x08, 0x10, 0x20, 0x80 }
            };

            for (int cr = 0; cr < FAN_H; cr++)
            {
                for (int cc = 0; cc < FAN_W; cc++)
                {
                    int ringMask = 0, hubMask = 0, bladeMask = 0, on = 0;
                    double ratio = 0;

                    for (int px = 0; px < 2; px++)
                    {
                        for (int py = 0; py < 4; py++)
                        {
                            int l = layer[cr * 4 + py, cc * 2 + px];
                            if (l == 0) continue;
                            if (l == 2) { bladeMask |= bit[px, py]; continue; }
                            if (l == 3) { hubMask |= bit[px, py]; continue; }

                            ringMask |= bit[px, py];
                            if (l == 1) { on++; ratio = Math.Max(ratio, pos[cr * 4 + py, cc * 2 + px]); }
                        }
                    }

                    int mask = ringMask | hubMask | bladeMask;   // junta os pontos, como no mock
                    if (mask == 0) continue;

                    string color = on > 0 ? RingColor(cr)
                                 : hubMask != 0 ? HubColor(cr)
                                 : bladeMask != 0 ? BladeColor(cr)
                                 : "grey23";

                    c.Put(row0 + cr, col0 + cc, ((char)(0x2800 + mask)).ToString(), color);
                }
            }
        }

        static void DrawBottom(BoardCanvas c)
        {
            c.Put(BOT + 1, 4, "║▌▌▌▐║▌▌▌▌▌▌▌▌▌▌▝▀", ColGold);
        }
    }


    // ===================== CAIXA DE TAMANHO FIXO =====================
    sealed class FixedBox : IRenderable
    {
        readonly Func<IRenderable> _build;
        readonly int _h;
        public FixedBox(Func<IRenderable> build, int height) { _build = build; _h = height; }

        public Measurement Measure(RenderOptions o, int maxWidth) => new Measurement(maxWidth, maxWidth);

        public IEnumerable<Segment> Render(RenderOptions o, int maxWidth)
        {
            List<Segment> segs;
            try { segs = _build().Render(o, maxWidth).ToList(); }
            catch { segs = new List<Segment>(); }   // erro de hardware não derruba a tela

            var lines = Segment.SplitLines(segs);
            for (int i = 0; i < _h; i++)
            {
                if (i < lines.Count)
                {
                    var line = Segment.Truncate(lines[i], maxWidth).ToList();
                    int w = Segment.CellCount(line);
                    foreach (var s in line) yield return s;
                    if (w < maxWidth) yield return new Segment(new string(' ', maxWidth - w));
                }
                else yield return new Segment(new string(' ', maxWidth));
                yield return Segment.LineBreak;
            }
        }
    }
	
	sealed class ClipBox : IRenderable
	{
		readonly IRenderable _inner;
		readonly int _minW, _maxH;

		// minWidth: largura em que o conteúdo é desenhado (sem quebrar)
		// maxHeight: 0 = sem limite de altura
		public ClipBox(IRenderable inner, int minWidth, int maxHeight = 0)
		{ _inner = inner; _minW = minWidth; _maxH = maxHeight; }

		public Measurement Measure(RenderOptions o, int maxWidth) => new Measurement(1, maxWidth);

		public IEnumerable<Segment> Render(RenderOptions o, int maxWidth)
		{
			int w = Math.Max(maxWidth, _minW);
			List<Segment> segs;
			try { segs = _inner.Render(o, w).ToList(); }
			catch { segs = new List<Segment>(); }

			int col = 0, row = 0;
			foreach (var s in segs)
			{
				if (s.IsLineBreak)
				{
					if (col < maxWidth) yield return new Segment(new string(' ', maxWidth - col));
					yield return Segment.LineBreak;
					col = 0; row++;
					if (_maxH > 0 && row >= _maxH) yield break;
					continue;
				}

				if (col >= maxWidth) continue;

				int cw = s.CellCount();
				if (col + cw <= maxWidth) { col += cw; yield return s; continue; }

				var sb = new StringBuilder();
				foreach (var ch in s.Text)
				{
					int c1 = new Segment(ch.ToString()).CellCount();
					if (col + c1 > maxWidth) break;
					sb.Append(ch); col += c1;
				}
				if (sb.Length > 0) yield return new Segment(sb.ToString(), s.Style);
			}
			if (col > 0 && col < maxWidth) yield return new Segment(new string(' ', maxWidth - col));
		}
	}

	sealed class ClipLines : IRenderable
	{
		readonly IRenderable _inner;
		readonly int _lines;
		public ClipLines(IRenderable inner, int lines) { _inner = inner; _lines = lines; }

		public Measurement Measure(RenderOptions o, int maxWidth) => _inner.Measure(o, maxWidth);

		public IEnumerable<Segment> Render(RenderOptions o, int maxWidth)
		{
			int n = 0;
			foreach (var s in _inner.Render(o, maxWidth))
			{
				if (s.IsLineBreak && ++n >= _lines) yield break;   // para antes da 3ª quebra
				yield return s;
			}
		}
	}

	sealed class PriorityRow : Renderable
	{
		public sealed class Col
		{
			public IRenderable Content;
			public int Want;       // largura de projeto (fixa)
			public int Priority;   // 0 = último a ser cortado
			public bool Flex;      // pega o que sobrar (só uma)
			public int FlexMin;    // largura em que o conteúdo é desenhado
			public Col(IRenderable c, int want, int prio, bool flex = false, int flexMin = 0)
			{ Content = c; Want = want; Priority = prio; Flex = flex; FlexMin = flexMin; }
		}

		readonly List<Col> _cols;
		public PriorityRow(params Col[] cols) { _cols = cols.ToList(); }

		protected override Measurement Measure(RenderOptions options, int maxWidth) =>
			new Measurement(1, maxWidth);

		protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
		{
			int n = _cols.Count;
			var alloc = new int[n];
			int left = Math.Max(maxWidth, 0);

			// 1) colunas fixas, por prioridade
			foreach (int i in Enumerable.Range(0, n).Where(i => !_cols[i].Flex).OrderBy(i => _cols[i].Priority))
			{
				alloc[i] = Math.Min(_cols[i].Want, left);
				left -= alloc[i];
			}
			// 2) a flexível fica com o resto (é a primeira a sumir)
			for (int i = 0; i < n; i++)
				if (_cols[i].Flex) { alloc[i] = left; left = 0; }

			// 3) renderiza cada bloco na largura de projeto e corta na largura alocada
			var blocks = new List<List<List<Segment>>>();
			int height = 0;
			for (int i = 0; i < n; i++)
			{
				var lines = new List<List<Segment>>();
				if (alloc[i] > 0)
				{
					var c = _cols[i];
					int renderW = c.Flex ? Math.Max(alloc[i], c.FlexMin) : c.Want;
					var split = Segment.SplitLines(c.Content.Render(options, renderW));
					while (split.Count > 0 && split[split.Count - 1].Count == 0)
						split.RemoveAt(split.Count - 1);
					foreach (var l in split) lines.Add(Fit(l, alloc[i]));
				}
				height = Math.Max(height, lines.Count);
				blocks.Add(lines);
			}

			// 4) monta linha a linha
			for (int r = 0; r < height; r++)
			{
				for (int i = 0; i < n; i++)
				{
					if (alloc[i] <= 0) continue;
					if (r < blocks[i].Count)
						foreach (var s in blocks[i][r]) yield return s;
					else
						yield return new Segment(new string(' ', alloc[i]));
				}
				yield return Segment.LineBreak;
			}
		}

		static List<Segment> Fit(IEnumerable<Segment> line, int w)
		{
			var res = new List<Segment>();
			int used = 0;
			foreach (var s in line)
			{
				int cw = s.CellCount();
				if (used + cw <= w) { res.Add(s); used += cw; continue; }

				var sb = new System.Text.StringBuilder();
				foreach (var rune in s.Text.EnumerateRunes())
				{
					int rw = new Segment(rune.ToString()).CellCount();
					if (used + rw > w) break;
					sb.Append(rune.ToString());
					used += rw;
				}
				if (sb.Length > 0) res.Add(new Segment(sb.ToString(), s.Style));
				break;
			}
			if (used < w) res.Add(new Segment(new string(' ', w - used)));
			return res;
		}
	}
}          // <- fecha namespace
