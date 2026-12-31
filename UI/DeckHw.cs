using System;
using System.Globalization;
using SaladXRayPanel.Services;

namespace SaladXRayPanel
{
    // Um campo do painel: rótulo, valor já formatado e % (0-100) para barra; null = sem barra
    // Label2/Value2 preenchidos = a linha mostra 2 campos lado a lado
    public readonly record struct DeckField(string Label, string Value, float? Pct = null, string Label2 = null, string Value2 = null);

    // Preenchido pelo Program: DeckHw.Source = hwSvc;
    static class DeckHw
    {
        public static HardwareService Source;

        static readonly CultureInfo CI = CultureInfo.InvariantCulture;

        static string F(float? v, string fmt, string suf = "") => v.HasValue ? v.Value.ToString(fmt, CI) + suf : "--";
        static string G(double? v, string fmt, string suf = "") => v.HasValue ? v.Value.ToString(fmt, CI) + suf : "--";

        static string Rate(float? bps)
        {
            if (!bps.HasValue) return "--";
            double b = bps.Value;
            return b >= 1048576 ? (b / 1048576).ToString("0.0", CI) + " MB/s" : (b / 1024).ToString("0", CI) + " KB/s";
        }

        static string Pair(float? used, float? total, string fmt = "0.0") =>
            F(used, fmt) + "/" + F(total, "0") + "G";

        static float? Pct(float? used, float? total) =>
            used.HasValue && total.HasValue && total.Value > 0 ? used.Value / total.Value * 100f : null;

        // ---------------- PROCESSADOR ----------------
        public static DeckField[] Cpu(HardwareService h) => new[]
        {
            new DeckField("MODEL",  h.CpuName ?? (h.CpuNeedsAdmin ? "needs admin" : "--")),
            new DeckField("LOAD",   F(h.CpuLoad, "0", "%"), h.CpuLoad),
            new DeckField("TEMP",   F(h.CpuTemp, "0", "°C"), null, "PKG", F(h.CpuTempPkg, "0", "°C")),
            new DeckField("POWER",  F(h.CpuPower, "0", " W"), null, "CORES W", F(h.CpuCoresPower, "0", " W")),
            new DeckField("CLOCK",  F(h.CpuClockGhz, "0.00", " GHz"), null, "BASE", G(h.CpuBaseGhz, "0.00", " GHz")),
            new DeckField("VT",     h.VtEnabled switch { true => "ON", false => "OFF", _ => "N/A" }),
        };

        // ---------------- REDE ----------------
        public static DeckField[] Net(HardwareService h) => new[]
        {
            new DeckField("KIND",    h.NetKind ?? "--"),
            new DeckField("ADAPTER", h.NetAdapter ?? "--"),
            new DeckField("UP",      Rate(h.NetUpBps)),
            new DeckField("DOWN",    Rate(h.NetDownBps)),
            new DeckField("UTIL",    F(h.NetUtil, "0", "%"), h.NetUtil),
        };

        // ---------------- DISCO (1º storage) ----------------
        public static DeckField[] Disk(HardwareService h)
        {
            var d = h.Storages.Count > 0 ? h.Storages[0] : null;
            float? free = d?.UsedPct.HasValue == true ? 100f - d.UsedPct.Value : null;
            return new[]
            {
                new DeckField("MODEL", d?.Name ?? "--"),
                new DeckField("ACT",   F(d?.ActivityPct, "0", "%"), d?.ActivityPct),
                new DeckField("FREE",  F(free, "0", "%"), null, "USED", F(d?.UsedPct, "0", "%")),
                new DeckField("TEMP",  F(d?.Temp, "0", "°C")),
                new DeckField("LIFE",  F(d?.LifePct, "0", "%"), null, "WRITTEN",
                    d?.WrittenGb is float w ? (w >= 1024 ? (w / 1024f).ToString("0.0", CI) + " TB" : w.ToString("0", CI) + " GB") : "--"),
                new DeckField("READ",  Rate(d?.ReadBps), null, "WRITE", Rate(d?.WriteBps)),
            };
        }

        // ---------------- MEMÓRIA ----------------
        public static DeckField[] Mem(HardwareService h) => new[]
        {
            new DeckField("RAM",      Pair(h.RamUsedGb, h.RamTotalGb), h.RamLoad),
            new DeckField("VIRTUAL",  Pair(h.VirtUsedGb, h.VirtTotalGb), Pct(h.VirtUsedGb, h.VirtTotalGb)),
            new DeckField("PAGEFILE", Pair(h.PageUsedGb, h.PageTotalGb), Pct(h.PageUsedGb, h.PageTotalGb)),
            new DeckField("DIMM POWER", F(h.MemPower, "0.0", " W")),
            new DeckField("DIMM VOLT",  F(h.MemVolt, "0.00", " V")),
        };
    }
}
