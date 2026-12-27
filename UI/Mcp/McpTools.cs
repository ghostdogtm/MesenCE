using Mesen.Interop;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;

namespace Mesen.Mcp;

/// <summary>Emulation / memory / input tools. Debugger tools live in McpDebugTools.</summary>
public static class McpTools
{
	private const int MaxReadLength = 65536;

	/// <summary>Registers every MCP tool (shared by the headless and GUI hosts).</summary>
	public static void RegisterAllTools(McpServer server)
	{
		RegisterAll(server);
		McpDebugTools.RegisterAll(server);
		McpBreakTools.RegisterAll(server);
		McpScriptTools.RegisterAll(server);
		McpFcLinkTools.RegisterAll(server);
		McpRecordTools.RegisterAll(server);
		McpTraceTools.RegisterAll(server);
		McpMovieCheatTools.RegisterAll(server);
		McpPpuTools.RegisterAll(server);
		McpProfileTools.RegisterAll(server);
		McpEventTools.RegisterAll(server);
		McpWatch.RegisterAll(server);
		McpSearchTools.RegisterAll(server);
		McpContent.RegisterAll(server);
		McpDocTools.RegisterAll(server);
		server.RegisterBatchTool(); //last: it looks tools up by name at call time
	}

	public static void RegisterAll(McpServer server)
	{
		Add(server, "get_status", "Returns the emulator state: whether a ROM is loaded, console type, paused flag, frame counter, ROM path.",
			McpArgs.Schema(), GetStatus);

		Add(server, "load_rom", "Loads a ROM file (NES, SNES, Game Boy, GBA, PC Engine, SMS/GG, WonderSwan; also .zip/.7z). The emulator is left paused.",
			McpArgs.Schema(new[] { new McpParam("path", "string", "Absolute path to the ROM file.", true) }.Concat(McpFcLinkTools.LoadRomParams()).ToArray()), LoadRom);

		Add(server, "pause", "Pauses emulation.", McpArgs.Schema(), _ => {
			McpEmulation.EnsureRomLoaded();
			EmuApi.Pause();
			return StatusResult();
		});

		Add(server, "resume", "Resumes real-time emulation (keeps running until pause is called). Prefer run_frames for deterministic, CPU-friendly control.",
			McpArgs.Schema(new McpParam("max_speed", "boolean", "Turn fast-forward (no frame limiter) on or off; it stays in effect until changed again. Omit to keep the current setting.")), args => {
				McpEmulation.EnsureRomLoaded();
				if(args.ContainsKey("max_speed")) {
					ConfigApi.SetEmulationFlag(EmulationFlags.MaximumSpeed, args.GetBool("max_speed", false));
				}
				EmuApi.Resume();
				return StatusResult();
			});

		Add(server, "run_frames", "Runs exactly N frames and then pauses again. Runs at maximum speed by default (no frame limiter). With capture_every the reply also has one image: a grid of screenshots taken every N frames (shows motion and animation in a single call).",
			McpArgs.Schema(
				new McpParam("frames", "integer", "Number of frames to run (1 - " + McpEmulation.MaxFramesPerCall + ").", true),
				new McpParam("max_speed", "boolean", "Disable the frame limiter while running (default true)."),
				new McpParam("max_ms", "integer", MaxMsDescription),
				new McpParam("capture_every", "integer", "Take a screenshot after every N frames (and at the end) and return them as one grid image, left to right, top to bottom. At most " + MaxCaptureTiles + " screenshots per call."),
				new McpParam("scale", "number", "Size of each screenshot in the grid, 0.25 - 4 (default 0.5)."),
				new McpParam("columns", "integer", "Screenshots per row (default: about a square grid).")),
			args => {
				if(args.Has("capture_every")) {
					return RunWithCapture(args);
				}
				int frames = (int)args.GetInt("frames");
				McpEmulation.RunOutcome outcome = McpEmulation.RunFramesEx(frames, args.GetBool("max_speed", true), null, ParseMaxMs(args));
				return StatusResult(outcome.Interrupted ? outcome : null);
			});

		Add(server, "reset", "Soft-resets the console (like pressing the reset button). Use power_cycle for a cold start.",
			McpArgs.Schema(), _ => ExecShortcut(EmulatorShortcutName.Reset));

		Add(server, "power_cycle", "Power cycles the console (cold start).",
			McpArgs.Schema(), _ => ExecShortcut(EmulatorShortcutName.PowerCycle));

		Add(server, "screenshot", "Returns the current frame as a PNG image. 'crop' selects an area of the frame (to look closely at a part of the screen), 'scale' resizes the result: below 1 saves tokens, above 1 enlarges small details.",
			McpArgs.Schema(
				new McpParam("scale", "number", "Resize factor, 0.25 - 4 (default 1). Applied after 'crop'; shrinking averages pixels, enlarging repeats them (sharp pixel art)."),
				new McpParam("crop", "object", "Area of the frame in its own pixels: {x, y, width, height}. Applied before 'scale'.")),
			args => {
				McpEmulation.EnsureRomLoaded();
				byte[]? png = EmuApi.GetScreenshotPng();
				if(png == null) {
					throw new McpToolException("No screenshot available yet (run at least one frame after loading a ROM).");
				}
				png = TransformScreenshot(png, args, out int width, out int height);
				return McpToolResult.Text($"Screenshot {width}x{height}, {png.Length} bytes, frame {EmuApi.GetFrameCount()}.").WithImage(png);
			});

		Add(server, "save_state", "Saves the emulator state, either to a file ('path') or to a named slot kept in memory ('slot', up to " + MaxStateSlots + " slots; handy to try something and go back with load_state). Slots are cleared when a ROM is loaded.",
			McpArgs.Schema(
				new McpParam("path", "string", "Absolute path of the save state file to write."),
				new McpParam("slot", "string", "Name of an in-memory slot (letters, digits, _ . -). Replaces the slot if it exists.")), args => {
				McpEmulation.EnsureRomLoaded();
				string? slot = ParseStateTarget(args);
				if(slot != null) {
					if(!McpNative.McpSaveStateSlot(slot)) {
						throw new McpToolException($"Could not save the state (at most {MaxStateSlots} slots; delete some with delete_state_slot).");
					}
					return McpToolResult.Text($"Saved slot '{slot}'.");
				}
				string path = Path.GetFullPath(args.GetString("path"));
				EmuApi.SaveStateFile(path);
				return McpToolResult.Text(File.Exists(path) ? "Saved: " + path : "Save state was requested but the file was not created: " + path);
			});

		Add(server, "load_state", "Loads an emulator state from a file written by save_state ('path') or from an in-memory slot ('slot').",
			McpArgs.Schema(
				new McpParam("path", "string", "Absolute path of the save state file."),
				new McpParam("slot", "string", "Name of an in-memory slot written by save_state.")), args => {
				McpEmulation.EnsureRomLoaded();
				string? slot = ParseStateTarget(args);
				if(slot != null) {
					if(!McpNative.ListStateSlots().Any(s => s.Name == slot)) {
						throw new McpToolException($"No state slot named '{slot}' (see list_state_slots).");
					}
					if(!McpNative.McpLoadStateSlot(slot)) {
						throw new McpToolException($"Could not load slot '{slot}' (see get_log).");
					}
					return StatusResult();
				}
				string path = Path.GetFullPath(args.GetString("path"));
				if(!File.Exists(path)) {
					throw new McpToolException("File not found: " + path);
				}
				if(!McpNative.McpLoadStateFile(path)) {
					throw new McpToolException($"Could not load '{path}': not a save state of this game and console setup (see get_log).");
				}
				return StatusResult();
			});

		Add(server, "list_state_slots", "Lists the in-memory save state slots (name and size in bytes).",
			McpArgs.Schema(), _ => {
				JsonArray slots = new();
				foreach((string name, long size) in McpNative.ListStateSlots()) {
					slots.Append(new JsonObject { ["slot"] = name, ["bytes"] = size });
				}
				return McpToolResult.Json(new JsonObject { ["slots"] = slots });
			});

		Add(server, "delete_state_slot", "Deletes an in-memory save state slot, or all of them with all=true.",
			McpArgs.Schema(
				new McpParam("slot", "string", "Name of the slot to delete."),
				new McpParam("all", "boolean", "Delete every slot (default false).")), args => {
				if(args.GetBool("all", false)) {
					return McpToolResult.Text($"Deleted {McpNative.McpDeleteStateSlot("")} slot(s).");
				}
				string slot = args.GetString("slot");
				if(McpNative.McpDeleteStateSlot(slot) == 0) {
					throw new McpToolException($"No state slot named '{slot}'.");
				}
				return McpToolResult.Text($"Deleted slot '{slot}'.");
			});

		Add(server, "list_memory_types", "Lists the memory regions of the loaded game with their sizes (names are valid values for the 'type' argument of read_memory / write_memory).",
			McpArgs.Schema(), _ => {
				McpEmulation.EnsureRomLoaded();
				bool debugger = DebugApi.IsDebuggerRunning();
				JsonArray types = new();
				foreach(MemoryType type in Enum.GetValues<MemoryType>()) {
					//Includes the CPU address spaces (e.g. NesMemory), which GetGameMemorySize does not report.
					//Without the debugger the core reports the same sizes (the debugger is not started just to list them).
					int size = debugger ? DebugApi.GetMemorySize(type) : (int)McpNative.McpGetMemorySize(type);
					if(size > 0) {
						types.Append(new JsonObject { ["type"] = type.ToString(), ["size"] = size });
					}
				}
				return McpToolResult.Json(new JsonObject { ["memory_types"] = types });
			});

		Add(server, "read_memory", "Reads bytes from a memory region (see list_memory_types). Returns space-separated hex bytes.",
			McpArgs.Schema(
				new McpParam("type", "string", "Memory type name, e.g. NesMemory (CPU bus), NesInternalRam, NesPrgRom, SnesMemory.", true),
				new McpParam("address", "integer", "Start address (number, or string like \"0x2000\" / \"$2000\").", true),
				new McpParam("length", "integer", "Number of bytes (default 1, max " + MaxReadLength + ")."),
				new McpParam("console", "integer", "1 (default) or 2: the second Famicom of an FC-LINK cable (NesMemory and NesInternalRam only).")),
			ReadMemory);

		Add(server, "write_memory", "Writes bytes to a memory region.",
			McpArgs.Schema(
				new McpParam("type", "string", "Memory type name (see list_memory_types).", true),
				new McpParam("address", "integer", "Start address.", true),
				new McpParam("hex", "string", "Bytes to write as hex, e.g. \"A9 00 8D 00 20\".", true)),
			WriteMemory);

		Add(server, "set_input", "Holds controller buttons for N frames (runs those frames, then releases the buttons and pauses). Give either 'buttons' (+ 'frames') for one press, or 'sequence' for several steps in one call.",
			McpArgs.Schema(
				new McpParam("buttons", "array", "Buttons to hold: a, b, x, y, l, r, u, d, up, down, left, right, select, start."),
				new McpParam("frames", "integer", "How many frames to hold the buttons (default 1)."),
				new McpParam("port", "integer", "Controller index, 0 = player 1 (default 0)."),
				new McpParam("sequence", "array", "Several presses in a row: [{buttons: [...], frames: N, port?: P}, ...]. A step with no buttons waits N frames with nothing pressed. At most " + MaxSequenceSteps + " steps.", false,
					McpArgs.Schema(
						new McpParam("buttons", "array", "Buttons to hold in this step (empty = release everything)."),
						new McpParam("frames", "integer", "How many frames this step lasts (default 1)."),
						new McpParam("port", "integer", "Controller index (default: the 'port' of the call, else 0)."))),
				new McpParam("max_ms", "integer", MaxMsDescription)),
			SetInput);

		Add(server, "run_until", "Runs frames (at maximum speed) until a memory condition becomes true or max_frames have run, then pauses. Conditions read console memory without the debugger. Use it to wait for game events, e.g. \"lives == 0\" or \"x increased\", optionally while holding buttons.",
			McpArgs.Schema(
				new McpParam("conditions", "array", "Conditions to check after every frame: [{type, address | label, size?, signed?, op, value?}]. op: " + McpCompare.OpNames + " (changed/unchanged/increased/decreased compare with the value at the start). Optional when screen_changed is true. type may be a CPU address space such as NesMemory (RAM and mapped ROM).", false, McpCondition.Schema()),
				new McpParam("screen_changed", "boolean", "Also stop when the picture differs from the one at the start (the raw frame buffer is hashed after every frame). Counts as one more condition for 'mode'; use it alone to wait for a screen transition."),
				new McpParam("max_frames", "integer", "Give up after this many frames (1 - " + McpEmulation.MaxFramesPerCall + ").", true),
				new McpParam("mode", "string", "'any' (default): stop when any condition is met; 'all': when all are."),
				new McpParam("buttons", "array", "Buttons to hold the whole time."),
				new McpParam("port", "integer", "Controller index for 'buttons' (default 0)."),
				new McpParam("max_ms", "integer", MaxMsDescription)),
			RunUntil);

		Add(server, "get_log", "Returns the emulator log (messages about ROM loading, errors, etc.).",
			McpArgs.Schema(new McpParam("max_chars", "integer", "Return only the last N characters (default 4000).")), args => {
				string log = EmuApi.GetLog();
				int max = (int)args.GetInt("max_chars", 4000);
				if(max < 1) {
					throw new McpToolException("'max_chars' must be at least 1.");
				}
				if(log.Length > max) {
					log = log.Substring(log.Length - max);
				}
				return McpToolResult.Text(log);
			});
	}

	public static void Add(McpServer server, string name, string description, JsonObject schema, Func<JsonObject, McpToolResult> handler)
	{
		server.Register(new McpTool { Name = name, Description = description, InputSchema = schema, Handler = handler, Annotations = McpToolHints.For(name) });
	}

	private static McpToolResult GetStatus(JsonObject args)
	{
		return StatusResult();
	}

	/// <summary>Applies the optional crop and scale arguments of screenshot; returns the PNG unchanged when neither is given.</summary>
	private static byte[] TransformScreenshot(byte[] png, JsonObject args, out int width, out int height)
	{
		double scale = args.GetDouble("scale", 1);
		if(scale < 0.25 || scale > 4) {
			throw new McpToolException("'scale' must be between 0.25 and 4.");
		}
		bool crop = args.Has("crop");
		JsonObject? area = crop ? args["crop"] as JsonObject ?? throw new McpToolException("'crop' must be an object {x, y, width, height}.") : null;

		uint[] pixels;
		try {
			pixels = McpPng.DecodeToBgra(png, out width, out height);
		} catch(FormatException ex) {
			throw new McpToolException("Could not decode the screenshot: " + ex.Message);
		}
		if(!crop && scale == 1) {
			return png;
		}

		if(area != null) {
			int x = (int)area.GetInt("x", 0), y = (int)area.GetInt("y", 0);
			int w = (int)area.GetInt("width", width - x), h = (int)area.GetInt("height", height - y);
			try {
				pixels = McpPng.Crop(pixels, width, height, x, y, w, h);
			} catch(ArgumentException ex) {
				throw new McpToolException(ex.Message);
			}
			width = w;
			height = h;
		}
		if(scale != 1) {
			int nw = Math.Max(1, (int)Math.Round(width * scale)), nh = Math.Max(1, (int)Math.Round(height * scale));
			pixels = McpPng.Scale(pixels, width, height, nw, nh);
			width = nw;
			height = nh;
		}
		return McpPng.EncodeBgra(pixels, width, height);
	}

	private const int MaxCaptureTiles = 36;

	/// <summary>run_frames with capture_every: runs in chunks, screenshots after each, and returns them as one grid.</summary>
	private static McpToolResult RunWithCapture(JsonObject args)
	{
		McpEmulation.EnsureRomLoaded();
		int frames = (int)args.GetInt("frames");
		long every = args.GetInt("capture_every");
		double scale = args.GetDouble("scale", 0.5);
		if(frames < 1 || frames > McpEmulation.MaxFramesPerCall) {
			throw new McpToolException($"'frames' must be between 1 and {McpEmulation.MaxFramesPerCall}.");
		}
		if(every < 1) {
			throw new McpToolException("'capture_every' must be at least 1.");
		}
		if(scale < 0.25 || scale > 4) {
			throw new McpToolException("'scale' must be between 0.25 and 4.");
		}
		long tileCount = (frames + every - 1) / every;
		if(tileCount > MaxCaptureTiles) {
			throw new McpToolException($"{frames} frames with capture_every={every} would give {tileCount} screenshots; the limit is {MaxCaptureTiles}. Raise capture_every.");
		}

		int maxMs = ParseMaxMs(args);
		Stopwatch clock = Stopwatch.StartNew();
		List<uint[]> tiles = new();
		JsonArray captured = new();
		int tileW = 0, tileH = 0, framesRun = 0;
		McpEmulation.RunOutcome? interrupted = null;
		bool maxSpeed = args.GetBool("max_speed", true);
		while(framesRun < frames) {
			int chunk = (int)Math.Min(every, frames - framesRun);
			int left = 0;
			if(maxMs > 0) {
				left = maxMs - (int)clock.ElapsedMilliseconds;
				if(left <= 0) {
					interrupted = new McpEmulation.RunOutcome(framesRun, McpEmulation.RunStop.Timeout);
					break;
				}
			}
			McpEmulation.RunOutcome outcome = McpEmulation.RunFramesEx(chunk, maxSpeed, null, left, framesRun, frames);
			framesRun += outcome.Frames;
			if(outcome.Interrupted) {
				interrupted = new McpEmulation.RunOutcome(framesRun, outcome.Stop);
			}

			byte[]? png = EmuApi.GetScreenshotPng();
			if(png != null) {
				uint[] pixels;
				try {
					pixels = McpPng.DecodeToBgra(png, out int w, out int h);
					if(scale != 1) {
						int nw = Math.Max(1, (int)Math.Round(w * scale)), nh = Math.Max(1, (int)Math.Round(h * scale));
						pixels = McpPng.Scale(pixels, w, h, nw, nh);
						w = nw;
						h = nh;
					}
					if(tiles.Count == 0) {
						tileW = w;
						tileH = h;
					}
					//The frame size can change between frames (e.g. SNES interlace): skip tiles that do not fit the grid
					if(w == tileW && h == tileH) {
						tiles.Add(pixels);
						captured.Add((JsonNode)(long)EmuApi.GetFrameCount());
					}
				} catch(FormatException) { }
			}
			if(interrupted != null) {
				break;
			}
		}

		JsonObject status = BuildStatus();
		if(interrupted != null) {
			AddInterruption(status, interrupted.Value);
		}
		status["captured_frames"] = captured;
		McpToolResult result = McpToolResult.Json(status);
		if(tiles.Count == 0) {
			return result;
		}
		int columns = args.Has("columns") ? (int)args.GetInt("columns") : (int)Math.Ceiling(Math.Sqrt(tiles.Count));
		if(columns < 1) {
			throw new McpToolException("'columns' must be at least 1.");
		}
		uint[] grid = McpPng.Grid(tiles, tileW, tileH, columns, 2, out int gw, out int gh);
		return result.WithImage(McpPng.EncodeBgra(grid, gw, gh));
	}

	private static McpToolResult StatusResult(McpEmulation.RunOutcome? interrupted = null)
	{
		JsonObject status = BuildStatus();
		if(interrupted != null) {
			AddInterruption(status, interrupted.Value);
		}
		return McpToolResult.Json(status);
	}

	private static void AddInterruption(JsonObject result, McpEmulation.RunOutcome outcome)
	{
		result["stopped_by"] = outcome.Stop.ToString().ToLowerInvariant();
		result["frames_run"] = outcome.Frames;
	}

	private static readonly string MaxMsDescription = "Time limit in milliseconds: when it passes first, the emulator is paused and the reply has stopped_by=timeout and frames_run (call again to continue). Default " + McpEmulation.DefaultMaxMs + "; 0 = no limit.";

	/// <summary>The optional max_ms argument; 0 = no limit, missing = McpEmulation.DefaultMaxMs.</summary>
	internal static int ParseMaxMs(JsonObject args)
	{
		long ms = args.GetInt("max_ms", McpEmulation.DefaultMaxMs);
		if(ms < 0 || ms > int.MaxValue) {
			throw new McpToolException("'max_ms' must be a positive number of milliseconds.");
		}
		return (int)ms;
	}

	internal static JsonObject BuildStatus()
	{
		JsonObject status = new();
		bool running = EmuApi.IsRunning();
		status["rom_loaded"] = running;
		if(running) {
			RomInfo info = EmuApi.GetRomInfo();
			status["paused"] = EmuApi.IsPaused();
			status["frame_count"] = EmuApi.GetFrameCount();
			status["rom"] = info.RomPath;
			status["console"] = info.ConsoleType.ToString();
			status["format"] = info.Format.ToString();
			JsonArray cpus = new();
			foreach(CpuType cpu in info.CpuTypes.OrderBy(c => (int)c)) {
				cpus.Add((JsonNode)cpu.ToString());
			}
			status["cpus"] = cpus;
			status["debugger_active"] = DebugApi.IsDebuggerRunning();
			status["max_speed"] = ConfigApi.GetEmulationFlag(EmulationFlags.MaximumSpeed);
			JsonObject? watch = McpWatch.Snapshot();
			if(watch != null) {
				status["watch"] = watch;
			}
		}
		return status;
	}

	private static McpToolResult LoadRom(JsonObject args)
	{
		string path = Path.GetFullPath(args.GetString("path"));
		McpFcLinkTools.Options fcLink = McpFcLinkTools.Parse(args);
		McpFcLinkTools.Options previous = McpFcLinkTools.Apply(fcLink);
		try {
			McpEmulation.LoadRom(path);
			McpFcLinkTools.EnsureConnected(fcLink);
		} catch(McpToolException) {
			McpFcLinkTools.Apply(previous);
			throw;
		}
		return StatusResult();
	}

	private static McpToolResult ExecShortcut(EmulatorShortcutName shortcut)
	{
		McpEmulation.EnsureRomLoaded();

		using ManualResetEventSlim done = new(false);
		using NotificationListener listener = new();
		listener.OnNotification += (NotificationEventArgs e) => {
			if(e.NotificationType == ConsoleNotificationType.GameReset || e.NotificationType == ConsoleNotificationType.GameLoaded) {
				done.Set();
			}
		};

		Mesen.Config.Shortcuts.EmulatorShortcut s = shortcut == EmulatorShortcutName.Reset
			? Mesen.Config.Shortcuts.EmulatorShortcut.ExecReset
			: Mesen.Config.Shortcuts.EmulatorShortcut.ExecPowerCycle;

		EmuApi.ExecuteShortcut(new ExecuteShortcutParams() { Shortcut = s });
		done.Wait(3000);

		//Some consoles resume after a reset: keep the "paused between calls" contract
		if(!EmuApi.IsPaused()) {
			EmuApi.Pause();
		}
		McpEmulation.WaitUntilPaused(3000, true);
		return StatusResult();
	}

	private enum EmulatorShortcutName { Reset, PowerCycle }

	public static MemoryType ParseMemoryTypeName(string name) => ParseMemoryType(name);

	private static MemoryType ParseMemoryType(string name)
	{
		if(!Enum.TryParse(name, true, out MemoryType type) || !Enum.IsDefined(type)) {
			throw new McpToolException($"Unknown memory type '{name}'. Use list_memory_types to see the available names.");
		}
		return type;
	}

	/// <summary>
	/// Size of a memory type. Console memory buffers (RAM, ROM, VRAM...) are accessed without the debugger;
	/// a few special types (palettes, registers...) start it (useDebugger = true). CPU address spaces are tried without it.
	/// </summary>
	private static int GetMemorySize(MemoryType type, bool forWrite, out bool useDebugger)
	{
		McpEmulation.EnsureRomLoaded();
		useDebugger = DebugApi.IsDebuggerRunning();
		if(!useDebugger) {
			int size = (int)McpNative.McpGetMemorySize(type);
			//CPU address spaces are tried without the debugger too: McpNative.TryRead/TryWrite map them to plain memory when they can
			if(size > 0 && (!forWrite || !NeedsDebuggerToWrite(type))) {
				return size;
			}
			McpEmulation.EnsureDebugger();
			useDebugger = true;
		}
		return DebugApi.GetMemorySize(type);
	}

	//Same list as NeedsDebuggerToWrite in InteropDLL/McpApiWrapper.cpp: writes that need more than a plain buffer write
	private static bool NeedsDebuggerToWrite(MemoryType type)
	{
		return type is MemoryType.SnesCgRam or MemoryType.NesSpriteRam or MemoryType.NesSecondarySpriteRam or MemoryType.NesPaletteRam
			or MemoryType.PcePaletteRam or MemoryType.SmsPaletteRam or MemoryType.SpcDspRegisters;
	}

	private static McpToolResult ReadMemory(JsonObject args)
	{
		MemoryType type = ParseMemoryType(args.GetString("type"));
		uint address = args.GetUInt("address");
		int length = (int)args.GetInt("length", 1);
		if(length < 1 || length > MaxReadLength) {
			throw new McpToolException($"'length' must be between 1 and {MaxReadLength}.");
		}

		byte[] data = args.GetOptionalInt("console", 1, 2) == 2 ? McpFcLinkTools.ReadSecondConsole(type, address, length) : ReadBlock(type, address, length);
		return McpToolResult.Json(new JsonObject {
			["type"] = type.ToString(),
			["address"] = address,
			["length"] = data.Length,
			["hex"] = Convert.ToHexString(data).Chunk(2).Aggregate(new StringBuilder(), (sb, c) => sb.Length == 0 ? sb.Append(c) : sb.Append(' ').Append(c)).ToString()
		});
	}

	/// <summary>Size of a memory type for the loaded game (0 = not available).</summary>
	internal static int MemorySize(MemoryType type) => GetMemorySize(type, false, out _);

	/// <summary>
	/// Reads up to 'length' bytes (clamped to the end of the memory type). Plain memory is read without the debugger;
	/// registers, open bus and other CPUs' address spaces start it.
	/// </summary>
	internal static byte[] ReadBlock(MemoryType type, uint address, int length)
	{
		int size = GetMemorySize(type, false, out bool useDebugger);
		if(size <= 0) {
			throw new McpToolException($"Memory type {type} is not available for the loaded game.");
		}
		if(address >= size) {
			throw new McpToolException($"Address 0x{address:X} is outside of {type} (size 0x{size:X}).");
		}
		if(address + length > size) {
			length = (int)(size - address);
		}

		byte[]? data = useDebugger ? null : McpNative.TryRead(type, address, length);
		if(data == null) {
			McpEmulation.EnsureDebugger();
			data = DebugApi.GetMemoryValues(type, address, address + (uint)length - 1);
		}
		return data;
	}

	private static McpToolResult WriteMemory(JsonObject args)
	{
		MemoryType type = ParseMemoryType(args.GetString("type"));
		uint address = args.GetUInt("address");
		byte[] data = ParseHex(args.GetString("hex"));
		if(data.Length == 0) {
			throw new McpToolException("'hex' contains no bytes.");
		}

		int size = GetMemorySize(type, true, out bool useDebugger);
		if(size <= 0 || address + data.Length > size) {
			throw new McpToolException($"Write of {data.Length} bytes at 0x{address:X} does not fit in {type} (size 0x{size:X}).");
		}

		//With the debugger running, go through it (undo history, disassembly cache)
		if(useDebugger || !McpNative.TryWrite(type, address, data)) {
			McpEmulation.EnsureDebugger();
			DebugApi.SetMemoryValues(type, address, data, data.Length);
		}
		return McpToolResult.Text($"Wrote {data.Length} byte(s) to {type} at 0x{address:X}.");
	}

	private static byte[] ParseHex(string text)
	{
		List<byte> bytes = new();
		StringBuilder digits = new();
		foreach(string token in text.Split(new[] { ' ', ',', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
			string t = token.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? token.Substring(2) : token.TrimStart('$');
			digits.Append(t);
			if(digits.Length % 2 != 0) {
				//Tokens like "A 5" are treated as single bytes
				digits.Insert(digits.Length - t.Length, '0');
			}
		}

		string all = digits.ToString();
		if(all.Length % 2 != 0) {
			throw new McpToolException("Invalid hex string.");
		}
		for(int i = 0; i < all.Length; i += 2) {
			if(!byte.TryParse(all.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b)) {
				throw new McpToolException("Invalid hex string.");
			}
			bytes.Add(b);
		}
		return bytes.ToArray();
	}

	private const int MaxSequenceSteps = 1000;
	private const int MaxStateSlots = 64; //same limit as in InteropDLL/McpApiWrapper.cpp

	/// <summary>Returns the slot name when 'slot' is given, null when 'path' is given; exactly one of them is required.</summary>
	private static string? ParseStateTarget(JsonObject args)
	{
		bool hasSlot = args.Has("slot"), hasPath = args.Has("path");
		if(hasSlot == hasPath) {
			throw new McpToolException("Give either 'path' (a file) or 'slot' (a name in memory).");
		}
		if(!hasSlot) {
			return null;
		}
		string slot = args.GetString("slot");
		if(slot.Length == 0 || slot.Length > 64 || !slot.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-')) {
			throw new McpToolException("A slot name has 1-64 characters: letters, digits, _ . -");
		}
		return slot;
	}

	private static DebugControllerState ParseButtons(IEnumerable<string> buttons)
	{
		DebugControllerState state = new();
		foreach(string button in buttons) {
			switch(button.Trim().ToLowerInvariant()) {
				case "a": state.A = true; break;
				case "b": state.B = true; break;
				case "x": state.X = true; break;
				case "y": state.Y = true; break;
				case "l": state.L = true; break;
				case "r": state.R = true; break;
				case "u": state.U = true; break;
				case "d": state.D = true; break;
				case "up": state.Up = true; break;
				case "down": state.Down = true; break;
				case "left": state.Left = true; break;
				case "right": state.Right = true; break;
				case "select": state.Select = true; break;
				case "start": state.Start = true; break;
				default: throw new McpToolException($"Unknown button '{button}'.");
			}
		}
		return state;
	}

	private static uint ParsePort(JsonObject args, uint defaultPort)
	{
		uint port = args.GetUInt("port", defaultPort);
		if(port > 7) {
			throw new McpToolException("'port' must be between 0 and 7.");
		}
		return port;
	}

	/// <summary>One step of set_input: the buttons held for a number of frames.</summary>
	private readonly record struct InputStep(uint Port, DebugControllerState State, int Frames);

	private static McpToolResult SetInput(JsonObject args)
	{
		McpEmulation.EnsureRomLoaded();
		uint defaultPort = ParsePort(args, 0);

		List<InputStep> steps = new();
		if(args.Has("sequence")) {
			if(args.Has("buttons")) {
				throw new McpToolException("Give either 'buttons' or 'sequence', not both.");
			}
			List<JsonObject> items = args.GetObjectList("sequence");
			if(items.Count == 0 || items.Count > MaxSequenceSteps) {
				throw new McpToolException($"'sequence' must have between 1 and {MaxSequenceSteps} steps.");
			}
			foreach(JsonObject item in items) {
				steps.Add(new InputStep(ParsePort(item, defaultPort), ParseButtons(item.GetStringList("buttons")), (int)item.GetInt("frames", 1)));
			}
		} else {
			if(!args.Has("buttons")) {
				throw new McpToolException("Missing required argument 'buttons' (or 'sequence').");
			}
			steps.Add(new InputStep(defaultPort, ParseButtons(args.GetStringList("buttons")), (int)args.GetInt("frames", 1)));
		}

		long total = 0;
		foreach(InputStep step in steps) {
			if(step.Frames < 1) {
				throw new McpToolException("'frames' must be at least 1.");
			}
			total += step.Frames;
		}
		if(total > McpEmulation.MaxFramesPerCall) {
			throw new McpToolException($"The steps add up to {total} frames; the limit is {McpEmulation.MaxFramesPerCall}.");
		}

		//Applied by an input provider in the core, so the debugger does not need to run (it would halve emulation speed)
		HashSet<uint> touched = new();
		int maxMs = ParseMaxMs(args);
		Stopwatch clock = Stopwatch.StartNew();
		McpEmulation.RunOutcome? interrupted = null;
		int framesRun = 0;
		try {
			foreach(InputStep step in steps) {
				foreach(uint port in touched.Where(p => p != step.Port).ToList()) {
					McpNative.McpSetInput(port, new DebugControllerState()); //the previous step used another controller
					touched.Remove(port);
				}
				McpNative.McpSetInput(step.Port, step.State);
				touched.Add(step.Port);
				int left = 0;
				if(maxMs > 0) {
					left = maxMs - (int)clock.ElapsedMilliseconds;
					if(left <= 0) {
						interrupted = new McpEmulation.RunOutcome(framesRun, McpEmulation.RunStop.Timeout);
						break;
					}
				}
				McpEmulation.RunOutcome outcome = McpEmulation.RunFramesEx(step.Frames, true, null, left, framesRun, (int)total);
				framesRun += outcome.Frames;
				if(outcome.Interrupted) {
					interrupted = new McpEmulation.RunOutcome(framesRun, outcome.Stop);
					break;
				}
			}
		} finally {
			//A state with no pressed button releases the controller
			foreach(uint port in touched) {
				McpNative.McpSetInput(port, new DebugControllerState());
			}
		}
		return StatusResult(interrupted);
	}

	private static McpToolResult RunUntil(JsonObject args)
	{
		McpEmulation.EnsureRomLoaded();
		int maxFrames = (int)args.GetInt("max_frames");
		if(maxFrames < 1 || maxFrames > McpEmulation.MaxFramesPerCall) {
			throw new McpToolException($"'max_frames' must be between 1 and {McpEmulation.MaxFramesPerCall}.");
		}
		bool all = args.GetString("mode", "any").ToLowerInvariant() switch {
			"any" => false,
			"all" => true,
			_ => throw new McpToolException("'mode' must be 'any' or 'all'.")
		};
		List<McpCondition> conditions = args.GetObjectList("conditions").Select(c => McpCondition.Parse(c)).ToList();
		bool screenChanged = args.GetBool("screen_changed", false);
		if(conditions.Count == 0 && !screenChanged) {
			throw new McpToolException("'conditions' must contain at least one condition (or set screen_changed).");
		}
		ulong startHash = screenChanged ? McpNative.McpGetFrameHash() : 0;
		uint port = ParsePort(args, 0);
		DebugControllerState state = ParseButtons(args.GetStringList("buttons"));

		bool Check()
		{
			bool any = false, every = true;
			foreach(McpCondition c in conditions) {
				bool ok = c.Evaluate();
				any |= ok;
				every &= ok;
			}
			if(screenChanged) {
				bool ok = McpNative.McpGetFrameHash() != startHash;
				any |= ok;
				every &= ok;
			}
			return all ? every : any;
		}

		McpEmulation.RunOutcome outcome = new(0, McpEmulation.RunStop.Condition);
		//Already true before running a single frame (changed/increased/decreased can't be)
		if(!Check()) {
			McpNative.McpSetInput(port, state);
			try {
				outcome = McpEmulation.RunFramesEx(maxFrames, true, Check, ParseMaxMs(args));
			} finally {
				McpNative.McpSetInput(port, new DebugControllerState());
			}
		}

		JsonObject result = BuildStatus();
		result["stopped_by"] = outcome.Stop == McpEmulation.RunStop.Frames ? "max_frames" : outcome.Stop.ToString().ToLowerInvariant();
		result["frames_run"] = outcome.Frames;
		JsonArray list = new();
		foreach(McpCondition c in conditions) {
			list.Append(c.Describe());
		}
		result["conditions"] = list;
		if(screenChanged) {
			result["screen_changed"] = outcome.Stop == McpEmulation.RunStop.Condition && McpNative.McpGetFrameHash() != startHash;
		}
		return McpToolResult.Json(result);
	}
}

