using System;
using System.Collections.Generic;
using System.Linq;
using Mesen.Mcp;
using Xunit;

namespace Mesen.Mcp.Tests;

public class McpDocsTests
{
	private const string Lua = "# Lua API\n\nIntro text.\n\n## emu.addMemoryCallback\n\nRegisters a callback for memory reads and writes.\n\n```lua\n# not a heading\nemu.addMemoryCallback(f, emu.callbackType.write, 0x10)\n```\n\n### Parameters\n\nThe callback gets address and value.\n\n## emu.read\n\nReads one byte.\n";
	private const string Guide = "# Guide\n\nUse run_frames to advance. A callback can also be added from Lua.\n\n## Recipes\n\nFind a value with memory_search_start.\n";

	private static McpDocIndex Index() => new(new[] { ("reference/lua-api.md", Lua), ("README.md", Guide) });

	[Fact]
	public void Sections_SplitByHeading_IgnoringCodeFences()
	{
		McpDocIndex idx = Index();
		string[] headings = idx.Sections.Where(s => s.Path == "reference/lua-api.md").Select(s => s.Heading).ToArray();
		Assert.Equal(new[] { "Lua API", "emu.addMemoryCallback", "Parameters", "emu.read" }, headings);
	}

	[Fact]
	public void Paths_AreSortedAndCaseInsensitiveLookup()
	{
		McpDocIndex idx = Index();
		Assert.Equal(new[] { "README.md", "reference/lua-api.md" }, idx.Paths);
		Assert.True(idx.Has("Reference\\Lua-API.md"));
		Assert.False(idx.Has("nope.md"));
	}

	[Fact]
	public void Search_ExactNameRanksFirst()
	{
		List<McpDocHit> hits = Index().Search("addMemoryCallback", 5);
		Assert.Equal("emu.addMemoryCallback", hits[0].Heading);
		Assert.Equal("reference/lua-api.md", hits[0].Path);
		Assert.Contains("callback", hits[0].Snippet, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void Search_MultipleTermsAndMaxResults()
	{
		McpDocIndex idx = Index();
		Assert.Single(idx.Search("callback", 1));
		Assert.Equal("Recipes", idx.Search("memory_search_start value", 3)[0].Heading);
		Assert.Empty(idx.Search("zzzznothing", 5));
	}

	[Theory]
	[InlineData("")]
	[InlineData("   ")]
	[InlineData("?!")]
	public void Search_EmptyQueryThrows(string query)
	{
		Assert.Throws<McpToolException>(() => Index().Search(query, 5));
	}

	[Fact]
	public void Read_WholePageAndSection()
	{
		McpDocIndex idx = Index();
		Assert.Equal(Guide, idx.Read("README.md"));
		string section = idx.Read("reference/lua-api.md", "emu.addMemoryCallback");
		Assert.StartsWith("## emu.addMemoryCallback", section);
		Assert.Contains("### Parameters", section);      //subsection is included
		Assert.DoesNotContain("emu.read\n", section.Replace("emu.read(", ""));
		Assert.DoesNotContain("## emu.read", section);
	}

	[Fact]
	public void Read_SectionMatchesByContainsAndSubsectionStandsAlone()
	{
		McpDocIndex idx = Index();
		Assert.StartsWith("## emu.read", idx.Read("reference/lua-api.md", "emu.rea"));
		string sub = idx.Read("reference/lua-api.md", "Parameters");
		Assert.StartsWith("### Parameters", sub);
		Assert.DoesNotContain("emu.read", sub);
	}

	[Fact]
	public void Read_UnknownPathOrSectionThrowsHelpfully()
	{
		McpDocIndex idx = Index();
		McpToolException e = Assert.Throws<McpToolException>(() => idx.Read("lua-api.md"));
		Assert.Contains("reference/lua-api.md", e.Message);
		e = Assert.Throws<McpToolException>(() => idx.Read("README.md", "missing"));
		Assert.Contains("Recipes", e.Message);
	}
}
