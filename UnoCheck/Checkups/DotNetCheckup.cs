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

				// The native Program Files: a 32-bit process is given the x86 one, which the installer does not write to
				var programFiles = Environment.GetEnvironmentVariable("ProgramW6432")
					?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

				if (ManualInstallSuggestion(str, dn.DotNetSdkLocation.FullName, Util.Platform, Util.CI, programFiles) is { } manualInstall)
					return new DiagnosticResult(Status.Error, this, $".NET SDK {str} not installed in {dn.DotNetSdkLocation.FullName}.", manualInstall);

				var remedies = new List<Solution>();

				if (Util.CI || Util.IsLinux)
				{
					remedies.AddRange(missingSdks
						.Select(ms => new DotNetSdkScriptInstallSolution(ms.Version, history)));
				}
				else
				{
					remedies.AddRange(missingSdks
						.Where(ms => !ms.Url.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
						.Select(ms => new BootsSolution(ms.Url, ".NET SDK " + ms.Version) as Solution));

					remedies.AddRange(missingSdks
						.Where(ms => ms.Url.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
						.Select(ms => new MsInstallerSolution(ms.Url, ".NET SDK " + ms.Version)));
				}

				return new DiagnosticResult(Status.Error, this, $".NET SDK {str} not installed.",
							new Suggestion($"Download .NET SDK {str}",
							remedies.ToArray()));
			}

			return selection.Warnings.Count > 0
				? new DiagnosticResult(Status.Warning, this, string.Join(" ", selection.Warnings))
				: new DiagnosticResult(Status.Ok, this);
		}

		const string InstallScriptDocs = "https://learn.microsoft.com/dotnet/core/tools/dotnet-install-script";

		static readonly char[] Separators = { '\\', '/' };

		/// <summary>
		/// The one folder the platform's installer (the macOS package, the Windows installer) writes to. Null where
		/// the fix is the install script (Linux and CI), which installs into the examined root.
		/// </summary>
		internal static string InstallerRoot(Platform platform, bool ci, string programFiles)
			=> ci ? null : platform switch
			{
				Platform.OSX => "/usr/local/share/dotnet",
				Platform.Windows when !string.IsNullOrEmpty(programFiles) => programFiles.TrimEnd(Separators) + @"\dotnet",
				_ => null,
			};

		/// <summary>
		/// What to tell the user when the installer cannot put the missing SDKs into the examined root (a per-user
		/// ~/.dotnet, a DOTNET_ROOT set by the caller, another architecture's root): running it would report success
		/// and the next check would still find them missing. Null when the installer writes to the examined root.
		/// </summary>
		internal static Suggestion ManualInstallSuggestion(string sdks, string examinedRoot, Platform platform, bool ci, string programFiles)
		{
			var installerRoot = InstallerRoot(platform, ci, programFiles);

			// ponytail: compares the paths as text, without case. A Windows 8.3 short name or a link to the
			// installer's folder is reported as another root; resolve both if that shows up in the field.
			if (installerRoot is null
				|| string.Equals(examinedRoot?.TrimEnd(Separators), installerRoot, StringComparison.OrdinalIgnoreCase))
			{
				return null;
			}

			var root = Spectre.Console.Markup.Escape(examinedRoot ?? string.Empty);
			var installer = Spectre.Console.Markup.Escape(installerRoot);

			return new Suggestion($"Install .NET SDK {sdks} into {root}",
				$"uno-check can only install the .NET SDK into {installer}, and this run uses the .NET in {root}. "
				+ $"Install it there with the dotnet-install script ({InstallScriptDocs}): give it that folder as the "
				+ "install directory, and the architecture of the .NET already in it. "
				+ $"Or use the .NET in {installer}: put it first on PATH, clear DOTNET_ROOT, and do not pass --dotnet. "
				+ "Then run uno-check again.");
		}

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
