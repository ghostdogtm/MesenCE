using Mesen.Config;
using Mesen.Debugger.ViewModels;
using Mesen.Interop;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace Mesen.Mcp;

/// <summary>Execution trace log and memory access counter tools.</summary>
public static class McpTraceTools
{
	private const int MaxTraceRows = 2000;
	private const int MaxCounterRows = 1000;

	private static bool _tracing;
	public static bool IsTracing => _tracing;
	private static (CpuType? only, string condition, string? format) _last = (null, "", null);

	public static void RegisterAll(McpServer server)
	{
		McpTools.Add(server, "trace_start", "Starts logging every executed instruction (address, disassembly, registers) into a ring buffer of the last 30000 rows. Clears the previous trace. Read it with get_trace.",
			McpArgs.Schema(
				new McpParam("cpu", "string", "Only trace this CPU. Defaults to all CPUs of the console."),
				new McpParam("condition", "string", "Optional debugger expression; only instructions where it is non-zero are logged (e.g. \"PC >= $C000\")."),
				new McpParam("format", "string", "Optional custom trace format (e.g. \"[PC,4h] [Disassembly] A:[A,2h]\"). Defaults to the standard format with registers.")),
			args => {
				McpEmulation.EnsureDebugger();
				bool filter = args.ContainsKey("cpu");
				CpuType only = filter ? McpDebugTools.ParseCpu(args) : default;
				string condition = args.GetString("condition", "");
				string? format = args.ContainsKey("format") ? args.GetString("format") : null;
				_last = (filter ? only : null, condition, format);
				_tracing = true;
				SetOptions(_last.only, true, _last.condition, _last.format);
				DebugApi.ClearExecutionTrace();
				return McpToolResult.Text("Trace started.");
			});

		McpTools.Add(server, "trace_stop", "Stops logging instructions. The buffer is kept, so get_trace still works.",
			McpArgs.Schema(),
			_ => {
				McpEmulation.EnsureDebugger();
				_tracing = false;
				SetOptions(_last.only, false, _last.condition, _last.format);
				return McpToolResult.Text("Trace stopped.");
			});

		McpTools.Add(server, "get_trace", "Returns the most recent traced instructions in chronological order (oldest first).",
			McpArgs.Schema(
				new McpParam("rows", "integer", $"How many of the latest rows to return (1-{MaxTraceRows}, default 100)."),
				new McpParam("skip", "integer", "Skip this many of the newest rows first (to page backwards). Default 0.")),
			args => {
				McpEmulation.EnsureDebugger();
				int rows = (int)args.GetInt("rows", 100);
				int skip = (int)args.GetInt("skip", 0);
				if(rows < 1 || rows > MaxTraceRows || skip < 0) {
					throw new McpToolException($"'rows' must be between 1 and {MaxTraceRows} and 'skip' must not be negative.");
				}

				//Rows of a disabled logger are not readable: enable it (without logging, emulation is paused) while reading
				if(!_tracing) {
					SetOptions(_last.only, true, _last.condition, _last.format);
				}
				int total = (int)DebugApi.GetExecutionTraceSize();
				TraceRow[] data = DebugApi.GetExecutionTrace((uint)skip, (uint)rows);
				JsonArray lines = new();
				for(int i = data.Length - 1; i >= 0; i--) {
					lines.Add((JsonNode)new JsonObject {
						["cpu"] = data[i].Type.ToString(),
						["pc"] = "0x" + data[i].ProgramCounter.ToString("X"),
						["text"] = data[i].GetOutput().TrimEnd()
					});
				}
				if(!_tracing) {
					SetOptions(_last.only, false, _last.condition, _last.format);
				}
				return McpToolResult.Json(new JsonObject { ["buffered_rows"] = total, ["returned"] = data.Length, ["lines"] = lines });
			});

		McpTools.Add(server, "clear_trace", "Empties the trace buffer.",
			McpArgs.Schema(),
			_ => {
				McpEmulation.EnsureDebugger();
				DebugApi.ClearExecutionTrace();
				return McpToolResult.Text("Trace cleared.");
			});

		McpTools.Add(server, "reset_access_counts", "Resets the memory read/write/execute counters (use before running the code you want to profile).",
			McpArgs.Schema(),
			_ => {
				McpEmulation.EnsureDebugger();
				DebugApi.ResetMemoryAccessCounts();
				return McpToolResult.Text("Counters reset.");
			});

		McpTools.Add(server, "get_access_counts", "Lists the addresses of a memory type that were read, written or executed since the last reset, most-accessed first. Finding which RAM address changes on damage/pickup = find the variable.",
			McpArgs.Schema(
				new McpParam("type", "string", "Memory type (see list_memory_types), e.g. NesInternalRam.", true),
				new McpParam("kind", "string", "\"write\" (default), \"read\" or \"exec\"."),
				new McpParam("address", "integer", "First address of the range (default 0)."),
				new McpParam("length", "integer", "Range length (default: whole memory)."),
				new McpParam("limit", "integer", $"Max entries (1-{MaxCounterRows}, default 50).")),
			args => {
				McpEmulation.EnsureDebugger();
				MemoryType type = McpTools.ParseMemoryTypeName(args.GetString("type"));
				string kind = args.GetString("kind", "write").ToLowerInvariant();
				if(kind != "write" && kind != "read" && kind != "exec") {
					throw new McpToolException("'kind' must be \"read\", \"write\" or \"exec\".");
				}
				int limit = (int)args.GetInt("limit", 50);
				if(limit < 1 || limit > MaxCounterRows) {
					throw new McpToolException($"'limit' must be between 1 and {MaxCounterRows}.");
				}
				int size = DebugApi.GetMemorySize(type);
				long address = args.GetInt("address", 0);
				long length = args.GetInt("length", size - address);
				if(address < 0 || length < 1 || address + length > size) {
					throw new McpToolException($"Range is outside the memory type ({size} bytes).");
				}

				AddressCounters[] counts = DebugApi.GetMemoryAccessCounts((uint)address, (uint)length, type);
				List<(long addr, uint n)> hits = new();
				for(int i = 0; i < counts.Length; i++) {
					uint n = kind switch { "read" => counts[i].ReadCounter, "exec" => counts[i].ExecCounter, _ => counts[i].WriteCounter };
					if(n > 0) {
						hits.Add((address + i, n));
					}
				}

				JsonArray list = new();
				foreach((long addr, uint n) in hits.OrderByDescending(h => h.n).ThenBy(h => h.addr).Take(limit)) {
					list.Add((JsonNode)new JsonObject { ["address"] = "0x" + addr.ToString("X"), ["count"] = n });
				}
				return McpToolResult.Json(new JsonObject { ["type"] = type.ToString(), ["kind"] = kind, ["total_addresses"] = hits.Count, ["entries"] = list });
			});
	}

	private static void SetOptions(CpuType? only, bool enable, string condition, string? customFormat)
	{
		foreach(CpuType cpu in EmuApi.GetRomInfo().CpuTypes) {
			TraceLoggerCpuConfig cfg = new();
			string format = customFormat ?? TraceLoggerOptionTab.GetAutoFormat(cfg, cpu);
			InteropTraceLoggerOptions options = new() {
				Enabled = enable && (only == null || only == cpu),
				UseLabels = true,
				IndentCode = false,
				Format = Encoding.UTF8.GetBytes(format),
				Condition = Encoding.UTF8.GetBytes(condition)
			};
			Array.Resize(ref options.Condition, 1000);
			Array.Resize(ref options.Format, 1000);
			DebugApi.SetTraceOptions(cpu, options);
		}
	}
}
