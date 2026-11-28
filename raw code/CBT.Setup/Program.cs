using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace CBT.Setup;

internal static class Program
{
	private sealed record SetupInfo(string App, string DisplayName, string ExeName, string InstallDir, string Version, string Publisher);

	private static SetupInfo Info;

	private static bool Silent;

	private const uint MB_YESNO = 4u;

	private const uint MB_ICONERROR = 16u;

	private const uint MB_ICONQUESTION = 32u;

	private const uint MB_ICONINFORMATION = 64u;

	private const uint MB_SETFOREGROUND = 65536u;

	private const int IDYES = 6;

	private static string UninstallKey => "Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\AlfaCentauri." + Info.App;

	[STAThread]
	private static int Main(string[] args)
	{
		Silent = args.Any((string a) => a.Equals("/S", StringComparison.OrdinalIgnoreCase));
		try
		{
			Info = ReadInfo();
			return args.Any((string a) => a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase)) ? Uninstall() : Install();
		}
		catch (Exception ex)
		{
			Show("Pemasangan gagal:\n\n" + ex.Message, 16u);
			return 1;
		}
	}

	private static int Install()
	{
		string installDir = Info.InstallDir;
		if (!Ask($"Pasang {Info.DisplayName} versi {Info.Version}?\n\nFolder: {installDir}\n\n" + "Pintasan akan dibuat di Desktop dan Start Menu."))
		{
			return 2;
		}
		if (!CloseRunningApp(installDir))
		{
			return 3;
		}
		Directory.CreateDirectory(installDir);
		using (Stream stream = Resource("payload.zip"))
		{
			using ZipArchive zipArchive = new ZipArchive(stream, ZipArchiveMode.Read);
			string value = Path.GetFullPath(installDir) + Path.DirectorySeparatorChar;
			foreach (ZipArchiveEntry entry in zipArchive.Entries)
			{
				string fullPath = Path.GetFullPath(Path.Combine(installDir, entry.FullName));
				if (fullPath.StartsWith(value, StringComparison.OrdinalIgnoreCase))
				{
					if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
					{
						Directory.CreateDirectory(fullPath);
						continue;
					}
					Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
					entry.ExtractToFile(fullPath, overwrite: true);
				}
			}
		}
		File.Copy(Environment.ProcessPath, Path.Combine(installDir, "uninstall.exe"), overwrite: true);
		string text = Path.Combine(installDir, Info.ExeName);
		CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Info.DisplayName + ".lnk"), text, installDir);
		CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Info.DisplayName + ".lnk"), text, installDir);
		RegisterUninstall(installDir, text);
		if (Silent)
		{
			return 0;
		}
		if (Ask(Info.DisplayName + " versi " + Info.Version + " sudah terpasang.\n\nBuka sekarang?"))
		{
			Process.Start(new ProcessStartInfo(text)
			{
				WorkingDirectory = installDir,
				UseShellExecute = true
			});
		}
		return 0;
	}

	private static bool CloseRunningApp(string dir)
	{
		List<Process> list = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Info.ExeName)).Where((Process p) =>
		{
			try
			{
				ProcessModule? mainModule = p.MainModule;
				return mainModule != null && mainModule.FileName?.StartsWith(dir, StringComparison.OrdinalIgnoreCase) == true;
			}
			catch
			{
				return false;
			}
		}).ToList();
		if (list.Count == 0)
		{
			return true;
		}
		if (!Ask(Info.DisplayName + " sedang terbuka dan akan ditutup untuk dipasang ulang. Lanjutkan?"))
		{
			return false;
		}
		foreach (Process item in list)
		{
			try
			{
				item.Kill(entireProcessTree: true);
				item.WaitForExit(5000);
			}
			catch
			{
			}
		}
		return true;
	}

	private static int Uninstall()
	{
		string directoryName = Path.GetDirectoryName(Environment.ProcessPath);
		if (!Ask("Hapus " + Info.DisplayName + " dari komputer ini?"))
		{
			return 2;
		}
		if (!CloseRunningApp(directoryName))
		{
			return 3;
		}
		TryDelete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Info.DisplayName + ".lnk"));
		TryDelete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Info.DisplayName + ".lnk"));
		Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
		string fullPath = Path.GetFullPath(Environment.ProcessPath);
		foreach (string item in Directory.EnumerateFiles(directoryName, "*", SearchOption.AllDirectories).ToList())
		{
			if (!string.Equals(Path.GetFullPath(item), fullPath, StringComparison.OrdinalIgnoreCase))
			{
				TryDelete(item);
			}
		}
		foreach (string item2 in Directory.EnumerateDirectories(directoryName).ToList())
		{
			try
			{
				Directory.Delete(item2, recursive: true);
			}
			catch
			{
			}
		}
		string systemDirectory = Environment.SystemDirectory;
		string text = Path.Combine(Path.GetTempPath(), $"alcent-uninstall-{Guid.NewGuid():N}.cmd");
		InlineArray8<string> buffer = default;
		buffer[0] = "@echo off";
		buffer[1] = "set n=0";
		buffer[2] = ":loop";
		buffer[3] = "\"" + Path.Combine(systemDirectory, "ping.exe") + "\" -n 2 127.0.0.1 >nul";
		buffer[4] = "del /F /Q \"" + fullPath + "\" >nul 2>&1";
		buffer[5] = "rmdir /S /Q \"" + directoryName + "\" >nul 2>&1";
		buffer[6] = "if exist \"" + directoryName + "\" (set /a n+=1 & if %n% LSS 30 goto loop)";
		buffer[7] = "(goto) 2>nul & del \"%~f0\"";
		File.WriteAllText(text, string.Join("\r\n", (ReadOnlySpan<string?>)buffer) + "\r\n");
		Process.Start(new ProcessStartInfo
		{
			FileName = Path.Combine(systemDirectory, "cmd.exe"),
			Arguments = "/c \"" + text + "\"",
			CreateNoWindow = true,
			UseShellExecute = false,
			WorkingDirectory = Path.GetTempPath()
		});
		Show(Info.DisplayName + " sudah dihapus.", 64u);
		return 0;
	}

	private static void RegisterUninstall(string dir, string exe)
	{
		using RegistryKey registryKey = Registry.CurrentUser.CreateSubKey(UninstallKey);
		registryKey.SetValue("DisplayName", Info.DisplayName);
		registryKey.SetValue("DisplayVersion", Info.Version);
		registryKey.SetValue("Publisher", Info.Publisher);
		registryKey.SetValue("InstallLocation", dir);
		registryKey.SetValue("DisplayIcon", exe);
		registryKey.SetValue("UninstallString", "\"" + Path.Combine(dir, "uninstall.exe") + "\" /uninstall");
		registryKey.SetValue("QuietUninstallString", "\"" + Path.Combine(dir, "uninstall.exe") + "\" /uninstall /S");
		registryKey.SetValue("NoModify", 1, RegistryValueKind.DWord);
		registryKey.SetValue("NoRepair", 1, RegistryValueKind.DWord);
		try
		{
			long num = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum((FileInfo f) => f.Length) / 1024;
			registryKey.SetValue("EstimatedSize", (int)num, RegistryValueKind.DWord);
		}
		catch
		{
		}
	}

	private static void CreateShortcut(string lnkPath, string target, string workingDir)
	{
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(lnkPath));
			dynamic val = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell tidak tersedia"));
			dynamic val2 = val.CreateShortcut(lnkPath);
			val2.TargetPath = target;
			val2.WorkingDirectory = workingDir;
			val2.IconLocation = target + ",0";
			val2.Description = Info.DisplayName;
			val2.Save();
			Marshal.FinalReleaseComObject(val2);
			Marshal.FinalReleaseComObject(val);
		}
		catch
		{
		}
	}

	private static SetupInfo ReadInfo()
	{
		using Stream utf8Json = Resource("setup.json");
		return JsonSerializer.Deserialize<SetupInfo>(utf8Json, new JsonSerializerOptions
		{
			PropertyNameCaseInsensitive = true
		}) ?? throw new InvalidDataException("setup.json kosong.");
	}

	private static Stream Resource(string name)
	{
		return Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new InvalidDataException("Installer rusak: " + name + " tidak ditemukan.");
	}

	private static void TryDelete(string path)
	{
		try
		{
			File.Delete(path);
		}
		catch
		{
		}
	}

	private static bool Ask(string text)
	{
		if (!Silent)
		{
			return Show(text, 36u) == 6;
		}
		return true;
	}

	private static int Show(string text, uint flags)
	{
		if (!Silent)
		{
			return MessageBoxW(IntPtr.Zero, text, (Info?.DisplayName ?? "Alfa Centauri") + " — Pemasangan", flags | 0x10000);
		}
		return 6;
	}

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern int MessageBoxW(nint hWnd, string text, string caption, uint type);
}
