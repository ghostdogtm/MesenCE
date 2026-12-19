using System;
using System.Collections.Generic;
using System.Text;

namespace Mesen.Mcp;

/// <summary>Ready-to-paste configuration snippets that connect common AI agents to the embedded MCP server.</summary>
public static class McpClientConfigs
{
	public const string ClaudeCode = "Claude Code";
	public const string ClaudeDesktop = "Claude Desktop";
	public const string Cursor = "Cursor";
	public const string VsCode = "VS Code";
	public const string Codex = "Codex CLI";
	public const string Gemini = "Gemini CLI";

	public static readonly IReadOnlyList<string> Clients = new[] { ClaudeCode, ClaudeDesktop, Cursor, VsCode, Codex, Gemini };

	/// <param name="client">One of <see cref="Clients"/>.</param>
	/// <param name="port">Port of the embedded HTTP server.</param>
	/// <param name="token">Access token, or null/empty when none is set.</param>
	/// <param name="exePath">Path of Mesen.exe, used by clients that can only start a stdio server.</param>
	public static string Build(string client, int port, string? token, string exePath = "Mesen.exe")
	{
		string url = "http://127.0.0.1:" + port + "/mcp";
		bool hasToken = !string.IsNullOrEmpty(token);
		string header = hasToken ? "Bearer " + token : "";

		switch(client) {
			case ClaudeCode:
				return "claude mcp add --transport http mesen " + url + (hasToken ? " --header \"Authorization: " + header + "\"" : "");

			case ClaudeDesktop:
				return "// Claude Desktop starts MCP servers itself (stdio), so this runs a separate headless Mesen process\n" +
					"// (it does not share the running window). Add to claude_desktop_config.json:\n" +
					"{\n  \"mcpServers\": {\n    \"mesen\": {\n      \"command\": " + Quote(exePath) + ",\n      \"args\": [\"--mcp\"]\n    }\n  }\n}";

			case Cursor:
				return "// ~/.cursor/mcp.json (or .cursor/mcp.json in a project)\n" +
					"{\n  \"mcpServers\": {\n    \"mesen\": {\n      \"url\": " + Quote(url) + (hasToken ? ",\n      \"headers\": { \"Authorization\": " + Quote(header) + " }" : "") + "\n    }\n  }\n}";

			case VsCode:
				return "// .vscode/mcp.json\n" +
					"{\n  \"servers\": {\n    \"mesen\": {\n      \"type\": \"http\",\n      \"url\": " + Quote(url) + (hasToken ? ",\n      \"headers\": { \"Authorization\": " + Quote(header) + " }" : "") + "\n    }\n  }\n}";

			case Codex:
				StringBuilder sb = new();
				sb.Append("# ~/.codex/config.toml\n[mcp_servers.mesen]\nurl = ").Append(Quote(url)).Append('\n');
				if(hasToken) {
					sb.Append("# put the token in this environment variable before starting Codex:\n");
					sb.Append("# MESEN_MCP_TOKEN=").Append(token).Append('\n');
					sb.Append("bearer_token_env_var = \"MESEN_MCP_TOKEN\"\n");
				}
				return sb.ToString().TrimEnd('\n');

			case Gemini:
				return "// ~/.gemini/settings.json\n" +
					"{\n  \"mcpServers\": {\n    \"mesen\": {\n      \"httpUrl\": " + Quote(url) + (hasToken ? ",\n      \"headers\": { \"Authorization\": " + Quote(header) + " }" : "") + "\n    }\n  }\n}";

			default:
				throw new ArgumentException("Unknown client: " + client, nameof(client));
		}
	}

	private static string Quote(string value)
	{
		StringBuilder sb = new("\"");
		foreach(char c in value) {
			switch(c) {
				case '"': sb.Append("\\\""); break;
				case '\\': sb.Append("\\\\"); break;
				case '\n': sb.Append("\\n"); break;
				default: sb.Append(c); break;
			}
		}
		return sb.Append('"').ToString();
	}
}
