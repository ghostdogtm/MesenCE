using System;
using System.IO;
using System.IO.Compression;
using Mesen.Mcp;
using Xunit;

namespace Mesen.Mcp.Tests;

public class McpPngTests
{
	private static uint[] Gradient(int w, int h)
	{
		uint[] p = new uint[w * h];
		for(int y = 0; y < h; y++) {
			for(int x = 0; x < w; x++) {
				p[y * w + x] = 0xFF000000u | (uint)((x * 37 + y * 11) & 0xFF) << 16 | (uint)((x * 5 + y * 90) & 0xFF) << 8 | (uint)((x * 71 + y * 3) & 0xFF);
			}
		}
		return p;
	}

	[Fact]
	public void EncodeThenDecode_RoundTrips()
	{
		uint[] source = Gradient(13, 7);
		uint[] decoded = McpPng.DecodeToBgra(McpPng.EncodeBgra(source, 13, 7), out int w, out int h);
		Assert.Equal((13, 7), (w, h));
		Assert.Equal(source, decoded);
	}

	[Fact]
	public void EncodeThenDecode_KeepsAlpha()
	{
		uint[] source = { 0x80102030, 0x00FFFFFF, 0xFF000000, 0x01020304 };
		Assert.Equal(source, McpPng.DecodeToBgra(McpPng.EncodeBgra(source, 2, 2), out _, out _));
	}

	// ---- PNGs built by hand, with every row filter ---------------------------------------------------------

	private static uint Crc(byte[] type, byte[] data)
	{
		uint crc = 0xFFFFFFFF;
		foreach(byte b in type) { crc = Step(crc, b); }
		foreach(byte b in data) { crc = Step(crc, b); }
		return crc ^ 0xFFFFFFFF;
	}

	private static uint Step(uint crc, byte b)
	{
		crc ^= b;
		for(int k = 0; k < 8; k++) {
			crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
		}
		return crc;
	}

	private static void Chunk(Stream s, string type, byte[] data)
	{
		byte[] t = System.Text.Encoding.ASCII.GetBytes(type);
		void Be(uint v) => s.Write(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });
		Be((uint)data.Length);
		s.Write(t);
		s.Write(data);
		Be(Crc(t, data));
	}

	private static int Paeth(int a, int b, int c)
	{
		int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
		return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
	}

	/// <summary>Builds a PNG of the given color type (2 = RGB, 6 = RGBA, 0 = gray) from raw samples, filtering row y with filters[y % filters.Length].</summary>
	private static byte[] BuildPng(byte[] samples, int w, int h, int colorType, int channels, byte[] filters)
	{
		int stride = w * channels;
		byte[] raw = new byte[(stride + 1) * h];
		for(int y = 0; y < h; y++) {
			byte f = filters[y % filters.Length];
			raw[y * (stride + 1)] = f;
			for(int i = 0; i < stride; i++) {
				int cur = samples[y * stride + i];
				int a = i >= channels ? samples[y * stride + i - channels] : 0;
				int b = y > 0 ? samples[(y - 1) * stride + i] : 0;
				int c = y > 0 && i >= channels ? samples[(y - 1) * stride + i - channels] : 0;
				int pred = f switch { 0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2, _ => Paeth(a, b, c) };
				raw[y * (stride + 1) + 1 + i] = (byte)(cur - pred);
			}
		}

		using MemoryStream compressed = new();
		using(ZLibStream z = new(compressed, CompressionLevel.Optimal, true)) {
			z.Write(raw, 0, raw.Length);
		}
		using MemoryStream png = new();
		png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
		byte[] ihdr = { 0, 0, (byte)(w >> 8), (byte)w, 0, 0, (byte)(h >> 8), (byte)h, 8, (byte)colorType, 0, 0, 0 };
		Chunk(png, "IHDR", ihdr);
		Chunk(png, "IDAT", compressed.ToArray());
		Chunk(png, "IEND", Array.Empty<byte>());
		return png.ToArray();
	}

	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	[InlineData(4)]
	public void Decode_UndoesEveryRowFilter_Rgb(int filter)
	{
		int w = 6, h = 5;
		byte[] samples = new byte[w * h * 3];
		for(int i = 0; i < samples.Length; i++) { samples[i] = (byte)(i * 29 + i / 7 * 13); }
		uint[] pixels = McpPng.DecodeToBgra(BuildPng(samples, w, h, 2, 3, new[] { (byte)filter }), out int dw, out int dh);
		Assert.Equal((w, h), (dw, dh));
		for(int p = 0; p < w * h; p++) {
			Assert.Equal(0xFF000000u | (uint)samples[p * 3] << 16 | (uint)samples[p * 3 + 1] << 8 | samples[p * 3 + 2], pixels[p]);
		}
	}

	[Fact]
	public void Decode_MixedFiltersPerRow_Rgba()
	{
		int w = 5, h = 5;
		byte[] samples = new byte[w * h * 4];
		for(int i = 0; i < samples.Length; i++) { samples[i] = (byte)(i * 53 + 7); }
		uint[] pixels = McpPng.DecodeToBgra(BuildPng(samples, w, h, 6, 4, new byte[] { 0, 1, 2, 3, 4 }), out _, out _);
		for(int p = 0; p < w * h; p++) {
			uint expected = (uint)samples[p * 4 + 3] << 24 | (uint)samples[p * 4] << 16 | (uint)samples[p * 4 + 1] << 8 | samples[p * 4 + 2];
			Assert.Equal(expected, pixels[p]);
		}
	}

	[Fact]
	public void Decode_Grayscale()
	{
		byte[] samples = { 0, 128, 255, 10 };
		uint[] pixels = McpPng.DecodeToBgra(BuildPng(samples, 2, 2, 0, 1, new byte[] { 4 }), out _, out _);
		Assert.Equal(new uint[] { 0xFF000000, 0xFF808080, 0xFFFFFFFF, 0xFF0A0A0A }, pixels);
	}

	[Fact]
	public void Decode_RejectsGarbageAndUnsupportedFormats()
	{
		Assert.Throws<FormatException>(() => McpPng.DecodeToBgra(new byte[100], out _, out _));
		byte[] png = McpPng.EncodeBgra(Gradient(4, 4), 4, 4);
		byte[] truncated = png[..(png.Length - 30)];
		Assert.Throws<FormatException>(() => McpPng.DecodeToBgra(truncated, out _, out _));
		byte[] sixteenBit = (byte[])png.Clone();
		sixteenBit[24] = 16; //bit depth in IHDR
		Assert.Throws<FormatException>(() => McpPng.DecodeToBgra(sixteenBit, out _, out _));
	}

	// ---- Crop / Scale -------------------------------------------------------------------------------------------

	[Fact]
	public void Crop_CopiesTheRectangle()
	{
		uint[] p = { 1, 2, 3, 4, 5, 6, 7, 8, 9 }; //3x3
		Assert.Equal(new uint[] { 5, 6, 8, 9 }, McpPng.Crop(p, 3, 3, 1, 1, 2, 2));
		Assert.Equal(p, McpPng.Crop(p, 3, 3, 0, 0, 3, 3));
	}

	[Theory]
	[InlineData(-1, 0, 1, 1)]
	[InlineData(0, 0, 0, 1)]
	[InlineData(2, 2, 2, 1)]
	[InlineData(0, 0, 1, 4)]
	public void Crop_RejectsAreasOutsideTheImage(int x, int y, int w, int h)
	{
		Assert.Throws<ArgumentException>(() => McpPng.Crop(new uint[9], 3, 3, x, y, w, h));
	}

	[Fact]
	public void Scale_EnlargesWithNearestNeighbour()
	{
		uint[] p = { 10, 20, 30, 40 }; //2x2
		Assert.Equal(new uint[] { 10, 10, 20, 20, 10, 10, 20, 20, 30, 30, 40, 40, 30, 30, 40, 40 }, McpPng.Scale(p, 2, 2, 4, 4));
	}

	[Fact]
	public void Scale_ShrinksByAveraging()
	{
		uint[] p = {
			0xFF000000, 0xFF000000, 0xFFFFFFFF, 0xFFFFFFFF,
			0xFF000000, 0xFF000000, 0xFFFFFFFF, 0xFFFFFFFF,
			0xFF000000, 0xFFFFFFFF, 0xFF000000, 0xFFFFFFFF,
			0xFF000000, 0xFFFFFFFF, 0xFF000000, 0xFFFFFFFF,
		};
		uint[] half = McpPng.Scale(p, 4, 4, 2, 2);
		Assert.Equal(0xFF000000u, half[0]);
		Assert.Equal(0xFFFFFFFFu, half[1]);
		Assert.Equal(0xFF808080u, half[2]); //half black, half white (rounded)
		Assert.Equal(0xFF808080u, half[3]);
	}

	[Fact]
	public void Scale_SameSizeIsIdentity_AndBadSizesThrow()
	{
		uint[] p = Gradient(5, 4);
		Assert.Equal(p, McpPng.Scale(p, 5, 4, 5, 4));
		Assert.Throws<ArgumentException>(() => McpPng.Scale(p, 5, 4, 0, 4));
	}

	[Fact]
	public void Scale_NonIntegerFactorsKeepTheRequestedSize()
	{
		Assert.Equal(7 * 5, McpPng.Scale(Gradient(10, 8), 10, 8, 7, 5).Length);
		Assert.Equal(25 * 20, McpPng.Scale(Gradient(10, 8), 10, 8, 25, 20).Length);
	}
}
