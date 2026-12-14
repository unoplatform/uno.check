using Spectre.Console;

namespace UnoCheck.Tests;

/// <summary>
/// In verbose mode, <c>Util.Exception</c> prints a failed fix with <c>AnsiConsole.WriteException</c>.
/// Spectre.Console 0.50.0 threw <see cref="IndexOutOfRangeException"/> while formatting an exception
/// whose inner exception was never thrown, such as HttpClient's timeout. That ended the whole run with
/// "Index was outside the bounds of the array." and hid the failure it was printing.
/// </summary>
public class SpectreExceptionRenderingTests
{
    [Fact]
    public void WriteException_RendersAnInnerExceptionThatWasNeverThrown()
    {
        // Arrange: HttpClient reports a timeout as a thrown TaskCanceledException that wraps a
        // TimeoutException nobody threw, so the inner exception has no stack trace.
        var exception = Capture(() => throw new TaskCanceledException(
            "The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing.",
            new TimeoutException("The operation was canceled.")));
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(output) });
        console.Profile.Width = 500;

        // Act
        var error = Record.Exception(() => console.WriteException(exception));

        // Assert
        Assert.Null(error);
        Assert.Contains("HttpClient.Timeout", output.ToString());
        Assert.Contains("TimeoutException", output.ToString());
    }

    static Exception Capture(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            return ex;
        }

        throw new InvalidOperationException("The action didn't throw.");
    }
}
