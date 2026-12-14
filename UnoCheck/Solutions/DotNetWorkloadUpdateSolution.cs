using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using DotNetCheck.DotNet;
using DotNetCheck.Models;

namespace DotNetCheck.Solutions
{
	/// <summary>
	/// Runs <c>dotnet workload update</c> with an explicit muxer so the update targets the
	/// intended .NET root — on multi-root machines a bare <c>dotnet</c> would hit whatever PATH
	/// resolves first, which is precisely the failure mode this solution repairs (see
	/// <see cref="Checkups.DotNetTargetingPackAlignmentCheckup"/>).
	/// </summary>
	public class DotNetWorkloadUpdateSolution : Solution
	{
		private readonly string _dotnetExePath;

		public DotNetWorkloadUpdateSolution(string dotnetExePath)
		{
			_dotnetExePath = dotnetExePath;
		}

		/// <summary>
		/// Workload manifests are written under the .NET root that owns this muxer, so the
		/// answer follows that root's writability: a machine-wide SDK needs elevation, a
		/// user-local one does not. A root that installs workloads per user (a
		/// <c>metadata/workloads/&lt;band&gt;/userlocal</c> marker, as in Ubuntu's apt SDK) never
		/// does: under sudo the update would go to root's home instead of the user's (#609).
		/// </summary>
		public override bool RequiresElevation
		{
			get
			{
				var dotnetRoot = Path.GetDirectoryName(_dotnetExePath) ?? _dotnetExePath;
				return RequiresElevationFor(HasUserLocalWorkloadMarker(dotnetRoot), Util.IsDirectoryWritable(dotnetRoot));
			}
		}

		internal static bool RequiresElevationFor(bool hasUserLocalMarker, bool isRootWritable)
			=> !hasUserLocalMarker && !isRootWritable;

		// shortcut: any band's marker counts, because the CLI can roll forward to another band than the
		// requested SDK's; checking only the band in use needs the newest SDK band of the root (#609).
		internal static bool HasUserLocalWorkloadMarker(string dotnetRoot)
		{
			var workloads = Path.Join(dotnetRoot, "metadata", "workloads");
			return Directory.Exists(workloads)
				&& Directory.EnumerateDirectories(workloads).Any(band => File.Exists(Path.Join(band, "userlocal")));
		}

		/// <summary>
		/// macOS/Linux elevate the command itself (sudo or the authorization dialog); Windows
		/// elevates the whole fix child from <see cref="RequiresElevation"/> instead.
		/// </summary>
		internal static bool ShouldRunElevated(bool isWindows, bool requiresElevation)
			=> !isWindows && requiresElevation;

		public override async Task Implement(SharedState sharedState, CancellationToken cancellationToken)
		{
			await base.Implement(sharedState, cancellationToken);

			ReportStatus($"Running '{_dotnetExePath} workload update'...");

			// Both paths use the resolved muxer. Protected macOS/Linux roots use the
			// elevation helper, which quotes the command and arguments for its shell;
			// other roots run the muxer directly without a shell. Both capture output.
			var result = ShouldRunElevated(Util.IsWindows, RequiresElevation)
				? await DotNetWorkloadManager.RunWithSudoAsync(_dotnetExePath, workingDir: null, cancellationToken, new[] { "workload", "update" })
				: await Task.Run(
					() => new ShellProcessRunner(new ShellProcessRunnerOptions(_dotnetExePath, "workload update", cancellationToken) { Verbose = true, UseSystemShell = false }).WaitForExit(),
					cancellationToken);

			if (result.Success)
			{
				ReportStatus("Workload manifests updated.");
			}
			else
			{
				// Throwing lets the fix runner surface the remediation failure instead of
				// reporting "Fix applied" for an update that did not happen.
				throw new Exception(BuildFailureMessage(_dotnetExePath, result.ExitCode, result.StandardOutput.Concat(result.StandardError)));
			}
		}

		/// <summary>
		/// The actionable reason (permissions, corrupted manifests, missing SDK band, ...)
		/// lives in the process output, so the failure message carries its tail alongside
		/// the exit code.
		/// </summary>
		internal static string BuildFailureMessage(string dotnetExePath, int exitCode, IEnumerable<string> outputLines)
		{
			var tail = string.Join(Environment.NewLine,
				outputLines.Where(line => !string.IsNullOrWhiteSpace(line)).TakeLast(10));

			return $"'{dotnetExePath} workload update' exited with code {exitCode}."
				+ (tail.Length == 0 ? string.Empty : $" Output:{Environment.NewLine}{tail}");
		}
	}
}
