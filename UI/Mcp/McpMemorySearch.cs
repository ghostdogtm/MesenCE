using System;
using System.Collections.Generic;

namespace Mesen.Mcp;

/// <summary>
/// "Cheat finder" style value search over a snapshot of a memory region: start with every address as a candidate,
/// then repeatedly filter by how the value changed (or by comparing with a number). Pure logic (no core dependencies).
/// </summary>
public sealed class McpMemorySearch
{
	private byte[] _snapshot;
	private int[]? _candidates; //null = every address, until the first filter
	private readonly int _size;
	private readonly bool _signed;

	public McpMemorySearch(byte[] snapshot, int size, bool signed)
	{
		_snapshot = snapshot;
		_size = McpCompare.ParseSize(size);
		_signed = signed;
	}

	public int ValueSize => _size;
	public bool Signed => _signed;
	public int RegionLength => _snapshot.Length;

	/// <summary>Number of addresses that are still candidates.</summary>
	public int Count => _candidates?.Length ?? Math.Max(0, _snapshot.Length - _size + 1);

	public long ValueAt(byte[] region, int address) => McpCompare.ReadValue(region.AsSpan(address, _size), _size, _signed);

	/// <summary>
	/// Keeps the candidates whose value in 'current' satisfies the comparison (with the value in the previous snapshot,
	/// or with 'value'), then makes 'current' the new snapshot. Returns the number of candidates left.
	/// </summary>
	public int Filter(byte[] current, McpOp op, long? value, long? by = null)
	{
		if(current.Length != _snapshot.Length) {
			throw new McpToolException("The memory region changed size since the search started. Start a new search.");
		}
		ValidateArgs(op, value, by); //even when there are no candidates left

		List<int> kept = new();
		if(_candidates == null) {
			for(int a = 0; a + _size <= current.Length; a++) {
				if(Keep(current, a, op, value, by)) {
					kept.Add(a);
				}
			}
		} else {
			foreach(int a in _candidates) {
				if(Keep(current, a, op, value, by)) {
					kept.Add(a);
				}
			}
		}
		_candidates = kept.ToArray();
		_snapshot = current;
		return _candidates.Length;
	}

	private bool Keep(byte[] current, int address, McpOp op, long? value, long? by)
	{
		return McpCompare.Matches(op, ValueAt(current, address), ValueAt(_snapshot, address), value, by);
	}

	private static void ValidateArgs(McpOp op, long? value, long? by)
	{
		if(McpCompare.NeedsValue(op) && value == null) {
			throw new McpToolException($"Operator '{op.ToString().ToLowerInvariant()}' needs a 'value'.");
		}
		if(by != null && op != McpOp.Increased && op != McpOp.Decreased) {
			throw new McpToolException("'by' can only be used with increased or decreased.");
		}
	}

	/// <summary>The first 'limit' candidates with their value in the last snapshot and in 'live' (current memory).</summary>
	public List<(int Address, long Snapshot, long Live)> Results(byte[] live, int limit)
	{
		List<(int, long, long)> list = new();
		if(live.Length != _snapshot.Length) {
			throw new McpToolException("The memory region changed size since the search started. Start a new search.");
		}
		if(_candidates == null) {
			for(int a = 0; a + _size <= _snapshot.Length && list.Count < limit; a++) {
				list.Add((a, ValueAt(_snapshot, a), ValueAt(live, a)));
			}
		} else {
			foreach(int a in _candidates) {
				if(list.Count >= limit) {
					break;
				}
				list.Add((a, ValueAt(_snapshot, a), ValueAt(live, a)));
			}
		}
		return list;
	}
}
