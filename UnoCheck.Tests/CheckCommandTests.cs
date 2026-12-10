using System.Runtime.InteropServices;
using DotNetCheck;
using DotNetCheck.Cli;
using DotNetCheck.Models;

namespace UnoCheck.Tests;

public class CheckCommandTests
{
    [Theory]
    [InlineData("netcoreapp3.1")]
    [InlineData("net481")]
    [InlineData("netstandard2.1")]
    public void ParseTfmsToTargetPlatforms_Returns_Empty_Collection_For_NotSupported_TFM(params string[] tfms)
    {
        var platformsToInclude = CheckCommand.ParseTfmsToTargetPlatforms(new CheckSettings { Frameworks = tfms });
        Assert.Empty(platformsToInclude);
    }

    [Theory]
    [InlineData("net5.0")]
    [InlineData("net6.0")]
    [InlineData("net7.0")]
    [InlineData("net8.0")]
    [InlineData("net9.0")]
    public void ParseTfmsToTargetPlatforms_Returns_Empty_Collection_For_Not_OS_Specific_TFMs(params string[] tfms)
    {
        var platformsToInclude = CheckCommand.ParseTfmsToTargetPlatforms(new CheckSettings { Frameworks = tfms });
        Assert.Empty(platformsToInclude);
    }

    [Fact]
    public void ParseTfmsToTargetPlatforms_Returns_Correct_Values_For_OS_Specific_TFMs()
    {
        var platformsToInclude = CheckCommand.ParseTfmsToTargetPlatforms(new CheckSettings
        {
            Frameworks =
            ["net8.0-windows10.0.19041", "net8.0-android", "net8.0-ios", "net8.0-maccatalyst", "net8.0-browserwasm"]
        });
        Assert.Equal<IEnumerable<string>>(platformsToInclude, ["windows", "android", "ios", "macos", "web"]);

        platformsToInclude = CheckCommand.ParseTfmsToTargetPlatforms(new CheckSettings
        {
            Frameworks =
            ["net8.0-windows10.0.19041", "net8.0-android", "net8.0-ios", "net8.0-maccatalyst", "net8.0-browserwasm", "net8.0-desktop"]
        });
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            Assert.Equal<IEnumerable<string>>(platformsToInclude, ["windows", "android", "ios", "macos", "web", "win32"]);
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            Assert.Equal<IEnumerable<string>>(platformsToInclude, ["windows", "android", "ios", "macos", "web", "skiadesktop"]);
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            Assert.Equal<IEnumerable<string>>(platformsToInclude, ["windows", "android", "ios", "macos", "web", "linux"]);
        }
    }

    [Theory]
    [InlineData(new string[] { "net9.0-android", "net9.0-ios", "net9.0-browserwasm", "net9.0-desktop" }, new string[] { "android", "ios", "web", "win32" })]
    [InlineData(new string[] { "net9.0-windows10.0.19041", "net9.0-android", "net9.0-ios", "net9.0-maccatalyst", "net9.0-browserwasm" }, new string[] { "windows", "android", "ios", "macos", "web" })]
    public void ParseTfmsToTargetPlatforms_Returns_Correct_Values_For_TFMs(string[] commandLineInput, string[] expectedToBeIncludedTargetPlatforms)
    {
        // Arrange
        CheckSettings settings = new CheckSettings
        {
            Frameworks = commandLineInput
        };

        // Act
        var platformsToInclude = CheckCommand.ParseTfmsToTargetPlatforms(settings);

        // Assert
        Assert.Equal(expectedToBeIncludedTargetPlatforms, platformsToInclude);
    }
}

public class DiagnosticResultTests
{
    private class TestCheckup : Checkup
    {
        public override string Id => "test";
        public override string Title => "Test";
        public override Task<DiagnosticResult> Examine(SharedState history) => Task.FromResult(DiagnosticResult.Ok(this));
    }

    [Fact]
    public void DiagnosticResult_WithErrorAndMessage_HasNoSuggestion()
    {
        // Arrange
        var checkup = new TestCheckup();
        var message = "Unable to find Java";
        
        // Act
        var result = new DiagnosticResult(Status.Error, checkup, message);
        
        // Assert
        Assert.Equal(Status.Error, result.Status);
        Assert.Equal(message, result.Message);
        Assert.False(result.HasSuggestion);
    }

    [Fact]
    public void DiagnosticResult_WithWarningAndMessage_HasNoSuggestion()
    {
        // Arrange
        var checkup = new TestCheckup();
        var message = "Warning message";
        
        // Act
        var result = new DiagnosticResult(Status.Warning, checkup, message);
        
        // Assert
        Assert.Equal(Status.Warning, result.Status);
        Assert.Equal(message, result.Message);
        Assert.False(result.HasSuggestion);
    }

    [Fact]
    public void DiagnosticResult_WithSuggestion_HasSuggestion()
    {
        // Arrange
        var checkup = new TestCheckup();
        var suggestion = new Suggestion("Fix it");
        
        // Act
        var result = new DiagnosticResult(Status.Error, checkup, suggestion);
        
        // Assert
        Assert.Equal(Status.Error, result.Status);
        Assert.True(result.HasSuggestion);
        Assert.Null(result.Message);
    }

    [Fact]
    public void DiagnosticResult_WithEmptyMessage_MessageIsEmpty()
    {
        // Arrange
        var checkup = new TestCheckup();
        
        // Act
        var result = new DiagnosticResult(Status.Error, checkup, "");
        
        // Assert
        Assert.Equal(Status.Error, result.Status);
        Assert.Empty(result.Message);
        Assert.False(result.HasSuggestion);
    }

    [Fact]
    public void SummaryLine_Uses_Message()
    {
        var result = new DiagnosticResult(Status.Error, new TestCheckup(), "Unable to find Java");

        Assert.Equal("Test (test): Unable to find Java", CheckCommand.FormatSummaryLine(result));
    }

    [Fact]
    public void SummaryLine_Uses_Suggestion_When_There_Is_No_Message()
    {
        // uno.check#538: suggestion-only results printed "openjdk:" with nothing after the colon.
        var result = new DiagnosticResult(
            Status.Error,
            new TestCheckup(),
            new Suggestion("Install OpenJDK17", "OpenJDK 17 is missing, see [underline]https://example.com[/]"));

        Assert.Equal(
            "Test (test): Install OpenJDK17 - OpenJDK 17 is missing, see https://example.com",
            CheckCommand.FormatSummaryLine(result));
    }

    [Fact]
    public void SummaryLine_Without_Detail_Has_No_Trailing_Colon()
    {
        var result = new DiagnosticResult(Status.Error, new TestCheckup(), "");

        Assert.Equal("Test (test)", CheckCommand.FormatSummaryLine(result));
    }

    [Fact]
    public void DiagnosticResult_Ok_HasOkStatus()
    {
        // Arrange
        var checkup = new TestCheckup();
        
        // Act
        var result = DiagnosticResult.Ok(checkup);
        
        // Assert
        Assert.Equal(Status.Ok, result.Status);
        Assert.Null(result.Message);
        Assert.False(result.HasSuggestion);
    }

    [Fact]
    public void Util_Declares_No_Unconditional_Skips()
    {
        // "list" advertises every checkup the graph builds; only "check" ever applied a skip
        // list on top, so any default skip made the two commands disagree about what the tool
        // checks. The IDE lists stay: those are asked for with --ide.
        Assert.Null(typeof(Util).GetField("BaseSkips"));
    }

    [Theory]
    [InlineData("net8.0-android")]
    [InlineData("net9.0-android")]
    [InlineData("net10.0-android")]
    public void ParseTfmsToTargetPlatforms_Leaves_The_Skip_List_Alone(string tfm)
    {
        // It used to strip four ids here for TFMs below net9, which never took effect: the
        // caller had already built its skip list from this collection before the call.
        var settings = new CheckSettings { Frameworks = [tfm], Skip = ["git", "psexecpolicy"] };

        CheckCommand.ParseTfmsToTargetPlatforms(settings);

        Assert.Equal<IEnumerable<string>>(["git", "psexecpolicy"], settings.Skip);
    }
}
