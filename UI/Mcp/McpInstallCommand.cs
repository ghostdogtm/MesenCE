using Microsoft.Win32.SafeHandles;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Mesen.Mcp;

/// <summary>Console wrapper of "Mesen.exe --mcp-install": Mesen is a GUI-subsystem program, so it has to attach to the console of the shell that started it.</summary>
public static class McpInstallCommand
{
	private const uint GenericWrite = 0x40000000;
	private const uint FileShareReadWrite = 3;
	private const uint OpenExisting = 3;

	[DllImport("kernel32.dll")] private static extern bool AttachConsole(int processId);
	[DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int handle);
	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern SafeFileHandle CreateFileW(string fileName, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

	public static int Run(string[] args, string defaultDir, string exePath)
	{
		TextWriter output = Console.Out;
		TextWriter error = Console.Error;
		StreamWriter? console = null;

		if(OperatingSystem.IsWindows()) {
			//When stdout is redirected (a pipe or a file) the normal writers are used. Otherwise attach to the
			//console of the parent shell and write to its screen buffer.
			IntPtr stdOut = GetStdHandle(-11);
			if(stdOut == IntPtr.Zero || stdOut == new IntPtr(-1)) {
				AttachConsole(-1);
				SafeFileHandle handle = CreateFileW("CONOUT$", GenericWrite, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
				if(!handle.IsInvalid) {
					console = new StreamWriter(new FileStream(handle, FileAccess.Write, 1, false), new UTF8Encoding(false)) { AutoFlush = true };
					output = console;
					error = console;
				}
			}
		}

		try {
			return McpInstall.Run(args, defaultDir, exePath, output, error);
		} finally {
			console?.Flush();
		}
	}
}
