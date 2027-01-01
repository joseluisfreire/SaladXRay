using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Spectre.Console;

namespace SaladXRayPanel
{
    static class Bootstrap
    {
        static string WtPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WindowsApps", "wt.exe");

        internal static bool HasWt => File.Exists(WtPath);

        static string PawnLib => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "PawnIO", "PawnIOLib.dll");

        // true = já relançou no wt, o Main deve dar return
        public static bool Run(string[] args)
        {
            if (args.Contains("--reset-prompts")) Config.ResetPrompts();

            if (Environment.GetEnvironmentVariable("WT_SESSION") == null && !args.Contains("--in-wt"))
            {
                if (!File.Exists(WtPath) && !Config.Data.SkipWtPrompt)
                {
                    Header();
                    string body =
                        "[white]SaladXRay looks best inside [bold]Windows Terminal[/], Microsoft's official terminal app.[/]\n" +
                        "[grey]Without it the panel still runs, but in the old console with fewer colors and symbols.[/]\n\n" +
                        "[grey70]What happens if you press [[Y]]:[/]\n" +
                        "[grey]  • SaladXRay asks winget to install the official package [/][white]Microsoft.WindowsTerminal[/]\n" +
                        "[grey]  • Nothing else is installed or changed[/]\n\n" +
                        "[grey70]Project:[/] " + Link("https://github.com/microsoft/terminal");

                    if (Ask("WINDOWS TERMINAL", body, out bool never))
                        Winget("Microsoft.WindowsTerminal");
                    else if (never)
                    {
                        Config.Data.SkipWtPrompt = true;
                        Config.Save();
                    }
                }

                if (File.Exists(WtPath) && Relaunch(args))
                    return true;
                // sem wt: segue no console atual
            }

            CheckPawnIO();
            return false;
        }

        static bool Relaunch(string[] args)
        {
            try
            {
                var exe = Environment.ProcessPath!;
                var dir = AppContext.BaseDirectory.TrimEnd('\\');
                var extra = string.Concat(args.Where(a => a != "--in-wt").Select(a => $" \"{a}\""));
                Process.Start(new ProcessStartInfo(WtPath, $"-d \"{dir}\" \"{exe}\" --in-wt{extra}") { UseShellExecute = true });
                return true;
            }
            catch { return false; }
        }

        static void CheckPawnIO()
        {
            if (File.Exists(PawnLib) || Config.Data.SkipPawnIoPrompt) return;

            Header();
            string body =
                "[white][bold]PawnIO[/] is a small open-source driver made by [bold]namazso[/].[/]\n" +
                "[grey]It lets SaladXRay read the CPU power sensors (Watts), the same way tools like LibreHardwareMonitor do.[/]\n\n" +
                "[yellow]Without it:[/] [grey]everything works, only the CPU Watts reading is disabled.[/]\n\n" +
                "[grey70]What happens if you press [[Y]]:[/]\n" +
                "[grey]  • SaladXRay asks winget to install the official package [/][white]namazso.PawnIO[/]\n" +
                "[grey]  • Nothing else is installed or changed[/]\n" +
                "[grey]  • You can remove it any time:[/] [white]winget uninstall -e --id namazso.PawnIO[/]\n\n" +
                "[grey70]Official project:[/]\n" +
                "  " + Link("https://pawnio.eu") + "\n" +
                "  " + Link("https://github.com/namazso/PawnIO");

            if (Ask("CPU POWER DRIVER (OPTIONAL)", body, out bool never))
            {
                if (Winget("namazso.PawnIO"))
                    AnsiConsole.MarkupLine("[springgreen2]PawnIO installed.[/] [grey]If CPU Watts stay empty, restart SaladXRay.[/]");
            }
            else
            {
                if (never)
                {
                    Config.Data.SkipPawnIoPrompt = true;
                    Config.Save();
                    AnsiConsole.MarkupLine("[grey]Won't ask again. CPU Watts disabled. (run with [white]--reset-prompts[/] to undo)[/]");
                }
                else AnsiConsole.MarkupLine("[grey]Ignored. CPU Watts disabled for this session.[/]");
            }
        }

        static string Link(string url) => $"[deepskyblue1 underline link={url}]{url}[/]";

        static void Header()
        {
            AnsiConsole.Clear();
            if (AnsiConsole.Profile.Width >= 75)
                AnsiConsole.Write(new FigletText("SaladXRay").Color(Color.SpringGreen2));
            else
                AnsiConsole.MarkupLine("[bold springgreen2]SALAD  X-RAY[/]");
            AnsiConsole.MarkupLine("[grey]Salad workload, power and hardware monitor[/]\n");
        }

        static bool Ask(string title, string body, out bool never)
        {
            never = false;

            AnsiConsole.Write(new Panel(new Markup(body))
            {
                Header = new PanelHeader($"[springgreen2] {title} [/]", Justify.Left),
                Border = BoxBorder.Rounded,
                BorderStyle = new Style(Color.Green),
                Padding = new Padding(2, 1, 2, 1)
            });

            AnsiConsole.MarkupLine("[grey]Ctrl+click a link to open it in your browser.[/]\n");
            AnsiConsole.Markup("[springgreen2][[Y]][/] install   [grey70][[N]][/] not now   [grey70][[D]][/] don't ask again: ");

            while (true)
            {
                var k = Console.ReadKey(true).Key;
                if (k == ConsoleKey.Y) { AnsiConsole.MarkupLine("[springgreen2]Y[/]\n"); return true; }
                if (k == ConsoleKey.N) { AnsiConsole.MarkupLine("N\n"); return false; }
                if (k == ConsoleKey.D) { AnsiConsole.MarkupLine("D\n"); never = true; return false; }
            }
        }

        static bool Winget(string id)
        {
            try
            {
                AnsiConsole.Write(new Rule($"[grey]winget install {id}[/]").LeftJustified());
                var p = Process.Start(new ProcessStartInfo("winget",
                    $"install -e --id {id} --accept-package-agreements --accept-source-agreements")
                { UseShellExecute = false });
                p!.WaitForExit();
                if (p.ExitCode == 0) return true;
                AnsiConsole.MarkupLine($"[yellow]winget failed (code {p.ExitCode}). Continuing without it.[/]");
            }
            catch (Win32Exception)
            {
                AnsiConsole.MarkupLine("[yellow]winget not found (install 'App Installer' from the Microsoft Store). Continuing without it.[/]");
            }
            Thread.Sleep(2500);
            return false;
        }
    }
}
