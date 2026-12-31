using System;
using System.Collections.Generic;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace SaladXRay.Rendering
{
    public sealed class Est24hFx
    {
        // uma instância por tela: cada uma guarda o próprio último valor e o próprio flash
        public static readonly Est24hFx L  = new Est24hFx();
        public static readonly Est24hFx W4 = new Est24hFx();

        const int FLASH_SEC_E = 4;    // EST 24H
        const int FLASH_SEC_P = 10;   // PREDICTED
        const int HALF_MS = 500;

        double _last = -1;
        string _mode = "";
        DateTime _until = DateTime.MinValue;
        int _phase = -1;

        public bool Flashing => DateTime.UtcNow < _until;

        static int Phase() => (int)((DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond / HALF_MS) % 2);

        // true quando a fase do pisca virou (ou o flash acabou): hora de redesenhar
        public bool PhaseChanged()
        {
            if (!Flashing)
            {
                if (_phase == -1) return false;
                _phase = -1;
                return true;
            }
            int p = Phase();
            if (p == _phase) return false;
            _phase = p;
            return true;
        }

        // value = número que o card está mostrando; mode = "P" (predicted) ou "E" (est 24h).
        // icons = ícones dos tipos separados por "+" (ex.: "🔥+🌐"); vazio = sem ícones.
        // Trocar o mode só reinicia a referência: não dispara flash.
        public IRenderable Wrap(IRenderable inner, double value, string mode, string icons = "")
        {
            double v = Math.Round(value, 2);   // só o que aparece na tela conta como mudança

            if (mode != _mode)
            {
                _mode = mode;
                _last = v;
                _until = DateTime.MinValue;
            }
            else if (v != _last)
            {
                if (_last >= 0 && v > 0)
                    _until = DateTime.UtcNow.AddSeconds(mode == "P" ? FLASH_SEC_P : FLASH_SEC_E);
                _last = v;
            }

            bool idle = value <= 0.0001;
            bool flash = !idle && Flashing;

            if (idle)
                return new Recolor(inner, Hex("#334155"), Hex("#475569"), Hex("#64748B"), false);

            IRenderable r;
            Color plus;

            if (flash)
            {
                bool tick = Phase() == 0;
                plus = tick ? Hex("#FFFFFF") : Hex("#96D428");
                r = new Recolor(inner,
                    tick ? Hex("#FFFFFF") : Hex("#FACC15"),   // borda
                    tick ? Hex("#FFFFFF") : Hex("#96D428"),   // valor
                    tick ? Hex("#FFFFFF") : Hex("#FACC15"),   // título
                    true);
            }
            else
            {
                plus = Hex("#00FFFF");
                r = new Recolor(inner, Hex("#0284C7"), Hex("#00FFFF"), Hex("#7DD3FC"), false);
            }

            return string.IsNullOrEmpty(icons) ? r : new CornerIcons(r, icons, plus);
        }

        static Color Hex(string h) =>
            new Color(Convert.ToByte(h.Substring(1, 2), 16),
                      Convert.ToByte(h.Substring(3, 2), 16),
                      Convert.ToByte(h.Substring(5, 2), 16));

        static bool IsBoxChar(char c) => c >= '\u2500' && c <= '\u257F';

        // Renderiza o painel original e só troca a cor da frente:
        //   caracteres de moldura (U+2500..U+257F) = borda
        //   1ª linha (cabeçalho), fora a moldura  = título
        //   demais linhas, fora a moldura         = valor (figlet)
        // Espaços, fundo e posição ficam como estavam.
        sealed class Recolor : IRenderable
        {
            readonly IRenderable _inner;
            readonly Color _border, _value, _title;
            readonly bool _bold;

            public Recolor(IRenderable inner, Color border, Color value, Color title, bool bold)
            {
                _inner = inner;
                _border = border;
                _value = value;
                _title = title;
                _bold = bold;
            }

            public Measurement Measure(RenderOptions o, int maxWidth) => _inner.Measure(o, maxWidth);

            public IEnumerable<Segment> Render(RenderOptions o, int maxWidth)
            {
                int line = 0;
                foreach (var seg in _inner.Render(o, maxWidth))
                {
                    if (seg.IsLineBreak) { line++; yield return seg; continue; }
                    if (seg.IsControlCode || seg.Text.Length == 0) { yield return seg; continue; }

                    var bg = seg.Style.Background;
                    var deco = seg.Style.Decoration;
                    var text = seg.Text;

                    int i = 0;
                    while (i < text.Length)
                    {
                        // 0 = espaço, 1 = moldura, 2 = texto/figlet
                        int kind = text[i] == ' ' ? 0 : IsBoxChar(text[i]) ? 1 : 2;
                        int j = i + 1;
                        while (j < text.Length &&
                               (text[j] == ' ' ? 0 : IsBoxChar(text[j]) ? 1 : 2) == kind) j++;

                        string part = text.Substring(i, j - i);
                        i = j;

                        if (kind == 0) { yield return new Segment(part, seg.Style); continue; }

                        Color fg = kind == 1 ? _border : (line == 0 ? _title : _value);
                        var d = (_bold && kind == 2) ? (deco | Decoration.Bold) : deco;
                        yield return new Segment(part, new Style(fg, bg, d));
                    }
                }
            }
        }

        // Desenha os ícones no canto direito do corpo (logo abaixo do cabeçalho),
        // usando as 2 colunas de espaço que sobram antes da borda direita.
        // Se não couber, não desenha nada.
        sealed class CornerIcons : IRenderable
        {
            readonly IRenderable _inner;
            readonly string _icons;
            readonly Color _plus;

            public CornerIcons(IRenderable inner, string icons, Color plus)
            {
                _inner = inner;
                _icons = icons;
                _plus = plus;
            }

            public Measurement Measure(RenderOptions o, int maxWidth) => _inner.Measure(o, maxWidth);

            // largura em colunas: par substituto = 2; caractere BMP + FE0F (emoji) = 2; FE0F sozinho = 0; resto = 1
static int CellsOf(string s)
{
    int w = 0;
    for (int i = 0; i < s.Length; i++)
    {
        char c = s[i];
        if (c == '\uFE0F') continue;
        if (char.IsHighSurrogate(c)) { w += 2; i++; continue; }
        if (i + 1 < s.Length && s[i + 1] == '\uFE0F') { w += 2; continue; }
        w += 1;
    }
    return w;
}

            static bool OnlySpaces(Segment s) =>
                !s.IsLineBreak && !s.IsControlCode && s.Text.Length > 0 && s.Text.Trim(' ').Length == 0;

            public IEnumerable<Segment> Render(RenderOptions o, int maxWidth)
            {
                var lines = new List<List<Segment>>();
                var cur = new List<Segment>();
                foreach (var seg in _inner.Render(o, maxWidth))
                {
                    cur.Add(seg);
                    if (seg.IsLineBreak) { lines.Add(cur); cur = new List<Segment>(); }
                }
                if (cur.Count > 0) lines.Add(cur);

                var items = BuildItems();
                int body = lines.Count - 2;                     // sem a borda de cima e a de baixo
                if (items.Count > 0 && body >= 1)
                {
                    if (items.Count > body) items = items.GetRange(0, body);
                    int start = 1 + (body - items.Count) / 2;   // centralizado na vertical
                    for (int k = 0; k < items.Count; k++)
                        lines[start + k] = Overlay(lines[start + k], items[k]);
                }

                foreach (var l in lines)
                    foreach (var s in l)
                        yield return s;
            }

            List<string> BuildItems()
            {
                var p = _icons.Split('+', StringSplitOptions.RemoveEmptyEntries);
                var r = new List<string>();
                if (p.Length == 1) r.Add(p[0]);
                else if (p.Length == 2) { r.Add(p[0]); r.Add("＋"); r.Add(p[1]); }
                else if (p.Length == 3) r.AddRange(p);
                else if (p.Length > 3) { r.Add(p[0]); r.Add(p[1]); r.Add("+" + (p.Length - 2)); }
                return r;
            }

            List<Segment> Overlay(List<Segment> line, string item)
            {
                item = item.Replace("⛏", "🔨");   // só neste card; RUNNING e LAST 5 continuam com ⛏

                // última moldura da linha (ignora quebra, controle, vazios e espaços depois dela)
                int b = -1;
                for (int i = line.Count - 1; i >= 0; i--)
                {
                    var s = line[i];
                    if (s.IsLineBreak || s.IsControlCode || s.Text.Length == 0) continue;
                    if (OnlySpaces(s)) continue;
                    b = i;
                    break;
                }
                if (b < 1 || !IsBoxChar(line[b].Text[0])) return line;

                // folga = espaços entre o figlet e a borda; segmentos vazios (Text == "") são ignorados
                int j = b - 1, spaces = 0;
                while (j >= 0 && !line[j].IsLineBreak && !line[j].IsControlCode &&
                       (line[j].Text.Length == 0 || OnlySpaces(line[j])))
                {
                    spaces += line[j].Text.Length;
                    j--;
                }

                string head = null;
                if (j >= 0 && !line[j].IsLineBreak && !line[j].IsControlCode)
                {
                    string t = line[j].Text;
                    int trail = t.Length - t.TrimEnd(' ').Length;
                    if (trail > 0) { spaces += trail; head = t.Substring(0, t.Length - trail); }
                }
                if (spaces < 2) return line;                    // o ícone ocupa as 2 colunas da borda

                var sp = line[b - 1].Style;
                var bg = sp.Background;
                int w = item == "＋" ? 2 : CellsOf(item);   // CellsOf contaria 1 e adicionaria um espaço
				bool isPlus = item[0] == '+' || item[0] == '＋';

                var res = new List<Segment>();
                for (int i = 0; i < j; i++) res.Add(line[i]);
                if (j >= 0) res.Add(head != null ? new Segment(head, line[j].Style) : line[j]);

                if (spaces > 2) res.Add(new Segment(new string(' ', spaces - 2), sp));
                if (w < 2) res.Add(new Segment(new string(' ', 2 - w), sp));
                res.Add(new Segment(item, isPlus ? new Style(_plus, bg) : new Style(background: bg)));

                for (int i = b; i < line.Count; i++) res.Add(line[i]);
                return res;
            }
        }
    }
}
