using Mesen.Config;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;

namespace Mesen.Mcp;

/// <summary>
/// Runs the MCP HTTP server inside the normal GUI application, driven by the Preferences > MCP settings.
/// The emulator is whatever the GUI is running; tools act on it exactly as in headless mode.
/// </summary>
public static class McpGuiHost
{
	//Tools that change the emulation state; hidden when "Allow control" is off
	private static readonly HashSet<string> _controlTools = new() {
		"load_rom", "pause", "resume", "run_frames", "reset", "power_cycle", "load_state",
		"write_memory", "set_input", "run_until", "step", "run_until_break", "run_lua", "remove_script",
		"movie_record", "movie_play", "movie_stop", "set_cheats",
		"trace_start", "trace_stop", "clear_trace", "reset_access_counts",
		"record_audio_start", "record_audio_stop", "record_video_start", "record_video_stop",
		"reset_profiler", "reset_cdl", "load_cdl"
	};

	private static McpHttpTransport? _http;
	private static Timer? _debounce;
	private static McpConfig? _config;
	private static string _status = "";
	private static readonly object _restartLock = new();

	/// <summary>True when the server runs inside the GUI (breakpoints must go through BreakpointManager).</summary>
	public static bool IsGui { get; private set; }

	public static string Status
	{
		get => _status;
		private set {
			_status = value;
			StatusChanged?.Invoke();
		}
	}

	public static event Action? StatusChanged;

	public static void Initialize()
	{
		IsGui = true;
		McpServer.VersionProvider = () => Mesen.Interop.EmuApi.GetMesenVersion().ToString();
		_config = ConfigManager.Config.Mcp;
		_config.PropertyChanged += OnConfigChanged;
		Restart();
	}

	public static void Shutdown()
	{
		if(_config != null) {
			_config.PropertyChanged -= OnConfigChanged;
		}
		Stop();
	}

	private static void OnConfigChanged(object? sender, PropertyChangedEventArgs e)
	{
		//Debounce: typing a token or port would otherwise restart the listener on every keystroke
		_debounce?.Dispose();
		_debounce = new Timer(_ => Restart(), null, 500, Timeout.Infinite);
	}

	private static void Stop()
	{
		_http?.Dispose();
		_http = null;
	}

	private static void Restart()
	{
		lock(_restartLock) {
			Stop();
			McpConfig cfg = _config!;
			if(!cfg.Enabled) {
				Status = "Disabled";
				return;
			}

			if(cfg.Port < 1 || cfg.Port > 65535) {
				Status = "Invalid port";
				return;
			}

			try {
				McpServer server = new();
				McpTools.RegisterAllTools(server);
				server.ToolFilter = name => cfg.AllowControl || !_controlTools.Contains(name);

				_http = new McpHttpTransport(server, cfg.Port, cfg.Token);
				_http.Start();
				Status = "Listening on " + _http.Url;
			} catch(Exception ex) {
				Stop();
				Status = "Error: " + ex.Message;
			}
		}
	}
}
