using DotNetCheck;

namespace UnoCheck.Tests;

/// <summary>
/// With passwordless sudo, nothing in uno-check's output showed that a command ran as root, even
/// with <c>-v</c> (#673): on Linux and macOS the <c>SHELL:</c> line named a temporary script, not
/// the command in it, and sudo itself prints nothing. Verbose output now says so for every
/// command that runs as root, and the <c>SHELL:</c> line shows the command.
/// </summary>
public class ElevatedCommandLoggingTests : IDisposable
{
    readonly string _directory = Path.Combine(Path.GetTempPath(), "uno-check-tests", Guid.NewGuid().ToString("N"));
    readonly bool _verbose = Util.Verbose;
    readonly string? _logFile = Util.LogFile;

    public ElevatedCommandLoggingTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        Util.Verbose = _verbose;
        Util.LogFile = _logFile;
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData(nameof(Util.ElevationMethod.Sudo), "Running as root with sudo: ")]
    [InlineData(nameof(Util.ElevationMethod.MacOsAdministratorDialog), "Running as root through the macOS administrator dialog: ")]
    [InlineData(nameof(Util.ElevationMethod.Pkexec), "Running as root through pkexec: ")]
    public void BuildElevatedCommandLogLine_SaysHowTheCommandRunsAsRoot(string method, string expectedPrefix)
    {
        // Act
        var line = Util.BuildElevatedCommandLogLine(Enum.Parse<Util.ElevationMethod>(method), "env", ["DOTNET_CLI_UI_LANGUAGE=en-US", "/home/user/.dotnet/dotnet", "workload", "list"]);

        // Assert
        Assert.Equal(expectedPrefix + "env DOTNET_CLI_UI_LANGUAGE=en-US /home/user/.dotnet/dotnet workload list", line);
    }

    [Theory]
    [InlineData("/home/user/.dotnet/dotnet", "/home/user/.dotnet/dotnet")]
    [InlineData("--source=https://api.nuget.org/v3/index.json", "--source=https://api.nuget.org/v3/index.json")]
    [InlineData("/Users/My Name/.dotnet/dotnet", "'/Users/My Name/.dotnet/dotnet'")]
    [InlineData("mkdir -p /a && cp /b /a/c", "'mkdir -p /a && cp /b /a/c'")]
    [InlineData("it's", "'it'\"'\"'s'")]
    [InlineData("", "''")]
    public void FormatCommandLineForLog_QuotesOnlyWhatAShellWouldSplitOrExpand(string argument, string expected)
    {
        // Act
        var line = Util.FormatCommandLineForLog("cmd", [argument]);

        // Assert
        Assert.Equal("cmd " + expected, line);
    }

    [Fact]
    public void LogElevatedCommand_WritesTheLineInVerboseMode()
    {
        // Arrange
        var logFile = Path.Combine(_directory, "uno-check.log");
        Util.Verbose = true;
        Util.LogFile = logFile;

        // Act
        Util.LogElevatedCommand(Util.ElevationMethod.Sudo, "/home/user/.dotnet/dotnet", ["workload", "install", "android"]);

        // Assert
        Assert.Contains("Running as root with sudo: /home/user/.dotnet/dotnet workload install android", File.ReadAllText(logFile));
    }

    [Fact]
    public void LogElevatedCommand_WritesNothingOutsideVerboseMode()
    {
        // Arrange
        var logFile = Path.Combine(_directory, "uno-check.log");
        Util.Verbose = false;
        Util.LogFile = logFile;

        // Act
        Util.LogElevatedCommand(Util.ElevationMethod.Sudo, "/home/user/.dotnet/dotnet", ["workload", "install", "android"]);

        // Assert
        Assert.False(File.Exists(logFile));
    }

    [Fact]
    public void DescribeCommandForLog_ShowsTheScriptsCommandOnLinuxAndMacOS()
    {
        // Arrange: the sudo path runs the shell with the sudo command line as its argument.
        var options = new ShellProcessRunnerOptions("/bin/zsh", "-c 'sudo -n \"env\" workload list'");

        // Act
        var line = ShellProcessRunner.DescribeCommandForLog(options, isWindows: false);

        // Assert: what runs is the script's content, so the line names sudo instead of a temporary file.
        Assert.Equal(ShellProcessRunner.BuildShellScript(options.Executable, options.Args), line);
        Assert.Contains("sudo -n", line);
    }

    [Fact]
    public void DescribeCommandForLog_ShowsTheCommandAsBeforeOnWindows()
    {
        // Arrange
        var options = new ShellProcessRunnerOptions(@"C:\Program Files\dotnet\dotnet.exe", "workload list");

        // Act
        var line = ShellProcessRunner.DescribeCommandForLog(options, isWindows: true);

        // Assert
        Assert.Equal(@"C:\Program Files\dotnet\dotnet.exe workload list", line);
    }

    [Fact]
    public void DescribeCommandForLog_ShowsAnArgumentList()
    {
        // Arrange: the authorization dialogs pass their arguments as a list, which used to be left out.
        var options = new ShellProcessRunnerOptions("/usr/bin/pkexec", string.Empty)
        {
            UseSystemShell = false,
            ArgumentList = ["--keep-cwd", "/home/user/.dotnet/dotnet", "workload", "install", "android"],
        };

        // Act
        var line = ShellProcessRunner.DescribeCommandForLog(options, isWindows: false);

        // Assert
        Assert.Equal("/usr/bin/pkexec --keep-cwd /home/user/.dotnet/dotnet workload install android", line);
    }

    [Fact]
    public void DescribeCommandForLog_LeavesNoTrailingSpaceWithoutArguments()
    {
        // Arrange
        var options = new ShellProcessRunnerOptions("/usr/bin/true", string.Empty) { UseSystemShell = false };

        // Act
        var line = ShellProcessRunner.DescribeCommandForLog(options, isWindows: false);

        // Assert
        Assert.Equal("/usr/bin/true", line);
    }
}
