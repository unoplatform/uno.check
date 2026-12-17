using DotNetCheck;
using DotNetCheck.Checkups;
using DotNetCheck.Cli;
using DotNetCheck.Models;

namespace UnoCheck.Tests;

/// <summary>
/// The macOS package and the Windows installer each write to one fixed root. For any other examined root, running
/// them reports success and the next check still finds the SDK missing, so no fix is offered and the user is told
/// where the SDK has to go instead.
/// </summary>
public class DotNetSdkManualInstallTests
{
    const string ProgramFiles = @"C:\Program Files";
    const string Sdks = "(10.0.108)";

    [Theory]
    [InlineData("/Users/someone/.dotnet", Platform.OSX)]
    [InlineData("/usr/local/share/dotnet/x64", Platform.OSX)]
    [InlineData(@"C:\Users\someone\.dotnet", Platform.Windows)]
    [InlineData(@"C:\Program Files (x86)\dotnet", Platform.Windows)]
    public void A_Root_The_Installer_Does_Not_Write_To_Gets_Instructions_And_No_Fix(string examinedRoot, Platform platform)
    {
        var suggestion = DotNetCheckup.ManualInstallSuggestion(Sdks, examinedRoot, platform, ci: false, ProgramFiles);

        Assert.NotNull(suggestion);
        Assert.False(suggestion.HasSolution);
        Assert.Contains(examinedRoot, suggestion.Name);
        Assert.Contains(examinedRoot, suggestion.Description);
        Assert.Contains(DotNetCheckup.InstallerRoot(platform, ci: false, ProgramFiles), suggestion.Description);
        Assert.Contains("architecture", suggestion.Description);
        Assert.Contains("--dotnet", suggestion.Description);
    }

    [Theory]
    [InlineData("/usr/local/share/dotnet", Platform.OSX)]
    [InlineData("/usr/local/share/dotnet/", Platform.OSX)]
    [InlineData("/USR/local/share/dotnet", Platform.OSX)]
    [InlineData(@"C:\Program Files\dotnet", Platform.Windows)]
    [InlineData(@"c:\program files\dotnet\", Platform.Windows)]
    public void The_Installer_Root_Keeps_The_Installer(string examinedRoot, Platform platform)
    {
        Assert.Null(DotNetCheckup.ManualInstallSuggestion(Sdks, examinedRoot, platform, ci: false, ProgramFiles));
    }

    [Theory]
    [InlineData("/home/someone/.dotnet", Platform.Linux, false)]
    [InlineData("/Users/runner/.dotnet", Platform.OSX, true)]
    [InlineData(@"C:\hostedtoolcache\dotnet", Platform.Windows, true)]
    public void Linux_And_CI_Keep_The_Script_Which_Installs_Into_The_Examined_Root(string examinedRoot, Platform platform, bool ci)
    {
        Assert.Null(DotNetCheckup.ManualInstallSuggestion(Sdks, examinedRoot, platform, ci, ProgramFiles));
    }

    [Fact]
    public void A_Root_With_Markup_Characters_Is_Escaped_For_The_Console()
    {
        var suggestion = DotNetCheckup.ManualInstallSuggestion(Sdks, "/Users/someone/[sdk]", Platform.OSX, ci: false, ProgramFiles);

        Assert.Contains("/Users/someone/[[sdk]]", suggestion.Description);
    }

    [Fact]
    public void A_Host_Is_Given_The_Root_Itself_Not_Its_Console_Markup()
    {
        var checkup = new DotNetCheckup();
        var suggestion = DotNetCheckup.ManualInstallSuggestion(Sdks, "/Users/someone/[sdk]", Platform.OSX, ci: false, ProgramFiles);

        var check = CheckCommand.BuildHealthCheck(checkup, new DiagnosticResult(Status.Error, checkup, "missing", suggestion));

        Assert.Contains("/Users/someone/[sdk]", check.Fix.Description);
        Assert.DoesNotContain("[[", check.Fix.Description);
        Assert.False(check.Fix.AutoFixable);
    }

    [Theory]
    [InlineData("See [underline]https://example.org[/] for details", "See https://example.org for details")]
    [InlineData("a [ that is not markup", "a [ that is not markup")]
    [InlineData(null, null)]
    public void Plain_Text_Drops_Markup_And_Keeps_Text_That_Is_Not_Markup(string markup, string expected)
    {
        Assert.Equal(expected, CheckCommand.PlainText(markup));
    }
}
