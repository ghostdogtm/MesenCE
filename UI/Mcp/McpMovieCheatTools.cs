using Mesen.Interop;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;

namespace Mesen.Mcp;

/// <summary>Movie (input recording) and cheat code tools.</summary>
public static class McpMovieCheatTools
{
	private static readonly List<string> _activeCheats = new();

	public static void RegisterAll(McpServer server)
	{
		McpTools.Add(server, "movie_record", "Starts recording the controller input into a Mesen movie file (.mmo). Frames you run afterwards (run_frames/set_input) are recorded. Stop with movie_stop.",
			McpArgs.Schema(
				new McpParam("path", "string", "Output .mmo file.", true),
				new McpParam("from", "string", "\"current_state\" (default, starts from the current emulation state) or \"power_on\" (restarts the game from power-on)."),
				new McpParam("author", "string", "Optional author."),
				new McpParam("description", "string", "Optional description.")),
			args => {
				McpEmulation.EnsureRomLoaded();
				if(RecordApi.MovieRecording() || RecordApi.MoviePlaying()) {
					throw new McpToolException("A movie is already being recorded or played. Call movie_stop first.");
				}
				RecordMovieFrom from = args.GetString("from", "current_state").ToLowerInvariant() switch {
					"current_state" => RecordMovieFrom.CurrentState,
					"power_on" => RecordMovieFrom.StartWithoutSaveData,
					_ => throw new McpToolException("'from' must be \"current_state\" or \"power_on\".")
				};
				string path = Path.GetFullPath(args.GetString("path"));
				string? dir = Path.GetDirectoryName(path);
				if(!string.IsNullOrEmpty(dir)) {
					Directory.CreateDirectory(dir);
				}
				RecordApi.MovieRecord(new RecordMovieOptions(path, args.GetString("author", ""), args.GetString("description", ""), from));
				McpEmulation.WaitUntilPaused(3000, true);
				return McpToolResult.Json(MovieState(path));
			});

		McpTools.Add(server, "movie_play", "Plays back a Mesen movie file. Run frames (run_frames) to advance the playback; input comes from the movie. Playback ends by itself at the last frame.",
			McpArgs.Schema(new McpParam("path", "string", "Movie file (.mmo).", true)),
			args => {
				McpEmulation.EnsureRomLoaded();
				string path = Path.GetFullPath(args.GetString("path"));
				if(!File.Exists(path)) {
					throw new McpToolException($"File not found: {path}");
				}
				if(RecordApi.MovieRecording() || RecordApi.MoviePlaying()) {
					throw new McpToolException("A movie is already being recorded or played. Call movie_stop first.");
				}
				RecordApi.MoviePlay(path);
				McpEmulation.WaitUntilPaused(3000, true);
				return McpToolResult.Json(MovieState(path));
			});

		McpTools.Add(server, "movie_stop", "Stops movie recording or playback (a recording is saved).",
			McpArgs.Schema(),
			_ => {
				if(!RecordApi.MovieRecording() && !RecordApi.MoviePlaying()) {
					throw new McpToolException("No movie is being recorded or played.");
				}
				RecordApi.MovieStop();
				McpEmulation.WaitUntilPaused(3000, true);
				return McpToolResult.Json(MovieState(null));
			});

		McpTools.Add(server, "get_movie_state", "Tells whether a movie is currently being recorded or played.",
			McpArgs.Schema(),
			_ => McpToolResult.Json(MovieState(null)));

		McpTools.Add(server, "set_cheats", "Replaces the active cheat codes. Each code is \"<Type>:<code>\" (types: NesGameGenie, NesProActionRocky, NesCustom, GbGameGenie, GbGameShark, SnesGameGenie, SnesProActionReplay, PceRaw, PceAddress, SmsGameGenie, SmsProActionReplay) or just the code, which uses the console's Game Genie type. An empty list removes all cheats. Cheats are not saved to disk.",
			McpArgs.Schema(new McpParam("codes", "array", "Cheat codes, e.g. [\"NesGameGenie:SXIOPO\"].", true)),
			args => {
				McpEmulation.EnsureRomLoaded();
				List<string> codes = args.GetStringList("codes");
				List<InteropCheatCode> encoded = new();
				foreach(string entry in codes) {
					encoded.Add(ParseCheat(entry));
				}
				EmuApi.SetCheats(encoded.ToArray(), (uint)encoded.Count);
				_activeCheats.Clear();
				_activeCheats.AddRange(codes);
				return McpToolResult.Json(CheatState());
			});

		McpTools.Add(server, "get_cheats", "Lists the cheat codes set through set_cheats.",
			McpArgs.Schema(),
			_ => McpToolResult.Json(CheatState()));
	}

	private static JsonObject MovieState(string? path)
	{
		JsonObject obj = new() { ["recording"] = RecordApi.MovieRecording(), ["playing"] = RecordApi.MoviePlaying() };
		if(path != null) {
			obj["path"] = path;
		}
		return obj;
	}

	private static JsonObject CheatState()
	{
		JsonArray list = new();
		foreach(string c in _activeCheats) {
			list.Append(JsonValue.Create(c)!);
		}
		return new JsonObject { ["cheats"] = list };
	}

	private static InteropCheatCode ParseCheat(string entry)
	{
		string typeName;
		string code;
		int sep = entry.IndexOf(':');
		if(sep > 0) {
			typeName = entry.Substring(0, sep).Trim();
			code = entry.Substring(sep + 1).Trim();
		} else {
			code = entry.Trim();
			typeName = EmuApi.GetRomInfo().ConsoleType switch {
				ConsoleType.Nes => "NesGameGenie",
				ConsoleType.Snes => "SnesGameGenie",
				ConsoleType.Gameboy => "GbGameGenie",
				ConsoleType.PcEngine => "PceRaw",
				ConsoleType.Sms => "SmsGameGenie",
				_ => throw new McpToolException("This console has no default cheat type: use \"<Type>:<code>\".")
			};
		}

		if(!Enum.TryParse(typeName, true, out CheatType type) || !Enum.IsDefined(type)) {
			throw new McpToolException($"Unknown cheat type '{typeName}'.");
		}
		if(code.Length == 0 || code.Length > 15) {
			throw new McpToolException($"Invalid cheat code '{entry}' (1-15 characters).");
		}

		InteropCheatCode cheat = new(type, code);
		InteropInternalCheatCode converted = new();
		if(!EmuApi.GetConvertedCheat(cheat, ref converted)) {
			throw new McpToolException($"Invalid cheat code '{code}' for type {type}.");
		}
		return cheat;
	}
}
