#nullable enable
using System;
using System.Text;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace SaladXRayPanel;

public static class PepeLove
{
    public const int WIDTH = 37;   // coração 14 + 1 de folga + logo 26

    static readonly string[] Colors = { "#DCEBC0", "#B2D235", "#52A546", "#2F6B30" };

    // geometria do logo oficial: grade 4 x 8 (cor, x1,y1, x2,y2, x3,y3)
    static readonly int[][] Tris =
    {
        new[]{0, 1,1, 2,0, 2,2}, new[]{0, 3,1, 4,2, 3,3}, new[]{0, 2,4, 3,3, 3,5},
        new[]{1, 2,2, 3,3, 2,4}, new[]{1, 0,4, 1,3, 1,5}, new[]{1, 3,5, 4,4, 4,6}, new[]{1, 2,6, 3,5, 3,7},
        new[]{2, 1,5, 2,6, 1,7}, new[]{2, 2,6, 3,7, 2,8},
        new[]{3, 1,5, 2,4, 2,6}, new[]{3, 0,6, 1,5, 1,7}, new[]{3, 1,7, 2,6, 2,8}, new[]{3, 3,5, 4,6, 3,7}
    };

    static IRenderable? _cache;

    public static IRenderable Build()
    {
        if (_cache != null) return _cache;

        // 11x6: proporção ideal para o bico inferior ficar bem definido + brilho especular no lóbulo esquerdo
        var heart = Braille(11, 6, (u, v) =>
        {
            double x = u * 2.4 - 1.20;
            double y = 1.25 - v * 2.45; // v vai até -1.20 para dar folga à ponta inferior
            double a = x * x + y * y - 1;

            if (a * a * a - x * x * y * y * y > 0)
                return null;

            // Brilho (reflexo branco/rosa claro no topo esquerdo)
            double hx = x + 0.45, hy = y - 0.48;
            if (hx * hx + hy * hy <= 0.09)
                return "#FFD6EB";

            // Sombra sutil na borda inferior direita para dar volume 3D
            if (x - y > 0.85)
                return "#C2185B";

            // Rosa choque neon principal
            return "#FF1493";
        });

        var logo = Braille(23, 13, (u, v) =>
        {
            double x = u * 4, y = v * 8;
            foreach (var t in Tris)
                if (Inside(x, y, t)) return Colors[t[0]];
            return null;
        });

        var g = new Grid();
        // Soma exata mantida em 37 colunas: (1 pad esq + 11 coração + 2 pad dir) + 23 logo = 37
        g.AddColumn(new GridColumn().NoWrap().Width(12).Padding(0, 0, 2, 0));
        g.AddColumn(new GridColumn().NoWrap().Width(23).Padding(0, 0, 0, 0));
        g.AddRow(new Padder(heart, new Padding(1, 3, 0, 0)), logo);

        return _cache = new Padder(g, new Padding(0, 1, 0, 1));
    }

    static bool Inside(double x, double y, int[] t)
    {
        double S(int a, int b) => (x - t[b]) * (t[a + 1] - t[b + 1]) - (t[a] - t[b]) * (y - t[b + 1]);
        double d1 = S(1, 3), d2 = S(3, 5), d3 = S(5, 1);
        return !((d1 < 0 || d2 < 0 || d3 < 0) && (d1 > 0 || d2 > 0 || d3 > 0));
    }

    // cada célula = 2x4 pontos; "pixel" devolve a cor ou null
    static Markup Braille(int cols, int rows, Func<double, double, string?> pixel)
    {
        int[,] bits = { { 0x01, 0x08 }, { 0x02, 0x10 }, { 0x04, 0x20 }, { 0x40, 0x80 } };
        var sb = new StringBuilder();

        for (int r = 0; r < rows; r++)
        {
            if (r > 0) sb.Append('\n');
            for (int c = 0; c < cols; c++)
            {
                int mask = 0;
                string? color = null;
                for (int dy = 0; dy < 4; dy++)
                    for (int dx = 0; dx < 2; dx++)
                    {
                        var p = pixel((c * 2 + dx + 0.5) / (cols * 2), (r * 4 + dy + 0.5) / (rows * 4));
                        if (p == null) continue;
                        mask |= bits[dy, dx];
                        color = p;
                    }

                if (color == null) sb.Append('\u2800');
                else sb.Append('[').Append(color).Append(']').Append((char)(0x2800 + mask)).Append("[/]");
            }
        }
        return new Markup(sb.ToString());
    }
}
