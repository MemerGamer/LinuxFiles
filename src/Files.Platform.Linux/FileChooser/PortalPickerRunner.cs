// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Files.Platform.Linux.FileChooser
{
	/// <summary>How a picker run ended. <see cref="Report"/> is null when no valid answer came back; <see cref="Failure"/> says why.</summary>
	public sealed record PortalPickerOutcome(PortalPickerReport? Report, string? Failure);

	/// <summary>Shows the picker for one request and reports the answer.</summary>
	public interface IPortalPickerRunner
	{
		/// <summary>
		/// Runs the picker. Cancelling <paramref name="cancellationToken"/> ends the picker (and the process behind it) before the task completes.
		/// Never throws for failures of the picker itself.
		/// </summary>
		Task<PortalPickerOutcome> RunAsync(PortalChooserRequest request, CancellationToken cancellationToken);
	}

	/// <summary>Runs each request in its own child process (<c>creel --file-chooser-picker</c>), so a crash can never hang the service.</summary>
	public sealed class ProcessPortalPickerRunner : IPortalPickerRunner
	{
		/// <summary>How long a picker that closed its output may take to exit before it is ended.</summary>
		private static readonly TimeSpan KillWait = TimeSpan.FromSeconds(5);

		/// <summary>How long to wait for the rest of the output once the picker has exited (another process can still hold the pipe open).</summary>
		private static readonly TimeSpan DrainWait = TimeSpan.FromSeconds(2);

		private const int MaxLineChars = 1024 * 1024;

		private readonly string fileName;
		private readonly IReadOnlyList<string> arguments;
		private readonly Func<PortalPickerSettingsSnapshot>? snapshotFactory;

		/// <summary>
		/// Gets how long a picker may take to read its request and show its window. One that says nothing by then is ended, so the caller
		/// always gets a reply. Once the window is there, the user has all the time they need.
		/// </summary>
		public TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(90);

		/// <summary>
		/// Creates a runner for an explicit command (used by tests with a fake child). With <paramref name="snapshotFactory"/>, every
		/// picker runs on its own throwaway copy of the settings, which is deleted when the picker has ended.
		/// </summary>
		public ProcessPortalPickerRunner(string fileName, IReadOnlyList<string> arguments, Func<PortalPickerSettingsSnapshot>? snapshotFactory = null)
		{
			this.fileName = fileName;
			this.arguments = arguments;
			this.snapshotFactory = snapshotFactory;
		}

		/// <summary>Creates a runner that starts this application again in picker mode.</summary>
		public static ProcessPortalPickerRunner ForCurrentProcess()
		{
			var path = Environment.ProcessPath ?? "creel";
			var arguments = new List<string>();

			// "dotnet Files.dll" has to start the same way.
			if (string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.Ordinal) &&
				Environment.GetCommandLineArgs() is [{ Length: > 0 } entry, ..] && entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && File.Exists(entry))
				arguments.Add(entry);

			arguments.Add(PortalPickerProtocol.PickerSwitch);
			return new ProcessPortalPickerRunner(path, arguments, PortalPickerSettingsSnapshot.CreateForCurrentUser);
		}

		/// <inheritdoc/>
		public async Task<PortalPickerOutcome> RunAsync(PortalChooserRequest request, CancellationToken cancellationToken)
		{
			var startInfo = new ProcessStartInfo(fileName)
			{
				UseShellExecute = false,
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				// Logs of the child go to our own standard error (the journal).
				RedirectStandardError = false,
				StandardOutputEncoding = new UTF8Encoding(false),
				StandardInputEncoding = new UTF8Encoding(false),
				CreateNoWindow = true,
			};
			foreach (var argument in arguments)
				startInfo.ArgumentList.Add(argument);

			PortalPickerSettingsSnapshot? snapshot = null;
			Process? process = null;
			try
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (snapshotFactory is not null)
				{
					snapshot = snapshotFactory();
					startInfo.Environment[LinuxAppDataPaths.ConfigDirectoryVariable] = snapshot.Path;
				}

				process = Process.Start(startInfo);
				if (process is null)
					return new PortalPickerOutcome(null, "The picker process did not start.");
			}
			catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
			{
				snapshot?.Dispose();
				return new PortalPickerOutcome(null, "The picker process could not be started: " + ex.Message);
			}
			catch (OperationCanceledException)
			{
				snapshot?.Dispose();
				return new PortalPickerOutcome(null, "Cancelled before the picker started.");
			}

			using (snapshot)
			using (process)
			{
				using var killOnCancel = cancellationToken.Register(static state => TryKill((Process)state!), process);
				try
				{
					var reader = new AnswerReader();
					var reading = reader.ReadAsync(process.StandardOutput);
					var exited = process.WaitForExitAsync(CancellationToken.None);

					// Not awaited: a picker that never reads its input would block it. The start timeout covers that case.
					_ = Task.Run(() => WriteRequestAsync(process, request), CancellationToken.None);

					var startedInTime = await CompletesWithinAsync(Task.WhenAny(reader.Started, reading, exited), StartTimeout).ConfigureAwait(false);
					if (!startedInTime)
						TryKill(process);

					// The end of the output is not proof that the picker has exited, and its exit is not proof that the output has ended.
					await Task.WhenAny(reading, exited).ConfigureAwait(false);
					if (!exited.IsCompleted)
					{
						if (reader.GetAnswer().TooLarge || !await CompletesWithinAsync(exited, KillWait).ConfigureAwait(false))
							TryKill(process);
						await exited.ConfigureAwait(false);
					}

					await CompletesWithinAsync(reading, DrainWait).ConfigureAwait(false);
					var answer = reader.GetAnswer();

					if (cancellationToken.IsCancellationRequested)
						return new PortalPickerOutcome(null, "The request was closed.");
					if (!startedInTime)
						return new PortalPickerOutcome(null, "The picker did not show its window in time.");
					if (answer.TooLarge)
						return new PortalPickerOutcome(null, "The picker wrote too much output.");
					if (answer.Count > 1)
						return new PortalPickerOutcome(null, "The picker wrote more than one answer.");
					if (answer.Report is null)
						return new PortalPickerOutcome(null, answer.Count == 1 ? "The picker wrote an invalid answer." : $"The picker ended without an answer (exit code {process.ExitCode}).");

					return new PortalPickerOutcome(answer.Report, null);
				}
				catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
				{
					TryKill(process);
					return new PortalPickerOutcome(null, "The picker failed: " + ex.Message);
				}
			}
		}

		private static async Task WriteRequestAsync(Process process, PortalChooserRequest request)
		{
			try
			{
				await process.StandardInput.WriteAsync(PortalPickerProtocol.SerializeRequest(request)).ConfigureAwait(false);
				process.StandardInput.Close();
			}
			catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
			{
				// The child exited early or was ended; its exit code and output decide the outcome.
			}
		}

		private static async Task<bool> CompletesWithinAsync(Task task, TimeSpan limit)
		{
			using var timer = new CancellationTokenSource();
			var completed = await Task.WhenAny(task, Task.Delay(limit, timer.Token)).ConfigureAwait(false) == task;
			timer.Cancel();
			return completed;
		}

		private readonly record struct Answer(PortalPickerReport? Report, int Count, bool TooLarge);

		/// <summary>Reads the picker's output line by line. What was read so far can be taken at any time.</summary>
		private sealed class AnswerReader
		{
			private readonly Lock sync = new();
			private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
			private Answer answer;

			/// <summary>Completes when the picker says that its window is there, or answers.</summary>
			public Task Started => started.Task;

			public Answer GetAnswer()
			{
				lock (sync)
					return answer;
			}

			public async Task ReadAsync(StreamReader output)
			{
				var total = 0L;
				var line = new StringBuilder();
				var buffer = new char[4096];

				try
				{
					int read;
					while ((read = await output.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
					{
						total += read;
						if (total > PortalPickerProtocol.MaxMessageBytes)
						{
							lock (sync)
								answer = answer with { TooLarge = true };
							return;
						}

						for (var i = 0; i < read; i++)
						{
							if (buffer[i] != '\n')
							{
								if (line.Length < MaxLineChars)
									line.Append(buffer[i]);
								continue;
							}

							Accept(line.ToString());
							line.Clear();
						}
					}

					if (line.Length > 0)
						Accept(line.ToString());
				}
				catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
				{
				}
			}

			private void Accept(string text)
			{
				text = text.TrimEnd('\r');
				if (text == PortalPickerProtocol.ReadyLine)
				{
					started.TrySetResult();
					return;
				}

				if (!text.StartsWith(PortalPickerProtocol.ResultPrefix, StringComparison.Ordinal))
					return;

				lock (sync)
				{
					var report = answer.Count == 0 && PortalPickerProtocol.TryParseReportLine(text, out var parsed) ? parsed : null;
					answer = answer with { Report = report, Count = answer.Count + 1 };
				}

				started.TrySetResult();
			}
		}

		private static void TryKill(Process process)
		{
			try
			{
				if (!process.HasExited)
					process.Kill(entireProcessTree: true);
			}
			catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
			{
			}
		}
	}
}
