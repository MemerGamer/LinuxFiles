// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Posix.FileOperations;
using Files.Platform.Posix.Native;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

#pragma warning disable CA1416 // The assembly only runs on Linux and macOS; the Unix file mode APIs are fine.

namespace Files.Platform.Posix.AppData
{
	/// <summary>
	/// The result of <see cref="LegacyAppDataMigration.Migrate"/>.
	/// </summary>
	public enum LegacyAppDataMigrationResult
	{
		/// <summary>The folder was settled by an earlier start; nothing was read or written.</summary>
		AlreadySettled,

		/// <summary>There was no older folder.</summary>
		NothingToMigrate,

		/// <summary>The files of the older folder were copied.</summary>
		Migrated,

		/// <summary>The copy failed. The older folder stays in use for this run and the next start tries again.</summary>
		Failed,
	}

	/// <summary>
	/// Carries a data folder of the app over to the folder of its new name (LinuxFiles became Creel). Older folders are only read and stay
	/// behind as a backup.
	/// </summary>
	/// <remarks>
	/// The copy is built in a staging folder next to the target and renamed into place, so the target appears complete or not at all.
	/// When the target already exists, files it already has are kept and only missing ones are added. A marker file, written last, settles the
	/// target. Until then <see cref="Resolve"/> keeps the app on the older folder, so an interrupted or failed copy never leaves it with defaults.
	/// </remarks>
	public static class LegacyAppDataMigration
	{
		/// <summary>The file that marks a folder as settled.</summary>
		public const string MarkerFileName = ".creel-migrated";

		private const string StagingPrefix = ".creel-migrating-";
		private const string LockFileName = ".creel-migrating.lock";
		private const int MaxDepth = 32;
		private const int LinuxWouldBlock = 11;
		private const int DarwinWouldBlock = 35;
		private const UnixFileMode PrivateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
		private static readonly TimeSpan DefaultLockTimeout = TimeSpan.FromSeconds(10);

		/// <summary>
		/// Returns the folder to use: <paramref name="target"/> when it is settled or there is no older folder, otherwise the first existing one of
		/// <paramref name="legacyDirectories"/>.
		/// </summary>
		public static string Resolve(string target, params ReadOnlySpan<string> legacyDirectories)
		{
			if (IsSettled(target))
				return target;

			foreach (var legacy in legacyDirectories)
			{
				if (Directory.Exists(legacy))
					return legacy;
			}

			return target;
		}

		/// <summary>
		/// Copies the content of the existing <paramref name="legacyDirectories"/> to <paramref name="target"/>. When a file exists in more than one of
		/// them, the first one wins. Safe to call on every start, from several processes at once, and after an interrupted run. Never throws for I/O errors.
		/// </summary>
		public static LegacyAppDataMigrationResult Migrate(string target, params string[] legacyDirectories)
			=> Migrate(target, legacyDirectories, DefaultLockTimeout, null);

		/// <param name="beforeStep">Called with the destination of every copied or moved file (a test seam for interruptions).</param>
		internal static LegacyAppDataMigrationResult Migrate(string target, IReadOnlyList<string> legacyDirectories, TimeSpan lockTimeout, Action<string>? beforeStep)
		{
			if (IsSettled(target))
				return LegacyAppDataMigrationResult.AlreadySettled;

			string? staging = null;
			try
			{
				var parent = Path.GetDirectoryName(target)!;
				Directory.CreateDirectory(parent);

				using var migrationLock = AcquireLock(Path.Combine(parent, LockFileName), lockTimeout);
				if (IsSettled(target))
					return LegacyAppDataMigrationResult.AlreadySettled;

				RemoveStaleStaging(parent);

				var sources = legacyDirectories.Where(Directory.Exists).ToArray();
				staging = Path.Combine(parent, StagingPrefix + Guid.NewGuid().ToString("N"));
				Directory.CreateDirectory(staging, PrivateMode);
				foreach (var source in sources)
					CopyDirectory(FileSystemEntry.Canonicalize(source), staging, 0, beforeStep);

				WriteMarker(staging, sources);
				Publish(staging, target, beforeStep);
				staging = null;
				return sources.Length == 0 ? LegacyAppDataMigrationResult.NothingToMigrate : LegacyAppDataMigrationResult.Migrated;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
			{
				Console.Error.WriteLine($"[Files] The data of the earlier version could not be copied to '{target}'; trying again at the next start: {ex.Message}");
				return LegacyAppDataMigrationResult.Failed;
			}
			finally
			{
				if (staging is not null)
					TryDelete(staging);
			}
		}

		private static bool IsSettled(string target) => File.Exists(Path.Combine(target, MarkerFileName));

		// FileShare.None takes an flock, so a second process waits here and then finds the folder settled.
		private static FileStream AcquireLock(string path, TimeSpan timeout)
		{
			var deadline = DateTime.UtcNow + timeout;
			while (true)
			{
				try
				{
					return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
				}
				catch (IOException ex) when (ex.HResult is LinuxWouldBlock or DarwinWouldBlock && DateTime.UtcNow < deadline)
				{
					Thread.Sleep(50);
				}
			}
		}

		private static void RemoveStaleStaging(string parent)
		{
			foreach (var directory in Directory.EnumerateDirectories(parent, StagingPrefix + "*"))
				TryDelete(directory);
		}

		// "source" is free of symbolic links: a relative link counts from the real folder it is in, not from the path that led there.
		private static void CopyDirectory(string source, string destination, int depth, Action<string>? beforeStep, string? root = null)
		{
			root ??= source;
			if (depth > MaxDepth)
				throw new IOException($"'{source}' is nested too deeply.");

			foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
			{
				var path = Path.Combine(destination, entry.Name);
				if (IsDisposable(entry.Name))
					continue;

				// The content of a linked file is copied, so the new folder does not depend on the old one. A linked folder stays a link.
				if (entry is DirectoryInfo { LinkTarget: null })
				{
					if (File.Exists(path))
						continue;

					Directory.CreateDirectory(path, File.GetUnixFileMode(entry.FullName) | PrivateMode);
					CopyDirectory(entry.FullName, path, depth + 1, beforeStep, root);
				}
				else if (Path.Exists(path) || new FileInfo(path).LinkTarget is not null)
				{
					continue;
				}
				else if (entry.LinkTarget is { } link && !IsRegularFile(entry.FullName))
				{
					// A link inside the old folder points to the copy, so nothing is written to the backup and the backup can be deleted.
					var linked = FileSystemEntry.Canonicalize(Path.GetFullPath(link, source));
					File.CreateSymbolicLink(path, FileSystemEntry.IsSameOrInside(linked, root) ? Path.GetRelativePath(source, linked) : linked);
				}
				else if (IsRegularFile(entry.FullName))
				{
					beforeStep?.Invoke(path);
					CopyFile(entry.FullName, path);
				}
			}
		}

		private static void CopyFile(string source, string destination)
		{
			var options = new FileStreamOptions
			{
				Mode = FileMode.CreateNew,
				Access = FileAccess.Write,
				Share = FileShare.None,
				UnixCreateMode = (File.GetUnixFileMode(source) & (UnixFileMode)0x1FF) | UnixFileMode.UserRead | UnixFileMode.UserWrite,
			};

			using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
			using (var output = new FileStream(destination, options))
			{
				input.CopyTo(output);
				// The older folder is not read again after this, so the copy must survive a power cut.
				output.Flush(flushToDisk: true);
			}

			File.SetLastWriteTimeUtc(destination, File.GetLastWriteTimeUtc(source));
		}

		private static void WriteMarker(string directory, IReadOnlyList<string> sources)
		{
			using var stream = new FileStream(Path.Combine(directory, MarkerFileName), FileMode.CreateNew, FileAccess.Write);
			using var writer = new StreamWriter(stream);
			writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Creel uses this folder since {DateTime.UtcNow:yyyy-MM-dd}. Do not delete this file."));
			foreach (var source in sources)
				writer.WriteLine($"Copied from {source}, which is kept as a backup.");
			writer.Flush();
			stream.Flush(flushToDisk: true);
		}

		private static void Publish(string staging, string target, Action<string>? beforeStep)
		{
			if (!Path.Exists(target))
			{
				beforeStep?.Invoke(target);
				Directory.Move(staging, target);
				return;
			}

			if (!Directory.Exists(target))
				throw new IOException($"'{target}' is not a folder.");

			MergeInto(staging, target, isRoot: true, beforeStep);
			File.Move(Path.Combine(staging, MarkerFileName), Path.Combine(target, MarkerFileName), overwrite: true);
			TryDelete(staging);
		}

		private static void MergeInto(string source, string destination, bool isRoot, Action<string>? beforeStep)
		{
			foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
			{
				if (isRoot && entry.Name == MarkerFileName)
					continue;

				var path = Path.Combine(destination, entry.Name);
				var isFolder = entry is DirectoryInfo { LinkTarget: null };
				if (isFolder && Directory.Exists(path))
				{
					MergeInto(entry.FullName, path, isRoot: false, beforeStep);
				}
				else if (!Path.Exists(path) && new FileInfo(path).LinkTarget is null)
				{
					beforeStep?.Invoke(path);
					if (isFolder)
						Directory.Move(entry.FullName, path);
					else
						File.Move(entry.FullName, path, overwrite: false);
				}
			}
		}

		// Logs stay with the backup; lock files only mean something to the process that made them.
		private static bool IsDisposable(string name)
			=> name.EndsWith(".log", StringComparison.Ordinal) || name.EndsWith(".lock", StringComparison.Ordinal) || name == MarkerFileName;

		// File.Exists follows links but is also true for sockets and pipes, which would block or fail when opened.
		private static bool IsRegularFile(string path)
			=> PosixNative.TryStat(PosixNative.AtFdCwd, path, 0, out var stat) && stat.IsRegularFile;

		private static void TryDelete(string directory)
		{
			try
			{
				Directory.Delete(directory, recursive: true);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
			}
		}
	}
}
