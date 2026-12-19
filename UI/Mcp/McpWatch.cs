using Mesen.Debugger.Labels;
using Mesen.Interop;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Mesen.Mcp;

/// <summary>
/// A named value in console memory (1, 2 or 4 bytes, little-endian). Read straight from the core's memory buffers,
/// so using it never starts the debugger.
/// </summary>
internal sealed class McpMemRef
{
	public string Name = "";
	public MemoryType Type;
	public uint Address;
	public int Size = 1;
	public bool Signed;

	public static JsonObject Schema(bool withName) => McpArgs.Schema(
		new McpParam("name", "string", withName ? "Name of the value in the reply." : "Optional name."),
		new McpParam("type", "string", "Memory type, e.g. NesInternalRam, SnesWorkRam (see list_memory_types). CPU address spaces such as NesMemory work for RAM and mapped ROM, not for registers. Not needed when 'label' is given."),
		new McpParam("address", "integer", "Address inside that memory type."),
		new McpParam("label", "string", "Use the address of a label instead of type + address (resolved now, not on every read)."),
		new McpParam("size", "integer", "Value size in bytes: 1 (default), 2 or 4, little-endian."),
		new McpParam("signed", "boolean", "Treat the value as signed (default false)."));

	public static McpMemRef Parse(JsonObject args, string? defaultName = null)
	{
		McpEmulation.EnsureRomLoaded();
		McpMemRef r = new();
		if(args.Has("label")) {
			string labelName = args.GetString("label");
			CodeLabel? label = LabelManager.GetLabel(labelName);
			if(label == null) {
				throw new McpToolException($"No label named '{labelName}'.");
			}
			r.Type = label.MemoryType;
			r.Address = label.Address;
			r.Name = args.GetString("name", labelName);
		} else {
			r.Type = McpTools.ParseMemoryTypeName(args.GetString("type"));
			r.Address = args.GetUInt("address");
			r.Name = args.GetString("name", defaultName ?? $"{r.Type}_{r.Address:X}");
		}
		r.Size = McpCompare.ParseSize(args.GetInt("size", 1));
		r.Signed = args.GetBool("signed", false);

		uint total = McpNative.McpGetMemorySize(r.Type);
		if(total == 0) {
			throw new McpToolException($"Memory type {r.Type} is not available for the loaded game.");
		}
		if((ulong)r.Address + (ulong)r.Size > total) {
			throw new McpToolException($"Address 0x{r.Address:X} (size {r.Size}) is outside of {r.Type} (size 0x{total:X}).");
		}
		if(McpNative.TryRead(r.Type, r.Address, r.Size) == null) {
			throw new McpToolException(r.Type.IsRelativeMemory()
				? $"Address 0x{r.Address:X} of {r.Type} is not plain memory right now (register, open bus, or another CPU's space). Use the underlying memory type instead (e.g. NesInternalRam)."
				: $"Could not read {r.Type} at 0x{r.Address:X}.");
		}
		return r;
	}

	public long Read()
	{
		byte[]? data = McpNative.TryRead(Type, Address, Size);
		if(data == null || data.Length < Size) {
			throw new McpToolException($"Could not read {Size} byte(s) of {Type} at 0x{Address:X}.");
		}
		return McpCompare.ReadValue(data, Size, Signed);
	}

	public JsonObject Describe() => new() {
		["name"] = Name, ["type"] = Type.ToString(), ["address"] = "0x" + Address.ToString("X"),
		["size"] = Size, ["signed"] = Signed
	};
}

/// <summary>A condition on a McpMemRef, checked after every frame by run_until.</summary>
internal sealed class McpCondition
{
	public McpMemRef Ref = null!;
	public McpOp Op;
	public long? Value;
	public long Initial;
	public long Current;

	public static JsonObject Schema() => McpArgs.Schema(
		new McpParam("name", "string", "Optional name."),
		new McpParam("type", "string", "Memory type, e.g. NesInternalRam (not needed when 'label' is given)."),
		new McpParam("address", "integer", "Address inside that memory type."),
		new McpParam("label", "string", "Use the address of a label instead of type + address."),
		new McpParam("size", "integer", "Value size in bytes: 1 (default), 2 or 4."),
		new McpParam("signed", "boolean", "Treat the value as signed (default false)."),
		new McpParam("op", "string", "Comparison: " + McpCompare.OpNames + ". changed/unchanged/increased/decreased compare with the value when run_until started.", true),
		new McpParam("value", "integer", "Value to compare with (eq, ne, lt, gt, le, ge)."));

	public static McpCondition Parse(JsonObject args)
	{
		McpCondition c = new() { Ref = McpMemRef.Parse(args), Op = McpCompare.Parse(args.GetString("op")) };
		if(McpCompare.NeedsValue(c.Op)) {
			c.Value = args.GetInt("value");
		}
		c.Initial = c.Current = c.Ref.Read();
		return c;
	}

	public bool Evaluate()
	{
		Current = Ref.Read();
		return McpCompare.Matches(Op, Current, Initial, Value);
	}

	public JsonObject Describe() => new() {
		["name"] = Ref.Name, ["op"] = Op.ToString().ToLowerInvariant(), ["value"] = Value,
		["initial"] = Initial, ["current"] = Current, ["met"] = McpCompare.Matches(Op, Current, Initial, Value)
	};
}

/// <summary>The watch list: named values that are added to every status reply (run_frames, set_input, run_until...).</summary>
public static class McpWatch
{
	private const int MaxEntries = 64;
	private static readonly List<McpMemRef> _entries = new();

	public static void Reset()
	{
		lock(_entries) { _entries.Clear(); }
	}

	/// <summary>Current values keyed by name, or null when nothing is watched.</summary>
	internal static JsonObject? Snapshot()
	{
		McpMemRef[] entries;
		lock(_entries) {
			if(_entries.Count == 0) {
				return null;
			}
			entries = _entries.ToArray();
		}
		JsonObject values = new();
		foreach(McpMemRef r in entries) {
			try {
				values[r.Name] = r.Read();
			} catch(Exception) {
				values[r.Name] = null; //e.g. the game was replaced by one with less memory
			}
		}
		return values;
	}

	public static void RegisterAll(McpServer server)
	{
		McpTools.Add(server, "set_watch", "Sets the list of values to watch. Their current values are then added (as 'watch') to the reply of get_status, run_frames, set_input, run_until, pause... so the game state is visible without extra calls. Replaces the list unless append is true. Values are read from console memory without starting the debugger. Cleared when a ROM is loaded.",
			McpArgs.Schema(
				new McpParam("entries", "array", "Values to watch: [{name, type, address | label, size?, signed?}].", true, McpMemRef.Schema(true)),
				new McpParam("append", "boolean", "Add to the existing list instead of replacing it (default false).")),
			args => {
				McpEmulation.EnsureRomLoaded();
				List<JsonObject> items = args.GetObjectList("entries");
				if(items.Count == 0) {
					throw new McpToolException("'entries' must contain at least one value (use clear_watch to empty the list).");
				}
				List<McpMemRef> parsed = items.Select(i => McpMemRef.Parse(i)).ToList();
				foreach(McpMemRef r in parsed) {
					if(parsed.Count(o => o.Name == r.Name) > 1) {
						throw new McpToolException($"Duplicate watch name '{r.Name}'.");
					}
				}
				lock(_entries) {
					List<McpMemRef> list = args.GetBool("append", false) ? _entries.ToList() : new List<McpMemRef>();
					foreach(McpMemRef r in parsed) {
						list.RemoveAll(o => o.Name == r.Name);
						list.Add(r);
					}
					if(list.Count > MaxEntries) {
						throw new McpToolException($"At most {MaxEntries} values can be watched.");
					}
					_entries.Clear();
					_entries.AddRange(list);
				}
				return WatchResult();
			});

		McpTools.Add(server, "get_watch", "Returns the watch list and the current values.",
			McpArgs.Schema(), _ => {
				McpEmulation.EnsureRomLoaded();
				return WatchResult();
			});

		McpTools.Add(server, "clear_watch", "Empties the watch list.",
			McpArgs.Schema(), _ => {
				Reset();
				return WatchResult();
			});
	}

	private static McpToolResult WatchResult()
	{
		JsonArray list = new();
		lock(_entries) {
			foreach(McpMemRef r in _entries) {
				list.Append(r.Describe());
			}
		}
		return McpToolResult.Json(new JsonObject { ["entries"] = list, ["watch"] = Snapshot() ?? new JsonObject() });
	}
}
