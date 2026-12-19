using System;
using System.Collections.Generic;

namespace Mesen.Mcp;

/// <summary>One run of changed bytes: Offset is relative to the start of the compared region.</summary>
public readonly record struct McpDiffRange(int Offset, int Length);

/// <summary>Compares two copies of a memory region (memory_snapshot / memory_diff).</summary>
public static class McpMemoryDiff
{
	/// <summary>
	/// Returns runs of changed bytes. Runs separated by at most 'mergeGap' unchanged bytes are joined into one.
	/// At most 'maxRanges' are returned (truncated = more exist); changedBytes counts every changed byte of the whole region.
	/// </summary>
	public static List<McpDiffRange> Diff(byte[] before, byte[] after, int maxRanges, int mergeGap, out int changedBytes, out bool truncated)
	{
		if(before.Length != after.Length) {
			throw new McpToolException($"The regions have different sizes ({before.Length} and {after.Length} bytes).");
		}

		List<McpDiffRange> ranges = new();
		changedBytes = 0;
		truncated = false;
		int start = -1, last = -1; //current run: first and last changed offset
		for(int i = 0; i < before.Length; i++) {
			if(before[i] == after[i]) {
				continue;
			}
			changedBytes++;
			if(start >= 0 && i - last - 1 <= mergeGap) {
				last = i;
				continue;
			}
			if(start >= 0) {
				Add(ranges, start, last, maxRanges, ref truncated);
			}
			start = last = i;
		}
		if(start >= 0) {
			Add(ranges, start, last, maxRanges, ref truncated);
		}
		return ranges;
	}

	private static void Add(List<McpDiffRange> ranges, int start, int last, int max, ref bool truncated)
	{
		if(ranges.Count >= max) {
			truncated = true;
		} else {
			ranges.Add(new McpDiffRange(start, last - start + 1));
		}
	}
}
