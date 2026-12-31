// ===== WorkloadTracker.cs =====
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace SaladXRayPanel
{
	public static class WorkloadTracker
	{
		public const int PANEL_WIDTH = 25;   // = PULSE_SIDE_PANEL_WIDTH (borda 2 + tabela 23 = 8 + 12 + 3)

		enum Kind { Unknown, Bandwidth, Gpu, Cpu, Miner, Ncw }

		// End == null -> rodando
		sealed record Entry(string Key, string Id, Kind Kind, DateTime Start, DateTime? End);

		static readonly object _l = new();
		static readonly Dictionary<string, Kind> _kinds = new();     // id8 -> tipo, aprendido do log
		sealed class Inst { public string Id = ""; public DateTime Start; public DateTime? End; public DateTime LastSeen; }
		sealed class Wl   { public string Key = ""; public Kind Kind; public List<Inst> Insts = new(); public DateTime Last; }
		sealed record InstV(string Id, DateTime Start, DateTime End, bool Real);
		sealed record Sess(string Key, Kind Kind, DateTime Start, DateTime End, bool EndReal, List<InstV> Insts);

		static readonly Dictionary<string, Wl> _wl = new();           // workload -> instâncias
		const int MAX_INST = 8;                                       // linhas de instância por tabela
		static readonly Dictionary<string, Entry> _live = new();     // vistos em "Workload Received" desde o último bloco
		static List<Entry> _running = new();                         // Running do último bloco completo
		static List<Entry> _blockRunning = new();
		static bool _inBlock, _inRecv;
		static string _lastCompat = "";
		static string _jobId = "", _bwId = "";

		static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

		// valor do "Predicted Earnings Report", por workload (id8 -> texto como veio no log)
		static readonly Dictionary<string, string> _pred = new();

		static readonly Regex RxPred = new(
			@"Predicted Earnings Report:\s*(?<v>-?\d+(?:[.,]\d+)?)\s+from\s+\((?<id>[0-9a-fA-F-]{8,36})\)",
			RegexOptions.Compiled);

		// chamar dentro do lock. O 1º valor fica; só um valor negativo é trocado por um não negativo.
		// A linha "Wallet: ... Predicted(2,88)" não casa (é da carteira, não do workload).
		static void CapturePred(string line)
		{
			if (!line.Contains("Predicted Earnings Report", StringComparison.Ordinal)) return;
			var m = RxPred.Match(line);
			if (!m.Success) return;

			string key = Key(m.Groups["id"].Value);
			string v = m.Groups["v"].Value.Replace(',', '.');
			if (_pred.TryGetValue(key, out var old) && !old.StartsWith("-", StringComparison.Ordinal)) return;
			_pred[key] = v;
		}

		static string PredText(string key)
		{
			lock (_l)
				return _pred.TryGetValue(key, out var s) ? "$" + s : "";
		}
		
		public static double PredictedNow()
		{
			lock (_l)
			{
				var run = _running
					.Concat(_live.Values.Where(x => _running.All(r => r.Key != x.Key)))
					.OrderByDescending(x => x.Start);

				foreach (var e in run)
					if (_pred.TryGetValue(e.Key, out var s)
						&& double.TryParse(s, NumberStyles.Float, Inv, out var v))
						return v;
			}
			return 0;
		}

// ícone do tipo da entrada que gerou o PredictedNow()
public static string PredictedIconNow()
{
	lock (_l)
	{
		var run = _running
			.Concat(_live.Values.Where(x => _running.All(r => r.Key != x.Key)))
			.OrderByDescending(x => x.Start);

		foreach (var e in run)
			if (_pred.TryGetValue(e.Key, out var s)
				&& double.TryParse(s, NumberStyles.Float, Inv, out _))
			{
				var k = Resolve(e).Kind;
				return k == Kind.Unknown ? "" : Icon(k);
			}
	}
	return "";
}

// ícones dos tipos em execução agora, separados por "+"
public static string RunningIconsNow()
{
	lock (_l)
	{
		return string.Join("+", _running
			.Concat(_live.Values.Where(x => _running.All(r => r.Key != x.Key)))
			.Select(e => Resolve(e).Kind)
			.Where(k => k != Kind.Unknown)
			.Distinct()
			.OrderBy(k => k)
			.Select(Icon));
	}
}

		// valor alinhado à direita (1 espaço de folga), em verde; vazio = só espaços
		static string ValCell(string v, int w)
		{
			if (v.Length == 0) return new string(' ', w);
			if (v.Length > w - 1) v = v[..(w - 1)];
			return new string(' ', w - v.Length - 1) + "\u0001bold springgreen2\u0002" + v + "\u0003" + " ";
		}

		static readonly Regex RxTs = new(
			@"^(\d{4}-\d{2}-\d{2}[ T]\d{2}:\d{2}:\d{2})(?:\.\d+)?\s*([+-]\d{2}:\d{2})?", RegexOptions.Compiled);

		static readonly Regex RxCompat = new(@"\b(CPU|GPU)\s+HardwareCompatibility", RegexOptions.Compiled | RegexOptions.IgnoreCase);

		// (id -> nome, tipo)
		static readonly Regex RxRecv = new(
			@"(?<id>[0-9a-fA-F][0-9a-fA-F-]{7,35})\s*->\s*(?<name>[^\r\n]+?)\s*(?:,\s*(?<type>[^,)\r\n]*?))?\s*\)?\s*$",
			RegexOptions.Compiled);

		// id: Running(Ready, Started) - StartedAt ... for ...
		// id: [jobId]:Stopped(...) - RanAt ... for ...
		static readonly Regex RxState = new(
			@"^\s*(?<id>[0-9a-fA-F-]{8,36}):\s*(?:\[(?<job>[0-9A-Za-z]+)\]:)?(?<state>\w+)\(.*?\)\s*-\s*(?<kw>StartedAt|RanAt)\s+(?<at>\S+)(?:\s+for\s+(?<dur>.+?))?\s*$",
			RegexOptions.Compiled | RegexOptions.IgnoreCase);

		static readonly Regex RxMiner = new(
			@"miner|t-?rex|xmrig|rigel|kawpow|ethminer|phoenix", RegexOptions.Compiled | RegexOptions.IgnoreCase);
		
		static readonly Regex RxPair = new(@"(?<wl>[0-9a-f]{8}):(?<inst>[0-9a-f]{8}):",
			RegexOptions.Compiled | RegexOptions.IgnoreCase);
		
		// ---- workloads SEM instância (bandwidth): início = StartedAt, fim = última menção ----
		sealed class Open { public DateTime Start, Last; }
		sealed class Gone { public string Key = ""; public DateTime Start, End; }

		static readonly Dictionary<string, Open> _open = new();            // listados no último desired state
		static readonly List<Gone> _gone = new();                          // encerrados (fim = última menção)
		static readonly Dictionary<string, DateTime> _startedAt = new();   // key -> StartedAt do bloco de estados
		static DateTime _trackLast;
		const int REOPEN_MIN = 50;                                         // mesmo ID de volta em <= 15 min = continua

		static readonly Regex RxDesId = new(@"Workload\((?<id>[0-9a-fA-F]{8})", RegexOptions.Compiled);

		static void NoteStarted(string line)   // chamar dentro do lock
		{
			var m = RxState.Match(line);
			if (!m.Success || !m.Groups["state"].Value.Equals("Running", StringComparison.OrdinalIgnoreCase)) return;
			if (!DateTime.TryParse(m.Groups["at"].Value, Inv,
					DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc)) return;
			_startedAt[Key(m.Groups["id"].Value)] = utc.ToLocalTime();
		}

		static DateTime WlStart(string key, DateTime fallback)
		{
			lock (_l)
				if (_open.TryGetValue(key, out var o) && o.Start != default && o.Start < fallback)
					return o.Start;
			return fallback;
		}

		static void Track(string line)         // chamar dentro do lock
		{
			if (!RxTs.IsMatch(line)) return;
			DateTime t = LineTime(line);
			if (t < _trackLast) return;        // releitura de linha antiga
			_trackLast = t;

			if (line.Contains("Received desired state from matrix", StringComparison.Ordinal))
			{
				var ids = new HashSet<string>(RxDesId.Matches(line).Select(x => x.Groups["id"].Value.ToLowerInvariant()));

				// sumiu da lista: fecha na última menção
				foreach (var k in _open.Keys.Where(k => !ids.Contains(k)).ToList())
				{
					var o = _open[k]; _open.Remove(k);
					_gone.Add(new Gone { Key = k, Start = o.Start, End = o.Last });
				}
				if (_gone.Count > 100) _gone.RemoveRange(0, _gone.Count - 100);

				// entrou / voltou
				foreach (var k in ids)
				{
					if (_open.ContainsKey(k)) continue;
					var g = _gone.LastOrDefault(x => x.Key == k);
					if (g != null && (t - g.End).TotalMinutes <= REOPEN_MIN)
					{
						_gone.Remove(g);       // o Salad se recuperou: mesma sessão
						_open[k] = new Open { Start = g.Start, Last = t };
						continue;
					}
					DateTime s = _startedAt.TryGetValue(k, out var sa) && sa <= t ? sa : t;
					_open[k] = new Open { Start = s, Last = t };
				}
			}

			// última menção: qualquer linha que cite o ID de um workload aberto
			foreach (var kv in _open)
				if (t > kv.Value.Last && line.Contains(kv.Key, StringComparison.Ordinal)) kv.Value.Last = t;
		}
		
		// ------------------------------------------------------------------
		// ENTRADA: chame com TODA linha física do log (inclusive as tabuladas,
		// sem timestamp), ANTES de qualquer filtro por timestamp.
		// ------------------------------------------------------------------
		public static void Feed(string line)
		{
			if (string.IsNullOrWhiteSpace(line)) return;
			lock (_l)
			{
				bool stamped = RxTs.IsMatch(line);

				if (line.Contains("OrchestrationEvent: Workloads", StringComparison.Ordinal)) ResetBatch();
				var cm = RxCompat.Match(line);	
				if (cm.Success) ApplyCompat(cm.Groups[1].Value);

				if (line.Contains("Workload Instance States", StringComparison.OrdinalIgnoreCase))
				{
					_inBlock = true;
					_blockRunning = new List<Entry>();
					return;
				}
				if (_inBlock)
				{
					if (!stamped) { ParseState(line); return; }
					_inBlock = false;                       // linha com timestamp = fim do bloco
					_running = _blockRunning;
					_live.Clear();
				}

				CapturePred(line);
				Track(line);
				CaptureInstance(line);
				
				if (stamped) _inRecv = line.Contains("Received", StringComparison.Ordinal);
				if (_inRecv || line.Contains("Received", StringComparison.Ordinal))
				{
					var m = RxRecv.Match(line);
					if (m.Success) OnReceived(m, line);
				}
			}
		}

public static void Sync(string jobId, string computeWorkloadType, bool isBandwidthActive, string bandwidthId)
{
	lock (_l)
	{
		string j = (jobId ?? "").Trim();
		if (j.Length == 0 || j.StartsWith("Pending", StringComparison.OrdinalIgnoreCase)) j = "";
		_jobId = j.Length > 8 ? j[..8] : j;

		string b = isBandwidthActive ? (bandwidthId ?? "").Trim() : "";
		_bwId = b.Length > 8 ? b[..8] : b;

		// aprende o tipo (o histórico usa _kinds quando o workload para)
		foreach (var e in _running.Concat(_live.Values))
		{
			var r = Resolve(e);
			if (r.Kind == Kind.Unknown) continue;
			if (_kinds.TryGetValue(e.Key, out var oldK) && oldK == Kind.Miner) continue;
			_kinds[e.Key] = r.Kind;
			if (r.Id.Length >= 8 && !(_kinds.TryGetValue(Key(r.Id), out var oldI) && oldI == Kind.Miner))
				_kinds[Key(r.Id)] = r.Kind;
		}
	}
}

// Mesmo padrão do legacy: container = jobId, bandwidth = bandwidthId
static bool Same(string a, string b) =>
	a.Length > 0 && b.Length > 0 && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

static (string Id, Kind Kind) Resolve(Entry e)
{
	// 0) NCW: nunca empresta ID nem tipo
	if (e.Kind == Kind.Ncw) return (e.Id, Kind.Ncw);

	// 1) é o bandwidth (pelo ID do legacy ou pela classificação do log)
	if (Same(e.Key, _bwId) || e.Kind == Kind.Bandwidth)
		return (_bwId.Length > 0 && Same(e.Key, _bwId) ? _bwId : e.Id, Kind.Bandwidth);

	// 2) é o container atual: só ele usa _jobId e _cKind
	if (Same(e.Key, _jobId))
	{
		if (e.Kind == Kind.Miner
			|| (_kinds.TryGetValue(e.Key, out var kn) && kn == Kind.Miner))
			return (_jobId, Kind.Miner);
		return (_jobId, _kinds.TryGetValue(e.Key, out var kc) && kc != Kind.Unknown ? kc : e.Kind);
	}

	// 3) qualquer outra entrada fica com o que o log disse, sem emprestar ID nem tipo
	return (e.Id, e.Kind);
}


		static readonly List<string> _pending = new();   // containers sem tipo, aguardando a linha de compat

		// aprende o tipo de uma linha "Workload Received". Chamar dentro do lock.
		static string LearnKind(Match m)
		{
			string key  = Key(m.Groups["id"].Value);
			string name = m.Groups["name"].Value.Trim();
			string type = m.Groups["type"].Success ? m.Groups["type"].Value : "";

			var kind = m.Value.Contains("Node Compatibility", StringComparison.OrdinalIgnoreCase)
				? Kind.Ncw
				: Classify(name, type);                      // Bandwidth / Miner pelo nome; "container" dá Unknown                 // Bandwidth / Miner pelo nome; "container" dá Unknown
			if (kind != Kind.Unknown) _kinds[key] = kind;
			else if (!_kinds.ContainsKey(key))
			{
				if (_batchCompat != Kind.Unknown) _kinds[key] = _batchCompat;   // compat veio antes
				else if (!_pending.Contains(key)) _pending.Add(key);            // compat vem depois
			}
			return key;
		}

		static Kind _batchCompat = Kind.Unknown;   // CPU/GPU Compatibility do lote atual

		static void ResetBatch()                   // mesmo marco do legacy: "OrchestrationEvent: Workloads"
		{
			_batchCompat = Kind.Unknown;
			_pending.Clear();
		}

		static void ApplyCompat(string t)
		{
			_lastCompat = t.ToUpperInvariant();
			var k = _lastCompat == "CPU" ? Kind.Cpu : Kind.Gpu;
			_batchCompat = k;
			foreach (var p in _pending)
			{
				_kinds[p] = k;
				if (_live.TryGetValue(p, out var e)) _live[p] = e with { Kind = k };
			}
			_pending.Clear();
		}

		static void OnReceived(Match m, string line)
		{
			string key = LearnKind(m);
			var kind = _kinds.TryGetValue(key, out var kk) ? kk : Kind.Unknown;

			if (_live.ContainsKey(key) || _running.Any(r => r.Key == key)) return;
			_live[key] = new Entry(key, key, kind, LineTime(line), null);
		}

		static void ParseState(string line)
		{
			if (line.Contains("never ran", StringComparison.OrdinalIgnoreCase) ||
				line.Contains("ndm", StringComparison.OrdinalIgnoreCase) ||
				line.Contains("systemin", StringComparison.OrdinalIgnoreCase)) return;

			var m = RxState.Match(line);
			if (!m.Success) return;
			if (!DateTime.TryParse(m.Groups["at"].Value, Inv,
					DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc)) return;

			DateTime start = utc.ToLocalTime();
			string key = Key(m.Groups["id"].Value);
			string job = m.Groups["job"].Success ? m.Groups["job"].Value : "";
			bool ncw = job.Equals("NCW", StringComparison.OrdinalIgnoreCase);
			string show = job.Length >= 8 ? job[..8] : ncw ? "NCW" : key;

			Kind kind = ncw ? Kind.Ncw
					  : _kinds.TryGetValue(key, out var k) ? k
					  : job.Length >= 8 && _kinds.TryGetValue(Key(job), out var k2) ? k2 : Kind.Unknown;
			if (ncw) _kinds[key] = Kind.Ncw;

			if (m.Groups["state"].Value.Equals("Running", StringComparison.OrdinalIgnoreCase))
			{
				_startedAt[key] = start;
				_blockRunning.Add(new Entry(key, show, kind, start, null));
			}
		}

		// Início = 1º "install pipeline" do par. Fim = 1º "Stopping" (fallback: DeleteContainerAsync).
		// Horário = timestamp da própria linha (já vem com -03:00).
		static void CaptureInstance(string line)
		{
			bool started  = line.Contains("went through the install pipeline", StringComparison.OrdinalIgnoreCase);
			bool stopping = line.Contains("WLStoppingStatusEvent", StringComparison.Ordinal);
			bool deleted  = line.Contains("DeleteContainerAsync", StringComparison.Ordinal);
			if (!started && !stopping && !deleted) return;

			var m = RxPair.Match(line);
			if (!m.Success) return;

			string wl = m.Groups["wl"].Value.ToLowerInvariant();
			string id = m.Groups["inst"].Value.ToLowerInvariant();
			DateTime t = LineTime(line);

			if (!_wl.TryGetValue(wl, out var w)) _wl[wl] = w = new Wl { Key = wl };
			if (t > w.Last) w.Last = t;                        // última atividade do workload

			var i = w.Insts.FirstOrDefault(x => x.Id == id);
			bool created = i == null;
			if (created) { i = new Inst { Id = id }; w.Insts.Add(i); }

			if (t > i.LastSeen) i.LastSeen = t;                 // batimento (a linha do pipeline repete a cada ~5 min)
			if (started) { if (i.Start == default || t < i.Start) i.Start = t; }
			else if (i.End == null || t < i.End) i.End = t;

			if (created) Prune();                              // só depois do Start gravado

		}

		// Histórico ao abrir o app: só captura instâncias, não mexe no RUNNING.
		public static string Preload(string folder)
		{
			int files = 0, lines = 0;
			string err = "";
			try
			{
				foreach (var f in new DirectoryInfo(folder).GetFiles("*.txt").OrderBy(x => x.Name))
				{
					using var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
					using var sr = new StreamReader(fs);
					string ln;
					lock (_l)
						while ((ln = sr.ReadLine()) != null)
						{
							if (ln.Contains("OrchestrationEvent: Workloads", StringComparison.Ordinal)) ResetBatch();
							if (ln.Contains("HardwareCompatibility", StringComparison.Ordinal))
							{
								var cm = RxCompat.Match(ln);
								if (cm.Success) ApplyCompat(cm.Groups[1].Value);
							}
							else if (ln.Contains("Workload Received:", StringComparison.Ordinal))
							{
								var rm = RxRecv.Match(ln);
								if (rm.Success) LearnKind(rm);
							}
							if (ln.Contains(": Running(", StringComparison.Ordinal)) NoteStarted(ln);
							CapturePred(ln);
							Track(ln);
							CaptureInstance(ln); lines++;
						}
					files++;
				}
			}
			catch (Exception e) { err = e.GetType().Name + ": " + e.Message; }

			lock (_l) _pending.Clear();   // sobra do último arquivo não deve vazar para o ao vivo
			lock (_l)
				return $"folder={folder} files={files} lines={lines} wl={_wl.Count} inst={_wl.Values.Sum(w => w.Insts.Count)} err={err}";
		}


		static void Prune()
		{
			foreach (var w in _wl.Values)
			{
				w.Insts.Sort((a, b) => a.Start.CompareTo(b.Start));
				if (w.Insts.Count > 60) w.Insts.RemoveRange(0, w.Insts.Count - 60);
			}
			// apaga o que ficou parado há mais tempo (última atividade), nunca por início
			if (_wl.Count > 300)
				foreach (var k in _wl.OrderBy(x => x.Value.Last).Take(_wl.Count - 250).Select(x => x.Key).ToList())
					_wl.Remove(k);
		}

static bool IsRunKey(string key) => _running.Any(r => r.Key == key) || _live.ContainsKey(key);

// sessões (rodando primeiro, depois as encerradas, mais recentes primeiro). Chamar dentro do lock.
static List<Sess> BuildSessions()
{
	var res = new List<Sess>();
	var now = DateTime.Now;
	foreach (var w in _wl.Values)
	{
		var kind = w.Kind != Kind.Unknown ? w.Kind
				 : _kinds.TryGetValue(w.Key, out var k) ? k : Kind.Unknown;

		var ord = w.Insts.Where(x => x.Start != default).OrderBy(x => x.Start).ToList();
		if (ord.Count == 0) continue;

		bool isRun = IsRunKey(w.Key);   // rodando: a última instância cresce até agora

		var vs = ord.Select(x => new InstV(
			x.Id, x.Start,
			x.End ?? (isRun && x == ord[^1] ? now : (x.LastSeen > x.Start ? x.LastSeen : x.Start)),
			x.End != null)).ToList();
		res.Add(new Sess(w.Key, kind, vs[0].Start, vs.Max(v => v.End), vs.All(v => v.Real), vs));
	}
	foreach (var g in _gone)
	{
		if (_open.ContainsKey(g.Key) || IsRunKey(g.Key)) continue;
		if (_wl.TryGetValue(g.Key, out var w0) && w0.Insts.Any(x => x.Start != default)) continue; // as instâncias já cobrem
		var gk = _kinds.TryGetValue(g.Key, out var kk) ? kk : Kind.Unknown;
		res.Add(new Sess(g.Key, gk, g.Start, g.End, false, new List<InstV>()));   // EndReal=false -> "~"
	}

	// rodando sem instância no log (bandwidth, NCW...): entra como os demais
	foreach (var re in _running.Concat(_live.Values))
	{
		if (res.Any(s => s.Key == re.Key)) continue;
		var rk = Resolve(re).Kind;
		if (rk == Kind.Unknown && _kinds.TryGetValue(re.Key, out var rkk)) rk = rkk;
		res.Add(new Sess(re.Key, rk, WlStart(re.Key, re.Start), now, false, new List<InstV>()));
	}

	return res.OrderByDescending(s => IsRunKey(s.Key)).ThenByDescending(s => s.End).Take(20).ToList();
}

		// ------------------------------------------------------------------
		// SAÍDA: panel de 25 colunas (running em cima, últimos 5 embaixo)
		// ------------------------------------------------------------------
		public static IRenderable BuildPanel()
		{
			List<Entry> run;
			lock (_l)
			{
				run = _running
					.Concat(_live.Values.Where(e => _running.All(r => r.Key != e.Key)))
					.OrderBy(e => e.Start).ToList();
			}

			var stack = new List<IRenderable> { BuildMtxPanel(run.Count), new Markup("") };

			stack.Add(BuildRunning(run, DateTime.Now));

			return new Panel(new Rows(stack))
			{
				Header = new PanelHeader("[bold paleturquoise1] SALAD WORKLOADS [/]", Justify.Center),
				Border = BoxBorder.Square,
				BorderStyle = new Style(Color.BlueViolet, decoration: Decoration.Bold),
				Padding = new Padding(0, 1, 0, 1),
				Width = PANEL_WIDTH
			};
		}

		const int RUN_IN = 21;   // miolo da caixa: 8 + 1 + 3 + 1 + 8

		static string Fit8(string s) => (s ?? "").PadRight(8)[..8];

		// ícone em 3 colunas (emoji largo = 2 colunas)
		static int CellW(string s)
		{
			int w = 0;
			for (int i = 0; i < s.Length; i++)
			{
				char c = s[i];
				if (c == '\uFE0F' || char.IsLowSurrogate(c)) continue;
				if (char.IsHighSurrogate(c)) { w += 2; continue; }            // emoji fora do BMP = 2 colunas
				w += (i + 1 < s.Length && s[i + 1] == '\uFE0F') ? 2 : 1;      // ⚙️ (símbolo + FE0F) = 2 colunas
			}
			return w;
		}


		// ícone colado à esquerda, completa com espaços até 3 colunas
		static string IconCell(Kind k)
		{
			string ic = Icon(k);
			int sp = Math.Max(0, 3 - CellW(ic));
			return ic + new string(' ', sp);
		}
		
		static string RunDur(TimeSpan t)
		{
			if (t < TimeSpan.Zero) t = TimeSpan.Zero;
			return t.TotalDays >= 1
				? $"{(int)t.TotalDays}d {t.Hours:00}:{t.Minutes:00}:{t.Seconds:00}"
				: $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
		}

static string BandwidthHeader(string node)
{
	node = string.IsNullOrWhiteSpace(node) ? "sgs-node" : node;

	// 🌐 + espaço + nó + espaço + 📡  =  2 + 1 + nó + 1 + 2
	int max = RUN_IN - 6;
	if (node.Length > max) node = node.Substring(0, max - 1) + "…";

	string plain = "🌐 " + node + " 📡";                  // só para medir
	int w = CellW(plain);
	int l = Math.Max(0, (RUN_IN - w) / 2);
	int r = Math.Max(0, RUN_IN - w - l);

	return "│" + new string(' ', l)
		 + "🌐 " + "\u0001" + "bold blue" + "\u0002" + node + "\u0003" + " 📡"
		 + new string(' ', r) + "│";
}


static string ContainerHeader(Kind k)
{
	var (label, style) = k switch
	{
		Kind.Gpu   => ("GPU",   "bold orange1"),
		Kind.Cpu   => ("CPU",   "bold silver"),
		Kind.Miner => ("MINER", "bold yellow"),
		Kind.Ncw   => ("NCW",   "bold mediumpurple3"),
		_          => ("",      "bold grey50")
	};

	string name = (label.Length > 0 ? label + " " : "") + "CONTAINER";

	// 📦 (2) + espaço + nome + espaço + ⚡ (2)
	int w = 2 + 1 + name.Length + 1 + 2;
	int l = Math.Max(0, (RUN_IN - w) / 2);
	int r = Math.Max(0, RUN_IN - w - l);

	return "│" + new string(' ', l)
		 + "📦 " + "\u0001" + style + "\u0002" + name + "\u0003"
		 + " " + "\u0001bold yellow\u0002⚡\u0003"
		 + new string(' ', r) + "│";
}

const int MAX_RUNS = 4;   // linhas de Runs por workload (as mais velhas viram "+N old")

// Runs do workload: mais velha primeiro. Só a última instância sem End conta como rodando.
static List<(bool Live, bool Approx, TimeSpan Dur)> RunsOf(string key, Kind kind, DateTime now)
{
	var res = new List<(bool Live, bool Approx, TimeSpan Dur)>();
	if (kind == Kind.Bandwidth || kind == Kind.Ncw) return res;   // sem par workload:instância no log

	lock (_l)
	{
		if (!_wl.TryGetValue(key, out var w)) return res;
		var ord = w.Insts.Where(x => x.Start != default).OrderBy(x => x.Start).ToList();
		for (int i = 0; i < ord.Count; i++)
		{
			var x = ord[i];
			if (i == ord.Count - 1 && x.End == null)
			{
				res.Add((true, false, now - x.Start));            // rodando: cresce ao vivo
				continue;
			}
			DateTime end = x.End ?? (x.LastSeen > x.Start ? x.LastSeen : x.Start);
			res.Add((false, x.End == null, end - x.Start));       // cravada (~ se o log perdeu o Stopping)
		}
	}
	return res;
}

static readonly Regex RxBadge = new("\u0001(.*?)\u0002(.*?)\u0003", RegexOptions.Compiled);

// "Workload" em 8 colunas, com fundo pela cor do tipo (marcado com sentinelas, resolvido em Paint)
static string WlBadge(Kind k)
{
	string st = k switch
	{
		Kind.Gpu       => "bold black on orange1",
		Kind.Bandwidth => "bold black on dodgerblue2",
		Kind.Cpu       => "bold black on silver",
		Kind.Miner     => "bold black on yellow",
		Kind.Ncw       => "bold white on mediumpurple3",
		_              => "bold black on grey50"
	};
	return "\u0001" + st + "\u0002Workload\u0003";
}

// as 3 cores num lugar só
const string C_PBORDER = "#9333EA";
const string C_BORDER = "mediumPurple1";
const string C_TEXT   = "white";
const string C_TITLE  = "paleturquoise1 bold";

// History
const string H_TITLE  = "bold #F8FAFC";   // WORKLOAD HISTORY
const string H_PAGER  = "#00FFFF";        // ◄ 1/4 ►
const string H_RUN    = "bold #FACC15";   // badge Running
const string H_HEAD   = "#94A3B8";        // Instances / Start / End / Dur
const string H_ID     = "#7DD3FC";        // id da instância
const string H_ACTIVE = "#F1F5F9";        // instância que rodou
const string H_ZERO   = "#64748B";        // instância zerada (0h00m)

// pinta um trecho já com a largura da célula (usa o mesmo mecanismo do WlBadge)
static string Seg(string style, string text) => "\u0001" + style + "\u0002" + text + "\u0003";

static bool IsBox(char c) => c >= '\u2500' && c <= '\u257F';

static string PaintLine(string x, string textColor)
{
	var sb = new System.Text.StringBuilder();
	int i = 0;
	while (i < x.Length)
	{
		if (x[i] == '\u0001')                       // badge: não mexe, só escapa
		{
			int end = x.IndexOf('\u0003', i);
			if (end < 0) end = x.Length - 1;
			sb.Append(Markup.Escape(x.Substring(i, end - i + 1)));
			i = end + 1;
			continue;
		}

		bool box = IsBox(x[i]);
		int j = i;
		while (j < x.Length && x[j] != '\u0001' && IsBox(x[j]) == box) j++;

		string run = Markup.Escape(x.Substring(i, j - i));
		sb.Append(box || run.Trim().Length == 0
			? (box ? $"[{C_BORDER}]{run}[/]" : run)   // espaços ficam sem tag
			: $"[{textColor}]{run}[/]");
		i = j;
	}
	return RxBadge.Replace(sb.ToString(), "[$1]$2[/]");
}

static IRenderable Paint(List<string> L) =>
	new Markup(string.Join("\n", L.Select((x, n) =>
		PaintLine(x, n == 0 ? C_TITLE : C_TEXT))));


// cabe em 8 colunas: "00:30:20" / "12d 05h"
static string Short(TimeSpan t)
{
	if (t < TimeSpan.Zero) t = TimeSpan.Zero;
	return t.TotalDays >= 1
		? $"{(int)t.TotalDays}d {t.Hours:00}h"
		: $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
}

// início da instância em execução (última sem End); null se não houver
static DateTime? InstStart(string key, Kind kind)
{
	if (kind == Kind.Bandwidth || kind == Kind.Ncw) return null;   // sem par workload:instância no log
	lock (_l)
	{
		if (!_wl.TryGetValue(key, out var w)) return null;
		var last = w.Insts.Where(x => x.Start != default).OrderBy(x => x.Start).LastOrDefault();
		return last != null && last.End == null ? last.Start : null;
	}
}

static string UpText(object u) => u switch
{
	null      => "--------",
	TimeSpan t => Short(t),
	_         => Fit8((Convert.ToString(u, Inv) ?? "").Trim().Length > 0 ? Convert.ToString(u, Inv).Trim() : "--------")
};

static IRenderable BuildMtxPanel(int jobs)
{
	const int IN = RUN_IN - 4;                           // miolo 17 -> moldura de 19 colunas
	const string PAD = "  ";                             // 2 + 19 + 2 = 23 = largura do Running
	string heart = SaladXRayPanel.Program.MatrixHeart();
	int hw = heart == "-" ? 1 : 2;                       // modo legacy troca o emoji por "-"

	// meio: "(2) jobs" / "(1) job" / "idle"
	string mid = jobs > 0 ? $"({jobs.ToString(Inv)}) job" + (jobs == 1 ? "" : "s") : "idle";
	string cm  = "\u0001" + (jobs > 0 ? "bold springgreen2" : "grey50") + "\u0002" + mid + "\u0003";

	string content = "🛰️ " + cm + " " + heart;
	int w = 2 + 1 + mid.Length + 1 + hw;                 // emoji = 2 colunas
	int l = Math.Max(0, (IN - w) / 2);
	int r = Math.Max(0, IN - w - l);

	const string T = " Matrix ";
	int tl = (IN - T.Length) / 2;
	int tr = IN - T.Length - tl;

	var L = new List<string>
	{
		PAD + "╭" + new string('─', tl) + T + new string('─', tr) + "╮" + PAD,
		PAD + "│" + new string(' ', l) + content + new string(' ', r) + "│" + PAD,
		PAD + "╰" + new string('─', IN) + "╯" + PAD
	};
	return Paint(L);
}

static string DlSize(double mb) =>
	mb >= 1024 ? $"{mb / 1024.0:0.00}G" : $"{mb:0}M";
	
static List<string> DlRows(dynamic d)
{
	const int W = RUN_IN - 2;                                  // 19 colunas de barra
	int f = (int)Math.Round(Math.Clamp((double)d.Pct, 0, 100) / 100.0 * W);

	string bar = "\u0001bold springgreen2\u0002" + new string('■', f) + "\u0003"
			   + "\u0001grey50\u0002" + new string('□', W - f) + "\u0003";

	var eta = TimeSpan.FromSeconds((int)d.EtaSecs);
	string etaTxt = eta.TotalHours >= 1 ? $"{(int)eta.TotalHours}h{eta.Minutes:00}m"
									  : $"{eta.Minutes}m{eta.Seconds:00}s";

	return new List<string>
	{
		"│ " + bar + " │",
		"│" + Cell($"{(double)d.Pct:0}% · ETA {etaTxt}", RUN_IN) + "│",
		"│" + Cell($"{DlSize(d.DoneMB)} / {DlSize(d.TotalMB)}", RUN_IN) + "│"
	};
}

static IRenderable BuildRunning(List<Entry> run, DateTime now)
{
	lock (_l)
	run = run.OrderBy(e => Resolve(e).Kind == Kind.Bandwidth ? 0 : 1)   // bandwidth sempre em cima
			 .ThenBy(e => e.Start)                                      // os demais: mais antigo primeiro
			 .ToList();
	string h8 = new string('─', 8), h3 = new string('─', 3);
	const string RUN_TITLE = " Running ";
	int tl = (RUN_IN - RUN_TITLE.Length) / 2;
	int tr = RUN_IN - RUN_TITLE.Length - tl;
	var L = new List<string> { "╭" + new string('─', tl) + RUN_TITLE + new string('─', tr) + "╮" };

	if (run.Count == 0) return new Text("");

	for (int i = 0; i < run.Count; i++)
	{
		var e = run[i];
		bool lastBlock = i == run.Count - 1;
		(string Id, Kind Kind) r;
		lock (_l) r = Resolve(e);

		string wl = Fit8(e.Key);
		string inst = e.Id != e.Key ? e.Id : (r.Id != e.Key ? r.Id : "--------");

		// relógios: workload | ⏱ | instância (no bandwidth: uptime do SGS)
		string wlClock = Short(now - WlStart(e.Key, e.Start));
		var iStart = InstStart(e.Key, r.Kind);
		string instClock = iStart.HasValue ? Short(now - iStart.Value) : "--------";

		string head = "Instance";
		if (r.Kind == Kind.Bandwidth)
		{
			var sg = SaladXRayPanel.Program.SgsNow;
			head = "BW-Share";
			string bps = Convert.ToString(sg.Speed, Inv)?.Trim() ?? "";
			inst = bps.Length > 0 ? bps : "--------";
			instClock = UpText(sg.Uptime);   // uptime em cima do nó
			wlClock   = sg.Online ? "Online" : "Offline";   // status do SGS em cima do Workload
		}
		
		L.Add(r.Kind == Kind.Bandwidth
			? BandwidthHeader(SaladXRayPanel.Program.SgsNow.Node)
			: ContainerHeader(r.Kind));
		var dl = (r.Kind != Kind.Bandwidth && r.Kind != Kind.Ncw && Same(e.Key, _jobId))
			? SaladXRayPanel.Program.Download : null;

		if (dl != null)
		{
			L.Add("├" + new string('─', RUN_IN) + "┤");           // sem divisórias: barra ocupa a largura toda
			L.AddRange(DlRows(dl));
			L.Add("├" + h8 + "┬" + h3 + "┬" + h8 + "┤");
		}
		else
		{
			L.Add("├" + h8 + "┬" + h3 + "┬" + h8 + "┤");
			L.Add("│" + Cell(wlClock, 8) + "│⏱  │" + Cell(instClock, 8) + "│");
			L.Add("├" + h8 + "┼" + h3 + "┼" + h8 + "┤");
		}
		L.Add("│" + WlBadge(r.Kind) + "│" + IconCell(r.Kind) + "│" + Fit8(head) + "│");
		L.Add("├" + h8 + "┼" + h3 + "┼" + h8 + "┤");
		L.Add("│" + wl + "│🆔 │" + Fit8(inst) + "│");

		// entre blocos e no último: ┴ (fecha só por cima, sem grampinhos)
		L.Add(!lastBlock
			? "├" + h8 + "┴" + h3 + "┴" + h8 + "┤"
			: "╰" + h8 + "┴" + h3 + "┴" + h8 + "╯");
	}

	return Paint(L);
}


		static string Cell(string s, int w)   // centraliza por colunas reais (emoji = 2)
		{
			int n = CellW(s);
			int l = Math.Max(0, (w - n) / 2);
			return new string(' ', l) + s + new string(' ', Math.Max(0, w - n - l));
		}

		static string TopBorder(string t)
		{
			int tl = (RUN_IN - t.Length) / 2;
			return "╭" + new string('─', tl) + t + new string('─', RUN_IN - t.Length - tl) + "╮";
		}
		//last five 5
		public const int LAST5_W = 47;     // panel: 1 + 45 + 1
		const int L5_IN = 43;              // 9 + 1 + 12 + 1 + 12 + 1 + 7

		static string Dt(DateTime d, bool approx) =>
			(approx ? "~" : "") + d.ToString("dd/MM HH:mm", Inv);
			
		// célula do End de quem está rodando: "● running" centralizado, sem data
static string LiveCell(int w)
{
	const string T = "● running";
	int l = Math.Max(0, (w - T.Length) / 2);
	int r = Math.Max(0, w - T.Length - l);
	return new string(' ', l) + "\u0001bold #00FF66\u0002" + T + "\u0003" + new string(' ', r);
}	

		const int PAGE_SIZE = 5;     // workloads por página (20 no total = 4 páginas)
		static int _l5Page;          // página atual, começa em 0

		// ← = -1, → = +1. Devolve true se a página mudou (aí é só redesenhar).
		public static bool Last5Turn(int delta)
		{
			int n;
			lock (_l) n = BuildSessions().Count;
			int pages = Math.Max(1, (n + PAGE_SIZE - 1) / PAGE_SIZE);
			int p = Math.Clamp(_l5Page + delta, 0, pages - 1);
			if (p == _l5Page) return false;
			_l5Page = p;
			return true;
		}


		public static IRenderable BuildLast5Panel()
		{
			const int C1 = 9, C2 = 12, C3 = 12, C4 = 7;
			string h1 = new string('─', C1), h2 = new string('─', C2),
				   h3 = new string('─', C3), h4 = new string('─', C4);

			// workloads: mais novo em cima, mais velho embaixo (instâncias intactas)
			List<Sess> all;
HashSet<string> runKeys;
lock (_l)
{
	all = BuildSessions();   // já vem com os rodando primeiro
	runKeys = new HashSet<string>(all.Where(s => IsRunKey(s.Key)).Select(s => s.Key));
}

			int pages = Math.Max(1, (all.Count + PAGE_SIZE - 1) / PAGE_SIZE);
			_l5Page = Math.Clamp(_l5Page, 0, pages - 1);
			var done = all.Skip(_l5Page * PAGE_SIZE).Take(PAGE_SIZE).ToList();

			var L = new List<string>();
			if (done.Count == 0)
				L.Add(" none");

			for (int i = 0; i < done.Count; i++)
			{
				var s = done[i];

				TimeSpan total = s.Insts.Count > 0
					? TimeSpan.FromTicks(s.Insts.Sum(x => Math.Max(0, (x.End - x.Start).Ticks)))
					: s.End - s.Start;
				string tilde = s.EndReal ? "" : "~";

				if (runKeys.Contains(s.Key))
{
const string RT = "⚡";
int rw = 2;
int ra = (L5_IN - rw) / 2;
L.Add("╭" + new string('─', ra) + Seg(H_RUN, RT)
	+ new string('─', L5_IN - rw - ra) + "╮");
}
else
	L.Add("╭" + new string('─', L5_IN) + "╮");
				string ttl  = Icon(s.Kind) + " " + WlTitle(s.Kind);
				string lead = "   🆔  ";
				const int VW = 8;                                          // coluna do valor, à direita
				if (CellW(ttl) > L5_IN - CellW(lead) - VW) lead = " ";     // NCW: título maior, perde o enfeite
				L.Add("│" + lead + Cell(ttl, L5_IN - CellW(lead) - VW) + ValCell(PredText(s.Key), VW) + "│");
				L.Add("├" + h1 + "┬" + h2 + "┬" + h3 + "┬" + h4 + "┤");
				L.Add("│" + Cell(Fit8(s.Key), C1)
					+ "│" + Cell(Dt(s.Start, false), C2)
					+ "│" + (runKeys.Contains(s.Key) ? LiveCell(C3) : Cell(Dt(s.End, !s.EndReal), C3))
					+ "│" + Cell(tilde + Dur(total), C4) + "│");

				if (s.Insts.Count == 0) { L.Add("╰" + h1 + "┴" + h2 + "┴" + h3 + "┴" + h4 + "╯"); continue; }

				L.Add("├" + h1 + "┼" + h2 + "┼" + h3 + "┼" + h4 + "┤");
				L.Add("│" + Seg(H_HEAD, Cell("Instances", C1))
	+ "│" + Seg(H_HEAD, Cell("Start", C2))
	+ "│" + Seg(H_HEAD, Cell("End", C3))
	+ "│" + Seg(H_HEAD, Cell("Dur", C4)) + "│");
				L.Add("├" + h1 + "┼" + h2 + "┼" + h3 + "┼" + h4 + "┤");

				var ins = s.Insts.OrderByDescending(x => x.Start).ToList();   // mais nova em cima
				int skip = Math.Max(0, ins.Count - MAX_INST);

				foreach (var x in ins.Take(MAX_INST))
{
	var idur = x.End - x.Start;
	bool zero = idur < TimeSpan.FromMinutes(1);          // aparece como 0h00m
	string rowC = zero ? H_ZERO : H_ACTIVE;
	string idC  = zero ? H_ZERO : H_ID;

	// só a instância mais nova de um workload rodando fica "● running"
	bool live = runKeys.Contains(s.Key) && !x.Real && ReferenceEquals(x, ins[0]);

	// LiveCell já traz a própria cor: NÃO pode ir dentro de outro Seg
	string endCell = live
		? LiveCell(C3)
		: Seg(rowC, Cell(Dt(x.End, !x.Real), C3));

	L.Add("│" + Seg(idC,  Cell(x.Id.Length > 0 ? Fit8(x.Id) : "--------", C1))
		+ "│" + Seg(rowC, Cell(Dt(x.Start, false), C2))
		+ "│" + endCell
		+ "│" + Seg(rowC, Cell(Dur(idur), C4)) + "│");
}

				if (skip > 0)   // as mais velhas ficam embaixo
					L.Add("│" + Cell("…", C1) + "│" + Cell($"+{skip} older", C2) + "│" + Cell("", C3) + "│" + Cell("", C4) + "│");

				L.Add("╰" + h1 + "┴" + h2 + "┴" + h3 + "┴" + h4 + "╯");
			}

			var body = new Markup(string.Join("\n", L.Select(x => PaintLine(x, C_TEXT))));
			
			return new Panel(body)
			{
				Header = new PanelHeader(
					$"[{H_TITLE}]WORKLOAD HISTORY ·[/] "
					+ $"[{(_l5Page > 0 ? H_PAGER : "grey35")}]◄[/] "
					+ $"[{H_PAGER}]{_l5Page + 1}/{pages}[/] "
					+ $"[{(_l5Page < pages - 1 ? H_PAGER : "grey35")}]►[/]",
					Justify.Center),
				Border = BoxBorder.Square,
				BorderStyle = Style.Parse(C_PBORDER),
				Padding = new Padding(0, 0, 0, 0),
				Expand = false
			};
		}

		// ---------------- helpers ----------------
		static Kind Classify(string name, string type)
		{
			if (name.StartsWith("Bandwidth", StringComparison.OrdinalIgnoreCase)) return Kind.Bandwidth;
			if (RxMiner.IsMatch(name)) return Kind.Miner;                          // ajuste a lista se surgir outro miner
			if (type.Contains("CPU", StringComparison.OrdinalIgnoreCase)) return Kind.Cpu;
			if (type.Contains("GPU", StringComparison.OrdinalIgnoreCase)) return Kind.Gpu;
			return Kind.Unknown;
		}
		
		static string WlTitle(Kind k) => k switch
		{
			Kind.Gpu       => "GPU WORKLOAD",
			Kind.Cpu       => "CPU WORKLOAD",
			Kind.Bandwidth => "BW WORKLOAD",
			Kind.Miner     => "MINER WORKLOAD",
			Kind.Ncw       => "NODE COMPATIBILITY WORKLOAD",
			_              => "WORKLOAD"
		};
		
		static string Icon(Kind k) => k switch
		{
			Kind.Bandwidth => "🌐",
			Kind.Gpu => "🔥",
			Kind.Cpu => "⚙️",
			Kind.Miner => "⛏",
			Kind.Ncw => "🧩",
			_ => "▪"
		};

		static string Key(string id)
		{
			var s = id.Replace("-", "").ToLowerInvariant();
			return s.Length >= 8 ? s[..8] : s;
		}

		static DateTime LineTime(string line)
		{
			var m = RxTs.Match(line);
			if (!m.Success) return DateTime.Now;
			string s = m.Groups[1].Value + (m.Groups[2].Success ? " " + m.Groups[2].Value : "");
			return DateTimeOffset.TryParse(s, Inv, DateTimeStyles.None, out var o) ? o.LocalDateTime : DateTime.Now;
		}

		static TimeSpan? ParseDur(string s)
		{
			if (string.IsNullOrWhiteSpace(s)) return null;
			var ms = Regex.Matches(s, @"(\d+(?:\.\d+)?)\s*(d|h|m|s)(?![a-z])", RegexOptions.IgnoreCase);
			if (ms.Count == 0) return null;
			double min = 0;
			foreach (Match m in ms)
			{
				double v = double.Parse(m.Groups[1].Value, Inv);
				switch (char.ToLowerInvariant(m.Groups[2].Value[0]))
				{
					case 'd': min += v * 1440; break;
					case 'h': min += v * 60; break;
					case 'm': min += v; break;
					case 's': min += v / 60; break;
				}
			}
			return TimeSpan.FromMinutes(min);
		}

		// sem segundos, no máximo 8 colunas: "0h43m" / "3d 1h"
		static string Dur(TimeSpan t)
		{
			if (t < TimeSpan.Zero) t = TimeSpan.Zero;
			return t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours}h" : $"{(int)t.TotalHours}h{t.Minutes:00}m";
		}

		static string Start(DateTime s) => s.ToString("dd/MM HH:mm", Inv);

		// "~" = aproximado (início + duração arredondada do log). Mesmo dia: só a hora.
		static string End(DateTime s, DateTime e) =>
			"~" + (e.Date == s.Date ? e.ToString("HH:mm", Inv) : e.ToString("dd/MM HH:mm", Inv));
	}
}
