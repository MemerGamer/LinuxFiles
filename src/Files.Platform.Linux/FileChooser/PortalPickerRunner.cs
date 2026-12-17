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

	/// <summary>Runs each request in its own child process (<c>files --file-chooser-picker</c>), so a crash can never hang the service.</summary>
	public sealed class ProcessPortalPickerRunner : IPortalPickerRunner
	{
		private static readonly TimeSpan KillWait = TimeSpan.FromSeconds(5);
		private const int MaxLineChars = 1024 * 1024;

		private readonly string fileName;
		private readonly IReadOnlyList<string> arguments;
		private readonly Func<PortalPickerSettingsSnapshot>? snapshotFactory;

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
			var path = Environment.ProcessPath ?? "files";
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
					var lines = ReadAnswerAsync(process.StandardOutput);
					await WriteRequestAsync(process, request).ConfigureAwait(false);

					var answer = await lines.ConfigureAwait(false);
					if (answer.TooLarge)
						TryKill(process);

					using var exitWait = new CancellationTokenSource(KillWait);
					try
					{
						// Output ends when the child exits; a child that closed its output but lingers is killed.
						await process.WaitForExitAsync(exitWait.Token).ConfigureAwait(false);
					}
					catch (OperationCanceledException) when (exitWait.IsCancellationRequested)
					{
						TryKill(process);
						await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
					}

					if (cancellationToken.IsCancellationRequested)
						return new PortalPickerOutcome(null, "The request was closed.");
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
			catch (IOException)
			{
				// The child exited early; its exit code and output decide the outcome.
			}
		}

		private readonly record struct Answer(PortalPickerReport? Report, int Count, bool TooLarge);

		private static async Task<Answer> ReadAnswerAsync(StreamReader output)
		{
			PortalPickerReport? report = null;
			var count = 0;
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
						return new Answer(report, count, true);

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
			catch (Exception ex) when (ex is IOException or ObjectDisposedException)
			{
			}

			return new Answer(report, count, false);

			void Accept(string text)
			{
				text = text.TrimEnd('\r');
				if (!text.StartsWith(PortalPickerProtocol.ResultPrefix, StringComparison.Ordinal))
					return;

				count++;
				report = count == 1 && PortalPickerProtocol.TryParseReportLine(text, out var parsed) ? parsed : null;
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
