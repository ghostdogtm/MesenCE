using Mesen.Interop;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Mesen.Mcp;

/// <summary>
/// Core exports used by the MCP server that work without the debugger (InteropDLL/McpApiWrapper.cpp).
/// Starting the debugger roughly halves emulation speed, so input and RAM access avoid it whenever they can.
/// </summary>
internal static class McpNative
{
	private const string DllPath = EmuApi.DllName;

	/// <summary>Holds buttons on a controller (0-7) until called again; a state with no pressed button releases it.</summary>
	[DllImport(DllPath)] public static extern void McpSetInput(UInt32 port, DebugControllerState state);

	/// <summary>Size of a memory type for the loaded game (CPU address spaces included), 0 if not available.</summary>
	[DllImport(DllPath)] public static extern UInt32 McpGetMemorySize(MemoryType type);

	[DllImport(DllPath)] private static extern Int32 McpReadMemory(MemoryType type, UInt32 start, UInt32 length, [In, Out] byte[] output);
	[DllImport(DllPath)] private static extern Int32 McpWriteMemory(MemoryType type, UInt32 start, [In] byte[] data, UInt32 length);
	/// <summary>Hash of the raw PPU frame buffer; changes whenever the picture changes. 0 when no game runs.</summary>
	[DllImport(DllPath)] public static extern UInt64 McpGetFrameHash();

	/// <summary>One end of the FC-LINK cable (layout of McpFcLinkConsole in McpApiWrapper.cpp).</summary>
	[StructLayout(LayoutKind.Sequential)]
	public struct FcLinkConsole
	{
		public Int64 Cycle;
		public UInt32 ProgramCounter;
		public byte Out;
		public byte InputLines;
		public byte Master;
		public byte Reserved;
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct FcLinkStatus
	{
		public Int32 Mode;
		public Int32 ConsoleCount;
		public Int64 StartOffset;
		public FcLinkConsole Console1;
		public FcLinkConsole Console2;
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct FcLinkEdge
	{
		public Int64 Cycle;
		public Int64 Out;
	}

	/// <summary>State of the FC-LINK cable; Mode 0 when the loaded game has none.</summary>
	[DllImport(DllPath)] public static extern void McpGetFcLinkStatus(out FcLinkStatus status);
	[DllImport(DllPath)] public static extern Int32 McpGetFcLinkTrace(UInt32 consoleNumber, [In, Out] FcLinkEdge[] edges, UInt32 maxCount);
	/// <summary>Reads the second NES console's CPU address space; -1 when there is no second console.</summary>
	[DllImport(DllPath)] public static extern Int32 McpReadSecondConsole(UInt32 start, UInt32 length, [In, Out] byte[] output);

	[DllImport(DllPath)] private static extern Int32 McpReadCpuMemory(MemoryType type, UInt32 start, UInt32 length, [In, Out] byte[] output);
	[DllImport(DllPath)] private static extern Int32 McpWriteCpuMemory(MemoryType type, UInt32 start, [In] byte[] data, UInt32 length);

	/// <summary>
	/// Reads a console memory buffer directly. CPU address spaces (NesMemory...) of the main CPU are read by mapping each address to the
	/// RAM/ROM behind it; null when the type or some address needs the debugger (registers, open bus, other CPUs).
	/// </summary>
	public static byte[]? TryRead(MemoryType type, uint start, int length)
	{
		byte[] buffer = new byte[length];
		int read = type.IsRelativeMemory() ? McpReadCpuMemory(type, start, (uint)length, buffer) : McpReadMemory(type, start, (uint)length, buffer);
		if(read < 0) {
			return null;
		}
		Array.Resize(ref buffer, read);
		return buffer;
	}

	/// <summary>Writes a console memory buffer directly (CPU address spaces: only where they map to RAM); false when the debugger is needed (palettes, registers, ROM...).</summary>
	public static bool TryWrite(MemoryType type, uint start, byte[] data)
	{
		return (type.IsRelativeMemory() ? McpWriteCpuMemory(type, start, data, (uint)data.Length) : McpWriteMemory(type, start, data, (uint)data.Length)) >= 0;
	}

	//Save states kept in memory by name (InteropDLL/McpApiWrapper.cpp)
	[DllImport(DllPath)] [return: MarshalAs(UnmanagedType.I1)] public static extern bool McpSaveStateSlot([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
	/// <summary>Like EmuApi.LoadStateFile, but returns false when the state is invalid or does not fit the loaded game.</summary>
	[DllImport(DllPath)] [return: MarshalAs(UnmanagedType.I1)] public static extern bool McpLoadStateFile([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
	[DllImport(DllPath)] [return: MarshalAs(UnmanagedType.I1)] public static extern bool McpLoadStateSlot([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
	/// <summary>Deletes a slot, or all of them when the name is empty. Returns how many were deleted.</summary>
	[DllImport(DllPath)] public static extern Int32 McpDeleteStateSlot([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
	[DllImport(DllPath)] private static extern Int32 McpListStateSlots([In, Out] byte[] buffer, Int32 maxSize);

	/// <summary>Names and sizes (bytes) of the in-memory save state slots.</summary>
	public static List<(string Name, long Size)> ListStateSlots()
	{
		byte[] buffer = new byte[64 * 1024];
		int length = McpListStateSlots(buffer, buffer.Length);
		List<(string, long)> slots = new();
		if(length > 0) {
			foreach(string line in System.Text.Encoding.UTF8.GetString(buffer, 0, length).Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
				string[] parts = line.Split('\t');
				if(parts.Length == 2 && long.TryParse(parts[1], out long size)) {
					slots.Add((parts[0], size));
				}
			}
		}
		return slots;
	}
}
