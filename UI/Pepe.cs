#nullable enable
using System;
using System.Collections.Generic;
using SixLabors.ImageSharp.Processing;
using Spectre.Console;
using Spectre.Console.Rendering;
using Color = Spectre.Console.Color;
using Size = SixLabors.ImageSharp.Size;

namespace SaladXRayPanel;

public enum PepeState
{
    NoWorkload,   // sem workload       -> feelsbad
    ProfitRed,    // profit negativo    -> monka
    ProfitGreen   // profit >= 0        -> feelsgood
}

public static class Pepe
{
    private const int IMG_W = 30;
    private const int IMG_H = 24;
    private const int PANEL_W = 41;

    // fallback: fundo padrão do Windows Terminal (Campbell)
    private static SixLabors.ImageSharp.Color _bg = SixLabors.ImageSharp.Color.ParseHex("0C0C0C");

    // roda antes do Main, sem disputar teclas com o loop de input
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void DetectBackground()
    {
        try
        {
            if (Environment.GetEnvironmentVariable("WT_SESSION") == null ||
                Console.IsInputRedirected || Console.IsOutputRedirected) return;

            Console.Write("\u001b]11;?\u0007");   // OSC 11: qual é a cor de fundo?

            var reply = new System.Text.StringBuilder();
            var timer = System.Diagnostics.Stopwatch.StartNew();

            while (timer.ElapsedMilliseconds < 200)
            {
                if (!Console.KeyAvailable) { System.Threading.Thread.Sleep(5); continue; }
                reply.Append(Console.ReadKey(true).KeyChar);

                var m = System.Text.RegularExpressions.Regex.Match(reply.ToString(),
                    @"rgb:([0-9a-fA-F]{2})[0-9a-fA-F]*/([0-9a-fA-F]{2})[0-9a-fA-F]*/([0-9a-fA-F]{2})[0-9a-fA-F]*(\u0007|\u001b\\)");
                if (!m.Success) continue;

                _bg = SixLabors.ImageSharp.Color.FromRgb(
                    Convert.ToByte(m.Groups[1].Value, 16),
                    Convert.ToByte(m.Groups[2].Value, 16),
                    Convert.ToByte(m.Groups[3].Value, 16));
                return;
            }
        }
        catch { }   // sem resposta: fica o fallback
    }


    private static readonly Dictionary<PepeState, (string File, string Title, Color Color)> Map = new()
    {
        [PepeState.NoWorkload]  = ("feelsbad.png",  "FEELS BAD",  Color.DeepSkyBlue1),
        [PepeState.ProfitRed]   = ("monka.png",     "MONKA",      Color.Red),
        [PepeState.ProfitGreen] = ("feelsgood.png", "FEELS GOOD", Color.Green),
    };

    private static readonly Dictionary<PepeState, IRenderable> Cache = new();

    public static PepeState Resolve(bool hasWorkload, double profit)
        => !hasWorkload ? PepeState.NoWorkload
         : profit < 0   ? PepeState.ProfitRed
                        : PepeState.ProfitGreen;

    private static CanvasImage? LoadPepe(string file)
    {
        using var s = typeof(Pepe).Assembly.GetManifestResourceStream("Pepes." + file);
        return s == null ? null : new CanvasImage(s);
    }

    public static IRenderable Build(PepeState state)
    {
        var file = Map[state].File;

        if (!Cache.TryGetValue(state, out var body))
        {
            var img = LoadPepe(file);

            if (img != null)
            {
                img.Mutate(x => x
				.Resize(new ResizeOptions
				{
					Size = new Size(IMG_W, IMG_H),
					Mode = ResizeMode.Stretch,
					Sampler = KnownResamplers.Bicubic
				})
				.Opacity(0.55f)
				.BackgroundColor(_bg));

                img.MaxWidth = IMG_W;
                img.Resampler = KnownResamplers.Bicubic;
                body = img;
            }
            else
            {
                body = new Markup($"[grey]{Markup.Escape(file)}\nnao encontrado[/]");
            }

            Cache[state] = body;
        }

var box = new Grid();
box.AddColumn(new GridColumn().NoWrap().Width(PANEL_W - 2).Padding(0, 0, 0, 0));
box.AddRow(body);
return new Padder(box, new Padding(1, 1, 1, 1));
    }
}
