using System.ComponentModel;
using System.Security;
using DotNetCheck;
using DotNetCheck.Checkups;
using DotNetCheck.Cli;
using DotNetCheck.DotNet;
using DotNetCheck.Models;

namespace UnoCheck.Tests;

/// <summary>A check that was refused access says it could not check, instead of reporting the tool missing.</summary>
public class AccessRefusedTests
{
    const string DeniedMessage = "Access to the path 'C:\\ProgramData\\dotnet\\workloads' is denied.";

    [Fact]
    public void IsAccessRefused_UnauthorizedAccess_IsRefused()
        => Assert.True(AccessRefused.IsAccessRefused(new UnauthorizedAccessException(DeniedMessage)));

    [Fact]
    public void IsAccessRefused_SecurityException_IsRefused()
        => Assert.True(AccessRefused.IsAccessRefused(new SecurityException("Requested registry access is not allowed.")));

    [Theory]
    [InlineData(5, true, true)]
    [InlineData(13, true, false)]
    [InlineData(13, false, true)]
    [InlineData(5, false, false)]
    [InlineData(2, true, false)]
    public void IsAccessDeniedCode_KnowsEachPlatformsCode(int code, bool windows, bool expected)
        => Assert.Equal(expected, AccessRefused.IsAccessDeniedCode(code, windows));

    [Fact]
    public void IsAccessRefused_ProcessStartDenied_IsRefused()
        => Assert.True(AccessRefused.IsAccessRefused(new Win32Exception(OperatingSystem.IsWindows() ? 5 : 13)));

    [Fact]
    public void IsAccessRefused_ProcessNotFound_IsNotRefused()
        => Assert.False(AccessRefused.IsAccessRefused(new Win32Exception(2)));

    [Fact]
    public void IsAccessRefused_WrappedInAnotherException_IsRefused()
    {
        var wrapped = new InvalidOperationException("The check failed.", new UnauthorizedAccessException(DeniedMessage));

        Assert.True(AccessRefused.IsAccessRefused(wrapped));
    }

    [Fact]
    public void IsAccessRefused_InsideAnAggregate_IsRefused()
    {
        var aggregate = new AggregateException(new IOException("Disk error."), new UnauthorizedAccessException(DeniedMessage));

        Assert.True(AccessRefused.IsAccessRefused(aggregate));
    }

    [Fact]
    public void IsAccessRefused_AnotherFailure_IsNotRefused()
        => Assert.False(AccessRefused.IsAccessRefused(new InvalidOperationException("Something else.")));

    [Fact]
    public void FindInOutput_ReturnsTheLineThatNamesTheRefusal()
    {
        string[] output =
        [
            "Workload list",
            "Unhandled exception: System.UnauthorizedAccessException: " + DeniedMessage,
            "   at System.IO.Strategies.FileStreamHelpers.ValidateHandle()",
        ];

        Assert.Equal(output[1], AccessRefused.FindInOutput(output));
    }

    [Fact]
    public void FindInOutput_PlainMessageWithoutTheExceptionName_IsFound()
    {
        string[] output = [DeniedMessage];

        Assert.Equal(DeniedMessage, AccessRefused.FindInOutput(output));
    }

    [Fact]
    public void FindInOutput_RefusedRegistryRead_IsFound()
    {
        string[] output = ["Get-ExecutionPolicy : Requested registry access is not allowed."];

        Assert.Equal(output[0], AccessRefused.FindInOutput(output));
    }

    [Fact]
    public void FindInOutput_LocalizedPowerShellRefusal_ReturnsItsMessage()
    {
        string[] output =
        [
            "Get-ExecutionPolicy : Acesso ao Registro solicitado não é permitido.",
            "No linha:1 caractere:1",
            "+ Get-ExecutionPolicy -Scope CurrentUser",
            "+ ~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~",
            "    + CategoryInfo          : NotSpecified: (:) [Get-ExecutionPolicy], SecurityException",
            "    + FullyQualifiedErrorId : System.Security.SecurityException,Microsoft.PowerShell.Commands.GetExecutionPolicyCommand",
        ];

        Assert.Equal(output[0], AccessRefused.FindInOutput(output));
    }

    [Fact]
    public void FindInOutput_SecurityExceptionOnItsOwnLine_IsFound()
    {
        string[] output = ["Unhandled exception: System.Security.SecurityException: Acesso ao Registro solicitado não é permitido."];

        Assert.Equal(output[0], AccessRefused.FindInOutput(output));
    }

    [Fact]
    public void FindInOutput_PowerShellExecutionPolicyError_IsNotARefusal()
    {
        string[] output =
        [
            "File C:\\Users\\someone\\Documents\\WindowsPowerShell\\profile.ps1 cannot be loaded because running scripts is disabled on this system.",
            "    + CategoryInfo          : SecurityError: (:) [], PSSecurityException",
            "    + FullyQualifiedErrorId : UnauthorizedAccess",
        ];

        Assert.Null(AccessRefused.FindInOutput(output));
    }

    [Fact]
    public void FindInOutput_AnEarlierRecord_ReportsTheMessageOfTheRefusedOne()
    {
        string[] output =
        [
            "#< CLIXML",
            "Some-Warning : An unrelated record.",
            "    + CategoryInfo          : NotSpecified: (:) [Some-Warning], InvalidOperationException",
            "    + FullyQualifiedErrorId : Unrelated",
            "",
            "Get-ExecutionPolicy : Acesso ao Registro solicitado não é permitido.",
            "    + CategoryInfo          : NotSpecified: (:) [Get-ExecutionPolicy], SecurityException",
            "    + FullyQualifiedErrorId : System.Security.SecurityException,Microsoft.PowerShell.Commands.GetExecutionPolicyCommand",
        ];

        Assert.Equal(output[5], AccessRefused.FindInOutput(output));
    }

    [Fact]
    public void FindInOutput_ClixmlBeforeTheRecord_IsSkipped()
    {
        string[] output =
        [
            "#< CLIXML",
            "Get-ExecutionPolicy : Acesso ao Registro solicitado não é permitido.",
            "    + FullyQualifiedErrorId : System.Security.SecurityException,Microsoft.PowerShell.Commands.GetExecutionPolicyCommand",
        ];

        Assert.Equal(output[1], AccessRefused.FindInOutput(output));
    }

    [Fact]
    public void Summarize_DropsInvisibleFormatCharacters()
        => Assert.Equal("refused here", AccessRefused.Summarize("refused\u202E here\u200B"));

    [Fact]
    public void Summarize_KeepsTheRefusalAndDropsWhatPrecedesIt()
        => Assert.Equal(DeniedMessage, AccessRefused.Summarize("Unhandled exception: System.UnauthorizedAccessException: " + DeniedMessage));

    [Fact]
    public void Summarize_DropsControlCharacters()
        => Assert.Equal("refused here", AccessRefused.Summarize("refused\u001b here\r\n"));

    [Fact]
    public void Summarize_BoundsTheLength()
    {
        var summary = AccessRefused.Summarize(new string('x', AccessRefused.MaxDetailLength + 50));

        Assert.Equal(AccessRefused.MaxDetailLength + 1, summary.Length);
        Assert.EndsWith("…", summary);
    }

    // #659: a refusal named in a warning before the command failed for another reason is not why it failed.
    [Fact]
    public void FindInOutput_RefusalOnlyInAnEarlierWarning_IsNull()
    {
        string[] output =
        [
            "Warning: could not write the first-run sentinel: System.UnauthorizedAccessException: " + DeniedMessage,
            "Unable to load the service index for source https://api.nuget.org/v3/index.json.",
        ];

        Assert.Null(AccessRefused.FindInOutput(output));
    }

    [Fact]
    public void FindInOutput_PowerShellRefusalFollowedByAnotherRecord_IsNull()
    {
        string[] output =
        [
            "Get-ExecutionPolicy : Requested registry access is not allowed.",
            "    + CategoryInfo          : NotSpecified: (:) [Get-ExecutionPolicy], SecurityException",
            "    + FullyQualifiedErrorId : System.Security.SecurityException,Microsoft.PowerShell.Commands.GetExecutionPolicyCommand",
            "",
            "Some-Command : The operation has timed out.",
            "    + CategoryInfo          : OperationTimeout: (:) [Some-Command], TimeoutException",
            "    + FullyQualifiedErrorId : Timeout",
        ];

        Assert.Null(AccessRefused.FindInOutput(output));
    }

    [Fact]
    public void FindInOutput_RefusalAsTheInnerExceptionWithALocalizedStackTrace_IsFound()
    {
        string[] output =
        [
            "Unhandled exception. System.IO.IOException: The workload set could not be read.",
            " ---> System.UnauthorizedAccessException: " + DeniedMessage,
            "   em System.IO.Strategies.FileStreamHelpers.ValidateHandle()",
            "   --- End of inner exception stack trace ---",
            "   em Microsoft.DotNet.Workloads.Workload.List.WorkloadListCommand.Execute()",
            "",
        ];

        Assert.Equal(output[1], AccessRefused.FindInOutput(output));
    }

    // Deliberate: a line after the refusal means something else ended the run, so the check stays an error rather
    // than claiming the refusal; spec 003 states the trade-off.
    [Fact]
    public void FindInOutput_RefusalFollowedByASummaryLine_IsNull()
    {
        string[] output =
        [
            "Unhandled exception: System.UnauthorizedAccessException: " + DeniedMessage,
            "Workload update failed.",
        ];

        Assert.Null(AccessRefused.FindInOutput(output));
    }

    [Fact]
    public void FindInOutput_AllIndentedOutput_CountsOnlyTheLastLine()
    {
        string[] output =
        [
            "  warning: System.UnauthorizedAccessException: " + DeniedMessage,
            "  Unable to load the service index for source https://api.nuget.org/v3/index.json.",
        ];

        Assert.Null(AccessRefused.FindInOutput(output));
    }

    [Fact]
    public void FindInOutput_ClixmlAfterTheRecord_IsSkipped()
    {
        string[] output =
        [
            "Get-ExecutionPolicy : Requested registry access is not allowed.",
            "    + FullyQualifiedErrorId : System.Security.SecurityException,Microsoft.PowerShell.Commands.GetExecutionPolicyCommand",
            "#< CLIXML",
            "<Objs Version=\"1.1.0.1\" xmlns=\"http://schemas.microsoft.com/powershell/2004/04\"><Obj S=\"progress\" RefId=\"0\" /></Objs>",
        ];

        Assert.Equal(output[0], AccessRefused.FindInOutput(output));
    }

    [Fact]
    public void WorkloadCommandFailure_RefusalOnlyInAWarning_KeepsTheCommandFailedError()
    {
        string[] output =
        [
            "Warning: could not write the first-run sentinel: System.UnauthorizedAccessException: " + DeniedMessage,
            "Unable to load the service index for source https://api.nuget.org/v3/index.json.",
        ];

        var thrown = Assert.ThrowsAny<Exception>(
            () => DotNetWorkloadManager.ThrowWorkloadCommandFailed(WorkloadList, output, windows: true));

        Assert.IsNotType<UnauthorizedAccessException>(thrown);
    }

    [Fact]
    public void FindInOutput_NoRefusal_IsNull()
        => Assert.Null(AccessRefused.FindInOutput(["Workload command failed.", "Exit code 1"]));

    [Fact]
    public void IsReadRefused_FolderRefusesToBeListed_IsRefused()
        => Assert.True(AccessRefused.IsReadRefused("folder", _ => throw new UnauthorizedAccessException(DeniedMessage)));

    [Fact]
    public void IsReadRefused_FolderDoesNotExist_IsNotRefused()
        => Assert.False(AccessRefused.IsReadRefused("folder", _ => throw new DirectoryNotFoundException()));

    [Fact]
    public void IsReadRefused_FolderCanBeListed_IsNotRefused()
        => Assert.False(AccessRefused.IsReadRefused("folder", _ => ["a", "b"]));

    [Fact]
    public void Result_IsAWarningWithNoFix_ThatSaysItCouldNotCheck()
    {
        var checkup = new GitCheckup();

        var result = AccessRefused.Result(checkup, DeniedMessage);

        Assert.Equal(Status.Warning, result.Status);
        Assert.False(result.HasSuggestion);
        Assert.Equal("Could not check: " + DeniedMessage, result.Message);
    }

    [Fact]
    public void DiagnoseFailure_AccessRefused_CouldNotCheck()
    {
        var checkup = new GitCheckup();

        var result = CheckCommand.DiagnoseFailure(checkup, new UnauthorizedAccessException(DeniedMessage), windows: true);

        Assert.Equal(Status.Warning, result.Status);
        Assert.False(result.HasSuggestion);
        Assert.Equal("Could not check: " + DeniedMessage, result.Message);
    }

    [Fact]
    public void DiagnoseFailure_WindowsAccessDeniedCode_CouldNotCheck_OnAnyHost()
    {
        var checkup = new GitCheckup();

        var result = CheckCommand.DiagnoseFailure(checkup, new System.ComponentModel.Win32Exception(5), windows: true);

        Assert.True(result.CouldNotCheck);
    }

    [Fact]
    public void DiagnoseFailure_WrappedRefusal_NamesTheRefusalNotTheWrapper()
    {
        var checkup = new GitCheckup();
        var wrapped = new InvalidOperationException("The check failed.", new UnauthorizedAccessException(DeniedMessage));

        var result = CheckCommand.DiagnoseFailure(checkup, wrapped, windows: true);

        Assert.Equal("Could not check: " + DeniedMessage, result.Message);
    }

    [Fact]
    public void DiagnoseFailure_OffWindows_ARefusalStaysAnError()
    {
        var checkup = new GitCheckup();

        var result = CheckCommand.DiagnoseFailure(checkup, new UnauthorizedAccessException(DeniedMessage), windows: false);

        Assert.Equal(Status.Error, result.Status);
        Assert.False(result.CouldNotCheck);
    }

    [Fact]
    public void DiagnoseFailure_RefusedWorkloadCommand_StillNamesTheCommand()
    {
        var thrown = Assert.Throws<UnauthorizedAccessException>(
            () => DotNetWorkloadManager.ThrowWorkloadCommandFailed(WorkloadList, RefusedWorkloadOutput, windows: true));

        var result = CheckCommand.DiagnoseFailure(new GitCheckup(), thrown, windows: true);

        Assert.Equal($"Could not check: {DeniedMessage} (from `{WorkloadList}`)", result.Message);
    }

    [Fact]
    public void DiagnoseFailure_AnotherFailure_StaysAnError()
    {
        var checkup = new GitCheckup();

        var result = CheckCommand.DiagnoseFailure(checkup, new InvalidOperationException("Something else."), windows: true);

        Assert.Equal(Status.Error, result.Status);
        Assert.Equal("Something else.", result.Message);
    }

    [Fact]
    public void VisualStudio_NothingFoundAndSetupStateRefused_CouldNotCheck()
    {
        var checkup = new VisualStudioWindowsCheckup();

        var result = checkup.NothingFoundResult(setupStateReadRefused: true);

        Assert.Equal(Status.Warning, result.Status);
        Assert.False(result.HasSuggestion);
        Assert.StartsWith("Could not check:", result.Message);
        Assert.Contains(VisualStudioWindowsCheckup.SetupStateFolder, result.Message);
    }

    [Fact]
    public void VisualStudio_NothingFoundAndSetupStateReadable_IsNotInstalled()
    {
        var checkup = new VisualStudioWindowsCheckup();

        var result = checkup.NothingFoundResult(setupStateReadRefused: false);

        Assert.Equal(Status.Warning, result.Status);
        Assert.False(result.CouldNotCheck);
        Assert.Null(result.Message);
    }

    [Fact]
    public void VisualStudioWorkloads_MissingAndSetupStateRefused_CouldNotCheck()
    {
        var checkup = new VSWinWorkloadsCheckup();

        var result = checkup.MissingWorkloadsResult(setupStateReadRefused: true);

        Assert.Equal(Status.Warning, result.Status);
        Assert.False(result.HasSuggestion);
        Assert.StartsWith("Could not check:", result.Message);
    }

    [Fact]
    public void VisualStudioWorkloads_MissingAndSetupStateReadable_AsksToInstallThem()
    {
        var checkup = new VSWinWorkloadsCheckup();

        var result = checkup.MissingWorkloadsResult(setupStateReadRefused: false);

        Assert.Equal(Status.Error, result.Status);
        Assert.True(result.HasSuggestion);
    }

    const string WorkloadList = "dotnet workload list --machine-readable";
    static readonly string[] RefusedWorkloadOutput = ["Unhandled exception: System.UnauthorizedAccessException: " + DeniedMessage];

    [Fact]
    public void WorkloadCommandFailure_OnWindows_OutputNamesARefusal_ThrowsAccessRefused()
    {
        var thrown = Assert.Throws<UnauthorizedAccessException>(
            () => DotNetWorkloadManager.ThrowWorkloadCommandFailed(WorkloadList, RefusedWorkloadOutput, windows: true));

        Assert.Equal($"{DeniedMessage} (from `{WorkloadList}`)", thrown.Message);
    }

    [Fact]
    public void WorkloadCommandFailure_OffWindows_ARefusalStaysAnError()
    {
        var thrown = Assert.ThrowsAny<Exception>(
            () => DotNetWorkloadManager.ThrowWorkloadCommandFailed(WorkloadList, RefusedWorkloadOutput, windows: false));

        Assert.IsNotType<UnauthorizedAccessException>(thrown);
        Assert.Equal($"Workload command failed: `{WorkloadList}`", thrown.Message);
    }

    [Fact]
    public void WorkloadCommandFailure_AnotherFailure_KeepsTheCommandFailedError()
    {
        var thrown = Assert.ThrowsAny<Exception>(
            () => DotNetWorkloadManager.ThrowWorkloadCommandFailed(WorkloadList, ["Exit code 1"], windows: true));

        Assert.IsNotType<UnauthorizedAccessException>(thrown);
        Assert.Equal($"Workload command failed: `{WorkloadList}`", thrown.Message);
    }

    [Fact]
    public void PowerShellPolicy_FailureThatNamesARefusal_CouldNotCheck()
    {
        var result = new PSExecutionPolicyCheckup().FailedResult(["Get-ExecutionPolicy : Requested registry access is not allowed."]);

        Assert.True(result.CouldNotCheck);
        Assert.StartsWith("Could not check:", result.Message);
    }

    [Fact]
    public void PowerShellPolicy_FailureDetails_NameTheExitCodeAndBothOutputs()
    {
        var details = PSExecutionPolicyCheckup.FailureDetails(1, ["out line"], ["err line 1", "err line 2"]);

        Assert.Equal(
            "PowerShell execution policy: powershell exited with code 1." + Environment.NewLine
            + "stdout:" + Environment.NewLine + "out line" + Environment.NewLine
            + "stderr:" + Environment.NewLine + "err line 1" + Environment.NewLine + "err line 2",
            details);
    }

    [Fact]
    public void PowerShellPolicy_AnotherFailure_StaysAnError()
    {
        var result = new PSExecutionPolicyCheckup().FailedResult(["The term 'Get-ExecutionPolicy' is not recognized."]);

        Assert.Equal(Status.Error, result.Status);
        Assert.False(result.CouldNotCheck);
    }

    [Fact]
    public void HealthCheck_ForACheckThatCouldNotLook_IsAFlaggedWarningWithNoFix()
    {
        var checkup = new GitCheckup();

        var check = CheckCommand.BuildHealthCheck(checkup, AccessRefused.Result(checkup, DeniedMessage));

        Assert.Equal("warning", check.Status);
        Assert.True(check.CouldNotCheck);
        Assert.Null(check.Fix);
        Assert.Equal("Could not check: " + DeniedMessage, check.Message);
    }

    [Fact]
    public void HealthCheck_ForAnOrdinaryWarning_CarriesNoFlag()
    {
        var checkup = new GitCheckup();

        var check = CheckCommand.BuildHealthCheck(checkup, new DiagnosticResult(Status.Warning, checkup, "Something to look at."));

        Assert.Null(check.CouldNotCheck);
    }

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 1)]
    [InlineData(true, true, 1)]
    public void ExitCode_IsNotSuccessWhenAnythingFailedOrCouldNotBeChecked(bool hasErrors, bool hasUnchecked, int expected)
        => Assert.Equal(expected, CheckCommand.ExitCodeFor(hasErrors, hasUnchecked));

    [Fact]
    public void DependencySkipReason_SaysWhenTheDependencyCouldNotBeChecked()
    {
        Assert.Equal("The dependent check openjdk could not be checked", CheckCommand.DependencySkipReason("openjdk", dependencyCouldNotCheck: true));
        Assert.Equal("The dependent check openjdk is required first", CheckCommand.DependencySkipReason("openjdk", dependencyCouldNotCheck: false));
    }

    [Fact]
    public void Result_IsMarkedAsNotChecked()
        => Assert.True(AccessRefused.Result(new GitCheckup(), DeniedMessage).CouldNotCheck);

    [Fact]
    public void OrdinaryResult_IsNotMarkedAsNotChecked()
        => Assert.False(new DiagnosticResult(Status.Warning, new GitCheckup(), "Something to look at.").CouldNotCheck);

    [Theory]
    [InlineData(null, false, true)]
    [InlineData(Status.Error, false, true)]
    [InlineData(Status.Warning, true, true)]
    [InlineData(Status.Warning, false, false)]
    [InlineData(Status.Ok, false, false)]
    public void DependencyBlocksDependents_WhenItFailedWasNotRunOrCouldNotBeChecked(Status? status, bool couldNotCheck, bool expected)
        => Assert.Equal(expected, CheckCommand.DependencyBlocksDependents(status, couldNotCheck));
}
