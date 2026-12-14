using DotNetCheck.Models;
using DotNetCheck.DotNet;
using Newtonsoft.Json;
using NuGet.Configuration;
using NuGet.Versioning;
using Spectre.Console;
using Spectre.Console.Cli;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DotNetCheck
{
	public class ConfigCommand : AsyncCommand<ConfigSettings>
	{
		/// <summary>
		/// A warning when the <c>global.json</c> that applies to <paramref name="directory"/> selects no installed
		/// .NET SDK, as when it pins one that isn't installed with no <c>rollForward</c> (#592): every <c>dotnet</c>
		/// command there then fails. Null when the host resolves an SDK, or when no <c>dotnet</c> is found.
		/// </summary>
		internal static async Task<string> GetUnresolvedGlobalJsonWarning(string directory)
		{
			var dotnet = new DotNetSdk(new SharedState());

			if (!dotnet.Exists)
				return null;

			var resolution = await dotnet.ResolveGlobalJsonSdk(directory);

			if (resolution is null || resolution.Version is not null)
				return null;

			var pinned = JsonConvert.DeserializeObject<DotNetGlobalJson>(File.ReadAllText(resolution.Path))?.Sdk?.Version;

			return $"{resolution.Path} selects no installed .NET SDK{(string.IsNullOrEmpty(pinned) ? "" : $" (version {pinned})")}, so dotnet commands in this folder fail: {resolution.Failure} "
				+ $"Install that SDK with '{ToolInfo.ToolCommand} --fix', or let it roll forward with '{ToolInfo.ToolCommand} config --dotnet-rollForward latestFeature'.";
		}

		public override async Task<int> ExecuteAsync(CommandContext context, ConfigSettings settings)
		{
			AnsiConsole.Markup($"[bold blue]{Icon.Thinking} Synchronizing configuration...[/]");

			var manifest = await ToolInfo.LoadManifest(settings.Manifest, settings.GetManifestChannel());

			if (!ToolInfo.Validate(manifest))
			{
				ToolInfo.ExitPrompt(settings.NonInteractive);
				return -1;
			}

			AnsiConsole.MarkupLine(" ok");

			var manifestDotNetSdk = manifest?.Check?.DotNet?.Sdks?.FirstOrDefault();
			var manifestNuGetSources = manifestDotNetSdk?.PackageSources;

			if (manifestDotNetSdk != null
				&& (settings.DotNetAllowPrerelease.HasValue
				|| !string.IsNullOrEmpty(settings.DotNetRollForward)
				|| settings.DotNetVersion))
			{
				// Write global.json or update global.json
				/*
				 * 
				 *	{
				 *		"sdk": {
				 *		"version" : "",
				 *		"allowPrerelease": true,
				 *		"rollForward": "patch|feature|minor|major|latestPatch|latestFeature|latestMinor|latestMajor|disable"
				 *		}
				 *	}
				 */

				const string globalJsonFile = "global.json";


				DotNetGlobalJson globaljson = default;

				if (File.Exists(globalJsonFile))
				{
					try { globaljson = JsonConvert.DeserializeObject<DotNetGlobalJson>(File.ReadAllText(globalJsonFile)); }
					catch { }
				}

				if (globaljson == null)
					globaljson = new DotNetGlobalJson();

				if (settings.DotNetVersion)
				{
					Util.Log($"Setting version in global.json: {manifestDotNetSdk.Version}");
					globaljson.Sdk.Version = manifestDotNetSdk.Version;
					AnsiConsole.MarkupLine($"[green]{Icon.Success} Set global.json 'version': {Markup.Escape(manifestDotNetSdk.Version ?? string.Empty)}[/]");
				}

				if (settings?.DotNetAllowPrerelease.HasValue ?? false)
				{
					Util.Log($"Setting allowPrerelease in global.json: {settings.DotNetAllowPrerelease.Value}");
					globaljson.Sdk.AllowPrerelease = settings.DotNetAllowPrerelease.Value;
					AnsiConsole.MarkupLine($"[green]{Icon.Success} Set global.json 'allowPrerelease': {Markup.Escape(settings.DotNetAllowPrerelease.Value.ToString())}[/]");
				}

				if (!string.IsNullOrEmpty(settings.DotNetRollForward))
				{
					if (!DotNetGlobalJsonSdk.ValidRollForwardValues.Contains(settings.DotNetRollForward))
						throw new ArgumentException("Invalid rollForward value specified.  Must be one of: ", string.Join(", ", DotNetGlobalJsonSdk.ValidRollForwardValues));

					Util.Log($"Setting rollForward in global.json: {settings.DotNetRollForward}");
					globaljson.Sdk.RollForward = settings.DotNetRollForward;
					AnsiConsole.MarkupLine($"[green]{Icon.Success} Set global.json 'rollForward': {Markup.Escape(settings.DotNetRollForward)}[/]");
				}

				File.WriteAllText(globalJsonFile, JsonConvert.SerializeObject(globaljson, Formatting.Indented));

				if (await GetUnresolvedGlobalJsonWarning(Directory.GetCurrentDirectory()) is string warning)
					AnsiConsole.MarkupLine($"[bold darkorange3_1]{Icon.Warning} {Markup.Escape(warning)}[/]");
			}

			if ((manifestNuGetSources?.Any() ?? false) && settings.NuGetSources)
			{
				// write nuget.config or update
				var nugetConfigFile = "NuGet.config";
				var nugetRoot = Directory.GetCurrentDirectory();

				ISettings ns = new Settings(nugetRoot, nugetConfigFile);

				if (File.Exists(Path.Combine(nugetRoot, nugetConfigFile)))
				{
					try
					{
						ns = Settings.LoadSpecificSettings(nugetRoot, nugetConfigFile);
					}
					catch { }
				}

				var packageSourceProvider = new PackageSourceProvider(ns);

				var addedAny = false;

				foreach (var src in manifestNuGetSources)
				{
					var srcExists = false;
					try
					{
						var existingSrc = packageSourceProvider.GetPackageSourceBySource(src);

						if (existingSrc != null)
							srcExists = true;
					}
					catch { }

					if (srcExists)
					{
						Util.Log($"PackageSource already exists in NuGet.config: {src}");
						AnsiConsole.MarkupLine($"{Icon.ListItem} PackageSource exists in NuGet.config: {Markup.Escape(src ?? string.Empty)}");
					}
					else
					{
						Util.Log($"Adding PackageSource to NuGet.config: {src}");
						packageSourceProvider.AddPackageSource(new PackageSource(src));
						addedAny = true;

						AnsiConsole.MarkupLine($"[green]{Icon.Success} Added PackageSource to NuGet.config: {Markup.Escape(src ?? string.Empty)}[/]");
					}
				}

				if (addedAny)
				{
					Util.Log($"Saving NuGet.config");
					ns.SaveToDisk();
				}
			}

			ToolInfo.ExitPrompt(settings.NonInteractive);
			return 0;
		}

	}
}
