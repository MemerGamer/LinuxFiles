// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Abstractions.Metadata;
using Files.Platform.Linux.Thumbnails;
using Files.Platform.Posix.Launching;
using Files.Platform.Posix.Metadata;
using Files.Platform.Posix.Previews;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Files.Platform.Linux.Metadata
{
	/// <summary>
	/// Runs a read-only probe binary and returns its bounded stdout, or <see langword="null"/> on failure.
	/// </summary>
	public interface IMediaProbeRunner
	{
		Task<string?> RunAsync(string fileName, IReadOnlyList<string> arguments, int maxOutputBytes, CancellationToken cancellationToken);
	}

	/// <summary>
	/// Executes probe commands via <see cref="TracedProcess"/> with no shell, bounded output, and cancellation cleanup.
	/// </summary>
	public sealed class MediaProbeProcessRunner : IMediaProbeRunner
	{
		public async Task<string?> RunAsync(string fileName, IReadOnlyList<string> arguments, int maxOutputBytes, CancellationToken cancellationToken)
		{
			var info = new ProcessStartInfo(fileName)
			{
				UseShellExecute = false,
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				CreateNoWindow = true,
			};
			foreach (var arg in arguments)
				info.ArgumentList.Add(arg);

			Process? process;
			try
			{
				process = TracedProcess.Start(info);
			}
			catch (System.ComponentModel.Win32Exception)
			{
				return null;
			}

			if (process is null)
				return null;

			using (process)
			{
				try
				{
					process.StandardInput.Close();
				}
				catch (IOException)
				{
				}

				var stderrTask = ReadStreamAsync(process.StandardError, null, maxOutputBytes, cancellationToken);
				var stdoutSb = new StringBuilder();
				var stdoutTask = ReadStreamAsync(process.StandardOutput, stdoutSb, maxOutputBytes, cancellationToken);

				try
				{
					await Task.WhenAll(process.WaitForExitAsync(cancellationToken), stdoutTask, stderrTask).ConfigureAwait(false);
					return process.ExitCode == 0 ? stdoutSb.ToString() : null;
				}
				catch (OperationCanceledException)
				{
					try { process.Kill(true); } catch (InvalidOperationException) { }
					throw;
				}
			}
		}

		private static async Task ReadStreamAsync(StreamReader reader, StringBuilder? target, int maxOutputChars, CancellationToken cancellationToken)
		{
			var buffer = new char[1024];
			while (true)
			{
				var read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
				if (read == 0)
					break;

				if (target is not null && target.Length < maxOutputChars)
					target.Append(buffer, 0, Math.Min(read, maxOutputChars - target.Length));
			}
		}
	}

	/// <summary>
	/// Options for <see cref="LinuxMediaMetadataService"/>.
	/// </summary>
	public sealed class LinuxMediaMetadataOptions : MediaMetadataOptions
	{
		/// <summary>Gets or sets whether audio/video probing runs inside a bubblewrap sandbox when <c>bwrap</c> is available.</summary>
		public bool SandboxProbes { get; set; } = BubblewrapSandbox.IsAvailable();

		/// <summary>Gets or sets a function reporting whether <c>bwrap</c> is available. Exists as a test seam.</summary>
		public Func<bool> IsSandboxAvailable { get; set; } = BubblewrapSandbox.IsAvailable;

		/// <summary>Gets or sets whether <c>ffprobe</c> may run unsandboxed when <c>bwrap</c> is unavailable.</summary>
		public bool AllowUnsandboxedProbes { get; set; }

		/// <summary>Gets or sets the maximum stdout bytes accepted from <c>ffprobe</c>.</summary>
		public int MaxProbeOutputBytes { get; set; } = 32 * 1024;
	}

	/// <summary>
	/// Linux <see cref="IMediaMetadataService"/>: SkiaSharp header reads for images, and sandboxed <c>ffprobe</c> for audio/video.
	/// </summary>
	public sealed class LinuxMediaMetadataService : PosixMediaMetadataService
	{
		private readonly LinuxMediaMetadataOptions linuxOptions;
		private readonly IExecutableLocator locator;
		private readonly IMediaProbeRunner runner;

		public LinuxMediaMetadataService()
			: this(new LinuxMediaMetadataOptions(), new PathExecutableLocator(), new MediaProbeProcessRunner())
		{
		}

		public LinuxMediaMetadataService(LinuxMediaMetadataOptions options, IExecutableLocator locator, IMediaProbeRunner runner)
			: base(options)
		{
			linuxOptions = options;
			this.locator = locator ?? throw new ArgumentNullException(nameof(locator));
			this.runner = runner ?? throw new ArgumentNullException(nameof(runner));
		}

		/// <inheritdoc/>
		protected override bool CanProbeAudioVideo => true;

		/// <inheritdoc/>
		protected override async Task<MediaMetadata?> ProbeAudioVideoAsync(string fullPath, CancellationToken cancellationToken)
		{
			var ffprobe = locator.Locate("ffprobe");
			if (string.IsNullOrEmpty(ffprobe))
				return null;

			// Pin and verify the target is a regular file (never a FIFO or device node) before spawning ffprobe.
			try
			{
				using var pinned = PreviewFile.OpenRead(fullPath, cancellationToken);
				if (pinned.Length <= 0)
					return null;
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				return null;
			}

			IReadOnlyList<string> args =
			[
				"-v", "error",
				"-protocol_whitelist", "file",
				"-probesize", "1000000",
				"-analyzeduration", "1000000",
				"-show_entries", "format=duration:stream=codec_type,width,height,duration:stream_disposition=attached_pic",
				"-of", "default=noprint_wrappers=0",
				"-i", "file:" + fullPath,
			];

			var program = ffprobe;
			if (linuxOptions.SandboxProbes && linuxOptions.IsSandboxAvailable())
				(program, args) = BubblewrapSandbox.WrapReadOnly(program, args, fullPath);
			else if (!linuxOptions.AllowUnsandboxedProbes)
				return null;

			var output = await runner.RunAsync(program, args, linuxOptions.MaxProbeOutputBytes, cancellationToken).ConfigureAwait(false);
			return string.IsNullOrWhiteSpace(output) ? null : ParseFfprobeOutput(output);
		}

		/// <summary>
		/// Parses key=value sections emitted by <c>ffprobe -of default=noprint_wrappers=0</c>.
		/// </summary>
		internal static MediaMetadata? ParseFfprobeOutput(string output)
		{
			int? videoWidth = null;
			int? videoHeight = null;
			TimeSpan? formatDuration = null;
			TimeSpan? streamDuration = null;

			var section = Section.None;
			string? codecType = null;
			int width = 0;
			int height = 0;
			bool attachedPic = false;
			TimeSpan? currentStreamDuration = null;

			foreach (var rawLine in output.Split('\n'))
			{
				var line = rawLine.Trim();
				if (line.Length == 0)
					continue;

				switch (line)
				{
					case "[STREAM]":
						section = Section.Stream;
						codecType = null;
						width = 0;
						height = 0;
						attachedPic = false;
						currentStreamDuration = null;
						continue;
					case "[/STREAM]":
						if (section == Section.Stream)
						{
							if (string.Equals(codecType, "video", StringComparison.OrdinalIgnoreCase) &&
								!attachedPic &&
								width > 0 && height > 0 &&
								videoWidth is null)
							{
								videoWidth = width;
								videoHeight = height;
							}

							if (currentStreamDuration is { } d && (streamDuration is null || d > streamDuration))
								streamDuration = d;
						}
						section = Section.None;
						continue;
					case "[FORMAT]":
						section = Section.Format;
						continue;
					case "[/FORMAT]":
						section = Section.None;
						continue;
				}

				var eq = line.IndexOf('=');
				if (eq <= 0)
					continue;

				var key = line[..eq].Trim();
				var value = line[(eq + 1)..].Trim();

				if (section == Section.Stream)
				{
					switch (key)
					{
						case "codec_type":
							codecType = value;
							break;
						case "width":
							int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out width);
							break;
						case "height":
							int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out height);
							break;
						case "DISPOSITION:attached_pic":
							attachedPic = value == "1";
							break;
						case "duration":
							currentStreamDuration = ParseDuration(value);
							break;
					}
				}
				else if (section == Section.Format && key == "duration")
				{
					formatDuration ??= ParseDuration(value);
				}
			}

			var duration = formatDuration ?? streamDuration;
			return videoWidth is not null || duration is not null
				? new MediaMetadata(videoWidth, videoHeight, duration)
				: null;
		}

		private static TimeSpan? ParseDuration(string value)
		{
			if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
				return null;

			if (!double.IsFinite(seconds) || seconds <= 0 || seconds >= TimeSpan.MaxValue.TotalSeconds - 1)
				return null;

			return TimeSpan.FromSeconds(seconds);
		}

		private enum Section
		{
			None,
			Stream,
			Format,
		}
	}
}
