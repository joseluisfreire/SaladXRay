#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace SaladXRayPanel
{
    public enum MenuScreen { W4, L, Graph, Legacy }

        static class ZoomFit
    {
        [DllImport("user32.dll")]
        static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        const byte CTRL = 0x11, PLUS = 0xBB, MINUS = 0xBD;
                public static void Save(MenuScreen screen)
        {
            Config.Data.Zoom ??= new();
            Config.Data.Zoom[screen.ToString()] = new[] { Console.WindowWidth, Console.WindowHeight };
            Config.Save();
        }

        public static void Run(MenuScreen screen)
        {
            int[] z = null;
            Config.Data.Zoom?.TryGetValue(screen.ToString(), out z);
            z ??= screen switch
            {
                MenuScreen.W4     => new[] { 205, 49 },
                MenuScreen.L      => new[] { 240, 57 },
                MenuScreen.Legacy => new[] { 180, 46 },
                _                 => null   // Graph: só depois de um Shift+Z
            };
            if (z is not { Length: 2 }) return;
            var (w, h) = (z[0], z[1]);


            bool Fits() => Console.WindowWidth >= w && Console.WindowHeight >= h;

            // aproxima enquanto couber
            for (int i = 0; i < 20 && Fits() && Step(PLUS); i++) { }
            // afasta até caber (também desfaz o passo que passou do ponto)
            for (int i = 0; i < 20 && !Fits() && Step(MINUS); i++) { }
        }

        // false = o zoom não mudou a grade (limite atingido ou terminal sem suporte)
        static bool Step(byte key)
        {
            var before = (Console.WindowWidth, Console.WindowHeight);
            keybd_event(CTRL, 0, 0, UIntPtr.Zero);
            keybd_event(key, 0, 0, UIntPtr.Zero);
            keybd_event(key, 0, 2, UIntPtr.Zero);
            keybd_event(CTRL, 0, 2, UIntPtr.Zero);
            Thread.Sleep(150);
            return before != (Console.WindowWidth, Console.WindowHeight);
        }
    }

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
                        ("L", "Legacy", "Back to the legacy screen"),
                        ("D", "Demand", "GPU board / demand"),
                        ("M", "Anim", "Animation on / off"),
                        ("I", "Power", "How power usage is calculated"),
                        ("K", "kWh", "kWh price"),
                        ("O", "Other", "Watts used by the rest of the PC"),
                        ("N", "PSU", "PSU efficiency"),
                        ("P", "Predict", "Toggle EST 24H / PREDICTED"),
                        ("F5", "Side", "Cycle side panel"),
                        ("E", "Log", "Expand the log"),
                        ("F8", "Pepe:" + (PepeOn ? "on" : "off"), "Show / hide Pepe") });
                    break;

                case MenuScreen.L:
                    list.AddRange(new[] {
                        ("L", "Layout", "Power Panel layout"),
                        ("T", "Deck/Color", "Deck grid or color"),
                        ("E", "Log", "Expand the log"),
                        ("S", "SysInfo", "SYSLOG / SYSINFO"),
                        ("R", "Wrln/Err", "Warnings and errors"),
                        ("F", "Filter", "Log filter"),
                        ("D", "Demand", "GPU board / demand"),
                        ("P", "Predict", "Toggle EST 24H / PREDICTED"),
                        ("F5", "Workload History", "VM / Workload History") });
                    break;

                case MenuScreen.Graph:
                    list.AddRange(new[] {
                        ("G", "Back", "Leave the graph screen"),
                        ("L", "Layout", "Open the L layout"),
                        ("T", "Color", "Change colors") });
                    break;

                default:
                    list.AddRange(new[] {
                        ("W", "Wallet", "Cycle wallet / graph screens"),
                        ("N", "Demand", "Novatech demand view"),
                        ("E", "Errors", "Recent events / error log"),
                        ("C", "Clear", "Clear error log history"),
                        ("G", "Graph", "Graph screen"),
                        ("L", "Layout", "Open the new Layout"),
                        ("T", "Color", "Change colors") });
					if (Program.WalletScreenIndex == 3)
                        list.Add(("F5", "Workload History", "Pulse / Workload History"));
                    break;
            }


            list.Add(("Z", "Fit", "Fit zoom to window (Shift+Z saves current size)"));
            list.Add(("H", "Hide", "Show / hide the menu"));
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
                case ConsoleKey.Z:
                    if ((key.Modifiers & ConsoleModifiers.Shift) != 0) ZoomFit.Save(screen);
                    else ZoomFit.Run(screen);
                    return true;

                case ConsoleKey.H: Visible = !Visible; return true;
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
                    : new string(' ', Math.Max(0, maxWidth - 2)) + "[black on darkcyan]H[/]";

                var barLines = Segment.SplitLines(((IRenderable)new Markup(bar)).Render(o, 1000).ToList());
                foreach (var s in Segment.Truncate(barLines[0], maxWidth - 1))
                    yield return s;
            }
        }
    }
}
