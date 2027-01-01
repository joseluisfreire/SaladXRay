#nullable disable
#pragma warning disable CA1416

using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Spectre.Console;
using Spectre.Console.Rendering;
using SaladXRay.Rendering;
using SaladXRayPanel.Models;
using SaladXRayPanel.Services;

namespace SaladXRayPanel
{
    partial class Program
    {
		static void ReleaseMemory()
		{
			GC.Collect(2, GCCollectionMode.Forced, true, true);
			GC.WaitForPendingFinalizers();
			GC.Collect(2, GCCollectionMode.Forced, true, true);
			try
			{
				using var p = System.Diagnostics.Process.GetCurrentProcess();
				p.MinWorkingSet = (IntPtr)(-1);   // devolve o working set ao Windows
			}
			catch { }
		}

		[System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
		static extern bool SetConsoleCtrlHandler(ConsoleCtrlDelegate handler, bool add);

		delegate bool ConsoleCtrlDelegate(uint ctrlType);

		// campo static, para o GC não coletar o delegate
		static ConsoleCtrlDelegate _ctrlHandler;

		static bool OnCtrl(uint type)
		{
			// 0=Ctrl+C, 1=Ctrl+Break, 2=fechar janela, 5=logoff, 6=shutdown
			var svc = hwSvc;
			try { svc?.FanAuto(); } catch { }   // primeiro o fan, que é rápido
			try { svc?.Dispose(); } catch { }
			return false;
		}
		
		const int W4_INDEX = 4;   // índice do W4 em WalletScreenIndex (ajuste se for outro)
		static bool showLScreen;
		static bool InW4() => !showGraphScreen && !showLScreen && WalletScreenIndex == W4_INDEX && hwSvc != null;

        static void SyncXrayGraphData()
        {
            var s = saladApiService.State;
            xrayGraphData.AppStartTime = appStartTime;
            xrayGraphData.PulseElapsedSeconds = (int)(DateTime.Now - s.LastPulseTimestamp).TotalSeconds;
            xrayGraphData.Last5MinPulseBuffer = s.Last5MinPulseBuffer;
            xrayGraphData.EarningHistoryPoints = s.EarningHistoryPoints;
            xrayGraphData.CurrentBalance = s.CurrentBalance;
            xrayGraphData.ProjectedDailyRate = s.ProjectedDailyRate;
            xrayGraphData.CurrentEarningRateHour = s.EstimatedHourlyRate;   // CER ($/h)
        }
		
static IRenderable Wrap(IRenderable r)
{
    var g = new Grid().Expand();
    g.AddColumn(new GridColumn());
    g.AddRow(r);
    return g;
}

static MenuScreen CurrentMenu() =>
    showLScreen ? MenuScreen.L :
    showGraphScreen ? MenuScreen.Graph :
    InW4() ? MenuScreen.W4 : MenuScreen.Legacy;

static IRenderable GetCurrentScreen(string logFile) =>
    MenuBar.Wrap(ScreenBody(logFile), CurrentMenu());

static IRenderable ScreenBody(string logFile)
{

    if (showLScreen && hwSvc != null)
    {
        SyncXrayGraphData();
        return Wrap(HardwareCard.BuildLScreen(hwSvc, xrayGraphData));
    }
    if (showGraphScreen && hwSvc != null)
    {
        SyncXrayGraphData();
        return Wrap(SaladXRay.Rendering.GraphBuilder.BuildGraphScreen(
            xrayGraphData,
            BuildPulseSidePanel()));
    }
    return RenderPanel(logFile);
}

				
		static System.Diagnostics.PerformanceCounter? _wsPriv;

		static string MemInfo()
		{
			using var p = System.Diagnostics.Process.GetCurrentProcess();
			try
			{
				_wsPriv ??= new System.Diagnostics.PerformanceCounter(
					"Process", "Working Set - Private", p.ProcessName, true);
				return $"SaladXray ~{(long)_wsPriv.NextValue() / 1048576}mb";
			}
			catch
			{
				return $"Mem={p.PrivateMemorySize64 / 1048576}mb";
			}
		}

		static async Task ApiPollLoopAsync()
		{
			var sched = new PollScheduler();

			while (true)
			{
				bool changed = false;
				try
				{
					if (saladApiService != null)
					{
						changed = await saladApiService.PollAsync();
						if (saladApiService.LastCallOk) sched.OnOk();
						else sched.OnError(saladApiService.RetryAfter);
					}
				}
				catch { sched.OnError(null); }

					List<(DateTime Ts, double Value)> snap;
					var buf = saladApiService?.State.Last5MinPulseBuffer;
					if (buf == null) snap = new();
					else lock (buf) snap = new List<(DateTime Ts, double Value)>(buf);

				var d = sched.NextDelay(DateTime.Now, snap);

		#if DEBUG
				try
				{
					File.AppendAllText(@"C:\temp\salad_api.log",
						$"{DateTime.Now:HH:mm:ss} POLL changed={changed} ok={saladApiService?.LastCallOk} pulses={snap.Count} delay={d.TotalSeconds:F0}s\n");
				}
				catch { }
		#endif

				await Task.Delay(d);
			}
		}

		
		static bool dbg;
		static volatile bool hwPolling;   // true enquanto o Poll roda em segundo plano
		static volatile bool envPolling;   // true enquanto o EnvironmentService roda em segundo plano
		
		static void T(string name, Action a)
		{
			if (!dbg) { a(); return; }
			Console.Write($"{name,-28}... ");
			var sw = System.Diagnostics.Stopwatch.StartNew();
			try { a(); Console.WriteLine($"{sw.ElapsedMilliseconds} ms"); }
			catch (Exception e) { Console.WriteLine($"{sw.ElapsedMilliseconds} ms ERR {e.GetType().Name}"); }
		}
		
		static async Task Main(string[] args)
		{
			dbg = args.Contains("--debug");
			Prof.Start(dbg);

			// UTF-8 ANTES de qualquer uso do AnsiConsole (o Bootstrap usa); o Spectre fixa a codificação na 1ª vez
			Console.OutputEncoding = System.Text.Encoding.UTF8;
			Spectre.Console.AnsiConsole.Profile.Encoding = System.Text.Encoding.UTF8;

			if (Bootstrap.Run(args)) return;   // relançou no wt: este processo encerra
			Prof.Mark("Bootstrap.Run (inclui prompts)");

			Console.CursorVisible = false;
			_ctrlHandler = OnCtrl;
			SetConsoleCtrlHandler(_ctrlHandler, true);
			Prof.Mark("console + ctrl handler");

			// LOAD CUSTOM FONTS
			var asm = typeof(Program).Assembly;
			foreach (var res in asm.GetManifestResourceNames()
						 .Where(n => n.EndsWith(".flf", StringComparison.OrdinalIgnoreCase)))
			{
				try
				{
					using var stream = asm.GetManifestResourceStream(res);
					using var ms = new System.IO.MemoryStream();
					stream.CopyTo(ms);
					ms.Position = 0;
					Fonts[System.IO.Path.GetFileNameWithoutExtension(res)] = FigletFont.Load(ms);
				}
				catch { }
			}

Prof.Mark($"fontes figlet ({Fonts.Count})");

string logsFolder = SaladLogDirectory + System.IO.Path.DirectorySeparatorChar;

T("RestoreInitialState",    () => RestoreInitialState(logsFolder));
Prof.Mark("RestoreInitialState");
T("UpdateSaladInfo",        UpdateSaladInfo);
Prof.Mark("UpdateSaladInfo");
T("DetectWindowsVersion",   DetectWindowsVersion);
Prof.Mark("DetectWindowsVersion");
T("InitializeCpuTelemetry", InitializeCpuTelemetry);
Prof.Mark("InitializeCpuTelemetry");

if (dbg)
{
	// o que o loop chama no ciclo 1 e no ciclo 10
	T("UpdateHostHardware", UpdateHostHardware);
	Prof.Mark("dbg: UpdateHostHardware");
	T("UpdateSgsInfo",      UpdateSgsInfo);
	Prof.Mark("dbg: UpdateSgsInfo");
	T("VM.UpdateWSLData",   VmTelemetryService.UpdateWSLData);
	Prof.Mark("dbg: VM.UpdateWSLData");
	T("VM.UpdateVhdxDisk",  VmTelemetryService.UpdateVhdxDiskUsage);
	Prof.Mark("dbg: VM.UpdateVhdxDisk");
}

hwSvc = new SaladXRayPanel.Services.HardwareService();
Prof.Mark("HardwareService ctor");
HwLog(hwSvc.Open());
Prof.Mark("hwSvc.Open");
HwLog(hwSvc.DumpSensors());
Prof.Mark("hwSvc.DumpSensors");
DeckHw.Source = hwSvc;
Config.Apply(xrayGraphData);
Prof.Mark("Config.Apply");
var envService = new EnvironmentService(new EnvironmentState(), SaladLogDirectory);
SaladXRayPanel.EventLog.Env = envService.State;
Prof.Mark("EnvironmentService ctor");

try { File.WriteAllText(@"C:\temp\preload.txt", WorkloadTracker.Preload(SaladLogDirectory)); } catch { }
Prof.Mark("WorkloadTracker.Preload (todos os logs)");

_ = Task.Run(ApiPollLoopAsync);
Prof.Mark("ApiPollLoopAsync iniciado");

if (dbg)
{
	Prof.Mark("fim da init (antes do Live)");
	Console.WriteLine();
	Prof.Show();
	Console.WriteLine("\nPress any key...");
	Console.ReadKey(true);
	dbg = false; // evita o T imprimir dentro do Live
}

			while (true)
			{
				string logFile = GetMostRecentLogFile(logsFolder);
				if (logFile == null) logFile = $"log-{DateTime.Now:yyyyMMdd}.txt (Not Found)";

				Console.Clear();
				Console.SetCursorPosition(0, 0);

				var firstScreen = GetCurrentScreen(logFile);
				Prof.Mark("GetCurrentScreen (frame inicial)");

				// Um único Live para a vida toda do app - nunca recriado
				await AnsiConsole.Live(firstScreen)
				
					.Cropping(VerticalOverflowCropping.Bottom)
					.StartAsync(async ctx =>
					{
						int loopCounter = 0;
						long lastMemTick = 0;
						void M(string n) { if (loopCounter == 0) Prof.Mark(n); }   // só mede o ciclo 1

						while (true)
						{
							try
							{
string foundLog = GetMostRecentLogFile(logsFolder);
								if (foundLog != null)
								{
									logFile = foundLog;
									ReadSaladLogs(logFile);
								}
								M("ciclo 1: ReadSaladLogs");

								if (loopCounter % 2 == 0)
								{
									VmTelemetryService.UpdateNetwork(isPullingState, ref totalPullingMB);
									UpdateSaladInfo();
									_ = FetchGpuDemandDataAsync();
								}
								M("ciclo 1: UpdateNetwork + SaladInfo");

								if (loopCounter % 2 == 1)
								{
									UpdateHostHardware();
								}

								if (hwSvc != null && !hwPolling)
								{
										hwPolling = true;
										var svc = hwSvc;
										_ = Task.Run(() =>
										{
												try
												{
														if (svc.Poll())
														{
																svc.RecordPower(xrayGraphData.PowerBuffer);
																xrayGraphData.OtherDetail = svc.OtherDetail;
																if (xrayGraphData.OtherAuto)
																		xrayGraphData.PowerFixedWatts = svc.OtherAutoWatts;
														}
												}
												catch { }
												finally { hwPolling = false; }
										});
								}
								M("ciclo 1: hwSvc.Poll");
								
								if (loopCounter % 2 == 0 && !envPolling)
								{
									envPolling = true;
									_ = Task.Run(() =>
									{
										try { envService.UpdateEnvironment(); }
										catch { }
										finally { envPolling = false; }
									});
								}
								M("ciclo 1: EnvironmentService");

								if (loopCounter % 10 == 0)
								{
									VmTelemetryService.UpdateWSLData();
									VmTelemetryService.UpdateVhdxDiskUsage();
									UpdateSgsInfo();
									// UpdateSgsCpuRam();
								}
								M("ciclo 1: WSL + VHDX + SGS");

								CalculateUptime();
								DetectConsoleResize();
								M("ciclo 1: Uptime + Resize");

								ctx.UpdateTarget(GetCurrentScreen(logFile));
								if (loopCounter == 0) Prof.Finish("ciclo 1: 1o frame (GetCurrentScreen + Update)");
							}
							catch
							{
								// Ignora falhas pontuais sem destruir o Live.
							}

							if (Environment.TickCount64 - lastMemTick >= 10000)
							{
								lastMemTick = Environment.TickCount64;
								Console.Title = MemInfo();
							}

							loopCounter++;

							// Check keyboard input
							for (int i = 0; i < 20; i++)
							{
								try
								{
									if (!Console.IsInputRedirected && Console.KeyAvailable)
									{
										var key = Console.ReadKey(true);   // <- precisa existir, ANTES do bloco novo

										bool typing = GraphBuilder.KwhEditing || GraphBuilder.OtherEditing || GraphBuilder.EtaMenuOpen;
											if (!typing && !GraphBuilder.HelpOpen && MenuBar.HandleKey(key, CurrentMenu()))
											{
												ctx.UpdateTarget(GetCurrentScreen(logFile));
												continue;
											}

											if ((InW4() && SaladXRay.Rendering.GraphBuilder.HandleHelpKey(key)) ||
											(InW4() && SaladXRay.Rendering.GraphBuilder.HandleEtaKey(key, xrayGraphData)) ||
											SaladXRay.Rendering.GraphBuilder.HandleOtherKey(key, xrayGraphData) ||
											(InW4() && SaladXRay.Rendering.GraphBuilder.HandleKwhKey(key, xrayGraphData)))
										{
											Config.Capture(xrayGraphData);
											ctx.UpdateTarget(GetCurrentScreen(logFile));
											continue;
										}
										// ---- NOVO: árvore da aba SOFT ----
										if ((InW4() || showLScreen) && SaladXRayPanel.EventLog.SoftKey(key.Key))
										{
											ctx.UpdateTarget(GetCurrentScreen(logFile));
											continue;
										}
										if (key.Key == ConsoleKey.Escape)
										{
											hwSvc?.Dispose();   // devolve o fan pro automático
											Console.CursorVisible = true;
											Environment.Exit(0);
										}
										else if ((key.Key == ConsoleKey.LeftArrow || key.Key == ConsoleKey.RightArrow) && (InW4() || showLScreen))
										{
											if (WorkloadTracker.Last5Turn(key.Key == ConsoleKey.LeftArrow ? -1 : +1))
												ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.D)
										{
											HardwareCard.ToggleGpuDemand();
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.P && (InW4() || showLScreen || WalletScreenIndex == 3))
										{
											GraphBuilder.TogglePred();
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.M)
										{
											GpuBoardArt.AnimOn = !GpuBoardArt.AnimOn;
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.N)
										{
											useNovaDemandView = !useNovaDemandView;
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.T && showLScreen && SaladXRayPanel.EventLog.IsDeck)
										{
											SaladXRayPanel.EventLog.ToggleGrid();   // jogo da velha: o log encolhe / some
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.S && (InW4() || showLScreen))
										{
											SaladXRayPanel.EventLog.ToggleSysInfo();
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.PageUp && (InW4() || showLScreen))
										{
											SaladXRayPanel.EventLog.PageUp();
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.PageDown && (InW4() || showLScreen))
										{
											SaladXRayPanel.EventLog.PageDown();
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.End && (InW4() || showLScreen))
										{
											SaladXRayPanel.EventLog.ScrollEnd();
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.T)
										{
											GraphBuilder.ColorMode = (GraphBuilder.ColorMode + 1) % 4;
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.E)
										{
											if (showLScreen) SaladXRayPanel.EventLog.Toggle();
											else if (InW4()) SaladXRayPanel.EventLog.ToggleW4();
											else showErrorHistory = !showErrorHistory;   // telas antigas
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.F && (InW4() || showLScreen))
										{
											SaladXRayPanel.EventLog.CycleView();
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.R && (InW4() || showLScreen))
										{
											SaladXRayPanel.EventLog.ToggleWrn();
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.C && (InW4() || showLScreen))
										{
											if ((key.Modifiers & ConsoleModifiers.Shift) != 0) SaladXRayPanel.EventLog.ClearAll();
											else SaladXRayPanel.EventLog.ClearCurrent();
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.W && !InW4())
										{
											WalletScreenIndex = (WalletScreenIndex + 1) % 4;
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.G)
										{
											showGraphScreen = !showGraphScreen;
											if (showGraphScreen) showLScreen = false;
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.L)
										{
											if (showLScreen) { showLScreen = false; WalletScreenIndex = W4_INDEX; }   // L -> L2
											else if (InW4()) WalletScreenIndex = 0;                                   // L2 -> legacy
											else showLScreen = true;                                                  // legacy -> L
											showGraphScreen = false;
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.F5 && (showLScreen || WalletScreenIndex == 3))
										{
											GraphBuilder.ShowLast5 = !GraphBuilder.ShowLast5;
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if ((key.KeyChar == '+' || key.Key == ConsoleKey.Add || key.Key == ConsoleKey.OemPlus) && (InW4() || showLScreen))
										{
											hwSvc.FanStep(+5);
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if ((key.KeyChar == '-' || key.Key == ConsoleKey.Subtract || key.Key == ConsoleKey.OemMinus) && (InW4() || showLScreen))
										{
											hwSvc.FanStep(-5);
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.A && (InW4() || showLScreen))
										{
											hwSvc.FanAuto();
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.F5 && InW4())
										{
											GraphBuilder.W4SideMode = (GraphBuilder.W4SideMode + 1) % 4;
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
										else if (key.Key == ConsoleKey.C)
										{
											errorHistory.Clear();
											lastErrorClearTime = DateTime.Now;
											ctx.UpdateTarget(GetCurrentScreen(logFile));
										}
									}
								}
catch { /* ignora erro pontual de leitura de teclado */ }

								await Task.Delay(50);

								// re-renderiza rápido só enquanto o split-flap anima
								if (GraphBuilder.FlapActive)
								{
									GraphBuilder.FlapActive = false;
									try { ctx.UpdateTarget(GetCurrentScreen(logFile)); } catch { }
								}
								// flap do balance (tela L): redesenha enquanto algum dígito gira
								else if (GraphBuilder.BalanceFlapping && showLScreen)
								{
									try { ctx.UpdateTarget(GetCurrentScreen(logFile)); } catch { }
								}
								//piscada do predicted
								else if (showLScreen && Est24hFx.L.PhaseChanged())
								{
									try { ctx.UpdateTarget(GetCurrentScreen(logFile)); } catch { }
								}
								else if (InW4() && Est24hFx.W4.PhaseChanged())
								{
									try { ctx.UpdateTarget(GetCurrentScreen(logFile)); } catch { }
								}

								// hélice da GPU girando conforme o fan %
								else if (GpuBoardArt.NeedsFrame())
								{
										try { ctx.UpdateTarget(GetCurrentScreen(logFile)); } catch { }
								}
							}
						}
					});
			}
		}
    }
}
