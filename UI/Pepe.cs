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
				.BackgroundColor(SixLabors.ImageSharp.Color.ParseHex("1E1E1E")));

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
