using Newtonsoft.Json;
using System;
using System.Collections.Generic;

namespace DotNetCheck.Manifest
{
	public partial class DotNetWorkload
	{
		[JsonProperty("workloadId")]
		public string Id { get; set; }

		[JsonProperty("packageId")]
		public string PackageId { get; set; }

		[JsonProperty("version")]
		public string Version { get; set; }

		[JsonProperty("workloadVersion")]
		public string WorkloadVersion { get; set; }

		[JsonProperty("workloadManifestId")]
		public string WorkloadManifestId { get; set; }

		/// <summary>
		/// A workload manifest that is pinned but not installed by name: it keeps a manifest that the
		/// workload <see cref="Id"/> extends at the version that workload needs, such as Emscripten for
		/// <c>wasm-tools</c>. The check requires it to match the version of that workload's own manifest.
		/// </summary>
		[JsonProperty("abstract")]
		public bool Abstract { get; set; } = false;

		[JsonProperty("ignoredPackIds")]
		public List<string> IgnoredPackIds { get; set; }

		[JsonProperty("supportedPlatforms")]
		public List<string> SupportedPlatforms { get; set; }
	}
}
