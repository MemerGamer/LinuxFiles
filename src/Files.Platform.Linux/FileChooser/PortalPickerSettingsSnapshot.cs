// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;

#pragma warning disable CA1416 // This assembly only runs on Linux; the Unix file mode APIs are fine.

namespace Files.Platform.Linux.FileChooser
{
	/// <summary>
	/// A throwaway copy of the app's settings directory for one picker process. The picker reads the user's theme, layout and
	/// sidebar settings from it, and everything the picker writes (window size, layout changes, session tabs) goes to the copy,
	/// which is deleted when the picker ends. The user's own settings are never opened for writing.
	/// </summary>
	public sealed class PortalPickerSettingsSnapshot : IDisposable
	{
		private const long MaxBytes = 64L * 1024 * 1024;
		private const int MaxDepth = 4;
		private const int MaxFiles = 2000;
		private const string DirectoryPrefix = "linuxfiles-picker-";

		private PortalPickerSettingsSnapshot(string path)
		{
			Path = path;
		}

		/// <summary>Gets the directory to hand to the picker as <see cref="LinuxAppDataPaths.ConfigDirectoryVariable"/>.</summary>
		public string Path { get; }

		/// <summary>
		/// Copies <paramref name="sourceConfigDirectory"/> (symbolic links, special files and anything beyond the size limits are skipped)
		/// into a new private directory below <paramref name="temporaryParent"/>.
		/// </summary>
		public static PortalPickerSettingsSnapshot Create(string sourceConfigDirectory, string temporaryParent)
		{
			var path = System.IO.Path.Combine(temporaryParent, DirectoryPrefix + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

			var snapshot = new PortalPickerSettingsSnapshot(path);
			try
			{
				var budget = new Budget();
				if (Directory.Exists(sourceConfigDirectory))
					CopyDirectory(sourceConfigDirectory, path, 0, budget);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				// A partial copy still lets the picker start with defaults for what is missing.
			}

			return snapshot;
		}

		/// <summary>Creates a snapshot of the current user's settings in the runtime directory (or the temporary directory).</summary>
		public static PortalPickerSettingsSnapshot CreateForCurrentUser()
		{
			var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
			var parent = !string.IsNullOrEmpty(runtime) && System.IO.Path.IsPathRooted(runtime) && Directory.Exists(runtime)
				? runtime
				: System.IO.Path.GetTempPath();
			return Create(new LinuxAppDataPaths().ConfigDirectory, parent);
		}

		/// <summary>Deletes snapshots that a killed service left behind (older than <paramref name="age"/>).</summary>
		public static void DeleteStale(string temporaryParent, TimeSpan age)
		{
			try
			{
				foreach (var directory in Directory.EnumerateDirectories(temporaryParent, DirectoryPrefix + "*"))
				{
					var info = new DirectoryInfo(directory);
					if (info.LinkTarget is null && DateTime.UtcNow - info.CreationTimeUtc > age)
						TryDelete(directory);
				}
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
			}
		}

		/// <inheritdoc/>
		public void Dispose() => TryDelete(Path);

		private static void TryDelete(string path)
		{
			try
			{
				Directory.Delete(path, recursive: true);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
			}
		}

		private sealed class Budget
		{
			public long Bytes;
			public int Files;
		}

		private static void CopyDirectory(string source, string target, int depth, Budget budget)
		{
			if (depth > MaxDepth)
				return;

			foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
			{
				if (entry.LinkTarget is not null)
					continue;

				var destination = System.IO.Path.Combine(target, entry.Name);
				if (entry is DirectoryInfo directory)
				{
					Directory.CreateDirectory(destination, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
					CopyDirectory(directory.FullName, destination, depth + 1, budget);
				}
				else if (entry is FileInfo file)
				{
					if (++budget.Files > MaxFiles || (budget.Bytes += file.Length) > MaxBytes)
						return;

					// A file that vanishes or cannot be read is left out.
					try
					{
						file.CopyTo(destination);
						File.SetUnixFileMode(destination, UnixFileMode.UserRead | UnixFileMode.UserWrite);
					}
					catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
					{
					}
				}
			}
		}
	}
}
