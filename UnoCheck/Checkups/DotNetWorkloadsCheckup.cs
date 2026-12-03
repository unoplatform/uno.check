using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DotNetCheck.DotNet;
using DotNetCheck.Models;
using DotNetCheck.Solutions;
using NuGet.Frameworks;
using NuGet.Versioning;
using Spectre.Console;
using CheckStatus = DotNetCheck.Models.Status;

namespace DotNetCheck.Checkups
{
	public class DotNetWorkloadsCheckup
		: Checkup
	{
		private static readonly string[] HeartbeatFrames = ["|", "/", "-", "\\"];

		private bool _skipMaui = false;

        public DotNetWorkloadsCheckup() : base()
		{
			throw new Exception("Do not IOC this type directly");
		}

		public DotNetWorkloadsCheckup(SharedState sharedState, string sdkVersion, Manifest.DotNetWorkload[] requiredWorkloads, params string[] nugetPackageSources) : base()
		{
			var dotnet = new DotNetSdk(sharedState);

			SdkRoot = dotnet.DotNetSdkLocation.FullName;
			SdkVersion = sdkVersion;
			if (sharedState.TryGetState<TargetPlatform>(StateKey.EntryPoint, StateKey.TargetPlatforms, out var activeTargetPlatforms))
			{
				TargetPlatforms = activeTargetPlatforms;
			}

			if (sharedState.TryGetState<SkipInfo[]>(StateKey.EntryPoint, StateKey.Skips, out var skips))
			{
				_skipMaui = skips.Any(s => s.CheckupId == "maui");
			}

			if (sharedState.TryGetState<string[]>(StateKey.EntryPoint, StateKey.TargetFrameworks, out var targetFrameworks))
			{
				_webAssemblyTfmMajors = GetWebAssemblyTfmMajors(targetFrameworks);
			}

			RequiredWorkloads = requiredWorkloads.Where(FilterPlatform).ToArray();
			NuGetPackageSources = nugetPackageSources;
			_macCatalystTargetWarning = GetMacCatalystTargetWarning(requiredWorkloads, TargetPlatforms);
		}

		private readonly string _macCatalystTargetWarning;

		/// <summary>The .NET major versions of the <c>--tfm</c> WebAssembly targets; null without <c>--tfm</c>.</summary>
		private readonly IReadOnlyCollection<int> _webAssemblyTfmMajors;

		private bool FilterPlatform(Manifest.DotNetWorkload w)
		{
			var arch = Util.IsArm64 ? "arm64" : "x64";
			var targetPlatform = Util.Platform + "/" + arch;

			return (w.SupportedPlatforms?.Any(sp => sp == (sp.Contains("/") ? targetPlatform : Util.Platform.ToString())) ?? false)
				&& IsRequiredFor(w.Id, TargetPlatforms, _skipMaui, _webAssemblyTfmMajors);
		}

		/// <summary>
		/// Whether a manifest workload is needed for the selected targets. A workload id not listed
		/// here is never installed, whatever the manifest declares.
		/// </summary>
		/// <param name="webAssemblyTfmMajors">
		/// The .NET major versions of the <c>--tfm</c> WebAssembly targets (<see cref="GetWebAssemblyTfmMajors"/>).
		/// Null when they are unknown, which selects the toolchain for every earlier .NET.
		/// </param>
		internal static bool IsRequiredFor(string workloadId, TargetPlatform targetPlatforms, bool skipMaui, IReadOnlyCollection<int> webAssemblyTfmMajors = null)
		{
			switch (workloadId)
			{
				case "android" when targetPlatforms.HasFlag(TargetPlatform.Android):
				case "maui-android" when !skipMaui && targetPlatforms.HasFlag(TargetPlatform.Android):
				// The Uno 7 channel splits MAUI per platform, because the umbrella "maui" workload
				// also installs Mac Catalyst, which Uno 7 no longer targets.
				case "maui-ios" when !skipMaui && targetPlatforms.HasFlag(TargetPlatform.iOS):
				case "maui" when !skipMaui && (targetPlatforms.HasFlag(TargetPlatform.Android)
								|| targetPlatforms.HasFlag(TargetPlatform.iOS)
								|| targetPlatforms.HasFlag(TargetPlatform.macOS)):
				case "ios" when targetPlatforms.HasFlag(TargetPlatform.iOS):
				case "tvos" when targetPlatforms.HasFlag(TargetPlatform.tvOS):
				case "maccatalyst" when targetPlatforms.HasFlag(TargetPlatform.macOS):
				case "wasm-tools" when targetPlatforms.HasFlag(TargetPlatform.WebAssembly):
					return true;
				// The toolchain for an earlier .NET is large (a second Emscripten, about 1.4 GB), so with --tfm it's
				// installed only when a WebAssembly target uses that .NET version (issue #621).
				case { } when TryGetEarlierTfmWasmToolsMajor(workloadId, out var major):
					return targetPlatforms.HasFlag(TargetPlatform.WebAssembly)
						&& (webAssemblyTfmMajors is null || webAssemblyTfmMajors.Contains(major));
				default:
					return false;
			}
		}

		private const string EarlierTfmWasmToolsPrefix = "wasm-tools-net";

		/// <summary>
		/// Whether the workload is the WebAssembly toolchain for an earlier .NET, such as <c>wasm-tools-net10</c>,
		/// and that .NET's major version. <c>wasm-tools</c> builds only the SDK's own TFM, so a
		/// <c>net10.0-browserwasm</c> app built with the .NET 11 SDK fails with UNOWA0001 without
		/// <c>wasm-tools-net10</c> (issue #615).
		/// </summary>
		private static bool TryGetEarlierTfmWasmToolsMajor(string workloadId, out int major)
		{
			major = 0;

			return workloadId.StartsWith(EarlierTfmWasmToolsPrefix, StringComparison.Ordinal)
				&& int.TryParse(workloadId.Substring(EarlierTfmWasmToolsPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out major);
		}

		/// <summary>
		/// The .NET major versions the <c>--tfm</c> values use for WebAssembly: those of <c>browserwasm</c> target
		/// frameworks, and of target frameworks without a platform, which select every platform as in
		/// <see cref="Cli.CheckCommand.ParseTfmsToTargetPlatforms"/>. Null without <c>--tfm</c>, when they are unknown.
		/// </summary>
		internal static IReadOnlyCollection<int> GetWebAssemblyTfmMajors(IEnumerable<string> targetFrameworks)
		{
			var given = (targetFrameworks ?? []).Where(t => !string.IsNullOrWhiteSpace(t)).ToList();

			if (given.Count == 0)
				return null;

			var majors = new HashSet<int>();

			foreach (var targetFramework in given)
			{
				var framework = NuGetFramework.ParseFolder(targetFramework.Trim());

				if (framework.Framework != FrameworkConstants.FrameworkIdentifiers.NetCoreApp || framework.Version.Major < 5)
					continue;

				if (!framework.HasPlatform || string.Equals(framework.Platform, "browserwasm", StringComparison.OrdinalIgnoreCase))
					majors.Add(framework.Version.Major);
			}

			return majors;
		}

		/// <summary>
		/// The warning for an explicit macOS target (<c>--target macos</c> or a <c>-maccatalyst</c> TFM) when the
		/// manifest has no workload for it, as with pre-major: Uno Platform 7 removed the Mac Catalyst head.
		/// Null otherwise. Running without a target selects every platform, so it never warns.
		/// </summary>
		internal static string GetMacCatalystTargetWarning(IEnumerable<Manifest.DotNetWorkload> manifestWorkloads, TargetPlatform targetPlatforms)
		{
			if (targetPlatforms == TargetPlatform.All
				|| !targetPlatforms.HasFlag(TargetPlatform.macOS)
				|| manifestWorkloads.Any(w => IsRequiredFor(w.Id, TargetPlatform.macOS, skipMaui: false)))
			{
				return null;
			}

			return "This manifest installs no Mac Catalyst workload. "
				+ "Uno Platform 7 macOS apps use the desktop head: use --target desktop instead of --target macos.";
		}

		/// <summary>
		/// The status line for an installed workload. It names the workload, not its workload manifest,
		/// which <c>maui-android</c> and <c>maui-ios</c> share, and the installed workload that
		/// provides it when that is another one, such as <c>maui</c> for <c>maui-android</c>.
		/// </summary>
		internal static string FormatInstalledStatus(string workloadId, string providerId, string version, string sdkVersion)
			=> string.Equals(workloadId, providerId, StringComparison.OrdinalIgnoreCase)
				? $"{workloadId} ({version}/{sdkVersion}) is installed."
				: $"{workloadId} ({version}/{sdkVersion}) is installed as part of the {providerId} workload.";

		public readonly string SdkRoot;
		public readonly string SdkVersion;
		public readonly string[] NuGetPackageSources;
		public readonly Manifest.DotNetWorkload[] RequiredWorkloads;
		public readonly TargetPlatform TargetPlatforms;

		public override IEnumerable<CheckupDependency> DeclareDependencies(IEnumerable<string> checkupIds)
			=> new[] { new CheckupDependency("dotnet") };

		public override string Id => "dotnetworkloads-" + SdkVersion;

		public override string Title => $".NET SDK - Workloads ({SdkVersion})";

		internal static bool ShouldUseLiveSpinnerFor(bool verbose, bool ci, bool nonInteractive, bool outputRedirected, bool errorRedirected)
			=> !verbose
				&& !ci
				&& !nonInteractive
				&& !outputRedirected
				&& !errorRedirected;

		private static bool ShouldUseLiveSpinner()
			=> ShouldUseLiveSpinnerFor(Util.Verbose, Util.CI, Util.NonInteractive, Console.IsOutputRedirected, Console.IsErrorRedirected);

		private static string FormatElapsed(TimeSpan duration)
			=> $"{(int)duration.TotalHours:00}:{duration:mm\\:ss}";

		private static async Task RunWithHeartbeat(Solution solution, string operationName, CancellationToken cancellationToken, Func<CancellationToken, Task> operation)
		{
			var elapsed = Stopwatch.StartNew();

			if (ShouldUseLiveSpinner())
			{
				using var spinnerCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

				await AnsiConsole.Status()
					.Spinner(Spinner.Known.Dots)
					.StartAsync($"{operationName}... elapsed 00:00:00", async context =>
					{
						var spinnerTask = Task.Run(async () =>
						{
							while (!spinnerCancellation.IsCancellationRequested)
							{
								await Task.Delay(TimeSpan.FromSeconds(1), spinnerCancellation.Token);
								if (spinnerCancellation.IsCancellationRequested)
								{
									break;
								}

								context.Status($"{operationName}... elapsed {FormatElapsed(elapsed.Elapsed)}");
							}
						}, CancellationToken.None);

						try
						{
							await operation(cancellationToken);
						}
						finally
						{
							spinnerCancellation.Cancel();
							try
							{
								await spinnerTask;
							}
							catch (OperationCanceledException)
							{
							}
						}
					});

				return;
			}

			using var heartbeatCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

			var heartbeatTask = Task.Run(async () =>
			{
				var frameIndex = 0;
				while (!heartbeatCancellation.IsCancellationRequested)
				{
					await Task.Delay(TimeSpan.FromSeconds(10), heartbeatCancellation.Token);
					if (heartbeatCancellation.IsCancellationRequested)
					{
						break;
					}

					var frame = HeartbeatFrames[frameIndex++ % HeartbeatFrames.Length];
					solution.ReportStatus($"{frame} {operationName} is still running... elapsed {FormatElapsed(elapsed.Elapsed)}.");
				}
			}, CancellationToken.None);

			try
			{
				await operation(cancellationToken);
			}
			finally
			{
				heartbeatCancellation.Cancel();
				try
				{
					await heartbeatTask;
				}
				catch (OperationCanceledException)
				{
				}
			}
		}

		static bool wasForceRunAlready = false;

		/// <summary>
		/// The SDK to check and install workloads with, and whether it is an installed SDK to use exactly.
		/// The <c>dotnet</c> checkup records its selection; when it was skipped, the same selection is made here
		/// and recorded the same way, so that the SDK, its diagnostics and the fix arguments never depend on which
		/// checkups ran. Without any installed SDK to choose from, the manifest's version is the minimum to roll
		/// forward from.
		/// </summary>
		private async Task<(string Version, bool Exact, DotNetSdkSelection Selection)> ResolveSdkVersion(SharedState history)
		{
			if (history.TryGetEnvironmentVariable("DOTNET_SDK_VERSION", out var recorded))
			{
				// A re-examine after a fix keeps the diagnostics of this checkup's own selection, if it made one
				history.TryGetState<DotNetSdkSelection>(Id, StateKey.DotNetSdkSelection, out var own);

				return (recorded, true, own);
			}

			var dotnet = new DotNetSdk(history);

			if (dotnet.Exists)
			{
				var installed = (await dotnet.GetSdks()).ToList();
				var required = Manifest?.Check?.DotNet?.Sdks?.ToList();
				var selection = await DotNetSdkSelector.ResolveAsync(history, dotnet, installed, required);

				history.ContributeState(this, StateKey.DotNetSdkSelection, selection);

				if (selection.Sdk is { } sdk)
				{
					history.SetEnvironmentVariable("DOTNET_SDK", sdk.Directory.FullName);
					history.SetEnvironmentVariable("DOTNET_SDK_VERSION", sdk.Directory.Name);

					return (sdk.Directory.Name, true, selection);
				}

				return (SdkVersion, false, selection);
			}

			return (SdkVersion, false, null);
		}

		public override async Task<DiagnosticResult> Examine(SharedState history)
		{
			var (sdkVersion, exactSdkVersion, selection) = await ResolveSdkVersion(history);

			if (selection is not null)
			{
				foreach (var warning in selection.Warnings)
					ReportStatus(warning, CheckStatus.Warning);

				// An explicit request must not fall back to another SDK
				if (selection.Error is not null)
					return new DiagnosticResult(CheckStatus.Error, this, selection.Error);

				if (selection.Sdk is not null)
					ReportStatus(DotNetCheckup.DescribeSelection(selection), null);
			}

			var force = history.TryGetEnvironmentVariable("DOTNET_FORCE", out var forceDotNet)
				&& (forceDotNet?.Equals("true", StringComparison.OrdinalIgnoreCase) ?? false)
				&& !wasForceRunAlready;

			// Don't allow multiple force runs, just the first
			if (force)
				wasForceRunAlready = true;


			var validWorkloads = RequiredWorkloads
				.ToArray();

			// The check and the install must run under the same SDK: the install records land in that SDK's
			// feature band, which is the only one the check reads back.
			var manager = new DotNetWorkloadManager(SdkRoot, sdkVersion, exactSdkVersion, NuGetPackageSources);

			var missingWorkloads = new List<Manifest.DotNetWorkload>();
			var installedWorkloads = await manager.GetInstalledWorkloads();
			var availablePackageWorkloads = await manager.GetAvailableWorkloads();

			foreach (var rp in RequiredWorkloads)
			{
				var versionParts = rp.Version.Split("/", StringSplitOptions.None);
				var workloadVersion = versionParts.First();
				var workloadSdkVersion = versionParts.ElementAtOrDefault(1) is { Length: > 0 } v ? v : sdkVersion;


				if (!NuGetVersion.TryParse(workloadVersion, out var rpVersion))
					rpVersion = new NuGetVersion(0, 0, 0);

				if (Util.Verbose)
				{
					foreach (var installedWorload in availablePackageWorkloads)
					{
						ReportStatus($"Available workload: {installedWorload.id}: {installedWorload.version}", null);
					}
				}

				if (
					availablePackageWorkloads.FirstOrDefault(ip => ip.id.Equals(rp.WorkloadManifestId, StringComparison.OrdinalIgnoreCase) && NuGetVersion.TryParse(ip.version, out var ipVersion) && ipVersion >= rpVersion) is { id: not null } available
					&& IncludedWorkloads.FindInstalledProvider(rp.Id, installedWorkloads) is { } provider
				)
				{
					ReportStatus(FormatInstalledStatus(rp.Id, provider, available.version, available.sdkVersion), CheckStatus.Ok);
				}
				else
				{
					ReportStatus($"{rp.Id} ({rp.PackageId} : {rp.Version}) is not installed.", CheckStatus.Error);
					missingWorkloads.Add(rp);
				}
			}

			var selectionWarning = selection is { Warnings.Count: > 0 } ? string.Join(" ", selection.Warnings) : null;

			if (!missingWorkloads.Any() && !force)
			{
				var warning = string.Join(" ", new[] { selectionWarning, _macCatalystTargetWarning }.Where(w => w is not null));

				return warning.Length > 0
					? new DiagnosticResult(CheckStatus.Warning, this, warning)
					: DiagnosticResult.Ok(this);
			}

			if (_macCatalystTargetWarning is { } catalystWarning)
				ReportStatus(catalystWarning, CheckStatus.Warning);

			var genericWorkloadManager = new DotNetWorkloadManager(SdkRoot, sdkVersion, exactSdkVersion, NuGetPackageSources);

			return new DiagnosticResult(
				CheckStatus.Error,
				this,
				new Suggestion("Install or Update SDK Workloads",
				new ActionSolution(async (sln, cancel) =>
				{
					sln.ReportStatus("Installing .NET workloads. This can take a long time depending on network speed, cache state, and package source availability.");

					// On Linux/macOS, pre-cache sudo credentials BEFORE each live spinner
					// starts. Otherwise the password prompt issued from inside the
					// AnsiConsole.Status block is overwritten by the spinner and the
					// user never sees it (issue #515). If the handshake itself fails
					// (wrong password, sudo unavailable), bail before entering the
					// spinner — the in-spinner sudo -S retry would prompt from
					// underneath the live status and reproduce the original bug.
					// We re-handshake before the install step too: a long DOTNET_FORCE
					// repair can outlast the sudo timestamp_timeout (default 5 min on
					// macOS, 0 on hardened systems), and once the cached ticket expires
					// the in-spinner sudo -n retry would fall back to the interactive
					// prompt path hidden under the live status.
					async Task EnsureSudoHandshakeOrAbort()
					{
						if (await genericWorkloadManager.PrepareForInstallAsync(cancel))
							return;
						// PrepareForInstallAsync returns false for any reason `sudo -v` fails to
						// establish cached credentials: wrong password, sudo policy denial,
						// sudo not installed, or no TTY available to prompt. Keep the message
						// generic so we don't push the user toward the "wrong password" fix when
						// the actual cause is a missing/denied sudo.
						sln.ReportStatus("Elevated privileges are required to install .NET workloads, but the sudo handshake did not succeed. This can happen if the password was incorrect, sudo policy denied elevation, sudo isn't installed, or no terminal was available for the prompt. Please resolve the elevation issue and rerun `uno-check --fix`.");
						throw new InvalidOperationException("sudo elevation handshake failed; aborting workload install before the live spinner starts.");
					}

					await EnsureSudoHandshakeOrAbort();

					if (history.GetEnvironmentVariableFlagSet("DOTNET_FORCE"))
					{
						try
						{
							await RunWithHeartbeat(sln, "Repairing workloads", cancel, token => genericWorkloadManager.Repair(token));
							sln.ReportStatus("Workload repair completed.");
						}
						catch (OperationCanceledException)
						{
							sln.ReportStatus("Workload repair was canceled. You can rerun `uno-check --fix` when you're ready to continue.");
							throw;
						}
						catch (Exception)
						{
							ReportStatus("Warning: Workload repair failed", CheckStatus.Warning);
						}

						await EnsureSudoHandshakeOrAbort();
					}

					var workloadsToInstall = WithoutDowngrades(RequiredWorkloads, availablePackageWorkloads);
					foreach (var (pinned, kept) in RequiredWorkloads.Zip(workloadsToInstall, (pinned, kept) => (pinned, kept)).Where(p => p.pinned.Version != p.kept.Version))
						sln.ReportStatus($"Keeping {kept.Id} at the installed {kept.Version}, which is newer than {pinned.Version}.");

					try
					{
						await RunWithHeartbeat(sln, "Installing workloads", cancel, token => genericWorkloadManager.Install(workloadsToInstall, token));
						sln.ReportStatus("Workload installation completed.");
					}
					catch (OperationCanceledException)
					{
						sln.ReportStatus("Workload installation was canceled. You can rerun `uno-check --fix` to resume later.");
						throw;
					}

					history.ContributeState(StateKey.EntryPoint, StateKey.ShouldRestartVs, true);
				},
				// Workloads install into this SDK root: a machine-wide SDK needs elevation,
				// a user-local one (DOTNET_ROOT, ~/.dotnet) does not, and neither does one
				// that installs workloads per user (Ubuntu's apt SDK).
				requiresElevation: genericWorkloadManager.RequiresElevation)));
		}

		/// <summary>
		/// The workloads the fix installs, with the versions its rollback file pins. The SDK pins every
		/// manifest in that file to the version given, so a required workload whose manifest is already
		/// installed at a newer version keeps that version: fixing one missing workload must not roll
		/// back another that works (#601). The others keep the manifest's version.
		/// </summary>
		internal static Manifest.DotNetWorkload[] WithoutDowngrades(
			IEnumerable<Manifest.DotNetWorkload> requiredWorkloads,
			IEnumerable<(string id, string version, string sdkVersion)> installedManifests)
		{
			var installed = installedManifests
				.Where(m => m.id is not null)
				.GroupBy(m => m.id, StringComparer.OrdinalIgnoreCase)
				.ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

			return requiredWorkloads
				.Select(workload =>
				{
					var pinnedVersion = workload.Version?.Split('/')[0];

					if (installed.TryGetValue(workload.WorkloadManifestId ?? string.Empty, out var manifest)
						&& NuGetVersion.TryParse(manifest.version, out var installedVersion)
						&& NuGetVersion.TryParse(pinnedVersion, out var pinned)
						&& installedVersion > pinned)
					{
						return new Manifest.DotNetWorkload
						{
							Id = workload.Id,
							PackageId = workload.PackageId,
							Version = string.IsNullOrEmpty(manifest.sdkVersion) ? manifest.version : $"{manifest.version}/{manifest.sdkVersion}",
							WorkloadVersion = workload.WorkloadVersion,
							WorkloadManifestId = workload.WorkloadManifestId,
							Abstract = workload.Abstract,
							IgnoredPackIds = workload.IgnoredPackIds,
							SupportedPlatforms = workload.SupportedPlatforms,
						};
					}

					return workload;
				})
				.ToArray();
		}
	}
}
