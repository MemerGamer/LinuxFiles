// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Files.Platform.Abstractions.FileOperations;
using Files.Platform.Abstractions.Versions;
using Files.Platform.Posix.FileOperations;
using Files.Platform.Posix.Native;

namespace Files.Platform.Posix.Versions
{
	/// <summary>
	/// Finds versions in the snapshot folders that storage exposes as ordinary paths. Everything in a snapshot is untrusted: no symbolic link
	/// below a snapshot folder is followed, and nothing is ever written there.
	/// </summary>
	public sealed partial class PosixPreviousVersionsService : IPreviousVersionsService
	{
		private const int MaxSnapshots = 4096;
		private const int MaxVersions = 500;
		private const int MaxInfoBytes = 64 * 1024;
		private const string OpenCopiesDirectoryName = "previous-versions";
		private const string RestorePrefix = ".files-restore-";

		/// <summary>ZFS, snapper, NetApp, Synology and QNAP. Each entry is a path below the folder that the snapshots mirror.</summary>
		private static readonly string[] Containers = [".zfs/snapshot", ".snapshots", ".snapshot", "#snapshot", "@Recently-Snapshot"];

		private readonly IFileOperationsService _fileOperations;
		private readonly Func<string> _cacheDirectory;
		private readonly Func<string, bool> _isReadOnly;

		public PosixPreviousVersionsService(IFileOperationsService fileOperations, Func<string> cacheDirectory, Func<string, bool>? isReadOnly = null)
		{
			_fileOperations = fileOperations;
			_cacheDirectory = cacheDirectory;
			_isReadOnly = isReadOnly ?? PosixNative.IsOnReadOnlyFileSystem;
		}

		/// <inheritdoc/>
		public Task<IReadOnlyList<PreviousVersion>> FindAsync(string path, CancellationToken cancellationToken = default)
			=> Task.Run(() => Find(path, cancellationToken), cancellationToken);

		/// <inheritdoc/>
		public async Task<string> RestoreAsync(PreviousVersion version, VersionRestoreMode mode, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(version);
			EnsureStillThere(version);

			var directory = Path.GetDirectoryName(version.LivePath)
				?? throw new IOException("The item has no parent folder.");

			if (mode == VersionRestoreMode.KeepBoth)
			{
				if (!version.CanRestoreCopy)
					throw new IOException("This folder is the root of its storage and cannot be copied next to itself.");

				var name = FileNameGenerator.GenerateUniqueName(directory, RestoredName(version), version.IsDirectory);
				return await CopyAsync(version.Path, directory, name, cancellationToken).ConfigureAwait(false);
			}

			if (!version.CanReplace || version.IsDirectory)
				throw new IOException("Only files can be replaced.");

			EnsureReplaceable(version.LivePath);

			// Copy beside the live file first: the live file is only touched by the final rename, which is atomic
			var temporaryName = RestorePrefix + Guid.NewGuid().ToString("N");
			var temporary = Path.Combine(directory, temporaryName);
			var published = false;
			try
			{
				await CopyAsync(version.Path, directory, temporaryName, cancellationToken).ConfigureAwait(false);
				cancellationToken.ThrowIfCancellationRequested();
				EnsureReplaceable(version.LivePath);
				File.Move(temporary, version.LivePath, overwrite: true);
				published = true;
				return version.LivePath;
			}
			finally
			{
				if (!published)
					TryDeleteFile(temporary);
			}
		}

		/// <inheritdoc/>
		[UnsupportedOSPlatform("windows")]
		public async Task<string> GetPathForOpeningAsync(PreviousVersion version, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(version);
			EnsureStillThere(version);

			// A folder is only browsed; its files cannot be edited when the snapshot is read-only, as real snapshots are
			if (version.IsDirectory || _isReadOnly(version.Path))
				return version.Path;

			var root = Path.Combine(_cacheDirectory(), OpenCopiesDirectoryName);
			const UnixFileMode privateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
			Directory.CreateDirectory(root, privateMode);
			RemoveOldCopies(root);

			var directory = Path.Combine(root, Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(directory, privateMode);

			var copy = await CopyAsync(version.Path, directory, Path.GetFileName(version.LivePath), cancellationToken).ConfigureAwait(false);
			File.SetUnixFileMode(copy, UnixFileMode.UserRead);
			return copy;
		}

		private async Task<string> CopyAsync(string source, string destinationDirectory, string name, CancellationToken cancellationToken)
		{
			var results = await _fileOperations.CopyAsync(
				[source],
				destinationDirectory,
				new FileOperationOptions { DestinationName = _ => name },
				cancellationToken).ConfigureAwait(false);

			var result = results[0];
			cancellationToken.ThrowIfCancellationRequested();
			if (result.Status != FileOperationStatus.Succeeded)
				throw new IOException(result.ErrorMessage ?? "The version could not be copied.");

			return Path.Combine(destinationDirectory, name);
		}

		private static IReadOnlyList<PreviousVersion> Find(string path, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path))
				return [];

			try
			{
				path = FileSystemEntry.CanonicalizeEntry(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
			{
				return [];
			}

			if (IsInsideSnapshot(path) ||
				!PosixNative.TryStat(PosixNative.AtFdCwd, path, PosixNative.AtSymlinkNofollow, out var live) ||
				!(live.IsDirectory || live.IsRegularFile))
				return [];

			var level = live.IsDirectory ? path : Path.GetDirectoryName(path);
			if (level is null || !TryGetDevice(level, out var device))
				return [];

			// Snapshots cover one file system, so the search stops where the item's file system ends
			for (; level is not null && TryGetDevice(level, out var levelDevice) && levelDevice == device; level = Path.GetDirectoryName(level))
			{
				var relative = level == path ? string.Empty : Path.GetRelativePath(level, path);

				// The folder's own snapshots describe it only when it is the root of its file system
				if (relative.Length == 0 && Path.GetDirectoryName(level) is { } parent && TryGetDevice(parent, out var parentDevice) && parentDevice == device)
					continue;

				var found = new List<(PreviousVersion Version, PosixStat Stat)>();
				foreach (var container in Containers)
					CollectFromContainer(level, container, relative, path, live, found, cancellationToken);

				if (found.Count > 0)
					return Distinct(found, live);
			}

			return [];
		}

		private static IReadOnlyList<PreviousVersion> Distinct(List<(PreviousVersion Version, PosixStat Stat)> found, PosixStat live)
		{
			IEnumerable<(PreviousVersion Version, PosixStat Stat)> ordered = found
				.OrderByDescending(x => x.Version.SnapshotTimeUtc ?? DateTime.MinValue)
				.ThenByDescending(x => x.Version.SnapshotName, Comparer<string>.Create(CompareSnapshotNames));

			// Most snapshots hold an unchanged file: show each content once, and not the one the live file still has.
			// A folder's time says nothing about the files deeper down, so every snapshot of a folder is kept.
			if (!live.IsDirectory)
			{
				ordered = ordered
					.Where(x => x.Stat.Size != live.Size || x.Stat.ModifiedUtc != live.ModifiedUtc)
					.DistinctBy(x => (x.Stat.Size, x.Stat.ModifiedSeconds, x.Stat.ModifiedNanoseconds))
					.OrderByDescending(x => x.Stat.ModifiedUtc);
			}

			return ordered.Take(MaxVersions).Select(x => x.Version).ToList();
		}

		private static void CollectFromContainer(string level, string container, string relative, string livePath, PosixStat live,
			List<(PreviousVersion, PosixStat)> found, CancellationToken cancellationToken)
		{
			try
			{
				using var levelHandle = DirectoryHandle.OpenPath(level);
				using var containerHandle = levelHandle.OpenRelativePath(container);

				var names = containerHandle.ListNames();
				names.Sort((left, right) => CompareSnapshotNames(right, left));
				foreach (var name in names.Take(MaxSnapshots))
				{
					cancellationToken.ThrowIfCancellationRequested();
					CollectFromSnapshot(containerHandle, name, relative, livePath, live, found);
				}
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				// Most folders have no snapshots, and a snapshot folder may be closed to this user
			}
		}

		private static void CollectFromSnapshot(DirectoryHandle container, string name, string relative, string livePath, PosixStat live,
			List<(PreviousVersion, PosixStat)> found)
		{
			try
			{
				// Opened for reading: that is what makes ZFS mount the snapshot
				var snapshot = DirectoryHandle.OpenChild(container.Descriptor, name, Path.Combine(container.Path, name));
				DateTime? taken = null;
				try
				{
					// Snapper keeps the tree one level down, beside the description of the snapshot
					if (PosixNative.TryStat(snapshot.Descriptor, "info.xml", PosixNative.AtSymlinkNofollow, out var info) && info.IsRegularFile &&
						PosixNative.TryStat(snapshot.Descriptor, "snapshot", PosixNative.AtSymlinkNofollow, out var tree) && tree.IsDirectory)
					{
						taken = ReadSnapperDate(snapshot, info);
						var inner = DirectoryHandle.OpenChild(snapshot.Descriptor, "snapshot", Path.Combine(snapshot.Path, "snapshot"));
						snapshot.Dispose();
						snapshot = inner;
					}

					if (!TryStatBelow(snapshot, relative, out var stat) || stat.FileType != live.FileType)
						return;

					var isDirectory = stat.IsDirectory;
					found.Add((new PreviousVersion
					{
						Path = relative.Length == 0 ? snapshot.Path : Path.Combine(snapshot.Path, relative),
						LivePath = livePath,
						SnapshotRoot = snapshot.Path,
						SnapshotName = name,
						SnapshotTimeUtc = taken,
						ModifiedUtc = stat.ModifiedUtc,
						Size = isDirectory ? 0 : (long)Math.Min(stat.Size, long.MaxValue),
						IsDirectory = isDirectory,
						CanRestoreCopy = relative.Length > 0,
						CanReplace = !isDirectory,
					}, stat));
				}
				finally
				{
					snapshot.Dispose();
				}
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
			{
			}
		}

		private static bool TryStatBelow(DirectoryHandle snapshot, string relative, out PosixStat stat)
		{
			if (relative.Length == 0)
				return PosixNative.TryStat(snapshot.Descriptor, out stat);

			var parentPath = Path.GetDirectoryName(relative);
			using var parent = string.IsNullOrEmpty(parentPath) ? null : snapshot.OpenRelativePath(parentPath);
			return PosixNative.TryStat((parent ?? snapshot).Descriptor, Path.GetFileName(relative), PosixNative.AtSymlinkNofollow, out stat);
		}

		/// <summary>Checks again, without following links, that the version still is what the user picked.</summary>
		private static void EnsureStillThere(PreviousVersion version)
		{
			var relative = version.Path == version.SnapshotRoot ? string.Empty : Path.GetRelativePath(version.SnapshotRoot, version.Path);
			using var root = DirectoryHandle.OpenPath(version.SnapshotRoot);
			if (!TryStatBelow(root, relative, out var stat) || (version.IsDirectory ? !stat.IsDirectory : !stat.IsRegularFile))
				throw new FileNotFoundException("This version no longer exists.", version.Path);
		}

		private static void EnsureReplaceable(string livePath)
		{
			if (PosixNative.TryStat(PosixNative.AtFdCwd, livePath, PosixNative.AtSymlinkNofollow, out var current) && !current.IsRegularFile)
				throw new IOException("The item is no longer a regular file.");
		}

		private static bool TryGetDevice(string path, out ulong device)
		{
			var found = PosixNative.TryStat(PosixNative.AtFdCwd, path, 0, out var stat);
			device = found ? ((ulong)stat.DevMajor << 32) | stat.DevMinor : 0;
			return found;
		}

		private static bool IsInsideSnapshot(string path)
		{
			var names = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
			for (var i = 0; i < names.Length; i++)
			{
				if (names[i] is ".snapshots" or ".snapshot" or "#snapshot" or "@Recently-Snapshot" ||
					names[i] == ".zfs" && i + 1 < names.Length && names[i + 1] == "snapshot")
					return true;
			}

			return false;
		}

		private static int CompareSnapshotNames(string left, string right)
			=> ulong.TryParse(left, NumberStyles.None, CultureInfo.InvariantCulture, out var a) &&
				ulong.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out var b)
					? a.CompareTo(b)
					: string.CompareOrdinal(left, right);

		private static DateTime? ReadSnapperDate(DirectoryHandle snapshot, PosixStat info)
		{
			if (info.Size > MaxInfoBytes)
				return null;

			var descriptor = PosixNative.OpenAt(snapshot.Descriptor, "info.xml", PosixNative.NonBlockingFlags | PosixNative.ONofollow, out _);
			if (descriptor < 0)
				return null;

			using var stream = new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(descriptor, true), FileAccess.Read, 1, false);
			var buffer = new byte[MaxInfoBytes];
			var length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
			var match = SnapperDate().Match(Encoding.UTF8.GetString(buffer, 0, length));

			// Snapper writes UTC
			return match.Success && DateTime.TryParseExact(match.Groups[1].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
				DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date)
					? date
					: null;
		}

		[GeneratedRegex("<date>([^<]{1,32})</date>")]
		private static partial Regex SnapperDate();

		/// <summary>"report (2026-12-01 10-30).txt", shortened to fit in a file name.</summary>
		private static string RestoredName(PreviousVersion version)
		{
			var name = Path.GetFileName(version.LivePath);
			var dot = version.IsDirectory ? -1 : name.LastIndexOf('.');
			var stem = dot > 0 ? name[..dot] : name;
			var extension = dot > 0 ? name[dot..] : string.Empty;
			var stamp = (version.SnapshotTimeUtc ?? version.ModifiedUtc).ToLocalTime().ToString("yyyy-MM-dd HH-mm", CultureInfo.InvariantCulture);
			var suffix = $" ({stamp}){extension}";

			while (stem.Length > 1 && Encoding.UTF8.GetByteCount(stem + suffix) > FileNameGenerator.MaxNameBytes)
				stem = stem[..^(char.IsLowSurrogate(stem[^1]) ? 2 : 1)];

			return stem + suffix;
		}

		private static void RemoveOldCopies(string root)
		{
			try
			{
				var limit = DateTime.UtcNow.AddDays(-2);
				foreach (var directory in new DirectoryInfo(root).EnumerateDirectories())
				{
					if (directory.LinkTarget is null && directory.CreationTimeUtc < limit && directory.LastWriteTimeUtc < limit)
						directory.Delete(recursive: true);
				}
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
			}
		}

		private static void TryDeleteFile(string path)
		{
			try
			{
				File.Delete(path);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
			}
		}
	}
}
