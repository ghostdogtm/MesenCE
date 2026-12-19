using Mesen.Interop;
using System;
using System.Linq;
using System.Text.Json.Nodes;

namespace Mesen.Mcp;

/// <summary>Debugger tools. The debugger is started lazily by McpEmulation.EnsureDebugger.</summary>
public static class McpDebugTools
{
	public static void RegisterAll(McpServer server)
	{
		McpTools.Add(server, "evaluate", "Evaluates a debugger expression (registers, labels, memory reads like [$2000], arithmetic) and returns the value.",
			McpArgs.Schema(
				new McpParam("expression", "string", "Expression, e.g. \"A + 1\", \"[$4016] & 1\", \"PC\".", true),
				new McpParam("cpu", "string", "CPU name (see get_status 'cpus'). Defaults to the main CPU.")),
			args => {
				McpEmulation.EnsureDebugger();
				CpuType cpu = ParseCpu(args);
				long value = DebugApi.EvaluateExpression(args.GetString("expression"), cpu, out EvalResultType resultType, false);
				return McpToolResult.Json(new JsonObject {
					["value"] = value,
					["hex"] = "0x" + value.ToString("X"),
					["result_type"] = resultType.ToString()
				});
			});

		McpTools.Add(server, "get_pc", "Returns the program counter of a CPU.",
			McpArgs.Schema(new McpParam("cpu", "string", "CPU name. Defaults to the main CPU.")),
			args => {
				McpEmulation.EnsureDebugger();
				CpuType cpu = ParseCpu(args);
				uint pc = DebugApi.GetProgramCounter(cpu, false);
				return McpToolResult.Json(new JsonObject { ["cpu"] = cpu.ToString(), ["pc"] = pc, ["hex"] = "0x" + pc.ToString("X") });
			});

		McpTools.Add(server, "disassemble", "Disassembles code starting at an address (CPU address space). Default mode \"linear\" decodes instruction after instruction from exactly that address, so it also works on code that was never executed (each line has verified=true when that code was executed, false when it is only a best-effort decoding that may be data). Mode \"listing\" returns the debugger's listing, which aligns to previously executed code.",
			McpArgs.Schema(
				new McpParam("address", "integer", "Start address (number, \"0x8000\" or \"$8000\").", true),
				new McpParam("rows", "integer", "Number of lines (default 16, max 256)."),
				new McpParam("cpu", "string", "CPU name. Defaults to the main CPU."),
				new McpParam("mode", "string", "\"linear\" (default) or \"listing\".")),
			args => {
				McpEmulation.EnsureDebugger();
				CpuType cpu = ParseCpu(args);
				uint address = args.GetUInt("address");
				int rows = (int)Math.Clamp(args.GetInt("rows", 16), 1, 256);
				string mode = args.GetString("mode", "linear").ToLowerInvariant();
				if(mode != "linear" && mode != "listing") {
					throw new McpToolException("'mode' must be \"linear\" or \"listing\".");
				}

				Mesen.Debugger.CodeLineData[] data = mode == "linear"
					? DebugApi.GetLinearDisassembly(cpu, address, (uint)rows)
					: DebugApi.GetDisassemblyOutput(cpu, address, (uint)rows);

				JsonArray lines = new();
				foreach(Mesen.Debugger.CodeLineData line in data) {
					if(line.Address < 0 || line.Flags.HasFlag(Mesen.Debugger.LineFlags.Empty) || string.IsNullOrEmpty(line.Text)) {
						continue;
					}
					lines.Append(new JsonObject {
						["address"] = "0x" + line.Address.ToString("X"),
						["bytes"] = line.ByteCodeStr,
						["text"] = line.Text,
						["verified"] = line.Flags.HasFlag(Mesen.Debugger.LineFlags.VerifiedCode)
					});
				}
				return McpToolResult.Json(new JsonObject { ["cpu"] = cpu.ToString(), ["mode"] = mode, ["lines"] = lines });
			});
	}

	public static CpuType ParseCpu(JsonObject args)
	{
		string name = args.GetString("cpu", "");
		RomInfo info = EmuApi.GetRomInfo();
		if(name == "") {
			return info.ConsoleType.GetMainCpuType();
		}
		if(!Enum.TryParse(name, true, out CpuType cpu) || !info.CpuTypes.Contains(cpu)) {
			throw new McpToolException($"Unknown CPU '{name}'. Available: {string.Join(", ", info.CpuTypes)}");
		}
		return cpu;
	}
}


