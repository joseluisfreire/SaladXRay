using System;
using System.Collections.Generic;

namespace SaladXRayPanel.Models
{
    public class XRayData
    {
        public DateTime AppStartTime { get; set; } = DateTime.Now;
        public int PulseElapsedSeconds { get; set; } = 0;
		public List<(DateTime Timestamp, double Value)> Last5MinPulseBuffer { get; set; } = new();
        public List<(DateTime Timestamp, double Value)> EarningHistoryPoints { get; set; } = new();
		
		public double CurrentBalance { get; set; } = 0.0;
		public double ProjectedDailyRate { get; set; } = 0.0;
		public double CurrentEarningRateHour { get; set; } = 0.0;   // CER, $/h
		public double EstNextHour => ProjectedDailyRate / 24.0;   // $/h projetado

		//power
		public List<(DateTime Timestamp, double Cpu, double Gpu)> PowerBuffer { get; set; } = new();

		// Estimativa do "restante" (placa, RAM, SSD, fans) e perda da fonte
		public bool OtherAuto { get; set; } = true;       // true = valor vem do HardwareService
		public string OtherDetail { get; set; } = "";     // texto do detalhamento (tela de ajuda)
		public double PowerFixedWatts { get; set; } = 40.0;
		public double PsuEfficiency   { get; set; } = 0.88;
		public double KwhPriceUsd     { get; set; } = 0.16;   // R$ 0,90 ÷ cotação do dólar

		
        // Teto/piso de ganho por hora, vindo das duas APIs (oficial Salad + paralela Novatech)
        public double OfficialAvgRateHour { get; set; } = 0.0;
        public double OfficialMaxRateHour { get; set; } = 0.0;
        public double OfficialMinRateHour { get; set; } = 0.0;
        public double OfficialTop25RateHour { get; set; } = 0.0;
        public double NovaMinRateHour { get; set; } = 0.0;
        public double NovaMaxRateHour { get; set; } = 0.0;
        public bool HasOfficialRate { get; set; } = false;
        public bool HasNovaRate { get; set; } = false;
		//demand bar
		public double SaladNetUtil { get; set; } = 0.0;   // 0..100
		public double NovaNetUtil  { get; set; } = 0.0;   // 0..100
		public string SaladTier { get; set; } = "";
		public string NovaTier  { get; set; } = "";
    }
}
