using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mesen.Mcp;
using Xunit;

namespace Mesen.Mcp.Tests;

public class McpBytePatternTests
{
	private static byte[] B(params byte[] b) => b;

	[Fact]
	public void Parse_AcceptsSeveralHexForms()
	{
		McpBytePattern p = McpBytePattern.Parse("A9 0x10, $8D 0020");
		Assert.Equal(5, p.Length);
		Assert.Equal(new[] { 0 }, p.FindAll(B(0xA9, 0x10, 0x8D, 0x00, 0x20), 10));
	}

	[Fact]
	public void FindAll_Wildcards()
	{
		McpBytePattern p = McpBytePattern.Parse("A9 ?? 8D");
		byte[] data = B(0, 0xA9, 1, 0x8D, 0xA9, 0xFF, 0x8D, 0xA9, 2, 3);
		Assert.Equal(new[] { 1, 4 }, p.FindAll(data, 10));
		Assert.Equal(new[] { 1, 4 }, McpBytePattern.Parse("A9 * 8D").FindAll(data, 10));
	}

	[Fact]
	public void FindAll_OverlappingAndMax()
	{
		McpBytePattern p = McpBytePattern.FromBytes(B(1, 1));
		byte[] data = B(1, 1, 1, 1);
		Assert.Equal(new[] { 0, 1, 2 }, p.FindAll(data, 10));
		Assert.Equal(new[] { 0, 1 }, p.FindAll(data, 2));
	}

	[Fact]
	public void FindAll_PatternAtEdgesAndTooLong()
	{
		McpBytePattern p = McpBytePattern.Parse("05 06");
		Assert.Equal(new[] { 2 }, p.FindAll(B(0, 0, 5, 6), 10));
		Assert.Empty(p.FindAll(B(5), 10));
	}

	[Theory]
	[InlineData("")]
	[InlineData("ZZ")]
	[InlineData("A")]
	[InlineData("?? ??")]
	public void Parse_RejectsBadPatterns(string text)
	{
		Assert.Throws<McpToolException>(() => McpBytePattern.Parse(text));
	}

	[Fact]
	public void Parse_RejectsTooLongPattern()
	{
		Assert.Throws<McpToolException>(() => McpBytePattern.Parse(string.Join(" ", Enumerable.Repeat("AA", McpBytePattern.MaxLength + 1))));
	}
}

public class McpMemoryDiffTests
{
	[Fact]
	public void Diff_MergesAdjacentChanges()
	{
		byte[] a = new byte[10], b = new byte[10];
		b[2] = 1; b[3] = 1; b[7] = 1;
		List<McpDiffRange> r = McpMemoryDiff.Diff(a, b, 10, 0, out int changed, out bool truncated);
		Assert.Equal(new[] { new McpDiffRange(2, 2), new McpDiffRange(7, 1) }, r);
		Assert.Equal(3, changed);
		Assert.False(truncated);
	}

	[Fact]
	public void Diff_MergeGapJoinsNearbyRuns()
	{
		byte[] a = new byte[10], b = new byte[10];
		b[1] = 1; b[4] = 1;
		Assert.Equal(new[] { new McpDiffRange(1, 4) }, McpMemoryDiff.Diff(a, b, 10, 2, out _, out _));
		Assert.Equal(2, McpMemoryDiff.Diff(a, b, 10, 1, out _, out _).Count);
	}

	[Fact]
	public void Diff_TruncatesButCountsEverything()
	{
		byte[] a = new byte[20], b = new byte[20];
		for(int i = 0; i < 20; i += 2) { b[i] = 1; }
		List<McpDiffRange> r = McpMemoryDiff.Diff(a, b, 3, 0, out int changed, out bool truncated);
		Assert.Equal(3, r.Count);
		Assert.Equal(10, changed);
		Assert.True(truncated);
	}

	[Fact]
	public void Diff_IdenticalAndRunAtEnd()
	{
		byte[] a = new byte[4], b = new byte[4];
		Assert.Empty(McpMemoryDiff.Diff(a, b, 5, 0, out int none, out _));
		Assert.Equal(0, none);
		b[3] = 9;
		Assert.Equal(new[] { new McpDiffRange(3, 1) }, McpMemoryDiff.Diff(a, b, 5, 0, out _, out _));
	}

	[Fact]
	public void Diff_DifferentSizesThrow()
	{
		Assert.Throws<McpToolException>(() => McpMemoryDiff.Diff(new byte[2], new byte[3], 5, 0, out _, out _));
	}
}

public class McpGridTests
{
	private static uint[] Tile(uint color, int w, int h) => Enumerable.Repeat(color, w * h).ToArray();

	[Fact]
	public void Grid_LaysTilesOutRowByRow()
	{
		List<uint[]> tiles = new() { Tile(1, 2, 2), Tile(2, 2, 2), Tile(3, 2, 2) };
		uint[] g = McpPng.Grid(tiles, 2, 2, 2, 1, out int w, out int h);
		Assert.Equal(5, w); // 2 + 1 + 2
		Assert.Equal(5, h); // 2 rows
		Assert.Equal(1u, g[0]);
		Assert.Equal(2u, g[3]);
		Assert.Equal(0xFF000000u, g[2]); // gap
		Assert.Equal(3u, g[3 * w]);
		Assert.Equal(0xFF000000u, g[3 * w + 3]); // empty slot
	}

	[Fact]
	public void Grid_ColumnsAreCappedByTileCount_AndInvalidThrows()
	{
		uint[] g = McpPng.Grid(new List<uint[]> { Tile(7, 1, 1) }, 1, 1, 5, 2, out int w, out int h);
		Assert.Equal((1, 1), (w, h));
		Assert.Equal(7u, g[0]);
		Assert.Throws<ArgumentException>(() => McpPng.Grid(new List<uint[]>(), 1, 1, 1, 0, out _, out _));
	}
}

public class McpClientConfigsTests
{
	[Fact]
	public void EveryClient_ContainsPortAndToken()
	{
		foreach(string client in McpClientConfigs.Clients) {
			string without = McpClientConfigs.Build(client, 18795, null);
			string with = McpClientConfigs.Build(client, 18795, "sekret");
			if(client != McpClientConfigs.ClaudeDesktop) {
				Assert.Contains("127.0.0.1:18795/mcp", without);
				Assert.DoesNotContain("sekret", without);
				Assert.Contains("sekret", with);
			} else {
				Assert.Contains("--mcp", without);
			}
		}
	}

	[Theory]
	[InlineData(McpClientConfigs.ClaudeDesktop)]
	[InlineData(McpClientConfigs.Cursor)]
	[InlineData(McpClientConfigs.VsCode)]
	[InlineData(McpClientConfigs.Gemini)]
	public void JsonSnippets_Parse(string client)
	{
		string text = McpClientConfigs.Build(client, 1234, "t\"k", "C:\\Program Files\\Mesen\\Mesen.exe");
		string json = string.Join("\n", text.Split('\n').Where(l => !l.TrimStart().StartsWith("//")));
		JsonNode? node = JsonNode.Parse(json);
		Assert.NotNull(node);
		Assert.NotNull(node!["mcpServers"] ?? node["servers"]);
	}

	[Fact]
	public void ClaudeCode_IsACommandLine()
	{
		Assert.Equal("claude mcp add --transport http mesen http://127.0.0.1:9/mcp", McpClientConfigs.Build(McpClientConfigs.ClaudeCode, 9, ""));
		Assert.EndsWith("--header \"Authorization: Bearer abc\"", McpClientConfigs.Build(McpClientConfigs.ClaudeCode, 9, "abc"));
	}

	[Fact]
	public void UnknownClient_Throws()
	{
		Assert.Throws<ArgumentException>(() => McpClientConfigs.Build("nope", 1, null));
	}
}
