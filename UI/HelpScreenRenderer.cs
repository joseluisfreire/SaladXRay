#nullable disable
#pragma warning disable CA1416

using System;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace SaladXRayPanel
{
    partial class Program
    {
        internal static IRenderable RenderHelpScreen(MenuScreen screen = MenuScreen.Legacy, bool overlay = false)
        {
            var helpGrid = new Grid().Expand();
            helpGrid.AddColumn(new GridColumn());

            // logo only on tall windows, so the help fits
            if (Console.WindowHeight >= 50)
            {
                var fontToUse = Program.GetFont("drpepper") ?? FigletFont.Default;
                var logo = new FigletText(fontToUse, "Salad XRay").Color(Color.SpringGreen3);
                helpGrid.AddRow(new Align(logo, HorizontalAlignment.Center));
            }

            var helpPanel = new Panel(new Markup(MenuBar.KeyList(screen)))
                .Header("[white bold] HELP & CONTROLS [/]", Justify.Left)
                .BorderColor(Color.Green)
                .Padding(2, 0, 2, 0);

            helpGrid.AddRow(new Align(helpPanel, HorizontalAlignment.Center));

            string warningIcon = AdaptIcon("⚠️");
            var supportText = new Markup(
                $"[bold yellow]{warningIcon} Don't Panic Over Isolated Errors & Red Logs![/]\n" +
                "Containers, distributed networks, and WSL constantly produce transient warnings. " +
                "Seeing an [red][[ERR]][/] line in X-Ray does [italic]not[/] necessarily mean your node is broken " +
                "or that you stopped earning.\n\n" +
                "Before interrupting any process, [bold yellow]be patient[/] and allow workloads to stabilize before making hasty decisions. " +
                "Always check your settings whenever possible: if a clean reinstall is performed (uninstall, reboot, and reinstall) " +
                "instead of a direct in-place update, the Salad app resets back to its default settings and everything must be configured again. " +
                "Keep these details in mind before seeking support.\n\n" +
                "[bold cyan]1. Explore the Official Troubleshooting Hub First:[/]\n" +
                "Only if you have already tried everything and still feel something is wrong, head to the official support website and check the [yellow]Troubleshooting[/] section:\n" +
                "   [link=https://support.salad.com]https://support.salad.com[/]\n" +
                "It is very likely you will solve the issue entirely on your own thanks to the excellent guides and tutorials available there.\n\n" +
                "[bold cyan]2. Opening a Support Ticket (Last Resort):[/]\n" +
                "Only open a support ticket as a last resort after trying the troubleshooting guides."
            );

            var supportPanel = new Panel(supportText)
                .Header("[white bold] TROUBLESHOOTING & SUPPORT GUIDELINES [/]", Justify.Left)
                .BorderColor(Color.DarkOrange)
                .Padding(2, 0, 2, 0);

            helpGrid.AddRow(supportPanel);
			
			var donate = new Markup(
    $"\n{AdaptIcon("🍔")} [bold yellow]Enjoying X-Ray? Buy me a Big Mac:[/] " +
    "[link=https://github.com/joseluisfreire/saladxray]https://github.com/joseluisfreire/saladxray[/]");

helpGrid.AddRow(new Align(donate, HorizontalAlignment.Center));


            var navInstruction = new Markup(overlay
                ? "[grey50]Press any key to close[/]"
                : "[blink red][[H]][/] Back to Dashboard");
            helpGrid.AddRow(new Align(navInstruction, HorizontalAlignment.Center));

            return helpGrid;
        }
    }
}
