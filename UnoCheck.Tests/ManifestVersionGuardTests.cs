using DotNetCheck.Manifest;
using NuGet.Versioning;

namespace UnoCheck.Tests;

public class ManifestVersionGuardTests
{
    public static IEnumerable<object[]> EmbeddedManifestResourceNames =>
    [
        [Manifest.DefaultManifestResourceName],
        [Manifest.PreviewManifestResourceName],
        [Manifest.PreviewMajorManifestResourceName]
    ];

    [Theory]
    [MemberData(nameof(EmbeddedManifestResourceNames))]
    public async Task EmbeddedManifest_HasValidDotNetAndWasmToolsVersionFormats(string manifestResourceName)
    {
        var manifest = await Manifest.FromEmbeddedResource(manifestResourceName);

        Assert.NotNull(manifest?.Check?.Variables);
        Assert.True(manifest.Check.Variables.TryGetValue("DOTNET_SDK_VERSION", out var dotnetSdkVersion));
        var sdkVersion = dotnetSdkVersion?.ToString();
        Assert.NotNull(sdkVersion);
        Assert.True(NuGetVersion.TryParse(sdkVersion, out _));

        Assert.True(manifest.Check.Variables.TryGetValue("WASMTOOLS_VERSION", out var wasmToolsVersion));
        var wasmVersion = wasmToolsVersion?.ToString();
        Assert.NotNull(wasmVersion);

        var wasmVersionParts = wasmVersion!.Split('/');
        Assert.Equal(2, wasmVersionParts.Length);
        Assert.True(NuGetVersion.TryParse(wasmVersionParts[0], out _));
        Assert.True(NuGetVersion.TryParse(wasmVersionParts[1], out _));
    }

    [Theory]
    [MemberData(nameof(EmbeddedManifestResourceNames))]
    public async Task EmbeddedManifest_RequiredSdkSharesTheFeatureBandOfItsWorkloads(string manifestResourceName)
    {
        var manifest = await Manifest.FromEmbeddedResource(manifestResourceName);
        var sdks = manifest?.Check?.DotNet?.Sdks;

        Assert.NotNull(sdks);

        foreach (var sdk in sdks!)
        {
            Assert.True(NuGetVersion.TryParse(sdk.Version, out var sdkVersion), $"Unparsable SDK version '{sdk.Version}'.");

            var sdkBand = FeatureBandOf(sdkVersion!);
            var mismatched = (sdk.Workloads ?? [])
                .Where(workload => workload.Version?.Contains('/') == true)
                .Select(workload => (workload.Id, Band: workload.Version!.Split('/')[1]))
                .Where(workload => !IsVisibleToSdkBand(workload.Band, sdkBand))
                .ToArray();

            Assert.True(
                mismatched.Length == 0,
                $"SDK {sdk.Version} is in feature band {sdkBand}, but these workload manifests are pinned to "
                + $"another band: {string.Join(", ", mismatched.Select(w => $"{w.Id} -> {w.Band}"))}. "
                + "A workload manifest from a different band is invisible to the SDK, so consumers fail with "
                + "NETSDK1147, and --fix installs the out-of-band SDK over the one they provisioned.");
        }
    }

    /// <summary>
    /// A workload band matches the SDK band, or is an earlier prerelease of the same feature band:
    /// out-of-band RCs ship a new SDK band while the workload set keeps the previous RC's manifests
    /// (11.0.100-rc.3 pairs android 37.2.0-rc.2.84/11.0.100-rc.2).
    /// </summary>
    private static bool IsVisibleToSdkBand(string workloadBand, string sdkBand)
    {
        if (workloadBand == sdkBand)
        {
            return true;
        }

        return NuGetVersion.TryParse(workloadBand, out var workload)
            && NuGetVersion.TryParse(sdkBand, out var sdk)
            && workload.IsPrerelease
            && sdk.IsPrerelease
            && workload.Version == sdk.Version
            && workload < sdk;
    }

    [Theory]
    [InlineData("11.0.100-rc.2", "11.0.100-rc.3", true)]
    [InlineData("11.0.100-rc.3", "11.0.100-rc.3", true)]
    [InlineData("11.0.100-rc.3", "11.0.100-rc.2", false)]
    [InlineData("10.0.100", "10.0.300", false)]
    [InlineData("11.0.100-rc.2", "11.0.100", false)]
    [InlineData("10.0.100-rc.2", "11.0.100-rc.3", false)]
    public void IsVisibleToSdkBand_AllowsOnlyEarlierPrereleasesOfTheSameBand(string workloadBand, string sdkBand, bool expected)
        => Assert.Equal(expected, IsVisibleToSdkBand(workloadBand, sdkBand));

    /// <summary>
    /// The SDK feature band, as it appears after the slash in a workload manifest version:
    /// 10.0.108 -> 10.0.100, 10.0.302 -> 10.0.300, 11.0.100-rc.1.26425.128 -> 11.0.100-rc.1.
    /// </summary>
    private static string FeatureBandOf(NuGetVersion version)
    {
        var band = $"{version.Major}.{version.Minor}.{version.Patch / 100 * 100}";

        if (!version.IsPrerelease)
        {
            return band;
        }

        // A band keeps only the channel and its number, dropping the build labels.
        var labels = version.ReleaseLabels.Take(2).ToArray();

        return labels.Length == 0 ? band : $"{band}-{string.Join('.', labels)}";
    }

    /// <summary>
    /// The pre-major manifest tracks the next .NET major, which only Uno Platform 7 and later support,
    /// and Uno 7 removed the Mac Catalyst target. Any workload that installs Mac Catalyst is excluded:
    /// maccatalyst and maui-maccatalyst directly, and maui and maui-desktop because they extend
    /// maui-maccatalyst. The default and preview manifests keep maccatalyst and maui, since they also
    /// serve Uno Platform 6 projects with a Mac Catalyst head.
    /// </summary>
    [Fact]
    public async Task PreMajorManifest_DoesNotInstallMacCatalyst()
    {
        var manifest = await Manifest.FromEmbeddedResource(Manifest.PreviewMajorManifestResourceName);

        var catalystWorkloads = manifest.Check.DotNet.Sdks
            .SelectMany(sdk => sdk.Workloads ?? [])
            .Select(workload => workload.Id)
            .Where(InstallsMacCatalyst)
            .ToArray();

        Assert.True(
            catalystWorkloads.Length == 0,
            $"The pre-major manifest targets Uno 7, which has no Mac Catalyst head, but installs: {string.Join(", ", catalystWorkloads)}. "
            + "Use maui-android and maui-ios instead of maui.");
    }

    [Theory]
    [InlineData("maccatalyst", true)]
    [InlineData("maui-maccatalyst", true)]
    [InlineData("maui", true)]
    [InlineData("maui-desktop", true)]
    [InlineData("maui-android", false)]
    [InlineData("maui-ios", false)]
    [InlineData("ios", false)]
    public void InstallsMacCatalyst_MatchesEveryWorkloadThatInstallsIt(string workloadId, bool expected)
        => Assert.Equal(expected, InstallsMacCatalyst(workloadId));

    private static bool InstallsMacCatalyst(string workloadId)
        => workloadId.Contains("maccatalyst", StringComparison.OrdinalIgnoreCase)
            || workloadId is "maui" or "maui-desktop";

    /// <summary>
    /// The .NET 11 Android workload requires JDK 21 or newer (MinimumSupportedJavaSdkVersion 21.0,
    /// dotnet/android#12478); an older JDK passes this check but fails the build with XA0031.
    /// </summary>
    [Fact]
    public async Task EmbeddedManifests_OnDotNet11OrLater_RequireJdk21OrLater()
    {
        var manifests = await LoadDotNet11OrLaterManifestsAsync();

        Assert.NotEmpty(manifests);
        foreach (var (name, manifest) in manifests)
        {
            Assert.True(
                Version.TryParse(manifest.Check.OpenJdk?.CompatVersion, out var jdkVersion),
                $"{name} does not pin a parsable OpenJDK version.");
            Assert.True(
                jdkVersion!.Major >= 21,
                $"{name} pins OpenJDK {jdkVersion}, but the .NET 11 Android workload requires JDK 21 or newer.");
        }
    }

    /// <summary>
    /// The .NET 11 SDK requires MSBuild 18.7 or newer (dotnet/sdk src/Layout/redist/minimumMSBuildVersion);
    /// an older Visual Studio passes this check but cannot load the SDK.
    /// </summary>
    [Fact]
    public async Task EmbeddedManifests_OnDotNet11OrLater_RequireVisualStudio18_7OrLater()
    {
        var manifests = await LoadDotNet11OrLaterManifestsAsync();

        Assert.NotEmpty(manifests);
        foreach (var (name, manifest) in manifests)
        {
            Assert.True(
                NuGetVersion.TryParse(manifest.Check.VSWin?.MinimumVersion, out var vsVersion),
                $"{name} does not set a parsable Visual Studio minimum version.");
            Assert.True(
                vsVersion! >= new NuGetVersion(18, 7, 0),
                $"{name} requires Visual Studio {vsVersion}, but the .NET 11 SDK needs MSBuild 18.7 or newer.");
        }
    }

    /// <summary>
    /// The .NET 11 Apple workloads build net10.0 targets with their net10.0_26.0 packs, whose _RecommendedXcodeVersion
    /// is 26.0, while xcode.minimumVersion is for net11.0 (issue #618). Uno templates default to net10.0, so without
    /// this entry a net10.0-ios app passes uno-check with an Xcode its build rejects.
    /// </summary>
    [Fact]
    public async Task EmbeddedManifests_OnDotNet11OrLater_SetTheXcodeForNet10AppleTargets()
    {
        var manifests = await LoadDotNet11OrLaterManifestsAsync();

        Assert.NotEmpty(manifests);
        foreach (var (name, manifest) in manifests)
        {
            var xcode = manifest.Check.XCode;
            string? net10Xcode = null;

            Assert.True(
                xcode?.TargetFrameworks?.TryGetValue("net10.0", out net10Xcode) == true,
                $"{name} doesn't set xcode.targetFrameworks for net10.0, so net10.0-ios apps pass with an Xcode their packs reject.");
            Assert.True(NuGetVersion.TryParse(net10Xcode, out var older), $"{name} sets an unparsable Xcode for net10.0: '{net10Xcode}'.");
            Assert.True(NuGetVersion.TryParse(xcode!.ExactVersion ?? xcode.MinimumVersion, out var current), $"{name} sets no parsable Xcode version.");
            Assert.True(older < current, $"{name} sets Xcode {older} for net10.0, which should be older than the net11.0 Xcode {current}.");
        }
    }

    /// <summary>
    /// xcode.targetFrameworks lists older target frameworks only, as a .NET version without a platform (net10.0), with
    /// the Xcode major.minor their Apple SDK packs require. Anything else would never match a --tfm, or would apply
    /// the older rule to the manifest's own target framework.
    /// </summary>
    [Theory]
    [MemberData(nameof(EmbeddedManifestResourceNames))]
    public async Task EmbeddedManifest_XcodeTargetFrameworksAreOlderDotNetVersions(string manifestResourceName)
    {
        var manifest = await Manifest.FromEmbeddedResource(manifestResourceName);
        var sdkVersion = NuGetVersion.Parse(manifest.Check.DotNet.Sdks[0].Version);

        foreach (var (targetFramework, xcodeVersion) in manifest.Check.XCode?.TargetFrameworks ?? new Dictionary<string, string>())
        {
            var framework = NuGet.Frameworks.NuGetFramework.ParseFolder(targetFramework);

            Assert.True(
                framework.Framework == ".NETCoreApp" && !framework.HasPlatform && targetFramework == $"net{framework.Version.Major}.{framework.Version.Minor}",
                $"{manifestResourceName}: '{targetFramework}' should be a .NET version without a platform, like net10.0.");
            Assert.True(
                framework.Version.Major < sdkVersion.Major,
                $"{manifestResourceName}: '{targetFramework}' isn't older than the manifest's .NET {sdkVersion.Major} SDK.");
            Assert.True(
                NuGetVersion.TryParse(xcodeVersion, out var xcode) && xcode.Patch == 0,
                $"{manifestResourceName}: the Xcode for '{targetFramework}' should be a major.minor version, not '{xcodeVersion}'.");
        }
    }

    /// <summary>
    /// Uno Platform 7.0 is stable, so every manifest, pre-major included, installs stable Uno templates and Uno.Sdk.
    /// Set <c>unoPackages.includePrerelease</c> only while a manifest's .NET SDK needs an unreleased Uno major.
    /// </summary>
    [Theory]
    [InlineData(Manifest.DefaultManifestResourceName)]
    [InlineData(Manifest.PreviewManifestResourceName)]
    [InlineData(Manifest.PreviewMajorManifestResourceName)]
    public async Task EmbeddedManifest_InstallsStableUnoPackages(string manifestResourceName)
    {
        var manifest = await Manifest.FromEmbeddedResource(manifestResourceName);

        Assert.False(manifest.Check.UnoPackages?.IncludePrerelease ?? false);
    }

    private static async Task<(string Name, Manifest Manifest)[]> LoadDotNet11OrLaterManifestsAsync()
    {
        var manifests = new List<(string, Manifest)>();

        foreach (var name in EmbeddedManifestResourceNames.Select(row => (string)row[0]))
        {
            var manifest = await Manifest.FromEmbeddedResource(name);

            if (manifest.Check.Variables.TryGetValue("DOTNET_SDK_VERSION", out var sdkVersion)
                && NuGetVersion.TryParse(sdkVersion?.ToString(), out var version)
                && version.Major >= 11)
            {
                manifests.Add((name, manifest));
            }
        }

        return manifests.ToArray();
    }

    [Theory]
    [MemberData(nameof(EmbeddedManifestResourceNames))]
    public async Task EmbeddedManifest_DefinesWasmToolsWorkloadForWebAssembly(string manifestResourceName)
    {
        var manifest = await Manifest.FromEmbeddedResource(manifestResourceName);
        var workloads = manifest?.Check?.DotNet?.Sdks?.SelectMany(sdk => sdk.Workloads ?? [])?.ToArray();

        Assert.NotNull(workloads);
        Assert.True(manifest!.Check.Variables.TryGetValue("WASMTOOLS_VERSION", out var expectedWasmToolsVersion));

        Assert.Contains(workloads!, workload =>
            workload.Id == "wasm-tools"
            && workload.WorkloadManifestId == "microsoft.net.workload.mono.toolchain.current"
            && workload.Version == expectedWasmToolsVersion?.ToString());
    }

    /// <summary>
    /// From the .NET 11 SDK on, <c>wasm-tools</c> builds only <c>net11.0-browserwasm</c>. Uno templates default to
    /// <c>net10.0</c>, which needs <c>wasm-tools-net10</c>, or the build fails with UNOWA0001 (issue #615). Both toolchain
    /// manifests ship from dotnet/runtime with the same versions, so the entry reuses WASMTOOLS_VERSION.
    /// </summary>
    [Fact]
    public async Task EmbeddedManifests_OnDotNet11OrLater_InstallTheNet10WasmToolchain()
    {
        var manifests = await LoadDotNet11OrLaterManifestsAsync();

        Assert.NotEmpty(manifests);
        foreach (var (name, manifest) in manifests)
        {
            var workloads = manifest.Check.DotNet.Sdks.SelectMany(sdk => sdk.Workloads ?? []).Where(workload => !workload.Abstract).ToArray();
            var wasmTools = Assert.Single(workloads, workload => workload.Id == "wasm-tools");

            var net10 = workloads.SingleOrDefault(workload => workload.Id == "wasm-tools-net10");

            Assert.True(net10 is not null, $"{name} does not install wasm-tools-net10, so net10.0-browserwasm apps fail with UNOWA0001.");
            Assert.Equal("microsoft.net.workload.mono.toolchain.net10", net10!.WorkloadManifestId);
            Assert.Equal(wasmTools.Version, net10.Version);
            Assert.Equal(wasmTools.SupportedPlatforms, net10.SupportedPlatforms);
        }
    }

    /// <summary>
    /// Every WebAssembly toolchain pins its Emscripten manifest at the same version, or the SDK's own Emscripten
    /// manifest asks for packs the toolchain didn't install (issue #684). The pin shares the toolchain's workload id,
    /// so target selection keeps or drops them together.
    /// </summary>
    [Theory]
    [MemberData(nameof(EmbeddedManifestResourceNames))]
    public async Task EmbeddedManifest_PinsEmscriptenWithEachWebAssemblyToolchain(string manifestResourceName)
    {
        var manifest = await Manifest.FromEmbeddedResource(manifestResourceName);

        foreach (var sdk in manifest.Check.DotNet.Sdks)
        {
            var workloads = sdk.Workloads ?? [];

            foreach (var toolchain in workloads.Where(w => !w.Abstract && w.WorkloadManifestId.StartsWith("microsoft.net.workload.mono.toolchain.", StringComparison.Ordinal)))
            {
                var emscriptenManifestId = toolchain.WorkloadManifestId.Replace(".mono.toolchain.", ".emscripten.");
                var emscripten = workloads.SingleOrDefault(w => w.WorkloadManifestId == emscriptenManifestId);

                Assert.True(
                    emscripten is { Abstract: true }
                        && emscripten.Id == toolchain.Id
                        && emscripten.Version == toolchain.Version
                        && emscripten.SupportedPlatforms.SequenceEqual(toolchain.SupportedPlatforms),
                    $"{manifestResourceName}: {toolchain.Id} needs an abstract {emscriptenManifestId} pin with its workload id, "
                    + $"version {toolchain.Version} and platforms.");
            }
        }
    }
}
