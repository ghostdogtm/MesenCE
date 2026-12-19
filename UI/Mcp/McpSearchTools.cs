using Mesen.Interop;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Mesen.Mcp;

/// <summary>
/// memory_search_*: finds where the game keeps a value (lives, health, coordinates...) by snapshotting a RAM region
/// and filtering the addresses by how their value changed. Works on console memory buffers, without the debugger.
/// </summary>
public static class McpSearchTools
{
	private const int MaxRegionBytes = 16 * 1024 * 1024;
	private static McpMemorySearch? _search;
	private static MemoryType _type;

	private sealed record Snapshot(MemoryType Type, uint Start, byte[] Data);

	private const int MaxSnapshots = 16;
	private const long MaxSnapshotBytes = 32 * 1024 * 1024;
	private const int MaxSearchBytes = 16 * 1024 * 1024;
	private static readonly Dictionary<string, Snapshot> _snapshots = new();

	public static void Reset()
	{
		lock(typeof(McpSearchTools)) {
			_search = null;
			_snapshots.Clear();
		}
	}

	/// <summary>Reads 'length' bytes of a region (all the rest of it when length is absent), for search_bytes and snapshots.</summary>
	private static (MemoryType Type, uint Start, byte[] Data) ReadRange(JsonObject args)
	{
		McpEmulation.EnsureRomLoaded();
		MemoryType type = McpTools.ParseMemoryTypeName(args.GetString("type"));
		uint start = args.GetUInt("start", 0);
		int size = McpTools.MemorySize(type);
		if(size <= 0) {
			throw new McpToolException($"Memory type {type} is not available for the loaded game.");
		}
		if(start >= size) {
			throw new McpToolException($"'start' 0x{start:X} is outside of {type} (size 0x{size:X}).");
		}
		long length = args.Has("length") ? args.GetInt("length") : size - start;
		if(length < 1) {
			throw new McpToolException("'length' must be at least 1.");
		}
		length = Math.Min(length, size - start);
		if(length > MaxSearchBytes) {
			throw new McpToolException($"The range is {length} bytes; at most {MaxSearchBytes} can be read at once. Use 'start' and 'length' to narrow it.");
		}
		return (type, start, McpTools.ReadBlock(type, start, (int)length));
	}

	private static string ValidName(JsonObject args)
	{
		string name = args.GetString("name");
		if(name.Length == 0 || name.Length > 64 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-')) {
			throw new McpToolException("A snapshot name has 1-64 characters: letters, digits, _ . -");
		}
		return name;
	}

	private static string Hex(byte[] data, int offset, int length)
	{
		return Convert.ToHexString(data, offset, length).Chunk(2).Select(c => new string(c)).Aggregate(new System.Text.StringBuilder(), (sb, h) => sb.Length == 0 ? sb.Append(h) : sb.Append(' ').Append(h)).ToString();
	}

	private static void RegisterByteAndSnapshotTools(McpServer server)
	{
		McpTools.Add(server, "search_bytes", "Finds a byte pattern or text in a memory type (ROM, RAM, VRAM, CPU address spaces...): use it to locate strings, code sequences (\"A9 ?? 8D 00 20\" = LDA #imm / STA $2000) and data tables. Returns the addresses with a few bytes of context. Plain memory types are searched without the debugger; a CPU address space range that includes registers (e.g. all of NesMemory) starts it, so prefer start/length or the underlying memory.",
			McpArgs.Schema(
				new McpParam("type", "string", "Memory type to search, e.g. NesPrgRom, NesInternalRam, NesMemory (see list_memory_types).", true),
				new McpParam("pattern", "string", "Hex bytes, ?? or * matches any byte: \"A9 ?? 8D 00 20\". Give either 'pattern' or 'text'."),
				new McpParam("text", "string", "Text to find: ASCII, or encoded with the character table of 'tbl_path'."),
				new McpParam("tbl_path", "string", "Path of a .tbl file that maps bytes to characters (for 'text')."),
				new McpParam("start", "integer", "First address to search (default 0)."),
				new McpParam("length", "integer", "Number of bytes to search (default: to the end; at most " + MaxSearchBytes + ")."),
				new McpParam("max_results", "integer", "How many matches to return (default 100, max 1000).")),
			args => {
				bool hasPattern = args.Has("pattern"), hasText = args.Has("text");
				if(hasPattern == hasText) {
					throw new McpToolException("Give either 'pattern' or 'text'.");
				}
				McpBytePattern pattern;
				if(hasPattern) {
					pattern = McpBytePattern.Parse(args.GetString("pattern"));
				} else {
					string text = args.GetString("text");
					if(args.Has("tbl_path")) {
						pattern = McpBytePattern.FromBytes(McpPpuTools.LoadTbl(args.GetString("tbl_path")).GetBytes(text));
					} else {
						if(text.Any(c => c > 0x7F)) {
							throw new McpToolException("Only ASCII text can be searched without a .tbl file.");
						}
						pattern = McpBytePattern.FromBytes(System.Text.Encoding.ASCII.GetBytes(text));
					}
				}
				int max = ParseLimit(args, 100, "max_results");
				var range = ReadRange(args);

				List<int> offsets = pattern.FindAll(range.Data, max + 1);
				bool truncated = offsets.Count > max;
				JsonArray matches = new();
				foreach(int offset in offsets.Take(max)) {
					int from = Math.Max(0, offset - 8), to = Math.Min(range.Data.Length, offset + pattern.Length + 8);
					matches.Append(new JsonObject {
						["address"] = "0x" + (range.Start + (uint)offset).ToString("X"),
						["context_address"] = "0x" + (range.Start + (uint)from).ToString("X"),
						["context"] = Hex(range.Data, from, to - from)
					});
				}
				return McpToolResult.Json(new JsonObject {
					["type"] = range.Type.ToString(), ["searched_bytes"] = range.Data.Length, ["count"] = matches.Count, ["truncated"] = truncated, ["matches"] = matches
				});
			});

		McpTools.Add(server, "memory_snapshot", "Saves a copy of a memory region under a name so memory_diff can later show which bytes changed (e.g. what a jump or a button press touched). Up to " + MaxSnapshots + " snapshots; cleared when a ROM is loaded. Replaces a snapshot of the same name.",
			McpArgs.Schema(
				new McpParam("name", "string", "Snapshot name (letters, digits, _ . -).", true),
				new McpParam("type", "string", "Memory type, e.g. NesInternalRam (see list_memory_types).", true),
				new McpParam("start", "integer", "First address (default 0)."),
				new McpParam("length", "integer", "Number of bytes (default: to the end).")),
			args => {
				string name = ValidName(args);
				var range = ReadRange(args);
				lock(typeof(McpSearchTools)) {
					long total = range.Data.Length + _snapshots.Where(s => s.Key != name).Sum(s => (long)s.Value.Data.Length);
					if(!_snapshots.ContainsKey(name) && _snapshots.Count >= MaxSnapshots) {
						throw new McpToolException($"At most {MaxSnapshots} snapshots can exist; delete some with delete_snapshot.");
					}
					if(total > MaxSnapshotBytes) {
						throw new McpToolException($"The snapshots would use {total} bytes; the limit is {MaxSnapshotBytes}. Delete some with delete_snapshot.");
					}
					_snapshots[name] = new Snapshot(range.Type, range.Start, range.Data);
				}
				return McpToolResult.Text($"Saved snapshot '{name}': {range.Data.Length} bytes of {range.Type} from 0x{range.Start:X}.");
			});

		McpTools.Add(server, "memory_diff", "Compares a snapshot with the memory now (or with another snapshot) and lists the changed byte ranges with their old and new values.",
			McpArgs.Schema(
				new McpParam("name", "string", "Snapshot to compare (the 'before' side).", true),
				new McpParam("against", "string", "Another snapshot of the same type and range to compare with. Default: the memory right now."),
				new McpParam("max_results", "integer", "How many ranges to list (default 100, max 1000).")),
			args => {
				string name = ValidName(args);
				int max = ParseLimit(args, 100, "max_results");
				Snapshot before, after;
				lock(typeof(McpSearchTools)) {
					before = _snapshots.GetValueOrDefault(name) ?? throw new McpToolException($"No snapshot named '{name}'. See list_snapshots.");
					if(args.Has("against")) {
						string other = args.GetString("against");
						after = _snapshots.GetValueOrDefault(other) ?? throw new McpToolException($"No snapshot named '{other}'. See list_snapshots.");
						if(after.Type != before.Type || after.Start != before.Start || after.Data.Length != before.Data.Length) {
							throw new McpToolException("The two snapshots cover different memory ranges.");
						}
					} else {
						after = null!;
					}
				}
				if(after == null) {
					McpEmulation.EnsureRomLoaded();
					after = new Snapshot(before.Type, before.Start, McpTools.ReadBlock(before.Type, before.Start, before.Data.Length));
					if(after.Data.Length != before.Data.Length) {
						throw new McpToolException("The memory is smaller than when the snapshot was taken (was another ROM loaded?).");
					}
				}

				List<McpDiffRange> ranges = McpMemoryDiff.Diff(before.Data, after.Data, max, 0, out int changed, out bool truncated);
				JsonArray list = new();
				foreach(McpDiffRange r in ranges) {
					int shown = Math.Min(r.Length, 32);
					list.Append(new JsonObject {
						["address"] = "0x" + (before.Start + (uint)r.Offset).ToString("X"),
						["length"] = r.Length,
						["old"] = Hex(before.Data, r.Offset, shown) + (shown < r.Length ? " ..." : ""),
						["new"] = Hex(after.Data, r.Offset, shown) + (shown < r.Length ? " ..." : "")
					});
				}
				return McpToolResult.Json(new JsonObject {
					["type"] = before.Type.ToString(), ["changed_bytes"] = changed, ["ranges"] = list, ["truncated"] = truncated
				});
			});

		McpTools.Add(server, "list_snapshots", "Lists the memory snapshots.",
			McpArgs.Schema(), _ => {
				JsonArray list = new();
				lock(typeof(McpSearchTools)) {
					foreach(KeyValuePair<string, Snapshot> s in _snapshots) {
						list.Append(new JsonObject { ["name"] = s.Key, ["type"] = s.Value.Type.ToString(), ["start"] = "0x" + s.Value.Start.ToString("X"), ["length"] = s.Value.Data.Length });
					}
				}
				return McpToolResult.Json(new JsonObject { ["snapshots"] = list });
			});

		McpTools.Add(server, "delete_snapshot", "Deletes a memory snapshot.",
			McpArgs.Schema(new McpParam("name", "string", "Snapshot name.", true)), args => {
				string name = ValidName(args);
				lock(typeof(McpSearchTools)) {
					if(!_snapshots.Remove(name)) {
						throw new McpToolException($"No snapshot named '{name}'.");
					}
				}
				return McpToolResult.Text($"Deleted snapshot '{name}'.");
			});
	}

	public static void RegisterAll(McpServer server)
	{
		RegisterByteAndSnapshotTools(server);

		McpTools.Add(server, "memory_search_start", "Starts a value search: takes a snapshot of a memory region; every address is a candidate. Then play the game (set_input, run_frames...) and call memory_search_filter to narrow the candidates down, e.g. after losing a life filter with op=decreased. Replaces any earlier search; cleared when a ROM is loaded.",
			McpArgs.Schema(
				new McpParam("type", "string", "Memory type to search, e.g. NesInternalRam, SnesWorkRam (see list_memory_types). CPU address spaces such as NesMemory are not accepted: use the underlying RAM.", true),
				new McpParam("size", "integer", "Value size in bytes: 1 (default), 2 or 4, little-endian."),
				new McpParam("signed", "boolean", "Compare the values as signed numbers (default false).")),
			args => {
				McpEmulation.EnsureRomLoaded();
				MemoryType type = McpTools.ParseMemoryTypeName(args.GetString("type"));
				int size = McpCompare.ParseSize(args.GetInt("size", 1));
				byte[] region = ReadRegion(type);
				if(region.Length < size) {
					throw new McpToolException($"{type} is smaller than the value size.");
				}
				McpMemorySearch search = new(region, size, args.GetBool("signed", false));
				lock(typeof(McpSearchTools)) {
					_search = search;
					_type = type;
				}
				return McpToolResult.Json(new JsonObject {
					["type"] = type.ToString(), ["region_size"] = region.Length, ["value_size"] = size, ["candidates"] = search.Count
				});
			});

		McpTools.Add(server, "memory_search_filter", "Narrows the candidates of the running search: compares each candidate's value now with its value at the previous snapshot (changed, unchanged, increased, decreased) or with a number (eq, ne, lt, gt, le, ge). The current values become the new snapshot. Returns the number of candidates left and the first few.",
			McpArgs.Schema(
				new McpParam("op", "string", "Comparison: " + McpCompare.OpNames + ".", true),
				new McpParam("value", "integer", "Number to compare with (eq, ne, lt, gt, le, ge)."),
				new McpParam("by", "integer", "With increased/decreased: the exact difference, e.g. decreased by 1."),
				new McpParam("limit", "integer", "How many candidates to list (default 20, max 1000).")),
			args => {
				McpOp op = McpCompare.Parse(args.GetString("op"));
				long? value = args.Has("value") ? args.GetInt("value") : null;
				long? by = args.Has("by") ? args.GetInt("by") : null;
				int limit = ParseLimit(args, 20);
				McpMemorySearch search = Current();
				byte[] region = ReadRegion(_type);
				search.Filter(region, op, value, by);
				return Describe(search, region, limit, false);
			});

		McpTools.Add(server, "memory_search_results", "Lists the candidates of the running search with their value at the last snapshot and their value right now.",
			McpArgs.Schema(new McpParam("limit", "integer", "How many candidates to list (default 50, max 1000).")),
			args => {
				McpMemorySearch search = Current();
				return Describe(search, ReadRegion(_type), ParseLimit(args, 50), true);
			});
	}

	private static McpMemorySearch Current()
	{
		McpEmulation.EnsureRomLoaded();
		lock(typeof(McpSearchTools)) {
			return _search ?? throw new McpToolException("No search is running. Call memory_search_start first.");
		}
	}

	private static int ParseLimit(JsonObject args, int defaultLimit, string name = "limit")
	{
		long limit = args.GetInt(name, defaultLimit);
		if(limit < 1 || limit > 1000) {
			throw new McpToolException($"'{name}' must be between 1 and 1000.");
		}
		return (int)limit;
	}

	private static byte[] ReadRegion(MemoryType type)
	{
		if(type.IsRelativeMemory()) {
			throw new McpToolException($"{type} is a CPU address space and can only be read through the debugger. Search the memory it maps to instead (e.g. NesInternalRam).");
		}
		uint size = McpNative.McpGetMemorySize(type);
		if(size == 0) {
			throw new McpToolException($"Memory type {type} is not available for the loaded game.");
		}
		if(size > MaxRegionBytes) {
			throw new McpToolException($"{type} is too large to search ({size} bytes, limit {MaxRegionBytes}).");
		}
		return McpNative.TryRead(type, 0, (int)size) ?? throw new McpToolException($"Could not read {type}.");
	}

	private static McpToolResult Describe(McpMemorySearch search, byte[] live, int limit, bool showSnapshot)
	{
		JsonArray list = new();
		foreach((int address, long snapshot, long now) in search.Results(live, limit)) {
			JsonObject item = new() { ["address"] = "0x" + address.ToString("X"), ["value"] = now };
			if(showSnapshot) {
				item["snapshot"] = snapshot;
			}
			list.Append(item);
		}
		return McpToolResult.Json(new JsonObject {
			["type"] = _type.ToString(), ["candidates"] = search.Count, ["returned"] = list.Count, ["results"] = list
		});
	}
}
