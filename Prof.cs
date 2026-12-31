using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Spectre.Console;

namespace SaladXRayPanel
{
    static class Prof
    {
        public static bool On;

        sealed record Row(string Label, double At, double Delta, double Ws, double Priv, double Gc);

        static readonly List<Row> _rows = new();
        static readonly Stopwatch _sw = new();
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static double _bootMs, _last, _peak;

        public static void Start(bool on)
        {
            On = on;
            if (!on) return;
            try { _bootMs = (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds; } catch { }
            _sw.Restart();
            Mark("runtime -> Main");
        }

        public static void Mark(string label)
        {
            if (!On) return;
            try
            {
                double at = _bootMs + _sw.Elapsed.TotalMilliseconds;
                using var p = Process.GetCurrentProcess();
                double ws = p.WorkingSet64 / 1048576.0;
                double pv = p.PrivateMemorySize64 / 1048576.0;
                double gc = GC.GetTotalMemory(false) / 1048576.0;
                _peak = Math.Max(_peak, p.PeakWorkingSet64 / 1048576.0);
                _rows.Add(new Row(label, at, at - _last, ws, pv, gc));
                _last = at;
            }
            catch { }
        }

        static string F(double v) => v.ToString("0.0", Inv);
        static string S(double v) => v.ToString("+0.0;-0.0;0.0", Inv);

        // tabela na tela + grava o arquivo
        public static void Show()
        {
            if (!On) return;

            var t = new Table().Border(TableBorder.Rounded).BorderColor(Color.Green)
                               .Title("[springgreen2] STARTUP PROFILE [/]");
            t.AddColumn("#");
            t.AddColumn("Etapa");
            foreach (var h in new[] { "t (ms)", "Δ ms", "WS MB", "Δ WS", "Priv MB", "GC MB" })
                t.AddColumn(new TableColumn(h).RightAligned());

            for (int i = 0; i < _rows.Count; i++)
            {
                var r = _rows[i];
                double dws = i == 0 ? r.Ws : r.Ws - _rows[i - 1].Ws;
                string dc = r.Delta >= 200 ? "red" : r.Delta >= 50 ? "yellow" : "grey";
                string mc = dws >= 20 ? "red" : dws >= 5 ? "yellow" : "grey";
                t.AddRow((i + 1).ToString(), Markup.Escape(r.Label), F(r.At),
                         $"[{dc}]{F(r.Delta)}[/]", F(r.Ws), $"[{mc}]{S(dws)}[/]", F(r.Priv), F(r.Gc));
            }
            AnsiConsole.Write(t);

            double total = _rows.Count > 0 ? _rows[^1].At : 0;
            AnsiConsole.MarkupLine($"[grey]Total: [white]{F(total)} ms[/]   pico WS: [white]{F(_peak)} MB[/][/]");

            string path = Save();
            if (path != null) AnsiConsole.MarkupLine($"[grey]Salvo em:[/] [white]{Markup.Escape(path)}[/]");
            else AnsiConsole.MarkupLine("[yellow]Não consegui gravar o arquivo.[/]");
        }

        // fecha o relatório (1º frame): marca, regrava o arquivo e desliga
        public static void Finish(string label)
        {
            if (!On) return;
            Mark(label);
            Save();
            On = false;
        }

        static string Text()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"SaladXRay startup profile  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"{"#",3}  {"Etapa",-46} {"t(ms)",10} {"d ms",9} {"WS MB",8} {"d WS",8} {"Priv MB",8} {"GC MB",8}");
            for (int i = 0; i < _rows.Count; i++)
            {
                var r = _rows[i];
                double dws = i == 0 ? r.Ws : r.Ws - _rows[i - 1].Ws;
                sb.AppendLine($"{i + 1,3}  {r.Label,-46} {F(r.At),10} {F(r.Delta),9} {F(r.Ws),8} {S(dws),8} {F(r.Priv),8} {F(r.Gc),8}");
            }
            double total = _rows.Count > 0 ? _rows[^1].At : 0;
            sb.AppendLine();
            sb.AppendLine($"Total: {F(total)} ms   pico WS: {F(_peak)} MB");
            return sb.ToString();
        }

        static string Save()
        {
            string text = Text();
            string[] dirs =
            {
                AppContext.BaseDirectory,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SaladXRay")
            };
            foreach (var d in dirs)
            {
                try
                {
                    Directory.CreateDirectory(d);
                    string path = Path.Combine(d, "saladxray-startup.txt");
                    File.WriteAllText(path, text, new UTF8Encoding(false));
                    return path;
                }
                catch { }
            }
            return null;
        }
    }
}