using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using DotNetCheck.Models;
using NuGet.Common;
using NuGet.Packaging.Core;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;

namespace DotNetCheck.DotNet
{
	public class DotNetSdk
	{
		public readonly string[] KnownDotnetLocations;

		public readonly FileInfo DotNetExeLocation;
		public readonly DirectoryInfo DotNetSdkLocation;

		public static string DotNetExeName
			=> Util.IsWindows ? "dotnet.exe" : "dotnet";

		/// <summary>
		/// The dotnet executable a step should run: the one under the root the examination settled on,
		/// recorded in <paramref name="state"/> as <c>DOTNET_ROOT</c>. A step that calls <c>dotnet</c> by
		/// name depends on the host process's PATH instead, and a desktop host started from a launcher
		/// can have a PATH without the install. Falls back to the bare name when no root is recorded.
		/// </summary>
		public static string ResolveExecutable(SharedState state)
		{
			if (state != null
				&& state.TryGetEnvironmentVariable("DOTNET_ROOT", out var root)
				&& !string.IsNullOrEmpty(root))
			{
				// A runtime-only root has no sdk folder; SDK commands then need the dotnet on the PATH.
				var executable = Path.Combine(root, DotNetExeName);
				if (File.Exists(executable) && Directory.Exists(Path.Combine(root, "sdk")))
				{
					return executable;
				}
			}

			return "dotnet";
		}

		public DotNetSdk(SharedState sharedState)
		{
			KnownDotnetLocations = Util.Platform switch
			{
				Platform.Windows => new string[]
				{
					Path.Combine(
						Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
						"dotnet",
						DotNetExeName),
					Path.Combine(
						Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
						"dotnet",
						DotNetExeName),
				},
				Platform.OSX => new string[]
				{
					"/usr/local/share/dotnet/dotnet",
				},
				Platform.Linux => new string[]
				{
					// /home/user/share/dotnet/dotnet
					Path.Combine(
						Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
						"share",
						"dotnet",
						DotNetExeName)
				},
				_ => new string[] { }
			};

			string sdkRoot = null;

			if (sharedState != null && sharedState.TryGetEnvironmentVariable("DOTNET_ROOT", out var envSdkRoot))
			{
				if (Directory.Exists(envSdkRoot))
					sdkRoot = envSdkRoot;
			}

			if (string.IsNullOrEmpty(sdkRoot) || !Directory.Exists(sdkRoot))
			{
				sdkRoot = Microsoft.DotNet.NativeWrapper.EnvironmentProvider.GetDotnetExeDirectory();
			}

			if (string.IsNullOrEmpty(sdkRoot) || !Directory.Exists(sdkRoot))
			{
				var l = FindDotNetLocations();
				if (l != default)
				{
					sdkRoot = l.sdkDir.FullName;
				}
			}

			sharedState.SetEnvironmentVariable("DOTNET_ROOT", sdkRoot);

			// First try and use the actual resolver logic
			DotNetSdkLocation = new DirectoryInfo(sdkRoot);
			DotNetExeLocation = new FileInfo(Path.Combine(DotNetSdkLocation.FullName, DotNetExeName));
		}

		public bool Exists
			=> DotNetExeLocation != null && DotNetExeLocation.Exists;

		(DirectoryInfo sdkDir, FileInfo dotnet) FindDotNetLocations()
		{
			foreach (var dotnetLoc in KnownDotnetLocations)
			{
				if (File.Exists(dotnetLoc))
				{
					var dotnet = new FileInfo(dotnetLoc);

					return (dotnet.Directory, dotnet);
				}
			}

			return default;
		}

		/// <summary>
		/// The SDK the dotnet host resolves for <paramref name="workingDirectory"/> when a <c>global.json</c>
		/// there selects one (version, rollForward, allowPrerelease and paths), as <c>dotnet --version</c> reports it.
		/// Null when no <c>global.json</c> selects an SDK, in which case the host would just pick the newest.
		/// </summary>
		internal async Task<GlobalJsonSdkResolution> ResolveGlobalJsonSdk(string workingDirectory)
		{
			var globalJson = DotNetSdkSelector.FindSdkGlobalJson(workingDirectory);

			if (globalJson is null)
				return null;

			var r = await Util.ShellCommand(DotNetExeLocation.FullName, workingDirectory, false, ["--version"]);
			var version = r.ExitCode == 0 ? DotNetSdkSelector.ParseDotNetVersionOutput(r.StandardOutput) : null;

			if (version is not null)
				return new GlobalJsonSdkResolution(globalJson.Path, version, null, globalJson.HasVersion);

			var failure = r.StandardOutput.Concat(r.StandardError).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim()
				?? $"dotnet --version exited with code {r.ExitCode}";

			return new GlobalJsonSdkResolution(globalJson.Path, null, failure, globalJson.HasVersion);
		}

		public Task<IEnumerable<DotNetSdkInfo>> GetSdks()
		{
			var r = ShellProcessRunner.Run(DotNetExeLocation.FullName, "--list-sdks");

			var sdks = new List<DotNetSdkInfo>();

			foreach (var line in r.StandardOutput)
			{
				try
				{
					if (line.Contains('[') && line.Contains(']'))
					{
						var versionStr = line.Substring(0, line.IndexOf('[')).Trim();

						var locStr = line.Substring(line.IndexOf('[')).Trim('[', ']');

						if (Directory.Exists(locStr))
						{
							var loc = Path.Combine(locStr, versionStr);
							if (Directory.Exists(loc))
							{
								// If only 1 file it's probably the
								// EnableWorkloadResolver.sentinel file that was 
								// never uninstalled with the rest of the sdk
								if (Directory.GetFiles(loc)?.Length > 1)
								{
									if (NuGetVersion.TryParse(versionStr, out var version))
										sdks.Add(new DotNetSdkInfo(version, new DirectoryInfo(loc)));
								}
							}
							else
								Util.Log($"Directory does not exist: {loc}");
						}
						else
							Util.Log($"Directory does not exist: {locStr}");
					}
				}
				catch(Exception e)
				{
#if DEBUG
					// Bad line, ignore
					Util.Log($"Failed parsing sdk list output: {e}");
#endif
				}
			}

#if DEBUG
            Util.Log($"SDK List exit code: {r.ExitCode}");

            if (r.StandardError is { Count: > 0 })
			{
				Util.Log($"SDK List stderr: {string.Join("\n", r.StandardError)}");
			}

			if (r.StandardOutput is { Count: > 0 })
			{
				Util.Log($"SDK List stdout: {string.Join("\n", r.StandardOutput)}");
			}
#endif

			return Task.FromResult<IEnumerable<DotNetSdkInfo>>(sdks);
		}
	}

	public class DotNetSdkInfo
	{
		public DotNetSdkInfo(string version, string directory)
			: this(NuGetVersion.Parse(version), new DirectoryInfo(directory))
		{ }

		public DotNetSdkInfo(NuGetVersion version, DirectoryInfo directory)
		{
			Version = version;
			Directory = directory;
		}

		public NuGetVersion Version { get; set; }

		public DirectoryInfo Directory{ get; set; }
	}
}
