using DotNetCheck;
using DotNetCheck.Checkups;
using DotNetCheck.Models;
using DotNetCheck.Solutions;

namespace UnoCheck.Tests;

/// <summary>
/// The macOS package and the Windows installer each install into one fixed root. When the root being examined is
/// another one (a per-user ~/.dotnet, or a DOTNET_ROOT set by the caller), a fix through them reports success and
/// the next check still finds the SDK missing, so the fix has to install into the examined root instead.
/// </summary>
public class DotNetSdkInstallSolutionChoiceTests
{
    const string WindowsProgramFiles = @"C:\Program Files";

    [Theory]
    [InlineData("/Users/someone/.dotnet")]
    [InlineData("/opt/dotnet")]
    public void On_macOS_A_Root_Other_Than_The_Package_One_Installs_With_The_Script(string examinedRoot)
    {
        Assert.True(DotNetCheckup.InstallsWithScript(examinedRoot, Platform.OSX, ci: false, WindowsProgramFiles));
    }

    [Theory]
    [InlineData("/usr/local/share/dotnet")]
    [InlineData("/usr/local/share/dotnet/")]
    [InlineData("/USR/local/share/dotnet")]
    public void On_macOS_The_Package_Root_Keeps_The_Package(string examinedRoot)
    {
        Assert.False(DotNetCheckup.InstallsWithScript(examinedRoot, Platform.OSX, ci: false, WindowsProgramFiles));
    }

    [Theory]
    [InlineData(@"C:\Users\someone\.dotnet")]
    [InlineData(@"C:\Users\someone\AppData\Local\Microsoft\dotnet")]
    public void On_Windows_A_Root_Other_Than_The_Installer_One_Installs_With_The_Script(string examinedRoot)
    {
        Assert.True(DotNetCheckup.InstallsWithScript(examinedRoot, Platform.Windows, ci: false, WindowsProgramFiles));
    }

    [Theory]
    [InlineData(@"C:\Program Files\dotnet")]
    [InlineData(@"c:\program files\dotnet\")]
    public void On_Windows_The_Installer_Root_Keeps_The_Installer(string examinedRoot)
    {
        Assert.False(DotNetCheckup.InstallsWithScript(examinedRoot, Platform.Windows, ci: false, WindowsProgramFiles));
    }

    [Theory]
    [InlineData(@"C:\Program Files (x86)\dotnet", Platform.Windows)]
    [InlineData(@"C:\Program Files\dotnet\x64", Platform.Windows)]
    [InlineData(@"c:\program files\dotnet\ARM64\", Platform.Windows)]
    [InlineData("/usr/local/share/dotnet/x64", Platform.OSX)]
    public void A_Root_For_Another_Architecture_Keeps_The_Installer(string examinedRoot, Platform platform)
    {
        Assert.False(DotNetCheckup.InstallsWithScript(examinedRoot, platform, ci: false, WindowsProgramFiles));
    }

    [Fact]
    public void On_Linux_And_In_CI_The_Script_Is_Always_Used()
    {
        Assert.True(DotNetCheckup.InstallsWithScript("/usr/share/dotnet", Platform.Linux, ci: false, WindowsProgramFiles));
        Assert.True(DotNetCheckup.InstallsWithScript("/usr/local/share/dotnet", Platform.OSX, ci: true, WindowsProgramFiles));
        Assert.True(DotNetCheckup.InstallsWithScript(@"C:\Program Files\dotnet", Platform.Windows, ci: true, WindowsProgramFiles));
    }

    [Fact]
    public void An_Unknown_Root_Installs_With_The_Script()
    {
        Assert.True(DotNetCheckup.InstallsWithScript(null, Platform.OSX, ci: false, WindowsProgramFiles));
        Assert.True(DotNetCheckup.InstallsWithScript(@"C:\Program Files\dotnet", Platform.Windows, ci: false, programFiles: null));
    }

    [Fact]
    public void The_Script_Fix_Installs_Into_The_Examined_Root()
    {
        var examinedRoot = Path.Join(Path.GetTempPath(), "uno-check-root-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(examinedRoot);
        try
        {
            var state = new SharedState();
            state.SetEnvironmentVariable("DOTNET_ROOT", examinedRoot);
            var missing = new[] { new DotNetCheck.Manifest.DotNetSdk { Version = "10.0.108" } };

            var remedies = DotNetCheckup.InstallSolutionsFor(missing, examinedRoot, Platform.OSX, ci: false, WindowsProgramFiles, state);

            var script = Assert.IsType<DotNetSdkScriptInstallSolution>(Assert.Single(remedies));
            Assert.Equal("10.0.108", script.Version);
            Assert.Equal(examinedRoot, script.InstallRoot);
        }
        finally
        {
            Directory.Delete(examinedRoot, recursive: true);
        }
    }
}
