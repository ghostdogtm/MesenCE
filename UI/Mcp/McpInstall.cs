using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mesen.Mcp;

/// <summary>
/// Writes the MCP server entry of Mesen into the configuration file of an AI agent, merging it with the
/// servers that are already there (pure logic: no emulator, no UI).
///   Mesen.exe --mcp-install [dir] [--client claude-code|vscode|cursor|gemini] [--http] [--port N] [--token S]
///                           [--name mesen] [--exe path] [--dry-run]
/// By default the agent starts a private headless Mesen (stdio, "--mcp"), so nothing has to be running.
/// With --http the agent connects to the server of a running Mesen (Preferences > MCP) instead.
/// </summary>
public static class McpInstall
{
	public const string ClaudeCode = "claude-code";
	public const string VsCode = "vscode";
	public const string Cursor = "cursor";
	public const string Gemini = "gemini";

	public static readonly IReadOnlyList<string> Clients = new[] { ClaudeCode, VsCode, Cursor, Gemini };

	public sealed record Options(string Client, string ProjectDir, string ExePath, bool Http, int Port, string? Token, string Name = "mesen");

	public sealed record Result(string Path, string Action, string Content);

	/// <summary>Maps the display names used by <see cref="McpClientConfigs"/> to the ids of this class (null = cannot be installed into a file).</summary>
	public static string? FromDisplayName(string displayName)
	{
		return displayName switch {
			McpClientConfigs.ClaudeCode => ClaudeCode,
			McpClientConfigs.VsCode => VsCode,
			McpClientConfigs.Cursor => Cursor,
			McpClientConfigs.Gemini => Gemini,
			_ => null
		};
	}

	/// <summary>Configuration file of the client, relative to the project folder.</summary>
	public static string RelativePath(string client)
	{
		return client switch {
			ClaudeCode => ".mcp.json",
			VsCode => Path.Combine(".vscode", "mcp.json"),
			Cursor => Path.Combine(".cursor", "mcp.json"),
			Gemini => Path.Combine(".gemini", "settings.json"),
			_ => throw new ArgumentException("Unknown client '" + client + "'. Use one of: " + string.Join(", ", Clients), nameof(client))
		};
	}

	/// <summary>Name of the object that holds the servers (VS Code uses "servers", the others "mcpServers").</summary>
	private static string RootKey(string client) => client == VsCode ? "servers" : "mcpServers";

	public static JsonObject BuildEntry(Options o)
	{
		JsonObject entry = new();
		if(o.Http) {
			string url = "http://127.0.0.1:" + o.Port + "/mcp";
			switch(o.Client) {
				case ClaudeCode:
				case VsCode:
					entry["type"] = "http";
					entry["url"] = url;
					break;
				case Gemini:
					entry["httpUrl"] = url;
					break;
				default:
					entry["url"] = url;
					break;
			}
			if(!string.IsNullOrEmpty(o.Token)) {
				JsonObject headers = new();
				headers["Authorization"] = "Bearer " + o.Token;
				entry["headers"] = headers;
			}
		} else {
			if(o.Client == ClaudeCode || o.Client == VsCode) {
				entry["type"] = "stdio";
			}
			entry["command"] = o.ExePath;
			JsonArray args = new();
			args.Append(JsonValue.Create("--mcp")!);
			entry["args"] = args;
		}
		return entry;
	}

	/// <summary>
	/// Adds or replaces the entry in the existing file content. Other servers and keys are kept.
	/// Throws <see cref="InvalidDataException"/> when the file is not a JSON object (nothing is overwritten then).
	/// Comments inside an existing file are not preserved.
	/// </summary>
	public static string Merge(string? existing, string client, string name, JsonObject entry, out string action)
	{
		JsonObject root;
		bool existed = !string.IsNullOrWhiteSpace(existing);
		if(!existed) {
			root = new JsonObject();
		} else {
			JsonNode? parsed;
			try {
				parsed = JsonNode.Parse(existing!, null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
			} catch(JsonException ex) {
				throw new InvalidDataException("The existing file is not valid JSON, so it was left untouched (" + ex.Message + ")");
			}
			root = parsed as JsonObject ?? throw new InvalidDataException("The existing file is not a JSON object, so it was left untouched.");
		}

		string key = RootKey(client);
		JsonObject servers;
		if(root[key] is JsonObject current) {
			servers = current;
		} else if(root[key] == null) {
			servers = new JsonObject();
			root[key] = servers;
		} else {
			throw new InvalidDataException("'" + key + "' in the existing file is not an object, so it was left untouched.");
		}

		JsonNode? previous = servers[name];
		if(previous != null && JsonNode.DeepEquals(previous, entry)) {
			action = "unchanged";
		} else {
			action = previous != null ? "updated" : (existed ? "added" : "created");
			servers.Remove(name);
			servers[name] = entry.DeepClone();
		}

		//Utf8JsonWriter instead of ToJsonString(options): the app runs with reflection-based serialization disabled (AOT)
		using MemoryStream ms = new();
		using(Utf8JsonWriter writer = new(ms, new JsonWriterOptions { Indented = true })) {
			root.WriteTo(writer);
		}
		return Encoding.UTF8.GetString(ms.ToArray()) + "\n";
	}

	public static Result Install(Options o, bool dryRun)
	{
		if(string.IsNullOrWhiteSpace(o.ProjectDir)) {
			throw new ArgumentException("No project folder given.");
		}
		if(string.IsNullOrWhiteSpace(o.Name) || o.Name.Any(c => !(char.IsLetterOrDigit(c) || c == '-' || c == '_'))) {
			throw new ArgumentException("The server name may only contain letters, digits, '-' and '_'.");
		}
		if(o.Http && (o.Port < 1 || o.Port > 65535)) {
			throw new ArgumentException("The port must be between 1 and 65535.");
		}

		string path = Path.GetFullPath(Path.Combine(o.ProjectDir, RelativePath(o.Client)));
		string? existing = File.Exists(path) ? File.ReadAllText(path) : null;
		string content = Merge(existing, o.Client, o.Name, BuildEntry(o), out string action);

		if(!dryRun && action != "unchanged") {
			if(!Directory.Exists(o.ProjectDir)) {
				throw new DirectoryNotFoundException("The project folder does not exist: " + o.ProjectDir);
			}
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllText(path, content, new UTF8Encoding(false));
		}
		return new Result(path, action, content);
	}

	public static bool IsInstallCommand(string[] args)
	{
		return args.Any(a => {
			string s = a.Trim().ToLowerInvariant().TrimStart('-', '/');
			return s == "mcp-install" || s.StartsWith("mcp-install=");
		});
	}

	/// <summary>Runs the command line form. Returns the process exit code (0 = ok, 1 = failed, 2 = bad arguments).</summary>
	public static int Run(string[] args, string defaultDir, string defaultExe, TextWriter output, TextWriter error)
	{
		string? dir = null;
		string client = ClaudeCode;
		bool http = false, dryRun = false;
		int port = DefaultPort;
		string? token = null;
		string name = "mesen";
		string exe = defaultExe;

		bool seenCommand = false;
		for(int i = 0; i < args.Length; i++) {
			string raw = args[i];
			string key = raw.Trim();
			string? inline = null;
			if(key.StartsWith("-") || key.StartsWith("/")) {
				key = key.TrimStart('-', '/');
				int eq = key.IndexOf('=');
				if(eq >= 0) {
					inline = key.Substring(eq + 1);
					key = key.Substring(0, eq);
				}
				key = key.ToLowerInvariant();
			} else {
				if(seenCommand && dir == null) {
					dir = raw;
				}
				continue;
			}

			string? Value() => inline ?? (i + 1 < args.Length ? args[++i] : null);

			switch(key) {
				case "mcp-install": seenCommand = true; if(inline != null) { dir = inline; } break;
				case "client": client = (Value() ?? "").ToLowerInvariant(); break;
				case "http": http = true; break;
				case "dry-run": dryRun = true; break;
				case "name": name = Value() ?? ""; break;
				case "exe": exe = Value() ?? ""; break;
				case "token": token = Value(); break;
				case "port":
					if(!int.TryParse(Value(), out port)) {
						error.WriteLine("--port needs a number.");
						return 2;
					}
					break;
				default:
					error.WriteLine("Unknown option '" + raw + "'.");
					error.WriteLine(Usage);
					return 2;
			}
		}

		if(!Clients.Contains(client)) {
			error.WriteLine("Unknown client '" + client + "'. Use one of: " + string.Join(", ", Clients) + ".");
			return 2;
		}

		try {
			Result r = Install(new Options(client, Path.GetFullPath(dir ?? defaultDir), exe, http, port, token, name), dryRun);
			if(dryRun) {
				output.WriteLine("Would write " + r.Path + " (" + r.Action + "):");
				output.WriteLine(r.Content.TrimEnd());
			} else {
				output.WriteLine(r.Action switch {
					"unchanged" => "Already configured: " + r.Path,
					"updated" => "Updated the '" + name + "' server in " + r.Path,
					"added" => "Added the '" + name + "' server to " + r.Path,
					_ => "Created " + r.Path
				});
				if(r.Action != "unchanged") {
					output.WriteLine("Start a new " + DisplayName(client) + " session in this folder to use it" + (client == ClaudeCode ? " (approve the 'mesen' server when asked)." : "."));
				}
			}
			if(http && !string.IsNullOrEmpty(token)) {
				output.WriteLine("Note: the access token is stored in that file; keep it out of version control.");
			}
			return 0;
		} catch(Exception ex) when(ex is ArgumentException || ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException) {
			error.WriteLine("Error: " + ex.Message);
			return 1;
		}
	}

	public const int DefaultPort = 8765;

	private static string DisplayName(string client) => client switch {
		ClaudeCode => "Claude Code",
		VsCode => "VS Code",
		Cursor => "Cursor",
		_ => "Gemini CLI"
	};

	public const string Usage =
		"Usage: Mesen.exe --mcp-install [folder] [--client claude-code|vscode|cursor|gemini] [--http [--port N] [--token SECRET]] [--name mesen] [--exe path] [--dry-run]\n" +
		"Adds Mesen as an MCP server to the agent's project configuration (default: .mcp.json of Claude Code in the current folder,\n" +
		"stdio: the agent starts its own headless Mesen). Other servers in the file are kept.";
}
