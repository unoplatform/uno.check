using System.Diagnostics;
using System.Text.Json;

namespace UnoCheck.Tests;

// Why no library is serviceable: see the MarkBuildDepsFileNotServiceable comment in UnoCheck/UnoCheck.csproj.
public class DepsFileTests
{
    private static readonly TimeSpan PublishTimeout = TimeSpan.FromMinutes(5);
    private static readonly DirectoryInfo TestOutput = new(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
    private static readonly string Configuration = TestOutput.Parent!.Name;
    private static readonly string RepoRoot = Path.GetFullPath(Path.Join(TestOutput.FullName, "..", "..", "..", ".."));

    [Fact]
    public void BuiltDepsFile_MarksNoLibraryServiceable()
    {
        // net6.0: the framework this net10.0 project's reference to UnoCheck resolves to, the nearest one it targets.
        var depsFile = Path.Join(RepoRoot, "UnoCheck", "bin", Configuration, "net6.0", "UnoCheck.deps.json");

        Assert.Empty(ServiceableLibraries(depsFile));
    }

    // The tool package is built from the publish output, whose .deps.json is generated apart from the build's.
    [Fact]
    public void PublishedDepsFile_MarksNoLibraryServiceable()
    {
        var publishDir = Path.Join(Path.GetTempPath(), "unocheck-deps-" + Guid.NewGuid().ToString("N"));
        try
        {
            RunDotNet("publish", "-f", "net6.0", "-o", publishDir);

            Assert.Empty(ServiceableLibraries(Path.Join(publishDir, "UnoCheck.deps.json")));
        }
        finally
        {
            DeleteBestEffort(publishDir);
        }
    }

    // What ships: every target framework's .deps.json inside the tool package.
    [Fact]
    public void PackedTool_MarksNoLibraryServiceable()
    {
        var packageDir = Path.Join(Path.GetTempPath(), "unocheck-pack-" + Guid.NewGuid().ToString("N"));
        try
        {
            RunDotNet("pack", "-o", packageDir);

            var package = Assert.Single(Directory.GetFiles(packageDir, "*.nupkg"));
            using var archive = System.IO.Compression.ZipFile.OpenRead(package);
            var depsFiles = archive.Entries
                .Where(entry => entry.FullName.StartsWith("tools/", StringComparison.Ordinal) && entry.FullName.EndsWith(".deps.json", StringComparison.Ordinal))
                .ToList();

            Assert.NotEmpty(depsFiles);
            foreach (var entry in depsFiles)
            {
                using var stream = entry.Open();
                Assert.True(ServiceableLibraries(stream).Count == 0, $"{entry.FullName} marks a library serviceable.");
            }
        }
        finally
        {
            DeleteBestEffort(packageDir);
        }
    }

    private static void RunDotNet(string command, params string[] arguments)
    {
        var project = Path.Join(RepoRoot, "UnoCheck", "UnoCheck.csproj");
        var psi = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = RepoRoot
        };

        // No node reuse or compiler server: a process outliving the command would hold the redirected pipes open.
        foreach (var argument in new[] { command, project, "-c", Configuration }.Concat(arguments).Concat(new[] { "-v", "q", "-nologo", "-nr:false", "-p:UseSharedCompilation=false" }))
        {
            psi.ArgumentList.Add(argument);
        }

        // The test host's MSBuild variables would pin the child command to the test runner's SDK.
        foreach (var inherited in new[] { "MSBuildSDKsPath", "MSBUILD_EXE_PATH", "MSBuildExtensionsPath" })
        {
            psi.Environment.Remove(inherited);
        }

        using var process = Process.Start(psi)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(PublishTimeout))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"dotnet {command} did not finish within {PublishTimeout}.");
        }

        Assert.True(process.ExitCode == 0, output.Result + error.Result);
    }

    // A killed publish can still hold files in the folder on Windows; a failed cleanup must not replace the test's own failure.
    private static void DeleteBestEffort(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"Could not delete {folder}: {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            Console.Error.WriteLine($"Could not delete {folder}: {ex.Message}");
        }
    }

    private static List<string> ServiceableLibraries(string depsFile)
    {
        Assert.True(File.Exists(depsFile), depsFile);

        using var stream = File.OpenRead(depsFile);
        return ServiceableLibraries(stream);
    }

    private static List<string> ServiceableLibraries(Stream depsJson)
    {
        using var deps = JsonDocument.Parse(depsJson);
        return deps.RootElement.GetProperty("libraries").EnumerateObject()
            .Where(library => library.Value.TryGetProperty("serviceable", out var flag) && flag.ValueKind == JsonValueKind.True)
            .Select(library => library.Name)
            .ToList();
    }
}
