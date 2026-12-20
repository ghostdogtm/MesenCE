using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Mesen.Mcp;
using Xunit;

namespace Mesen.Mcp.Tests;

public class McpInstallTests : IDisposable
{
	private readonly string _dir = Path.Combine(Path.GetTempPath(), "mesen-install-" + Guid.NewGuid().ToString("N"));

	public McpInstallTests() { Directory.CreateDirectory(_dir); }
	public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

	private McpInstall.Options Opt(string client = "claude-code", bool http = false, string? token = null, string name = "mesen")
		=> new(client, _dir, @"C:\Tools\Mesen.exe", http, 8765, token, name);

	[Fact]
	public void Stdio_ClaudeCode_CreatesMcpJson()
	{
		McpInstall.Result r = McpInstall.Install(Opt(), false);
		Assert.Equal("created", r.Action);
		Assert.Equal(Path.Combine(_dir, ".mcp.json"), r.Path);
		JsonNode e = JsonNode.Parse(File.ReadAllText(r.Path))!["mcpServers"]!["mesen"]!;
		Assert.Equal("stdio", (string?)e["type"]);
		Assert.Equal(@"C:\Tools\Mesen.exe", (string?)e["command"]);
		Assert.Equal("--mcp", (string?)e["args"]![0]);
	}

	[Theory]
	[InlineData("vscode", ".vscode", "mcp.json", "servers")]
	[InlineData("cursor", ".cursor", "mcp.json", "mcpServers")]
	[InlineData("gemini", ".gemini", "settings.json", "mcpServers")]
	public void EachClient_UsesItsFileAndRootKey(string client, string folder, string file, string rootKey)
	{
		McpInstall.Result r = McpInstall.Install(Opt(client), false);
		Assert.Equal(Path.Combine(_dir, folder, file), r.Path);
		JsonNode e = JsonNode.Parse(File.ReadAllText(r.Path))![rootKey]!["mesen"]!;
		Assert.Equal("--mcp", (string?)e["args"]![0]);
		Assert.Equal(client == "vscode", e["type"] != null); //only VS Code (and Claude Code) mark the transport type
	}

	[Fact]
	public void Http_UsesUrlAndHeader_PerClient()
	{
		JsonObject cc = McpInstall.BuildEntry(Opt("claude-code", true, "SECRET"));
		Assert.Equal("http", (string?)cc["type"]);
		Assert.Equal("http://127.0.0.1:8765/mcp", (string?)cc["url"]);
		Assert.Equal("Bearer SECRET", (string?)cc["headers"]!["Authorization"]);
		Assert.Null(cc["command"]);

		JsonObject gem = McpInstall.BuildEntry(Opt("gemini", true));
		Assert.Equal("http://127.0.0.1:8765/mcp", (string?)gem["httpUrl"]);
		Assert.Null(gem["headers"]);

		JsonObject cur = McpInstall.BuildEntry(Opt("cursor", true));
		Assert.Null(cur["type"]);
		Assert.Equal("http://127.0.0.1:8765/mcp", (string?)cur["url"]);
	}

	[Fact]
	public void Merge_KeepsOtherServersAndKeys()
	{
		string existing = "{ \"theme\": 1, \"mcpServers\": { \"other\": { \"command\": \"x\" } } }";
		string merged = McpInstall.Merge(existing, "claude-code", "mesen", McpInstall.BuildEntry(Opt()), out string action);
		Assert.Equal("added", action);
		JsonNode root = JsonNode.Parse(merged)!;
		Assert.Equal(1, (int)root["theme"]!);
		Assert.Equal("x", (string?)root["mcpServers"]!["other"]!["command"]);
		Assert.NotNull(root["mcpServers"]!["mesen"]);
	}

	[Fact]
	public void Merge_ReplacesAnOldMesenEntry_AndIsIdempotent()
	{
		McpInstall.Install(Opt(), false);
		McpInstall.Result same = McpInstall.Install(Opt(), false);
		Assert.Equal("unchanged", same.Action);

		McpInstall.Options moved = Opt() with { ExePath = @"D:\New\Mesen.exe" };
		McpInstall.Result r = McpInstall.Install(moved, false);
		Assert.Equal("updated", r.Action);
		Assert.Equal(@"D:\New\Mesen.exe", (string?)JsonNode.Parse(File.ReadAllText(r.Path))!["mcpServers"]!["mesen"]!["command"]);
	}

	[Fact]
	public void Merge_AcceptsCommentsAndTrailingCommas()
	{
		string existing = "{\n // my servers\n \"servers\": { \"a\": { \"type\": \"http\", \"url\": \"u\", }, },\n}";
		string merged = McpInstall.Merge(existing, "vscode", "mesen", McpInstall.BuildEntry(Opt("vscode")), out _);
		JsonNode servers = JsonNode.Parse(merged)!["servers"]!;
		Assert.NotNull(servers["a"]);
		Assert.NotNull(servers["mesen"]);
	}

	[Theory]
	[InlineData("not json")]
	[InlineData("[1,2]")]
	[InlineData("{ \"mcpServers\": 5 }")]
	public void InvalidExistingFile_IsNeverOverwritten(string existing)
	{
		string path = Path.Combine(_dir, ".mcp.json");
		File.WriteAllText(path, existing);
		Assert.Throws<InvalidDataException>(() => McpInstall.Install(Opt(), false));
		Assert.Equal(existing, File.ReadAllText(path));
	}

	[Fact]
	public void DryRun_WritesNothing()
	{
		McpInstall.Result r = McpInstall.Install(Opt(), true);
		Assert.Equal("created", r.Action);
		Assert.False(File.Exists(r.Path));
		Assert.Contains("\"mesen\"", r.Content);
	}

	[Fact]
	public void BadInput_IsRejected()
	{
		Assert.Throws<ArgumentException>(() => McpInstall.Install(Opt(name: "bad name"), true));
		Assert.Throws<ArgumentException>(() => McpInstall.Install(Opt(name: ""), true));
		Assert.Throws<ArgumentException>(() => McpInstall.Install(Opt("nope"), true));
		Assert.Throws<ArgumentException>(() => McpInstall.Install(Opt(http: true) with { Port = 0 }, true));
		Assert.Throws<DirectoryNotFoundException>(() => McpInstall.Install(Opt() with { ProjectDir = Path.Combine(_dir, "missing") }, false));
	}

	[Fact]
	public void DisplayNames_MapToClients()
	{
		Assert.Equal("claude-code", McpInstall.FromDisplayName(McpClientConfigs.ClaudeCode));
		Assert.Equal("vscode", McpInstall.FromDisplayName(McpClientConfigs.VsCode));
		Assert.Null(McpInstall.FromDisplayName(McpClientConfigs.Codex));
		Assert.Null(McpInstall.FromDisplayName(McpClientConfigs.ClaudeDesktop));
	}

	private (int code, string output, string error) RunCli(params string[] args)
	{
		StringWriter o = new(), e = new();
		int code = McpInstall.Run(args, _dir, @"C:\Tools\Mesen.exe", o, e);
		return (code, o.ToString(), e.ToString());
	}

	[Fact]
	public void Cli_InstallsIntoFolderArgument_AndReportsIt()
	{
		string project = Path.Combine(_dir, "game");
		Directory.CreateDirectory(project);
		(int code, string output, _) = RunCli("--mcp-install", project);
		Assert.Equal(0, code);
		Assert.True(File.Exists(Path.Combine(project, ".mcp.json")));
		Assert.Contains("Created", output);

		(code, output, _) = RunCli("--mcp-install=" + project);
		Assert.Equal(0, code);
		Assert.Contains("Already configured", output);
	}

	[Fact]
	public void Cli_DefaultsToTheDefaultFolder_AndSupportsHttpOptions()
	{
		(int code, _, _) = RunCli("--mcp-install", "--client", "cursor", "--http", "--port=9000", "--token", "T");
		Assert.Equal(0, code);
		JsonNode e = JsonNode.Parse(File.ReadAllText(Path.Combine(_dir, ".cursor", "mcp.json")))!["mcpServers"]!["mesen"]!;
		Assert.Equal("http://127.0.0.1:9000/mcp", (string?)e["url"]);
		Assert.Equal("Bearer T", (string?)e["headers"]!["Authorization"]);
	}

	[Fact]
	public void Cli_Errors_ReturnNonZero()
	{
		Assert.Equal(2, RunCli("--mcp-install", "--client", "nope").code);
		Assert.Equal(2, RunCli("--mcp-install", "--bogus").code);
		Assert.Equal(2, RunCli("--mcp-install", "--http", "--port", "abc").code);
		(int code, _, string err) = RunCli("--mcp-install", Path.Combine(_dir, "missing"));
		Assert.Equal(1, code);
		Assert.Contains("does not exist", err);
	}

	[Fact]
	public void Cli_DryRun_PrintsAndWritesNothing()
	{
		(int code, string output, _) = RunCli("--mcp-install", "--dry-run");
		Assert.Equal(0, code);
		Assert.Contains("Would write", output);
		Assert.False(File.Exists(Path.Combine(_dir, ".mcp.json")));
	}

	[Fact]
	public void IsInstallCommand_DetectsBothForms()
	{
		Assert.True(McpInstall.IsInstallCommand(new[] { "--mcp-install" }));
		Assert.True(McpInstall.IsInstallCommand(new[] { "-MCP-INSTALL=C:\\x" }));
		Assert.False(McpInstall.IsInstallCommand(new[] { "--mcp", "--mcp-http" }));
	}
}
