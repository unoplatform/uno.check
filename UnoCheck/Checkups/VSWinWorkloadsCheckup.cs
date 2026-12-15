#nullable enable

using DotNetCheck.Manifest;
using DotNetCheck.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DotNetCheck.Checkups
{
	/// <summary>
	/// Checks that requisite VS workloads are installed
	/// </summary>
	public class VSWinWorkloadsCheckup : Checkup
	{
		public override string Id => "vswinworkloads";

		public override string Title => "Visual Studio Workloads";

		public override bool IsPlatformSupported(Platform platform) => platform == Platform.Windows;

		public override bool ShouldExamine(SharedState history) => Manifest?.Check?.VSWindows?.Workloads != null;

		public override TargetPlatform GetApplicableTargets(Manifest.Manifest manifest)
		{
			if (!(manifest?.Check?.VSWindows?.Workloads is { } workloads))
			{
				return TargetPlatform.All;
			}

			var output = TargetPlatform.None;
			foreach (var workload in workloads)
			{
				output |= GetApplicableTargetsForWorkload(workload);
			}
			return output;
		}

		private TargetPlatform GetApplicableTargetsForWorkload(VSWinWorkload workload)
		{
			var output = TargetPlatform.None;
			if (workload.RequiredBy is { } requiredBy)
			{
				foreach (var targetFlag in requiredBy)
				{
					var target = TargetPlatformHelper.GetTargetPlatformFromFlag(targetFlag);
					output |= target;
				}
			}

			return output;
		}

		public override async Task<DiagnosticResult> Examine(SharedState history)
		{
			if (!(Manifest?.Check?.VSWindows?.Workloads is { } workloads))
			{
				return DiagnosticResult.Ok(this);
			}

			history.TryGetState<TargetPlatform>(StateKey.EntryPoint, StateKey.TargetPlatforms, out var activeTargetPlatforms);
			var missingWorkloads = new List<VSWinWorkload>();
			foreach (var workload in workloads)
			{
				if (workload.Id == null)
				{
					continue;
				}

				var workloadTargets = GetApplicableTargetsForWorkload(workload);
				if ((activeTargetPlatforms & workloadTargets) == TargetPlatform.None)
				{
					continue;
				}

				var supportedInstalls = await VisualStudioWindowsCheckup.GetWindowsInfo(workload.Id);
				if (supportedInstalls.Any())
				{
					var installsStr = string.Join(", ", supportedInstalls.Select(vs => vs.Version));
					ReportStatus($"{workload.Name ?? workload.Id} is installed ({installsStr})", Status.Ok);
				}
				else
				{
					// Asked on the first empty answer, before any workload is reported as missing.
					if (missingWorkloads.Count == 0 && VisualStudioWindowsCheckup.IsSetupStateReadRefused())
						return MissingWorkloadsResult(setupStateReadRefused: true);

					ReportStatus($"{workload.Name ?? workload.Id} is not installed", Status.Error);
					missingWorkloads.Add(workload);
				}
			}

			if (missingWorkloads.Count == 0)
			{
				return DiagnosticResult.Ok(this);
			}
			else
			{
				return MissingWorkloadsResult(setupStateReadRefused: false);
			}
		}

		internal DiagnosticResult MissingWorkloadsResult(bool setupStateReadRefused)
		{
			if (setupStateReadRefused)
				return VisualStudioWindowsCheckup.SetupStateResult(this, AppContainer.IsCurrentProcess, "Visual Studio workloads can't be listed");

			// TODO: automatically install with vs_installer
			return new DiagnosticResult(
				Status.Error,
				this,
				prescription: new Suggestion("Install missing workloads",
				"Some required workloads were not found. You should run Visual Studio Installer to install the missing workloads.")
			);
		}
	}
}
