using Mesen.Debugger.Labels;
using Mesen.Debugger.ViewModels;
using Mesen.Interop;
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace Mesen.Mcp;

/// <summary>Profiler, code/data logger (CDL) and ROM export.</summary>
public static class McpProfileTools
{
	private const int MaxFunctions = 100000;
	private static ProfiledFunction[]? _profilerBuffer;

	public static void RegisterAll(McpServer server)
	{
		McpTools.Add(server, "get_profile", "Returns the profiler's per-function cycle counts (functions are detected from calls/interrupts while the debugger is active, so run some frames first).",
			McpArgs.Schema(
				new McpParam("cpu", "string", "CPU to inspect. Defaults to the main CPU."),
				new McpParam("sort", "string", "exclusive (default), inclusive, calls or avg."),
				new McpParam("limit", "integer", "Maximum functions to return (1-500, default 30).")),
			args => {
				McpEmulation.EnsureDebugger();
				CpuType cpu = McpDebugTools.ParseCpu(args);
				string sort = args.GetString("sort", "exclusive").ToLowerInvariant();
				if(sort is not ("exclusive" or "inclusive" or "calls" or "avg")) {
					throw new McpToolException("'sort' must be exclusive, inclusive, calls or avg.");
				}
				long limit = args.GetInt("limit", 30);
				if(limit < 1 || limit > 500) {
					throw new McpToolException("'limit' must be between 1 and 500.");
				}

				//Reused between calls (~8 MB; tool calls are serialized by the server)
				ProfiledFunction[] data = _profilerBuffer ??= new ProfiledFunction[MaxFunctions];
				int count = DebugApi.GetProfilerData(cpu, ref data);
				var funcs = data.Take(count);
				IOrderedEnumerable<ProfiledFunction> ordered = sort switch {
					"inclusive" => funcs.OrderByDescending(f => f.InclusiveCycles),
					"calls" => funcs.OrderByDescending(f => f.CallCount),
					"avg" => funcs.OrderByDescending(f => f.GetAvgCycles()),
					_ => funcs.OrderByDescending(f => f.ExclusiveCycles)
				};

				JsonArray list = new();
				foreach(ProfiledFunction f in ordered.Take((int)limit)) {
					list.Append(new JsonObject {
						["name"] = f.GetFunctionName(cpu),
						["address"] = f.Address.Address < 0 ? null : "0x" + f.Address.Address.ToString("X"),
						["memory_type"] = f.Address.Address < 0 ? null : f.Address.Type.ToString(),
						["calls"] = f.CallCount,
						["exclusive_cycles"] = f.ExclusiveCycles,
						["inclusive_cycles"] = f.InclusiveCycles,
						["avg_cycles"] = f.GetAvgCycles(),
						["min_cycles"] = f.MinCycles,
						["max_cycles"] = f.MaxCycles
					});
				}
				return McpToolResult.Json(new JsonObject {
					["cpu"] = cpu.ToString(),
					["function_count"] = count,
					["returned"] = list.Count,
					["functions"] = list
				});
			});

		McpTools.Add(server, "reset_profiler", "Clears the profiler's counters.",
			McpArgs.Schema(new McpParam("cpu", "string", "CPU to reset. Defaults to the main CPU.")),
			args => {
				McpEmulation.EnsureDebugger();
				CpuType cpu = McpDebugTools.ParseCpu(args);
				DebugApi.ResetProfiler(cpu);
				return McpToolResult.Text("Profiler reset for " + cpu + ".");
			});

		McpTools.Add(server, "get_cdl_stats", "Returns code/data logger statistics: how much of the program ROM has been seen executing as code or read as data (only code run while the debugger was active is logged).",
			McpArgs.Schema(new McpParam("cpu", "string", "CPU whose program ROM to inspect. Defaults to the main CPU.")),
			args => {
				McpEmulation.EnsureDebugger();
				MemoryType mem = PrgRom(args, out CpuType cpu);
				CdlStatistics s = DebugApi.GetCdlStatistics(mem);
				return McpToolResult.Json(new JsonObject {
					["cpu"] = cpu.ToString(),
					["memory_type"] = mem.ToString(),
					["total_bytes"] = s.TotalBytes,
					["code_bytes"] = s.CodeBytes,
					["data_bytes"] = s.DataBytes,
					["jump_targets"] = s.JumpTargetCount,
					["functions"] = s.FunctionCount,
					["chr_total_bytes"] = s.TotalChrBytes,
					["chr_drawn_bytes"] = s.DrawnChrBytes
				});
			});

		McpTools.Add(server, "reset_cdl", "Clears all code/data logger information.",
			McpArgs.Schema(new McpParam("cpu", "string", "CPU whose program ROM to reset. Defaults to the main CPU.")),
			args => {
				McpEmulation.EnsureDebugger();
				MemoryType mem = PrgRom(args, out _);
				DebugApi.ResetCdl(mem);
				return McpToolResult.Text("CDL reset for " + mem + ".");
			});

		McpTools.Add(server, "save_cdl", "Saves the code/data log to a Mesen .cdl file.",
			McpArgs.Schema(
				new McpParam("path", "string", "Absolute path of the .cdl file to write.", true),
				new McpParam("cpu", "string", "CPU whose program ROM to save. Defaults to the main CPU.")),
			args => {
				McpEmulation.EnsureDebugger();
				MemoryType mem = PrgRom(args, out _);
				string path = Path.GetFullPath(args.GetString("path"));
				Directory.CreateDirectory(Path.GetDirectoryName(path)!);
				DebugApi.SaveCdlFile(mem, path);
				if(!File.Exists(path)) {
					throw new McpToolException("The CDL file was not created: " + path);
				}
				return McpToolResult.Json(new JsonObject { ["path"] = path, ["size"] = new FileInfo(path).Length });
			});

		McpTools.Add(server, "load_cdl", "Loads a Mesen .cdl file (it must match the loaded ROM) and merges it into the code/data log.",
			McpArgs.Schema(
				new McpParam("path", "string", "Absolute path of the .cdl file.", true),
				new McpParam("cpu", "string", "CPU whose program ROM to load into. Defaults to the main CPU.")),
			args => {
				McpEmulation.EnsureDebugger();
				MemoryType mem = PrgRom(args, out _);
				string path = Path.GetFullPath(args.GetString("path"));
				if(!File.Exists(path)) {
					throw new McpToolException("File not found: " + path);
				}
				DebugApi.LoadCdlFile(mem, path);
				CdlStatistics s = DebugApi.GetCdlStatistics(mem);
				return McpToolResult.Json(new JsonObject { ["code_bytes"] = s.CodeBytes, ["data_bytes"] = s.DataBytes, ["total_bytes"] = s.TotalBytes });
			});

		McpTools.Add(server, "save_rom", "Writes the loaded ROM (with any changes made by write_memory to ROM) to a file, or the changes only as an IPS patch. Optionally strips ROM bytes by CDL usage.",
			McpArgs.Schema(
				new McpParam("path", "string", "Absolute path of the output file.", true),
				new McpParam("ips", "boolean", "Write an IPS patch instead of a full ROM (default false)."),
				new McpParam("strip", "string", "none (default), unused (zero bytes never used according to the CDL) or used.")),
			args => {
				McpEmulation.EnsureDebugger();
				string path = Path.GetFullPath(args.GetString("path"));
				CdlStripOption strip = args.GetString("strip", "none").ToLowerInvariant() switch {
					"none" => CdlStripOption.StripNone,
					"unused" => CdlStripOption.StripUnused,
					"used" => CdlStripOption.StripUsed,
					_ => throw new McpToolException("'strip' must be none, unused or used.")
				};
				Directory.CreateDirectory(Path.GetDirectoryName(path)!);
				if(!DebugApi.SaveRomToDisk(path, args.GetBool("ips", false), strip) || !File.Exists(path)) {
					throw new McpToolException("The core could not save the ROM to " + path + ".");
				}
				return McpToolResult.Json(new JsonObject { ["path"] = path, ["size"] = new FileInfo(path).Length });
			});
	}

	private static MemoryType PrgRom(JsonObject args, out CpuType cpu)
	{
		cpu = McpDebugTools.ParseCpu(args);
		MemoryType mem = cpu.GetPrgRomMemoryType();
		if(mem == MemoryType.None || DebugApi.GetMemorySize(mem) == 0) {
			throw new McpToolException(cpu + " has no program ROM to log.");
		}
		return mem;
	}
}
