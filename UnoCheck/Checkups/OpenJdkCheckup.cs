using DotNetCheck.Models;
using DotNetCheck.Solutions;
using NuGet.Versioning;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Policy;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xamarin.Android.Tools;

namespace DotNetCheck.Checkups
{
	public class OpenJdkInfo
	{
		public OpenJdkInfo(string javaCFile, NuGetVersion version)
		{
			JavaC = new FileInfo(javaCFile);
			Version = version;
		}

		public FileInfo JavaC { get; set; }

		public DirectoryInfo Directory
			=> new DirectoryInfo(Path.Combine(JavaC.Directory.FullName, ".."));

		// Null when `javac -version` didn't give a version we could read.
		public NuGetVersion Version { get; set; }
	}

	public class OpenJdkCheckup : Models.Checkup
	{
		public NuGetVersion Version
			=> Extensions.ParseVersion(Manifest?.Check?.OpenJdk?.CompatVersion, new NuGetVersion("1.8.0-25"));

		public bool RequireExact
			=> Manifest?.Check?.OpenJdk?.RequireExact ?? false;

		internal string Requirement
			=> RequireExact ? $"OpenJDK {Version}" : $"OpenJDK {Version} or later";

		const string LinuxInstallUrl = "https://learn.microsoft.com/en-us/java/openjdk/install#install-on-ubuntu";

		public string MajorVersion
		{
			get
			{
				var versionString = Manifest?.Check?.OpenJdk?.Version;
				if (!string.IsNullOrEmpty(versionString) && System.Version.TryParse(versionString, out var version))
				{
					return version.Major.ToString();
				}
				return "17";
			}
		}

		public override string Id => "openjdk";

		public override string Title => $"OpenJDK {Version}";

		static string PlatformJavaCExtension => Util.IsWindows ? ".exe" : string.Empty;

		public override bool IsPlatformSupported(Platform platform)
			=> platform == Platform.OSX || platform == Platform.Windows || platform == Platform.Linux;

		public override bool ShouldExamine(SharedState history)
			=> Manifest?.Check?.OpenJdk != null;

		public override TargetPlatform GetApplicableTargets(Manifest.Manifest manifest) => TargetPlatform.Android;

		public override Task<DiagnosticResult> Examine(SharedState history)
		{
			var inAppContainer = AppContainer.IsCurrentProcess;
			var found = WithLastResortsIfNeeded(FindJdks(inAppContainer).ToList(), LastResorts(inAppContainer).ToArray())
				.GroupBy(j => j.Directory.FullName)
				.Select(g => g.First())
				.ToList();

			foreach (var unreadable in found.Where(j => j.Version is null))
				ReportStatus($"{unreadable.JavaC.FullName} (version not recognized)", null);

			var jdks = found
				.Where(j => j.Version is not null)
				.OrderBy(s => s.Version);

			var ok = false;

			foreach (var jdk in jdks)
			{
				if (IsCompatible(jdk))
				{
					ok = true;
					ReportStatus($"{jdk.Version} ({jdk.Directory})", Status.Ok);
					history.SetEnvironmentVariable("JAVA_HOME", jdk.Directory.FullName);

					// Try and set the global env var on windows if it's not set
					if (Util.IsWindows && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("JAVA_HOME")))
					{
						try
						{
							Environment.SetEnvironmentVariable("JAVA_HOME", jdk.Directory.FullName, EnvironmentVariableTarget.Machine);
							ReportStatus($"Set Environment Variable: JAVA_HOME={jdk.Directory.FullName}", Status.Ok);
						}
						catch { }
					}
				}
				else
					ReportStatus($"{jdk.Version} ({jdk.Directory.FullName})", null);
			}

            // Setup the latest LATEST_JAVA_HOME
            if (jdks.Any())
            {
                var latest = jdks.Last();
                history.SetEnvironmentVariable("LATEST_JAVA_HOME", latest.Directory.FullName);
            }

            if (ok)
				return Task.FromResult(DiagnosticResult.Ok(this));

			return Task.FromResult(ResultWhenNoneFits(found, inAppContainer));
		}

		// A sandboxed search skipped the PATH and the Android SDK's JDK setting, so it offers no install. It stays an error:
		// a warning would let the Android SDK check run, and that one searches the PATH.
		internal DiagnosticResult ResultWhenNoneFits(IEnumerable<OpenJdkInfo> found, bool inAppContainer)
		{
			if (!inAppContainer)
				return NoCompatibleJdkResult(found);

			var message = $"No compatible OpenJDK {MajorVersion} was found in the known locations, the Microsoft installer's record or JAVA_HOME. {SandboxedSearchNote}";
			ReportStatus(message, Status.Error);
			return new DiagnosticResult(Status.Error, this, message);
		}

		internal bool IsCompatible(OpenJdkInfo jdk)
			=> jdk.Version is not null
				&& (jdk.JavaC.FullName.Contains("microsoft", StringComparison.OrdinalIgnoreCase) || jdk.JavaC.FullName.Contains("openjdk", StringComparison.OrdinalIgnoreCase))
				&& jdk.Version.IsCompatible(Version, RequireExact ? Version : null);

		internal const string SandboxedSearchNote = "Running sandboxed, the PATH and the Android SDK's JDK setting were not searched, so a JDK installed only there is not seen.";

		// In an AppContainer only the known locations are searched.
		internal IReadOnlyList<Func<IReadOnlyCollection<OpenJdkInfo>, IEnumerable<OpenJdkInfo>>> LastResorts(bool inAppContainer)
			=> inAppContainer ? [] : [FindAndroidSdkJdks, FindPathJdks];

		// Tried in order, and only while no compatible JDK has been found.
		internal IReadOnlyCollection<OpenJdkInfo> WithLastResortsIfNeeded(
			IReadOnlyCollection<OpenJdkInfo> known,
			params Func<IReadOnlyCollection<OpenJdkInfo>, IEnumerable<OpenJdkInfo>>[] lastResorts)
		{
			var found = known;

			foreach (var lastResort in lastResorts)
			{
				if (found.Any(IsCompatible))
					break;

				found = found.Concat(lastResort(found)).ToList();
			}

			return found;
		}

		// AndroidSdkInfo searches every PATH folder for adb and java before it answers.
		internal IEnumerable<OpenJdkInfo> FindAndroidSdkJdks(IReadOnlyCollection<OpenJdkInfo> known)
		{
			var paths = new List<OpenJdkInfo>(known);

			try
			{
				var xamSdkInfo = new AndroidSdkInfo((traceLevel, msg) => Util.Log(msg), null, null, null);

				if (!string.IsNullOrEmpty(xamSdkInfo.JavaSdkPath))
					SearchDirectoryForJdks(paths, xamSdkInfo.JavaSdkPath);
			}
			catch (Exception ex)
			{
				Util.Exception(ex);
			}

			return paths.Skip(known.Count);
		}

		internal static IEnumerable<string> JavaPathEntries(string pathValue)
			=> (pathValue ?? string.Empty)
				.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
				.Where(entry => entry.Contains("java", StringComparison.OrdinalIgnoreCase) || entry.Contains("jdk", StringComparison.OrdinalIgnoreCase));

		// Seeded with the known JDKs, so a javac already found is not run a second time.
		internal IEnumerable<OpenJdkInfo> FindPathJdks(IReadOnlyCollection<OpenJdkInfo> known)
		{
			var paths = new List<OpenJdkInfo>(known);

			foreach (var envPath in JavaPathEntries(Environment.GetEnvironmentVariable("PATH")))
				SearchDirectoryForJdks(paths, envPath, true);

			return paths.Skip(known.Count);
		}

		// OpenJDK is only reported missing when no javac was found at all. Otherwise the message names what was found,
		// and goes on the result too, so --json reports it instead of falling back to the suggestion.
		internal DiagnosticResult NoCompatibleJdkResult(IEnumerable<OpenJdkInfo> found)
		{
			var message = FormatIncompatibleMessage(Requirement, found);

			if (message is not null)
				ReportStatus(message, Status.Error);

			if (Util.IsLinux)
			{
				var description = message is null
					? $"OpenJDK {MajorVersion} is missing, follow the installation instructions here: {LinuxInstallUrl}"
					: $"Follow the installation instructions here: {LinuxInstallUrl}";

				return new DiagnosticResult(Status.Error, this, message,
					new Suggestion($"Install OpenJDK{MajorVersion}", description));
			}
			else
			{
				var url = Manifest?.Check?.OpenJdk?.Url;
				return new DiagnosticResult(Status.Error, this, message,
					new Suggestion($"Install OpenJDK{MajorVersion}",
						new BootsSolution(url, $"Download and Install Microsoft OpenJDK {MajorVersion}")));
			}
		}

		internal static string FormatIncompatibleMessage(string requirement, IEnumerable<OpenJdkInfo> found)
		{
			var names = (found ?? Enumerable.Empty<OpenJdkInfo>())
				.Select(j => j.Version is null
					? $"{j.JavaC.FullName} (version not recognized)"
					: $"{j.Version} ({j.Directory.FullName})")
				.ToList();

			if (names.Count == 0)
				return null;

			return $"{requirement} is required, but none of the JDKs found is compatible: {string.Join(", ", names)}.";
		}

		IEnumerable<OpenJdkInfo> FindJdks(bool inAppContainer)
		{
			var paths = new List<OpenJdkInfo>();

			if (Util.IsWindows)
			{
				SearchDirectoryForJdks(paths,
					Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Android", "Jdk"), true);

				var pfmsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft");

				try
				{
					if (Directory.Exists(pfmsDir))
					{
						var msJdkDirs = Directory.EnumerateDirectories(pfmsDir, "jdk-*", SearchOption.TopDirectoryOnly);
						foreach (var msJdkDir in msJdkDirs)
							SearchDirectoryForJdks(paths, msJdkDir, false);
					}
				}
				catch (Exception ex)
				{
					Util.Exception(ex);
				}

				SearchDirectoryForJdks(paths,
					Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft", "Jdk"), true);

				// Only in an AppContainer, which is never elevated: elsewhere a recorded folder a standard user can write
				// would have its javac run by an elevated uno-check.
				if (inAppContainer)
				{
					foreach (var folder in InstalledMicrosoftJdkFolders())
						AddJavaCIn(paths, folder);
				}
			}
			else if (Util.IsMac)
			{
				var msJdkDir = Path.Combine("/Library", "Java", "JavaVirtualMachines", $"microsoft-{MajorVersion}.jdk", "Contents", "Home");
				SearchDirectoryForJdks(paths, msJdkDir, true);

				var msDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Developer", "Xamarin", "jdk");
				SearchDirectoryForJdks(paths, msDir, true);

				// /Library/Java/JavaVirtualMachines/
				try
				{
					var javaVmDir = Path.Combine("Library", "Java", "JavaVirtualMachines");

					if (Directory.Exists(javaVmDir))
					{
						var javaVmJdkDirs = Directory.EnumerateDirectories(javaVmDir, "*.jdk", SearchOption.TopDirectoryOnly);
						foreach (var javaVmJdkDir in javaVmJdkDirs)
							SearchDirectoryForJdks(paths, javaVmDir, true);

						javaVmJdkDirs = Directory.EnumerateDirectories(javaVmDir, "jdk-*", SearchOption.TopDirectoryOnly);
						foreach (var javaVmJdkDir in javaVmJdkDirs)
							SearchDirectoryForJdks(paths, javaVmDir, true);
					}
				}
				catch (Exception ex)
				{
					Util.Exception(ex);
				}
			}

			SearchDirectoryForJdks(paths, Environment.GetEnvironmentVariable("JAVA_HOME") ?? string.Empty, true);
			SearchDirectoryForJdks(paths, Environment.GetEnvironmentVariable("JDK_HOME") ?? string.Empty, true);

			if (Util.IsLinux)
			{
				var r = ShellProcessRunner.Run("whereis", "-b javac");

				if (
					r.Success
					&& r.StandardOutput.Count > 0
					&& r.StandardOutput[0].Split(" ").Skip(1).FirstOrDefault() is { } javacBinPath)
				{
					var readlinkResult = ShellProcessRunner.Run("readlink", "-f " + javacBinPath);

					if (
						readlinkResult.Success
						&& r.StandardOutput.Count > 0)
					{
						paths.Add(GetJavaJdkInfo(readlinkResult.StandardOutput[0]));
					}
				}
			}

			return paths
				.GroupBy(i => i.JavaC.FullName)
				.Select(g => g.First());
		}

		// The Microsoft OpenJDK installer records each JDK's folder here, a custom one too.
		const string MicrosoftJdkKey = @"SOFTWARE\Microsoft\JDK";

#pragma warning disable CA1416 // Windows only: reached from FindJdks alone, after its Util.IsWindows guard
		static IEnumerable<string> InstalledMicrosoftJdkFolders()
		{
			try
			{
				using var machine = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64);
				using var jdks = machine.OpenSubKey(MicrosoftJdkKey);
				if (jdks is null)
					return [];

				return MicrosoftJdkInstallFolders(jdks.GetSubKeyNames(), version => ReadMsiPath(jdks, version)).ToList();
			}
			catch (Exception ex)
			{
				Util.Exception(ex);
				return [];
			}
		}

		static string ReadMsiPath(Microsoft.Win32.RegistryKey jdks, string version)
		{
			using var msi = jdks.OpenSubKey(version + @"\hotspot\MSI");
			return msi?.GetValue("Path") as string;
		}
#pragma warning restore CA1416

		// One file, not a search of the folder: a folder the sandbox may not read must not fail the check.
		void AddJavaCIn(IList<OpenJdkInfo> found, string jdkFolder)
		{
			try
			{
				var javac = Path.Combine(jdkFolder, "bin", $"javac{PlatformJavaCExtension}");
				if (File.Exists(javac) && !found.Any(jdk => jdk.JavaC.FullName.Equals(javac, StringComparison.OrdinalIgnoreCase)))
					found.Add(GetJavaJdkInfo(javac));
			}
			catch (Exception ex)
			{
				Util.Exception(ex);
			}
		}

		/// <summary>The install folders the Microsoft OpenJDK installer recorded, one per version that has one.</summary>
		/// <param name="versions">The versions under <c>HKLM\SOFTWARE\Microsoft\JDK</c>.</param>
		/// <param name="msiPathOf">Reads a version's <c>hotspot\MSI</c> <c>Path</c> value.</param>
		/// <returns>The folders, in the order of <paramref name="versions"/>.</returns>
		internal static IEnumerable<string> MicrosoftJdkInstallFolders(IEnumerable<string> versions, Func<string, string> msiPathOf)
			=> versions.Select(msiPathOf).Where(path => !string.IsNullOrWhiteSpace(path));

		void SearchDirectoryForJdks(IList<OpenJdkInfo> found, string directory, bool recursive = true)
		{
			if (string.IsNullOrEmpty(directory))
				return;

			var dir = new DirectoryInfo(directory);

			if (dir.Exists)
			{
				var files = dir.EnumerateFileSystemInfos($"javac{PlatformJavaCExtension}", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);

				foreach (var file in files)
				{
					if (!found.Any(f => f.JavaC.FullName.Equals(file.FullName)))
						found.Add(GetJavaJdkInfo(file.FullName));
				}
			}
		}

		static readonly Regex rxJavaCVersion = new Regex("[0-9\\.\\-_]+", RegexOptions.Singleline);

		// Captures the first four numeric parts of a longer version, e.g. 17.0.21.0 in 17.0.21.0.2.
		static readonly Regex rxExtraVersionParts = new Regex("^([0-9]+(?:\\.[0-9]+){3})(?:\\.[0-9]+)+");

		// A javac whose version can't be read is kept, with no version, so it's reported rather than dropped.
		static OpenJdkInfo GetJavaJdkInfo(string javacFilename)
		{
			var r = ShellProcessRunner.Run(javacFilename, "-version");

			TryParseJavaCVersion(r.GetOutput(), out var version);

			return new OpenJdkInfo(javacFilename, version);
		}

		internal static bool TryParseJavaCVersion(string javacOutput, out NuGetVersion version)
		{
			var v = rxJavaCVersion.Match(javacOutput ?? string.Empty).Value;

			// NuGetVersion takes at most four numeric parts, but Microsoft OpenJDK builds can report five (17.0.21.0.2).
			// The first four are enough to compare against the manifest, and the full string is kept for display.
			var trimmed = rxExtraVersionParts.Replace(v, "$1");

			if (!string.IsNullOrEmpty(trimmed) && NuGetVersion.TryParse(trimmed, out var parsed))
			{
				version = trimmed == v
					? parsed
					: new NuGetVersion(parsed.Version, parsed.ReleaseLabels, parsed.Metadata, v);
				return true;
			}

			version = null;
			return false;
		}
	}
}
