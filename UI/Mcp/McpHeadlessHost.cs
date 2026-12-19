using Mesen.Config;
using Mesen.Interop;
using Mesen.Utilities;
using System;
using System.Linq;
using System.Threading;

namespace Mesen.Mcp;

/// <summary>
/// Runs Mesen without any window as an MCP server (like the --testrunner mode).
///   Mesen.exe --mcp                  -> stdio transport (the agent launches the emulator)
///   Mesen.exe --mcp-http[=port]      -> HTTP transport on 127.0.0.1 (default port 8765)
/// Optional: --mcp-token=SECRET requires "Authorization: Bearer SECRET" on HTTP requests.
/// Optional: --mcp-max-ms=N sets the time limit of long runs when a call has no max_ms (default 50000, 0 = none).
/// </summary>
public static class McpHeadlessHost
{
	public const int DefaultPort = 8765;

	public static bool IsMcpHost(string[] args)
	{
		return args.Any(a => {
			string s = Normalize(a);
			return s == "mcp" || s.StartsWith("mcp-http");
		});
	}

	private static string Normalize(string arg)
	{
		arg = arg.Trim().ToLowerInvariant();
		while(arg.StartsWith("-") || arg.StartsWith("/")) {
			arg = arg.Substring(1);
		}
		return arg;
	}

	public static int Run(string[] args)
	{
		ConfigManager.DisableSaveSettings = true;

		bool useHttp = false;
		int port = DefaultPort;
		string? token = null;
		foreach(string arg in args) {
			string normalized = Normalize(arg);
			if(normalized.StartsWith("mcp-http")) {
				useHttp = true;
				int eq = normalized.IndexOf('=');
				if(eq > 0 && int.TryParse(normalized.AsSpan(eq + 1), out int parsedPort)) {
					port = parsedPort;
				}
			} else if(normalized.StartsWith("mcp-max-ms=")) {
				if(int.TryParse(normalized.AsSpan(normalized.IndexOf('=') + 1), out int maxMs) && maxMs >= 0) {
					McpEmulation.DefaultMaxMs = maxMs;
				}
			} else if(normalized.StartsWith("mcp-token=")) {
				//Keep the original casing of the token
				token = arg.Substring(arg.IndexOf('=') + 1);
			}
		}

		EmuApi.InitDll();
		McpServer.VersionProvider = () => EmuApi.GetMesenVersion().ToString();

		//Keep CPU usage minimal: no run-ahead, no rewind buffer, no spin-wait frame pacing
		ConfigManager.Config.Emulation.RunAheadFrames = 0;
		ConfigManager.Config.Preferences.EnableRewind = false;
		ConfigManager.Config.Video.DisableHighPrecisionFramePacing = true;

		//Disassemble everything (not only code that was already executed), so agents can read any ROM area
		ConfigManager.Config.Debug.Debugger.VerifiedDataDisplay = CodeDisplayMode.Disassemble;
		ConfigManager.Config.Debug.Debugger.UnidentifiedBlockDisplay = CodeDisplayMode.Disassemble;
		ConfigManager.Config.ApplyConfig();

		//No window, no audio output, no video output, no input devices
		EmuApi.InitializeEmu(ConfigManager.HomeFolder, IntPtr.Zero, IntPtr.Zero, true, true, true, true);
		EmuApi.Pause();
		ConfigApi.SetEmulationFlag(EmulationFlags.ConsoleMode, true);
		ConfigApi.SetEmulationFlag(EmulationFlags.SilenceDebuggerLog, true);
		ConfigApi.SetEmulationFlag(EmulationFlags.LazyDebugger, true);

		McpServer server = new();
		McpTools.RegisterAllTools(server);
		McpEmulation.StartIdleRelease(server);

		try {
			if(useHttp) {
				using McpHttpTransport http = new(server, port, token);
				http.Start();
				Console.Error.WriteLine("MesenCE MCP server listening on " + http.Url);
				Thread.Sleep(Timeout.Infinite);
			} else {
				new McpStdioTransport(server).Run();
			}
		} finally {
			EmuApi.Stop();
			EmuApi.Release();
		}
		return 0;
	}
}



