using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using SaladXRayPanel.Models;

namespace SaladXRayPanel
{
    sealed class ConfigData
    {
        public double KwhPriceUsd { get; set; } = 0.16;
        public double PsuEfficiency { get; set; } = 0.88;
        public bool OtherAuto { get; set; } = true;
        public double PowerFixedWatts { get; set; } = 40.0;
        public bool SkipWtPrompt { get; set; }
        public bool SkipPawnIoPrompt { get; set; }
        public Dictionary<string, int[]> Zoom { get; set; } = new();
    }

    static class Config
    {
        const string FileName = "saladxray.json";

        static readonly JsonSerializerOptions Opt = new() { WriteIndented = true };
        static readonly string PrimaryPath = Path.Combine(AppContext.BaseDirectory, FileName);
        static readonly string FallbackPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SaladXRay", FileName);

        public static ConfigData Data { get; private set; } = Load();

        static ConfigData Load()
        {
            foreach (var p in new[] { PrimaryPath, FallbackPath })
            {
                try
                {
                    if (File.Exists(p))
                        return JsonSerializer.Deserialize<ConfigData>(File.ReadAllText(p), Opt) ?? new ConfigData();
                }
                catch { }   // arquivo quebrado: tenta o próximo / usa padrão
            }
            return new ConfigData();
        }

        public static void Save()
        {
            string json = JsonSerializer.Serialize(Data, Opt);
            if (TryWrite(PrimaryPath, json)) return;
            TryWrite(FallbackPath, json);
        }

        static bool TryWrite(string path, string json)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, path, true);   // troca atômica
                return true;
            }
            catch { return false; }
        }

        public static void ResetPrompts()
        {
            Data.SkipWtPrompt = false;
            Data.SkipPawnIoPrompt = false;
            Save();
        }

        // Main: depois que o xrayGraphData existe
        public static void Apply(XRayData d)
        {
            var c = Data;
            if (c.KwhPriceUsd > 0 && c.KwhPriceUsd < 10) d.KwhPriceUsd = c.KwhPriceUsd;
            if (c.PsuEfficiency >= 0.5 && c.PsuEfficiency <= 1.0) d.PsuEfficiency = c.PsuEfficiency;
            if (c.PowerFixedWatts >= 0 && c.PowerFixedWatts <= 5000) d.PowerFixedWatts = c.PowerFixedWatts;
            d.OtherAuto = c.OtherAuto;
        }

        // Depois de qualquer tecla tratada: só grava se algo mudou
        public static void Capture(XRayData d)
        {
            var c = Data;
            if (c.KwhPriceUsd == d.KwhPriceUsd &&
                c.PsuEfficiency == d.PsuEfficiency &&
                c.PowerFixedWatts == d.PowerFixedWatts &&
                c.OtherAuto == d.OtherAuto) return;

            c.KwhPriceUsd = d.KwhPriceUsd;
            c.PsuEfficiency = d.PsuEfficiency;
            c.PowerFixedWatts = d.PowerFixedWatts;
            c.OtherAuto = d.OtherAuto;
            Save();
        }
    }
}
