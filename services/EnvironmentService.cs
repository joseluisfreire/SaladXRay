// ======================================================================
// 1) services\EnvironmentService.cs  -> SUBSTITUIR O ARQUIVO INTEIRO
// ======================================================================
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Collections.Generic;
using Microsoft.Win32;

namespace SaladXRayPanel.Services
{
    public class EnvironmentState
    {
        // ---- WINVER (sem consumo) ----
        public string OsDisplayName { get; set; } = "Detecting...";
        public DateTime OsBootTime { get; set; } = DateTime.MinValue;

        // ---- Salad (app) ----
        public string SaladVersion { get; set; } = "Unknown";
        public string SaladExeName { get; set; } = "Offline";
        public DateTime SaladStartTime { get; set; } = DateTime.MinValue;
        public double SaladCpuUsage { get; set; } = 0;
        public double SaladRam { get; set; } = 0;
        public string SaladNetwork { get; set; } = "--";

        // ---- Salad Bowl (service) ----
        public string SaladBowlVersion { get; set; } = "Offline";
        public DateTime SaladBowlStartTime { get; set; } = DateTime.MinValue;
        public double SaladBowlCpuUsage { get; set; } = 0;
        public double SaladBowlRam { get; set; } = 0;
        public string SaladBowlNetwork { get; set; } = "--";

        // ---- Salad Bootstrapper ----
        public string SaladBootVersion { get; set; } = "Offline";
        public DateTime SaladBootStartTime { get; set; } = DateTime.MinValue;
        public double SaladBootCpuUsage { get; set; } = 0;
        public double SaladBootRam { get; set; } = 0;
        public string BtsNetwork { get; set; } = "--";

        // ---- SGS ----
        public double SgsCpuUsage { get; set; } = 0;
        public double SgsRamMB { get; set; } = 0;
        public string SgsNetwork { get; set; } = "--";
        public string SgsStatus { get; set; } = "Offline";
        public DateTime SgsStartTime { get; set; } = DateTime.MinValue;

        // ---- WSL ----
        public string WslNetwork { get; set; } = "--";

        // ---- SaladXRay ----
        public string XRayVersion { get; set; } = "1.0.0";
        public DateTime AppStartTime { get; set; } = DateTime.Now;
        public double XRayCpuUsage { get; set; } = 0;
        public double XRayRam { get; set; } = 0;

        // ---- Uptime formatado: "04:46:57" ou "2d 04:46:57"; "--" se offline ----
        public static string Uptime(DateTime start)
        {
            if (start == DateTime.MinValue) return "--";
            var ts = DateTime.Now - start;
            if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
            if (ts.TotalDays >= 1)
                return $"{(int)ts.TotalDays}d {ts.Hours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}";
            return $"{ts.Hours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}";
        }
    }

    public class EnvironmentService
    {
        private readonly EnvironmentState _state;
        private bool _osDetected = false;
        private readonly System.Collections.Generic.Dictionary<string, (ulong PercentProcessorTime, ulong TimestampSys100NS)> _cpuHistory = new();
        private readonly System.Collections.Generic.Dictionary<string, (PerformanceCounter Counter, int Pid)> _activeNetCounters = new();
        private readonly string _saladLogDirectory;

        // consumo do próprio XRay
        private TimeSpan _selfCpuPrev = TimeSpan.Zero;
        private DateTime _selfTsPrev = DateTime.MinValue;

        // Dicionário dinâmico para compatibilidade internacional de contadores (PT-BR vs EN-US)
        private static string _categoryName = null;
        private static string _counterName = null;
        private static string _idCounterName = null;

        private static void InitializeCounterNames()
        {
            if (_categoryName != null) return;
            if (PerformanceCounterCategory.Exists("Processo"))
            {
                _categoryName = "Processo";
                _counterName = "Outros bytes de E/S/s";
                _idCounterName = "ID do processo";
            }
            else
            {
                _categoryName = "Process";
                _counterName = "IO Other Bytes/sec";
                _idCounterName = "ID Process";
            }
        }

        public EnvironmentService(EnvironmentState state, string saladLogDirectory = null)
        {
            _state = state;
            _saladLogDirectory = saladLogDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Salad\logs");
            _state.XRayVersion = FormatVersionWithShortHash(
                System.Reflection.Assembly.GetExecutingAssembly()
                .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()?.InformationalVersion ??
                System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0.0.0"
            );
        }

        public EnvironmentState State => _state;

        public void UpdateEnvironment()
        {
            if (!_osDetected) DetectWindowsVersion();
            DetectOsBootTime();
            UpdateSaladInfo();
            ResolveSaladVersionFallback();
            UpdateCpuUsages();
            UpdateSelfUsage();
        }

        private void DetectWindowsVersion()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                string productName = key?.GetValue("ProductName")?.ToString() ?? "Windows";
                string buildStr = key?.GetValue("CurrentBuildNumber")?.ToString() ?? "0";
                int build = int.TryParse(buildStr, out int b) ? b : 0;

                if (build >= 22000) productName = productName.Replace("Windows 10", "Windows 11");

                string displayVersion = key?.GetValue("DisplayVersion")?.ToString() ?? "";
                _state.OsDisplayName = string.IsNullOrEmpty(displayVersion)
                    ? $"{productName} (Build {build})"
                    : $"{productName} {displayVersion} (Build {build})";

                _osDetected = true;
            }
            catch { _state.OsDisplayName = "Unknown Windows"; }
        }

        // Boot do Windows: calculado uma vez e mantido estável
        private void DetectOsBootTime()
        {
            if (_state.OsBootTime != DateTime.MinValue) return;
            try { _state.OsBootTime = DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64); }
            catch { }
        }

        // Versão do Salad quando o app está fechado (mesma lógica do ProgramLegacy)
        private void ResolveSaladVersionFallback()
        {
            string v = _state.SaladVersion;
            if (!string.IsNullOrEmpty(v) && v != "Unknown" && v != "Detecting...") return;

            try
            {
                string[] possibleRegistryKeys = {
                    @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Salad",
                    @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Salad (AMD Edition)"
                };

                foreach (string regPath in possibleRegistryKeys)
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(regPath))
                    {
                        string dv = key?.GetValue("DisplayVersion")?.ToString();
                        if (!string.IsNullOrEmpty(dv)) { _state.SaladVersion = dv; return; }
                    }
                }
            }
            catch { }

            if (string.IsNullOrEmpty(_state.SaladVersion)) _state.SaladVersion = "Unknown";
        }

        private void UpdateSaladInfo()
        {
            Process[] allProcesses = null;
            try
            {
                using var currentProc = Process.GetCurrentProcess();
                int myProcessId = currentProc.Id;

                allProcesses = Process.GetProcesses();

                // 1. CLASSIFICAÇÃO EM UMA ÚNICA VARREDURA (Sem redundância)
                var appProcesses = new System.Collections.Generic.List<Process>();
                var svcProcesses = new System.Collections.Generic.List<Process>();
                var btsProcesses = new System.Collections.Generic.List<Process>();
                var wslProcesses = new System.Collections.Generic.List<Process>();
                var sgsProcesses = new System.Collections.Generic.List<Process>();

                foreach (var p in allProcesses)
                {
                    try
                    {
                        if (p.Id == myProcessId) continue;

                        string name = p.ProcessName.ToLower();

                        if (name.Contains("xray")) continue;

                        if (name == "salad" || name == "salad (amd edition)")
                        {
                            appProcesses.Add(p);
                        }
                        else if (name.Contains("salad.bootstrapper") || name.Contains("salad bowl") || name.Contains("saladbowl"))
                        {
                            btsProcesses.Add(p);
                        }
                        else if (name.Contains("bowl")) // Se tiver bowl mas não for do bootstrap, é o Service
                        {
                            svcProcesses.Add(p);
                        }
                        else if (name.Contains("wsl") || name.Contains("vmmem"))
                        {
                            wslProcesses.Add(p);
                        }
                        else if (name == "sgs-client" || name.Contains("sgs-client"))
                        {
                            sgsProcesses.Add(p);
                        }
                    }
                    catch { }
                }

                // 2. ADQUIRE DADOS DE START TIME E VERSÃO USANDO AS LISTAS JÁ MAPEADAS
                string mainExeName = "Offline";
                string mainAppPath = null;
                string bowlServicePath = null;
                string bootstrapperPath = null;

                // --- Salad App ---
                if (appProcesses.Count > 0)
                {
                    var oldestApp = appProcesses.OrderBy(p => { try { return p.StartTime; } catch { return DateTime.MaxValue; } }).FirstOrDefault();
                    if (oldestApp != null)
                    {
                        mainExeName = $"{oldestApp.ProcessName}.exe";
                        try { _state.SaladStartTime = oldestApp.StartTime; } catch { _state.SaladStartTime = DateTime.Now; }
                        try { mainAppPath = oldestApp.MainModule?.FileName; } catch { }
                    }
                }
                else
                {
                    _state.SaladStartTime = DateTime.MinValue;
                    _state.SaladExeName = "Offline";
                }

                if (!string.IsNullOrEmpty(mainAppPath) && File.Exists(mainAppPath))
                {
                    _state.SaladVersion = FileVersionInfo.GetVersionInfo(mainAppPath).FileVersion;
                    _state.SaladExeName = mainExeName;
                }

                // --- Salad Bowl (Service) ---
                if (svcProcesses.Count > 0)
                {
                    var oldestSvc = svcProcesses.OrderBy(p => { try { return p.StartTime; } catch { return DateTime.MaxValue; } }).FirstOrDefault();
                    if (oldestSvc != null)
                    {
                        DateTime? safeStartTime = null;
                        try { safeStartTime = oldestSvc.StartTime; }
                        catch
                        {
                            try
                            {
                                using (var searcher = new ManagementObjectSearcher($"SELECT CreationDate FROM Win32_Process WHERE ProcessId = {oldestSvc.Id}"))
                                {
                                    foreach (ManagementObject obj in searcher.Get())
                                    {
                                        string wmiDate = obj["CreationDate"]?.ToString();
                                        if (!string.IsNullOrEmpty(wmiDate)) safeStartTime = ManagementDateTimeConverter.ToDateTime(wmiDate);
                                    }
                                }
                            } catch { }
                        }
                        _state.SaladBowlStartTime = safeStartTime ?? DateTime.Now;
                        try { bowlServicePath = oldestSvc.MainModule?.FileName; } catch { }
                    }
                }
                else
                {
                    _state.SaladBowlStartTime = DateTime.MinValue;
                    _state.SaladBowlVersion = "Offline";
                }

                // Fallback de Registro para o Serviço se caminho estiver vazio
                if (string.IsNullOrEmpty(bowlServicePath))
                {
                    try
                    {
                        using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\SaladBowl"))
                        {
                            string imagePath = key?.GetValue("ImagePath")?.ToString();
                            if (!string.IsNullOrEmpty(imagePath))
                            {
                                int sbIndex = imagePath.IndexOf("--sb");
                                if (sbIndex > -1) bowlServicePath = imagePath.Substring(sbIndex + 4).Replace("\"", "").Trim();
                                else
                                {
                                    bowlServicePath = imagePath.Replace("\"", "");
                                    int exeIndex = bowlServicePath.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                                    if (exeIndex > 0) bowlServicePath = bowlServicePath.Substring(0, exeIndex + 4);
                                }
                            }
                        }
                    }
                    catch { }

                    if (string.IsNullOrEmpty(bowlServicePath))
                    {
                        string fallback = @"C:\Program Files\Salad\SaladBowl\Salad.Bowl.Service.exe";
                        if (File.Exists(fallback)) bowlServicePath = fallback;
                    }
                }

                if (!string.IsNullOrEmpty(bowlServicePath) && File.Exists(bowlServicePath))
                {
                    _state.SaladBowlVersion = FormatVersionWithShortHash(FileVersionInfo.GetVersionInfo(bowlServicePath).ProductVersion);
                }

                // --- Salad Bootstrapper ---
                if (btsProcesses.Count > 0)
                {
                    var oldestBts = btsProcesses.OrderBy(p => { try { return p.StartTime; } catch { return DateTime.MaxValue; } }).FirstOrDefault();
                    if (oldestBts != null)
                    {
                        DateTime? safeStartTime = null;
                        try { safeStartTime = oldestBts.StartTime; }
                        catch
                        {
                            try
                            {
                                using (var searcher = new ManagementObjectSearcher($"SELECT CreationDate FROM Win32_Process WHERE ProcessId = {oldestBts.Id}"))
                                {
                                    foreach (ManagementObject obj in searcher.Get())
                                    {
                                        string wmiDate = obj["CreationDate"]?.ToString();
                                        if (!string.IsNullOrEmpty(wmiDate)) safeStartTime = ManagementDateTimeConverter.ToDateTime(wmiDate);
                                    }
                                }
                            } catch { }
                        }
                        _state.SaladBootStartTime = safeStartTime ?? DateTime.Now;
                        try { bootstrapperPath = oldestBts.MainModule?.FileName; } catch { }
                    }
                }
                else
                {
                    _state.SaladBootStartTime = DateTime.MinValue;
                    _state.SaladBootVersion = "Offline";
                }

                if (string.IsNullOrEmpty(bootstrapperPath))
                {
                    string fallback = @"C:\Program Files\Salad\SaladBootstrapper\Salad.Bootstrapper.exe";
                    if (File.Exists(fallback)) bootstrapperPath = fallback;
                }

                if (!string.IsNullOrEmpty(bootstrapperPath) && File.Exists(bootstrapperPath))
                {
                    _state.SaladBootVersion = FormatVersionWithShortHash(FileVersionInfo.GetVersionInfo(bootstrapperPath).ProductVersion);
                }

                // --- Salad SGS-Client ---
                if (sgsProcesses.Count > 0)
                {
                    var oldestSgs = sgsProcesses.OrderBy(p => { try { return p.StartTime; } catch { return DateTime.MaxValue; } }).FirstOrDefault();
                    if (oldestSgs != null)
                    {
                        DateTime? safeStartTime = null;
                        try { safeStartTime = oldestSgs.StartTime; }
                        catch
                        {
                            try
                            {
                                using (var searcher = new ManagementObjectSearcher($"SELECT CreationDate FROM Win32_Process WHERE ProcessId = {oldestSgs.Id}"))
                                {
                                    foreach (ManagementObject obj in searcher.Get())
                                    {
                                        string wmiDate = obj["CreationDate"]?.ToString();
                                        if (!string.IsNullOrEmpty(wmiDate)) safeStartTime = ManagementDateTimeConverter.ToDateTime(wmiDate);
                                    }
                                }
                            } catch { }
                        }
                        _state.SgsStartTime = safeStartTime ?? DateTime.Now;
                        _state.SgsStatus = "Online";
                    }
                }
                else
                {
                    _state.SgsStartTime = DateTime.MinValue;
                    _state.SgsStatus = "Offline";
                }

                // 3. REUTILIZA AS MESMAS LISTAS DIRETAMENTE PARA O CÁLCULO DE VELOCIDADE DE REDE UNIFICADO
                InitializeCounterNames();
                _state.SaladNetwork = CalculateProcessNetworkSpeedUnified("app", appProcesses);
                _state.SaladBowlNetwork = CalculateProcessNetworkSpeedUnified("svc", svcProcesses);
                _state.BtsNetwork = CalculateProcessNetworkSpeedUnified("bts", btsProcesses);
                _state.WslNetwork = CalculateProcessNetworkSpeedUnified("wsl", wslProcesses);
                _state.SgsNetwork = CalculateProcessNetworkSpeedUnified("sgs", sgsProcesses);
            }
            catch { }
            finally { if (allProcesses != null) foreach (var p in allProcesses) p.Dispose(); }
        }

        private void UpdateCpuUsages()
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    "SELECT Name, PercentProcessorTime, Timestamp_Sys100NS, WorkingSetPrivate FROM Win32_PerfRawData_PerfProc_Process WHERE Name LIKE 'salad%' OR Name LIKE '%bowl%' OR Name LIKE 'sgs%'");

                double appCpuAccumulated = 0;
                double bowlCpuAccumulated = 0;
                double bootCpuAccumulated = 0;
                double sgsCpuAccumulated = 0;

                ulong appRamBytesAccumulated = 0;
                ulong bowlRamBytesAccumulated = 0;
                ulong bootRamBytesAccumulated = 0;
                ulong sgsRamBytesAccumulated = 0;

                int cores = Environment.ProcessorCount;
                var activeNames = new System.Collections.Generic.HashSet<string>();

                using var collection = searcher.Get();
                foreach (ManagementObject obj in collection)
                {
                    string name = obj["Name"]?.ToString();
                    if (string.IsNullOrEmpty(name)) continue;
                    if (name.Contains("XRay", StringComparison.OrdinalIgnoreCase)) continue;

                    activeNames.Add(name);

                    ulong currentRawCpu = Convert.ToUInt64(obj["PercentProcessorTime"] ?? 0);
                    ulong currentTimestamp = Convert.ToUInt64(obj["Timestamp_Sys100NS"] ?? 0);
                    ulong workingSetPrivate = Convert.ToUInt64(obj["WorkingSetPrivate"] ?? 0);

                    // Categorização alinhada com as listas de rede
                    bool isSaladApp = name.Equals("salad", StringComparison.OrdinalIgnoreCase) ||
                                      name.StartsWith("salad#", StringComparison.OrdinalIgnoreCase) ||
                                      name.Equals("salad (amd edition)", StringComparison.OrdinalIgnoreCase) ||
                                      name.StartsWith("salad (amd edition)#", StringComparison.OrdinalIgnoreCase);

                    bool isBootstrapper = name.Contains("bootstrapper", StringComparison.OrdinalIgnoreCase) ||
                                          name.Contains("salad bowl", StringComparison.OrdinalIgnoreCase) ||
                                          name.Contains("saladbowl", StringComparison.OrdinalIgnoreCase);

                    // Só é bowl service se não estiver no pacote do bootstrapper
                    bool isBowlService = name.Contains("bowl", StringComparison.OrdinalIgnoreCase) && !isBootstrapper;

                    bool isSgsClient = name.Contains("sgs-client", StringComparison.OrdinalIgnoreCase) ||
                                       name.StartsWith("sgs", StringComparison.OrdinalIgnoreCase);

                    if (isSaladApp) appRamBytesAccumulated += workingSetPrivate;
                    else if (isBowlService) bowlRamBytesAccumulated += workingSetPrivate;
                    else if (isBootstrapper) bootRamBytesAccumulated += workingSetPrivate;
                    else if (isSgsClient) sgsRamBytesAccumulated += workingSetPrivate;

                    if (_cpuHistory.TryGetValue(name, out var prev))
                    {
                        long deltaCpu = (long)currentRawCpu - (long)prev.PercentProcessorTime;
                        long deltaTicks = (long)currentTimestamp - (long)prev.TimestampSys100NS;

                        if (deltaTicks > 0 && deltaCpu >= 0)
                        {
                            double instancePct = ((double)deltaCpu / deltaTicks) * 100.0;

                            if (isSaladApp) appCpuAccumulated += instancePct;
                            else if (isBowlService) bowlCpuAccumulated += instancePct;
                            else if (isBootstrapper) bootCpuAccumulated += instancePct;
                            else if (isSgsClient) sgsCpuAccumulated += instancePct;
                        }
                    }

                    _cpuHistory[name] = (currentRawCpu, currentTimestamp);
                }

                var staleKeys = _cpuHistory.Keys.Where(k => !activeNames.Contains(k)).ToList();
                foreach (var key in staleKeys) _cpuHistory.Remove(key);

                _state.SaladCpuUsage = cores > 0 ? Math.Clamp(appCpuAccumulated / cores, 0, 100) : 0;
                _state.SaladBowlCpuUsage = cores > 0 ? Math.Clamp(bowlCpuAccumulated / cores, 0, 100) : 0;
                _state.SaladBootCpuUsage = cores > 0 ? Math.Clamp(bootCpuAccumulated / cores, 0, 100) : 0;
                _state.SgsCpuUsage = cores > 0 ? Math.Clamp(sgsCpuAccumulated / cores, 0, 100) : 0;

                _state.SaladRam = appRamBytesAccumulated / (1024.0 * 1024.0);
                _state.SaladBowlRam = bowlRamBytesAccumulated / (1024.0 * 1024.0);
                _state.SaladBootRam = bootRamBytesAccumulated / (1024.0 * 1024.0);
                _state.SgsRamMB = sgsRamBytesAccumulated / (1024.0 * 1024.0);
            }
            catch
            {
                _state.SaladCpuUsage = 0;
                _state.SaladBowlCpuUsage = 0;
                _state.SaladBootCpuUsage = 0;
                _state.SgsCpuUsage = 0;
                _state.SaladRam = 0;
                _state.SaladBowlRam = 0;
                _state.SaladBootRam = 0;
                _state.SgsRamMB = 0;
            }
        }

        // CPU e RAM do próprio SaladXRay (isolado: se falhar, não afeta o resto)
        private void UpdateSelfUsage()
        {
            try
            {
                using var self = Process.GetCurrentProcess();
                var nowTs = DateTime.UtcNow;
                var cpuNow = self.TotalProcessorTime;

                if (_selfTsPrev != DateTime.MinValue)
                {
                    double wallMs = (nowTs - _selfTsPrev).TotalMilliseconds;
                    double cpuMs = (cpuNow - _selfCpuPrev).TotalMilliseconds;
                    int cores = Environment.ProcessorCount;
                    if (wallMs > 0 && cores > 0)
                        _state.XRayCpuUsage = Math.Clamp(cpuMs / (wallMs * cores) * 100.0, 0, 100);
                }

                _selfCpuPrev = cpuNow;
                _selfTsPrev = nowTs;
                _state.XRayRam = self.WorkingSet64 / (1024.0 * 1024.0);
            }
            catch { }
        }

        private string CalculateProcessNetworkSpeedUnified(string key, System.Collections.Generic.List<Process> processes)
        {
            if (processes == null || processes.Count == 0)
            {
                if (_activeNetCounters.TryGetValue(key, out var state))
                {
                    state.Counter?.Dispose();
                    _activeNetCounters.Remove(key);
                }
                return "0 bps";
            }

            try
            {
                int pid = processes[0].Id;
                string processName = processes[0].ProcessName;

                // Se o contador não existe ou o processo reiniciou (PID mudou), cria um novo
                if (!_activeNetCounters.TryGetValue(key, out var state) || state.Pid != pid)
                {
                    state.Counter?.Dispose();
                    string instance = GetProcessInstanceNameUnified(pid, processName);
                    var counter = new PerformanceCounter(_categoryName, _counterName, instance, true);
                    counter.NextValue(); // aquecimento
                    _activeNetCounters[key] = (counter, pid);
                    return "0 bps";
                }

                float bytesPerSec = state.Counter.NextValue();
                double bps = bytesPerSec * 8.0;
                return FormatNetworkSpeed(bps);
            }
            catch
            {
                if (_activeNetCounters.TryGetValue(key, out var state))
                {
                    state.Counter?.Dispose();
                    _activeNetCounters.Remove(key);
                }
                return "0 bps";
            }
        }

        private string GetProcessInstanceNameUnified(int pid, string processName)
        {
            try
            {
                var cat = new PerformanceCounterCategory(_categoryName);
                string[] instances = cat.GetInstanceNames();

                // Varre as instâncias para cruzar o PID correto (evita colisões com nomes iguais)
                foreach (var instance in instances)
                {
                    if (instance.StartsWith(processName, StringComparison.OrdinalIgnoreCase))
                    {
                        using var cnt = new PerformanceCounter(_categoryName, _idCounterName, instance, true);
                        if ((int)cnt.NextValue() == pid) return instance;
                    }
                }
            }
            catch { }
            return processName; // Fallback seguro com o próprio nome do processo se falhar
        }

        private string FormatNetworkSpeed(double bps)
        {
            if (bps < 0) bps = 0;
            if (bps < 1000) return $"{bps:F0} bps";
            if (bps < 1000000) return $"{bps / 1000.0:F1} Kbps";
            return $"{bps / 1000000.0:F1} Mbps";
        }

        private string FormatVersionWithShortHash(string fullVersion)
        {
            if (string.IsNullOrEmpty(fullVersion)) return "Unknown";
            var parts = fullVersion.Split('+');
            if (parts.Length > 1)
            {
                string hash = parts[1];
                string shortHash = hash.Length > 7 ? hash.Substring(0, 7) : hash;
                return $"{parts[0]}+{shortHash}";
            }
            return parts[0];
        }
    }
}
