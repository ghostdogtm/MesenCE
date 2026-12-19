using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace Mesen.Mcp;

/// <summary>Minimal PNG writer for 32-bit BGRA pixel buffers (the format the core's debugger viewers render to).</summary>
public static class McpPng
{
	private static readonly uint[] _crcTable = BuildTable();

	private static uint[] BuildTable()
	{
		uint[] table = new uint[256];
		for(uint n = 0; n < 256; n++) {
			uint c = n;
			for(int k = 0; k < 8; k++) {
				c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
			}
			table[n] = c;
		}
		return table;
	}

	/// <param name="bgra">One uint per pixel, 0xAARRGGBB.</param>
	public static byte[] EncodeBgra(ReadOnlySpan<uint> bgra, int width, int height)
	{
		byte[] raw = new byte[(width * 4 + 1) * height];
		int pos = 0;
		for(int y = 0; y < height; y++) {
			raw[pos++] = 0; //filter: none
			for(int x = 0; x < width; x++) {
				uint p = bgra[y * width + x];
				raw[pos++] = (byte)(p >> 16);
				raw[pos++] = (byte)(p >> 8);
				raw[pos++] = (byte)p;
				raw[pos++] = (byte)(p >> 24);
			}
		}

		using MemoryStream compressed = new();
		using(ZLibStream z = new(compressed, CompressionLevel.Fastest, true)) {
			z.Write(raw, 0, raw.Length);
		}

		using MemoryStream png = new();
		png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
		byte[] ihdr = new byte[13];
		WriteBe(ihdr, 0, (uint)width);
		WriteBe(ihdr, 4, (uint)height);
		ihdr[8] = 8; //bit depth
		ihdr[9] = 6; //RGBA
		WriteChunk(png, "IHDR", ihdr);
		WriteChunk(png, "IDAT", compressed.ToArray());
		WriteChunk(png, "IEND", Array.Empty<byte>());
		return png.ToArray();
	}

	/// <summary>
	/// Decodes an 8-bit grayscale / RGB / RGBA PNG (non-interlaced, all five row filters) to 0xAARRGGBB pixels.
	/// Throws FormatException for anything else.
	/// </summary>
	public static uint[] DecodeToBgra(byte[] png, out int width, out int height)
	{
		if(png.Length < 33 || png[0] != 0x89 || png[1] != 0x50 || png[2] != 0x4E || png[3] != 0x47) {
			throw new FormatException("Not a PNG file.");
		}

		width = height = 0;
		int colorType = -1, pos = 8;
		using MemoryStream idat = new();
		while(pos + 8 <= png.Length) {
			int length = (int)ReadBe(png, pos);
			string type = System.Text.Encoding.ASCII.GetString(png, pos + 4, 4);
			int data = pos + 8;
			if(length < 0 || data + length > png.Length) {
				throw new FormatException("Truncated PNG.");
			}
			if(type == "IHDR") {
				width = (int)ReadBe(png, data);
				height = (int)ReadBe(png, data + 4);
				if(png[data + 8] != 8 || png[data + 12] != 0) {
					throw new FormatException("Only 8-bit non-interlaced PNG is supported.");
				}
				colorType = png[data + 9];
			} else if(type == "IDAT") {
				idat.Write(png, data, length);
			} else if(type == "IEND") {
				break;
			}
			pos = data + length + 4; //data + CRC
		}

		int channels = colorType switch { 0 => 1, 2 => 3, 4 => 2, 6 => 4, _ => throw new FormatException("Unsupported PNG color type.") };
		if(width <= 0 || height <= 0 || (long)width * height > 64L * 1024 * 1024) {
			throw new FormatException("Invalid PNG size.");
		}

		int stride = width * channels;
		byte[] raw = new byte[(stride + 1) * height];
		idat.Position = 0;
		using(ZLibStream z = new(idat, CompressionMode.Decompress)) {
			int read = 0;
			while(read < raw.Length) {
				int n = z.Read(raw, read, raw.Length - read);
				if(n <= 0) {
					throw new FormatException("Truncated PNG data.");
				}
				read += n;
			}
		}

		//Undo the row filters in place (each row starts with its filter byte)
		for(int y = 0; y < height; y++) {
			int row = y * (stride + 1);
			int filter = raw[row];
			for(int i = 0; i < stride; i++) {
				int cur = row + 1 + i;
				int a = i >= channels ? raw[cur - channels] : 0;
				int b = y > 0 ? raw[cur - (stride + 1)] : 0;
				int c = y > 0 && i >= channels ? raw[cur - (stride + 1) - channels] : 0;
				int add = filter switch {
					0 => 0,
					1 => a,
					2 => b,
					3 => (a + b) / 2,
					4 => Paeth(a, b, c),
					_ => throw new FormatException("Invalid PNG filter.")
				};
				raw[cur] = (byte)(raw[cur] + add);
			}
		}

		uint[] pixels = new uint[width * height];
		for(int y = 0; y < height; y++) {
			int src = y * (stride + 1) + 1;
			for(int x = 0; x < width; x++, src += channels) {
				uint r, g, bl, al = 255;
				switch(colorType) {
					case 0: r = g = bl = raw[src]; break;
					case 4: r = g = bl = raw[src]; al = raw[src + 1]; break;
					case 2: r = raw[src]; g = raw[src + 1]; bl = raw[src + 2]; break;
					default: r = raw[src]; g = raw[src + 1]; bl = raw[src + 2]; al = raw[src + 3]; break;
				}
				pixels[y * width + x] = (al << 24) | (r << 16) | (g << 8) | bl;
			}
		}
		return pixels;
	}

	private static int Paeth(int a, int b, int c)
	{
		int p = a + b - c;
		int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
		return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
	}

	/// <summary>Copies the rectangle (x, y, w, h); it must lie inside the image.</summary>
	public static uint[] Crop(uint[] pixels, int width, int height, int x, int y, int w, int h)
	{
		if(x < 0 || y < 0 || w < 1 || h < 1 || x + w > width || y + h > height) {
			throw new ArgumentException($"The crop area {x},{y} {w}x{h} is outside of the {width}x{height} image.");
		}
		uint[] result = new uint[w * h];
		for(int row = 0; row < h; row++) {
			Array.Copy(pixels, (y + row) * width + x, result, row * w, w);
		}
		return result;
	}

	/// <summary>
	/// Resizes to newWidth x newHeight: shrinking averages every source pixel that falls into a target pixel (box filter),
	/// enlarging repeats the nearest pixel (keeps pixel art sharp).
	/// </summary>
	public static uint[] Scale(uint[] pixels, int width, int height, int newWidth, int newHeight)
	{
		if(newWidth < 1 || newHeight < 1) {
			throw new ArgumentException("The new size must be at least 1x1.");
		}
		uint[] result = new uint[newWidth * newHeight];
		for(int y = 0; y < newHeight; y++) {
			int y0 = (int)((long)y * height / newHeight);
			int y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * height / newHeight));
			for(int x = 0; x < newWidth; x++) {
				int x0 = (int)((long)x * width / newWidth);
				int x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * width / newWidth));
				if(x1 - x0 == 1 && y1 - y0 == 1) {
					result[y * newWidth + x] = pixels[y0 * width + x0];
					continue;
				}
				long a = 0, r = 0, g = 0, b = 0;
				int count = 0;
				for(int sy = y0; sy < y1; sy++) {
					for(int sx = x0; sx < x1; sx++) {
						uint p = pixels[sy * width + sx];
						a += p >> 24; r += (p >> 16) & 0xFF; g += (p >> 8) & 0xFF; b += p & 0xFF;
						count++;
					}
				}
				result[y * newWidth + x] = (uint)(((a + count / 2) / count) << 24 | ((r + count / 2) / count) << 16 | ((g + count / 2) / count) << 8 | ((b + count / 2) / count));
			}
		}
		return result;
	}

	/// <summary>Lays equally sized tiles out left to right, top to bottom, 'gap' black pixels apart (and around nothing).</summary>
	public static uint[] Grid(IReadOnlyList<uint[]> tiles, int tileWidth, int tileHeight, int columns, int gap, out int width, out int height)
	{
		if(tiles.Count == 0 || columns < 1 || tileWidth < 1 || tileHeight < 1 || gap < 0) {
			throw new ArgumentException("Invalid grid.");
		}
		columns = Math.Min(columns, tiles.Count);
		int rows = (tiles.Count + columns - 1) / columns;
		width = columns * tileWidth + (columns - 1) * gap;
		height = rows * tileHeight + (rows - 1) * gap;
		uint[] result = new uint[width * height];
		Array.Fill(result, 0xFF000000);
		for(int i = 0; i < tiles.Count; i++) {
			int x0 = i % columns * (tileWidth + gap), y0 = i / columns * (tileHeight + gap);
			for(int y = 0; y < tileHeight; y++) {
				Array.Copy(tiles[i], y * tileWidth, result, (y0 + y) * width + x0, tileWidth);
			}
		}
		return result;
	}

	private static uint ReadBe(byte[] src, int offset) =>
		((uint)src[offset] << 24) | ((uint)src[offset + 1] << 16) | ((uint)src[offset + 2] << 8) | src[offset + 3];

	private static void WriteBe(byte[] dst, int offset, uint value)
	{
		dst[offset] = (byte)(value >> 24);
		dst[offset + 1] = (byte)(value >> 16);
		dst[offset + 2] = (byte)(value >> 8);
		dst[offset + 3] = (byte)value;
	}

	private static void WriteChunk(Stream s, string type, byte[] data)
	{
		byte[] len = new byte[4];
		WriteBe(len, 0, (uint)data.Length);
		s.Write(len);
		byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
		s.Write(typeBytes);
		s.Write(data);

		uint crc = 0xFFFFFFFF;
		foreach(byte b in typeBytes) {
			crc = _crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
		}
		foreach(byte b in data) {
			crc = _crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
		}
		byte[] crcBytes = new byte[4];
		WriteBe(crcBytes, 0, crc ^ 0xFFFFFFFF);
		s.Write(crcBytes);
	}
}
