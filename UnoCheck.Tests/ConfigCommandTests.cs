using System;
using System.IO;
using System.Threading.Tasks;
using DotNetCheck;
using Xunit;

namespace UnoCheck.Tests;

/// <summary>
/// uno.check#592: <c>config --dotnet</c> can pin an SDK that isn't installed, which breaks every
/// <c>dotnet</c> command in the folder, so it has to say so.
/// </summary>
public class ConfigCommandTests
{
    [Fact]
    public async Task A_GlobalJson_That_Selects_No_Installed_Sdk_Gets_A_Warning()
    {
        var directory = CreateDirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory, "global.json"), """{ "sdk": { "version": "1.0.100" } }""");

            var warning = await ConfigCommand.GetUnresolvedGlobalJsonWarning(directory);

            Assert.NotNull(warning);
            Assert.Contains("1.0.100", warning);
            Assert.Contains("--dotnet-rollForward", warning);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task A_GlobalJson_That_Rolls_Forward_To_An_Installed_Sdk_Gets_No_Warning()
    {
        var directory = CreateDirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory, "global.json"), """{ "sdk": { "version": "1.0.100", "rollForward": "latestMajor" } }""");

            Assert.Null(await ConfigCommand.GetUnresolvedGlobalJsonWarning(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    static string CreateDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"uno-check-config-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }
}
