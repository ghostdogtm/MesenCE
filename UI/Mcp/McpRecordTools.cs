using Mesen.Config;
using Mesen.Interop;
using System;
using System.IO;
using System.Text.Json.Nodes;

namespace Mesen.Mcp;

/// <summary>Audio (WAV), video (AVI/GIF) and movie (input recording) tools.</summary>
public static class McpRecordTools
{
	public static void RegisterAll(McpServer server)
	{
		McpTools.Add(server, "record_audio_start", "Starts recording the emulator's audio to a WAV file. Stop it with record_audio_stop. Audio only advances while emulation runs (run_frames/resume).",
			McpArgs.Schema(new McpParam("path", "string", "Output .wav file.", true)),
			args => {
				McpEmulation.EnsureRomLoaded();
				if(RecordApi.WaveIsRecording()) {
					throw new McpToolException("Audio recording is already running.");
				}
				string path = PrepareOutput(args.GetString("path"));
				RecordApi.WaveRecord(path);
				return McpToolResult.Json(new JsonObject { ["recording"] = RecordApi.WaveIsRecording(), ["path"] = path });
			});

		McpTools.Add(server, "record_audio_stop", "Stops the audio recording and finalizes the WAV file.",
			McpArgs.Schema(),
			_ => {
				if(!RecordApi.WaveIsRecording()) {
					throw new McpToolException("Audio is not being recorded.");
				}
				RecordApi.WaveStop();
				return McpToolResult.Text("Audio recording stopped.");
			});

		McpTools.Add(server, "record_video_start", "Starts recording the video to a file (codec zmbv/cscd = AVI, gif = GIF). Stop it with record_video_stop.",
			McpArgs.Schema(
				new McpParam("path", "string", "Output file (.avi or .gif).", true),
				new McpParam("codec", "string", "\"zmbv\" (default), \"cscd\" or \"gif\".")),
			args => {
				McpEmulation.EnsureRomLoaded();
				if(RecordApi.AviIsRecording()) {
					throw new McpToolException("Video recording is already running.");
				}
				VideoCodec codec = args.GetString("codec", "zmbv").ToLowerInvariant() switch {
					"zmbv" => VideoCodec.ZMBV,
					"cscd" => VideoCodec.CSCD,
					"gif" => VideoCodec.GIF,
					_ => throw new McpToolException("'codec' must be \"zmbv\", \"cscd\" or \"gif\".")
				};
				string path = PrepareOutput(args.GetString("path"));
				RecordApi.AviRecord(path, new RecordAviOptions() { Codec = codec, CompressionLevel = 6, RecordSystemHud = false, RecordInputHud = false });
				return McpToolResult.Json(new JsonObject { ["recording"] = RecordApi.AviIsRecording(), ["path"] = path });
			});

		McpTools.Add(server, "record_video_stop", "Stops the video recording and finalizes the file.",
			McpArgs.Schema(),
			_ => {
				if(!RecordApi.AviIsRecording()) {
					throw new McpToolException("Video is not being recorded.");
				}
				RecordApi.AviStop();
				return McpToolResult.Text("Video recording stopped.");
			});
	}

	private static string PrepareOutput(string path)
	{
		string full = Path.GetFullPath(path);
		string? dir = Path.GetDirectoryName(full);
		if(!string.IsNullOrEmpty(dir)) {
			Directory.CreateDirectory(dir);
		}
		return full;
	}
}
