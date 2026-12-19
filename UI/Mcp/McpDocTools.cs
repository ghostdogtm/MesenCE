using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;

namespace Mesen.Mcp;

/// <summary>The agent knowledge base (docs/agents, embedded into the executable): search_docs / read_doc tools and mesen://docs resources.</summary>
public static class McpDocTools
{
	private const string Prefix = "AgentDocs/";
	private static McpDocIndex? _index;

	/// <summary>Loads the embedded markdown pages once.</summary>
	public static McpDocIndex Index {
		get {
			lock(typeof(McpDocTools)) {
				return _index ??= Load();
			}
		}
	}

	private static McpDocIndex Load()
	{
		Assembly assembly = typeof(McpDocTools).Assembly;
		List<(string, string)> pages = new();
		foreach(string name in assembly.GetManifestResourceNames()) {
			if(!name.StartsWith(Prefix, StringComparison.Ordinal) || !name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) {
				continue;
			}
			using Stream? stream = assembly.GetManifestResourceStream(name);
			if(stream == null) {
				continue;
			}
			using StreamReader reader = new(stream);
			pages.Add((name.Substring(Prefix.Length).Replace('\\', '/'), reader.ReadToEnd()));
		}
		return new McpDocIndex(pages);
	}

	public static void RegisterAll(McpServer server)
	{
		McpTools.Add(server, "search_docs",
			"Searches the MesenCE knowledge base (Lua API, debugger expressions, per-console memory maps, MCP tools, recipes) and returns the best matching sections with a snippet. " +
			"Search for a function, register, tool or concept name, then fetch the full text with read_doc.",
			McpArgs.Schema(
				new McpParam("query", "string", "Words to look for, e.g. 'addMemoryCallback', 'nes ppu registers', 'find lives counter'.", true),
				new McpParam("max_results", "integer", "How many sections to return (default 5, at most 20).")),
			args => {
				string query = args.GetString("query");
				int max = (int)Math.Clamp(args.GetInt("max_results", 5), 1, 20);
				List<McpDocHit> hits = Index.Search(query, max);
				JsonArray list = new();
				foreach(McpDocHit h in hits) {
					list.Append(new JsonObject { ["path"] = h.Path, ["section"] = h.Heading, ["score"] = h.Score, ["snippet"] = h.Snippet });
				}
				return McpToolResult.Json(new JsonObject { ["query"] = query, ["results"] = list, ["hint"] = "Use read_doc {path, section} for the full text." });
			});

		McpTools.Add(server, "read_doc",
			"Reads a page of the MesenCE knowledge base, or one section of it (with its subsections). Start with path 'README.md'; call without a path to list all pages.",
			McpArgs.Schema(
				new McpParam("path", "string", "Page path, e.g. 'README.md', 'reference/lua-api.md', 'consoles/nes.md'. Omit to list the pages."),
				new McpParam("section", "string", "Heading (or part of it) of a section, e.g. 'emu.addMemoryCallback'. Omit for the whole page.")),
			args => {
				if(!args.Has("path")) {
					JsonArray pages = new();
					foreach(string p in Index.Paths) {
						pages.Append(p);
					}
					return McpToolResult.Json(new JsonObject { ["pages"] = pages, ["hint"] = "Start with README.md." });
				}
				string text = Index.Read(args.GetString("path"), args.Has("section") ? args.GetString("section") : null);
				return McpToolResult.Text(text);
			});

		server.RegisterResource(new McpResource {
			Uri = "mesen://docs", Name = "MesenCE knowledge base (index)", MimeType = "text/markdown",
			Description = "Entry point of the agent knowledge base: README plus the list of all pages (also readable with the read_doc tool).",
			Reader = () => {
				McpDocIndex index = Index;
				string readme = index.Has("README.md") ? index.Read("README.md") : "";
				return readme + "\n\n## All pages\n\n" + string.Join("\n", index.Paths.Select(p => $"- mesen://docs/{p}"));
			}
		});
		foreach(string path in Index.Paths) {
			string captured = path;
			server.RegisterResource(new McpResource {
				Uri = "mesen://docs/" + captured, Name = "Docs: " + captured, MimeType = "text/markdown",
				Description = "Knowledge base page " + captured + ".",
				Reader = () => Index.Read(captured)
			});
		}
	}
}
