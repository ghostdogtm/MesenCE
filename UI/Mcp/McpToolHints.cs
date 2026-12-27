using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace Mesen.Mcp;

/// <summary>
/// MCP tool annotations (readOnlyHint, destructiveHint, idempotentHint, openWorldHint, title). Clients use them to decide
/// which calls need confirmation: read-only tools can be allowed freely, destructive ones deserve a prompt.
/// Tools that are not listed are treated as "changes state, not destructive".
/// </summary>
internal static class McpToolHints
{
	private static readonly HashSet<string> ReadOnly = new() {
		"get_status", "list_memory_types", "read_memory", "screenshot", "get_screen_hash", "get_screen_text", "get_palette", "get_sprites",
		"get_tilemap", "get_watch", "memory_search_results", "list_state_slots", "get_log", "get_script_log", "get_events", "get_cheats",
		"get_movie_state", "get_labels", "list_breakpoints", "disassemble", "evaluate", "get_cpu_state", "get_pc", "get_callstack",
		"get_trace", "get_link_status", "get_access_counts", "get_profile", "get_cdl_stats", "search_bytes", "memory_diff", "list_snapshots", "search_docs", "read_doc"
	};

	//Replace or remove state the agent may want back: loaded game, memory, saved data, breakpoints...
	private static readonly HashSet<string> Destructive = new() {
		"load_rom", "reset", "power_cycle", "load_state", "write_memory", "save_state", "delete_state_slot", "delete_label", "remove_breakpoint",
		"remove_script", "save_rom", "save_cdl", "export_labels", "set_cheats", "clear_trace", "clear_watch", "reset_access_counts", "reset_cdl",
		"reset_profiler", "load_cdl", "movie_play", "movie_record", "run_lua", "batch", "delete_snapshot"
	};

	//Calling it again with the same arguments leaves the same state
	private static readonly HashSet<string> Idempotent = new() {
		"pause", "write_memory", "delete_state_slot", "delete_label", "remove_breakpoint", "set_label", "set_watch", "clear_watch", "set_cheats",
		"clear_trace", "reset_access_counts", "reset_cdl", "reset_profiler", "delete_snapshot"
	};

	public static JsonObject For(string name)
	{
		bool readOnly = ReadOnly.Contains(name);
		JsonObject hints = new() {
			["title"] = Title(name),
			["readOnlyHint"] = readOnly
		};
		if(!readOnly) {
			hints["destructiveHint"] = Destructive.Contains(name);
			hints["idempotentHint"] = Idempotent.Contains(name);
		}
		hints["openWorldHint"] = false; //nothing here reaches outside the emulator and the local file system
		return hints;
	}

	/// <summary>"run_until" -> "Run until".</summary>
	private static string Title(string name)
	{
		string text = name.Replace('_', ' ');
		return text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);
	}
}
