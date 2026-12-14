using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DotNetCheck
{
	public class ShellProcessRunnerOptions
	{
		public ShellProcessRunnerOptions(string exe, string args)
			: this(exe, args, CancellationToken.None)
		{
		}

		public ShellProcessRunnerOptions(string exe, string args, CancellationToken cancellationToken)
		{
			Executable = exe;
			Args = args;
			CancellationToken = cancellationToken;
		}
		 
		public string Executable { get; set; }
		public string Args { get; set; }
		public IReadOnlyList<string> ArgumentList { get; set; }

		public bool Verbose { get;set; }

		public CancellationToken CancellationToken { get; set; } = CancellationToken.None;

		public Action<string> OutputCallback { get; set; }

		public bool RedirectOutput { get; set; } = true;

		public bool RedirectInput { get; set; } = false;

		public bool UseSystemShell { get; set; } = true;

		public string WorkingDirectory { get; set; }

		public IReadOnlyDictionary<string, string> EnvironmentVariables { get; set; } = new Dictionary<string, string>();

		public Encoding OutputEncoding { get; set; }
	}

	public class ShellProcessRunner
	{
		private static readonly TimeSpan StreamDrainTimeout = TimeSpan.FromSeconds(2);

		public static string MacOSShell
			=> File.Exists("/bin/zsh") ? "/bin/zsh" : "/bin/bash";

		/// <summary>
		/// The script a system-shell command runs from on Linux and macOS.
		/// </summary>
		internal static string BuildShellScript(string executable, string args)
			=> $"\"{executable}\" {args}";

		/// <summary>
		/// The command the verbose <c>SHELL:</c> line shows. On Linux and macOS a system-shell
		/// command runs from a temporary script, and the line used to show only the script's path,
		/// so it never said what ran or that it ran under sudo (#673). It now shows the script's
		/// command. Arguments passed as a list aren't part of
		/// <see cref="ProcessStartInfo.Arguments"/>, so they're shown from the list.
		/// </summary>
		internal static string DescribeCommandForLog(ShellProcessRunnerOptions options, bool isWindows)
		{
			if (options.ArgumentList != null)
				return Util.FormatCommandLineForLog(options.Executable, options.ArgumentList);

			if (options.UseSystemShell && !isWindows)
				return BuildShellScript(options.Executable, options.Args);

			return string.IsNullOrEmpty(options.Args)
				? options.Executable
				: $"{options.Executable} {options.Args}";
		}

		public static ShellProcessResult Run(string executable, string args)
		{
			var p = new ShellProcessRunner(new ShellProcessRunnerOptions(executable, args));
			return p.WaitForExit();
		}

		readonly List<string> standardOutput;
		readonly List<string> standardError;
		readonly Process process;
		readonly bool verbose;
		readonly TaskCompletionSource<bool> processExited = new(TaskCreationOptions.RunContinuationsAsynchronously);
		readonly TaskCompletionSource<bool> outputReadCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
		readonly TaskCompletionSource<bool> errorReadCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public readonly ShellProcessRunnerOptions Options;

		public ShellProcessRunner(ShellProcessRunnerOptions options)
		{
			verbose = Util.Verbose || options.Verbose;
			Options = options;
			standardOutput = new List<string>();
			standardError = new List<string>();

			process = new Process { EnableRaisingEvents = true };
			process.Exited += (s, e) => processExited.TrySetResult(true);

			if (Options.UseSystemShell)
			{
				if (Options.ArgumentList != null)
					throw new ArgumentException("ArgumentList cannot be combined with UseSystemShell.", nameof(options));

				string tmpFile = null;

				if (!Util.IsWindows)
				{
					tmpFile = Path.GetTempFileName();
					File.WriteAllText(tmpFile, BuildShellScript(Options.Executable, Options.Args));
				}

				// process.StartInfo.FileName = Util.IsWindows ? "cmd.exe" : (File.Exists("/bin/zsh") ? "/bin/zsh" : "/bin/bash");
				// process.StartInfo.Arguments = Util.IsWindows ? $"/c \"{executable} {args}\"" : $"-c \"{executable} {args}\"";
				process.StartInfo.FileName = Util.IsWindows ? Options.Executable : MacOSShell;
				process.StartInfo.Arguments = Util.IsWindows ? Options.Args : tmpFile;
			}
			else
			{
				process.StartInfo.FileName = Options.Executable;
				if (Options.ArgumentList == null)
				{
					process.StartInfo.Arguments = Options.Args;
				}
				else
				{
					foreach (var argument in Options.ArgumentList)
						process.StartInfo.ArgumentList.Add(argument);
				}
			}

			process.StartInfo.UseShellExecute = false;

			if (Options.RedirectOutput)
			{
				process.StartInfo.RedirectStandardOutput = true;
				process.StartInfo.RedirectStandardError = true;
			}

			// Process any env variables to be set that might have been set by other checkups
			foreach (var ev in Util.EnvironmentVariables)
				process.StartInfo.Environment[ev.Key] = ev.Value?.ToString();

			foreach (var ev in options.EnvironmentVariables)
				process.StartInfo.Environment[ev.Key] = ev.Value?.ToString();

			if (Options.RedirectInput)
				process.StartInfo.RedirectStandardInput = true;

			if (options.OutputEncoding != null)
			{
				process.StartInfo.StandardOutputEncoding = options.OutputEncoding;
			}

			if (!string.IsNullOrEmpty(options.WorkingDirectory))
				process.StartInfo.WorkingDirectory = options.WorkingDirectory;

			process.OutputDataReceived += (s, e) =>
			{
				if (e.Data == null)
				{
					outputReadCompleted.TrySetResult(true);
					return;
				}

				if (verbose)
					Console.WriteLine(e.Data);

				standardOutput.Add(e.Data);
				Options?.OutputCallback?.Invoke(e.Data);
			};
			process.ErrorDataReceived += (s, e) =>
			{
				if (e.Data == null)
				{
					errorReadCompleted.TrySetResult(true);
					return;
				}

				if (verbose)
					Console.WriteLine(e.Data);

				standardError.Add(e.Data);
				Options?.OutputCallback?.Invoke(e.Data);
			};

			if (verbose)
				Console.WriteLine("SHELL: " + DescribeCommandForLog(Options, Util.IsWindows));

			process.Start();

			if (Options.RedirectOutput)
			{
				process.BeginOutputReadLine();
				process.BeginErrorReadLine();
			}
			else
			{
				outputReadCompleted.TrySetResult(true);
				errorReadCompleted.TrySetResult(true);
			}

			if (Options.CancellationToken != System.Threading.CancellationToken.None)
			{
				Options.CancellationToken.Register(() =>
				{
					try
					{
						if (process?.HasExited == false)
						{
							try
							{
								process.Kill(entireProcessTree: true);
							}
							catch
							{
								process.Kill();
							}
						}
					}
					catch
					{
					}
				});
			}
		}

		public void Write(string txt)
			=> process.StandardInput.Write(txt);

		/// <summary>
		/// Flushes and closes the standard input stream. After this call the child
		/// process sees EOF on stdin. Used by the sudo -S flow to send the password
		/// and then signal "no more input".
		/// </summary>
		public void FlushAndCloseInput()
		{
			if (process?.StartInfo?.RedirectStandardInput != true)
			{
				return;
			}

			try
			{
				if (process.HasExited)
				{
					return;
				}

				process.StandardInput.Flush();
				process.StandardInput.Close();
			}
			catch (IOException)
			{
			}
			catch (ObjectDisposedException)
			{
			}
			catch (InvalidOperationException)
			{
			}
		}

		public int ExitCode
			=> process.HasExited ? process.ExitCode : -1;

		public bool HasExited
			=> process?.HasExited ?? false;

		public void Kill()
			=> process?.Kill();

		public ShellProcessResult WaitForExit()
			// Existing synchronous callers need this bridge; async callers use WaitForExitAsync.
			=> WaitForExitAsync().GetAwaiter().GetResult();

		internal async Task<ShellProcessResult> WaitForExitAsync()
		{
			var exitCode = -1;

			try
			{
				await processExited.Task.ConfigureAwait(false);
			}
			catch (Exception ex)
			{
				Util.Exception(ex);
			}

			if (Options.RedirectOutput)
			{
				var drainCompleted = false;

				try
				{
					var drain = Task.WhenAll(outputReadCompleted.Task, errorReadCompleted.Task);
					drainCompleted = await Task.WhenAny(drain, Task.Delay(StreamDrainTimeout)).ConfigureAwait(false) == drain;
				}
				catch
				{
				}

				if (!drainCompleted)
				{
					try
					{
						process.CancelOutputRead();
					}
					catch
					{
					}

					try
					{
						process.CancelErrorRead();
					}
					catch
					{
					}
				}
			}

			try
			{
				exitCode = process.ExitCode;
			}
			catch (ObjectDisposedException)
			{
				exitCode = -1;
			}
			finally
			{
				try
				{
					process.Dispose();
				}
				catch
				{
				}
			}

			if (standardError?.Any(l => l?.Contains("error: more than one device/emulator") ?? false) ?? false)
				throw new Exception("More than one Device/Emulator detected, you must specify which Serial to target.");

			return new ShellProcessResult(standardOutput, standardError, exitCode);
		}

		public class ShellProcessResult
		{
			public readonly List<string> StandardOutput;
			public readonly List<string> StandardError;

			public string GetOutput()
				=> string.Join(Environment.NewLine, StandardOutput.Concat(StandardError));

			public readonly int ExitCode;

			public bool Success
				=> ExitCode == 0;

			internal ShellProcessResult(List<string> stdOut, List<string> stdErr, int exitCode)
			{
				StandardOutput = stdOut;
				StandardError = stdErr;
				ExitCode = exitCode;
			}
		}
	}
}
