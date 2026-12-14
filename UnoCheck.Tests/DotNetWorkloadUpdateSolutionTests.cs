using System;
using System.IO;
using System.Linq;
using DotNetCheck.Solutions;
using Xunit;

namespace UnoCheck.Tests
{
	/// <summary>
	/// Tests for the workload-update failure message (spec 001): the exit code alone is
	/// not actionable, so the message must carry the tail of the process output.
	/// </summary>
	public class DotNetWorkloadUpdateSolutionTests
	{
		[Fact]
		public void BuildFailureMessage_NoOutput_ExitCodeOnly()
		{
			var message = DotNetWorkloadUpdateSolution.BuildFailureMessage("/roots/dotnet", 1, Array.Empty<string>());

			Assert.Equal("'/roots/dotnet workload update' exited with code 1.", message);
		}

		[Fact]
		public void BuildFailureMessage_WithOutput_CarriesTheActionableReason()
		{
			var message = DotNetWorkloadUpdateSolution.BuildFailureMessage(
				"/roots/dotnet", 1, new[] { "Updating workloads...", "", "Workload update failed: access to the path is denied." });

			Assert.Contains("exited with code 1", message);
			Assert.Contains("access to the path is denied", message);
			Assert.DoesNotContain(Environment.NewLine + Environment.NewLine, message); // blank lines dropped
		}

		[Fact]
		public void BuildFailureMessage_LongOutput_KeepsOnlyTheTail()
		{
			var lines = Enumerable.Range(1, 50).Select(i => $"line {i}").ToArray();

			var message = DotNetWorkloadUpdateSolution.BuildFailureMessage("/roots/dotnet", 1, lines);

			Assert.DoesNotContain("line 40", message);
			Assert.Contains("line 41", message);
			Assert.Contains("line 50", message);
		}

		[Theory]
		[InlineData(false, true, true)]
		[InlineData(false, false, false)]
		[InlineData(true, true, false)]
		[InlineData(true, false, false)]
		public void ShouldRunElevated_Only_Off_Windows_For_A_Protected_Root(bool isWindows, bool requiresElevation, bool expected)
		{
			// A root-owned SDK on macOS/Linux has to go through sudo or the authorization
			// dialog; Windows elevates the whole fix child instead.
			Assert.Equal(expected, DotNetWorkloadUpdateSolution.ShouldRunElevated(isWindows, requiresElevation));
		}

		[Theory]
		[InlineData(false, false, true)]
		[InlineData(false, true, false)]
		[InlineData(true, false, false)]
		[InlineData(true, true, false)]
		public void RequiresElevation_Not_For_A_User_Local_Root(bool hasUserLocalMarker, bool isRootWritable, bool expected)
		{
			// #609: a user-local SDK (Ubuntu's apt one) updates the user's workloads. Under sudo the
			// update would go to root's home instead, so it must run as the current user.
			Assert.Equal(expected, DotNetWorkloadUpdateSolution.RequiresElevationFor(hasUserLocalMarker, isRootWritable));
		}

		[Fact]
		public void HasUserLocalWorkloadMarker_Finds_The_Marker_Of_Any_Band()
		{
			var root = Path.Combine(Path.GetTempPath(), $"uno-check-root-{Guid.NewGuid():N}");
			try
			{
				Directory.CreateDirectory(Path.Combine(root, "metadata", "workloads", "10.0.100"));
				Assert.False(DotNetWorkloadUpdateSolution.HasUserLocalWorkloadMarker(root));

				Directory.CreateDirectory(Path.Combine(root, "metadata", "workloads", "10.0.300"));
				File.WriteAllText(Path.Combine(root, "metadata", "workloads", "10.0.300", "userlocal"), "");
				Assert.True(DotNetWorkloadUpdateSolution.HasUserLocalWorkloadMarker(root));
			}
			finally
			{
				Directory.Delete(root, recursive: true);
			}
		}

		[Fact]
		public void HasUserLocalWorkloadMarker_Is_False_Without_Metadata()
		{
			Assert.False(DotNetWorkloadUpdateSolution.HasUserLocalWorkloadMarker(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}")));
		}
	}
}
