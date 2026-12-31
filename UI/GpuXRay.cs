using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Spectre.Console;
using Spectre.Console.Rendering;

sealed record GpuXRayVram(double App, double Compositor, double Browser, double System,
    double Kernel, double Unattributed, double Shared, double Adapter);

sealed class XPdh
{
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhOpenQueryW(IntPtr source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")]
    static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);

    [StructLayout(LayoutKind.Sequential)]
    struct Item { public IntPtr Name; public uint Status; public double Value; }

    const uint MoreData = 0x800007D2, Format = 0x200 | 0x8000; // DOUBLE | NOCAP100
    readonly IntPtr _query;

    public XPdh()
    {
        if (PdhOpenQueryW(IntPtr.Zero, IntPtr.Zero, out _query) != 0)
            throw new InvalidOperationException("PDH indisponível");
    }

    public IntPtr Add(string path)
    {
        uint r = PdhAddEnglishCounterW(_query, path, IntPtr.Zero, out var c);
        if (r != 0) throw new InvalidOperationException($"PDH 0x{r:X8}: {path}");
        return c;
    }

    public void Collect() => PdhCollectQueryData(_query);

    public List<(string Name, double V)> Read(IntPtr counter)
    {
        var list = new List<(string Name, double V)>();
        for (int attempt = 0; attempt < 4; attempt++)
        {
            uint size = 0, count;
            uint r = PdhGetFormattedCounterArrayW(counter, Format, ref size, out count, IntPtr.Zero);
            if (r != MoreData || size == 0) return list;

            var buf = Marshal.AllocHGlobal((int)size);
            try
            {
                r = PdhGetFormattedCounterArrayW(counter, Format, ref size, out count, buf);
                if (r == MoreData) continue; // instâncias mudaram entre as chamadas
                if (r != 0) return list;

                int stride = Marshal.SizeOf<Item>();
                for (int i = 0; i < count; i++)
                {
                    var it = Marshal.PtrToStructure<Item>(buf + i * stride);
                    if (it.Status != 0 && it.Status != 1) continue; // VALID_DATA / NEW_DATA
                    list.Add((Marshal.PtrToStringUni(it.Name) ?? "", it.Value));
                }
                return list;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return list;
    }
}

sealed class GpuXRaySampler
{
    public sealed record Row(int Pid, string Name, string Kind, string Runtime,
        double Vram, double Shared, double Paged,
        double? Gpu, double? D3, double? Copy, double? Video, double? Ram, double? Cpu);

    static readonly string[] Browsers = { "chrome", "msedge", "firefox", "opera", "brave", "vivaldi", "msedgewebview2" };
    static readonly string[] SystemProcs = { "csrss", "winlogon", "explorer", "svchost", "searchhost", "startmenuexperiencehost", "shellexperiencehost", "textinputhost", "widgets", "lockapp" };
    static readonly (string Dll, string Name)[] Runtimes =
    {
        ("nvcuda.dll", "CUDA"), ("d3d12.dll", "D3D12"), ("vulkan-1.dll", "Vulkan"), ("d3d11.dll", "D3D11")
    };

    readonly XPdh _pdh = new();
    readonly IntPtr _local, _nonLocal, _committed, _engine, _adapter;
    readonly Dictionary<int, (DateTime T, TimeSpan Cpu)> _prevCpu = new();
    readonly Dictionary<int, string> _runtime = new();
    DateTime _last;

    public GpuXRayVram Breakdown { get; private set; } = new(0, 0, 0, 0, 0, 0, 0, 0);
	public List<Row> Top { get; private set; } = new();
	
    public GpuXRaySampler()
    {
        _local = _pdh.Add(@"\GPU Process Memory(*)\Local Usage");
        _nonLocal = _pdh.Add(@"\GPU Process Memory(*)\Non Local Usage");
        _committed = _pdh.Add(@"\GPU Process Memory(*)\Total Committed");
        _engine = _pdh.Add(@"\GPU Engine(*)\Utilization Percentage");
        _adapter = _pdh.Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
        _pdh.Collect();
        _last = DateTime.UtcNow;
    }

    static bool TryPid(string inst, out int pid)
    {
        pid = 0;
        var p = inst.Split('_');
        return p.Length > 1 && p[0] == "pid" && int.TryParse(p[1], out pid);
    }

    static Dictionary<int, double> SumByPid(List<(string Name, double V)> items)
    {
        var d = new Dictionary<int, double>();
        foreach (var (n, v) in items)
        {
            if (!TryPid(n, out int pid) || !(v >= 0 && v < 9.2e18)) continue;
            d[pid] = d.GetValueOrDefault(pid) + v;
        }
        return d;
    }

    internal static string Mem(double b)
    {
        double mb = b / (1024.0 * 1024);
        return mb >= 1024
            ? (mb / 1024).ToString("0.00", CultureInfo.InvariantCulture) + " GB"
            : mb.ToString("0", CultureInfo.InvariantCulture) + " MB";
    }

    static string Pct(double? v) => v is null or < 0.5 ? "" : v.Value.ToString("0", CultureInfo.InvariantCulture);

    string GetRuntime(Process pr)
    {
        if (_runtime.TryGetValue(pr.Id, out var cached)) return cached;
        string rt = "";
        try
        {
            var mods = pr.Modules.Cast<ProcessModule>()
                .Select(m => m.ModuleName.ToLowerInvariant()).ToHashSet();
            foreach (var (dll, name) in Runtimes)
                if (mods.Contains(dll)) { rt = name; break; }
        }
        catch { }
        _runtime[pr.Id] = rt;
        return rt;
    }

    static string Classify(int pid, string name)
    {
        if (pid == 4) return "kernel";
        name = name.ToLowerInvariant();
        if (name == "dwm") return "compositor";
        if (Browsers.Contains(name)) return "browser";
        if (SystemProcs.Contains(name)) return "system";
        return "app";
    }

    public Table Sample(int top = 12)
    {
        var now = DateTime.UtcNow;
        bool engOk = (now - _last).TotalSeconds >= 0.5;
        _last = now;
        _pdh.Collect();

        var local = SumByPid(_pdh.Read(_local));
        var nonLocal = SumByPid(_pdh.Read(_nonLocal));
        var committed = SumByPid(_pdh.Read(_committed));

        var eng = new Dictionary<int, Dictionary<string, double>>();
        if (engOk)
            foreach (var (n, v) in _pdh.Read(_engine))
            {
                if (!TryPid(n, out int epid) || !(v >= 0 && v <= 1000)) continue;
                int at = n.IndexOf("engtype_", StringComparison.Ordinal);
                string type = at < 0 ? "Other" : n[(at + 8)..];
                if (type.StartsWith("Video")) type = "Video";
                else if (type.StartsWith("Compute")) type = "Compute";

                if (!eng.TryGetValue(epid, out var d)) eng[epid] = d = new();
                d[type] = d.GetValueOrDefault(type) + v;
            }

        var rows = new List<Row>();
        foreach (var (pid, vram) in local)
        {
            string name = pid == 4 ? "System" : $"pid {pid}", rt = "";
            double? ram = null, cpu = null;
            try
            {
                using var pr = Process.GetProcessById(pid);
                name = pr.ProcessName;
                ram = pr.WorkingSet64;
                rt = GetRuntime(pr);
                var total = pr.TotalProcessorTime;
                if (_prevCpu.TryGetValue(pid, out var p0))
                {
                    double wall = (now - p0.T).TotalSeconds;
                    if (wall > 0) cpu = (total - p0.Cpu).TotalSeconds / wall / Environment.ProcessorCount * 100;
                }
                _prevCpu[pid] = (now, total);
            }
            catch { }

            eng.TryGetValue(pid, out var e);
            double? Eng(string t) => e == null ? (double?)null : Math.Min(100, e.GetValueOrDefault(t));
            double? gpu = e == null ? (double?)null : Math.Min(100, e.Values.Max());

            double shared = nonLocal.GetValueOrDefault(pid);
            double paged = Math.Max(0, committed.GetValueOrDefault(pid) - vram - shared);

            rows.Add(new Row(pid, name, Classify(pid, name), rt, vram, shared, paged,
                gpu, Eng("3D"), Eng("Copy"), Eng("Video"), ram, cpu));
        }

        foreach (var gone in _prevCpu.Keys.Where(x => !local.ContainsKey(x)).ToList()) _prevCpu.Remove(gone);
        foreach (var gone in _runtime.Keys.Where(x => !local.ContainsKey(x)).ToList()) _runtime.Remove(gone);

        double adapter = _pdh.Read(_adapter).Where(x => x.V >= 0 && x.V < 9.2e18)
            .Select(x => x.V).DefaultIfEmpty(0).Max();
        double attributed = rows.Sum(r => r.Vram);
        double unattr = Math.Max(0, adapter - attributed);
        double Kind(string k) => rows.Where(r => r.Kind == k).Sum(r => r.Vram);

        Breakdown = new GpuXRayVram(Kind("app"), Kind("compositor"), Kind("browser"),
            Kind("system"), Kind("kernel"), unattr, rows.Sum(r => r.Shared), adapter);

		Top = rows.OrderByDescending(x => x.Vram).ThenByDescending(x => x.Gpu ?? 0).Take(top).ToList();
        var table = new Table().Border(TableBorder.None).Expand();
        table.AddColumn("[bold]PID[/]").AddColumn("[bold]Process[/]").AddColumn("[bold]Kind[/]").AddColumn("[bold]Runtime[/]");
        foreach (var h in new[] { "VRAM", "Shared", "Paged", "GPU%", "3D", "Copy", "Video", "RAM", "CPU%" })
            table.AddColumn(new TableColumn($"[bold]{h}[/]").RightAligned());

        foreach (var r in rows.OrderByDescending(x => x.Vram).ThenByDescending(x => x.Gpu ?? 0).Take(top))
        {
            string kc = r.Kind == "app" ? "deepskyblue1" : r.Kind == "browser" ? "blue" : "grey";
            table.AddRow(
                r.Pid.ToString(), Markup.Escape(r.Name), $"[{kc}]{r.Kind}[/]", r.Runtime,
                Mem(r.Vram),
                r.Shared > 0 ? $"[orange1]{Mem(r.Shared)}[/]" : "",
                r.Paged > 0 ? $"[grey]{Mem(r.Paged)}[/]" : "",
                r.Gpu is >= 0.5 ? $"[green]{Pct(r.Gpu)}[/]" : "",
                Pct(r.D3), Pct(r.Copy), Pct(r.Video),
                r.Ram is > 0 ? Mem(r.Ram.Value) : "",
                Pct(r.Cpu));
        }

        table.AddRow("", "[grey]unattributed[/]", "", "", Mem(unattr), "", "", "", "", "", "", "", "");
        return table;
    }
}

static class GpuXRay
{
    static readonly object Gate = new();
    static GpuXRaySampler? _sampler;
    static string? _error;
    static IRenderable? _cache;
    static DateTime _cacheAt = DateTime.MinValue;
	static GpuXRaySampler.Row[] _snapRows = Array.Empty<GpuXRaySampler.Row>();
    static GpuXRayVram? _snapVram;
    static string? _snapErr;
    static DateTime _snapAt = DateTime.MinValue;

    /// <summary>Dados crus para o deck desenhar na grade (cache de 900 ms).</summary>
    public static bool Snapshot(out GpuXRaySampler.Row[] rows, out GpuXRayVram vram, out string? error)
    {
        lock (Gate)
        {
            if ((DateTime.UtcNow - _snapAt).TotalMilliseconds >= 900)
            {
                try
                {
                    _sampler ??= new GpuXRaySampler();
                    _sampler.Sample(40);
                    _snapRows = _sampler.Top.ToArray();
                    _snapVram = _sampler.Breakdown;
                    _snapErr = null;
                }
                catch (Exception ex) { _snapErr = ex.Message; }
                _snapAt = DateTime.UtcNow;
            }
            rows = _snapRows;
            vram = _snapVram ?? new GpuXRayVram(0, 0, 0, 0, 0, 0, 0, 0);
            error = _snapErr;
            return error == null;
        }
    }
    /// <summary>Tela GPU XRAY do deck: resumo de VRAM + tabela por processo (cache de 1 s).</summary>
    public static IRenderable Build(int top = 12)
    {
        lock (Gate)
        {
            if (_cache != null && (DateTime.UtcNow - _cacheAt).TotalMilliseconds < 900) return _cache;

            try
            {
                _sampler ??= new GpuXRaySampler();
                var table = _sampler.Sample(top);
                var b = _sampler.Breakdown;
                string M(double v) => GpuXRaySampler.Mem(v);

                var summary = new Markup(
                    $"[grey]ADAPTER[/] {M(b.Adapter)}  " +
                    $"[deepskyblue1]APP[/] {M(b.App)}  " +
                    $"[grey]DWM[/] {M(b.Compositor)}  " +
                    $"[blue]BROWSER[/] {M(b.Browser)}  " +
                    $"[grey]SYS[/] {M(b.System)}  " +
                    $"[grey]KERNEL[/] {M(b.Kernel)}  " +
                    $"[orange1]SHARED[/] {M(b.Shared)}  " +
                    $"[grey]UNATTR[/] {M(b.Unattributed)}");

                _cache = new Rows(summary, new Rule().RuleStyle("grey"), table);
            }
            catch (Exception ex)
            {
                _error = ex.Message;
                _cache = new Markup($"[red]GPU XRAY indisponível:[/] {Markup.Escape(_error)}");
            }

            _cacheAt = DateTime.UtcNow;
            return _cache;
        }
    }
}

