using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DotNetCheck.DotNet;
using DotNetCheck.Models;
using DotNetCheck.Solutions;
using Newtonsoft.Json.Linq;
using NuGet.Versioning;

namespace DotNetCheck.Checkups
{
	public class DotNetCheckup : Checkup
	{
		public IEnumerable<Manifest.DotNetSdk> RequiredSdks
			=> Manifest?.Check?.DotNet?.Sdks;

		public override string Id => "dotnet";

		public override string Title => $".NET SDK";

		string SdkListToString()
			=> (RequiredSdks?.Any() ?? false) ? "(" + string.Join(", ", RequiredSdks.Select(s => s.Version)) + ")" : string.Empty;

		public override bool ShouldExamine(SharedState history)
			=> RequiredSdks?.Any() ?? false;

		public override async Task<DiagnosticResult> Examine(SharedState history)
		{
			var dn = new DotNetSdk(history);

			var missingDiagnosis = new DiagnosticResult(Status.Error, this, new Suggestion(".NET SDK not installed"));

			if (!dn.Exists)
				return missingDiagnosis;

			var sdks = (await dn.GetSdks()).ToList();

			var missingSdks = new List<Manifest.DotNetSdk>();
			var sentinelFiles = new List<string>();

			if (RequiredSdks?.Any() ?? false)
			{
				foreach (var rs in RequiredSdks)
				{
					var rsVersion = NuGetVersion.Parse(rs.Version);

					if (!sdks.Any(s => (rs.RequireExact && s.Version == rsVersion) || (!rs.RequireExact && s.Version >= rsVersion)))
						missingSdks.Add(rs);
				}
			}

			foreach (var sdk in sdks)
			{
				// See if the sdk is one of the required sdk's
				var requiredSdk = RequiredSdks.FirstOrDefault(rs => sdk.Version == NuGetVersion.Parse(rs.Version));

				if (requiredSdk != null)
				{
					if (requiredSdk.EnableWorkloadResolver)
					{
						var sentinelPath = Path.Combine(sdk.Directory.FullName, "EnableWorkloadResolver.sentinel");
						sentinelFiles.Add(sentinelPath);
					}

					ReportStatus($"{sdk.Version} - {sdk.Directory}", Status.Ok);
				}
				else
					ReportStatus($"{sdk.Version} - {sdk.Directory}", null);
			}

			var selection = await DotNetSdkSelector.ResolveAsync(history, dn, sdks, RequiredSdks.ToList());

			history.ContributeState(this, StateKey.DotNetSdkSelection, selection);

			// A request for the very SDK the manifest requires is met by the install below, so it is not an error yet
			var requestedVersion = history.TryGetState<string>(StateKey.EntryPoint, StateKey.DotNetSdkVersion, out var requested) ? requested : null;

			if (selection.Error is not null && !IsMetByInstalling(requestedVersion, missingSdks))
				return new DiagnosticResult(Status.Error, this, selection.Error);

			// The one SDK the workloads are checked and installed with
			if (selection.Sdk is { } bestSdk)
			{
				ReportStatus(DescribeSelection(selection), null);

				history.SetEnvironmentVariable("DOTNET_SDK", bestSdk.Directory.FullName);
				history.SetEnvironmentVariable("DOTNET_SDK_VERSION", bestSdk.Directory.Name);
			}

			// Add sentinel files that should be considered
			if (sentinelFiles.Any())
				history.ContributeState(this, "sentinel_files", sentinelFiles.ToArray());

			if (missingSdks.Any())
			{
				var str = SdkListToString();

				var remedies = InstallSolutionsFor(missingSdks, dn.DotNetSdkLocation?.FullName, Util.Platform, Util.CI,
					Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), history);

				return new DiagnosticResult(Status.Error, this, $".NET SDK {str} not installed.",
							new Suggestion($"Download .NET SDK {str}",
							remedies));
			}

			return selection.Warnings.Count > 0
				? new DiagnosticResult(Status.Warning, this, string.Join(" ", selection.Warnings))
				: new DiagnosticResult(Status.Ok, this);
		}

		/// <summary>
		/// The fixes that install <paramref name="missingSdks"/>: the install script, into the examined root, or the
		/// platform's own installer, as <see cref="InstallsWithScript"/> decides.
		/// </summary>
		internal static Solution[] InstallSolutionsFor(IReadOnlyCollection<Manifest.DotNetSdk> missingSdks, string examinedRoot,
			Platform platform, bool ci, string programFiles, SharedState history)
		{
			if (InstallsWithScript(examinedRoot, platform, ci, programFiles))
			{
				return missingSdks
					.Select(ms => new DotNetSdkScriptInstallSolution(ms.Version, history) as Solution)
					.ToArray();
			}

			var packages = missingSdks
				.Where(ms => !ms.Url.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
				.Select(ms => new BootsSolution(ms.Url, ".NET SDK " + ms.Version) as Solution);

			var installers = missingSdks
				.Where(ms => ms.Url.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
				.Select(ms => new MsInstallerSolution(ms.Url, ".NET SDK " + ms.Version) as Solution);

			return packages.Concat(installers).ToArray();
		}

		/// <summary>
		/// Whether the missing SDKs are installed with the install script rather than the platform's installer. The
		/// macOS package and the Windows installer only write to their own fixed root, so for any other examined root
		/// (a per-user ~/.dotnet, or a DOTNET_ROOT set by the caller) their install is never seen by the next check.
		/// A root for another processor architecture also keeps the installer: the script installs the machine's own
		/// architecture, which would put the wrong SDK and host into that root.
		/// </summary>
		internal static bool InstallsWithScript(string examinedRoot, Platform platform, bool ci, string programFiles)
			=> ci
				|| platform == Platform.Linux
				|| !(IsInstallerRoot(examinedRoot, platform, programFiles) || IsArchitectureRoot(examinedRoot, platform, programFiles));

		const string MacPackageRoot = "/usr/local/share/dotnet";

		static readonly string[] ArchitectureFolders = { "x64", "x86", "arm64" };

		static readonly char[] Separators = { '\\', '/' };

		static string InstallerRoot(Platform platform, string programFiles)
			=> platform switch
			{
				Platform.OSX => MacPackageRoot,
				Platform.Windows when !string.IsNullOrEmpty(programFiles) => programFiles.TrimEnd(Separators) + @"\dotnet",
				_ => null,
			};

		/// <summary>
		/// Whether <paramref name="root"/> is the folder the platform's installer writes to. Compared without case:
		/// both the Windows file system and the default macOS one ignore it.
		/// </summary>
		static bool IsInstallerRoot(string root, Platform platform, string programFiles)
			=> !string.IsNullOrEmpty(root)
				&& SamePath(root, InstallerRoot(platform, programFiles));

		/// <summary>
		/// Whether <paramref name="root"/> holds another architecture's install: an <c>x64</c>, <c>x86</c> or
		/// <c>arm64</c> folder inside the installer's root, or <c>dotnet</c> under <c>Program Files (x86)</c>.
		/// Paths are split on both separators so the answer does not depend on the host running it.
		/// </summary>
		static bool IsArchitectureRoot(string root, Platform platform, string programFiles)
		{
			if (string.IsNullOrEmpty(root))
			{
				return false;
			}

			var (parent, leaf) = SplitLast(root.TrimEnd(Separators));
			if (ArchitectureFolders.Contains(leaf, StringComparer.OrdinalIgnoreCase))
			{
				return SamePath(parent, InstallerRoot(platform, programFiles));
			}

			return platform == Platform.Windows
				&& string.Equals(leaf, "dotnet", StringComparison.OrdinalIgnoreCase)
				&& SplitLast(parent).Leaf.EndsWith("(x86)", StringComparison.OrdinalIgnoreCase);
		}

		static (string Parent, string Leaf) SplitLast(string path)
		{
			var index = path.LastIndexOfAny(Separators);
			return index < 0 ? (string.Empty, path) : (path.Substring(0, index), path.Substring(index + 1));
		}

		static bool SamePath(string path, string other)
			=> other is not null
				&& string.Equals(path.TrimEnd(Separators), other, StringComparison.OrdinalIgnoreCase);

		/// <summary>
		/// Whether the SDK that was requested is exactly one the fix installs. The remedies install the manifest's
		/// version and nothing newer, so only an equal version is met by it.
		/// </summary>
		internal static bool IsMetByInstalling(string requestedVersion, IEnumerable<Manifest.DotNetSdk> missingSdks)
			=> NuGetVersion.TryParse(requestedVersion?.Trim(), out var requested)
				&& missingSdks.Any(ms => NuGetVersion.TryParse(ms.Version, out var version) && version == requested);

		internal static string DescribeSelection(DotNetSdkSelection selection)
		{
			var origin = selection.Source switch
			{
				DotNetSdkSelectionSource.Requested => " as requested with --dotnet-sdk-version",
				DotNetSdkSelectionSource.GlobalJson or DotNetSdkSelectionSource.GlobalJsonSettings => $" as selected by {selection.GlobalJsonPath}",
				_ => string.Empty,
			};

			return $"Using .NET SDK {selection.Sdk.Directory.Name} to check and install workloads{origin}";
		}
	}
}
