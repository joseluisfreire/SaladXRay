using Spectre.Console;
using Spectre.Console.Rendering;
using SaladXRayPanel.Models;
using SaladXRayPanel.Services;
using System;
using System.Text;
using System.Collections.Generic;
using System.Linq;

namespace SaladXRay.Rendering
{
    public static class GraphBuilder
    {
        private static readonly char[] SubBlocks = { '▁', '▁', '▂', '▃', '▄', '▅', '▆', '▇', '█' };
        private const string GridColor = "silver";
		public static int ColorMode; // 0=verde 1=rosa 2=alternado 3=P&B

		private static bool IsPink(int row) => ColorMode == 1 || (ColorMode == 2 && row % 2 == 0);
		
		// ---------------------------------------------------------------------
		// Ordem em cada linha: B&W (modo 3) : tema "IsPink" (modos 1 e 2) : verde (modo 0)
		// O nome IsPink é só o "slot" do tema alternativo; a cor real é a do meio.
		// ---------------------------------------------------------------------

		// BARRAS e "$" do painel de pulsos (string)
		// Atual: roxo | Original: "deeppink1" (rosa)
		// Par com TintColor: troque os dois juntos
		internal static string Tint(int row) =>
			ColorMode == 3 ? "white" : IsPink(row) ? "mediumpurple1" : "springgreen2";

		// NÚMEROS GRANDES (figlet) (Color)
		// Atual: roxo | Original: Color.DeepPink1 (rosa)
		// Par com Tint: troque os dois juntos
		internal static Color TintColor(int row) =>
			ColorMode == 3 ? Color.White : IsPink(row) ? Color.MediumPurple1 : Color.SpringGreen2;

		// RÉGUAS (horas/dias) e timestamps do painel de pulsos (string)
		// Atual: rosa claro | Original: "hotpink" (mesmo valor, não foi invertido)
		// Dica: para réguas roxas, use "mediumpurple1"
		internal static string RulerTint(int row) =>
			ColorMode == 3 ? "grey85" : IsPink(row) ? "cyan1" : "cyan";
		//                                           ^ atual: "mediumpurple1" | original: "hotpink"

		// BORDAS de todos os painéis (Color)
		// Atual: rosa | Original: Color.MediumPurple1 (roxo)
		internal static Color BorderTint(int row) =>
			ColorMode == 3 ? Color.Grey70 : IsPink(row) ? Color.DeepPink1 : Color.Gold1;        private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

        // =====================================================================
        // PÚBLICO — usado pelo Dashboard (WalletScreenIndex == 3)
        // =====================================================================

        // Larguras do layout
        public const int LEFT_COL_W   = 16;  // YOUR BALANCE / EST 24H / StatRow (SUM e AVG)
        public const int PULSE_COL_W  = 22;  // LAST IN / 1H EARNINGS SUM (dentro da linha 1H)
        public const int PULSE_SIDE_W = 25;  // MINING REWARDS (coluna da direita do W4)

        public static Panel BuildCompactGraph1hRow(XRayData data)
        {
            var leftCol = new Layout("Left")
                .SplitRows(
                    new Layout("Balance").Ratio(1),
                    new Layout("Est24h").Ratio(1)
                );

            leftCol["Balance"].Update(BuildMiniFigletPanel("YOUR BALANCE", data.CurrentBalance, showExtraDigits: true, justify: Justify.Right));
			{
                double shown = ShowPredicted
                    ? SaladXRayPanel.WorkloadTracker.PredictedNow()
                    : Convert.ToDouble(data.ProjectedDailyRate);

                IRenderable est = ShowPredicted
                    ? BuildMiniFigletPanel("[[P]]REDICTED", ToLike(data.ProjectedDailyRate, shown), showExtraDigits: false, justify: Justify.Center)
                    : BuildMiniFigletPanel("EST 24H", data.ProjectedDailyRate, showExtraDigits: false, justify: Justify.Center);

			leftCol["Est24h"].Update(Est24hFx.W4.Wrap(est, shown, ShowPredicted ? "P" : "E",
				ShowPredicted
					? SaladXRayPanel.WorkloadTracker.PredictedIconNow()
					: SaladXRayPanel.WorkloadTracker.RunningIconsNow()));
            }

            var pulseCol = new Layout("Pulse")
                .SplitRows(
                    new Layout("Latest").Ratio(1),
                    new Layout("Sum1h").Ratio(1)
                );

            pulseCol["Latest"].Update(BuildLatestPulsePanel(data));
            pulseCol["Sum1h"].Update(BuildLast1HPulseSumPanel(data));

            var root = new Layout("Row")
                .SplitColumns(
                    new Layout("LeftCol").Size(LEFT_COL_W),
                    new Layout("RightCol"),
                    new Layout("PulseCol").Size(PULSE_COL_W)
                );

            root["LeftCol"].Update(leftCol);
            root["RightCol"].Update(BuildCompactGraph1hPanel(data));
            root["PulseCol"].Update(pulseCol);

            return new Panel(root)
            {
                Border = BoxBorder.None,
                Height = 12,
                Padding = new Padding(0, 0, 0, 0),
                Expand = true
            };
        }

        public static Panel BuildCompactGraph1hPanel(XRayData data)
        {
            var pulseData = BuildRawPulseGraphData(data);
            int totalWidth = Math.Max(40, AnsiConsole.Profile.Width);
            DateTime? oldestTs = pulseData.Count > 0 ? pulseData[0].Bucket : (DateTime?)null;

            return BuildRangePanel("TRAILING 1H EARNINGS CHART", pulseData, height: 4, maxAvailableWidth: totalWidth, slotWidth: 3, showXAxisRuler: true, oldestTs: oldestTs);
        }

/////////// inicio do método L novo layout

// ---------- estado do flap ----------
const int FLAP_TURNS = 2;   					  // voltas completas extras (0 = como antes)
const int FLAP_STEP_MS = 70;                      // tempo de cada "virada" de dígito
static char[] _balCur = new char[0];              // último valor recebido, por posição
static char[] _balFrom = new char[0];             // de onde o dígito começou a girar
static DateTime[] _balAt = new DateTime[0];       // quando começou (MinValue = parado)
public static bool BalanceFlapping { get; private set; }

// devolve o texto a mostrar agora e marca quais posições estão girando
static string FlapText(string s, out bool[] rolling)
{
    rolling = new bool[s.Length];
    var now = DateTime.UtcNow;

    // 1ª vez, ou o número ganhou/perdeu casa (9.99 -> 10.00): só reinicia, sem animar
    if (_balCur.Length != s.Length)
    {
        _balCur = s.ToCharArray();
        _balFrom = s.ToCharArray();
        _balAt = new DateTime[s.Length];
        BalanceFlapping = false;
        return s;
    }

    var shown = s.ToCharArray();
    bool any = false;

    for (int i = 0; i < s.Length; i++)
    {
        if (s[i] != _balCur[i])
        {
            if (char.IsDigit(s[i]) && char.IsDigit(_balCur[i])) { _balFrom[i] = _balCur[i]; _balAt[i] = now; }
            else _balAt[i] = DateTime.MinValue;
            _balCur[i] = s[i];
        }

        if (_balAt[i] == DateTime.MinValue || !char.IsDigit(s[i])) continue;

        int steps = (s[i] - _balFrom[i] + 10) % 10 + 10 * FLAP_TURNS + 4 * i;                          // quantas viradas até o novo
        int step = (int)((now - _balAt[i]).TotalMilliseconds / FLAP_STEP_MS);
        if (step >= steps) continue;                                         // terminou

        shown[i] = (char)('0' + (_balFrom[i] - '0' + 1 + step) % 10);
        rolling[i] = true;
        any = true;
    }

    BalanceFlapping = any;
    return new string(shown);
}

// ---------- caixa ----------
sealed class BalanceBox : IRenderable
{
    readonly FigletFont _bigFont, _miniFont;
    readonly string _text;    // "0.400012" já com os dígitos em giro
    readonly string _final;   // "0.400012" valor real (define a largura de cada glifo)
    readonly bool[] _roll;
    readonly Color _tint;
    readonly string _title;
    readonly Style _border;
    readonly Style _titleStyle = new Style(Color.PaleTurquoise1);

    public BalanceBox(FigletFont bigFont, FigletFont miniFont, string text, string final,
                      bool[] roll, Color tint, string title, Color border)
    {
        _bigFont = bigFont; _miniFont = miniFont; _text = text; _final = final;
        _roll = roll; _tint = tint; _title = title; _border = new Style(border);
    }

    public Measurement Measure(RenderOptions o, int maxWidth) => new Measurement(1, maxWidth);

    static bool Ink((string ch, Style st) c) => !string.IsNullOrWhiteSpace(c.ch);

    static void PadW(List<List<(string ch, Style st)>> g, int w)
    {
        foreach (var r in g) while (r.Count < w) r.Add((" ", Style.Plain));
    }

    // 1 caractere em figlet, sem cortar nada (todas as linhas com a mesma largura)
    static List<List<(string ch, Style st)>> Glyph(FigletFont f, char c, Color col, RenderOptions opt)
    {
        var g = new List<List<(string ch, Style st)>>();
        var fig = new FigletText(f, c.ToString()).Color(col).LeftJustified();
        foreach (var line in Segment.SplitLines(((IRenderable)fig).Render(opt, 400)))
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
        PadW(g, g.Count == 0 ? 0 : g.Max(r => r.Count));
        return g;
    }

    // corta linhas e colunas sem tinta
    static List<List<(string ch, Style st)>> Crop(List<List<(string ch, Style st)>> g)
    {
        var res = new List<List<(string ch, Style st)>>();
        int top0 = g.FindIndex(r => r.Any(Ink));
        int bot0 = g.FindLastIndex(r => r.Any(Ink));
        if (top0 < 0) return res;

        var inked = g.Where(r => r.Any(Ink)).ToList();
        int l = inked.Min(r => r.FindIndex(Ink));
        int rt = inked.Max(r => r.FindLastIndex(Ink)) + 1;

        for (int i = top0; i <= bot0; i++)
        {
            var row = new List<(string ch, Style st)>();
            for (int c = l; c < rt; c++)
                row.Add(c < g[i].Count ? g[i][c] : (" ", Style.Plain));
            res.Add(row);
        }
        return res;
    }

    // monta um trecho caractere por caractere; o que está girando sai branco
    // firstIdx = índice, dentro de _text, do 1º caractere de txt (-1 quando txt começa com "$")
    List<List<(string ch, Style st)>> Compose(FigletFont f, string txt, string fin, int firstIdx, RenderOptions opt)
    {
        var glyphs = new List<List<List<(string ch, Style st)>>>();
        for (int k = 0; k < txt.Length; k++)
        {
            int ti = firstIdx + k;
            bool rolling = ti >= 0 && ti < _roll.Length && _roll[ti];

            var gl = Glyph(f, txt[k], _tint, opt);
            if (rolling)
            {
                var target = Glyph(f, fin[k], _tint, opt);          // não balança quando o glifo é mais estreito
                PadW(gl, target.Count == 0 ? 0 : target[0].Count);
            }
            glyphs.Add(gl);
        }

        int h = glyphs.Count == 0 ? 0 : glyphs.Max(x => x.Count);
        var rows = new List<List<(string ch, Style st)>>();
        for (int r = 0; r < h; r++)
        {
            var row = new List<(string ch, Style st)>();
            foreach (var gl in glyphs)
            {
                if (r < gl.Count) row.AddRange(gl[r]);
                else for (int k = 0; k < (gl.Count == 0 ? 0 : gl[0].Count); k++) row.Add((" ", Style.Plain));
            }
            rows.Add(row);
        }
        return Crop(rows);
    }

    public IEnumerable<Segment> Render(RenderOptions o, int maxWidth)
    {
        int n = _text.Length;
        if (n < 6) yield break;

        // grande + miniwi + 2 dígitos empilhados
        const int CAP_BOTTOM = 1;
        var big = Compose(_bigFont, "$" + _text.Substring(0, n - 4), "$" + _final.Substring(0, n - 4), -1, o);
        big = big.Take(Math.Max(0, big.Count - CAP_BOTTOM)).ToList();
        if (big.Count == 0) yield break;

        var small = Compose(_miniFont, _text.Substring(n - 4, 2), _final.Substring(n - 4, 2), n - 4, o);

        string stack = _text.Substring(n - 2);
		var st0 = new Style(_tint);
		var st1 = new Style(_tint);

        int sw = small.Count > 0 ? small[0].Count : 0;
        int off = Math.Max(0, big.Count - small.Count);

        var rows = new List<List<(string ch, Style st)>>();
        for (int i = 0; i < big.Count; i++)
        {
            var row = new List<(string ch, Style st)>(big[i]);

            if (sw > 0)
            {
                row.Add((" ", Style.Plain));   // respiro entre os dois
                int si = i - off;
                if (si >= 0 && si < small.Count) row.AddRange(small[si]);
                else for (int k = 0; k < sw; k++) row.Add((" ", Style.Plain));
            }

            if (i == big.Count - 2) row.Add((stack[0].ToString(), st0));
            else if (i == big.Count - 1) row.Add((stack[1].ToString(), st1));
            else row.Add((" ", Style.Plain));

            rows.Add(row);
        }

        int bot = rows.Count - 1;
        int w = rows[0].Count;

        // caixa: tinta + 1 de respiro SÓ à esquerda + 2 bordas
        int box = Math.Min(w + 1 + 2, maxWidth);
        int innerW = box - 2;
        int shown = Math.Min(w, innerW - 1);
        int pad = Math.Max(0, (maxWidth - box) / 2);
        int rest = Math.Max(0, maxWidth - pad - box);

        Segment Sp(int k) => new Segment(new string(' ', k));

        string ttl = " " + _title + " ";
        if (ttl.Length > innerW) ttl = "";
        int ld = (innerW - ttl.Length) / 2;
        int rd = innerW - ttl.Length - ld;

        if (pad > 0) yield return Sp(pad);
        yield return new Segment("┌" + new string('─', ld), _border);
        if (ttl.Length > 0) yield return new Segment(ttl, _titleStyle);
        yield return new Segment(new string('─', rd) + "┐", _border);
        if (rest > 0) yield return Sp(rest);
        yield return Segment.LineBreak;

        // linha em branco no topo do conteúdo
        if (pad > 0) yield return Sp(pad);
        yield return new Segment("│", _border);
        yield return Sp(innerW);
        yield return new Segment("│", _border);
        if (rest > 0) yield return Sp(rest);
        yield return Segment.LineBreak;

        // corpo
        for (int i = 0; i <= bot; i++)
        {
            if (pad > 0) yield return Sp(pad);
            yield return new Segment("│", _border);
            yield return Sp(1);
            for (int c = 0; c < shown; c++)
            {
                var cell = c < rows[i].Count ? rows[i][c] : (" ", Style.Plain);
                yield return new Segment(cell.Item1, cell.Item2);
            }
            int fill = innerW - 1 - shown;
            if (fill > 0) yield return Sp(fill);
            yield return new Segment("│", _border);
            if (rest > 0) yield return Sp(rest);
            yield return Segment.LineBreak;
        }

        // base
        if (pad > 0) yield return Sp(pad);
        yield return new Segment("└" + new string('─', innerW) + "┘", _border);
        if (rest > 0) yield return Sp(rest);
        yield return Segment.LineBreak;
    }
}

// fonte do balance (.flf embutido); se faltar, cai no padrão do Spectre
static FigletFont MaxiFont => SaladXRayPanel.Program.GetFont("maxiwi") ?? FigletFont.Default;

// ---------- painel balance 3 fonts flap only change digits----------
static IRenderable BuildLChartPanel(XRayData data)
{
    string s = Convert.ToDouble(data.CurrentBalance).ToString("F6", Inv);   // ex.: 0.400012
    string shown = FlapText(s, out var roll);
    var miniFont = SaladXRayPanel.Program.GetFont("miniwi") ?? FigletFont.Default;

    return new BalanceBox(MaxiFont, miniFont, shown, s, roll, TintColor(0), "YOUR BALANCE", BorderTint(0));
}


public const int L_VM_W = 25;   // largura fixa da coluna esquerda = largura real do BuildVmSidePanel
public const int L_BOARD_W = 60;   // 70 do card GPU + 2 bordas
public const int L_CHART_H = 8;    // balance (painel de 7 + 1 de respiro, como no encaixe aprovado)
//public const int L_BOARD_H = 44;   // placa: cabe a borda de baixo agora
public const int L_SIDE_H  = 5;    // laterais (painel de 4 + 1 de respiro)

// prioridades da tela L (0 = corta por último). Mude os números para mudar a ordem.
const int L_PRI_STACK = 0;   // VM + RUNNING
const int L_PRI_EST   = 1;   // ESTIMATE NEXT HOUR / EST 24H
const int L_PRI_PULSE = 2;   // LAST IN / 1H EARNINGS SUM
const int L_PRI_BOARD = 3;   // balance + placa-mãe: é o primeiro a encolher

public static IRenderable BuildLHeader(XRayData data, IRenderable board,
                                       IRenderable leftSide = null, IRenderable rightSide = null)
{
    var mode = SaladXRayPanel.EventLog.Mode;
    bool deck = mode == SaladXRayPanel.EventLog.ViewMode.Deck;

    // coluna dos estimates
	var est = new List<IRenderable>
	{
		new SaladXRayPanel.FixedBox(
			() => BuildMiniFigletPanel(
				"EST NEXT H",
				data.EstNextHour,
				showExtraDigits: true,
				justify: Justify.Right),
			L_SIDE_H),

		new SaladXRayPanel.FixedBox(() =>
		{
			bool pred = ShowPredicted;

			double v = pred
				? SaladXRayPanel.WorkloadTracker.PredictedNow()
				: Convert.ToDouble(data.ProjectedDailyRate);

			IRenderable p = pred
				? BuildMiniFigletPanel(
					"[[P]]REDICTED",
					ToLike(data.ProjectedDailyRate, v),
					showExtraDigits: false,
					justify: Justify.Center)
				: BuildMiniFigletPanel(
					"EST 24H",
					data.ProjectedDailyRate,
					showExtraDigits: false,
					justify: Justify.Center);

			return Est24hFx.L.Wrap(
				p,
				v,
				pred ? "P" : "E",
				pred
					? SaladXRayPanel.WorkloadTracker.PredictedIconNow()
					: SaladXRayPanel.WorkloadTracker.RunningIconsNow());
		}, L_SIDE_H)
	};
    if (leftSide != null) est.Add(leftSide);
    // Compact/Expanded: cabeçalho do syslog. Deck: a moldura tem o seu, então 1 linha vazia mantém a altura
    est.Add(deck
        ? new SaladXRayPanel.FixedBox(() => new Text(""), 1)
        : SaladXRayPanel.EventLog.BuildRiseLeft(LEFT_COL_W));

    // coluna da direita
    var pulse = new List<IRenderable>
    {
        new SaladXRayPanel.FixedBox(() => BuildLatestPulsePanel(data), L_SIDE_H),
        new SaladXRayPanel.FixedBox(() => BuildLast1HPulseSumPanel(data), L_SIDE_H)
    };
    if (rightSide != null) pulse.Add(rightSide);
    pulse.Add(deck
        ? new SaladXRayPanel.FixedBox(() => new Text(""), 1)
        : SaladXRayPanel.EventLog.BuildRiseRight(PULSE_COL_W));

    // coluna do meio: balance + MONEY (17 col, colado na direita) + placa
    var mid = new Rows(
        new SaladXRayPanel.FixedBox(() => BuildLChartWithMoney(data), L_CHART_H),
        board);

    int centerW = LEFT_COL_W + L_BOARD_W + PULSE_COL_W;

    var figletsAndBoard = new SaladXRayPanel.PriorityRow(
        new SaladXRayPanel.PriorityRow.Col(new Rows(est),   LEFT_COL_W,  L_PRI_EST),
        new SaladXRayPanel.PriorityRow.Col(mid,             L_BOARD_W,   L_PRI_BOARD),
        new SaladXRayPanel.PriorityRow.Col(new Rows(pulse), PULSE_COL_W, L_PRI_PULSE));

    // embaixo: 1) compacto  2) expandido (igual a hoje)  3) cyberdeck
    int tvLines = SaladXRayPanel.EventLog.TV_LINES;

    IRenderable syslog;
    if (deck)
        syslog = SaladXRayPanel.EventLog.BuildPanelDeck(LEFT_COL_W, L_BOARD_W, PULSE_COL_W, tvLines);
    else if (mode == SaladXRayPanel.EventLog.ViewMode.Expanded)
        syslog = SaladXRayPanel.EventLog.BuildPanelStepped(LEFT_COL_W, L_BOARD_W, PULSE_COL_W, tvLines);
    else
        syslog = SaladXRayPanel.EventLog.BuildPanelStepped(LEFT_COL_W, L_BOARD_W, PULSE_COL_W, 0);

    var center = new Rows(figletsAndBoard, syslog);

    return new SaladXRayPanel.PriorityRow(
        new SaladXRayPanel.PriorityRow.Col(BuildLeftStack(), LeftStackW, L_PRI_STACK),
        new SaladXRayPanel.PriorityRow.Col(center,           centerW,    L_PRI_EST));
}

public static bool ShowPredicted = true;                 // padrão: predicted
public static void TogglePred() => ShowPredicted = !ShowPredicted;

// converte o double para o mesmo tipo de ProjectedDailyRate (double, decimal ou nullable)
static T ToLike<T>(T like, double v)
{
    var t = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
    return (T)Convert.ChangeType(v, t, System.Globalization.CultureInfo.InvariantCulture);
}
	//painel completo centrado
    /*return new Align(new Panel(root)
    {
        Border = BoxBorder.None,
        // +2: o Spectre desconta 2 linhas do Height do Panel mesmo sem borda
        Height = Math.Max(L_CHART_H + L_BOARD_H, 2 * L_SIDE_H) + 2,
        Width = LEFT_COL_W + L_BOARD_W + PULSE_COL_W,
        Padding = new Padding(0, 0, 0, 0),
        Expand = false
    }, HorizontalAlignment.Center);

    //cola no canto esquero o painel do novo layout
	/*return new Panel(root)
    {
        Border = BoxBorder.None,
        Height = Math.Max(L_CHART_H + L_BOARD_H, 2 * L_SIDE_H) + 2,
        Width = LEFT_COL_W + L_BOARD_W + PULSE_COL_W,
        Padding = new Padding(0, 0, 0, 0),
        Expand = false
    };*/


// Pilha da esquerda: VM no topo; os demais entram embaixo, 1 linha por painel.
public static volatile bool ShowLast5;            // F5 alterna
public const int L_LAST5_W = 49;                  // largura do LAST 5 (ajuste se for outra)
public static int LeftStackW => ShowLast5 ? L_LAST5_W : L_VM_W;

static IRenderable BuildLeftStack()
{
    if (ShowLast5)
        return SaladXRayPanel.WorkloadTracker.BuildLast5Panel();

    return new Rows(
        SaladXRayPanel.WorkloadTracker.BuildPanel(),
        SaladXRayPanel.Program.BuildVmSidePanel());
}
// Grade: [pilha esquerda | resto da tela]. Colunas com largura automática, topo alinhado.
static IRenderable WithLeftStack(IRenderable main)
{
    var grid = new Grid();
    grid.AddColumn(new GridColumn().NoWrap().Padding(0, 0, 1, 0));   // pilha
    grid.AddColumn(new GridColumn().NoWrap().Padding(0, 0, 0, 0));   // tela L atual
    grid.AddRow(BuildLeftStack(), main);
    return grid;
}

//fim novo layout L

		// 0 = sem painel lateral, 1 = pulse (como era), 2 = painel em branco (futura VM)
		public static int W4SideMode = 1;

		static IRenderable BuildVmPlaceholder() => new Panel(new Text(""))
		{
			Header = new PanelHeader("[paleturquoise1] VM [/]", Justify.Center),
			Border = BoxBorder.Square,
			BorderStyle = new Style(BorderTint(0)),
			Padding = new Padding(0, 0, 0, 0),
			Expand = true
		};

// largura da coluna do LAST 5: mantenha igual a WorkloadTracker.LAST5_W
		const int LAST5_COL_W = 47;

public static IRenderable BuildW4Screen(XRayData d, IRenderable pulsePanel, IRenderable gpuRow, IRenderable vmPanel = null, IRenderable last5 = null)
{
	var left = new Rows(BuildCompactGraph1hRow(d), BuildPowerPanel(d), gpuRow);

	var body = new Grid().Expand();

	// modo 0: nenhum painel lateral, coluna principal na largura toda
	if (W4SideMode == 0)
	{
		body.AddColumn(new GridColumn().Padding(0, 0, 0, 0));
		body.AddRow(left);
		return body;
	}

	// modo 3: só o LAST 5 (sem pulse, sem VM, sem Workloads)
	if (W4SideMode == 3 && last5 != null)
	{
		body.AddColumn(new GridColumn().Padding(0, 0, 0, 0));
		body.AddColumn(new GridColumn().NoWrap().Width(LAST5_COL_W).Padding(0, 0, 0, 0));
		body.AddRow(left, last5);
		return body;
	}

	// modo 1: pulse (padrão) | modo 2: VM + Workloads
	IRenderable side = W4SideMode == 2 ? (vmPanel ?? BuildVmPlaceholder()) : pulsePanel;

	body.AddColumn(new GridColumn().Padding(0, 0, 0, 0));
	body.AddColumn(new GridColumn().NoWrap().Width(PULSE_SIDE_W).Padding(0, 0, 0, 0));
	body.AddRow(left, side);
	return body;
}


		public static IRenderable BuildGraphScreen(XRayData d, IRenderable pulsePanel)
		{
			double sum24h = GroupByHour(d, 24).Sum(b => b.Value);
			double sum7d  = GroupByDay(d, 7).Sum(b => b.Value);
			double sum30d = GroupByDay(d, 30).Sum(b => b.Value);

			var left = new Rows(
				BuildCompactGraph1hRow(d),
				StatRow("24H", "/H", sum24h, 24, BuildGraph24hPanel(d), 1),
				StatRow("7D",  "/D", sum7d,   7, BuildGraph7dPanel(d),  2),
				StatRow("30D", "/D", sum30d, 30, BuildGraph30dPanel(d), 3));

			var body = new Grid().Expand();
			body.AddColumn(new GridColumn().Padding(0, 0, 0, 0));
			body.AddColumn(new GridColumn().NoWrap().Width(PULSE_SIDE_W).Padding(0, 0, 0, 0));
			body.AddRow(left, pulsePanel);

			return body;
		}

        // SUM e AVG vêm da API (janela móvel). AVG = SUM / nº de períodos.  (cálculo intacto)
        private static IRenderable StatRow(string tag, string unit,
            double sum, int periods, Panel graph, int row)
        {
            double avg = periods > 0 ? sum / periods : 0.0;

            var leftCol = new Layout("Left")
                .SplitRows(
                    new Layout("Sum").Ratio(1),
                    new Layout("Avg").Ratio(1)
                );

            leftCol["Sum"].Update(BuildMiniFigletPanel($"{tag} SUM", sum, justify: Justify.Center, row: row));
            leftCol["Avg"].Update(BuildMiniFigletPanel($"{tag} AVG {unit}", avg, justify: Justify.Center, row: row));

            var root = new Layout("Row")
                .SplitColumns(
                    new Layout("LeftCol").Size(LEFT_COL_W),
                    new Layout("RightCol")
                );

            root["LeftCol"].Update(leftCol);
            root["RightCol"].Update(graph);

            return new Panel(root)
            {
                Border = BoxBorder.None,
                Height = 12,
                Padding = new Padding(0, 0, 0, 0),
                Expand = true
            };
        }

        public static Panel BuildGraph24hPanel(XRayData d) =>
            LongPanel("24H", GroupByHour(d, 24), 2, "HH", "HH", 2, 1);

        public static Panel BuildGraph7dPanel(XRayData d) =>
            LongPanel("7D", GroupByDay(d, 7), 4, "ddd", "dd/MM", 3, 2);

        public static Panel BuildGraph30dPanel(XRayData d) =>
            LongPanel("30D", GroupByDay(d, 30), 2, "dd", "dd/MM", 3, 3);

        private static Panel LongPanel(string title, List<(DateTime Bucket, double Value)> data,
            int slot, string topFmt, string botFmt, int botStep, int row) =>
            BuildRangePanel(title, data, 4, 0, slotWidth: slot, showXAxisRuler: true,
                oldestTs: null, topFmt: topFmt, botFmt: botFmt, botStep: botStep, row: row);

        public static Panel BuildLatestPulsePanel(XRayData data)
        {
            var sourceBuffer = data?.Last5MinPulseBuffer ?? new List<(DateTime Timestamp, double Value)>();
            (DateTime Timestamp, double Value) lastPulse = default;
            bool hasPulse = false;

            lock (sourceBuffer)
            {
                if (sourceBuffer.Count > 0)
                {
                    lastPulse = sourceBuffer.OrderByDescending(p => p.Timestamp).First();
                    hasPulse = true;
                }
            }

            double pulseVal = hasPulse ? lastPulse.Value : 0.0;
            int totalSeconds = data.PulseElapsedSeconds;
            bool isOverdue = totalSeconds > 300;
            double progress = Math.Clamp(totalSeconds / 300.0, 0.0, 1.0);

            const int totalBlocks = 8;
            int activeBlocks = isOverdue
                ? totalBlocks
                : (int)Math.Clamp(Math.Round(progress * totalBlocks), 0, totalBlocks);
            if (!isOverdue && progress < 1.0 && activeBlocks == totalBlocks) activeBlocks = totalBlocks - 1;

            string stageColor = isOverdue ? "deeppink1"
                : (progress >= 0.90 ? "deeppink1"
                : (progress >= 0.60 ? "gold1"
                : "springgreen1"));

            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < totalBlocks; i++)
            {
                if (i < activeBlocks)
                {
                    string blockColor = (i % 2 == 0) ? stageColor : "gray0";
                    sb.Append($"[{blockColor}]▰[/]");
                }
                else
                {
                    sb.Append("[gray23]▱[/]");
                }
            }
            string spinnerMarkup = sb.ToString();

            var panel = BuildMiniFigletPanel("LATEST RETURN", pulseVal, showExtraDigits: false, fullDigits: true,
                justify: Justify.Center, decimals: 6, flap: true,
                flapStamp: hasPulse ? lastPulse.Timestamp.Ticks : 0);
            panel.BorderStyle(new Style(BorderTint(0), decoration: Decoration.Bold));
            panel.Header = new PanelHeader($"[paleturquoise1] LAST IN [/]{spinnerMarkup}", Justify.Left);

            return panel;
        }

        public static Panel BuildLast1HPulseSumPanel(XRayData data)
        {
            var sourceBuffer = data?.Last5MinPulseBuffer ?? new List<(DateTime Timestamp, double Value)>();
            List<(DateTime Timestamp, double Value)> buffer;

            lock (sourceBuffer)
            {
                buffer = sourceBuffer.OrderByDescending(p => p.Timestamp).ToList();
            }

            var windowEnd = DateTime.Now;
            var windowStart = windowEnd.AddHours(-1);
            if (windowStart < data.AppStartTime) windowStart = data.AppStartTime;

            var inWindow = buffer.Where(p => p.Timestamp >= windowStart).ToList(); // já em ordem decrescente
            double sum = inWindow.Sum(p => p.Value);

            long stamp = inWindow.Count > 0
                ? HashCode.Combine(inWindow.Count, inWindow[0].Timestamp.Ticks, inWindow[^1].Timestamp.Ticks)
                : 0;

            var panel = BuildMiniFigletPanel("PULSE SUM 1H", sum, showExtraDigits: false, fullDigits: true,
                justify: Justify.Center, decimals: 6, flap: true, flapStamp: stamp);
            panel.Header = new PanelHeader("[paleturquoise1] 1H EARNINGS SUM [/]", Justify.Center);
            return panel;
        }

// ===== power panel =====

private sealed record PowerBar(DateTime Bucket, double Gpu, double Cpu, double Other)
{
    public double Total => Gpu + Cpu + Other;
}

private static string F0(double v) => v.ToString("F0", Inv);

private static DateTime Floor5(DateTime t) =>
    new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute - t.Minute % 5, 0);

private static (string Gpu, string Cpu, string Other) PowerColors() =>
ColorMode == 3 ? ("white", "grey70", "grey35") : ("#FB923C", "deepskyblue1", "#6B7280");

static double _lastProfit;

public static Panel BuildPowerPanel(XRayData data)
{
    var src = data?.PowerBuffer ?? new List<(DateTime Timestamp, double Cpu, double Gpu)>();
    List<(DateTime Timestamp, double Cpu, double Gpu)> raw;
    lock (src) { raw = src.ToList(); }

    var now = DateTime.Now;
    double eta = Math.Clamp(data.PsuEfficiency, 0.5, 1.0);
    double other = data.PowerFixedWatts / eta;

    // Same window as "1H EARNINGS SUM": last hour, but never before the app started
    var windowStart = now.AddHours(-1);
    if (windowStart < data.AppStartTime) windowStart = data.AppStartTime;
    double hours = Math.Max((now - windowStart).TotalHours, 0.0);

    // 12 buckets of 5 min (current one is partial), limited to the window
    var first = Floor5(now).AddMinutes(-55);
    var from = first > windowStart ? first : windowStart;

    var bars = raw
        .Where(p => p.Timestamp >= from)
        .GroupBy(p => Floor5(p.Timestamp))
        .OrderBy(g => g.Key)
        .Select(g => new PowerBar(g.Key, g.Average(p => p.Gpu) / eta, g.Average(p => p.Cpu) / eta, other))
        .ToList();
    if (bars.Count == 0) bars.Add(new PowerBar(Floor5(now), 0, 0, 0));

    // Stats over the same window
    var win = raw.Where(p => p.Timestamp >= windowStart).ToList();
    double avgG = win.Count > 0 ? win.Average(p => p.Gpu) / eta : 0;
    double avgC = win.Count > 0 ? win.Average(p => p.Cpu) / eta : 0;
    double avgW = win.Count > 0 ? avgG + avgC + other : 0;
    double cost = avgW / 1000.0 * hours * data.KwhPriceUsd;

    double earned;
    var pulses = data.Last5MinPulseBuffer;
    lock (pulses) { earned = pulses.Where(p => p.Timestamp >= windowStart).Sum(p => p.Value); }

    double profit = earned - cost;
    string pc = profit >= 0 ? "springgreen2" : "deeppink1";
	if (HelpOpen)
		return BuildPowerHelp(data, eta, other, avgG, avgC, avgW, hours, cost, earned, profit);
	if (EtaMenuOpen)
		return BuildEtaMenu(data);

	var (cg, cc, co) = PowerColors();
	
	_lastProfit = (double)profit;

	// tabela: 9 linhas = borda sup + 4 itens + 3 divisórias + borda inf
	// alinha com as linhas "┌ ... ┘" do gráfico (a 1ª linha em branco é a régua de minutos)
	const int LW = 16;
	string GL(string s) => $"[{GridColor}]{s}[/]";
	string HL = new string('─', LW);

	string Item(string color, string label, double w) =>
		$" [{color}]■[/] [grey70]{label.PadRight(6)}[/][white]{(F0(w) + " W").PadLeft(6)}[/] " + GL("│");

	string Tot(double w) =>
		$" [grey70]{"TOTAL".PadRight(8)}[/][bold white]{(F0(w) + " W").PadLeft(6)}[/] " + GL("│");

	var legendLines = new List<string>
	{
		"  " + $"[{RulerTint(0)}]Watts Average[/]  ",   // linha da régua de minutos
		GL(HL + "╮"),
		Item(co, "OTHER", other),
		GL(HL + "┤"),
		Item(cc, "CPU", avgC),
		GL(HL + "┤"),
		Item(cg, "GPU", avgG),
		GL(HL + "┤"),
		Tot(avgW),
		GL(HL + "╯")
	};

	var graph = new PowerBlock(bars, 7, cg, cc, co, RulerTint(0), legendLines);

    var colG = ColorMode == 3 ? Color.White : Color.SpringGreen2;
    var colC = ColorMode == 3 ? Color.Grey70 : Color.DeepSkyBlue1;
    var colP = ColorMode == 3 ? Color.White : profit >= 0 ? Color.SpringGreen2 : Color.DeepPink1;

    // 5 + 5 + 5 = 15 linhas = painel central (gráfico 11 + padding 2 + bordas 2)
	var left = new Rows(
		FigBox(EtaLabel(eta) + " [[η]]", F0(eta * 100) + "%", TintColor(0)),
		FigBox("CALIBRATION", "OFF", new Color(0x3F, 0x46, 0x52)),      // etapa 2 troca este valor
		OtherBox(data, other));

    var colCoral = ColorMode == 3 ? Color.White : new Color(0xFB, 0x92, 0x3C);
    var right = new Rows(
        FigBox("PROFIT", "$" + profit.ToString("F4", Inv), colP),
        KwhBox(data),
        FigBox("COST", "$" + cost.ToString("F4", Inv), colCoral));

    var center = new Panel(graph)
    {
		Header = new PanelHeader("[paleturquoise1]POWER DRAW 1H (est.) [[I]][/]", Justify.Center),
        Border = BoxBorder.Square,
        BorderStyle = new Style(BorderTint(0)),
        Padding = new Padding(0, 1, 1, 1)
    };

var pepe = SaladXRayPanel.Pepe.Build(SaladXRayPanel.Pepe.Resolve(
        SaladXRayPanel.Program.GpuWorkloadActive || SaladXRayPanel.Program.CpuWorkloadActive,
        _lastProfit));

    // o CPU TEMP começa em LEFT_COL_W + 58 (card GPU) + LEFT_COL_W
    const int CENTER_W = 58 + LEFT_COL_W;   // vaga fixa do gráfico: o Pepe não anda
    bool love = SaladXRayPanel.MenuBar.PepeOn && _lastProfit > 0 &&
        (SaladXRayPanel.Program.GpuWorkloadActive || SaladXRayPanel.Program.CpuWorkloadActive);
    int PEPE_W = love ? 36 : 41;            // 5 colunas a menos para aproximar o coração

    var grid = new SaladXRayPanel.PriorityRow(
        new SaladXRayPanel.PriorityRow.Col(left,   LEFT_COL_W,  0),
        new SaladXRayPanel.PriorityRow.Col(center, CENTER_W,    0),
                new SaladXRayPanel.PriorityRow.Col(SaladXRayPanel.MenuBar.PepeOn ? pepe : new Text(""), PEPE_W, 2),
        new SaladXRayPanel.PriorityRow.Col(love ? SaladXRayPanel.PepeLove.Build() : new Text(""), SaladXRayPanel.PepeLove.WIDTH, 3),
        new SaladXRayPanel.PriorityRow.Col(new Text(""), 0,    99, flex: true),
        new SaladXRayPanel.PriorityRow.Col(right,  PULSE_COL_W, 1));

    return new Panel(grid)
    {
        Border = BoxBorder.None,
        Padding = new Padding(0, 0, 0, 0),
        Expand = true
    };
}

const int MONEY_W = 17;   // largura do painel MONEY (miolo = 15)

// cabe em "w" colunas: tenta 4 casas, depois 3, 2, 1, 0
static string FitMoney(double v, int w)
{
    for (int d = 4; d >= 0; d--)
    {
        string s = v.ToString("F" + d, Inv);
        if (s.Length <= w) return s;
    }
    return v.ToString("F0", Inv);
}

// painel 17 x 8: miolo 15 x 6 = folga + 4 valores + folga
// 2 painéis empilhados, 17 col: cima = 5 linhas (kW/h, COST, WATTS AVG), baixo = 3 linhas (PROFIT). Total 8 = L_CHART_H
static IRenderable BuildMoneyMini(double kwh, double cost, double profit, double avgW, string profitColor)
{
    const int INNER = MONEY_W - 2;

    // rótulo à esquerda, valor colado à direita
    string Row(string label, string value, string color)
    {
        string v = value.PadLeft(INNER - label.Length);
        return $"[paleturquoise1]{Markup.Escape(label)}[/][{color}]{Markup.Escape(v)}[/]";
    }

    // "$" colado no número: $0.1234 ou -$0.1234
    string Money(string label, double v, string color)
    {
        string sign = v < 0 ? "-" : "";
        int w = INNER - label.Length - 1 - 1 - sign.Length;   // 1 de folga + o "$"
        return Row(label, sign + "$" + FitMoney(Math.Abs(v), w), color);
    }

    var top = new Panel(new Markup(string.Join("\n", new[]
    {
        Money("kW/h", kwh,  "#FB923C"),
        Money("COST", cost, "#FB923C"),
        Row("AVG PWR", $"{F0(avgW)}W", "#FACC15")
    })))
    {
        Header = new PanelHeader("[paleturquoise1]POWER · 1H[/]", Justify.Center),
        Border = BoxBorder.Square,
        BorderStyle = new Style(new Color(0xF5, 0x9E, 0x0B)),
        Width = MONEY_W,
        Height = 5,
        Padding = new Padding(0, 0, 0, 0)
    };

    Color profitBorder = profit > 0 ? new Color(0x10, 0xB9, 0x81)
                       : profit < 0 ? new Color(0xFF, 0x14, 0x93)
                       : BorderTint(0);

    var bottom = new Panel(new Markup(Money("PROFIT", profit, profitColor)))
    {
        Border = BoxBorder.Square,
        BorderStyle = new Style(profitBorder),
        Width = MONEY_W,
        Height = 3,
        Padding = new Padding(0, 0, 0, 0)
    };

    return new Rows(top, bottom);
}

static IRenderable BuildMoneyMiniNow(XRayData data)
{
    var src = data?.PowerBuffer ?? new List<(DateTime Timestamp, double Cpu, double Gpu)>();
    List<(DateTime Timestamp, double Cpu, double Gpu)> raw;
    lock (src) { raw = src.ToList(); }

    var now = DateTime.Now;
    double eta = Math.Clamp(data.PsuEfficiency, 0.5, 1.0);
    double other = data.PowerFixedWatts / eta;

    var windowStart = now.AddHours(-1);
    if (windowStart < data.AppStartTime) windowStart = data.AppStartTime;
    double hours = Math.Max((now - windowStart).TotalHours, 0.0);

    var win = raw.Where(p => p.Timestamp >= windowStart).ToList();
    double avgW = win.Count > 0
        ? win.Average(p => p.Gpu) / eta + win.Average(p => p.Cpu) / eta + other
        : 0;
    double cost = avgW / 1000.0 * hours * data.KwhPriceUsd;

    double earned;
    var pulses = data.Last5MinPulseBuffer;
    lock (pulses) { earned = pulses.Where(p => p.Timestamp >= windowStart).Sum(p => p.Value); }

    double profit = earned - cost;
    return BuildMoneyMini(data.KwhPriceUsd, cost, profit, avgW,
                          profit >= 0 ? "springgreen2" : "deeppink1");
}

// balance (esquerda) + MONEY colado na direita, na mesma linha, dentro da coluna do meio
static IRenderable BuildLChartWithMoney(XRayData data)
{
    var g = new Grid();
    g.AddColumn(new GridColumn().NoWrap().Width(L_BOARD_W - MONEY_W).Padding(0, 0, 0, 0));
    g.AddColumn(new GridColumn().NoWrap().Width(MONEY_W).Padding(0, 0, 0, 0));
    g.AddRow(BuildLChartPanel(data), BuildMoneyMiniNow(data));
    return g;
}

// ===== Boxes laterais (mesmo estilo do BuildMiniFigletPanel) =====
static FigletFont BoxFont => SaladXRayPanel.Program.GetFont("miniwi") ?? FigletFont.Default;

static Panel FigBox(string title, string value, Color color, int height = 5) =>
    new Panel(new FigletText(BoxFont, value) { Justification = Justify.Center, Color = color })
    {
        Header = new PanelHeader($"[paleturquoise1]{title}[/]", Justify.Center),
        Border = BoxBorder.Square,
        BorderStyle = new Style(BorderTint(0)),
        Height = height,
        Padding = new Padding(0, 0, 0, 0),
        Expand = true
    };

// ===== Campo editável do kWh =====
public static bool KwhEditing;
static string _kwhBuf = "";

static Panel KwhBox(XRayData data)
{
    string value = KwhEditing
        ? "$" + _kwhBuf + "_"
        : "$" + data.KwhPriceUsd.ToString("0.0000", Inv);
    string title = KwhEditing ? "[orange1]kWh PRICE (ENTER)[/]" : "[paleturquoise1]kWh PRICE [[K]][/]";

    return new Panel(new FigletText(BoxFont, value)
            .Color(KwhEditing ? Color.Orange1 : ColorMode == 3 ? Color.White : new Color(0xFB, 0x92, 0x3C)).Centered())
    {
        Header = new PanelHeader(title, Justify.Center),
        Border = BoxBorder.Square,
        BorderStyle = new Style(KwhEditing ? Color.Orange1 : BorderTint(0)),
        Height = 5,
        Padding = new Padding(0, 0, 0, 0),
        Expand = true
    };
}

// ===== Legenda: nunca quebra linha, só corta =====

private sealed class ColorLegend : IRenderable
{
    private readonly List<List<(string Text, Style Style)>> _lines;
    private readonly int _w;

    public ColorLegend(List<List<(string, Style)>> lines)
    {
        _lines = lines.Select(l => l.Select(p => (p.Item1, p.Item2)).ToList()).ToList();
        _w = _lines.Max(l => l.Sum(p => p.Text.Length));
    }

    public Measurement Measure(RenderOptions options, int maxWidth)
    {
        int w = Math.Min(_w, maxWidth);
        return new Measurement(w, w);
    }

    public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
    {
        var segs = new List<Segment>();
        for (int i = 0; i < _lines.Count; i++)
        {
            if (i > 0) segs.Add(Segment.LineBreak);
            int left = maxWidth;
            foreach (var (text, style) in _lines[i])
            {
                if (left <= 0) break;
                var t = text.Length > left ? text.Substring(0, left) : text;
                segs.Add(new Segment(t, style));
                left -= t.Length;
            }
        }
        return segs;
    }
}

// ===== Campo editável OTHER (W do resto da rig, tecla O) =====
public static bool OtherEditing;
static string _otherBuf = "";

static Panel OtherBox(XRayData data, double otherWithEta)
{
    string value = OtherEditing ? _otherBuf + "_" : F0(otherWithEta) + " W";
	string mode = data.OtherAuto ? "AUTO" : "MAN";
	string title = OtherEditing ? "[orange1]OTHER (0=AUTO)[/]" : $"[paleturquoise1][[O]]THER {mode}[/]";

    return new Panel(new FigletText(BoxFont, value)
            .Color(OtherEditing ? Color.Orange1 : ColorMode == 3 ? TintColor(0) : new Color(0x6B, 0x72, 0x80)).Centered())
    {
        Header = new PanelHeader(title, Justify.Center),
        Border = BoxBorder.Square,
        BorderStyle = new Style(OtherEditing ? Color.Orange1 : BorderTint(0)),
        Height = 5,
        Padding = new Padding(0, 0, 0, 0),
        Expand = true
    };
}

public static bool HandleOtherKey(ConsoleKeyInfo key, XRayData data)
{
    if (!OtherEditing)
    {
        if (KwhEditing || key.Key != ConsoleKey.O) return false;
        OtherEditing = true;
        _otherBuf = "";
        return true;
    }

    if (key.Key == ConsoleKey.Enter)
    {
		if (double.TryParse(_otherBuf, System.Globalization.NumberStyles.Float, Inv, out var v) && v >= 0 && v <= 5000)
		{
			if (v == 0) data.OtherAuto = true;                                  // 0 volta ao AUTO
			else { data.PowerFixedWatts = v; data.OtherAuto = false; }          // valor digitado vence
		}
		OtherEditing = false;
    }
    else if (key.Key == ConsoleKey.Escape) OtherEditing = false;
    else if (key.Key == ConsoleKey.Backspace)
    {
        if (_otherBuf.Length > 0) _otherBuf = _otherBuf[..^1];
    }
    else
    {
        char c = key.KeyChar == ',' ? '.' : key.KeyChar;
        if ((char.IsDigit(c) || (c == '.' && !_otherBuf.Contains('.'))) && _otherBuf.Length < 6)
            _otherBuf += c;
    }
    return true;
}

// Retorna true se a tecla foi consumida pelo campo
public static bool HandleKwhKey(ConsoleKeyInfo key, XRayData data)
{
    if (!KwhEditing)
    {
        if (key.Key != ConsoleKey.K) return false;
        KwhEditing = true;
        _kwhBuf = "";
        return true;
    }

    if (key.Key == ConsoleKey.Enter)
    {
        if (double.TryParse(_kwhBuf, System.Globalization.NumberStyles.Float, Inv, out var v) && v > 0 && v < 10)
            data.KwhPriceUsd = v;
        KwhEditing = false;
    }
    else if (key.Key == ConsoleKey.Escape) KwhEditing = false;
    else if (key.Key == ConsoleKey.Backspace)
    {
        if (_kwhBuf.Length > 0) _kwhBuf = _kwhBuf[..^1];
    }
    else
    {
        char c = key.KeyChar == ',' ? '.' : key.KeyChar;
        if ((char.IsDigit(c) || (c == '.' && !_kwhBuf.Contains('.'))) && _kwhBuf.Length < 7)
            _kwhBuf += c;
    }
    return true;
}
// ===== ETA: menu de selos + valor manual =====
public static bool EtaMenuOpen;
static bool _etaTyping;
static string _etaBuf = "";
static int _etaSel;

static readonly (string Name, double Eta)[] EtaSeals =
{
    ("80 PLUS",   0.80),
    ("BRONZE",    0.85),
    ("SILVER",    0.88),
    ("GOLD",      0.90),
    ("PLATINUM",  0.92),
    ("TITANIUM",  0.94)
};

static int EtaIndex(double eta) =>
    Array.FindIndex(EtaSeals, s => Math.Abs(s.Eta - eta) < 0.0005);

static string EtaLabel(double eta)
{
    int i = EtaIndex(eta);
    return i >= 0 ? EtaSeals[i].Name : "ETA";
}

// Retorna true se a tecla foi consumida. Chame ANTES do K / O / F1 no Program.cs
public static bool HandleEtaKey(ConsoleKeyInfo key, XRayData data)
{
    int custom = EtaSeals.Length;   // índice da linha MANUAL

    if (!EtaMenuOpen)
    {
        if (KwhEditing || OtherEditing || HelpOpen || key.Key != ConsoleKey.N) return false;
        EtaMenuOpen = true;
        _etaTyping = false;
        _etaBuf = "";
        int i = EtaIndex(data.PsuEfficiency);
        _etaSel = i >= 0 ? i : custom;
        return true;
    }

    // ---- digitando o valor manual ----
    if (_etaTyping)
    {
        if (key.Key == ConsoleKey.Enter)
        {
            if (double.TryParse(_etaBuf, System.Globalization.NumberStyles.Float, Inv, out var v) && v >= 50 && v <= 100)
            {
                data.PsuEfficiency = v / 100.0;
                EtaMenuOpen = false;
                _etaTyping = false;
            }
            else _etaBuf = "";   // inválido: limpa e deixa digitar de novo
        }
        else if (key.Key == ConsoleKey.Escape) { _etaTyping = false; _etaBuf = ""; }
        else if (key.Key == ConsoleKey.Backspace)
        {
            if (_etaBuf.Length > 0) _etaBuf = _etaBuf[..^1];
        }
        else
        {
            char c = key.KeyChar == ',' ? '.' : key.KeyChar;
            if ((char.IsDigit(c) || (c == '.' && !_etaBuf.Contains('.'))) && _etaBuf.Length < 5)
                _etaBuf += c;
        }
        return true;
    }

    // ---- navegando no menu ----
    switch (key.Key)
    {
        case ConsoleKey.UpArrow:   _etaSel = (_etaSel + custom) % (custom + 1); break;
        case ConsoleKey.DownArrow: _etaSel = (_etaSel + 1) % (custom + 1); break;
        case ConsoleKey.Enter:
            if (_etaSel == custom) { _etaTyping = true; _etaBuf = ""; }
            else { data.PsuEfficiency = EtaSeals[_etaSel].Eta; EtaMenuOpen = false; }
            break;
        case ConsoleKey.Escape:
        case ConsoleKey.N:
            EtaMenuOpen = false;
            break;
    }
    return true;   // com o menu aberto, nenhuma outra tecla passa
}

static Panel BuildEtaMenu(XRayData d)
{
    int custom = EtaSeals.Length;
    int curIdx = EtaIndex(d.PsuEfficiency);

    var lines = new List<string>
    {
        "[grey70]Pick your PSU 80 PLUS seal, or type the value by hand.[/]",
        ""
    };

    for (int i = 0; i <= custom; i++)
    {
        bool sel = i == _etaSel;
        bool typing = _etaTyping && i == custom;
        string cursor = sel ? "[orange1]▶[/]" : " ";

        string name, val;
        if (i < custom) { name = EtaSeals[i].Name; val = F0(EtaSeals[i].Eta * 100) + "%"; }
        else
        {
            name = "MANUAL";
            val = typing ? _etaBuf + "_ %" : (curIdx < 0 ? F0(d.PsuEfficiency * 100) + "%" : "type a value");
        }

        string nc = sel ? "bold white" : "grey70";
        string vc = typing ? "orange1" : sel ? "springgreen2" : "grey50";
        string now = (i == curIdx || (i == custom && curIdx < 0)) && !typing ? "  [grey50]← current[/]" : "";

        lines.Add($" {cursor} [{nc}]{name.PadRight(10)}[/] [{vc}]{Markup.Escape(val)}[/]{now}");
    }

    lines.Add("");
    lines.Add("[grey50]Efficiency changes with load: best near 50%, worse when idle.[/]");
    lines.Add(_etaTyping
        ? "[grey50]type 50-100 · ENTER ok · ESC back[/]"
        : "[grey50]↑↓ move · ENTER select · ESC close[/]");

    return new Panel(new Markup(string.Join("\n", lines)))
    {
        Header = new PanelHeader("[paleturquoise1]PSU EFFICIENCY (η)[/]", Justify.Center),
        Border = BoxBorder.Square,
        BorderStyle = new Style(EtaMenuOpen ? Color.Orange1 : BorderTint(0)),
        Height = 15,
        Padding = new Padding(1, 0, 1, 0),
        Expand = true
    };
}

public static bool HelpOpen;

// Qualquer tecla fecha a ajuda; "?" abre (só se não estiver digitando kWh/OTHER)
public static bool HandleHelpKey(ConsoleKeyInfo key)
{
    if (HelpOpen) { HelpOpen = false; return true; }
	if (KwhEditing || OtherEditing || key.Key != ConsoleKey.I) return false;
    HelpOpen = true;
    return true;
}

static Panel BuildPowerHelp(XRayData d, double eta, double other,
    double avgG, double avgC, double avgW, double hours,
    double cost, double earned, double profit)
{
    string k = "[paleturquoise1]", e = "[/]", g = "[grey70]", w = "[white]";
    string kwh = d.KwhPriceUsd.ToString("0.0000", Inv);

    var lines = new[]
    {
        $"{k}WINDOW{e}   {g}last 60 min, or since the app started{e} {w}({hours * 60:0} min now){e}",
        $"{k}ETA{e}      {g}PSU efficiency: the wall draws more than the parts use.{e}",
        $"          {g}wall W = part W / eta{e}   {w}eta = {eta:0.00}{e}",
        $"{k}GPU/CPU{e}  {g}average of the sensor readings in the window, then / eta{e}",
		$"{k}OTHER{e}    {g}{(d.OtherAuto ? "AUTO: parts detected at startup" : "MANUAL: typed with [[O]] (0 = back to AUTO)")}, then / eta{e}",
		$"          {w}{d.PowerFixedWatts:0} / {eta:0.00} = {other:0} W{e}  {g}({(d.OtherAuto ? Markup.Escape(d.OtherDetail ?? "") : "manual value")}){e}",
        $"{k}AVG{e}      {w}GPU + CPU + OTHER = {avgG:0} + {avgC:0} + {other:0} = {avgW:0} W{e}",
        $"{k}COST{e}     {g}AVG / 1000 x hours x kWh price{e}",
        $"          {w}{avgW:0}/1000 x {hours:0.00} h x ${kwh} = ${cost.ToString("F4", Inv)}{e}",
        $"{k}EARNED{e}   {g}sum of the pulses in the window{e} {w}= ${earned.ToString("F4", Inv)}{e}",
        $"{k}PROFIT{e}   {g}EARNED - COST{e} {w}= ${profit.ToString("F4", Inv)}{e}",
        $"{k}GRAPH{e}    {g}each bar = 5 min average, same formula; stack = GPU + CPU + OTHER{e}",
        $"[grey50]press any key to close[/]"
    };

    return new Panel(new Markup(string.Join("\n", lines)))
    {
        Header = new PanelHeader("[paleturquoise1]HOW POWER IS CALCULATED[/]", Justify.Center),
        Border = BoxBorder.Square,
        BorderStyle = new Style(BorderTint(0)),
        Height = 15,   // mesma altura do painel normal (13 linhas + bordas)
        Padding = new Padding(1, 0, 1, 0),
        Expand = true
    };
}

// ---------------------------------------------------------------------
// Stacked graph (GPU bottom, CPU middle, OTHER top) with the same rulers
// ---------------------------------------------------------------------
private sealed class PowerBlock : IRenderable
{
	private const int LegendW = 20;     // largura máxima da tabela
	private const int MinGraphW = 24;

	private readonly List<PowerBar> _bars;
	private readonly int _height;
	private readonly string _cG, _cC, _cO, _ruler;
	private readonly List<string> _legend;

	public PowerBlock(List<PowerBar> bars, int height, string cG, string cC, string cO,
		string ruler, List<string> legend)
	{ _bars = bars; _height = height; _cG = cG; _cC = cC; _cO = cO; _ruler = ruler; _legend = legend; }

	private int GraphFull => Math.Max(MinGraphW, 11 + _bars.Count * 3);

	public Measurement Measure(RenderOptions options, int maxWidth) =>
		new Measurement(
			Math.Min(MinGraphW, maxWidth),
			Math.Min(GraphFull + LegendW, maxWidth));

	public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
	{
		// legenda renderizada larga (nunca quebra); mede a largura real
		var lLines = Segment.SplitLines(
			((IRenderable)new Markup(string.Join("\n", _legend))).Render(options, LegendW + 20).ToList());

		int fullW = 0;
		foreach (var l in lLines) fullW = Math.Max(fullW, Segment.CellCount(l));
		fullW = Math.Min(fullW, LegendW);

		// o gráfico mantém o mínimo; a tabela fica com todo o resto
		// e é cortada célula a célula pela direita (igual ClipBox do GPU)
		int avail = Math.Max(0, maxWidth - MinGraphW);
		int legW = Math.Min(avail, fullW);

		int gw = Math.Min(GraphFull, maxWidth - legW);
		gw = Math.Max(gw, Math.Min(MinGraphW, maxWidth));

		bool glue = legW > 0;   // conectores só existem com a tabela

		string graph = BuildStackedGraph(_bars, _height, gw, 3, _cG, _cC, _cO, _ruler, glue);

		var gLines = Segment.SplitLines(
			((IRenderable)new Markup(graph)).Render(options, maxWidth).ToList());

		for (int i = 0; i < gLines.Count; i++)
		{
			foreach (var s in gLines[i])
				if (!s.IsLineBreak) yield return s;

			if (glue && i < lLines.Count)
			{
				int w = Segment.CellCount(gLines[i]);
				if (w < gw) yield return new Segment(new string(' ', gw - w));

				foreach (var s in Segment.Truncate(lLines[i], legW))
					if (!s.IsLineBreak) yield return s;
			}

			if (i < gLines.Count - 1) yield return Segment.LineBreak;
		}
	}
}


private static void AppendRun(StringBuilder sb, string style, StringBuilder run)
{
    if (run.Length == 0) return;
    sb.Append(style == null ? run.ToString() : $"[{style}]{run}[/]");
    run.Clear();
}

private static (char, string) PowerCell(PowerBar b, int row, int height, double max,
    string cG, string cC, string cO)
{
    const double eps = 0.001;
    double scale = height / max;
    double b1 = b.Gpu * scale, b2 = b1 + b.Cpu * scale, top = b2 + b.Other * scale;
    double lo = row, hi = row + 1;

    if (top <= lo + eps) return (' ', null);

    string Layer(double y) => y < b1 ? cG : y < b2 ? cC : cO;

    // partial top cell
    if (top < hi - eps)
    {
        int si = Math.Clamp((int)Math.Round((top - lo) * 8), 1, 8);
        return (SubBlocks[si], Layer(top - eps));
    }

    string low = Layer(lo + eps), high = Layer(hi - eps);
    if (low == high) return ('█', low);

    // layer boundary inside this cell: lower layer = fg, upper layer = bg
    double bnd = (b1 > lo && b1 < hi) ? b1 : b2;
    string upper = Layer(bnd + eps);
    int idx = (int)Math.Round((bnd - lo) * 8);
    if (idx >= 8) return ('█', low);
    if (idx <= 0) return ('█', upper);
    return (SubBlocks[idx], $"{low} on {upper}");
}

private static string BuildStackedGraph(List<PowerBar> bars, int height, int width, int slotWidth,
    string cG, string cC, string cO, string ruler, bool glue = false)
{
    if (width <= 0 || height <= 0 || bars.Count == 0) return string.Empty;

    const int yAxis = 11;
    const int spacesBeforeCorner = 9;
    const int botStep = 3;
    int usable = Math.Max(1, width - yAxis - 1);
    int barWidth = Math.Max(1, slotWidth - 1);
    int maxBars = Math.Max(1, (usable + 1) / slotWidth);

    int hidden = Math.Max(0, bars.Count - maxBars);
    if (hidden > 0) bars = bars.Skip(hidden).ToList();
    int n = bars.Count;

    double max = bars.Max(b => b.Total);
    if (max <= 0) max = 1;

    double secsLeft = 3600 - (DateTime.Now - bars[0].Bucket).TotalSeconds;
    string hlColor = secsLeft <= 5 ? "orange1 blink" : "orange1";

    var lines = new List<string>();
	string rTop = glue ? "┬" : "┐";
	string rBot = glue ? "┴" : "┘";

    // ---- top ruler (minute of each bucket) ----
    var topLabels = new char[usable + 1];
    Array.Fill(topLabels, ' ');
    for (int i = 0; i < n; i++)
    {
        string lbl = bars[i].Bucket.Minute.ToString("D2", Inv);
        for (int c = 0; c < lbl.Length && i * slotWidth + c < topLabels.Length; c++)
            topLabels[i * slotWidth + c] = lbl[c];
    }
    string topPad = hidden > 0
        ? $"[yellow]{$"+{hidden}…".PadLeft(spacesBeforeCorner + 1)}[/] "
        : new string(' ', spacesBeforeCorner + 2);
    lines.Add($"{topPad}{ColorizeRuler(topLabels, 0, 2, ruler, hlColor)}");

    // ---- top border ----
    var topChars = new string('─', usable + 1).ToCharArray();
    for (int i = 0; i < n; i++)
        if (i * slotWidth < topChars.Length) topChars[i * slotWidth] = '┬';
    lines.Add($"[{GridColor}]{new string(' ', spacesBeforeCorner)}┌{new string(topChars)}{rTop}[/]");

    // ---- body + Y ruler ----
    for (int row = height - 1; row >= 0; row--)
    {
        var sb = new StringBuilder();
        var run = new StringBuilder();
        string runStyle = null;

        for (int col = 0; col < usable; col++)
        {
            int bi = col / slotWidth, inSlot = col % slotWidth;
            char ch = ' ';
            string style = null;
            if (bi < n && inSlot < barWidth)
                (ch, style) = PowerCell(bars[bi], row, height, max, cG, cC, cO);

            if (style != runStyle) { AppendRun(sb, runStyle, run); runStyle = style; }
            run.Append(ch);
        }
        AppendRun(sb, runStyle, run);

        double rowVal = max * (row + 0.22) / height;
        string yLabel = (F0(rowVal) + "W").PadLeft(8);
        int fromTop = height - 1 - row;
		string edge = glue && fromTop % 2 == 1 ? "├" : "│";
		lines.Add($"[{GridColor}]{yLabel}[/] [{GridColor}]┤[/] {sb}[{GridColor}]{edge}[/]");
    }

    // ---- bottom border ----
    var botIdx = Enumerable.Range(0, n).Where(i => i % botStep == 0).ToList();
    var bottomChars = new string('─', usable + 1).ToCharArray();
    foreach (int i in botIdx)
    {
        int cs = i * slotWidth, ce = cs + barWidth + 1;
        if (cs < bottomChars.Length) bottomChars[cs] = '┴';
        if (ce < bottomChars.Length) bottomChars[ce] = '┴';
    }
    lines.Add($"[{GridColor}]{new string(' ', spacesBeforeCorner)}└{new string(bottomChars)}{rBot}[/]");

    // ---- bottom ruler (HH:mm) ----
    var botLabels = new char[usable + 6];
    Array.Fill(botLabels, ' ');
    foreach (int i in botIdx)
    {
        string lbl = bars[i].Bucket.ToString("HH:mm", Inv);
        for (int c = 0; c < lbl.Length && i * slotWidth + c < botLabels.Length; c++)
            botLabels[i * slotWidth + c] = lbl[c];
    }
    lines.Add($"{new string(' ', spacesBeforeCorner - 1)}{ColorizeRuler(botLabels, 0, 5, ruler, hlColor)}");

    return string.Join("\n", lines);
}

        // =====================================================================
        // DADOS
        // =====================================================================

        private static List<(DateTime Bucket, double Value)> BuildRawPulseGraphData(XRayData data)
        {
            var sourceBuffer = data?.Last5MinPulseBuffer ?? new List<(DateTime Timestamp, double Value)>();
            List<(DateTime Timestamp, double Value)> buffer;

            lock (sourceBuffer)
            {
                buffer = sourceBuffer.OrderBy(p => p.Timestamp).ToList();
            }

            var oneHourAgo = DateTime.Now.AddHours(-1);
            return buffer
                .Where(p => p.Timestamp >= oneHourAgo && p.Timestamp >= data.AppStartTime)
                .Select(p => (p.Timestamp, p.Value))
                .ToList();
        }

        private static IEnumerable<(DateTime Timestamp, double Value)> LocalPoints(XRayData d) =>
            (d?.EarningHistoryPoints ?? new List<(DateTime Timestamp, double Value)>())
            .Select(p => (p.Timestamp.ToLocalTime(), p.Value));

        private static List<(DateTime Bucket, double Value)> GroupByHour(XRayData data, int hours)
        {
            var result = new List<(DateTime, double)>();
            var now = DateTime.Now;
            var lookup = LocalPoints(data)
                .GroupBy(p => new DateTime(p.Timestamp.Year, p.Timestamp.Month, p.Timestamp.Day, p.Timestamp.Hour, 0, 0))
                .ToDictionary(g => g.Key, g => g.Sum(p => p.Value));

            var currentHour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0);
            for (int i = hours - 1; i >= 0; i--)
            {
                var bucket = currentHour.AddHours(-i);
                result.Add((bucket, lookup.TryGetValue(bucket, out var v) ? v : 0.0));
            }
            return result;
        }

        private static List<(DateTime Bucket, double Value)> GroupByDay(XRayData data, int days)
        {
            var result = new List<(DateTime, double)>();
            var today = DateTime.Now.Date;
            var lookup = LocalPoints(data)
                .GroupBy(p => p.Timestamp.Date)
                .ToDictionary(g => g.Key, g => g.Sum(p => p.Value));

            for (int i = days - 1; i >= 0; i--)
            {
                var bucket = today.AddDays(-i);
                result.Add((bucket, lookup.TryGetValue(bucket, out var v) ? v : 0.0));
            }
            return result;
        }

        // =====================================================================
        // MOTOR DO GRÁFICO + RÉGUAS
        // =====================================================================

        private sealed class GraphRenderable : IRenderable
        {
            private readonly List<(DateTime Bucket, double Value)> _data;
            private readonly int _height, _slotWidth, _botStep;
            private readonly bool _showXAxisRuler;
            private readonly DateTime? _oldestTs;
            private readonly string _topFmt, _botFmt;
            private readonly string _tint, _ruler;
			private readonly Func<double, string> _yFmt;

public GraphRenderable(List<(DateTime Bucket, double Value)> data, int height, int slotWidth,
    bool showXAxisRuler, DateTime? oldestTs = null, string topFmt = null, string botFmt = null,
    int botStep = 3, string tint = "springgreen2", string ruler = "cyan", Func<double, string> yFmt = null)
{
    _data = data; _height = height; _slotWidth = slotWidth;
    _showXAxisRuler = showXAxisRuler; _oldestTs = oldestTs;
    _topFmt = topFmt; _botFmt = botFmt; _botStep = botStep; _tint = tint; _ruler = ruler;
    _yFmt = yFmt;   // ← era o que faltava
}
            public Measurement Measure(RenderOptions options, int maxWidth)
            {
                int yAxisWidth = maxWidth >= 24 ? 11 : 0;
                int barArea = _data.Count * _slotWidth;
                int idealWidth = Math.Min(maxWidth, Math.Max(24, yAxisWidth + barArea));
                return new Measurement(idealWidth, idealWidth);
            }

            public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
            {
                string s = BuildMultiLineGraph(_data, _height, maxWidth, _slotWidth, _data.Count,
                    _showXAxisRuler, _oldestTs, _topFmt, _botFmt, _botStep, _tint, _ruler, _yFmt);
                IRenderable markup = new Markup(s);
                return markup.Render(options, maxWidth);
            }
        }

        private static Panel BuildRangePanel(string title, List<(DateTime Bucket, double Value)> data, int height,
            int maxAvailableWidth, int slotWidth, bool showXAxisRuler = false, DateTime? oldestTs = null,
            string topFmt = null, string botFmt = null, int botStep = 3, int row = 0)
        {
            var content = new GraphRenderable(data, height, slotWidth, showXAxisRuler, oldestTs,
                topFmt, botFmt, botStep, Tint(row), RulerTint(row));
            return new Panel(content)
            {
                Header = new PanelHeader($"[paleturquoise1]{title}[/]", Justify.Center),
                Border = BoxBorder.Square,
                BorderStyle = new Style(BorderTint(row)),
                Height = showXAxisRuler ? 10 : 8,
                Padding = new Padding(0, 0, 4, 0),
            };
        }

        private static string ColorizeRuler(char[] chars, int hlStart, int hlLen, string baseColor, string hlColor)
        {
            if (hlStart < 0 || hlStart >= chars.Length)
                return $"[{baseColor}]{Markup.Escape(new string(chars))}[/]";

            hlLen = Math.Min(hlLen, chars.Length - hlStart);
            string before = new string(chars, 0, hlStart);
            string mid = new string(chars, hlStart, hlLen);
            string after = new string(chars, hlStart + hlLen, chars.Length - hlStart - hlLen);

            return $"[{baseColor}]{Markup.Escape(before)}[/][{hlColor}]{Markup.Escape(mid)}[/][{baseColor}]{Markup.Escape(after)}[/]";
        }

        private static string ColorizeBaseline(string rawLine)
            => Markup.Escape(rawLine).Replace("_", "[grey50]▁[/]");

        private static string BuildMultiLineGraph(List<(DateTime Bucket, double Value)> data, int height, int width, int slotWidth, int? fixedBarCount = null, bool showXAxisRuler = false, DateTime? oldestTs = null, string topFmt = null, string botFmt = null, int botStep = 3, string tint = "springgreen2", string ruler = "cyan", Func<double, string> yFmt = null)
        {
            if (width <= 0 || height <= 0) return string.Empty;

            int yAxisWidth = width >= 24 ? 11 : 0;
            int graphWidth = yAxisWidth > 0 ? width - 11 : width;
            if (graphWidth <= 0) graphWidth = 1;

            int usableGraphWidth = yAxisWidth > 0 ? graphWidth - 1 : graphWidth;
            if (usableGraphWidth <= 0) usableGraphWidth = 1;

            // true  = corta à ESQUERDA (descarta antigos, "agora" sempre visível) -> +N… aparece à esquerda
            // false = corta à DIREITA  (descarta recentes)
            const bool cutOldest = true;

            int maxPossibleBars = Math.Max(1, (usableGraphWidth + 1) / slotWidth);

            int hidden = 0;
            if (showXAxisRuler && data.Count > maxPossibleBars)
            {
                hidden = data.Count - maxPossibleBars;
                data = cutOldest
                    ? data.Skip(hidden).ToList()
                    : data.Take(maxPossibleBars).ToList();
            }

            int targetBars = showXAxisRuler
                ? Math.Clamp(data.Count, 1, maxPossibleBars)
                : Math.Clamp(fixedBarCount ?? maxPossibleBars, 1, maxPossibleBars);

            var values = data.Select(d => d.Value).ToList();
            var resampled = showXAxisRuler ? values : Resample(values, targetBars);
            double max = resampled.Count > 0 ? resampled.Max() : 0;
            int oldestIdx = oldestTs.HasValue ? data.FindIndex(d => d.Bucket == oldestTs.Value) : -1;
            double secsLeft = oldestTs.HasValue ? 3600 - (DateTime.Now - oldestTs.Value).TotalSeconds : double.MaxValue;
            string hlColor = secsLeft <= 5 ? "orange1 blink" : "orange1";
            int hlCol = oldestIdx >= 0 ? oldestIdx * slotWidth : -1;
            if (max <= 0) max = 0.0001;

            char[,] grid = new char[height, usableGraphWidth];
            for (int r = 0; r < height; r++)
                for (int c = 0; c < usableGraphWidth; c++)
                    grid[r, c] = ' ';

            int barWidth = Math.Max(1, slotWidth - 1);

            for (int barIdx = 0; barIdx < Math.Min(targetBars, resampled.Count); barIdx++)
            {
                double val = resampled[barIdx];
                double normalizedVal = val / max;
                double rawHeight = normalizedVal * height;

                int colStart = barIdx * slotWidth;

                for (int w = 0; w < barWidth; w++)
                {
                    int colIdx = colStart + w;
                    if (colIdx >= usableGraphWidth) break;

                    const double epsilon = 0.001; // margem contra erro de arredondamento double
                    for (int row = 0; row < height; row++)
                    {
                        double rowBottom = row;
                        double rowTop = row + 1;

                        if (rawHeight >= rowTop - epsilon)
                            grid[row, colIdx] = '█';
                        else if (rawHeight > rowBottom + epsilon)
                        {
                            double fraction = rawHeight - rowBottom;
                            int blockIndex = (int)Math.Round(fraction * (SubBlocks.Length - 1));
                            blockIndex = Math.Clamp(blockIndex, 0, SubBlocks.Length - 1);
                            grid[row, colIdx] = SubBlocks[blockIndex];
                        }
                    }

                    if (val > 0 && grid[0, colIdx] == ' ')
                        grid[0, colIdx] = '_';
                }
            }

            var lines = new List<string>();

            string maxRawValueStr = yFmt?.Invoke(max) ?? $"${max.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)}";
            string maxPaddedValue = maxRawValueStr.PadLeft(8);
            int spacesBeforeCorner = maxPaddedValue.Length + 1;

            string topPrefix = yAxisWidth > 0 ? new string(' ', spacesBeforeCorner) + "┌" : string.Empty;
            string bottomPrefix = yAxisWidth > 0 ? new string(' ', spacesBeforeCorner) + "└" : string.Empty;

            // ---- Régua X superior (minutos) ----
            if (showXAxisRuler && yAxisWidth > 0)
            {
                var topLabelChars = new char[usableGraphWidth + 1];
                for (int i = 0; i < topLabelChars.Length; i++) topLabelChars[i] = ' ';

                int topStep = topFmt == null ? 1 : Math.Max(1, (topFmt.Length + 1 + slotWidth - 1) / slotWidth);
                List<int> topIdx = topFmt == "HH" ? LabelIdx(data, targetBars, 0, true, 2)      // 24H: horas pares
                                 : topFmt == "dd" ? LabelIdx(data, targetBars, 1, false, 2)     // 30D: dias ímpares
                                 : Enumerable.Range(0, targetBars).Where(i => i % topStep == 0).ToList();
                foreach (int barIdx in topIdx)
                {
                    int colStart = barIdx * slotWidth;
                    if (colStart >= usableGraphWidth || barIdx >= data.Count) break;

                    string minuteLabel = topFmt == null ? data[barIdx].Bucket.Minute.ToString("D2")
                                                        : data[barIdx].Bucket.ToString(topFmt, Inv);
                    int labelStart = Math.Max(0, colStart);
                    for (int c = 0; c < minuteLabel.Length && (labelStart + c) < topLabelChars.Length; c++)
                        topLabelChars[labelStart + c] = minuteLabel[c];
                }

                if (hidden > 0 && !cutOldest)
                {
                    string tag = $"+{hidden}…";
                    int start = Math.Max(0, usableGraphWidth - tag.Length);
                    for (int i = 0; i < tag.Length && (start + i) < usableGraphWidth; i++)
                        topLabelChars[start + i] = tag[i];
                }

                int topShift = (topFmt != null && topFmt.Length <= 2) ? 1 : 0;
                string topAxisPad = (hidden > 0 && cutOldest)
                    ? $"[yellow]{$"+{hidden}…".PadLeft(spacesBeforeCorner + 1 - topShift)}[/] "
                    : new string(' ', spacesBeforeCorner + 2 - topShift);

                lines.Add($"{topAxisPad}{ColorizeRuler(topLabelChars, hlCol, 2, ruler, hlColor)}");

            }

            // ---- Borda superior ----
            if (yAxisWidth > 0)
            {
                char[] topChars = new string('─', usableGraphWidth + 1).ToCharArray();

                if (showXAxisRuler)
                {
                    for (int barIdx = 0; barIdx < targetBars; barIdx++)
                    {
                        int colIdx = barIdx * slotWidth;
                        if (colIdx >= 0 && colIdx < topChars.Length) topChars[colIdx] = '┬';
                    }
                }

                lines.Add($"[{GridColor}]{topPrefix}{new string(topChars)}┐[/]");
            }
            else
            {
                lines.Add($"[{GridColor}]{new string('─', usableGraphWidth)}[/]");
            }

            // ---- Corpo + régua Y ----
            for (int row = height - 1; row >= 0; row--)
            {
                var graphLineChars = new char[usableGraphWidth];
                for (int col = 0; col < usableGraphWidth; col++)
                    graphLineChars[col] = grid[row, col];
                string rawGraphLine = new string(graphLineChars);

                if (yAxisWidth > 0)
                {
                    // Ancorado de cima pra baixo, com recuo fino de 1/4 de casa (ajuste visual)
                    double rowVal = height > 0 ? max * ((double)row + 0.22) / height : max;
                    string rawValueStr = yFmt?.Invoke(rowVal) ?? $"${rowVal.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)}";
                    string paddedValue = rawValueStr.PadLeft(8);
                    string yAxisMarkup = $"[{GridColor}]{paddedValue}[/] [{GridColor}]┤[/] ";

                    lines.Add($"{yAxisMarkup}[{tint}]{ColorizeBaseline(rawGraphLine)}[/][{GridColor}]│[/]");
                }
                else
                {
                    lines.Add($"[{tint}]{ColorizeBaseline(rawGraphLine)}[/]");
                }
            }

            List<int> botIdx = botFmt == "HH" ? LabelIdx(data, targetBars, 1, true, 2)                      // 24H: horas ímpares
                             : (botFmt == "dd/MM" && topFmt == "dd") ? LabelIdx(data, targetBars, 0, false, 4) // 30D: dias pares, a cada 4
                             : Enumerable.Range(0, targetBars).Where(i => i % botStep == 0).ToList();

            // ---- Borda inferior ----
            if (yAxisWidth > 0)
            {
                char[] bottomChars = new string('─', usableGraphWidth + 1).ToCharArray();

                if (showXAxisRuler)
                {
                    foreach (int barIdx in botIdx)
                    {
                        int colStart = barIdx * slotWidth;
                        int colEnd = colStart + barWidth + 1;

                        if (colStart >= 0 && colStart < bottomChars.Length) bottomChars[colStart] = '┴';
                        if (colEnd >= 0 && colEnd < bottomChars.Length) bottomChars[colEnd] = '┴';
                    }
                }

                lines.Add($"[{GridColor}]{bottomPrefix}{new string(bottomChars)}┘[/]");
            }
            else
            {
                lines.Add($"[grey30]{new string('─', usableGraphWidth)}[/]");
            }

            // ---- Régua X inferior (HH:mm) ----
            if (showXAxisRuler && yAxisWidth > 0)
            {
                // +6 de folga: label "HH:mm" tem 5 chars
                var labelChars = new char[usableGraphWidth + 6];
                for (int i = 0; i < labelChars.Length; i++) labelChars[i] = ' ';

                foreach (int barIdx in botIdx)
                {
                    int colStart = barIdx * slotWidth;
                    if (colStart >= usableGraphWidth || barIdx >= data.Count) break;

                    string label = data[barIdx].Bucket.ToString(botFmt ?? "HH:mm", Inv);
                    for (int c = 0; c < label.Length && (colStart + c) < labelChars.Length; c++)
                        labelChars[colStart + c] = label[c];
                }

                int botPad = (botFmt != null && botFmt.Length <= 2) ? spacesBeforeCorner + 1 : spacesBeforeCorner - 1;
                string axisPad = new string(' ', Math.Max(0, botPad));
                lines.Add($"{axisPad}{ColorizeRuler(labelChars, (oldestIdx >= 0 && oldestIdx % botStep == 0) ? hlCol : -1, 5, ruler, hlColor)}");
            }

            return string.Join("\n", lines);
        }

        private static List<int> LabelIdx(List<(DateTime Bucket, double Value)> d, int count, int parity, bool byHour, int gap)
        {
            var r = new List<int>();
            int last = -999;
            for (int i = 0; i < Math.Min(count, d.Count); i++)
            {
                int k = byHour ? d[i].Bucket.Hour : d[i].Bucket.Day;
                if (k % 2 == parity && i - last >= gap) { r.Add(i); last = i; }
            }
            return r;
        }

        private static List<double> Resample(List<double> source, int targetCount)
        {
            var output = new List<double>();
            if (source == null || source.Count == 0)
            {
                for (int i = 0; i < targetCount; i++) output.Add(0);
                return output;
            }

            if (source.Count == 1)
            {
                double val = source[0];
                for (int i = 0; i < targetCount; i++) output.Add(val);
                return output;
            }

            for (int i = 0; i < targetCount; i++)
            {
                double sourceIndex = (double)i / (targetCount - 1) * (source.Count - 1);
                int low = (int)Math.Floor(sourceIndex);
                int high = (int)Math.Ceiling(sourceIndex);
                double t = sourceIndex - low;

                output.Add((1 - t) * source[low] + t * source[high]);
            }

            return output;
        }

//barrinha de demanda
private const int RATE_H = 8;         // linhas da barra
private const int RATE_SIDE_W = 16;   // largura de cada lado de texto

private static int RatePos(double pct) =>
    (int)Math.Round(Math.Clamp(pct, 0, 100) / 100.0 * (RATE_H - 1));   // 0 = base

static string RateColor(int level)
{
    // vermelho -> laranja -> verde-água -> verde neon
    (int r, int g, int b)[] stops =
    {
        (255, 40, 40),    // baixo
        (255, 150, 0),    // laranja
        (90, 240, 190),   // azulado/verde claro
        (57, 255, 20)     // verde fluorescente (high)
    };
    double t = RATE_H <= 1 ? 1 : Math.Clamp(level / (double)(RATE_H - 1), 0, 1);
    double scaled = t * (stops.Length - 1);
    int i = Math.Min((int)scaled, stops.Length - 2);
    double f = scaled - i;
    int R = (int)Math.Round(stops[i].r + (stops[i + 1].r - stops[i].r) * f);
    int G = (int)Math.Round(stops[i].g + (stops[i + 1].g - stops[i].g) * f);
    int B = (int)Math.Round(stops[i].b + (stops[i + 1].b - stops[i].b) * f);
    return $"#{R:x2}{G:x2}{B:x2}";
}

public static int RateBarWidth => RH_TBL_W * 2 + (RH_SIDE_W * 2 + RH_MID_W + 2) + 4;

const int RH_ROWS = 5;           // 5 linhas = 20% por linha
const int RH_SIDE_W = 2;         // largura do balde (fino)
const int RH_MID_W = 4;          // largura do miolo da régua
const int RH_TBL_W = 14;         // largura de cada tabela lateral

// de baixo (vermelho) para cima (verde neon), uma cor por linha
static readonly string[] RH_PAL = { "#ff2020", "#ff8c1a", "#8fd9a8", "#2fe0a8", "#00ff40" };
static readonly char[] RH_EIGHTHS = { ' ', '▁', '▂', '▃', '▄', '▅', '▆', '▇', '█' };

static string RhColor(int r) => RH_PAL[Math.Clamp(r, 0, RH_PAL.Length - 1)];

// r = 0 é a linha de baixo
static string RhCell(int r, double? pct)
{
    double step = 100.0 / RH_ROWS;
    double frac = pct.HasValue ? Math.Clamp((pct.Value - r * step) / step, 0, 1) : 0;
    string c = RhColor(r);

    if (frac >= 0.999) return $"[on {c}]{new string(' ', RH_SIDE_W)}[/]";

    int e = (int)Math.Round(frac * 8);
    if (e <= 0) return $"[grey23]{new string('░', RH_SIDE_W)}[/]";
    return $"[{c}]{new string(RH_EIGHTHS[e], RH_SIDE_W)}[/]";
}

static string RhCenter(string s, int w)
{
    if (s.Length >= w) return s.Substring(0, w);
    int left = (w - s.Length) / 2;
    return new string(' ', left) + s + new string(' ', w - s.Length - left);
}

static (string Text, string Color) RhTier(double? pct)
{
    if (!pct.HasValue) return ("N/A", "grey");
    if (pct.Value >= 70) return ("HIGH", "springgreen1");
    if (pct.Value >= 40) return ("MOD", "yellow1");
    return ("LOW", "red1");
}

// Linha 1: palavra na borda externa, valor com 1 espaço da régua
static string RhTop(double? pct, bool rulerRight)
{
    var (tier, tc) = RhTier(pct);
    string pTxt = pct.HasValue ? pct.Value.ToString("0.#", Inv) + "%" : "--";
    string word = $"[bold black on {tc}] {tier} [/]";
    int wordLen = tier.Length + 2;
    string val = $"[bold {tc}]{pTxt}[/]";
    string gap = new string(' ', Math.Max(1, RH_TBL_W - wordLen - pTxt.Length - 2));

    return rulerRight
        ? " " + word + gap + val + " "     // Salad: régua à direita
        : " " + val + gap + word + " ";    // Novatech: régua à esquerda
}

// 5 células (topo = 0) da tabela lateral
static string[] RhTable(double? pct, string hi, string lo, string loLabel, string accent,
                        bool rulerRight = true)
{
    string C(string s, string col) => $"[{col}]{RhCenter(s, RH_TBL_W)}[/]";
    string Pair(string k, string v, string col)
    {
        string plain = k + " " + v;
        int left = Math.Max(0, (RH_TBL_W - plain.Length) / 2);
        int right = Math.Max(0, RH_TBL_W - plain.Length - left);
        return new string(' ', left) + $"[grey70]{k}[/] [{col}]{v}[/]" + new string(' ', right);
    }

    return new[]
    {
        RhTop(pct, rulerRight),
        C("", "grey"),
        Pair("MAX", hi, accent),
        C("", "grey"),
        Pair(loLabel, lo, accent)
    };
}


// dente 4 = MAX x 1.25 (para o caso de passar do máximo com o bandwidth somado)
const double RH_OVER = 1.25;

// Dente ativo: 0 = chão, 1 = MIN, 2 = AVG, 3 = MAX, 4 = acima do MAX. -1 = sem escala.
// Tudo em $/h. Novatech (min/max) tem prioridade; sem Novatech, MIN = 0 e AVG/MAX vêm da Salad.
static int RhActiveTooth(XRayData d)
{
    if (d == null) return -1;

    double min, avg, max;
    if (d.HasNovaRate)
    {
        min = d.NovaMinRateHour;
        max = d.NovaMaxRateHour;
        avg = d.HasOfficialRate ? d.OfficialAvgRateHour : (min + max) / 2.0;
    }
    else if (d.HasOfficialRate)
    {
        min = d.OfficialMinRateHour;
        avg = d.OfficialAvgRateHour;
        max = d.OfficialMaxRateHour;
    }
    else return -1;

    max = Math.Max(max, 0);
    min = Math.Clamp(min, 0, max);
    avg = Math.Clamp(avg, min, max);

    double top = max * RH_OVER;
    double v = d.CurrentEarningRateHour;   // CER

    if (top <= 0 || v <= 0) return 0;
    if (v >= top) return 4;

    double[] a = { 0, min, avg, max, top };
    for (int i = 0; i < 4; i++)
    {
        if (v < a[i + 1])
        {
            double span = a[i + 1] - a[i];
            double p = i + (span > 0 ? (v - a[i]) / span : 0);
            return (int)Math.Round(p, MidpointRounding.AwayFromZero);   // dente mais próximo
        }
    }
    return 4;
}

// Recuo + dente na borda esquerda. tooth 0..4 (de baixo para cima); fora disso, só o recuo.
// A junção da borda vira ┤ / ┼ / ┴ e o dente ativo recebe ▷.
static string RhPad(int indent, int tooth, int active, string line, bool workloadActive = false)
{
    if (tooth < 0 || tooth > 4 || indent < 4)
        return new string(' ', indent) + line;

    // dentes 0 e 4 (topo e base): sem peça curta, a borda fica lisa
    bool edge = tooth == 0 || tooth == 4;
    if (!edge)
    {
        int i = line.IndexOfAny(new[] { '│', '├', '╰' });
        if (i >= 0)
        {
            char n = line[i] == '│' ? '┤' : line[i] == '├' ? '┼' : '┴';
            line = line.Remove(i, 1).Insert(i, n.ToString());
        }
    }

    // dentes inativos: só o recuo
    if (tooth != active)
        return new string(' ', indent) + line;

    // dente ativo: ícone (2 col) + seta (1 col) + espaço fixo (1 col) = 4 colunas, igual ao recuo
    // workload GPU ativo -> 🔥 + ▶ maciço verde | sem workload GPU -> ♨ + ▷ vazado cinza
    bool gpuOn = SaladXRayPanel.Program.GpuWorkloadActive;
    string tip = gpuOn ? "[green1]▶\u00A0[/]" : "[grey]▷\u00A0[/]";
    string fire = gpuOn ? "🔥" : "[grey]♨ [/]";
    return new string(' ', indent - 4) + fire + tip + line;
}

public static IRenderable BuildRateBar(XRayData d, IRenderable fig = null, int indent = 8, bool workloadActive = false)
{
    bool hasS = d != null && d.HasOfficialRate;
    bool hasN = d != null && d.HasNovaRate;
    double? sPct = hasS ? d.SaladNetUtil : (double?)null;
    double? nPct = hasN ? d.NovaNetUtil : (double?)null;

    const string cS = "cyan1", cN = "gold1";

    // Salad à DIREITA: régua à esquerda dela
    var sT = RhTable(sPct,
        hasS ? "$" + (d.OfficialMaxRateHour * 24.0).ToString("F3", Inv) + "/d" : "n/a",
        hasS ? "$" + (d.OfficialMinRateHour * 24.0).ToString("F3", Inv) + "/d" : "n/a",
        "MIN", cS, rulerRight: false);

    // Novatech à ESQUERDA: régua à direita dela
    var nT = RhTable(nPct,
        hasN ? "$" + d.NovaMaxRateHour.ToString("F3", Inv) + "/h" : "n/a",
        hasN ? "$" + d.NovaMinRateHour.ToString("F3", Inv) + "/h" : "n/a",
        "MIN", cN, rulerRight: true);

    string G(string s) => $"[{GridColor}]{s}[/]";
    string H(int n) => new string('─', n);
    double step = 100.0 / RH_ROWS;
    int centerW = RH_SIDE_W * 2 + RH_MID_W + 2;
    int tblW = RH_TBL_W * 2 + centerW + 4;

    // linha de cima da tabela; bl/br = colunas onde a caixa do figlet encosta (-1 = sem caixa)
    string Top(int bl, int br)
    {
        var c = ("╭" + H(RH_TBL_W) + "┬" + H(centerW) + "┬" + H(RH_TBL_W) + "╮").ToCharArray();
        foreach (int p in new[] { bl, br })
            if (p >= 0 && p < c.Length)
                c[p] = c[p] switch { '╭' => '├', '╮' => '┤', '─' => '┴', '┬' => '┼', _ => c[p] };
        return G(new string(c));
    }

    var lines = new List<string>();
    lines.Add(null);   // [0] = Top(), desenhado no Render

    lines.Add(G("│") + $"[{cN}]{RhCenter("NOVATECH", RH_TBL_W)}[/]"
            + G("│") + $"[grey70]{RhCenter("DEMAND %", centerW)}[/]"
            + G("│") + $"[{cS}]{RhCenter("SALAD", RH_TBL_W)}[/]" + G("│"));

    lines.Add(G("├" + H(RH_TBL_W) + "┼" + H(RH_SIDE_W) + "┬" + H(RH_MID_W) + "┬" + H(RH_SIDE_W) + "┼" + H(RH_TBL_W) + "┤"));

    for (int r = RH_ROWS - 1; r >= 0; r--)
    {
        int k = RH_ROWS - 1 - r;
        bool div = k == 1 || k == 3;
        int level = (int)Math.Round((r + 0.5) * step);
        string mid = RhCenter(level.ToString(), RH_MID_W);

        string nCell = div ? G(H(RH_TBL_W)) : nT[k];
        string sCell = div ? G(H(RH_TBL_W)) : sT[k];

        lines.Add(G(div ? "├" : "│") + nCell
                + G(div ? "┤" : "│") + RhCell(r, nPct)
                + G("├") + $"[white]{mid}[/]" + G("┤")
                + RhCell(r, sPct) + G(div ? "├" : "│")
                + sCell + G(div ? "┤" : "│"));
    }

    lines.Add(G("╰" + H(RH_TBL_W) + "┴" + H(RH_SIDE_W) + "┴" + H(RH_MID_W) + "┴" + H(RH_SIDE_W) + "┴" + H(RH_TBL_W) + "╯"));

    int act = RhActiveTooth(d);
    var body = new List<string>();
    for (int li = 1; li < lines.Count; li++)
        body.Add(RhPad(indent, lines.Count - 1 - li, act, lines[li], workloadActive));

    if (fig == null)
        return new Markup(new string(' ', indent) + Top(-1, -1) + "\n" + string.Join("\n", body));

    string[] SideVals(double perHour)
    {
        if (!hasS || perHour <= 0) return new[] { "--" };
        string v = (perHour * 24.0).ToString("F3", Inv);
        return new[] { "$" + v + "/d", v };   // se não couber com $ e /d, mostra só o número
    }

    return new RateBarBox(fig, indent, tblW, Top, body.ToArray(), Style.Parse(GridColor),
        "AVG", SideVals(d?.OfficialAvgRateHour ?? 0),
        "TOP25", SideVals(d?.OfficialTop25RateHour ?? 0));
}

sealed class RateBarBox : IRenderable
{
    readonly IRenderable _fig;
    readonly int _indent, _tblW;
    readonly Func<int, int, string> _top;
    readonly string[] _body;
    readonly Style _border;
    readonly string _lLabel, _rLabel;
    readonly string[] _lVal, _rVal;

    public RateBarBox(IRenderable fig, int indent, int tblW, Func<int, int, string> top, string[] body, Style border,
                      string lLabel, string[] lVal, string rLabel, string[] rVal)
    {
        _fig = fig; _indent = indent; _tblW = tblW; _top = top; _body = body; _border = border;
        _lLabel = lLabel; _lVal = lVal; _rLabel = rLabel; _rVal = rVal;
    }

    public Measurement Measure(RenderOptions o, int maxWidth) => new Measurement(1, maxWidth);

    public IEnumerable<Segment> Render(RenderOptions o, int maxWidth)
    {
        static bool Ink((string ch, Style st) c) => !string.IsNullOrWhiteSpace(c.ch);

        // ---------- 1) MEDE o figlet (só a tinta, na horizontal) ----------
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
        var inked = g.Where(r => r.Any(Ink)).ToList();
        int l = 0, figW = 0;
        if (inked.Count > 0)
        {
            l = inked.Min(r => r.FindIndex(Ink));
            figW = inked.Max(r => r.FindLastIndex(Ink)) + 1 - l;
        }

        // ---------- 2) CALCULA a caixa ----------
        int boxW = Math.Min(figW + 4, _tblW);                 // 1 de respiro + 1 borda de cada lado
        if ((_tblW - boxW) % 2 != 0) boxW = Math.Min(boxW + 1, _tblW);   // mesma paridade da tabela = centro exato
        int bl = (_tblW - boxW) / 2;                           // coluna da borda esquerda (dentro da tabela)
        int br = bl + boxW - 1;                                // coluna da borda direita
        int inner = boxW - 2;
        int shown = Math.Min(figW, inner - 2);
        int padL = (inner - shown) / 2;
        int padR = inner - shown - padL;
        int lead = _indent + bl;

        Segment Sp(int n) => new Segment(new string(' ', n));
        IEnumerable<Segment> Tail(int used)
        {
            if (used < maxWidth) yield return Sp(maxWidth - used);
            yield return Segment.LineBreak;
        }

        // ---------- 2b) TEXTO flutuante ao lado do figlet (esq: AVG, dir: TOP25) ----------
        int zl = lead - 1;                          // folga à esquerda da caixa (1 de respiro)
        int zr = maxWidth - (lead + boxW) - 1;      // folga à direita da caixa (1 de respiro)
        int r0 = Math.Max(0, (g.Count - 2) / 2);    // linha do rótulo; o valor vem logo abaixo

        string Pick(string[] cands, int zone)
        {
            foreach (var x in cands) if (x.Length <= zone) return x;
            return null;
        }
        string lv = Pick(_lVal, zl), rv = Pick(_rVal, zr);
        string ll = lv != null && _lLabel.Length <= zl ? _lLabel : null;
        string rl = rv != null && _rLabel.Length <= zr ? _rLabel : null;
        var labelStyle = new Style(Color.Grey70);
        var valueStyle = new Style(Color.Cyan1);

        // ---------- 3) DESENHA ----------
        // topo da caixa
        yield return Sp(lead);
        yield return new Segment("╭" + new string('─', inner) + "╮", _border);
        foreach (var s in Tail(lead + boxW)) yield return s;

        // figlet dentro da caixa
        for (int ri = 0; ri < g.Count; ri++)
        {
            var row = g[ri];
            int k = ri - r0;                         // 0 = rótulo, 1 = valor
            string lt = k == 0 ? ll : k == 1 ? lv : null;
            string rt = k == 0 ? rl : k == 1 ? rv : null;
            var ls = k == 0 ? labelStyle : valueStyle;

            if (lt != null)
            {
                // valor: encostado na caixa; rótulo: centralizado sobre o valor (sem tocar a caixa)
                int st = k == 1
                    ? lead - 1 - lt.Length
                    : Math.Max(0, Math.Min(lead - 1 - lv.Length + (lv.Length - lt.Length) / 2, lead - 1 - lt.Length));
                yield return Sp(st);
                yield return new Segment(lt, ls);
                yield return Sp(lead - st - lt.Length);
            }
            else yield return Sp(lead);

            yield return new Segment("│", _border);
            yield return Sp(padL);
            for (int c = l; c < l + shown; c++)
            {
                var cell = c < row.Count ? row[c] : (" ", Style.Plain);
                yield return new Segment(cell.Item1, cell.Item2);
            }
            yield return Sp(padR);
            yield return new Segment("│", _border);

            int used = lead + boxW;
            if (rt != null)
            {
                int vs = lead + boxW + 1;            // início do valor (colado ao figlet)
                int st = k == 1
                    ? vs
                    : Math.Max(vs, Math.Min(vs + (rv.Length - rt.Length) / 2, maxWidth - rt.Length));
                yield return Sp(st - used);
                yield return new Segment(rt, ls);
                used = st + rt.Length;
            }
            foreach (var s in Tail(used)) yield return s;
        }

        // a linha de cima da tabela é o chão da caixa (com as junções), depois o resto
        var md = new Markup(new string(' ', _indent) + _top(bl, br) + "\n" + string.Join("\n", _body));
        foreach (var s in ((IRenderable)md).Render(o, maxWidth)) yield return s;
    }
}


		// --------
        //Helper split-flap
        private sealed class FlapState { public long LastStamp; public long StartTick = -1; }
        private static readonly Dictionary<string, FlapState> _flap = new();
        private static readonly char[] FlapChars = "0123456789".ToCharArray();
        public static bool FlapActive;

        private static string Flap(string key, string target, long stamp)
        {
            long now = Environment.TickCount64;
            if (!_flap.TryGetValue(key, out var st))
                _flap[key] = st = new FlapState { LastStamp = stamp };  // 1ª chamada: não anima
            else if (stamp != st.LastStamp)
            {
                st.LastStamp = stamp;                                   // 0 -> 1º pulso também dispara
                st.StartTick = now;
            }

            if (st.StartTick < 0) return target;                        // sem gatilho: parado

            var sb = new StringBuilder(target.Length);
            bool allLocked = true;
            for (int i = 0; i < target.Length; i++)
            {
                char c = target[i];
                /*int pos = target.Length - 1 - i;                        // trava da direita p/ esquerda
                bool locked = now >= st.StartTick + 300 + pos * 230;*/
                //trava 1 por 1 , pra travar todos de uma vez tira o + 300
                bool locked = now >= st.StartTick + 300 + i * 230;
                if (locked || !char.IsDigit(c)) sb.Append(c);
                else { sb.Append(FlapChars[Random.Shared.Next(FlapChars.Length)]); allLocked = false; }
            }

            if (allLocked) st.StartTick = -1;
            else FlapActive = true;
            return sb.ToString();
        }

        // =====================================================================
        // FIGLET MINI
        // =====================================================================

        private static Panel BuildMiniFigletPanel(string label, double value, bool showExtraDigits = false,
            Justify justify = Justify.Right, int decimals = 4, bool flap = false, long flapStamp = 0,
            bool fullDigits = false, int row = 0)
        {
            int mainDecimals = fullDigits ? decimals : Math.Max(decimals - 2, 0);
            int extraDecimals = showExtraDigits ? 2 : 0;
            string fullValue = value.ToString("F" + (mainDecimals + extraDecimals), System.Globalization.CultureInfo.InvariantCulture);
            int dotIndex = fullValue.IndexOf('.');
            string rawMainPart = dotIndex >= 0 ? fullValue.Substring(0, Math.Min(fullValue.Length, dotIndex + 1 + mainDecimals)) : fullValue;
            string extraPart = dotIndex >= 0 && fullValue.Length > dotIndex + 1 + mainDecimals ? fullValue.Substring(dotIndex + 1 + mainDecimals) : "00";
            int intDigits = dotIndex >= 0 ? dotIndex : rawMainPart.Length;
            string mainPart = intDigits >= 3 ? rawMainPart : $"${rawMainPart}";
            if (flap) mainPart = Flap(label, mainPart, flapStamp);

            IRenderable figletComponent;
            var font = SaladXRayPanel.Program.GetFont("miniwi");

            figletComponent = font != null
                ? new FigletText(font, mainPart) { Justification = justify, Color = TintColor(row) }
                : new FigletText(mainPart) { Justification = justify, Color = TintColor(row) };
            IRenderable panelContent = figletComponent;

            if (showExtraDigits)
            {
                if (flap) extraPart = Flap(label + "_x", extraPart, flapStamp);
                string d1 = extraPart.Length > 0 ? extraPart[0].ToString() : "0";
                string d2 = extraPart.Length > 1 ? extraPart[1].ToString() : "0";

                var stackedDigits = new Rows(
                    new Markup($"[{Tint(row)}]{Markup.Escape(d1)}[/]"),
                    new Markup($"[{Tint(row)}]{Markup.Escape(d2)}[/]")
                );

                var bottomAligned = new Align(stackedDigits, HorizontalAlignment.Left, VerticalAlignment.Bottom)
                {
                    Height = 3
                };

                int mainColWidth = Math.Max(14, mainPart.Length * 2);
                var grid = new Grid();
                grid.AddColumn(new GridColumn().NoWrap().Width(mainColWidth).Padding(0, 0, 0, 0));
                grid.AddColumn(new GridColumn().NoWrap().Width(2).Padding(0, 0, 0, 0));

                grid.AddRow(figletComponent, bottomAligned);

                panelContent = new Align(grid, HorizontalAlignment.Right, VerticalAlignment.Bottom);
            }

            return new Panel(panelContent)
            {
                Header = new PanelHeader($"[paleturquoise1]{label}[/]", Justify.Center),
                Border = BoxBorder.Square,
                BorderStyle = new Style(BorderTint(row)),
                Height = 5,
                Padding = new Padding(0, 0, 0, 0),
                Expand = true
            };
        }
    }
}
