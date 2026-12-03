using System.ComponentModel;

using DotNetCheck;
using DotNetCheck.Models;
using DotNetCheck.Solutions;

namespace UnoCheck.Tests;

/// <summary>
/// The fix host reports success whenever <c>Implement</c> returns, so an install that did not
/// happen has to throw rather than only print the manual instructions.
/// </summary>
public class WinAppCliInstallSolutionTests
{
	[Fact]
	public async Task ASuccessfulInstallCompletesTheFix()
	{
		var sut = new WinAppCliInstallSolution(_ => Task.FromResult(Result(0)));

		await sut.Implement(new SharedState(), CancellationToken.None);
	}

	[Fact]
	public async Task ANonZeroWingetExitFailsTheFixWithItsOutput()
	{
		var sut = new WinAppCliInstallSolution(_ => Task.FromResult(Result(-1978335212, "No package found matching input criteria.")));

		var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.Implement(new SharedState(), CancellationToken.None));

		Assert.Contains(WinAppCliInstallSolution.ManualInstallMessage, ex.Message);
		Assert.Contains("No package found matching input criteria.", ex.Message);
	}

	[Fact]
	public async Task AMissingWingetFailsTheFixWithTheManualInstructions()
	{
		var sut = new WinAppCliInstallSolution(_ => throw new Win32Exception(2));

		var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.Implement(new SharedState(), CancellationToken.None));

		Assert.Equal(WinAppCliInstallSolution.ManualInstallMessage, ex.Message);
	}

	[Fact]
	public async Task AnUnrelatedStartFailureIsNotReportedAsAMissingWinget()
	{
		var sut = new WinAppCliInstallSolution(_ => throw new Win32Exception(5));

		await Assert.ThrowsAsync<Win32Exception>(() => sut.Implement(new SharedState(), CancellationToken.None));
	}

	[Fact]
	public async Task CancellationIsForwardedToWinget()
	{
		using CancellationTokenSource cancellation = new();
		var sut = new WinAppCliInstallSolution(token =>
		{
			Assert.Equal(cancellation.Token, token);
			cancellation.Cancel();
			return Task.FromResult(Result(-1));
		});

		var ex = await Assert.ThrowsAsync<OperationCanceledException>(() => sut.Implement(new SharedState(), cancellation.Token));

		Assert.Equal(cancellation.Token, ex.CancellationToken);
	}

	[Fact]
	public async Task ACanceledFixDoesNotStartWinget()
	{
		using CancellationTokenSource cancellation = new();
		cancellation.Cancel();
		var called = false;
		var sut = new WinAppCliInstallSolution(_ =>
		{
			called = true;
			return Task.FromResult(Result(0));
		});

		await Assert.ThrowsAsync<OperationCanceledException>(() => sut.Implement(new SharedState(), cancellation.Token));

		Assert.False(called);
	}

	[Fact]
	public void WingetIsPinnedToItsOwnSource()
		=> Assert.Contains("--source winget", WinAppCliInstallSolution.WingetArguments);

	[Fact]
	public void TheInstallDoesNotAskForElevation()
		=> Assert.False(new WinAppCliInstallSolution().RequiresElevation);

	private static ShellProcessRunner.ShellProcessResult Result(int exitCode, params string[] standardOutput)
		=> new([.. standardOutput], [], exitCode);
}
