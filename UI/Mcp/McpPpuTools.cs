using Mesen.Debugger.Utilities;
using Mesen.Interop;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace Mesen.Mcp;

/// <summary>PPU/video viewers: palette, sprites and tilemaps (the data behind the debugger's viewer windows).</summary>
public static class McpPpuTools
{
	public static void RegisterAll(McpServer server)
	{
		McpTools.Add(server, "get_palette", "Returns the console's palette as #RRGGBB colors (background and sprite colors).",
			McpArgs.Schema(new McpParam("cpu", "string", "CPU/PPU to inspect. Defaults to the main CPU.")),
			args => {
				McpEmulation.EnsureDebugger();
				CpuType cpu = McpDebugTools.ParseCpu(args);
				DebugPaletteInfo info = DebugApi.GetPaletteInfo(cpu);
				if(info.ColorCount == 0) {
					throw new McpToolException("This CPU has no palette.");
				}
				JsonArray colors = new();
				foreach(uint c in info.GetRgbPalette()) {
					colors.Append(JsonValue.Create("#" + (c & 0xFFFFFF).ToString("X6"))!);
				}
				return McpToolResult.Json(new JsonObject {
					["cpu"] = cpu.ToString(),
					["color_count"] = info.ColorCount,
					["background_colors"] = info.BgColorCount,
					["sprite_colors"] = info.SpriteColorCount,
					["sprite_palette_offset"] = info.SpritePaletteOffset,
					["colors_per_palette"] = info.ColorsPerPalette,
					["colors"] = colors
				});
			});

		McpTools.Add(server, "get_sprites", "Lists the sprites the PPU currently has (position, tile, palette, size, flip flags, visibility) and optionally returns an image of the sprite layer.",
			McpArgs.Schema(
				new McpParam("cpu", "string", "CPU/PPU to inspect. Defaults to the main CPU."),
				new McpParam("image", "boolean", "Also return a PNG of all sprites on a gray background (default false)."),
				new McpParam("visible_only", "boolean", "Skip sprites that are offscreen or disabled (default true).")),
			args => {
				McpEmulation.EnsureDebugger();
				return GetSprites(args);
			});

		McpTools.Add(server, "get_tilemap", "Renders a background layer/tilemap as a PNG (the whole map, including parts that are scrolled offscreen) and describes it.",
			McpArgs.Schema(
				new McpParam("cpu", "string", "CPU/PPU to inspect. Defaults to the main CPU."),
				new McpParam("layer", "integer", "Layer index (default 0). NES: 0 = all nametables; SNES/GBA: BG number. Layers that do not exist return an error.")),
			args => {
				McpEmulation.EnsureDebugger();
				return GetTilemap(args);
			});

		McpTools.Add(server, "get_screen_text", "Describes the screen without an image, for agents that cannot see: a grid of the tile numbers (hex) currently visible on a background layer, one line per tile row, plus the visible sprites. With tbl_path (a .tbl character table, as used by the hex editor) tile numbers are translated to characters, so menus and dialogs read as plain text ('.' = tile without a mapping). Starts the debugger.",
			McpArgs.Schema(
				new McpParam("cpu", "string", "CPU/PPU to inspect. Defaults to the main CPU."),
				new McpParam("layer", "integer", "Layer index (default 0). NES: 0 = all nametables; SNES/GBA: BG number."),
				new McpParam("tbl_path", "string", "Absolute path of a .tbl file; adds a 'text' array with the translated rows."),
				new McpParam("sprites", "boolean", "Also list the visible sprites (default true).")),
			args => {
				McpEmulation.EnsureDebugger();
				return GetScreenText(args);
			});

		McpTools.Add(server, "get_screen_hash", "Returns a short hash of the current frame's picture. Cheap way to tell whether the screen changed (compare two hashes) without reading images. Does not start the debugger.",
			McpArgs.Schema(),
			_ => {
				McpEmulation.EnsureRomLoaded();
				byte[] png = EmuApi.GetScreenshotPng() ?? throw new McpToolException("No screenshot available yet (run at least one frame after loading a ROM).");
				string hash = Convert.ToHexString(SHA256.HashData(png), 0, 8);
				return McpToolResult.Json(new JsonObject { ["hash"] = hash, ["frame_count"] = EmuApi.GetFrameCount() });
			});
	}

	/// <summary>Loads a .tbl character table (byte sequence to text).</summary>
	internal static TblByteCharConverter LoadTbl(string path)
	{
		string tblPath = Path.GetFullPath(path);
		if(!File.Exists(tblPath)) {
			throw new McpToolException("File not found: " + tblPath);
		}
		return TblLoader.Load(File.ReadAllLines(tblPath)) ?? throw new McpToolException("Could not parse the .tbl file: " + tblPath);
	}

	private static McpToolResult GetScreenText(JsonObject args)
	{
		CpuType cpu = McpDebugTools.ParseCpu(args);
		int layer = (int)args.GetInt("layer", 0);
		if(layer < 0 || layer > 15) {
			throw new McpToolException("'layer' must be between 0 and 15.");
		}

		TblByteCharConverter? tbl = args.Has("tbl_path") ? LoadTbl(args.GetString("tbl_path")) : null;

		BaseState ppu = DebugApi.GetPpuState(cpu);
		BaseState tools = DebugApi.GetPpuToolsState(cpu);
		DebugPaletteInfo paletteInfo = DebugApi.GetPaletteInfo(cpu);
		if(paletteInfo.ColorCount == 0) {
			throw new McpToolException("This CPU has no tilemaps.");
		}
		byte[] vram = Array.Empty<byte>();
		DebugApi.GetMemoryState(cpu.GetVramMemoryType(), ref vram);

		GetTilemapOptions options = new() {
			Layer = (byte)layer,
			TileHighlightMode = TilemapHighlightMode.None,
			AttributeHighlightMode = TilemapHighlightMode.None,
			DisplayMode = TilemapDisplayMode.Default,
			Background = default
		};
		FrameInfo size = DebugApi.GetTilemapSize(cpu, options, ppu);
		if(size.Width == 0 || size.Height == 0) {
			throw new McpToolException($"Layer {layer} is not available now (see get_tilemap for the available layers).");
		}

		//Only the tilemap info is needed here, so render into a throwaway buffer
		UInt32[] pixels = new UInt32[size.Width * size.Height];
		DebugTilemapInfo info;
		unsafe {
			fixed(UInt32* ptr = pixels) {
				info = DebugApi.GetTilemap(cpu, options, ppu, tools, vram, paletteInfo.GetRgbPalette(), (IntPtr)ptr);
			}
		}

		int tileW = Math.Max(1, (int)info.TileWidth), tileH = Math.Max(1, (int)info.TileHeight);
		int cols = Math.Max(1, (int)info.ColumnCount), rows = Math.Max(1, (int)info.RowCount);
		int firstCol = (int)info.ScrollX / tileW, firstRow = (int)info.ScrollY / tileH;
		int visCols = Math.Min(cols, (int)Math.Ceiling((info.ScrollX % tileW + info.ScrollWidth) / (double)tileW));
		int visRows = Math.Min(rows, (int)Math.Ceiling((info.ScrollY % tileH + info.ScrollHeight) / (double)tileH));

		JsonArray tileRows = new();
		JsonArray textRows = new();
		for(int r = 0; r < visRows; r++) {
			List<string> cells = new();
			System.Text.StringBuilder text = new();
			for(int c = 0; c < visCols; c++) {
				uint px = (uint)((((firstCol + c) % cols) * tileW + tileW / 2) % (int)size.Width);
				uint py = (uint)((((firstRow + r) % rows) * tileH + tileH / 2) % (int)size.Height);
				DebugTilemapTileInfo? tile = DebugApi.GetTilemapTileInfo(px, py, cpu, options, vram, ppu, tools);
				int index = tile?.TileIndex ?? -1;
				cells.Add(index < 0 ? "--" : index.ToString("X2"));
				if(tbl != null) {
					text.Append(index < 0 ? " " : tbl.ToChar((ulong)(index & 0xFF), out _));
				}
			}
			tileRows.Append(string.Join(' ', cells));
			textRows.Append(text.ToString());
		}

		JsonObject result = new() {
			["cpu"] = cpu.ToString(),
			["layer"] = layer,
			["columns"] = visCols,
			["rows"] = visRows,
			["tile_width"] = tileW,
			["tile_height"] = tileH,
			["scroll_x"] = info.ScrollX,
			["scroll_y"] = info.ScrollY,
			["tiles"] = tileRows
		};
		if(tbl != null) {
			result["text"] = textRows;
		}
		if(args.GetBool("sprites", true)) {
			JsonObject sprites = SpriteData(cpu, wantImage: false, visibleOnly: true, out _);
			result["sprites"] = sprites["sprites"]?.DeepClone();
		}
		return McpToolResult.Json(result);
	}

	private static McpToolResult GetSprites(JsonObject args)
	{
		CpuType cpu = McpDebugTools.ParseCpu(args);
		JsonObject json = SpriteData(cpu, args.GetBool("image", false), args.GetBool("visible_only", true), out byte[]? png);
		McpToolResult result = McpToolResult.Json(json);
		if(png != null) {
			result.WithImage(png);
		}
		return result;
	}

	private static JsonObject SpriteData(CpuType cpu, bool wantImage, bool visibleOnly, out byte[]? png)
	{
		png = null;

		BaseState ppu = DebugApi.GetPpuState(cpu);
		BaseState tools = DebugApi.GetPpuToolsState(cpu);
		DebugPaletteInfo paletteInfo = DebugApi.GetPaletteInfo(cpu);
		if(paletteInfo.ColorCount == 0) {
			throw new McpToolException("This CPU has no sprites.");
		}

		byte[] vram = Array.Empty<byte>();
		DebugApi.GetMemoryState(cpu.GetVramMemoryType(), ref vram);

		byte[] spriteRam = Array.Empty<byte>();
		MemoryType baseType = cpu.GetSpriteRamMemoryType();
		MemoryType extType = cpu.GetSpriteRamMemoryType(getExtendedRam: true);
		if(baseType != MemoryType.None) {
			DebugApi.GetMemoryState(baseType, ref spriteRam);
			if(extType != baseType) {
				byte[] ext = Array.Empty<byte>();
				DebugApi.GetMemoryState(extType, ref ext);
				if(ext.Length > 0) {
					byte[] combined = new byte[spriteRam.Length + ext.Length];
					Array.Copy(spriteRam, combined, spriteRam.Length);
					Array.Copy(ext, 0, combined, spriteRam.Length, ext.Length);
					spriteRam = combined;
				}
			}
		}

		GetSpritePreviewOptions options = new() { Background = SpriteBackground.Gray, Filter = SpriteViewerFilter.Both };
		DebugSpritePreviewInfo preview = DebugApi.GetSpritePreviewInfo(cpu, options, ppu, tools);
		UInt32[] rgb = paletteInfo.GetRgbPalette();

		DebugSpriteInfo[] sprites = Array.Empty<DebugSpriteInfo>();
		UInt32[] previews = Array.Empty<UInt32>();
		int w = (int)preview.Width, h = (int)preview.Height;
		UInt32[] image = new UInt32[Math.Max(1, w * h)];
		unsafe {
			fixed(UInt32* imgPtr = image) {
				DebugApi.GetSpriteList(ref sprites, ref previews, cpu, options, ppu, tools, vram, spriteRam, rgb, (IntPtr)imgPtr);
			}
		}

		JsonArray list = new();
		foreach(DebugSpriteInfo s in sprites) {
			if(visibleOnly && s.Visibility != SpriteVisibility.Visible) {
				continue;
			}
			list.Append(new JsonObject {
				["index"] = s.SpriteIndex,
				["x"] = s.X,
				["y"] = s.Y,
				["tile_index"] = s.TileIndex,
				["tile_address"] = "0x" + s.TileAddress.ToString("X"),
				["width"] = s.Width,
				["height"] = s.Height,
				["palette"] = s.Palette,
				["bpp"] = s.Bpp,
				["priority"] = s.Priority.ToString(),
				["h_flip"] = Flag(s.HorizontalMirror),
				["v_flip"] = Flag(s.VerticalMirror),
				["visibility"] = s.Visibility.ToString()
			});
		}

		if(wantImage && w > 0 && h > 0) {
			png = McpPng.EncodeBgra(image, w, h);
		}
		return new JsonObject {
			["cpu"] = cpu.ToString(),
			["sprite_count"] = sprites.Length,
			["returned"] = list.Count,
			["sprites"] = list
		};
	}

	private static JsonNode? Flag(NullableBoolean value)
	{
		return value == NullableBoolean.Undefined ? null : JsonValue.Create(value == NullableBoolean.True);
	}

	private static McpToolResult GetTilemap(JsonObject args)
	{
		CpuType cpu = McpDebugTools.ParseCpu(args);
		int layer = (int)args.GetInt("layer", 0);
		if(layer < 0 || layer > 15) {
			throw new McpToolException("'layer' must be between 0 and 15.");
		}

		BaseState ppu = DebugApi.GetPpuState(cpu);
		BaseState tools = DebugApi.GetPpuToolsState(cpu);
		DebugPaletteInfo paletteInfo = DebugApi.GetPaletteInfo(cpu);
		if(paletteInfo.ColorCount == 0) {
			throw new McpToolException("This CPU has no tilemaps.");
		}
		UInt32[] rgb = paletteInfo.GetRgbPalette();

		byte[] vram = Array.Empty<byte>();
		DebugApi.GetMemoryState(cpu.GetVramMemoryType(), ref vram);

		GetTilemapOptions options = new() {
			Layer = (byte)layer,
			TileHighlightMode = TilemapHighlightMode.None,
			AttributeHighlightMode = TilemapHighlightMode.None,
			DisplayMode = TilemapDisplayMode.Default,
			Background = default
		};

		FrameInfo size = DebugApi.GetTilemapSize(cpu, options, ppu);
		if(size.Width == 0 || size.Height == 0) {
			List<int> available = new();
			for(int i = 0; i < 16; i++) {
				GetTilemapOptions probe = new() { Layer = (byte)i };
				FrameInfo s = DebugApi.GetTilemapSize(cpu, probe, ppu);
				if(s.Width != 0 && s.Height != 0) {
					available.Add(i);
				}
			}
			throw new McpToolException($"Layer {layer} is not available now. Available layers: " + (available.Count == 0 ? "none" : string.Join(", ", available)) + ".");
		}

		UInt32[] pixels = new UInt32[size.Width * size.Height];
		DebugTilemapInfo info;
		unsafe {
			fixed(UInt32* ptr = pixels) {
				info = DebugApi.GetTilemap(cpu, options, ppu, tools, vram, rgb, (IntPtr)ptr);
			}
		}

		byte[] png = McpPng.EncodeBgra(pixels, (int)size.Width, (int)size.Height);
		return McpToolResult.Json(new JsonObject {
			["cpu"] = cpu.ToString(),
			["layer"] = layer,
			["width"] = size.Width,
			["height"] = size.Height,
			["bpp"] = info.Bpp,
			["tile_width"] = info.TileWidth,
			["tile_height"] = info.TileHeight,
			["columns"] = info.ColumnCount,
			["rows"] = info.RowCount,
			["scroll_x"] = info.ScrollX,
			["scroll_y"] = info.ScrollY,
			["visible_width"] = info.ScrollWidth,
			["visible_height"] = info.ScrollHeight
		}).WithImage(png);
	}
}
