#nullable disable
#pragma warning disable CA1416

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace SaladXRayPanel
{
    partial class Program
    {
        // ---------- estado (nomes IDÊNTICOS aos antigos: legacy UI não muda) ----------
        static DateTime sgsStartTime = DateTime.MinValue;
        static string sgsStatus = "Offline";
        static double sgsCpuUsagePct = 0;
        static double sgsRamMB2 = 0;
        static string sgsNetworkSpeed = "0 bps";

        static readonly Dictionary<string, (ulong PercentProcessorTime, ulong TimestampSys100NS)> _sgsCpuHistory = new();
        static PerformanceCounter _sgsNetCounter = null;
        static int _sgsNetCounterPid = -1;

        static string _categoryName = null;
        static string _counterName = null;
        static string _idCounterName = null;

        // ---------- novo ----------
        static string sgsNodeName = null;      // "SGS-BR-SA"
        static string sgsRemoteIp = null;      // "45.134.141.109"
        static int sgsConnCount = 0;           // conexões ESTABLISHED do sgs-client
        static int sgsPid = -1;
        static DateTime _sgsLastConnScan = DateTime.MinValue;

        internal readonly struct SgsSnapshot
        {
            public bool Online { get; init; }
            public string Node { get; init; }
            public string RemoteIp { get; init; }
            public int Conns { get; init; }
            public TimeSpan Uptime { get; init; }
            public string Speed { get; init; }
            public double CpuPct { get; init; }
            public double RamMb { get; init; }
        }

        // Fonte única para o card NET do W4 (e para qualquer outra tela)
        internal static SgsSnapshot SgsNow => new SgsSnapshot
        {
            Online = sgsStatus == "Online",
            Node = sgsNodeName,
            RemoteIp = sgsRemoteIp,
            Conns = sgsConnCount,
            Uptime = sgsStartTime == DateTime.MinValue ? TimeSpan.Zero : DateTime.Now - sgsStartTime,
            Speed = sgsNetworkSpeed,
            CpuPct = sgsCpuUsagePct,
            RamMb = sgsRamMB2
        };

        // Chamado pelo ProcessLogLine
        static void SgsOnLogLine(string line)
        {
            var m = Regex.Match(line, @"Bandwidth-([a-zA-Z0-9\-]+)");
            if (!m.Success) return;
            // "SGS-BR-SA-0" (versão 0.1.16 cortada no ponto) -> "SGS-BR-SA"
            sgsNodeName = Regex.Replace(m.Groups[1].Value, @"-\d+$", "");
        }

		static string SgsCleanNode(string token)
		{
			if (string.IsNullOrWhiteSpace(token)) return "";
			string s = token.Trim();

			// tira o prefixo "Bandwidth-"
			s = Regex.Replace(s, @"^Bandwidth-", "", RegexOptions.IgnoreCase);

			// tira a versão no fim: -0 | -0.1 | -0.1.16 | -v0.1.16
			s = Regex.Replace(s, @"(-v?\d+(\.\d+)*)+$", "", RegexOptions.IgnoreCase);

			return s.Trim('-', '.', ' ').ToUpperInvariant();   // SGS-BR-SA
		}

		static void SgsParseNode(string token)
		{
			string node = SgsCleanNode(token);
			if (node.Length > 0) sgsNodeName = node;
		}

        static void SgsResetNode() => sgsNodeName = null;

        // ---------- IP remoto via tabela TCP (PID -> conexões) ----------
        [DllImport("iphlpapi.dll", SetLastError = true)]
        static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int pdwSize, bool bOrder,
            int ulAf, int tblClass, uint reserved);

        const int AF_INET = 2;
        const int TCP_TABLE_OWNER_PID_ALL = 5;
        const uint TCP_ESTABLISHED = 5;

        static void ScanSgsConnections(int pid)
        {
            // throttle: 1 varredura a cada 5s
            if ((DateTime.Now - _sgsLastConnScan).TotalSeconds < 5 && pid == sgsPid) return;
            _sgsLastConnScan = DateTime.Now;
            sgsPid = pid;

            IntPtr buf = IntPtr.Zero;
            try
            {
                int size = 0;
                GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0);
                buf = Marshal.AllocHGlobal(size);
                if (GetExtendedTcpTable(buf, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0) != 0)
                    return;

                int n = Marshal.ReadInt32(buf);
                var ips = new List<string>();
                IntPtr row = IntPtr.Add(buf, 4);
                for (int i = 0; i < n; i++)
                {
                    // MIB_TCPROW_OWNER_PID: state, localAddr, localPort, remoteAddr, remotePort, pid (6 x uint)
                    uint state = (uint)Marshal.ReadInt32(row, 0);
                    uint remote = (uint)Marshal.ReadInt32(row, 12);
                    uint owner = (uint)Marshal.ReadInt32(row, 20);
                    if (owner == (uint)pid && state == TCP_ESTABLISHED)
                        ips.Add(new IPAddress(remote).ToString());
                    row = IntPtr.Add(row, 24);
                }

                sgsConnCount = ips.Count;
                sgsRemoteIp = ips.Count == 0 ? null
                    : ips.GroupBy(x => x).OrderByDescending(g => g.Count()).First().Key;
            }
            catch { }
            finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
        }

        // ---------- movidos do Program.cs (corpo idêntico) ----------
        static void InitializeCounterNames()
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

        static string GetProcessInstanceNameUnified(int pid, string processName)
        {
            try
            {
                var cat = new PerformanceCounterCategory(_categoryName);
                foreach (var instance in cat.GetInstanceNames())
                {
                    if (instance.StartsWith(processName, StringComparison.OrdinalIgnoreCase))
                    {
                        using var cnt = new PerformanceCounter(_categoryName, _idCounterName, instance, true);
                        if ((int)cnt.NextValue() == pid) return instance;
                    }
                }
            }
            catch { }
            return processName;
        }

        static string FormatNetworkSpeed(double bps)
        {
            if (bps < 0) bps = 0;
            if (bps < 1000) return $"{bps:F0} bps";
            if (bps < 1000000) return $"{bps / 1000.0:F1} Kbps";
            return $"{bps / 1000000.0:F1} Mbps";
        }

        static string CalculateSgsNetworkSpeed(Process sgsProcess)
        {
            if (sgsProcess == null)
            {
                _sgsNetCounter?.Dispose();
                _sgsNetCounter = null;
                _sgsNetCounterPid = -1;
                return "0 bps";
            }

            try
            {
                int pid = sgsProcess.Id;
                string processName = sgsProcess.ProcessName;

                if (_sgsNetCounter == null || _sgsNetCounterPid != pid)
                {
                    _sgsNetCounter?.Dispose();
                    string instance = GetProcessInstanceNameUnified(pid, processName);
                    _sgsNetCounter = new PerformanceCounter(_categoryName, _counterName, instance, true);
                    _sgsNetCounter.NextValue();
                    _sgsNetCounterPid = pid;
                    return "0 bps";
                }

                return FormatNetworkSpeed(_sgsNetCounter.NextValue() * 8.0);
            }
            catch
            {
                _sgsNetCounter?.Dispose();
                _sgsNetCounter = null;
                _sgsNetCounterPid = -1;
                return "0 bps";
            }
        }

        static void UpdateSgsInfo()
        {
            Process[] allProcesses = null;
            try
            {
                allProcesses = Process.GetProcesses();
                var sgsProcesses = allProcesses
                    .Where(p => {
                        try { return p.ProcessName.StartsWith("sgs", StringComparison.OrdinalIgnoreCase); }
                        catch { return false; }
                    })
                    .ToList();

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
                                using (var results = searcher.Get())
                                {
                                    foreach (ManagementObject obj in results)
                                        using (obj)
                                        {
                                            string wmiDate = obj["CreationDate"]?.ToString();
                                            if (!string.IsNullOrEmpty(wmiDate)) safeStartTime = ManagementDateTimeConverter.ToDateTime(wmiDate);
                                        }
                                }
                            }
                            catch { }
                        }
                        sgsStartTime = safeStartTime ?? DateTime.Now;
                        sgsStatus = "Online";

                        ScanSgsConnections(oldestSgs.Id);   // NOVO
                    }

                    InitializeCounterNames();
                    sgsNetworkSpeed = CalculateSgsNetworkSpeed(oldestSgs);
                }
                else
                {
                    sgsStartTime = DateTime.MinValue;
                    sgsStatus = "Offline";
                    sgsNetworkSpeed = CalculateSgsNetworkSpeed(null);
                    sgsRemoteIp = null;      // NOVO
                    sgsConnCount = 0;        // NOVO
                    sgsPid = -1;             // NOVO
                }
            }
            catch { }
            finally { if (allProcesses != null) foreach (var p in allProcesses) p.Dispose(); }
        }

        static void UpdateSgsCpuRam()
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    "SELECT Name, PercentProcessorTime, Timestamp_Sys100NS, WorkingSetPrivate FROM Win32_PerfRawData_PerfProc_Process WHERE Name LIKE 'sgs%'");

                double sgsCpuAccumulated = 0;
                ulong sgsRamBytesAccumulated = 0;
                int cores = Environment.ProcessorCount;
                var activeNames = new HashSet<string>();

                using var collection = searcher.Get();
                foreach (ManagementObject obj in collection)
                {
                    using (obj)
                    {
                        string name = obj["Name"]?.ToString();
                        if (string.IsNullOrEmpty(name)) continue;
                        if (name.Contains("XRay", StringComparison.OrdinalIgnoreCase)) continue;

                        activeNames.Add(name);

                        ulong currentRawCpu = Convert.ToUInt64(obj["PercentProcessorTime"] ?? 0);
                        ulong currentTimestamp = Convert.ToUInt64(obj["Timestamp_Sys100NS"] ?? 0);
                        ulong workingSetPrivate = Convert.ToUInt64(obj["WorkingSetPrivate"] ?? 0);

                        sgsRamBytesAccumulated += workingSetPrivate;

                        if (_sgsCpuHistory.TryGetValue(name, out var prev))
                        {
                            long deltaCpu = (long)currentRawCpu - (long)prev.PercentProcessorTime;
                            long deltaTicks = (long)currentTimestamp - (long)prev.TimestampSys100NS;
                            if (deltaTicks > 0 && deltaCpu >= 0)
                                sgsCpuAccumulated += ((double)deltaCpu / deltaTicks) * 100.0;
                        }

                        _sgsCpuHistory[name] = (currentRawCpu, currentTimestamp);
                    }
                }

                foreach (var key in _sgsCpuHistory.Keys.Where(k => !activeNames.Contains(k)).ToList())
                    _sgsCpuHistory.Remove(key);

                sgsCpuUsagePct = cores > 0 ? Math.Clamp(sgsCpuAccumulated / cores, 0, 100) : 0;
                sgsRamMB2 = sgsRamBytesAccumulated / (1024.0 * 1024.0);
            }
            catch
            {
                sgsCpuUsagePct = 0;
                sgsRamMB2 = 0;
            }
        }
    }
}
