using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace Mesen.Utilities;

class DependencyHelper
{
	public static void ExtractNativeDependencies(string dest)
	{
		using(Stream? depStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Mesen.Dependencies.zip")) {
			if(depStream == null) {
				throw new Exception("Missing dependencies.zip");
			}

#if DEBUG
			try {
				//In builds done via VS (without the "OptimizeUi" flag), the core is not embedded in the .exe (to improve build performance)
				//Copy it directly from the bin folder to the home folder
				string[] extensions = new string[] { ".dll", ".so", "dylib" };
				foreach(string ext in extensions) {
					string src = Path.Join(Program.OriginalFolder, "MesenCore" + ext);
					if(File.Exists(src)) {
						File.Copy(src, Path.Join(dest, "MesenCore" + ext), true);
					}
				}
			} catch { }
#endif

			using ZipArchive zip = new(depStream);
			foreach(ZipArchiveEntry entry in zip.Entries) {
				try {
					if(entry.FullName.StartsWith("Internal")) {
						continue;
					}

					string path = Path.Combine(dest, entry.FullName);
					entry.ExternalAttributes = 0;
					if(File.Exists(path)) {
						if(Path.GetExtension(path)?.ToLower() == ".bin") {
							//Don't overwrite BS-X bin files if they already exist on the disk
							continue;
						}

						FileInfo fileInfo = new(path);
						if(fileInfo.LastWriteTime != entry.LastWriteTime || fileInfo.Length != entry.Length) {
							ExtractFile(entry, path);
						}
					} else {
						string? folderName = Path.GetDirectoryName(path);
						if(folderName != null && !Directory.Exists(folderName)) {
							//Create any missing directory (e.g Satellaview)
							Directory.CreateDirectory(folderName);
						}
						ExtractFile(entry, path);
					}
				} catch {

				}
			}
		}
	}

	private static void ExtractFile(ZipArchiveEntry entry, string path)
	{
		//Extract to a temporary file and then replace the original, instead of overwriting it in place.
		//macOS caches the code signature of a loaded library per file (inode): overwriting a .dylib in place makes the
		//OS kill every process that loads it afterwards ("Code Signature Invalid"). This also prevents another instance
		//that is starting at the same time from loading a partially written file.
		string tmpPath = path + "." + Environment.ProcessId + ".tmp";
		try {
			entry.ExtractToFile(tmpPath, true);
			File.Move(tmpPath, path, true);
		} finally {
			File.Delete(tmpPath);
		}
	}

	public static string? GetFileContent(string filename)
	{
		using Stream? depStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Mesen.Dependencies.zip");
		if(depStream != null) {
			using ZipArchive zip = new(depStream);
			foreach(ZipArchiveEntry entry in zip.Entries) {
				if(entry.Name == filename) {
					using Stream entryStream = entry.Open();
					using StreamReader reader = new StreamReader(entryStream);
					return reader.ReadToEnd();
				}
			}
		}
		return null;
	}
}
