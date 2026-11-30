using DotNetCheck.DotNet;
using DotNetCheck.Models;
using NuGet.Versioning;
using Spectre.Console;
using Spectre.Console.Cli;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Threading.Tasks;
using NuGet.Frameworks;

[assembly: InternalsVisibleTo("UnoCheck.Tests")]

namespace DotNetCheck.Cli
{
	public class CheckCommand : AsyncCommand<CheckSettings>
	{
		public override async Task<int> ExecuteAsync(CommandContext context, CheckSettings settings)
		{
			var sw = Stopwatch.StartNew();

			// Structured mode must claim stdout before anything else can write to it —
			// even telemetry can print (in DEBUG) and would corrupt the JSONL stream.
			if (settings.Json || !string.IsNullOrEmpty(settings.JsonFile))
			{
				// Program.Main already claimed stdout for --json before the command app was
				// built, so parse errors could not land on the stream. Calling again is a
				// no-op and covers hosts that construct the command directly.
				if (settings.Json)
				{
					Json.JsonlOutput.ClaimStdout();
				}

				Json.JsonlOutput.Init(settings.Json ? Json.JsonlOutput.ReservedStdout : null, settings.JsonFile, settings.CorrelationId);

				// If the only requested sink could not be created (e.g. --json-file pointing
				// at an existing path), proceeding would run completely blind: no events and
				// no terminal report, while the host tails a file that never gets written.
				// Fail fast instead — the warning is already on stderr, and the host gets an
				// immediate non-zero exit rather than an endless wait.
				if (!Json.JsonlOutput.Enabled)
				{
					Environment.ExitCode = -1;
					return -1;
				}

			}

			// Settle what the options imply before anything reads them, so the run and its telemetry
			// describe the same thing (uno.check#643).
			var telemetryContext = SettleRun(settings, Environment.GetEnvironmentVariable);
			TelemetryClient.TrackStartCheck(settings.Frameworks, telemetryContext);

			Util.Verbose = settings.Verbose;
			Util.LogFile = settings.LogFile;
			Util.CI = settings.CI;
			Util.AllowElevationPrompt = settings.AllowElevationPrompt;
			Util.NonInteractive = settings.NonInteractive;

			Console.Title = ToolInfo.ToolName;

			AnsiConsole.Markup(AsciiAssets.UnoLogo);
			AnsiConsole.WriteLine();
			AnsiConsole.Write(
				new FigletText("uno-check").LeftJustified().Color(new Color(122, 103, 247)));

			AnsiConsole.MarkupLine($"[underline bold green]{Icon.Ambulance} {ToolInfo.ToolName} v{ToolInfo.CurrentVersion} {Icon.Recommend}[/]");
			AnsiConsole.Write(new Rule());

			AnsiConsole.MarkupLine("This tool will check your Uno Platform development environment.");
			AnsiConsole.MarkupLine("If problems are detected, it will offer the option to try and fix them for you, or suggest a way to fix them yourself.");
			AnsiConsole.Write(new Rule());

			// Structured-output consumers (GUI hosts, CI, agents) pin the tool version themselves;
			// the interactive update prompt would corrupt the event stream.
			var structuredMode = settings.Json || !string.IsNullOrEmpty(settings.JsonFile);
			if (!structuredMode && await ToolUpdater.CheckAndPromptForUpdateAsync(settings))
			{
				return 1;
			}

			if (!Util.IsAdmin() && Util.IsWindows)
			{
				var suTxt = Util.IsWindows ? "Administrator" : "Superuser (su)";

				AnsiConsole.MarkupLine($"[bold red]{Icon.Bell} {suTxt} is required to fix most issues.  Consider exiting and running the tool with {suTxt} permissions.[/]");

				AnsiConsole.Write(new Rule());

				if (!settings.NonInteractive)
				{
					if (!AnsiConsole.Confirm("Would you still like to continue?", false))
						return 1;
				}
			}

			using var cts = new System.Threading.CancellationTokenSource();
			ConsoleCancelEventHandler cancelHandler = (sender, args) =>
			{
				if (!cts.IsCancellationRequested)
				{
					args.Cancel = true;
					cts.Cancel();
					AnsiConsole.MarkupLine($"[bold yellow]{Icon.Warning} Cancellation requested. Stopping current operation...[/]");
					AnsiConsole.MarkupLine($"[yellow]You can resume later by rerunning {ToolInfo.ToolCommand} --fix.[/]");
				}
				else
				{
					args.Cancel = false;
				}
			};
			Console.CancelKeyPress += cancelHandler;

			// Hoisted out of the try so the finally can always emit a terminal report:
			// hosts wait for the report event as the end-of-stream marker, and with
			// --json-file there is no stdout close to fall back on.
			var reportChecks = new Dictionary<string, Json.HealthCheck>();
			var reportEmitted = false;
			string abnormalReason = null;

			try
			{

			var checkupStatus = new Dictionary<string, Models.Status>();
			var sharedState = new SharedState();

			var results = new Dictionary<string, DiagnosticResult>();
			var consoleStatus = AnsiConsole.Status();

            var skippedChecks = new List<string>();
            var skippedFix = new List<string>();

            AnsiConsole.Markup($"[bold blue]{Icon.Thinking} Synchronizing configuration...[/]");

			var channel = ManifestChannel.Default;
            if (settings.Preview)
                channel = ManifestChannel.Preview;
            if (settings.PreviewMajor)
                channel = ManifestChannel.PreviewMajor;
            if (settings.Main)
				channel = ManifestChannel.Main;

			var manifest = await ToolInfo.LoadManifest(settings.Manifest, channel);

			var strictManifest = settings.CI;

			if (!ToolInfo.Validate(manifest, strictManifest))
			{
				abnormalReason = "manifest validation failed";
				ToolInfo.ExitPrompt(settings.NonInteractive);
				return -1;
			}

			AnsiConsole.MarkupLine(" ok");
			AnsiConsole.Markup($"[bold blue]{Icon.Thinking} Scheduling appointments...[/]");

			SkipInfo[] skipList = (settings.Skip ?? [])
				.Select(s => new SkipInfo(s, "Skipped by command line", false))
				.Distinct(SkipInfo.NameOnlyComparer)
				.ToArray();
			
			if (!string.IsNullOrEmpty(settings.DotNetSdkRoot))
			{
				sharedState.SetEnvironmentVariable("DOTNET_ROOT", settings.DotNetSdkRoot);
			}
			else if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is { } dotnetRoot)
			{
				sharedState.SetEnvironmentVariable("DOTNET_ROOT", dotnetRoot);
			}

			if (settings.ForceDotNet)
				sharedState.SetEnvironmentVariable("DOTNET_FORCE", "true");
			if (!string.IsNullOrWhiteSpace(settings.DotNetSdkVersion))
				sharedState.ContributeState(StateKey.EntryPoint, StateKey.DotNetSdkVersion, settings.DotNetSdkVersion.Trim());
			if (settings.CI)
				sharedState.SetEnvironmentVariable("CI", "true");
			if (!string.IsNullOrEmpty(settings.UnoSdkVersion))
				sharedState.SetEnvironmentVariable("UnoSdkVersion", settings.UnoSdkVersion);
            // --tfm has already decided the target platforms (ApplyImpliedSettings).
            if (!string.IsNullOrEmpty(settings.Ide))
            {
                skipList = skipList.Concat(
					KnownIdes.SkipsFor(settings.Ide)
					.Select(s => new SkipInfo(s, "Not required by the current configuration", false))
				)
				.Distinct(SkipInfo.NameOnlyComparer)
				.ToArray();
            }

			sharedState.ContributeState(StateKey.EntryPoint, StateKey.Skips, skipList);
            
			sharedState.ContributeState(StateKey.EntryPoint, StateKey.TargetPlatforms, TargetPlatformHelper.GetTargetPlatformsFromFlags(settings.TargetPlatforms));

			// The target platforms drop the .NET version, which the workload selection and the Xcode check need
			// (net10.0 vs net11.0 WebAssembly, net10.0-ios vs net11.0-ios).
			if (settings.Frameworks is { Length: > 0 })
				sharedState.ContributeState(StateKey.EntryPoint, StateKey.TargetFrameworks, settings.Frameworks);

			var checkups = ApplyOnlyFilter(
				CheckupManager.BuildCheckupGraph(manifest, sharedState, settings.TargetPlatforms).ToList(),
				settings.Only,
				out var unknownOnlyIds);

			AnsiConsole.MarkupLine(" ok");

			// A typo'd --only must never produce a passing empty run.
			if (unknownOnlyIds.Count > 0)
			{
				var unknownList = string.Join(", ", unknownOnlyIds);
				AnsiConsole.MarkupLine($"[bold red]{Icon.Error} Unknown checkup id(s) for --only: {Markup.Escape(unknownList)}. Run '{ToolInfo.ToolCommand} list' to see available checkup ids.[/]");
				abnormalReason = $"unknown checkup id(s) for --only: {unknownList}";
				Environment.ExitCode = 1;
				return 1;
			}

			Json.JsonlOutput.Emit(new Json.RunStartedEvent
			{
				ToolVersion = ToolInfo.CurrentVersion.ToString(),
				Channel = channel.ToString(),
				Targets = settings.TargetPlatforms,
				CheckupCount = checkups.Count,
			});

			var checkupId = string.Empty;

			for (int i = 0; i < checkups.Count; i++)
			{
				var checkup = checkups[i];

				// Ctrl+C during a checkup's Examine cannot be observed (its signature takes
				// no token), but the loop honors cancellation between checkups and the
				// finally below guarantees the terminal report either way.
				if (cts.IsCancellationRequested)
				{
					abnormalReason = "canceled";
					Environment.ExitCode = 130;
					return 130;
				}

				// Set the manifest
				checkup.Manifest = manifest;

				// If the ID is the same, it's a retry
				var isRetry = checkupId == checkup.Id;

				// Track the last used id so we can detect retry
				checkupId = checkup.Id;

				if (!checkup.ShouldExamine(sharedState))
				{
					checkupStatus[checkup.Id] = Models.Status.Ok;

					// Announced in checkup_count, so it must resolve: report it as skipped
					// rather than vanishing (hosts build progress off checkup_count).
					var notApplicable = new Json.HealthCheck
					{
						Id = checkup.Id,
						Name = checkup.Title,
						Status = Json.JsonlOutput.StatusSkipped,
						SkipReason = "Not applicable to this environment",
					};
					reportChecks[checkup.Id] = notApplicable;
					Json.JsonlOutput.Emit(new Json.CheckupResultEvent { Check = notApplicable });

					continue;
				}

				SkipInfo skipCheckup = null;

				var dependencies = checkup.DeclareDependencies(checkups.Select(c => c.Id));

				// Make sure our dependencies succeeded first
				if (dependencies?.Any() ?? false)
				{
					foreach (var dep in dependencies)
					{
						var depCheckup = checkups.FirstOrDefault(c => c.Id.StartsWith(dep.CheckupId, StringComparison.OrdinalIgnoreCase));

						if (depCheckup != null && depCheckup.IsPlatformSupported(Util.Platform))
						{
							Models.Status? depStatus = checkupStatus.TryGetValue(dep.CheckupId, out var knownStatus) ? knownStatus : null;
							var depNotChecked = results.TryGetValue(dep.CheckupId, out var depResult) && depResult.CouldNotCheck;

							if (DependencyBlocksDependents(depStatus, depNotChecked))
							{
								if (dep.IsRequired)
								{
									skipCheckup = new(checkup.Id, DependencySkipReason(dep.CheckupId, depNotChecked), true);
								}
								break;
							}
						}
					}
				}

                // See if --skip was specified
                if(skipList?.FirstOrDefault(s => 
					s.CheckupId.Equals(checkup.Id, StringComparison.OrdinalIgnoreCase)
					|| s.CheckupId.Equals(checkup.GetType().Name, StringComparison.OrdinalIgnoreCase)) is { } explicitSkip)
				{
                    skipCheckup = explicitSkip;
                }

				if (skipCheckup is not null)
				{
					skippedChecks.Add(checkup.Id);
					checkupStatus[checkup.Id] = skipCheckup.isError ? Models.Status.Error : Models.Status.Ok;
					AnsiConsole.WriteLine();

					var icon = skipCheckup.isError
						? $"[bold red]{Icon.Error}"
						: $"[bold gray]{Icon.Ignored}";

					AnsiConsole.MarkupLine($"{icon} Skipped: {Markup.Escape(checkup.Title)} ({Markup.Escape(skipCheckup.skipReason)})[/]");

					// Wire status is always "skipped" — the checkup was not examined. When the
					// skip stems from a failed dependency, that dependency's own "error" result
					// is what makes the run unhealthy; the skip must not double-report it.
					var skippedCheck = new Json.HealthCheck
					{
						Id = checkup.Id,
						Name = checkup.Title,
						Status = Json.JsonlOutput.StatusSkipped,
						SkipReason = skipCheckup.skipReason,
					};
					reportChecks[checkup.Id] = skippedCheck;
					Json.JsonlOutput.Emit(new Json.CheckupResultEvent { Check = skippedCheck });

					continue;
				}

				checkup.OnStatusUpdated += CheckupStatusUpdated;

				AnsiConsole.WriteLine();
				AnsiConsole.MarkupLine($"[bold]{Icon.Checking} {Markup.Escape(checkup.Title)} Checkup[/]...");
				Console.Title = checkup.Title;

				if (!isRetry)
					Json.JsonlOutput.Emit(new Json.CheckupStartedEvent { Id = checkup.Id, Name = checkup.Title });

				DiagnosticResult diagnosis = null;

				try
				{
					diagnosis = await checkup.Examine(sharedState);
				}
				catch (Exception ex)
				{
					Util.Exception(ex);
					diagnosis = DiagnoseFailure(checkup, ex, Util.IsWindows);
				}

				results[checkup.Id] = diagnosis;

				// Cache the status for dependencies
				checkupStatus[checkup.Id] = diagnosis.Status;

				var healthCheck = BuildHealthCheck(checkup, diagnosis, settings, GetPinnedSdkVersion(sharedState, checkup.Id));
				reportChecks[checkup.Id] = healthCheck;

				// On a post-fix retry this emits a second checkup_result for the same id
				// (with no second checkup_started); the contract is last-result-per-id-wins.
				Json.JsonlOutput.Emit(new Json.CheckupResultEvent { Check = healthCheck });

				if (diagnosis.Status == Models.Status.Ok)
					continue;

				var statusEmoji = diagnosis.Status == Models.Status.Error ? Icon.Error : Icon.Warning;
				var statusColor = diagnosis.Status == Models.Status.Error ? "red" : "darkorange3_1";

				var msg = !string.IsNullOrEmpty(diagnosis.Message) ? " - " + diagnosis.Message : string.Empty;

				if (diagnosis.HasSuggestion)
				{
					Console.WriteLine();
					AnsiConsole.Write(new Rule());
					AnsiConsole.MarkupLine($"[bold blue]{Icon.Recommend} Recommendation:[/][blue] {diagnosis.Suggestion.Name}[/]");

					if (!string.IsNullOrEmpty(diagnosis.Suggestion.Description))
						AnsiConsole.MarkupLine(diagnosis.Suggestion.Description);

					AnsiConsole.Write(new Rule());
					Console.WriteLine();

					// See if we should fix
					// needs to have a remedy available to even bother asking/trying
					var doFix = diagnosis.Suggestion.HasSolution
						&& (
							// --fix + --non-interactive == auto fix, no prompt — but only for
							// checkups the caller named with --only: dependencies are examined
							// for context, never auto-fixed. A host-side elevation prompt must
							// describe the fix the user actually requested, not a dependency's.
							(settings.NonInteractive && settings.Fix && IsCallerNamedForFix(checkup.Id, settings.Only))
							// interactive (default) + prompt/confirm they want to fix
							|| (!settings.NonInteractive && AnsiConsole.Confirm($"[bold]{Icon.Bell} Attempt to fix?[/]"))
						);

					if(!doFix && !isRetry)
					{
						skippedFix.Add(checkup.Id);
					}

					if (doFix && !isRetry)
					{
						var isAdmin = Util.IsAdmin();

						var adminMsg = Util.IsWindows ?
							$"{Icon.Bell} [red]Administrator Permissions Required.  Try opening a new console as Administrator and running this tool again.[/]"
							: $"{Icon.Bell} [red]Super User Permissions Required.  Try running this tool again with 'sudo'.[/]";

						var didFix = false;

						foreach (var remedy in diagnosis.Suggestion.Solutions)
						{
							try
							{
								remedy.OnStatusUpdated += RemedyStatusUpdated;
								_activeFixCheckupId = checkup.Id;

								AnsiConsole.MarkupLine($"{Icon.Thinking} Attempting to fix: {Markup.Escape(checkup.Title)}");

								Json.JsonlOutput.Emit(new Json.FixStartedEvent { Id = checkup.Id, Solution = remedy.GetType().Name });

								await remedy.Implement(sharedState, cts.Token);

								didFix = true;
								AnsiConsole.MarkupLine($"[bold]Fix applied.  Checking again...[/]");

								Json.JsonlOutput.Emit(new Json.FixResultEvent { Id = checkup.Id, Success = true });
							}
							catch (Exception x) when (x is AccessViolationException || x is UnauthorizedAccessException)
							{
								Util.Exception(x);
								AnsiConsole.Markup(adminMsg);

								Json.JsonlOutput.Emit(new Json.FixResultEvent { Id = checkup.Id, Success = false, Error = $"Elevation required: {x.Message}" });
							}
							catch (OperationCanceledException)
							{
								AnsiConsole.MarkupLine($"[bold yellow]{Icon.Warning} Operation canceled by user.[/]");

								Json.JsonlOutput.Emit(new Json.FixResultEvent { Id = checkup.Id, Success = false, Error = "Canceled" });

								abnormalReason = "canceled";
								Environment.ExitCode = 130;
								return 130;
							}
							catch (Exception ex)
							{
								Util.Exception(ex);
								AnsiConsole.MarkupLine($"[bold red]Fix failed - {Markup.Escape(ex.Message)}[/]");

								Json.JsonlOutput.Emit(new Json.FixResultEvent { Id = checkup.Id, Success = false, Error = ex.Message });
							}
							finally
							{
								remedy.OnStatusUpdated -= RemedyStatusUpdated;
								_activeFixCheckupId = null;
							}
						}

						// RETRY The check again
						if (didFix)
							i--;
					}
				}
				else if (diagnosis.Status != Models.Status.Ok && diagnosis.Message is { Length: > 0 } m)
				{
					// Display error/warning message when there's no suggestion
					Console.WriteLine();
					AnsiConsole.MarkupLine($"[bold {statusColor}]{statusEmoji} {Markup.Escape(m)}[/]");
				}

				checkup.OnStatusUpdated -= CheckupStatusUpdated;
			}

			// Cancellation raised during the final checkup has no next iteration to observe it.
			// Without this, Ctrl+C on the last (or only) check returns a healthy report and exit 0.
			if (cts.IsCancellationRequested)
			{
				abnormalReason = "canceled";
				Environment.ExitCode = 130;
				return 130;
			}

			AnsiConsole.Write(new Rule());
			AnsiConsole.WriteLine();

			var erroredChecks = results.Values.Where(d => d.Status == Models.Status.Error && !skippedChecks.Contains(d.Checkup.Id));

			foreach (var ec in erroredChecks)
				Util.Log($"Checkup had Error status: {ec.Checkup.Id}");

			var hasErrors = erroredChecks.Any();

			var warningChecks = results.Values.Where(d => d.Status == Models.Status.Warning && !skippedChecks.Contains(d.Checkup.Id));
			var hasWarnings = warningChecks.Any();
			var hasUnchecked = results.Values.Any(d => d.CouldNotCheck && !skippedChecks.Contains(d.Checkup.Id));

			if (hasErrors)
			{
				TelemetryClient.TrackCheckFail(
					sw.Elapsed,
					string.Join(",", erroredChecks.Select(c => (skippedFix.Contains(c.Checkup.Id) ? "~" : "") + c.Checkup.Id)),
					telemetryContext);

				AnsiConsole.Console.WriteLine();

				foreach (var ec in erroredChecks)
					Util.Log($"{ec.Checkup.Id}: {ec.Message}");

				AnsiConsole.MarkupLine($"[bold red]{Icon.Bell} There were one or more problems detected.[/]");
				AnsiConsole.MarkupLine($"[bold red]Please review the errors and correct them and run {ToolInfo.ToolCommand} again.[/]");
				AnsiConsole.MarkupLine($"[bold red]For more details about the errors, rerun the command with --verbose.[/]");
			}
			else if (hasWarnings)
			{
				TelemetryClient.TrackCheckWarning(sw.Elapsed, string.Join(",", warningChecks.Select(c => c.Checkup.Id)), telemetryContext);

				AnsiConsole.Console.WriteLine();

				foreach (var wc in warningChecks)
					Util.Log($"{wc.Checkup.Id}: {wc.Message}");

				AnsiConsole.Console.WriteLine();
				AnsiConsole.MarkupLine($"[bold darkorange3_1]{Icon.Warning} Things look almost great, except some pesky warning(s) which may or may not be a problem, but at least if they are, you'll know where to start searching![/]");

				if (hasUnchecked)
					AnsiConsole.MarkupLine($"[bold darkorange3_1]{Icon.Warning} Some checks could not run because access was refused, so the environment is not fully verified.[/]");
			}
			else
			{
				TelemetryClient.TrackCheckSuccess(sw.Elapsed, telemetryContext);
                AnsiConsole.MarkupLine($"[bold blue]{Icon.Success} Congratulations, everything looks great![/]");
			}

			Json.JsonlOutput.Emit(new Json.ReportEvent
			{
				Report = Json.JsonlOutput.BuildReport(
					ToolInfo.CurrentVersion.ToString(),
					hasErrors ? "unhealthy" : hasWarnings ? "degraded" : "healthy",
					reportChecks.Values),
			});
			reportEmitted = true;

			Console.Title = ToolInfo.ToolName;

			ToolInfo.ExitPrompt(settings.NonInteractive);

			Util.Log($"Has Errors? {hasErrors}");
			var exitCode = ExitCodeFor(hasErrors, hasUnchecked);
			Environment.ExitCode = exitCode;

			return exitCode;
			}
			catch (Exception ex)
			{
				// Hosts tailing --json-file cannot see stderr: carry the failure into the
				// terminal report before Spectre's handler renders and rethrows it.
				abnormalReason ??= $"unhandled exception: {ex.Message}";
				throw;
			}
			finally
			{
				// Guarantee the end-of-stream marker on every exit path — early returns
				// (manifest validation, unknown --only ids, cancellation) and unhandled
				// exceptions alike. Hosts otherwise wait forever on a stream with no report.
				if (Json.JsonlOutput.Enabled && !reportEmitted)
				{
					Json.JsonlOutput.Emit(new Json.ReportEvent
					{
						Report = Json.JsonlOutput.BuildReport(
							ToolInfo.CurrentVersion.ToString(),
							"unhealthy",
							reportChecks.Values,
							abnormalReason ?? "aborted before completion"),
					});
				}

				Console.CancelKeyPress -= cancelHandler;
			}
		}
        
        internal static string[] ParseTfmsToTargetPlatforms(CheckSettings settings)
        {
            var targetPlatforms = new List<string>();
            foreach (var tfm in settings.Frameworks!)
            {
                // A value NuGet rejects (e.g. 'portable-net45+net40-client') names no platform, so it is skipped
                // rather than thrown: this runs before the command's try block, where a throw would leave a
                // structured-output host with no report at all.
                NuGetFramework parsedTfm;
                try
                {
                    parsedTfm = NuGetFramework.ParseFolder(tfm);
                }
                catch (ArgumentException)
                {
                    Util.Log($"Ignoring --tfm '{tfm}': not a target framework uno-check can read.");
                    continue;
                }

                if (parsedTfm.Version.Major >= 5 && parsedTfm.HasPlatform == false)
                {
                    // Returning empty list which means that we will target all platforms.
                    return [];
                } 
                if (parsedTfm.HasPlatform)
                {
                    switch (parsedTfm.Platform)
                    {
                        case "windows":
                            targetPlatforms.Add("windows");
                            break;
                        case "desktop":
                            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                            {
                                targetPlatforms.Add("win32");
                            }
                            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                            {
                                targetPlatforms.Add("skiadesktop");
                            }
                            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                            {
                                targetPlatforms.Add("linux");
                            }
                            break;
                        case "ios":
                            targetPlatforms.Add("ios");
                            break;
                        case "android":
                            targetPlatforms.Add("android");
							break;
                        case "tvos":
                            targetPlatforms.Add("tvos");
                            break;
                        case "maccatalyst":
                            targetPlatforms.Add("macos");
                            break;
                        case "browserwasm":
                            targetPlatforms.Add("web");
                            break;
                    }
                }
                
            }
            return targetPlatforms.ToArray();
        }

		private string _activeFixCheckupId;

		/// <summary>
		/// Whether a checkup was named by the caller (exact, case-insensitive) and may be
		/// auto-fixed in a non-interactive --fix --only run. Without --only every checkup
		/// qualifies; with --only, dependency-included checkups are examined but not fixed.
		/// </summary>
#nullable enable
		internal static bool IsCallerNamedForFix(string checkupId, string[]? only)
			=> only is not { Length: > 0 }
				|| only.Any(o => string.Equals(o, checkupId, StringComparison.OrdinalIgnoreCase));
#nullable restore

		/// <summary>
		/// --only: scope the run to the requested checkup(s) plus their required dependencies.
		/// Caller-supplied ids match exactly (case-insensitive) so a per-item fix can never
		/// select siblings the caller did not name. Ids declared by dependencies keep the
		/// one-way prefix rule the checkup loop uses (a declared "dotnetworkloads" matches
		/// the versioned "dotnetworkloads-&lt;ver&gt;" checkup). Caller ids that match nothing
		/// (including empty entries) come back in <paramref name="unknownIds"/> so the run
		/// can fail loudly instead of passing empty. Returns the list unchanged when no ids
		/// are given.
		/// </summary>
#nullable enable
		internal static List<Checkup> ApplyOnlyFilter(List<Checkup> checkups, string[]? only, out List<string> unknownIds)
		{
			unknownIds = new List<string>();

			if (only is not { Length: > 0 })
				return checkups;

			unknownIds.AddRange(only.Where(string.IsNullOrWhiteSpace).Select(_ => "(empty)"));

			var userIds = new HashSet<string>(
				only.Where(o => !string.IsNullOrWhiteSpace(o)),
				StringComparer.OrdinalIgnoreCase);

			var depIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			bool Matches(string checkupId)
				=> userIds.Contains(checkupId)
					|| depIds.Any(d => checkupId.StartsWith(d, StringComparison.OrdinalIgnoreCase));

			bool expanded;
			do
			{
				expanded = false;
				var allIds = checkups.Select(c => c.Id).ToArray();

				foreach (var c in checkups.Where(c => Matches(c.Id)))
				{
					foreach (var dep in c.DeclareDependencies(allIds).Where(d => d.IsRequired))
					{
						if (depIds.Add(dep.CheckupId))
							expanded = true;
					}
				}
			} while (expanded);

			unknownIds.AddRange(userIds.Where(u => !checkups.Any(c => c.Id.Equals(u, StringComparison.OrdinalIgnoreCase))));

			return checkups.Where(c => Matches(c.Id)).ToList();
		}
#nullable restore

#nullable enable
		/// <summary>
		/// Settles the options and describes the run for telemetry (uno.check#643). The caller is resolved here
		/// once, from <c>--caller</c> or <c>UNO_CHECK_CALLER</c>, and written back so that
		/// <see cref="BuildFixArguments"/> replays it to fix runs.
		/// </summary>
		internal static CheckRunTelemetryContext SettleRun(CheckSettings settings, Func<string, string?>? getEnvironmentVariable)
		{
			ApplyImpliedSettings(settings);

			var context = CheckRunTelemetryContext.From(settings, getEnvironmentVariable);
			settings.Caller = CheckRunTelemetryContext.IsReplayable(context.Caller) ? context.Caller : null;
			return context;
		}

		/// <summary>
		/// Applies what the options imply, once, before anything reads them: <c>--json</c>, <c>--json-file</c>
		/// and <c>--ci</c> make the run non-interactive, and <c>--tfm</c> decides the target platforms,
		/// overriding <c>--target</c> (an empty list means every platform).
		/// </summary>
		internal static void ApplyImpliedSettings(CheckSettings settings)
		{
			if (settings.Json || !string.IsNullOrEmpty(settings.JsonFile) || settings.CI)
				settings.NonInteractive = true;

			if (settings.Frameworks is { Length: > 0 })
				settings.TargetPlatforms = ParseTfmsToTargetPlatforms(settings);
		}
#nullable restore

		/// <summary>
		/// The argument vector a host runs to apply one fix. It must reproduce the diagnosis
		/// that produced it, not just name the checkup: dropping the channel, manifest, target
		/// or SDK root sends the fix at a different installation than the one examined. A
		/// preview-channel diagnosis whose fix arguments omitted the channel came back healthy
		/// against stable without fixing anything, and a versioned preview workload id became
		/// unknown.
		///
		/// Almost everything replayed here arrived on this process' own command line, so it is
		/// handed back verbatim as separate vector elements. Two exceptions: the checkup id is
		/// assembled from manifest data rather than supplied by the caller, so it is
		/// allow-listed by <see cref="Json.JsonlOutput.IsSafeCheckupId"/> before it gets here;
		/// and <c>--caller</c> may have come from <c>UNO_CHECK_CALLER</c> rather than the command
		/// line, and is replayed as telemetry records it (lowercased, and only when it names a host).
		/// Output, logging and correlation options are deliberately absent: those belong to the
		/// host that launches the fix, not to the diagnosis being reproduced.
		/// </summary>
		/// <param name="pinnedSdkVersion">
		/// The SDK the fix must use (<see cref="GetPinnedSdkVersion"/>): a fix run from another working
		/// directory would not find the <c>global.json</c> that selected it.
		/// </param>
		internal static string[] BuildFixArguments(string checkupId, CheckSettings settings, string pinnedSdkVersion = null)
		{
			var args = new List<string> { "--fix", "--only", checkupId, "--non-interactive" };

			if (settings is null)
			{
				return args.ToArray();
			}

			// Channel. These select which manifest the fix resolves versions from; a fix run on
			// the wrong channel either no-ops or installs a different version than was examined.
			if (settings.Preview)
				args.Add("--pre");

			if (settings.PreviewMajor)
				args.Add("--preview-major");

			if (settings.Main)
				args.Add("--dev-manifest");

			if (!string.IsNullOrWhiteSpace(settings.Manifest))
			{
				args.Add("--manifest");
				args.Add(settings.Manifest);
			}

			// Which SDK installation the fix operates on.
			if (!string.IsNullOrWhiteSpace(settings.DotNetSdkRoot))
			{
				args.Add("--dotnet");
				args.Add(settings.DotNetSdkRoot);
			}

			if (settings.ForceDotNet)
				args.Add("--force-dotnet");

			var sdkVersion = string.IsNullOrWhiteSpace(settings.DotNetSdkVersion) ? pinnedSdkVersion : settings.DotNetSdkVersion;
			if (!string.IsNullOrWhiteSpace(sdkVersion))
			{
				args.Add("--dotnet-sdk-version");
				args.Add(sdkVersion);
			}

			// Target selection. --tfm derives the target platforms (and trims the skip list), so
			// replaying the frameworks reproduces that derivation instead of freezing its result.
			// Only when no framework was given are the platforms themselves replayed.
			if (settings.Frameworks is { Length: > 0 })
			{
				foreach (var tfm in settings.Frameworks)
				{
					args.Add("--tfm");
					args.Add(tfm);
				}
			}
			else
			{
				foreach (var target in settings.TargetPlatforms ?? Array.Empty<string>())
				{
					args.Add("--target");
					args.Add(target);
				}
			}

			foreach (var skip in settings.Skip ?? Array.Empty<string>())
			{
				args.Add("--skip");
				args.Add(skip);
			}

			if (!string.IsNullOrWhiteSpace(settings.Ide))
			{
				args.Add("--ide");
				args.Add(settings.Ide);
			}

			// The host that asked for the diagnosis also launches the fix, so the fix run reports the same caller.
			// SettleRun has already resolved it from --caller or UNO_CHECK_CALLER, because an elevated child on
			// Windows, or one under sudo, does not inherit the environment. It is replayed as telemetry records it,
			// and only when it names a host, so a value recorded as 'other' never travels on.
			var caller = CheckRunTelemetryContext.NormalizeCaller(settings.Caller);
			if (CheckRunTelemetryContext.IsReplayable(caller))
			{
				args.Add("--caller");
				args.Add(caller);
			}

			if (!string.IsNullOrWhiteSpace(settings.UnoSdkVersion))
			{
				args.Add("--unoSdkVersion");
				args.Add(settings.UnoSdkVersion);
			}

			if (settings.CI)
				args.Add("--ci");

			return args.ToArray();
		}

		/// <summary>
		/// The SDK version a fix has to be given explicitly, so that it cannot pick another SDK from a different working
		/// directory: the SDK that was selected, whatever chose it. The <c>dotnet</c> checkup's own fix installs the SDK
		/// the manifest needs and so can change the selection, so it gets one only when the SDK was requested or pinned by
		/// a <c>global.json</c> <c>sdk.version</c>; a <c>global.json</c> without a version, which Uno projects commonly have,
		/// selects the newest SDK that fits and so is no pin. A fallback to an older SDK of the manifest's .NET version is replayed
		/// as well, as it is the SDK in use. Null before an SDK was selected, and for a fallback to the newest SDK, which could not
		/// be requested again.
		/// Null before an SDK was selected, and for a fallback to the newest SDK, which could not be requested again.
		/// </summary>
		internal static string GetPinnedSdkVersion(SharedState sharedState, string checkupId)
		{
			if (!sharedState.TryGetStateFromAll<DotNetSdkSelection>(StateKey.DotNetSdkSelection, out var selections)
				|| selections.FirstOrDefault(s => s.Sdk is not null) is not { Sdk: { } sdk } selection)
			{
				return null;
			}

			var pinned = selection.Source is DotNetSdkSelectionSource.Requested or DotNetSdkSelectionSource.GlobalJson;
			var replayable = selection.Source is not (DotNetSdkSelectionSource.Newest or DotNetSdkSelectionSource.ManifestFallback)
				&& checkupId != "dotnet";

			// A fallback stands in for the SDK the manifest requires. The checkups that run workloads depend on `dotnet`
			// and are skipped while it reports that SDK missing, so by the time their fix is replayed the fallback is
			// the SDK actually in use (e.g. a 10.0.303 manifest with 10.0.204 and 11.0.100, which `dotnet` accepts as
			// new enough) and has to be pinned like any other selection.
			var replayableFallback = selection.Source == DotNetSdkSelectionSource.ManifestFallback && checkupId != "dotnet";

			return pinned || replayable || replayableFallback ? sdk.Directory.Name : null;
		}

		// A run that could not look at everything has not verified the environment, so it does not exit as a success.
		internal static int ExitCodeFor(bool hasErrors, bool hasUnchecked)
			=> hasErrors || hasUnchecked ? 1 : 0;

		internal static string DependencySkipReason(string dependencyId, bool dependencyCouldNotCheck)
			=> dependencyCouldNotCheck
				? $"The dependent check {dependencyId} could not be checked"
				: $"The dependent check {dependencyId} is required first";

		// A dependency that failed, never ran, or could not be checked says nothing its dependents can build on.
		internal static bool DependencyBlocksDependents(Models.Status? dependencyStatus, bool dependencyCouldNotCheck)
			=> dependencyStatus is null or Models.Status.Error || dependencyCouldNotCheck;

		// On Windows a refused access means the check could not look, for example in a sandboxed host. Elsewhere it is
		// a real fault of the install, and stays an error.
		internal static DiagnosticResult DiagnoseFailure(Checkup checkup, Exception failure, bool windows)
			=> windows && AccessRefused.FindRefusal(failure, windows) is { } refusal
				? AccessRefused.Result(checkup, refusal.Message)
				: new DiagnosticResult(Models.Status.Error, checkup, failure.Message);

		internal static Json.HealthCheck BuildHealthCheck(Checkup checkup, DiagnosticResult diagnosis, CheckSettings settings = null, string pinnedSdkVersion = null)
		{
			Json.FixInfo fix = null;

			if (diagnosis.Status != Models.Status.Ok && diagnosis.HasSuggestion)
			{
				// The id flows into a host-executed (often elevated) fix invocation.
				// Workload checkup ids embed a manifest/environment-sourced version string,
				// so only vouch for ids that cannot smuggle argument or shell metacharacters,
				// and hand hosts an argument vector — never a pre-joined command string.
				var fixable = diagnosis.Suggestion.HasSolution && Json.JsonlOutput.IsSafeCheckupId(checkup.Id);

				fix = new Json.FixInfo
				{
					IssueId = checkup.Id,
					Description = string.IsNullOrEmpty(diagnosis.Suggestion.Description)
						? diagnosis.Suggestion.Name
						: $"{diagnosis.Suggestion.Name}: {diagnosis.Suggestion.Description}",
					AutoFixable = fixable,
					RequiresElevation = RequiresElevation(diagnosis.Suggestion),
					Args = fixable
						? BuildFixArguments(checkup.Id, settings, pinnedSdkVersion)
						: null,
				};
			}

			// Some checkups report a non-Ok status with no message (e.g. a workloads mismatch),
			// which renders as a bare card in hosts. Fall back to the suggestion text so the
			// JSON always carries a human-readable reason for a failed check.
			var message = diagnosis.Message;
			if (string.IsNullOrEmpty(message) && diagnosis.Status != Models.Status.Ok && diagnosis.HasSuggestion)
			{
				message = string.IsNullOrEmpty(diagnosis.Suggestion.Description)
					? diagnosis.Suggestion.Name
					: diagnosis.Suggestion.Description;
			}

			return new Json.HealthCheck
			{
				Id = checkup.Id,
				Name = checkup.Title,
				Status = Json.JsonlOutput.StatusName(diagnosis.Status),
				Message = message,
				CouldNotCheck = diagnosis.CouldNotCheck ? true : null,
				Fix = fix,
			};
		}

		/// <summary>
		/// A suggestion needs elevation when any of its solutions does — a fix applies them
		/// all, so the host must elevate for the strictest one. A suggestion with no
		/// solutions cannot be fixed at all, and reports false rather than an idle prompt.
		/// Evaluating each solution may probe the filesystem (writability of an SDK root),
		/// so a solution that throws is treated as elevation-requiring: the conservative
		/// answer, matching the base default.
		/// </summary>
		internal static bool RequiresElevation(Suggestion suggestion)
		{
			if (suggestion?.Solutions is not { } solutions)
				return false;

			foreach (var solution in solutions)
			{
				try
				{
					if (solution.RequiresElevation)
						return true;
				}
				catch (Exception ex) when (
					ex is IOException
					|| ex is UnauthorizedAccessException
					|| ex is SecurityException
					|| ex is NotSupportedException
					|| ex is CryptographicException)
				{
					// A probe can only fail on the filesystem/permission families above.
					// Treat any of them as "cannot prove it is user-writable" and keep the
					// conservative answer: a needless prompt beats a fix that cannot write.
					Util.Exception(ex);
					return true;
				}
			}

			return false;
		}

		private void CheckupStatusUpdated(object sender, CheckupStatusEventArgs e)
		{
			AnsiConsole.MarkupLine("  " + BuildCheckupStatusMarkup(e.Message, e.Status));

			if (Json.JsonlOutput.Enabled)
			{
				Json.JsonlOutput.Emit(new Json.CheckupProgressEvent
				{
					Id = e.Checkup?.Id,
					Message = e.Message,
					Status = e.Status.HasValue ? Json.JsonlOutput.StatusName(e.Status.Value) : null,
					Progress = e.Progress >= 0 ? e.Progress : (int?)null,
				});
			}
		}

#nullable enable
		internal static string BuildCheckupStatusMarkup(string? message, Models.Status? status)
		{
			var escaped = Markup.Escape(message ?? string.Empty);
			if (status == Models.Status.Error)
				return $"[red]{Icon.Error} {escaped}[/]";
			if (status == Models.Status.Warning)
				return $"[darkorange3_1]{Icon.Warning} {escaped}[/]";
			if (status == Models.Status.Ok)
				return $"[green]{Icon.Success} {escaped}[/]";
			return $"{Icon.ListItem} {escaped}";
		}
#nullable restore

		private void RemedyStatusUpdated(object sender, RemedyStatusEventArgs e)
		{
			AnsiConsole.MarkupLine("  " + Markup.Escape(e.Message));

			if (Json.JsonlOutput.Enabled)
				Json.JsonlOutput.Emit(new Json.FixProgressEvent { Id = _activeFixCheckupId, Message = e.Message });
		}
    }
}
