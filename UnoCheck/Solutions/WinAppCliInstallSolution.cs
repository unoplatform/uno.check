#nullable enable

using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

using DotNetCheck.Models;

namespace DotNetCheck.Solutions
{
	public class WinAppCliInstallSolution : Solution
	{
		// --source pins the winget source: -e only makes the ID exact, and a duplicate ID in another
		// configured source would otherwise stop the unattended install.
		internal const string WingetArguments =
			"install --id Microsoft.WinAppCli -e --source winget --accept-source-agreements --accept-package-agreements";

		internal const string ManualInstallMessage =
			"Failed to install WinApp CLI via winget. " +
			"Please install it manually with 'winget install Microsoft.WinAppCli' or 'npm install -g @microsoft/winappcli'.";

		// winget is absent on older Windows builds and on Windows Server images, where Process.Start
		// throws instead of returning an exit code. See the matching codes in WinAppCliCheckup.
		private const int ErrorFileNotFound = 2;
		private const int ErrorPathNotFound = 3;

		private readonly Func<CancellationToken, Task<ShellProcessRunner.ShellProcessResult>> runWinget;

		public WinAppCliInstallSolution()
			: this(token => new ShellProcessRunner(new("winget", WingetArguments, token) { Verbose = true }).WaitForExitAsync())
		{
		}

		internal WinAppCliInstallSolution(Func<CancellationToken, Task<ShellProcessRunner.ShellProcessResult>> runWinget)
			=> this.runWinget = runWinget;

		/// <summary>The CLI installs per user; winget raises its own prompt if an installer ever needs one.</summary>
		public override bool RequiresElevation => false;

		public override async Task Implement(SharedState sharedState, CancellationToken cancellationToken)
		{
			await base.Implement(sharedState, cancellationToken);
			cancellationToken.ThrowIfCancellationRequested();

			ReportStatus("Installing WinApp CLI via winget...");

			ShellProcessRunner.ShellProcessResult result;

			try
			{
				result = await runWinget(cancellationToken);
			}
			catch (Win32Exception ex) when (ex.NativeErrorCode is ErrorFileNotFound or ErrorPathNotFound)
			{
				throw new InvalidOperationException(ManualInstallMessage, ex);
			}

			cancellationToken.ThrowIfCancellationRequested();

			if (!result.Success)
			{
				throw new InvalidOperationException(
					ManualInstallMessage + Environment.NewLine + Util.BuildCommandFailureMessage("Installing WinApp CLI via winget", result));
			}

			ReportStatus("WinApp CLI was installed.");
		}
	}
}
