using DotNetCheck;
using DotNetCheck.Solutions;

namespace UnoCheck.Tests;

public class DotNetSdkScriptInstallSolutionTests
{
    [Fact]
    public void IsDirectoryWritableOrCreatable_UsesNearestExistingParent()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "uno-check-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var nestedPath = Path.Combine(tempDir, "not-created", "dotnet");

            Assert.True(DotNetSdkScriptInstallSolution.IsDirectoryWritableOrCreatable(nestedPath));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void IsDirectoryWritableOrCreatable_MissingPath_ReturnsFalse()
    {
        Assert.False(DotNetSdkScriptInstallSolution.IsDirectoryWritableOrCreatable(string.Empty));
    }

    [Fact]
    public void Windows_Arguments_Start_The_Script_As_A_File()
    {
        var args = DotNetSdkScriptInstallSolution.ScriptArguments(windows: true, @"C:\Temp\dotnet-install.ps1", @"C:\Users\John Doe\.dotnet", "10.0.108");

        Assert.Equal(
            ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "\"C:\\Temp\\dotnet-install.ps1\"", "-InstallDir", "\"C:\\Users\\John Doe\\.dotnet\"", "-Version", "10.0.108"],
            args);
    }

    [Fact]
    public void Unix_Arguments_Are_Passed_Unquoted_As_A_List()
    {
        var args = DotNetSdkScriptInstallSolution.ScriptArguments(windows: false, "/tmp/dotnet-install.sh", "/Users/John Doe/.dotnet", "10.0.108");

        Assert.Equal(["/tmp/dotnet-install.sh", "--install-dir", "/Users/John Doe/.dotnet", "--version", "10.0.108"], args);
    }

    [Fact]
    public async Task Windows_Script_Receives_A_Root_And_A_Script_Path_With_Spaces_Intact()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var folder = Path.Join(Path.GetTempPath(), "uno check " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var script = Path.Join(folder, "dotnet-install.ps1");
            File.WriteAllText(script, "param([string]$Channel, [string]$Quality, [string]$Version, [string]$InstallDir)\nWrite-Output \"$InstallDir|$Version\"\n");
            var root = @"C:\Users\John Doe\.dotnet";

            var result = await Util.WrapShellCommandWithSudo("powershell", DotNetSdkScriptInstallSolution.ScriptArguments(windows: true, script, root, "10.0.108"));

            Assert.True(result.Success, result.GetOutput());
            Assert.Contains($"{root}|10.0.108", result.StandardOutput);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
