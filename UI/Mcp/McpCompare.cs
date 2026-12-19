using System;

namespace Mesen.Mcp;

public enum McpOp
{
	Eq, Ne, Lt, Gt, Le, Ge,
	Changed, Unchanged, Increased, Decreased
}

/// <summary>
/// The comparisons shared by run_until conditions and memory_search_filter. Pure logic (no core dependencies),
/// so it is covered by the unit tests.
/// </summary>
public static class McpCompare
{
	public const string OpNames = "eq, ne, lt, gt, le, ge, changed, unchanged, increased, decreased";

	public static McpOp Parse(string text)
	{
		return text.Trim().ToLowerInvariant() switch {
			"eq" or "==" or "=" or "equal" => McpOp.Eq,
			"ne" or "!=" or "not_equal" => McpOp.Ne,
			"lt" or "<" => McpOp.Lt,
			"gt" or ">" => McpOp.Gt,
			"le" or "<=" => McpOp.Le,
			"ge" or ">=" => McpOp.Ge,
			"changed" => McpOp.Changed,
			"unchanged" => McpOp.Unchanged,
			"increased" => McpOp.Increased,
			"decreased" => McpOp.Decreased,
			_ => throw new McpToolException($"Unknown operator '{text}'. Use one of: {OpNames}.")
		};
	}

	/// <summary>True for the operators that compare with a given 'value' (the others compare with the previous value).</summary>
	public static bool NeedsValue(McpOp op) => op <= McpOp.Ge;

	/// <summary>
	/// Compares the current value with 'value' (eq..ge) or with the previous value (changed..decreased).
	/// 'by' (increased/decreased only) additionally requires that exact difference.
	/// </summary>
	public static bool Matches(McpOp op, long current, long previous, long? value, long? by = null)
	{
		if(NeedsValue(op) && value == null) {
			throw new McpToolException($"Operator '{op.ToString().ToLowerInvariant()}' needs a 'value'.");
		}
		return op switch {
			McpOp.Eq => current == value,
			McpOp.Ne => current != value,
			McpOp.Lt => current < value,
			McpOp.Gt => current > value,
			McpOp.Le => current <= value,
			McpOp.Ge => current >= value,
			McpOp.Changed => current != previous,
			McpOp.Unchanged => current == previous,
			McpOp.Increased => current > previous && (by == null || current - previous == by),
			McpOp.Decreased => current < previous && (by == null || previous - current == by),
			_ => false
		};
	}

	/// <summary>Little-endian value of 1, 2 or 4 bytes, optionally sign-extended.</summary>
	public static long ReadValue(ReadOnlySpan<byte> bytes, int size, bool signed)
	{
		long value = 0;
		for(int i = size - 1; i >= 0; i--) {
			value = (value << 8) | bytes[i];
		}
		if(signed) {
			int shift = 64 - size * 8;
			value = (value << shift) >> shift;
		}
		return value;
	}

	public static int ParseSize(long size)
	{
		if(size != 1 && size != 2 && size != 4) {
			throw new McpToolException("'size' must be 1, 2 or 4 bytes.");
		}
		return (int)size;
	}
}
