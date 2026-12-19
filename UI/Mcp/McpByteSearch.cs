using System;
using System.Collections.Generic;
using System.Globalization;

namespace Mesen.Mcp;

/// <summary>A byte pattern with wildcards, e.g. "A9 ?? 8D 00 20" (LDA #imm / STA $2000 on 6502).</summary>
public sealed class McpBytePattern
{
	public const int MaxLength = 256;

	private readonly byte[] _bytes;
	private readonly bool[] _wild;

	private McpBytePattern(byte[] bytes, bool[] wild)
	{
		_bytes = bytes;
		_wild = wild;
	}

	public int Length => _bytes.Length;

	/// <summary>
	/// Parses space/comma separated tokens: two hex digits (optionally with 0x or $ prefix), a run of an even number of hex digits
	/// ("A98D0020"), or a wildcard "?", "??" or "*" that matches any one byte. At least one byte must be fixed.
	/// </summary>
	public static McpBytePattern Parse(string text)
	{
		List<byte> bytes = new();
		List<bool> wild = new();
		foreach(string raw in text.Split(new[] { ' ', ',', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
			if(raw is "?" or "??" or "*") {
				bytes.Add(0);
				wild.Add(true);
				continue;
			}

			string t = raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? raw.Substring(2) : raw.TrimStart('$');
			if(t.Length == 0 || t.Length % 2 != 0) {
				throw new McpToolException($"Invalid pattern token '{raw}': use hex bytes (two digits each) and ?? for any byte.");
			}
			for(int i = 0; i < t.Length; i += 2) {
				if(!byte.TryParse(t.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b)) {
					throw new McpToolException($"Invalid pattern token '{raw}': use hex bytes (two digits each) and ?? for any byte.");
				}
				bytes.Add(b);
				wild.Add(false);
			}
		}
		return Create(bytes.ToArray(), wild.ToArray());
	}

	/// <summary>An exact pattern (no wildcards), e.g. the bytes of a text.</summary>
	public static McpBytePattern FromBytes(byte[] bytes) => Create((byte[])bytes.Clone(), new bool[bytes.Length]);

	private static McpBytePattern Create(byte[] bytes, bool[] wild)
	{
		if(bytes.Length == 0) {
			throw new McpToolException("The pattern is empty.");
		}
		if(bytes.Length > MaxLength) {
			throw new McpToolException($"The pattern is longer than {MaxLength} bytes.");
		}
		if(Array.TrueForAll(wild, w => w)) {
			throw new McpToolException("The pattern needs at least one fixed byte.");
		}
		return new McpBytePattern(bytes, wild);
	}

	/// <summary>Offsets in 'data' where the pattern matches (overlapping matches included), at most 'max' of them.</summary>
	public List<int> FindAll(ReadOnlySpan<byte> data, int max)
	{
		List<int> found = new();
		int first = Array.FindIndex(_wild, w => !w); //scan for the first fixed byte, then check the rest
		byte firstByte = _bytes[first];
		for(int pos = 0; pos + _bytes.Length <= data.Length && found.Count < max; pos++) {
			if(data[pos + first] != firstByte) {
				continue;
			}
			bool match = true;
			for(int i = 0; i < _bytes.Length; i++) {
				if(!_wild[i] && data[pos + i] != _bytes[i]) {
					match = false;
					break;
				}
			}
			if(match) {
				found.Add(pos);
			}
		}
		return found;
	}
}
