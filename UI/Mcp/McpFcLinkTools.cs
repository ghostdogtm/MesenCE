using Avalonia.Threading;
using Mesen.Config;
using Mesen.Interop;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Mesen.Mcp;

/// <summary>
/// FC-LINK: the link cable between two emulated Famicoms. load_rom takes the fc_link_* arguments, get_link_status shows the
/// cable and read_memory reads the second console (the debugger only sees the first one).
/// </summary>
public static class McpFcLinkTools
{
	private const int MaxTrace = 256;
	private static readonly string[] ModeNames = { "off", "loopback", "two_consoles" };

	/// <summary>The fc_link_* arguments of load_rom; null = keep the current setting.</summary>
	public readonly record struct Options(FcLinkMode? Mode, uint? Offset, bool? SecondIsMaster);

	public static McpParam[] LoadRomParams() => new[] {
		new McpParam("fc_link", "string", "NES only. Link cable between two Famicoms (see get_link_status and docs fc-link.md): off, loopback (one console with a loopback plug) or two_consoles (both run this ROM). Omit to keep the current setting; it stays in effect for later loads."),
		new McpParam("fc_link_offset", "integer", "Power-on delay of the second console in CPU cycles (0 - 1000000)."),
		new McpParam("fc_link_master", "integer", "Which console has the master's plug: 1 (default) or 2. Use 2 to debug the slave side, which then runs on console 1.")
	};

	public static Options Parse(JsonObject args)
	{
		int? mode = args.GetChoice("fc_link", ModeNames);
		long? offset = args.GetOptionalInt("fc_link_offset", 0, 1000000);
		long? master = args.GetOptionalInt("fc_link_master", 1, 2);
		return new Options((FcLinkMode?)mode, (uint?)offset, master == null ? null : master == 2);
	}

	/// <summary>Changes the settings (when any argument was given) and returns the previous values.</summary>
	public static Options Apply(Options options)
	{
		NesConfig cfg = ConfigManager.Config.Nes;
		Options previous = new(cfg.FcLink, cfg.FcLinkStartOffset, cfg.FcLinkSecondIsMaster);
		if(options.Mode == null && options.Offset == null && options.SecondIsMaster == null) {
			return previous;
		}

		void Change()
		{
			cfg.FcLink = options.Mode ?? cfg.FcLink;
			cfg.FcLinkStartOffset = options.Offset ?? cfg.FcLinkStartOffset;
			cfg.FcLinkSecondIsMaster = options.SecondIsMaster ?? cfg.FcLinkSecondIsMaster;
			cfg.ApplyConfig();
		}

		if(McpGuiHost.IsGui) {
			Dispatcher.UIThread.Invoke(Change);
		} else {
			Change();
		}
		return previous;
	}

	/// <summary>Fails a load_rom that asked for the cable when the loaded game cannot have it.</summary>
	public static void EnsureConnected(Options options)
	{
		if(options.Mode is null or FcLinkMode.Disabled) {
			return;
		}
		McpNative.McpGetFcLinkStatus(out McpNative.FcLinkStatus status);
		if(status.Mode == 0) {
			throw new McpToolException("The ROM was loaded without the FC-LINK cable: it needs an iNES or UNIF NES/Famicom game.");
		}
	}

	public static byte[] ReadSecondConsole(MemoryType type, uint address, int length)
	{
		int size = type == MemoryType.NesMemory ? 0x10000 : type == MemoryType.NesInternalRam ? 0x800 : 0;
		if(size == 0) {
			throw new McpToolException("The second console can only be read as NesMemory or NesInternalRam.");
		}
		if(address >= size) {
			throw new McpToolException($"Address 0x{address:X} is outside of {type} (size 0x{size:X}).");
		}

		byte[] data = new byte[Math.Min(length, size - (int)address)];
		if(McpNative.McpReadSecondConsole(address, (uint)data.Length, data) < 0) {
			throw new McpToolException("There is no second console: load an NES ROM with fc_link=two_consoles.");
		}
		return data;
	}

	public static void RegisterAll(McpServer server)
	{
		McpTools.Add(server, "get_link_status", "State of the FC-LINK cable: mode, and for each console its role, output lines, the $4017 bits it sees, CPU cycle and program counter. With 'trace' also the latest output changes of both consoles in time order (like a logic analyzer).",
			McpArgs.Schema(new McpParam("trace", "integer", "How many output changes to return (0 - " + MaxTrace + ", default 0).")), GetStatus);
	}

	private static McpToolResult GetStatus(JsonObject args)
	{
		McpEmulation.EnsureRomLoaded();
		int traceLength = (int)(args.GetOptionalInt("trace", 0, MaxTrace) ?? 0);

		McpNative.McpGetFcLinkStatus(out McpNative.FcLinkStatus status);
		JsonObject result = new() { ["mode"] = ModeNames[status.Mode] };
		if(status.Mode == 0) {
			return McpToolResult.Json(result);
		}

		result["offset_cycles"] = status.StartOffset;
		McpNative.FcLinkConsole[] consoles = { status.Console1, status.Console2 };
		JsonArray list = new();
		for(int i = 0; i < status.ConsoleCount; i++) {
			McpNative.FcLinkConsole console = consoles[i];
			list.Append(new JsonObject {
				["console"] = i + 1,
				["role"] = console.Master != 0 ? "master" : "slave",
				["out1"] = (console.Out >> 1) & 1,
				["out2"] = (console.Out >> 2) & 1,
				["port_4017_bits"] = $"0x{console.InputLines:X2}",
				["cycle"] = console.Cycle,
				["pc"] = $"0x{console.ProgramCounter:X4}"
			});
		}
		result["consoles"] = list;

		if(traceLength > 0) {
			List<(long Cycle, int Console, long Out)> edges = new();
			McpNative.FcLinkEdge[] buffer = new McpNative.FcLinkEdge[traceLength];
			for(int i = 0; i < status.ConsoleCount; i++) {
				int count = McpNative.McpGetFcLinkTrace((uint)i + 1, buffer, (uint)traceLength);
				edges.AddRange(buffer.Take(count).Select(e => (e.Cycle, i + 1, e.Out)));
			}

			JsonArray trace = new();
			foreach(var edge in edges.OrderBy(e => e.Cycle).TakeLast(traceLength)) {
				trace.Append(new JsonObject {
					["cycle"] = edge.Cycle,
					["console"] = edge.Console,
					["out1"] = (edge.Out >> 1) & 1,
					["out2"] = (edge.Out >> 2) & 1
				});
			}
			result["trace"] = trace;
		}
		return McpToolResult.Json(result);
	}
}
