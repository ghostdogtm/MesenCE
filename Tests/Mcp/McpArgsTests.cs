using System.Text.Json.Nodes;
using Mesen.Mcp;
using Xunit;

namespace Mesen.Mcp.Tests;

public class McpArgsTests
{
	private static JsonObject Args(string json) => (JsonObject)JsonNode.Parse(json)!;

	[Fact]
	public void GetChoice_ReturnsTheIndexOrNullAndRejectsOtherValues()
	{
		Assert.Null(Args("{}").GetChoice("fc_link", "off", "loopback", "two_consoles"));
		Assert.Equal(0, Args("""{"fc_link":"off"}""").GetChoice("fc_link", "off", "loopback", "two_consoles"));
		Assert.Equal(2, Args("""{"fc_link":"Two_Consoles"}""").GetChoice("fc_link", "off", "loopback", "two_consoles"));
		McpToolException error = Assert.Throws<McpToolException>(() => Args("""{"fc_link":"usb"}""").GetChoice("fc_link", "off", "loopback"));
		Assert.Contains("off, loopback", error.Message);
		Assert.Throws<McpToolException>(() => Args("""{"fc_link":1}""").GetChoice("fc_link", "off", "loopback"));
	}

	[Fact]
	public void GetOptionalInt_ReturnsNullWhenMissingAndChecksTheRange()
	{
		Assert.Null(Args("{}").GetOptionalInt("n", 0, 10));
		Assert.Equal(10, Args("""{"n":10}""").GetOptionalInt("n", 0, 10));
		Assert.Equal(16, Args("""{"n":"$10"}""").GetOptionalInt("n", 0, 100));
		Assert.Throws<McpToolException>(() => Args("""{"n":-1}""").GetOptionalInt("n", 0, 10));
		Assert.Throws<McpToolException>(() => Args("""{"n":11}""").GetOptionalInt("n", 0, 10));
		Assert.Throws<McpToolException>(() => Args("""{"n":"abc"}""").GetOptionalInt("n", 0, 10));
	}

	[Theory]
	[InlineData("255", 255)]
	[InlineData("0xFF", 255)]
	[InlineData("0XfF", 255)]
	[InlineData("$FF", 255)]
	[InlineData(" $10 ", 16)]
	[InlineData("-5", -5)]
	public void ParseNumber_AcceptsDecimalAndHex(string text, long expected)
	{
		Assert.Equal(expected, McpArgs.ParseNumber(text));
	}

	[Fact]
	public void GetInt_AcceptsNumbersAndStrings()
	{
		Assert.Equal(42, Args("""{"a":42}""").GetInt("a"));
		Assert.Equal(0x8000, Args("""{"a":"$8000"}""").GetInt("a"));
		Assert.Equal(0x8000, Args("""{"a":"0x8000"}""").GetInt("a"));
	}

	[Fact]
	public void GetInt_MissingUsesDefaultOrThrows()
	{
		Assert.Equal(7, Args("{}").GetInt("a", 7));
		Assert.Throws<McpToolException>(() => Args("{}").GetInt("a"));
	}

	[Fact]
	public void GetInt_InvalidValueThrowsToolException()
	{
		Assert.Throws<McpToolException>(() => Args("""{"a":"zzz"}""").GetInt("a"));
		Assert.Throws<McpToolException>(() => Args("""{"a":true}""").GetInt("a"));
	}

	[Fact]
	public void GetUInt_RejectsNegativeAndTooLarge()
	{
		Assert.Throws<McpToolException>(() => Args("""{"a":-1}""").GetUInt("a"));
		Assert.Throws<McpToolException>(() => Args("""{"a":4294967296}""").GetUInt("a"));
		Assert.Equal(4294967295u, Args("""{"a":4294967295}""").GetUInt("a"));
	}

	[Fact]
	public void GetString_DefaultsAndRequired()
	{
		Assert.Equal("x", Args("{}").GetString("s", "x"));
		Assert.Throws<McpToolException>(() => Args("{}").GetString("s"));
		Assert.Equal("v", Args("""{"s":"v"}""").GetString("s"));
	}

	[Fact]
	public void GetBool_ParsesAndValidates()
	{
		Assert.True(Args("""{"b":true}""").GetBool("b", false));
		Assert.True(Args("{}").GetBool("b", true));
		Assert.Throws<McpToolException>(() => Args("""{"b":"yes"}""").GetBool("b", false));
	}

	[Fact]
	public void GetStringList_AcceptsArrayAndCommaSeparatedString()
	{
		Assert.Equal(new[] { "a", "b" }, Args("""{"l":["a","b"]}""").GetStringList("l"));
		Assert.Equal(new[] { "a", "b", "c" }, Args("""{"l":"a, b,c"}""").GetStringList("l"));
		Assert.Empty(Args("{}").GetStringList("l"));
	}

	[Fact]
	public void Has_ReportsPresence()
	{
		Assert.True(Args("""{"a":1}""").Has("a"));
		Assert.False(Args("{}").Has("a"));
	}

	[Fact]
	public void Schema_ListsPropertiesAndRequired()
	{
		JsonObject schema = McpArgs.Schema(
			new McpParam("address", "integer", "Address", true),
			new McpParam("buttons", "array", "Buttons"));
		Assert.Equal("object", (string?)schema["type"]);
		Assert.Equal("integer", (string?)schema["properties"]!["address"]!["type"]);
		Assert.Equal("string", (string?)schema["properties"]!["buttons"]!["items"]!["type"]);
		Assert.Single((JsonArray)schema["required"]!);
	}

	[Fact]
	public void Schema_WithoutRequiredOmitsRequiredKey()
	{
		Assert.Null(McpArgs.Schema(new McpParam("x", "string", "X"))["required"]);
	}

	[Fact]
	public void GetDouble_AcceptsNumbersAndStrings_RejectsGarbage()
	{
		Assert.Equal(0.5, Args("""{"a":0.5}""").GetDouble("a"));
		Assert.Equal(2, Args("""{"a":2}""").GetDouble("a"));
		Assert.Equal(1.25, Args("""{"a":"1.25"}""").GetDouble("a"));
		Assert.Equal(3, Args("{}").GetDouble("a", 3));
		Assert.Throws<McpToolException>(() => Args("{}").GetDouble("a"));
		Assert.Throws<McpToolException>(() => Args("""{"a":"abc"}""").GetDouble("a"));
		Assert.Throws<McpToolException>(() => Args("""{"a":true}""").GetDouble("a"));
	}
}
