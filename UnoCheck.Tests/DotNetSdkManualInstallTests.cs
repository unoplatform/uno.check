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
    public void Recommend_The_Existing_Manager_Before_The_Script_For_Unmanaged_Installs()
    {
        var suggestion = DotNetCheckup.ManualInstallSuggestion(Sdks, "/opt/homebrew/opt/dotnet/libexec", Platform.OSX, ci: false, ProgramFiles);

        Assert.NotNull(suggestion);
        Assert.Contains("Homebrew, dotnetup, or another tool", suggestion.Description);
        Assert.Contains("use that tool to install the SDK", suggestion.Description);
        Assert.Contains("For an unmanaged installation, use the dotnet-install script", suggestion.Description);
        Assert.True(suggestion.Description.IndexOf("use that tool", StringComparison.Ordinal)
            < suggestion.Description.IndexOf("dotnet-install", StringComparison.Ordinal));
    }

    [Fact]
    public void A_Root_With_Markup_Characters_Is_Escaped_For_The_Console()
    {
        var suggestion = DotNetCheckup.ManualInstallSuggestion(Sdks, @"C:\Users\someone\[sdk]", Platform.Windows, ci: false, @"C:\[Programs]");

        var (name, description) = CheckCommand.BuildSuggestionMarkup(suggestion);

        Assert.Contains(@"C:\Users\someone\[[sdk]]", name);
        Assert.Contains(@"C:\[[Programs]]\dotnet", description);
    }

    [Fact]
    public void A_Host_Is_Given_The_Root_Itself_Not_Its_Console_Markup()
    {
        var checkup = new DotNetCheckup();
        var suggestion = DotNetCheckup.ManualInstallSuggestion(Sdks, "/Users/someone/[sdk]", Platform.OSX, ci: false, ProgramFiles);

        var check = CheckCommand.BuildHealthCheck(checkup, new DiagnosticResult(Status.Error, checkup, "missing", suggestion));

        Assert.NotNull(check.Fix);
        Assert.Equal($"{suggestion.Name}: {suggestion.Description}", check.Fix.Description);
        Assert.Contains("/Users/someone/[sdk]", check.Fix.Description);
        Assert.DoesNotContain("[[", check.Fix.Description);
        Assert.False(check.Fix.AutoFixable);
        Assert.False(check.Fix.RequiresElevation);
        Assert.Null(check.Fix.Args);
    }

    [Theory]
    [InlineData("See [underline]https://example.org[/] for details")]
    [InlineData("a [ that is not markup")]
    [InlineData(null)]
    public void Existing_Suggestions_Keep_Their_Console_And_Json_Text(string? description)
    {
        var checkup = new DotNetCheckup();
        var suggestion = new Suggestion("[bold]Install[/]", description);

        var markup = CheckCommand.BuildSuggestionMarkup(suggestion);
        var check = CheckCommand.BuildHealthCheck(checkup, new DiagnosticResult(Status.Error, checkup, suggestion));

        Assert.Equal(suggestion.Name, markup.Name);
        Assert.Equal(description, markup.Description);
        Assert.Equal(description ?? suggestion.Name, check.Message);
        Assert.NotNull(check.Fix);
        Assert.Equal(description is null ? suggestion.Name : $"{suggestion.Name}: {description}", check.Fix.Description);
    }
}
