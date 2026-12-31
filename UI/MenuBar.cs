#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace SaladXRayPanel
{
    public enum MenuScreen { W4, L, Graph, Legacy }

    public static class MenuBar
    {
        public static bool PepeOn = true;
        public static bool Visible = true;
        public static bool HelpOpen;

        static (string Key, string Label, string Help)[] Items(MenuScreen s)
        {
            var list = new List<(string, string, string)> { ("F1", "Help", "Open / close this help") };

            switch (s)
            {
                case MenuScreen.W4:
                    list.AddRange(new[] {
                        ("W", "Wallet", "Cycle wallet screens"),
                        ("L", "L-Screen", "Open the L screen"),
                        ("D", "Demand", "GPU board / demand"),
                        ("M", "Anim", "Animation on / off"),
                        ("I", "Power", "How power usage is calculated"),
                        ("K", "kWh", "kWh price"),
                        ("O", "Other", "Watts used by the rest of the PC"),
                        ("N", "PSU", "PSU efficiency"),
                        ("P", "Predict", "Toggle EST 24H / PREDICTED"),
                        ("V", "Side", "Cycle side panel"),
                        ("E", "Log", "Expand the log"),
                        ("F8", "Pepe:" + (PepeOn ? "on" : "off"), "Show / hide Pepe") });
                    break;

                case MenuScreen.L:
                    list.AddRange(new[] {
                        ("L", "Back", "Leave the L screen"),
                        ("T", "Deck/Color", "Deck grid or color"),
                        ("E", "Log", "Expand the log"),
                        ("S", "SysInfo", "SYSLOG / SYSINFO"),
                        ("R", "Wrn/Err", "Warnings and errors"),
                        ("F", "Filter", "Log filter"),
                        ("D", "Demand", "GPU board / demand"),
                        ("P", "Predict", "Toggle EST 24H / PREDICTED"),
                        ("F5", "Last5", "VM / LAST 5") });
                    break;

                case MenuScreen.Graph:
                    list.AddRange(new[] {
                        ("G", "Back", "Leave the graph screen"),
                        ("L", "L-Screen", "Open the L screen"),
                        ("T", "Color", "Change colors") });
                    break;

                default:
                    list.AddRange(new[] {
                        ("W", "Wallet", "Cycle wallet / graph screens"),
                        ("N", "Demand", "Novatech demand view"),
                        ("E", "Errors", "Recent events / error log"),
                        ("C", "Clear", "Clear error log history"),
                        ("H", "Info", "Dashboard / help screen"),
                        ("G", "Graph", "Graph screen"),
                        ("L", "L-Screen", "Open the L screen"),
                        ("T", "Color", "Change colors") });
                    break;
            }

            list.Add(("Q", "Hide", "Show / hide the menu"));
            list.Add(("Esc", "Quit", "Safely exit SaladXRay"));
            return list.ToArray();
        }

        public static string KeyList(MenuScreen s)
        {
            var rows = Items(s).Select(x => (x.Key, x.Help)).ToList();

            if (s == MenuScreen.W4 || s == MenuScreen.L)
            {
                rows.Add(("+ / -", "Fan speed +5% / -5%"));
                rows.Add(("A", "Fan back to auto"));
            }

            rows.Add(("Ctrl +/-", "Terminal zoom (Windows default)"));

            return string.Join("\n", rows.Select(x =>
                $"[yellow]{Markup.Escape(x.Key.PadRight(9))}[/] {Markup.Escape(x.Help)}"));
        }

        // true = key consumed by the menu
        public static bool HandleKey(ConsoleKeyInfo key, MenuScreen screen)
        {
            if (HelpOpen) { HelpOpen = false; return true; }

            switch (key.Key)
            {
                case ConsoleKey.F1: HelpOpen = true; return true;
                case ConsoleKey.Q: Visible = !Visible; return true;
                case ConsoleKey.F8 when screen == MenuScreen.W4: PepeOn = !PepeOn; return true;
                default: return false;
            }
        }

        public static IRenderable Wrap(IRenderable body, MenuScreen screen) =>
            new Docked(body, screen);

        // screen on top, menu pinned to the last window line
        sealed class Docked : IRenderable
        {
            readonly IRenderable _body;
            readonly MenuScreen _screen;

            public Docked(IRenderable body, MenuScreen screen) { _body = body; _screen = screen; }

            public Measurement Measure(RenderOptions o, int maxWidth) => new Measurement(maxWidth, maxWidth);

            public IEnumerable<Segment> Render(RenderOptions o, int maxWidth)
            {
                int room = Math.Max(1, Console.WindowHeight - 2);   // lines above the menu
                var body = HelpOpen ? Program.RenderHelpScreen(_screen, true) : _body;
                var lines = Segment.SplitLines(body.Render(o, maxWidth).ToList());

                for (int i = 0; i < room; i++)
                {
                    if (i < lines.Count)
                        foreach (var s in lines[i])
                            if (!s.IsLineBreak) yield return s;
                    yield return Segment.LineBreak;
                }

                string bar = Visible
                    ? string.Join(" ", Items(_screen).Select(x =>
                        $"[black on darkcyan]{x.Key}[/][grey85 on black]{x.Label}[/]"))
                    : new string(' ', Math.Max(0, maxWidth - 2)) + "[black on darkcyan]Q[/]";

                var barLines = Segment.SplitLines(((IRenderable)new Markup(bar)).Render(o, 1000).ToList());
                foreach (var s in Segment.Truncate(barLines[0], maxWidth - 1))
                    yield return s;
            }
        }
    }
}
