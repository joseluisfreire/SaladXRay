using System.Globalization;
using System.Security.Principal;
using LibreHardwareMonitor.Hardware;
using System.Net.NetworkInformation;

namespace SaladXRayPanel.Services
{
	public sealed record StorageInfo(
		string Name, float? Temp, float? LifePct,
		float? ReadBps, float? WriteBps, float? WrittenGb, float? UsedPct,
		float? ActivityPct);

    public sealed class HardwareService : IDisposable
    {
        // Testar uma flag por vez e medir MemInfo() antes/depois do Open()
        private const bool EnableMotherboard = true;
        private const bool EnableMemory = true;   // RAM total não exige admin; DIMM (SPD/PMIC) exige PawnIO
        private const bool EnableStorage = true;  // exige admin
        private const bool EnableNetwork = true;

        private Computer? _pc;
        private IHardware? _gpu;
        private ISensor? _fanCtl;
        private float? _fanManual;
        private IHardware? _cpu;
        private IHardware? _mb;
        private IHardware? _ramTotal;
        private List<IHardware> _dimms = new();
        private List<IHardware> _storage = new();
        private List<IHardware> _net = new();
        private DateTime _lastRead = DateTime.MinValue;

        public static bool IsAdmin { get; } = CheckAdmin();

        public string? GpuName { get; private set; }
        public float? GpuTemp { get; private set; }
        public float? GpuPower { get; private set; }      // GPU Package
        public float? GpuBoardPower { get; private set; } // GPU Board Power
        public float? GpuLoad { get; private set; }
        public float? GpuVolt { get; private set; }
        public float? GpuCoreClock { get; private set; }   // MHz
        public float? GpuMemClock { get; private set; }    // MHz
        public float? GpuVramUsedGb { get; private set; }
        public float? GpuVramTotalGb { get; private set; }
        public float? GpuFan { get; private set; }        // %
		

        public string? CpuName { get; private set; }
        public float? CpuTemp { get; private set; }       // Core Max (fallback Package)
        public float? CpuTempPkg { get; private set; }
        public float? CpuPower { get; private set; }      // Package
        public float? CpuCoresPower { get; private set; }
        public float? CpuLoad { get; private set; }

        public string? MbName { get; private set; }
        public float? MbTemp { get; private set; }
        public float? MbVcore { get; private set; }
        public float? MbCpuFanRpm { get; private set; }

        // RAM (sempre disponível)
        public float? RamUsedGb { get; private set; }
        public float? RamTotalGb { get; private set; }
        public float? RamLoad { get; private set; }
        public float? VirtUsedGb { get; private set; }
        public float? VirtTotalGb { get; private set; }
		public float? PageUsedGb { get; private set; }    // pagefile em uso
		public float? PageTotalGb { get; private set; }   // pagefile alocado

        // DIMM (só se a LHM expuser: temperatura via SPD, watts/volts via PMIC)
        public float? MemTemp { get; private set; }       // maior temperatura entre os pentes
        public float? MemPower { get; private set; }      // soma de todos os sensores Power dos pentes
        public float? MemVolt { get; private set; }

        public IReadOnlyList<StorageInfo> Storages { get; private set; } = Array.Empty<StorageInfo>();

        // Rede: adaptador com mais tráfego acumulado (ignora virtuais pouco usados)
        public string? NetName { get; private set; }
        public float? NetUpBps { get; private set; }      // bytes/s
        public float? NetDownBps { get; private set; }    // bytes/s
        public float? NetUtil { get; private set; }       // %
        public float? NetTotalUpGb { get; private set; }
        public float? NetTotalDownGb { get; private set; }
        public string? NetAdapter;   // descrição do adaptador (ex.: "Intel(R) Wi-Fi 6 AX201")
        public string? NetKind;      // "WIFI" | "LAN" | null

        // CPU, placa-mãe e storage só abrem com admin
        public bool CpuNeedsAdmin => !IsAdmin;

        // ===================== OTHER (estimativa automática) =====================
        public float OtherAutoWatts { get; private set; } = 35f;   // padrão se nada for detectado
        public string OtherDetail { get; private set; } = "";      // ex.: "20 board + 5 RAM(2) + ... = 38 W"

        private int _ramModules, _nvme, _ssd, _hdd;
        private bool _ddr5;

        // Chipsets que definem a classe da placa (comparação por trecho do nome, sem caixa)
        private static readonly string[] BoardTop =
        {
            "X870", "X670", "X570", "Z890", "Z790", "Z690", "X299", "X399", "TRX40", "WRX80"
        };
        private static readonly string[] BoardBasic =
        {
            "H610", "H510", "H410", "H310", "H110", "H81", "A620", "A520", "A320", "A420", "A68"
        };

        private static bool HasAny(string? s, string[] keys) =>
            s != null && keys.Any(k => s.Contains(k, StringComparison.OrdinalIgnoreCase));

        private float BoardWatts(out string cls)
        {
            if (HasAny(MbName, BoardTop)) { cls = "top"; return 30f; }
            if (HasAny(MbName, BoardBasic)) { cls = "basic"; return 15f; }
            cls = "mid"; return 20f;   // também é o valor sem admin / sem nome
        }

        // Roda 1x no Open(): o que não muda durante a execução
        private void DetectStatic()
        {
            _ramModules = _nvme = _ssd = _hdd = 0;
            _ddr5 = false;

            // RAM: nº de pentes e DDR5 (SMBIOSMemoryType 34)
            try
            {
                using var s = new System.Management.ManagementObjectSearcher(
                    "SELECT SMBIOSMemoryType FROM Win32_PhysicalMemory");
                foreach (System.Management.ManagementObject o in s.Get())
                    using (o)
                    {
                        _ramModules++;
                        if (Convert.ToInt32(o["SMBIOSMemoryType"] ?? 0) == 34) _ddr5 = true;
                    }
            }
            catch { _ramModules = 0; }

            // Discos: BusType 17 = NVMe, MediaType 3 = HDD, 4 = SSD (USB e virtuais ficam de fora)
            try
            {
                using var s = new System.Management.ManagementObjectSearcher(
                    @"root\Microsoft\Windows\Storage",
                    "SELECT MediaType, BusType FROM MSFT_PhysicalDisk");
                foreach (System.Management.ManagementObject o in s.Get())
                    using (o)
                    {
                        int bus = Convert.ToInt32(o["BusType"] ?? 0);
                        int media = Convert.ToInt32(o["MediaType"] ?? 0);
                        if (bus == 7 || bus == 15 || bus == 16) continue;
                        if (bus == 17) _nvme++;
                        else if (media == 3) _hdd++;
                        else _ssd++;   // SSD ou tipo não informado
                    }
            }
            catch { _nvme = _ssd = _hdd = 0; }
        }

        // Ventoinhas ligadas na placa: sensor Fan com RPM > 0 (porta vazia lê 0 e não conta)
        private int CountFans() =>
            _mb == null ? 0
            : Flat(_mb).SelectMany(h => h.Sensors)
                       .Count(s => s.SensorType == SensorType.Fan && Valid(s));

        // Barato: pode rodar a cada Poll (fans e Wi-Fi só aparecem depois da primeira leitura)
        private void EstimateOther()
        {
            try
            {
                float board = BoardWatts(out _);
                int fans = CountFans();
                bool wifi = NetKind == "WIFI";
                float ramW = _ramModules * (_ddr5 ? 3f : 2.5f);
                float total = board + ramW + 3f * _nvme + 2f * _ssd + 6f * _hdd + 2f * fans + 4f + (wifi ? 1f : 0f);

                bool nothing = _ramModules == 0 && _nvme + _ssd + _hdd == 0 && fans == 0;
                if (nothing)
                {
                    OtherAutoWatts = 35f;
                    OtherDetail = "nothing detected, default 35 W";
                    return;
                }

                var parts = new List<string> { $"{board:0} board" };
                if (_ramModules > 0) parts.Add($"{ramW.ToString("0.#", CultureInfo.InvariantCulture)} RAM({_ramModules})");
                if (_nvme > 0) parts.Add($"{3 * _nvme} NVMe({_nvme})");
                if (_ssd > 0) parts.Add($"{2 * _ssd} SSD({_ssd})");
                if (_hdd > 0) parts.Add($"{6 * _hdd} HDD({_hdd})");
                if (fans > 0) parts.Add($"{2 * fans} fans({fans})");
                if (wifi) parts.Add("1 WiFi");
                parts.Add("4 misc");

                OtherAutoWatts = total;
                OtherDetail = string.Join(" + ", parts) + $" = {total:0} W";
            }
            catch
            {
                OtherAutoWatts = 35f;
                OtherDetail = "detection failed, default 35 W";
            }
        }

        public string Open()
        {
            _pc = new Computer
            {
                IsGpuEnabled = true,
                IsCpuEnabled = IsAdmin,
                IsMotherboardEnabled = IsAdmin && EnableMotherboard,
                IsMemoryEnabled = EnableMemory,
                IsStorageEnabled = IsAdmin && EnableStorage,
                IsNetworkEnabled = EnableNetwork,
            };
            try { _pc.Open(); }
            catch (Exception ex)
            {
                try { _pc.Close(); } catch { }
                _pc = null;
                return $"HW falhou: {ex.GetType().Name}: {ex.Message}";
            }

            _gpu = _pc.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.GpuNvidia)
                ?? _pc.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.GpuAmd && IsAmdDiscrete(h.Name));
            GpuName = _gpu?.Name;
            _fanCtl = _gpu?.Sensors.FirstOrDefault(s =>
                s.SensorType == SensorType.Control
                && s.Control != null
                && s.Name.Contains("Fan", StringComparison.OrdinalIgnoreCase));
            try { _fanCtl?.Control?.SetDefault(); } catch { }   // solta fan preso por sessão anterior

            _cpu = IsAdmin ? _pc.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu) : null;
            CpuName = _cpu?.Name;
            LoadCpuStatic();

            _mb = IsAdmin && EnableMotherboard
                ? _pc.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Motherboard) : null;
            MbName = _mb?.Name;

            var mem = EnableMemory
                ? _pc.Hardware.Where(h => h.HardwareType == HardwareType.Memory).ToList()
                : new List<IHardware>();
            _dimms = mem.Where(IsDimm).ToList();
            _ramTotal = mem.FirstOrDefault(h => !IsDimm(h));

            _storage = IsAdmin && EnableStorage
                ? _pc.Hardware.Where(h => h.HardwareType == HardwareType.Storage).ToList()
                : new List<IHardware>();

            _net = EnableNetwork
                ? _pc.Hardware.Where(h => h.HardwareType == HardwareType.Network).ToList()
                : new List<IHardware>();

            DetectStatic();

            var all = string.Join(" | ", _pc.Hardware.Select(h => $"{h.HardwareType}:{h.Name}"));
            try
            {
                var roots = new List<IHardware>();
                if (_gpu != null) roots.Add(_gpu);
                if (_cpu != null) roots.Add(_cpu);
                if (_mb != null) roots.Add(_mb);
                if (_ramTotal != null) roots.Add(_ramTotal);
                roots.AddRange(_dimms);
                roots.AddRange(_storage);
                roots.AddRange(_net);

                foreach (var r in roots)
                    foreach (var h in Flat(r))
                    {
                        h.Update();
                        all += $"\n[{h.HardwareType}:{h.Name}] " + string.Join(", ",
                            h.Sensors.Select(s => $"{s.SensorType}/{s.Name}={s.Value}"));
                    }
            }
            catch { }

            EstimateOther();   // depois do Update acima: os fans já têm leitura
            return $"HW detectado: {all} => gpu={GpuName ?? "nenhuma"} cpu={CpuName ?? (IsAdmin ? "nenhuma" : "sem admin")} mb={MbName ?? "nenhuma"} ram={(_ramTotal != null ? "ok" : "nenhuma")} dimms={_dimms.Count} disks={_storage.Count} nets={_net.Count} other={OtherDetail}";
        }

        // Lista sensores Power (todos) e Temperature/Voltage dos DIMMs. Chamar 1x após Open().
        public string DumpSensors()
        {
            if (_pc == null) return "HW: sem Computer";
            var sb = new System.Text.StringBuilder();
            void Walk(IHardware h)
            {
                try { h.Update(); } catch { }
                bool dimm = h.HardwareType == HardwareType.Memory && IsDimm(h);
                foreach (var s in h.Sensors)
                {
                    if (s.SensorType == SensorType.Power
                        || (dimm && (s.SensorType == SensorType.Temperature || s.SensorType == SensorType.Voltage)))
                        sb.Append($"\n  [{h.HardwareType}] {h.Name} / {s.SensorType} / {s.Name} = {s.Value?.ToString("0.0") ?? "null"}");
                }
                foreach (var sub in h.SubHardware) Walk(sub);
            }
            foreach (var h in _pc.Hardware) Walk(h);
            return "HW sensores:" + sb;
        }

        // Chamar a cada 5-10 s, nunca por quadro
		readonly object _hwLock = new();

		public bool Poll()
		{
			try { lock (_hwLock) return PollCore(); } catch { return false; }
		}

        private bool PollCore()
        {
            if ((DateTime.Now - _lastRead).TotalSeconds < 5) return false;
            _lastRead = DateTime.Now;

            if (_gpu != null)
            {
                _gpu.Update();
                GpuTemp = Pick(_gpu, SensorType.Temperature, "GPU Core", "GPU Hot Spot");
                GpuPower = Power(Pick(_gpu, SensorType.Power, "GPU Package", "GPU Power", "GPU Core"));
                GpuBoardPower = Power(Find(_gpu, SensorType.Power, "Board"));
                GpuLoad = Pick(_gpu, SensorType.Load, "GPU Core");
                GpuVolt = Find(_gpu, SensorType.Voltage, "Core");
                GpuCoreClock = Exact(_gpu, SensorType.Clock, "GPU Core") ?? Find(_gpu, SensorType.Clock, "Core");
                GpuMemClock  = Exact(_gpu, SensorType.Clock, "GPU Memory") ?? Find(_gpu, SensorType.Clock, "Memory");
                var used = Find(_gpu, SensorType.SmallData, "Memory Used");
                var total = Find(_gpu, SensorType.SmallData, "Memory Total");
                GpuVramUsedGb = used.HasValue ? used / 1024f : null;
                GpuVramTotalGb = total.HasValue ? total / 1024f : null;
                GpuFan = Find(_gpu, SensorType.Control, "Fan");
            }

            if (_cpu != null)
            {
                _cpu.Update();
                CpuTempPkg = Pick(_cpu, SensorType.Temperature, "CPU Package", "Core (Tctl/Tdie)", "Core (Tdie)");
                CpuTemp = Pick(_cpu, SensorType.Temperature, "Core Max", "CPU Package", "Core (Tctl/Tdie)", "Core (Tdie)", "CPU Cores");
                CpuPower = Power(Pick(_cpu, SensorType.Power, "CPU Package", "Package"));
                CpuCoresPower = Power(Find(_cpu, SensorType.Power, "CPU Cores"));
                CpuLoad = Pick(_cpu, SensorType.Load, "CPU Total");
                RefreshCpuClock();
            }

            if (_mb != null)
            {
                foreach (var h in Flat(_mb)) h.Update();
                // Temperatura 2/3 vêm em -100 °C (sem sensor): filtradas em Valid()
                MbTemp = FindAll(_mb, SensorType.Temperature, null);
                MbVcore = FindAll(_mb, SensorType.Voltage, "vcore");
                MbCpuFanRpm = FindAll(_mb, SensorType.Fan, null);
                // +3,3/+5/+12 V não são lidos: escala errada no HWiNFO, não validada
            }

            if (EnableMemory)
            {
                ReadMemory();
				ReadPageFile();
                RamLoad = RamUsedGb.HasValue && RamTotalGb > 0 ? RamUsedGb / RamTotalGb * 100f : null;
            }

            if (_dimms.Count > 0)
            {
                foreach (var d in _dimms) foreach (var h in Flat(d)) h.Update();
                MemTemp = Sensors(_dimms, SensorType.Temperature).Select(s => s.Value).Max();
                MemPower = Power(SumOf(Sensors(_dimms, SensorType.Power)));
                MemVolt = Sensors(_dimms, SensorType.Voltage).Select(s => s.Value).FirstOrDefault();
            }

            if (_storage.Count > 0)
            {
                var list = new List<StorageInfo>(_storage.Count);
                foreach (var d in _storage)
                {
                    d.Update();
                    list.Add(new StorageInfo(
                        d.Name,
                        Pick(d, SensorType.Temperature),
                        Find(d, SensorType.Level, "Life") ?? Find(d, SensorType.Level, "Spare"),
                        Find(d, SensorType.Throughput, "Read"),
                        Find(d, SensorType.Throughput, "Write"),
                        Find(d, SensorType.Data, "Written"),
                        Find(d, SensorType.Load, "Used Space"),
						Find(d, SensorType.Load, "Total Activity")));
                }
                Storages = list;
            }

            if (_net.Count > 0)
            {
                IHardware? best = null;
                string? bestKind = null, bestDesc = null;
                int bestScore = -1;
                float bestTot = -1f;
                var nics = NetworkInterface.GetAllNetworkInterfaces();

                foreach (var n in _net)
                {
                    n.Update();
                    var nic = MatchNic(n, nics);
                    var kind = nic != null ? PhysicalKind(nic) : null;
                    if (nic == null || kind == null) continue;          // virtual: ignora

                    int score = nic.OperationalStatus == OperationalStatus.Up ? 1 : 0;   // conectada ganha
                    float tot = (Find(n, SensorType.Data, "Downloaded") ?? 0f) + (Find(n, SensorType.Data, "Uploaded") ?? 0f);
                    if (score > bestScore || (score == bestScore && tot > bestTot))
                    {
                        bestScore = score; bestTot = tot;
                        best = n; bestKind = kind; bestDesc = nic.Description;
                    }
                }

                if (best != null)
                {
                    NetName = best.Name;
                    NetKind = bestKind;
                    NetAdapter = bestDesc;
                    NetUpBps = Find(best, SensorType.Throughput, "Upload");
                    NetDownBps = Find(best, SensorType.Throughput, "Download");
                    NetUtil = Find(best, SensorType.Load, "Utilization");
                    NetTotalUpGb = Find(best, SensorType.Data, "Uploaded");
                    NetTotalDownGb = Find(best, SensorType.Data, "Downloaded");
                }
                else
                {
                    NetName = NetKind = NetAdapter = null;
                    NetUpBps = NetDownBps = NetUtil = NetTotalUpGb = NetTotalDownGb = null;
                }
            }

            EstimateOther();   // fans e Wi-Fi podem mudar entre leituras
            return true;       // leu de verdade
        }

        private static bool IsDimm(IHardware h) =>
            h.Name.Contains("DIMM", StringComparison.OrdinalIgnoreCase)
            || h.Identifier.ToString().Contains("dimm", StringComparison.OrdinalIgnoreCase);

        private static IEnumerable<IHardware> Flat(IHardware h)
        {
            yield return h;
            foreach (var s in h.SubHardware)
                foreach (var f in Flat(s))
                    yield return f;
        }

        private static IEnumerable<ISensor> Sensors(IEnumerable<IHardware> roots, SensorType type) =>
            roots.SelectMany(Flat).SelectMany(h => h.Sensors).Where(s => s.SensorType == type && Valid(s));

        private static float? SumOf(IEnumerable<ISensor> sensors)
        {
            var l = sensors.Select(s => s.Value!.Value).ToList();
            return l.Count > 0 ? l.Sum() : (float?)null;
        }

        // 0 W não é leitura (sensor vazio): vira null e a UI mostra "--"
        private static float? Power(float? v) => v.HasValue && v.Value > 0f ? v : null;

        private static bool Valid(ISensor s) =>
            s.Value.HasValue && (s.SensorType != SensorType.Temperature || (s.Value > 0f && s.Value < 150f))
                             && (s.SensorType != SensorType.Fan || s.Value > 0f);

        private static float? Pick(IHardware hw, SensorType type, params string[] names)
        {
            foreach (var n in names)
            {
                var s = hw.Sensors.FirstOrDefault(x => x.SensorType == type && x.Name == n && Valid(x));
                if (s != null) return s.Value;
            }
            return hw.Sensors.FirstOrDefault(x => x.SensorType == type && Valid(x))?.Value;
        }

        // Sem fallback: só retorna se o nome contiver o trecho
        private static float? Find(IHardware hw, SensorType type, string contains) =>
            hw.Sensors.FirstOrDefault(x => x.SensorType == type && Valid(x)
                && x.Name.Contains(contains, StringComparison.OrdinalIgnoreCase))?.Value;

        // Nome exato (evita "Virtual Memory Used" casar com "Memory Used")
        private static float? Exact(IHardware hw, SensorType type, string name) =>
            hw.Sensors.FirstOrDefault(x => x.SensorType == type && Valid(x)
                && x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

        // Varre hardware + sub-hardware (SuperIO fica em SubHardware). contains=null: primeiro válido
        private static float? FindAll(IHardware root, SensorType type, string? contains)
        {
            foreach (var h in Flat(root))
            {
                var s = h.Sensors.FirstOrDefault(x => x.SensorType == type && Valid(x)
                    && (contains == null || x.Name.Contains(contains, StringComparison.OrdinalIgnoreCase)));
                if (s != null) return s.Value;
            }
            return null;
        }

        // Heurística por nome (não validada no seu PC)
        private static bool IsAmdDiscrete(string name)
        {
            return name.Contains(" RX ", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Radeon Pro", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Radeon VII", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Instinct", StringComparison.OrdinalIgnoreCase);
        }

        private static bool CheckAdmin()
        {
            try
            {
                using var id = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        public bool FanSupported => _fanCtl?.Control != null;
        public bool FanManual => _fanManual.HasValue;

        // delta em pontos percentuais (ex.: +5 / -5). Limite 30..100
		public void FanStep(int delta)
		{
			lock (_hwLock)
			{
				var c = _fanCtl?.Control;
				if (c == null) return;
				float cur = _fanManual ?? GpuFan ?? 50f;
				float v = Math.Clamp(MathF.Round(cur / 5f) * 5f + delta, 30f, 100f);
				try { c.SetSoftware(v); _fanManual = v; GpuFan = v; } catch { }
			}
		}

        // Volta para a curva automática do driver
		public void FanAuto()
		{
			lock (_hwLock)
			{
				try { _fanCtl?.Control?.SetDefault(); } catch { }
				_fanManual = null;
			}
		}

        public void RecordPower(List<(DateTime Timestamp, double Cpu, double Gpu)> buffer)
        {
            if (CpuPower is null && GpuPower is null) return;
            lock (buffer)
            {
                buffer.Add((DateTime.Now, CpuPower ?? 0, GpuPower ?? 0));
                buffer.RemoveAll(p => p.Timestamp < DateTime.Now.AddMinutes(-60));
            }
        }

		void ReadPageFile()
		{
			try
			{
				float usedMb = 0f, totalMb = 0f;
				bool any = false;
				using var s = new System.Management.ManagementObjectSearcher(
					"SELECT AllocatedBaseSize, CurrentUsage FROM Win32_PageFileUsage");
				foreach (System.Management.ManagementObject o in s.Get())
					using (o)
					{
						totalMb += Convert.ToSingle(o["AllocatedBaseSize"] ?? 0);
						usedMb  += Convert.ToSingle(o["CurrentUsage"] ?? 0);
						any = true;
					}

				PageTotalGb = any && totalMb > 0f ? totalMb / 1024f : null;
				PageUsedGb  = any && totalMb > 0f ? usedMb / 1024f : null;
			}
			catch { PageUsedGb = PageTotalGb = null; }
		}

        void ReadMemory()
        {
            (float? used, float? total) Read(string hwName)
            {
                var h = _pc.Hardware.FirstOrDefault(x =>
                    x.HardwareType == HardwareType.Memory &&
                    x.Name.Equals(hwName, StringComparison.OrdinalIgnoreCase));
                if (h == null) return (null, null);
                h.Update();
                float? u = h.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Data
                    && s.Name.Equals("Memory Used", StringComparison.OrdinalIgnoreCase))?.Value;
                float? a = h.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Data
                    && s.Name.Equals("Memory Available", StringComparison.OrdinalIgnoreCase))?.Value;
                return (u, u.HasValue && a.HasValue ? u + a : null);
            }

            (RamUsedGb, RamTotalGb) = Read("Total Memory");     // física
            (VirtUsedGb, VirtTotalGb) = Read("Virtual Memory"); // física + pagefile (commit)
        }

        public float? CpuClockGhz, CpuPeakGhz, CpuBusMhz;
        public double? CpuBaseGhz;
        public int? CpuCores;
        public int CpuThreads => Environment.ProcessorCount;
        public bool? VtEnabled;

        static bool? DetectVt()
        {
            try
            {
                using var cs = new System.Management.ManagementObjectSearcher("SELECT HypervisorPresent FROM Win32_ComputerSystem");
                foreach (System.Management.ManagementObject o in cs.Get())
                    using (o) if (o["HypervisorPresent"] is bool hp && hp) return true;

                using var cpu = new System.Management.ManagementObjectSearcher("SELECT VirtualizationFirmwareEnabled FROM Win32_Processor");
                foreach (System.Management.ManagementObject o in cpu.Get())
                    using (o) if (o["VirtualizationFirmwareEnabled"] is bool fw) return fw;
            }
            catch { }
            return null;
        }

        void LoadCpuStatic()
        {
            VtEnabled = DetectVt();
            try
            {
                using var s = new System.Management.ManagementObjectSearcher("SELECT NumberOfCores, MaxClockSpeed FROM Win32_Processor");
                foreach (System.Management.ManagementObject o in s.Get())
                    using (o)
                    {
                        CpuCores = Convert.ToInt32(o["NumberOfCores"] ?? 0);
                        CpuBaseGhz = Convert.ToDouble(o["MaxClockSpeed"] ?? 0) / 1000.0;
                        break;
                    }
            }
            catch { }
        }

        void RefreshCpuClock()
        {
            var clocks = _cpu.Sensors
                .Where(s => s.SensorType == SensorType.Clock && s.Value.HasValue
                            && s.Name.StartsWith("Core #") && !s.Name.Contains("Effective"))
                .Select(s => s.Value.Value).ToList();
            if (clocks.Count > 0)
            {
                CpuClockGhz = clocks.Average() / 1000f;
                CpuPeakGhz = Math.Max(CpuPeakGhz ?? 0f, clocks.Max() / 1000f);
            }
            CpuBusMhz = _cpu.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Clock
                            && s.Name.Contains("Bus"))?.Value;
        }

        static readonly string[] VirtualWords =
        {
            "virtual", "vethernet", "hyper-v", "vmware", "virtualbox", "vpn", "tap-", "wintun",
            "wireguard", "tailscale", "zerotier", "tunnel", "loopback", "bluetooth", "miniport",
            "npcap", "docker", "wsl", "pseudo", "teredo", "isatap", "wi-fi direct"
        };

        static NetworkInterface? MatchNic(IHardware h, NetworkInterface[] all)
        {
            string id = h.Identifier.ToString();
            return all.FirstOrDefault(n => id.Contains(n.Id, StringComparison.OrdinalIgnoreCase))
                ?? all.FirstOrDefault(n => n.Name.Equals(h.Name, StringComparison.OrdinalIgnoreCase));
        }

        // "WIFI" | "LAN" | null (null = virtual ou outro tipo: descartar)
        static string? PhysicalKind(NetworkInterface n)
        {
            string txt = n.Description + " " + n.Name;
            if (VirtualWords.Any(w => txt.Contains(w, StringComparison.OrdinalIgnoreCase))) return null;

            return n.NetworkInterfaceType switch
            {
                NetworkInterfaceType.Wireless80211 => "WIFI",
                NetworkInterfaceType.Ethernet
                    or NetworkInterfaceType.GigabitEthernet
                    or NetworkInterfaceType.FastEthernetT
                    or NetworkInterfaceType.FastEthernetFx => "LAN",
                _ => null
            };
        }

        public void Dispose()
        {
            FanAuto();   // nunca fechar o app com o fan preso num valor manual
            _pc?.Close();
        }
    }
}
