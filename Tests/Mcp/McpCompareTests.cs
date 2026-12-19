using System.Text.Json.Nodes;
using Mesen.Mcp;
using Xunit;

namespace Mesen.Mcp.Tests;

public class McpCompareTests
{
	[Theory]
	[InlineData("eq", McpOp.Eq)]
	[InlineData("==", McpOp.Eq)]
	[InlineData("NE", McpOp.Ne)]
	[InlineData("<", McpOp.Lt)]
	[InlineData(">=", McpOp.Ge)]
	[InlineData(" increased ", McpOp.Increased)]
	public void Parse_AcceptsNamesAndSymbols(string text, McpOp expected)
	{
		Assert.Equal(expected, McpCompare.Parse(text));
	}

	[Fact]
	public void Parse_UnknownOperatorThrowsToolException()
	{
		McpToolException ex = Assert.Throws<McpToolException>(() => McpCompare.Parse("sideways"));
		Assert.Contains("eq, ne", ex.Message);
	}

	[Theory]
	[InlineData(McpOp.Eq, 5, 0, 5, true)]
	[InlineData(McpOp.Eq, 5, 0, 6, false)]
	[InlineData(McpOp.Ne, 5, 0, 6, true)]
	[InlineData(McpOp.Lt, 4, 0, 5, true)]
	[InlineData(McpOp.Lt, 5, 0, 5, false)]
	[InlineData(McpOp.Gt, 6, 0, 5, true)]
	[InlineData(McpOp.Le, 5, 0, 5, true)]
	[InlineData(McpOp.Ge, 4, 0, 5, false)]
	public void Matches_ComparesWithValue(McpOp op, long current, long previous, long value, bool expected)
	{
		Assert.Equal(expected, McpCompare.Matches(op, current, previous, value));
	}

	[Theory]
	[InlineData(McpOp.Changed, 3, 2, true)]
	[InlineData(McpOp.Changed, 2, 2, false)]
	[InlineData(McpOp.Unchanged, 2, 2, true)]
	[InlineData(McpOp.Increased, 3, 2, true)]
	[InlineData(McpOp.Increased, 2, 2, false)]
	[InlineData(McpOp.Decreased, 1, 2, true)]
	[InlineData(McpOp.Decreased, 3, 2, false)]
	public void Matches_ComparesWithPreviousValue(McpOp op, long current, long previous, bool expected)
	{
		Assert.Equal(expected, McpCompare.Matches(op, current, previous, null));
	}

	[Fact]
	public void Matches_ValueOperatorWithoutValueThrows()
	{
		Assert.Throws<McpToolException>(() => McpCompare.Matches(McpOp.Eq, 1, 0, null));
	}

	[Theory]
	[InlineData(new byte[] { 0xFF }, 1, false, 255)]
	[InlineData(new byte[] { 0xFF }, 1, true, -1)]
	[InlineData(new byte[] { 0x34, 0x12 }, 2, false, 0x1234)]
	[InlineData(new byte[] { 0x00, 0x80 }, 2, true, -32768)]
	[InlineData(new byte[] { 0x78, 0x56, 0x34, 0x12 }, 4, false, 0x12345678)]
	[InlineData(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, 4, true, -1)]
	[InlineData(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, 4, false, 4294967295)]
	public void ReadValue_IsLittleEndianAndSignExtends(byte[] bytes, int size, bool signed, long expected)
	{
		Assert.Equal(expected, McpCompare.ReadValue(bytes, size, signed));
	}

	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(4)]
	public void ParseSize_AcceptsOneTwoFour(int size)
	{
		Assert.Equal(size, McpCompare.ParseSize(size));
	}

	[Theory]
	[InlineData(0)]
	[InlineData(3)]
	[InlineData(8)]
	public void ParseSize_RejectsOthers(int size)
	{
		Assert.Throws<McpToolException>(() => McpCompare.ParseSize(size));
	}

	[Fact]
	public void Schema_ArrayParameterWithItemsDescribesThem()
	{
		JsonObject item = McpArgs.Schema(new McpParam("x", "integer", "X."));
		JsonObject schema = McpArgs.Schema(
			new McpParam("plain", "array", "Strings."),
			new McpParam("objects", "array", "Objects.", false, item));
		Assert.Equal("string", (string?)schema["properties"]!["plain"]!["items"]!["type"]);
		Assert.Equal("object", (string?)schema["properties"]!["objects"]!["items"]!["type"]);
		Assert.Equal("integer", (string?)schema["properties"]!["objects"]!["items"]!["properties"]!["x"]!["type"]);
	}

	[Fact]
	public void GetObjectList_ReturnsObjectsMissingIsEmptyAndRejectsOthers()
	{
		JsonObject args = (JsonObject)JsonNode.Parse("""{"a":[{"n":1},{"n":2}],"b":5,"c":[1]}""")!;
		Assert.Equal(2, args.GetObjectList("a").Count);
		Assert.Empty(args.GetObjectList("missing"));
		Assert.Throws<McpToolException>(() => args.GetObjectList("b"));
		Assert.Throws<McpToolException>(() => args.GetObjectList("c"));
	}
}
