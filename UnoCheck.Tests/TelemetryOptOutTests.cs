using System;
using DotNetCheck;

namespace UnoCheck.Tests;

/// <summary>
/// The Uno Platform telemetry article documents <c>UNO_PLATFORM_TELEMETRY_OPTOUT=1</c> or <c>true</c> (uno.check#665).
/// </summary>
public class TelemetryOptOutTests
{
    private const string OptOutVariable = "UNO_PLATFORM_TELEMETRY_OPTOUT";

    [Theory]
    [InlineData("1")]
    [InlineData("true")]
    [InlineData("TRUE")]
    [InlineData("yes")]
    [InlineData("on")]
    [InlineData(" 1 ")]
    public void OptOut_Value_Disables_Telemetry(string value)
    {
        var previous = Environment.GetEnvironmentVariable(OptOutVariable);
        try
        {
            Environment.SetEnvironmentVariable(OptOutVariable, value);

            Assert.False(TelemetryClient.IsEnabled());
        }
        finally
        {
            Environment.SetEnvironmentVariable(OptOutVariable, previous);
        }
    }
}
