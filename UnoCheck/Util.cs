using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Spectre.Console;

namespace DotNetCheck
{
	public class Util
	{
        // Skips that an IDE makes redundant: with one of these installed the workloads are its
        // responsibility, and the user asked for this by passing --ide. There is deliberately no
        // unconditional list beside them — a checkup that "list" advertises has to be one that a
        // run will actually examine, or the two commands disagree about what the tool checks.
        public static string[] RiderSkips = ["vswin","vswinworkloads"];
        public static string[] VSCodeSkips = ["vswin","vswinworkloads"];
        public static string[] VSSkips = ["vswin","vswinworkloads"];

        public static void UpdateSkips(CheckSettings settings, string[] skips)
        {
	        var currentSkips = settings.Skip?.ToList() ?? [];
	        currentSkips.AddRange(skips);
	        settings.Skip = currentSkips.Distinct().ToArray();
        }
		public static void LogAlways(string message)
		{
			Console.WriteLine(message);
		}

		public static void Log(string message)
		{
			if (Verbose)
			{
				Console.WriteLine(message);

				if (!string.IsNullOrEmpty(LogFile))
				{
					File.AppendAllText(LogFile, $"{message}{Environment.NewLine}");
				}
			}
		}

		/// <summary>
		/// How a command runs as root, for the verbose line that says so.
		/// </summary>
		internal enum ElevationMethod
		{
			Sudo,
			MacOsAdministratorDialog,
			Pkexec,
		}

		/// <summary>
		/// Logs, in verbose mode, a command that is about to run as root. With passwordless sudo
		/// nothing else in the output showed it: on Linux and macOS the <c>SHELL:</c> line named a
		/// temporary script rather than the command in it, and sudo itself prints nothing (#673).
		/// </summary>
		internal static void LogElevatedCommand(ElevationMethod method, string executable, IEnumerable<string> arguments)
			=> Log(BuildElevatedCommandLogLine(method, executable, arguments));

		internal static string BuildElevatedCommandLogLine(ElevationMethod method, string executable, IEnumerable<string> arguments)
		{
			var how = method switch
			{
				ElevationMethod.MacOsAdministratorDialog => "through the macOS administrator dialog",
				ElevationMethod.Pkexec => "through pkexec",
				_ => "with sudo",
			};

			return $"Running as root {how}: {FormatCommandLineForLog(executable, arguments)}";
		}

		/// <summary>
		/// Joins a command and its arguments for a log line. Only the parts a shell would split or
		/// expand are quoted, so a plain command reads as typed and one with spaces stays unambiguous.
		/// </summary>
		internal static string FormatCommandLineForLog(string executable, IEnumerable<string> arguments)
		{
			var parts = new List<string> { QuoteForLogIfNeeded(executable) };
			if (arguments != null)
			{
				foreach (var argument in arguments)
					parts.Add(QuoteForLogIfNeeded(argument));
			}

			return string.Join(" ", parts);
		}

		static string QuoteForLogIfNeeded(string value)
		{
			if (string.IsNullOrEmpty(value))
				return MacOsAdministratorCommandRunner.PosixShellQuote(value);

			foreach (var c in value)
			{
				if (!char.IsLetterOrDigit(c) && "-_./=:,+@%".IndexOf(c) < 0)
					return MacOsAdministratorCommandRunner.PosixShellQuote(value);
			}

			return value;
		}

		public static void Exception(Exception ex)
		{
			if (Verbose)
			{
				AnsiConsole.WriteException(ex);

				if (!string.IsNullOrEmpty(LogFile))
				{
					File.AppendAllText(LogFile, $"{ex}{Environment.NewLine}");
				}
			}
		}

		public static bool Verbose { get; set; }
		public static string LogFile { get; set; }
		public static bool CI { get; set; }
		public static bool NonInteractive { get; set; }
		public static bool AllowElevationPrompt { get; set; }

		/// <summary>
		/// Structured hosts cannot provide a terminal for sudo. On macOS, use the system
		/// administrator authorization dialog for the individual command instead.
		/// CI remains strictly non-interactive.
		/// </summary>
		public static bool UseMacOsAdministratorPrompt
			=> ShouldUseMacOsAdministratorPrompt(IsMac, CI, Json.JsonlOutput.Enabled, AllowElevationPrompt, IsMac && IsAdmin());

		internal static bool ShouldUseMacOsAdministratorPrompt(bool isMac, bool ci, bool structuredOutput, bool allowElevationPrompt, bool isAdmin = false)
			=> isMac && !ci && structuredOutput && allowElevationPrompt && !isAdmin;

		/// <summary>
		/// Linux analog of <see cref="UseMacOsAdministratorPrompt"/>: the polkit dialog
		/// (pkexec) authorizes the individual command on structured desktop hosts.
		/// CI remains strictly non-interactive.
		/// </summary>
		public static bool UseLinuxAdministratorPrompt
			=> ShouldUseLinuxAdministratorPrompt(IsLinux, CI, Json.JsonlOutput.Enabled, AllowElevationPrompt);

		internal static bool ShouldUseLinuxAdministratorPrompt(bool isLinux, bool ci, bool structuredOutput, bool allowElevationPrompt)
			=> isLinux && !ci && structuredOutput && allowElevationPrompt;

		/// <summary>Any platform-native per-command authorization dialog is active.</summary>
		public static bool UseAdministratorPrompt
			=> UseMacOsAdministratorPrompt || UseLinuxAdministratorPrompt;

		public static Dictionary<string, string> EnvironmentVariables { get; } = new Dictionary<string, string>();

		public static Platform Platform
		{
			get
			{
				if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
					return Platform.Windows;

				if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
					return Platform.OSX;

				if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) || RuntimeInformation.IsOSPlatform(OSPlatform.FreeBSD))
					return Platform.Linux;

				return Platform.Windows;
			}
		}

		public static bool Is64
		{
			get
			{
				if (Platform == Platform.Windows && RuntimeInformation.OSArchitecture == Architecture.X86)
					return false;
				return true;
			}
		}

		public static bool IsArm64
			=> RuntimeInformation.OSArchitecture == Architecture.Arm64;

		public static bool IsWindows
			=> Platform == Platform.Windows;

		public static bool IsMac
			=> Platform == Platform.OSX;

		public static bool IsLinux
			=> Platform == Platform.Linux;

		public const string ArchWin = "win";
		public const string ArchWin64 = "win64";
		public const string ArchWinArm64 = "winArm64";
		public const string ArchOsx = "osx";
		public const string ArchOsxArm64 = "osxArm64";

		public static bool IsArchCompatible(string arch)
        {
			if (string.IsNullOrEmpty(arch))
				return true;

			arch = arch.ToLowerInvariant().Trim();

			if (arch == ArchWin)
				return IsWindows && !Is64 && !IsArm64;
			else if(arch == ArchWin64)
				return IsWindows && Is64 && !IsArm64;
			else if (arch == ArchWinArm64)
				return IsWindows && IsArm64;
			else if (arch == ArchOsx)
				return IsMac && !IsArm64;
			else if (arch == ArchOsxArm64)
				return IsMac && IsArm64;

			return false;
		}

		[DllImport("libc")]
#pragma warning disable IDE1006 // Naming Styles
		static extern uint getuid();
#pragma warning restore IDE1006 // Naming Styles


		public static bool IsAdmin()
		{
			try
			{
				if (IsWindows)
				{
#pragma warning disable IDE0079 // remove unnecessary pragma suppression
#pragma warning disable CA1416 // Validate platform compatibility as this is only executed on windows
					using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent())
					{
						var principal = new System.Security.Principal.WindowsPrincipal(identity);
						if (!principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
						{
							return false;
						}
#pragma warning restore CA1416 // Validate platform compatibility
#pragma warning restore IDE0079 // remove unnecessary pragma suppression
					}
				}
				else if (getuid() != 0)
				{
					return false;
				}
			}
			catch
			{
				return false;
			}

			return true;
		}

		public static bool Delete(string path, bool isFile)
		{
			if (!Util.IsWindows)
			{
				// Delete the destination as su
				//		sudo rm -rf destination
				var args = $"-c 'sudo rm -rf \"{path}\"'";

				if (Verbose)
					Console.WriteLine($"{ShellProcessRunner.MacOSShell} {args}");

				var p = new ShellProcessRunner(new ShellProcessRunnerOptions(ShellProcessRunner.MacOSShell, args)
				{
					RedirectOutput = Verbose
				});

				p.WaitForExit();

				return true;
			}
			else
			{
				try
				{
					if (isFile)
						File.Delete(path);
					else
						Directory.Delete(path, true);

					return true;
				}
				catch (Exception ex)
				{
					Util.Exception(ex);
				}
			}

			return false;
		}

		/// <summary>
		/// Turns a failed command into a thrown fix failure. A solution that discards an exit
		/// code leaves the fix runner with nothing to observe, so the run reports the fix as
		/// applied while the underlying command did nothing — hosts then show a successful fix
		/// next to a check that still fails. The tail of the output travels with the exception
		/// because that is where the actionable reason (permissions, network, missing package)
		/// lives.
		/// </summary>
		internal static void ThrowIfFailed(ShellProcessRunner.ShellProcessResult result, string description)
		{
			if (result is null || result.Success)
				return;

			throw new InvalidOperationException(BuildCommandFailureMessage(description, result));
		}

		internal static string BuildCommandFailureMessage(string description, ShellProcessRunner.ShellProcessResult result)
		{
			var tail = string.Join(
				System.Environment.NewLine,
				result.StandardOutput
					.Concat(result.StandardError)
					.Where(line => !string.IsNullOrWhiteSpace(line))
					.TakeLast(10));

			return $"{description} exited with code {result.ExitCode}."
				+ (tail.Length == 0 ? string.Empty : $" Output:{System.Environment.NewLine}{tail}");
		}

		/// <summary>
		/// Wraps a shell command so <c>sudo</c> covers all of it, not just its first command.
		/// A chained command like <c>mkdir -p d &amp;&amp; cp a b</c> prefixed with <c>sudo</c>
		/// elevates only the <c>mkdir</c>; the copy then runs as the current user and fails on
		/// the protected destinations the sudo path exists for. Running the shell itself under
		/// sudo keeps the whole chain elevated.
		/// Pure and internal so the quoting is unit-testable without invoking sudo.
		/// </summary>
		internal static string BuildElevatedShellCommand(string command)
			=> $"sudo {ShellProcessRunner.MacOSShell} -c {MacOsAdministratorCommandRunner.PosixShellQuote(command)}";

		/// <summary>
		/// Whether the current user can create files under <paramref name="path"/> — probed by
		/// actually creating one, since ACLs, redirection and read-only mounts all make an
		/// attribute check unreliable. Used to decide <see cref="Models.Solution.RequiresElevation"/>
		/// for solutions whose target location depends on the machine layout (a user-local
		/// .NET root needs no elevation; the same install under Program Files does).
		/// Walks up to the nearest existing ancestor so a not-yet-created target still answers.
		/// </summary>
		public static bool IsDirectoryWritable(string path)
		{
			var candidate = path;
			while (!string.IsNullOrEmpty(candidate) && !Directory.Exists(candidate))
				candidate = Path.GetDirectoryName(candidate);

			if (string.IsNullOrEmpty(candidate))
				return false;

			try
			{
				var probe = Path.Combine(candidate, $".uno-check-write-{Guid.NewGuid():N}");
				using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
				return true;
			}
			catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
			{
				return false;
			}
		}

		public static Task<ShellProcessRunner.ShellProcessResult> ShellCommand(string cmd, string workingDir, bool verbose, string[] args)
			=> ShellCommand(cmd, workingDir, verbose, System.Threading.CancellationToken.None, args);

		public static Task<ShellProcessRunner.ShellProcessResult> ShellCommand(string cmd, string workingDir, bool verbose, System.Threading.CancellationToken cancellationToken, string[] args)
		{
			var cli = new ShellProcessRunner(new ShellProcessRunnerOptions(cmd, string.Empty, cancellationToken)
			{
				ArgumentList = args,
				WorkingDirectory = workingDir,
				Verbose = verbose,
				UseSystemShell = false,
			});
			return Task.FromResult(cli.WaitForExit());
		}

		public static Task<ShellProcessRunner.ShellProcessResult> WrapShellCommandWithSudo(string cmd, string[] args)
			=> WrapShellCommandWithSudo(cmd, null, false, System.Threading.CancellationToken.None, args);

		public static Task<ShellProcessRunner.ShellProcessResult> WrapShellCommandWithSudo(string cmd, string workingDir, bool verbose, string[] args)
			=> WrapShellCommandWithSudo(cmd, workingDir, verbose, System.Threading.CancellationToken.None, args);

		public static Task<ShellProcessRunner.ShellProcessResult> WrapShellCommandWithSudoNoPrompt(string cmd, string workingDir, bool verbose, string[] args)
			=> WrapShellCommandWithSudo(cmd, workingDir, verbose, System.Threading.CancellationToken.None, true, args);

		public static Task<ShellProcessRunner.ShellProcessResult> WrapShellCommandWithSudoNoPrompt(string cmd, string workingDir, bool verbose, System.Threading.CancellationToken cancellationToken, string[] args)
			=> WrapShellCommandWithSudo(cmd, workingDir, verbose, cancellationToken, true, args);

		public static Task<ShellProcessRunner.ShellProcessResult> WrapShellCommandWithSudo(string cmd, string workingDir, bool verbose, System.Threading.CancellationToken cancellationToken, string[] args)
			=> WrapShellCommandWithSudo(cmd, workingDir, verbose, cancellationToken, false, args);

		public static Task<ShellProcessRunner.ShellProcessResult> WrapShellCommandWithSudo(string cmd, string workingDir, bool verbose, System.Threading.CancellationToken cancellationToken, bool noPrompt, string[] args)
		{
			if (!noPrompt && UseMacOsAdministratorPrompt)
			{
				return MacOsAdministratorCommandRunner.RunAsync(
					cmd,
					workingDir,
					verbose,
					cancellationToken,
					args);
			}

			if (!noPrompt && UseLinuxAdministratorPrompt)
			{
				return Task.FromResult(LinuxAdministratorCommandRunner.Run(
					cmd,
					workingDir,
					verbose,
					cancellationToken,
					args));
			}

			var actualCmd = cmd;
			var actualArgs = string.Join(" ", args);

			if (!Util.IsWindows)
			{
				LogElevatedCommand(ElevationMethod.Sudo, cmd, args);

				actualCmd = ShellProcessRunner.MacOSShell;
				var sudoPrefix = noPrompt ? "sudo -n" : "sudo";
				// Wrap `cmd` in shell double quotes so a DOTNET_ROOT or SDK path that contains
				// spaces (e.g., "/Users/me/My SDK/dotnet") survives tokenization by the inner
				// shell once the outer `'...'` block is unwrapped. Without this, sudo retries on
				// such installs fail with "command not found".
				var quotedCmd = ShellDoubleQuote(cmd);
				// Quote every argument before interpolation. These quotes become syntax for
				// the command executed by the shell and prevent argument injection.
				var quotedArgs = string.Join(" ", args.Select(MacOsAdministratorCommandRunner.PosixShellQuote));
				var escapedArgs = quotedArgs.Replace("'", "'\\''");
				actualArgs = $"-c '{sudoPrefix} {quotedCmd} {escapedArgs}'";
			}

			var cli = new ShellProcessRunner(new ShellProcessRunnerOptions(actualCmd, actualArgs, cancellationToken) { WorkingDirectory = workingDir, Verbose = verbose } );
			return cli.WaitForExitAsync();
		}

		/// <summary>
		/// Wraps <paramref name="s"/> in POSIX shell double quotes, escaping the four characters
		/// that retain special meaning inside <c>"..."</c>: <c>\</c>, <c>$</c>, <c>`</c>, and <c>"</c>.
		/// Suitable for embedding inside an outer single-quoted shell block as a single token.
		/// </summary>
		internal static string ShellDoubleQuote(string s)
		{
			if (s == null)
				return "\"\"";

			var sb = new StringBuilder(s.Length + 2);
			sb.Append('"');
			foreach (var c in s)
			{
				if (c == '\\' || c == '$' || c == '`' || c == '"')
					sb.Append('\\');
				sb.Append(c);
			}
			sb.Append('"');
			return sb.ToString();
		}

		/// <summary>
		/// Runs the command with sudo by prompting for the password in-process first,
		/// then piping it to <c>sudo -S</c> via stdin.
		/// Output is captured (so failure diagnostics survive in the returned result) and
		/// also mirrored to the terminal so the user can watch live progress for long-running
		/// installs/repairs. This does not rely on sudo prompting on <c>/dev/tty</c>; it avoids
		/// the macOS sudo PTY relay that can hang indefinitely when started from
		/// <c>.NET Process.Start</c>, because stdin is a pipe (not a TTY) and is closed after
		/// the password write.
		/// </summary>
		public static Task<ShellProcessRunner.ShellProcessResult> WrapShellCommandWithSudoInteractive(string cmd, string workingDir, bool verbose, System.Threading.CancellationToken cancellationToken, string[] args)
		{
			var actualCmd = cmd;
			var actualArgs = string.Join(" ", args);

			if (!Util.IsWindows)
			{
				cancellationToken.ThrowIfCancellationRequested();

				// Prompt the user for the sudo password before starting the process.
				var password = ReadPasswordFromConsole();
				if (password == null)
				{
					return Task.FromResult(new ShellProcessRunner.ShellProcessResult(
						new List<string>(),
						new List<string>
						{
							"Unable to perform sudo elevation because no password could be read from the console. " +
							"This can happen when standard input or standard output is redirected, the terminal is non-interactive, " +
							"or no password was entered. Please rerun this command in an interactive terminal, avoid redirecting console I/O while entering the password, or configure passwordless sudo."
						},
						-1));
				}

				LogElevatedCommand(ElevationMethod.Sudo, cmd, args);

				// sudo -S: read password from stdin (pipe) instead of /dev/tty.
				// This avoids the macOS PTY relay (exec_pty) that hangs when the child
				// process exits but the relay's stdin (the terminal) stays open.
				// sudo -p "": suppress sudo's own "Password:" prompt since we already prompted.
				// Quote `cmd` because UseSystemShell=false means .NET (not the shell) tokenizes
				// the args string with Windows-style rules — an unquoted dotnet path that contains
				// spaces (e.g., a home directory like "/Users/My Name/.dotnet/dotnet") would
				// otherwise be split into multiple tokens and the retry would fail with
				// "command not found".
				actualCmd = "sudo";
				actualArgs = $"-S -p \"\" {QuoteForProcessArgs(cmd)} {actualArgs}";

				// Mirror captured output to the console so the user can watch live progress.
				// Skip the callback when verbose is on, since ShellProcessRunner already echoes
				// every line under verbose mode and we'd otherwise double-print.
				Action<string> echo = (Util.Verbose || verbose) ? null : static line => Console.WriteLine(line);

				return Task.FromResult(RunWithStdinPassword(actualCmd, actualArgs, workingDir, verbose, echo, password, cancellationToken));
			}

			var fallback = new ShellProcessRunner(new ShellProcessRunnerOptions(actualCmd, actualArgs, cancellationToken) { WorkingDirectory = workingDir, Verbose = verbose });
			return Task.FromResult(fallback.WaitForExit());
		}

		/// <summary>
		/// Launches <paramref name="exe"/> with stdin redirected, writes <paramref name="password"/>
		/// followed by a newline, closes stdin, and returns the captured result. Used by
		/// <see cref="WrapShellCommandWithSudoInteractive"/> to feed the user's password to
		/// <c>sudo -S</c>.
		///
		/// On minimal environments where the launched binary is missing (e.g., a stripped-down
		/// Linux container without sudo), <c>Process.Start</c> throws <see cref="System.ComponentModel.Win32Exception"/>
		/// from inside the <c>ShellProcessRunner</c> constructor. Catching it here turns that into
		/// an actionable <c>ShellProcessResult</c> instead of an unhandled exception that would
		/// crash the caller mid-install.
		/// </summary>
		internal static ShellProcessRunner.ShellProcessResult RunWithStdinPassword(
			string exe,
			string args,
			string workingDir,
			bool verbose,
			Action<string> outputCallback,
			string password,
			System.Threading.CancellationToken cancellationToken)
		{
			ShellProcessRunner cli;
			try
			{
				cli = new ShellProcessRunner(new ShellProcessRunnerOptions(exe, args, cancellationToken)
				{
					WorkingDirectory = workingDir,
					Verbose = verbose,
					RedirectInput = true,
					// Capture stdout/stderr so failure diagnostics (disk full, specific error
					// lines, etc.) reach BuildCliFailureMessage instead of being lost to the
					// terminal.
					RedirectOutput = true,
					OutputCallback = outputCallback,
					UseSystemShell = false
				});
			}
			catch (System.ComponentModel.Win32Exception ex)
			{
				return new ShellProcessRunner.ShellProcessResult(
					new List<string>(),
					new List<string>
					{
						$"Unable to launch `{exe}` for elevation: {ex.Message}. " +
						"Install sudo (or rerun this command as root) and try again."
					},
					-1);
			}

			// Pipe the password to sudo's stdin, then close the stream so sudo
			// (and any child processes) see EOF. This ensures the PTY relay's
			// stdin side is closed, allowing it to exit after the child finishes.
			try
			{
				cli.Write(password + "\n");
				cli.FlushAndCloseInput();
			}
			catch (System.IO.IOException)
			{
				// Process exited before we could write (e.g., sudo not found).
			}
			catch (ObjectDisposedException)
			{
				// Process was already disposed.
			}
			catch (InvalidOperationException)
			{
				// StandardInput not available.
			}

			return cli.WaitForExit();
		}

		/// <summary>
		/// Quotes <paramref name="arg"/> for inclusion in a <c>ProcessStartInfo.Arguments</c> string
		/// when <c>UseShellExecute</c> is false. Both Windows and Unix .NET parse that string with
		/// Windows-style command-line rules, so an argument containing spaces, tabs, quotes, or
		/// backslashes must be wrapped in double quotes with embedded quotes/backslashes escaped.
		/// </summary>
		internal static string QuoteForProcessArgs(string arg)
		{
			if (string.IsNullOrEmpty(arg))
				return "\"\"";

			var needsQuoting = false;
			foreach (var c in arg)
			{
				if (c == ' ' || c == '\t' || c == '\n' || c == '\v' || c == '"' || c == '\\')
				{
					needsQuoting = true;
					break;
				}
			}

			if (!needsQuoting)
				return arg;

			// Each backslash that precedes a literal quote (or the closing quote) must be doubled,
			// and each embedded quote must be backslash-escaped. Lone backslashes that don't precede
			// a quote are passed through as-is.
			var sb = new StringBuilder(arg.Length + 2);
			sb.Append('"');
			var backslashes = 0;
			foreach (var c in arg)
			{
				if (c == '\\')
				{
					backslashes++;
				}
				else if (c == '"')
				{
					sb.Append('\\', backslashes * 2 + 1);
					sb.Append('"');
					backslashes = 0;
				}
				else
				{
					if (backslashes > 0)
					{
						sb.Append('\\', backslashes);
						backslashes = 0;
					}
					sb.Append(c);
				}
			}
			if (backslashes > 0)
				sb.Append('\\', backslashes * 2);
			sb.Append('"');
			return sb.ToString();
		}

		/// <summary>
		/// Ensures sudo credentials are cached so subsequent <c>sudo -n</c> calls succeed
		/// without prompting. Must be called BEFORE entering any AnsiConsole.Status/Live
		/// block — otherwise sudo's password prompt is hidden by the live spinner.
		///
		/// Returns true on Windows (no-op), or when <c>sudo -n true</c> already succeeds
		/// (cached credentials or NOPASSWD). Otherwise invokes <c>sudo -v</c> directly:
		/// sudo prompts the user on <c>/dev/tty</c>, masks input, handles retries, and
		/// refreshes its own credential cache — uno-check never touches the password.
		///
		/// Returns false in CI / non-interactive mode when credentials aren't already
		/// cached, or when sudo exits non-zero (wrong password, sudo not installed).
		/// Callers should proceed and let the actual elevated command surface a clear
		/// error if elevation truly isn't available.
		/// </summary>
		public static async Task<bool> EnsureSudoCredentialsCachedAsync(System.Threading.CancellationToken cancellationToken = default)
		{
			if (IsWindows)
				return true;

			cancellationToken.ThrowIfCancellationRequested();

			// Probe with `sudo -n true`. If it succeeds, creds are already cached or
			// the user has NOPASSWD — no prompt required.
			var probe = await WrapShellCommandWithSudoNoPrompt("true", null, false, cancellationToken, Array.Empty<string>());
			if (probe.ExitCode == 0)
				return true;

			if (NonInteractive || CI)
				return false;

			Console.WriteLine("Elevated privileges are required to install .NET workloads.");

			// `sudo -v`: validate (refresh cached credentials) without running a command.
			// Sudo prompts the user directly on /dev/tty, masks input itself, and applies
			// its own retry policy. We do NOT capture the password — RedirectInput is
			// false so sudo reads the TTY, RedirectOutput is false so sudo's "Password:"
			// prompt and any error messages go straight to the user's terminal.
			//
			// `sudo -v` exits quickly without launching a child, so the macOS PTY relay
			// (exec_pty) hang that motivated `sudo -S` for long-running installs does
			// not apply here.
			//
			// The constructor's Process.Start throws Win32Exception on hosts where sudo
			// isn't installed at all (minimal Linux/macOS containers). Catching it here
			// honors the documented contract — return false so the caller's friendly
			// "handshake did not succeed" path runs — instead of letting an unhandled
			// exception bypass it.
			ShellProcessRunner validate;
			try
			{
				validate = new ShellProcessRunner(new ShellProcessRunnerOptions("sudo", "-v", cancellationToken)
				{
					RedirectInput = false,
					RedirectOutput = false,
					UseSystemShell = false
				});
			}
			catch (System.ComponentModel.Win32Exception ex)
			{
				Log($"Could not launch `sudo -v`: {ex.Message}. Treating elevation as unavailable.");
				return false;
			}

			var result = validate.WaitForExit();
			return result.ExitCode == 0;
		}

		/// <summary>
		/// Reads a password from the console with masked input (characters are not echoed).
		/// Returns null if the user enters an empty password, if standard input or
		/// standard output is redirected (e.g., <c>uno-check --fix &gt; log.txt</c> sends
		/// the "Password:" prompt to the log file and leaves the user typing blind), or
		/// if the console is otherwise unavailable (non-interactive terminal). Callers
		/// must treat null as "elevation prompt is not possible here" and surface the
		/// generic handshake-failed message.
		/// </summary>
		internal static string ReadPasswordFromConsole()
		{
			try
			{
				// Treat redirected stdin OR stdout as non-interactive. Stdin redirection
				// means Console.ReadKey can't read the password; stdout redirection means
				// the "Password:" prompt would go to the redirected stream and the user
				// would never see it (and would type a hidden password into the terminal
				// blind). Either case must bail out before prompting.
				if (Console.IsInputRedirected || Console.IsOutputRedirected)
					return null;

				Console.Write("Password: ");
				var password = new System.Text.StringBuilder();
				while (true)
				{
					var key = Console.ReadKey(intercept: true);
					if (key.Key == ConsoleKey.Enter)
						break;
					if (key.Key == ConsoleKey.Backspace)
					{
						if (password.Length > 0)
							password.Remove(password.Length - 1, 1);
					}
					else if (!char.IsControl(key.KeyChar))
					{
						password.Append(key.KeyChar);
					}
				}
				Console.WriteLine();
				return password.Length > 0 ? password.ToString() : null;
			}
			catch (InvalidOperationException)
			{
				// Console.ReadKey is unavailable (e.g., stdin redirected in a wrapper script).
				return null;
			}
		}

		/// <summary>
		/// The shell command that copies <paramref name="intermediate"/> into place. A directory
		/// is copied as <c>src/.</c>: <c>src/</c> merges on BSD <c>cp</c> but nests
		/// <c>src</c> inside an existing destination on GNU <c>cp</c>.
		/// </summary>
		internal static string BuildElevatedCopyCommand(string destDir, string intermediate, string destination, bool isFile)
		{
			var quotedDestDir = MacOsAdministratorCommandRunner.PosixShellQuote(destDir);
			var quotedIntermediate = MacOsAdministratorCommandRunner.PosixShellQuote(intermediate);
			var quotedDestination = MacOsAdministratorCommandRunner.PosixShellQuote(destination);

			return isFile
				? $"mkdir -p {quotedDestDir} && cp -pP {quotedIntermediate} {quotedDestination}"
				: $"mkdir -p {quotedDestDir} && cp -pPR {quotedIntermediate}/. {quotedDestination}";
		}

		public static async Task<bool> WrapCopyWithShellSudo(string destination, bool isFile, Func<string, Task<bool>> wrapping)
		{
			var intermediate = destination;

			var destDir = intermediate;
			if (isFile)
				destDir = new FileInfo(destDir).Directory.FullName;

			if (!Util.IsWindows)
			{
				if (isFile)
					intermediate = Path.Combine(Path.GetTempFileName());
				else
					intermediate = Path.Combine(Path.GetTempPath(), System.Guid.NewGuid().ToString());
			}

			// If windows, we'll delete the directory or file at destination here
			if (Util.IsWindows)
			{
				var dir = isFile ? new FileInfo(destination).Directory.FullName : new DirectoryInfo(destination).FullName;

				if (!Directory.Exists(dir))
					Directory.CreateDirectory(dir);
			}

			var r = await wrapping(intermediate);

			if (r && !Util.IsWindows)
			{
				var copyCommand = BuildElevatedCopyCommand(destDir, intermediate, destination, isFile);

				if (UseMacOsAdministratorPrompt)
				{
					var elevatedResult = MacOsAdministratorCommandRunner.Run(
						ShellProcessRunner.MacOSShell,
						workingDirectory: null,
						verbose: Verbose,
						cancellationToken: System.Threading.CancellationToken.None,
						arguments: new[] { "-c", copyCommand });

					if (!elevatedResult.Success)
						throw new InvalidOperationException(elevatedResult.GetOutput());

					return true;
				}

				if (UseLinuxAdministratorPrompt)
				{
					// pkexec takes argv directly; the shell here only carries the && chain.
					var elevatedResult = LinuxAdministratorCommandRunner.Run(
						"/bin/sh",
						workingDirectory: null,
						verbose: Verbose,
						cancellationToken: System.Threading.CancellationToken.None,
						arguments: new[] { "-c", copyCommand });

					if (!elevatedResult.Success)
						throw new InvalidOperationException(elevatedResult.GetOutput());

					return true;
				}

				// Elevate the whole chain, not just its first command. copyCommand is
				//		mkdir -p destDir && cp -pP intermediate destination
				// so a leading "sudo " applies to mkdir alone and leaves the copy running as
				// the current user — which fails against exactly the protected destinations
				// this fallback exists for. Running the shell itself under sudo keeps both
				// halves elevated:
				//		sudo /bin/sh -c 'mkdir -p destDir && cp -pP intermediate destination'
				var innerCommand = BuildElevatedShellCommand(copyCommand);
				var args = $"-c '{innerCommand.Replace("'", "'\\''")}'";

				LogElevatedCommand(ElevationMethod.Sudo, ShellProcessRunner.MacOSShell, new[] { "-c", copyCommand });

				var p = new ShellProcessRunner(new ShellProcessRunnerOptions(ShellProcessRunner.MacOSShell, args)
				{
					RedirectOutput = Verbose
				});

				var sudoResult = p.WaitForExit();

				// The authorization-dialog paths above throw on failure; this one used to
				// discard the result, so a refused or failed sudo copy still reported the
				// fix as applied. Fail the same way instead of silently doing nothing.
				if (!sudoResult.Success)
					throw new InvalidOperationException(
						$"Elevated copy to '{destination}' failed with exit code {sudoResult.ExitCode}."
						+ (Verbose ? $" Output:{Environment.NewLine}{sudoResult.GetOutput()}" : string.Empty));
			}

			return r;
		}

		public static void DirectoryCopy(string sourceDirName, string destDirName, bool copySubDirs)
		{
			// Get the subdirectories for the specified directory.
			var dir = new DirectoryInfo(sourceDirName);

			if (!dir.Exists)
				return;

			var dirs = dir.GetDirectories();

			// If the destination directory doesn't exist, create it.
			Directory.CreateDirectory(destDirName);

			// Get the files in the directory and copy them to the new location.
			var files = dir.GetFiles();
			foreach (var file in files)
			{
				var tempPath = Path.Combine(destDirName, file.Name);
				file.CopyTo(tempPath, false);
			}

			// If copying subdirectories, copy them and their contents to new location.
			if (copySubDirs)
			{
				foreach (var subdir in dirs)
				{
					var tempPath = Path.Combine(destDirName, subdir.Name);
					DirectoryCopy(subdir.FullName, tempPath, copySubDirs);
				}
			}
		}
	}

	public enum Platform
	{
		Windows,
		OSX,
		Linux
	}
}
