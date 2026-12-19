using Mesen.Interop;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Mesen.Mcp;

/// <summary>Thin, MCP-independent helpers around the emulation core.</summary>
public static class McpEmulation
{
	public const int MaxFramesPerCall = 360000;

	public static void EnsureRomLoaded()
	{
		if(!EmuApi.IsRunning()) {
			throw new McpToolException("No ROM is loaded. Call load_rom first.");
		}
	}

	/// <summary>
	/// The debugger is only started on demand: its per-access hooks slow emulation down,
	/// so pure "play/test" scenarios never pay for it.
	/// </summary>
	public static void EnsureDebugger()
	{
		EnsureRomLoaded();
		bool started = false;
		if(!DebugApi.IsDebuggerRunning()) {
			started = true;
			//Starting the debugger clears the core's pause flag: restore the "paused between calls" state
			bool wasPaused = EmuApi.IsPaused();
			DebugApi.InitializeDebugger();
			if(wasPaused) {
				EmuApi.Pause();
				WaitUntilPaused(3000, true);
			}
		}
		EnableCpuDebugFlags();
		if(started) {
			if(!McpGuiHost.IsGui) {
				//A released debugger forgot the core-side labels
				Mesen.Debugger.Labels.LabelManager.RefreshLabels(false);
			}
			McpBreakTools.Reapply();
		}
	}

	private static Timer? _idleTimer;
	private static int _idleSeconds;

	private static int _defaultMaxMs = -1;

	/// <summary>
	/// Time limit (ms) of run_frames / run_until / set_input when the call has no max_ms: many clients give up after about 60 s,
	/// so long runs stop on their own (stopped_by=timeout) and can simply be continued. 0 = no limit.
	/// From MESEN_MCP_MAX_MS or --mcp-max-ms=N, default 50000.
	/// </summary>
	public static int DefaultMaxMs {
		get {
			if(_defaultMaxMs < 0) {
				_defaultMaxMs = int.TryParse(Environment.GetEnvironmentVariable("MESEN_MCP_MAX_MS"), out int v) && v >= 0 ? v : 50000;
			}
			return _defaultMaxMs;
		}
		set => _defaultMaxMs = Math.Max(0, value);
	}

	/// <summary>
	/// Headless only: releases the debugger once no tool was called for a while and nothing needs it
	/// (no breakpoints, trace or kept Lua scripts), so the emulator runs at full speed again.
	/// Seconds come from MESEN_MCP_DEBUGGER_IDLE_SEC (default 300, 0 = never release).
	/// CDL, profiler, access counters and event data are lost when it is released; labels and breakpoints are restored.
	/// </summary>
	public static void StartIdleRelease(McpServer server)
	{
		_idleSeconds = 300;
		if(int.TryParse(Environment.GetEnvironmentVariable("MESEN_MCP_DEBUGGER_IDLE_SEC"), out int s) && s >= 0) {
			_idleSeconds = s;
		}
		if(_idleSeconds == 0) {
			return;
		}
		int periodMs = Math.Clamp(_idleSeconds * 1000 / 4, 250, 15000);
		_idleTimer = new Timer(_ => ReleaseIfIdle(server), null, periodMs, periodMs);
	}

	private static void ReleaseIfIdle(McpServer server)
	{
		try {
			if(Environment.TickCount64 - McpServer.LastCallTick < _idleSeconds * 1000L) {
				return;
			}
			lock(server.CallLock) {
				//Re-check under the lock: a tool call may have just finished
				if(Environment.TickCount64 - McpServer.LastCallTick < _idleSeconds * 1000L || !DebugApi.IsDebuggerRunning()) {
					return;
				}
				bool scripts;
				lock(McpScriptTools.KeptScripts) { scripts = McpScriptTools.KeptScripts.Count > 0; }
				if(McpBreakTools.Count > 0 || McpTraceTools.IsTracing || scripts || !EmuApi.IsPaused()) {
					return;
				}
				DebugApi.ReleaseDebugger();
				if(!EmuApi.IsPaused()) {
					EmuApi.Pause();
				}
			}
		} catch(Exception ex) {
			Console.Error.WriteLine("MCP idle release failed: " + ex.Message);
		}
	}

	/// <summary>
	/// The disassembly cache is only filled while the per-CPU "debugger enabled" flag is set (normally done by
	/// the debugger windows). Without it the disassembler can't decode code that has already been executed.
	/// </summary>
	private static void EnableCpuDebugFlags()
	{
		foreach(CpuType cpu in EmuApi.GetRomInfo().CpuTypes) {
			ConfigApi.SetDebuggerFlag(cpu.GetDebuggerFlag(), true);
		}
	}

	public static void LoadRom(string path)
	{
		if(!File.Exists(path)) {
			throw new McpToolException("File not found: " + path);
		}

		//Keep the emulator paused between tool calls (no CPU use while the agent is thinking)
		EmuApi.Pause();
		if(!EmuApi.LoadRom(path)) {
			throw new McpToolException("Failed to load ROM: " + path + " (see get_log for details).");
		}
		if(!EmuApi.IsPaused()) {
			EmuApi.Pause();
		}
		WaitUntilPaused(3000, true);
		//Addresses and states of the previous game mean nothing now
		McpWatch.Reset();
		McpSearchTools.Reset();
		McpNative.McpDeleteStateSlot("");

		//Headless mode keeps the debugger running: re-enable the CPU flags for the newly loaded ROM
		if(DebugApi.IsDebuggerRunning()) {
			//Labels belong to the previous game (the GUI resets them on its own when a ROM loads)
			if(!McpGuiHost.IsGui) {
				Mesen.Debugger.Labels.LabelManager.ResetLabels();
				lock(McpScriptTools.KeptScripts) { McpScriptTools.KeptScripts.Clear(); }
			}
			EnableCpuDebugFlags();
			McpBreakTools.Reapply();
		}
	}

	/// <summary>
	/// Runs exactly N frames and pauses again. Unless maxSpeed is false, the frame limiter is disabled
	/// so the frames are emulated as fast as possible (no spin-wait, less total CPU time).
	/// </summary>
	public static void RunFrames(int frames, bool maxSpeed)
	{
		RunFramesEx(frames, maxSpeed, null);
	}

	public enum RunStop { Frames, Condition, Cancelled, Timeout }

	public readonly record struct RunOutcome(int Frames, RunStop Stop)
	{
		/// <summary>True when the run ended before the requested number of frames because of a client cancel or max_ms.</summary>
		public bool Interrupted => Stop is RunStop.Cancelled or RunStop.Timeout;
	}

	/// <summary>
	/// Like RunFrames, but stopCheck (if given) is called at the end of every frame on the emulation thread:
	/// returning true stops right there. stopCheck must be quick and must not call back into the emulator
	/// (plain memory reads are fine); an exception stops the run and is rethrown.
	/// The run also ends (and the emulator pauses) when the client cancels the tool call (notifications/cancelled)
	/// or when maxMs (if above 0) milliseconds have passed. The outcome tells how many frames ran and why it stopped.
	/// </summary>
	public static RunOutcome RunFramesEx(int frames, bool maxSpeed, Func<bool>? stopCheck, int maxMs = 0, int progressOffset = 0, int? progressTotal = null)
	{
		EnsureRomLoaded();
		if(frames < 1 || frames > MaxFramesPerCall) {
			throw new McpToolException($"'frames' must be between 1 and {MaxFramesPerCall}.");
		}

		using ManualResetEventSlim done = new(false);
		using ManualResetEventSlim threadPaused = new(false);
		int ran = 0;
		int stopped = 0;
		bool conditionMet = false;
		Exception? checkError = null;
		uint startFrame = EmuApi.GetFrameCount();

		using NotificationListener listener = new();
		listener.OnNotification += (NotificationEventArgs e) => {
			if(e.NotificationType == ConsoleNotificationType.GamePaused) {
				threadPaused.Set();
			} else if(e.NotificationType == ConsoleNotificationType.PpuFrameDone) {
				if(Volatile.Read(ref stopped) != 0) {
					return; //Pause was requested, the frame in progress is finishing
				}
				int n = Interlocked.Increment(ref ran);
				bool stop = n >= frames;
				if(stopCheck != null) {
					try {
						if(stopCheck()) {
							conditionMet = true;
							stop = true;
						}
					} catch(Exception ex) {
						//Must not escape into native code
						checkError = ex;
						stop = true;
					}
				}
				if(stop) {
					Volatile.Write(ref stopped, 1);
					//Called on the emulation thread: pausing here stops emulation right at the end of this frame
					EmuApi.Pause();
					done.Set();
				}
			}
		};

		//The flag may already be set by the user (fast-forward) or by the core (FDS fast-forward on load): leave it as it was
		bool wasMaxSpeed = ConfigApi.GetEmulationFlag(EmulationFlags.MaximumSpeed);
		if(maxSpeed && !wasMaxSpeed) {
			ConfigApi.SetEmulationFlag(EmulationFlags.MaximumSpeed, true);
		}

		bool finished = true;
		RunStop? interrupted = null;
		try {
			EmuApi.Resume();
			int timeoutMs = 60000 + frames * (maxSpeed ? 20 : 50);
			Stopwatch sw = Stopwatch.StartNew();
			while(!done.Wait(25)) {
				int doneFrames = Volatile.Read(ref ran);
				McpServer.ReportProgress(progressOffset + doneFrames, progressTotal ?? frames, $"frame {progressOffset + doneFrames} of {progressTotal ?? frames}");
				if(McpServer.CancelRequested) {
					interrupted = RunStop.Cancelled;
				} else if(maxMs > 0 && sw.ElapsedMilliseconds >= maxMs) {
					interrupted = RunStop.Timeout;
				} else if(sw.ElapsedMilliseconds >= timeoutMs) {
					finished = false;
				} else {
					continue;
				}
				break;
			}
			if(interrupted != null) {
				Volatile.Write(ref stopped, 1); //frame notifications that still arrive are ignored
				EmuApi.Pause();
			}
		} finally {
			if(maxSpeed && !wasMaxSpeed) {
				ConfigApi.SetEmulationFlag(EmulationFlags.MaximumSpeed, false);
			}
		}

		if(!finished) {
			EmuApi.Pause();
			throw new McpToolException($"Timed out while running frames ({Volatile.Read(ref ran)} of {frames} completed).");
		}

		//Pause() was requested in the middle of the last frame: without the debugger the emulation thread only stops
		//(GamePaused) once that frame is complete, and only then is the frame counter final.
		if(!DebugApi.IsDebuggerRunning()) {
			threadPaused.Wait(5000);
		}
		//Pause() was requested from the emulation thread: make sure it has taken effect before reporting status
		WaitUntilPaused(5000);

		if(checkError != null) {
			throw new McpToolException("Stop condition failed: " + checkError.Message);
		}
		if(interrupted != null) {
			//The frame in progress finishes after the pause request: count the frames from the counter
			WaitUntilPaused(5000, true);
			return new RunOutcome((int)(EmuApi.GetFrameCount() - startFrame), interrupted.Value);
		}
		return new RunOutcome(Volatile.Read(ref ran), conditionMet ? RunStop.Condition : RunStop.Frames);
	}

	public static void WaitUntilPaused(int timeoutMs, bool settle = false)
	{
		Stopwatch sw = Stopwatch.StartNew();
		while(!EmuApi.IsPaused() && sw.ElapsedMilliseconds < timeoutMs) {
			Thread.Sleep(5);
		}

		if(settle && !DebugApi.IsDebuggerRunning()) {
			//Without the debugger IsPaused() turns true as soon as pause is requested, while the emulation thread
			//may still be finishing a frame: wait until the frame counter stops moving
			uint last = EmuApi.GetFrameCount();
			int stableMs = 0;
			while(stableMs < 60 && sw.ElapsedMilliseconds < timeoutMs) {
				Thread.Sleep(10);
				uint current = EmuApi.GetFrameCount();
				stableMs = current == last ? stableMs + 10 : 0;
				last = current;
			}
		}
	}
}
