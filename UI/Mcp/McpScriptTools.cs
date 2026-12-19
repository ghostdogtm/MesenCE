using Avalonia.Threading;
using Mesen.Debugger.Labels;
using Mesen.Debugger.Utilities;
using Mesen.Interop;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace Mesen.Mcp;

/// <summary>Label tools (names for addresses) and Lua scripting tools.</summary>
public static class McpScriptTools
{
	/// <summary>Ids of scripts kept loaded with run_lua keep=true (they need the debugger).</summary>
	public static readonly HashSet<int> KeptScripts = new();

	public static void RegisterAll(McpServer server)
	{
		RegisterLabels(server);
		RegisterLua(server);
	}

	private static readonly HashSet<string> SymbolFileExtensions = new() { ".dbg", ".sym", ".fns", ".cdb", ".elf" };

	//Label changes raise UI events (debugger windows listen to them): run them on the UI thread in GUI mode
	private static void OnLabelThread(Action action)
	{
		if(McpGuiHost.IsGui) {
			Dispatcher.UIThread.Invoke(action);
		} else {
			action();
			//LabelManager pushes BreakpointManager's list (only assert breakpoints here) to the core: restore ours
			McpBreakTools.Reapply();
		}
	}

	private static JsonObject LabelToJson(CodeLabel label)
	{
		JsonObject obj = new() {
			["name"] = label.Label,
			["memory_type"] = label.MemoryType.ToString(),
			["address"] = "0x" + label.Address.ToString("X"),
			["length"] = label.Length,
			["comment"] = label.Comment
		};

		//CPU-visible address when the label's ROM/RAM byte is currently mapped
		foreach(CpuType cpu in EmuApi.GetRomInfo().CpuTypes) {
			if(!label.Matches(cpu)) {
				continue;
			}
			AddressInfo rel = DebugApi.GetRelativeAddress(new AddressInfo() { Address = (int)label.Address, Type = label.MemoryType }, cpu);
			if(rel.Address >= 0) {
				obj["cpu"] = cpu.ToString();
				obj["cpu_address"] = "0x" + rel.Address.ToString("X");
				break;
			}
		}
		return obj;
	}

	private static void RegisterLabels(McpServer server)
	{
		McpTools.Add(server, "set_label", "Names an address (shown in the disassembly and usable in expressions/breakpoint conditions). Replaces an existing label with the same name or at the same address.",
			McpArgs.Schema(
				new McpParam("name", "string", "Label name: letters, digits, '_' and '@', not starting with a digit.", true),
				new McpParam("address", "integer", "CPU address (number, \"0x8000\" or \"$8000\"), or an address inside memory_type when that is given.", true),
				new McpParam("cpu", "string", "CPU whose address space 'address' belongs to. Defaults to the main CPU."),
				new McpParam("memory_type", "string", "Raw memory type (see list_memory_types, e.g. NesPrgRom). If set, 'address' is an offset in that memory."),
				new McpParam("length", "integer", "Number of bytes the label covers (default 1)."),
				new McpParam("comment", "string", "Optional comment.")),
			args => {
				McpEmulation.EnsureDebugger();
				string name = args.GetString("name");
				if(!LabelManager.LabelRegex.IsMatch(name)) {
					throw new McpToolException("Invalid label name '" + name + "': use letters, digits, '_' and '@', and don't start with a digit.");
				}
				long length = args.GetInt("length", 1);
				if(length < 1 || length > LabelManager.MaxLength) {
					throw new McpToolException($"'length' must be between 1 and {LabelManager.MaxLength}.");
				}

				uint address = args.GetUInt("address");
				MemoryType memType;
				if(args.Has("memory_type")) {
					string typeName = args.GetString("memory_type");
					if(!Enum.TryParse(typeName, true, out memType) || DebugApi.GetMemorySize(memType) == 0) {
						throw new McpToolException("Unknown or unavailable memory type '" + typeName + "' (see list_memory_types).");
					}
					if(address >= DebugApi.GetMemorySize(memType)) {
						throw new McpToolException("Address is outside of " + memType + ".");
					}
				} else {
					CpuType cpu = McpDebugTools.ParseCpu(args);
					AddressInfo abs = DebugApi.GetAbsoluteAddress(new AddressInfo() { Address = (int)address, Type = cpu.ToMemoryType() });
					if(abs.Address < 0) {
						throw new McpToolException("That CPU address isn't mapped to ROM/RAM, so it can't be labeled. Pass memory_type to label a raw memory address.");
					}
					address = (uint)abs.Address;
					memType = abs.Type;
				}

				CodeLabel label = new() {
					Address = address,
					MemoryType = memType,
					Label = name,
					Comment = args.GetString("comment", ""),
					Length = (uint)length
				};
				OnLabelThread(() => LabelManager.SetLabel(label, true));
				JsonObject json = LabelToJson(label);
				if(!args.Has("memory_type")) {
					//Mirrored memory can map to several CPU addresses: echo the one that was requested
					json["cpu"] = McpDebugTools.ParseCpu(args).ToString();
					json["cpu_address"] = "0x" + args.GetUInt("address").ToString("X");
				}
				return McpToolResult.Json(json);
			});

		McpTools.Add(server, "get_labels", "Lists the labels that are currently defined.",
			McpArgs.Schema(new McpParam("cpu", "string", "Only labels visible to this CPU. Default: all labels.")),
			args => {
				McpEmulation.EnsureRomLoaded();
				var labels = args.Has("cpu") ? LabelManager.GetLabels(McpDebugTools.ParseCpu(args)) : LabelManager.GetAllLabels();
				JsonArray list = new();
				foreach(CodeLabel label in labels.OrderBy(l => l.MemoryType).ThenBy(l => l.Address)) {
					list.Append(LabelToJson(label));
				}
				return McpToolResult.Json(new JsonObject { ["count"] = list.Count, ["labels"] = list });
			});

		McpTools.Add(server, "export_labels", "Writes all labels to a Mesen label file (.mlb) that can be loaded again with import_labels or in the GUI debugger.",
			McpArgs.Schema(new McpParam("path", "string", "Absolute path of the .mlb file to write.", true)),
			args => {
				McpEmulation.EnsureRomLoaded();
				string path = Path.GetFullPath(args.GetString("path"));
				Directory.CreateDirectory(Path.GetDirectoryName(path)!);
				int count = LabelManager.GetAllLabels().Count;
				MesenLabelFile.Export(path);
				return McpToolResult.Json(new JsonObject { ["path"] = path, ["exported"] = count });
			});

		McpTools.Add(server, "import_labels", "Loads labels from a Mesen label file (.mlb): existing labels are kept, labels with the same name or address are replaced, labels for memory the loaded ROM doesn't have are skipped. Also accepts the symbol files of assemblers/compilers: .dbg (ca65/cc65), .sym (WLA-DX, RGBDS, bass, PCEAS), .fns (NESASM), .cdb (SDCC) and .elf; these follow the debugger's import rules (the 'reset labels on import' setting may clear the labels first).",
			McpArgs.Schema(new McpParam("path", "string", "Absolute path of the .mlb/.dbg/.sym/.fns/.cdb/.elf file.", true)),
			args => {
				McpEmulation.EnsureDebugger();
				string path = Path.GetFullPath(args.GetString("path"));
				if(!File.Exists(path)) {
					throw new McpToolException("File not found: " + path);
				}
				int before = LabelManager.GetAllLabels().Count;
				string ext = Path.GetExtension(path).ToLowerInvariant();
				if(SymbolFileExtensions.Contains(ext)) {
					OnLabelThread(() => DebugWorkspaceManager.ImportSymbolFile(path));
					int now = LabelManager.GetAllLabels().Count;
					return McpToolResult.Json(new JsonObject { ["path"] = path, ["format"] = ext.TrimStart('.'), ["labels_before"] = before, ["labels_now"] = now });
				}
				if(ext != ".mlb") {
					throw new McpToolException("Unsupported file type '" + ext + "'. Use .mlb, .dbg, .sym, .fns, .cdb or .elf.");
				}
				int errors = 0, rows = 0;
				List<CodeLabel> labels = new();
				foreach(string row in File.ReadAllLines(path, System.Text.Encoding.UTF8)) {
					if(row.Trim().Length == 0) {
						continue;
					}
					rows++;
					CodeLabel? label = CodeLabel.FromString(row);
					if(label == null) {
						errors++;
					} else {
						labels.Add(label);
					}
				}
				OnLabelThread(() => LabelManager.SetLabels(labels));
				return McpToolResult.Json(new JsonObject {
					["path"] = path,
					["rows"] = rows,
					["parse_errors"] = errors,
					["labels_before"] = before,
					["labels_now"] = LabelManager.GetAllLabels().Count
				});
			});

		McpTools.Add(server, "delete_label", "Deletes a label by name, or all labels with all=true.",
			McpArgs.Schema(
				new McpParam("name", "string", "Label name."),
				new McpParam("all", "boolean", "Delete every label (default false).")),
			args => {
				McpEmulation.EnsureRomLoaded();
				if(args.GetBool("all", false)) {
					int count = LabelManager.GetAllLabels().Count;
					OnLabelThread(LabelManager.ResetLabels);
					return McpToolResult.Json(new JsonObject { ["deleted"] = count });
				}

				string name = args.GetString("name");
				CodeLabel? label = LabelManager.GetLabel(name);
				if(label == null) {
					throw new McpToolException("No label named '" + name + "'.");
				}
				OnLabelThread(() => LabelManager.DeleteLabel(label, true));
				return McpToolResult.Json(new JsonObject { ["deleted"] = 1 });
			});
	}

	private static void RegisterLua(McpServer server)
	{
		McpTools.Add(server, "run_lua", "Runs a Lua script (Mesen scripting API: emu.read/write, emu.log, emu.addEventCallback, ...). The top-level code runs immediately and its log output is returned. With keep=true the script stays loaded so its callbacks fire during run_frames/resume; read its output later with get_script_log and unload it with remove_script.",
			McpArgs.Schema(
				new McpParam("code", "string", "Lua source code.", true),
				new McpParam("name", "string", "Script name shown in logs (default \"mcp\")."),
				new McpParam("keep", "boolean", "Keep the script loaded (default false: it is unloaded right after its top-level code ran).")),
			args => {
				McpEmulation.EnsureDebugger();
				string code = args.GetString("code");
				if(string.IsNullOrWhiteSpace(code)) {
					throw new McpToolException("'code' is empty.");
				}
				bool keep = args.GetBool("keep", false);

				int id = DebugApi.LoadScript(args.GetString("name", "mcp"), "", code);
				if(id < 0) {
					throw new McpToolException("Failed to load the script.");
				}
				string log = DebugApi.GetScriptLog(id);
				if(!keep) {
					DebugApi.RemoveScript(id);
				} else {
					lock(KeptScripts) { KeptScripts.Add(id); }
				}

				JsonObject result = new() { ["log"] = log };
				if(keep) {
					result["script_id"] = id;
				}
				return McpToolResult.Json(result);
			});

		McpTools.Add(server, "get_script_log", "Returns the accumulated log output of a script kept loaded with run_lua keep=true.",
			McpArgs.Schema(new McpParam("script_id", "integer", "Id returned by run_lua.", true)),
			args => {
				McpEmulation.EnsureDebugger();
				return McpToolResult.Json(new JsonObject { ["log"] = DebugApi.GetScriptLog((int)args.GetInt("script_id")) });
			});

		McpTools.Add(server, "remove_script", "Unloads a script that was kept loaded.",
			McpArgs.Schema(new McpParam("script_id", "integer", "Id returned by run_lua.", true)),
			args => {
				McpEmulation.EnsureDebugger();
				DebugApi.RemoveScript((int)args.GetInt("script_id"));
				lock(KeptScripts) { KeptScripts.Remove((int)args.GetInt("script_id")); }
				return McpToolResult.Text("Script removed.");
			});
	}
}
