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
		// Looking into a snapshot mounts it on ZFS, so the search is bounded; newest names come first
		private const int MaxSnapshots = 1024;
		private const int MaxVersions = 500;
		private const int MaxInfoBytes = 64 * 1024;
		private const string OpenCopiesDirectoryName = "previous-versions";
		private const string RestorePrefix = ".files-restore-";
		private const uint OwnerRead = 0x100;
		private const uint OwnerWrite = 0x80;
		private const uint OwnerBits = 0x1C0;
		private const uint GroupBits = 0x38;

		/// <summary>ZFS, snapper, NetApp, Synology and QNAP. Each entry is a path below the folder that the snapshots mirror.</summary>
		private static readonly string[] Containers = [".zfs/snapshot", ".snapshots", ".snapshot", "#snapshot", "@Recently-Snapshot"];

		/// <summary>Containers whose server keeps them read-only, whatever a network client reports.</summary>
		private static readonly string[] ServerReadOnlyContainers = [".zfs/snapshot", ".snapshot", "#snapshot", "@Recently-Snapshot"];

		private readonly PosixFileOperationsService _fileOperations;
		private readonly Func<string> _cacheDirectory;
		private readonly Func<string, bool> _isReadOnly;
		private readonly Func<string, bool> _isNetworkPath;

		public PosixPreviousVersionsService(PosixFileOperationsService fileOperations, Func<string> cacheDirectory,
			Func<string, bool>? isReadOnly = null, Func<string, bool>? isNetworkPath = null)
		{
			_fileOperations = fileOperations;
			_cacheDirectory = cacheDirectory;
			_isReadOnly = isReadOnly ?? PosixNative.IsOnReadOnlyFileSystem;
			_isNetworkPath = isNetworkPath ?? IsNetworkPath;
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
			// The live path was resolved when the version was found: a link that has appeared in it since is refused, not followed
			using var destinationParent = DirectoryHandle.OpenPath(directory);
			var liveName = Path.GetFileName(version.LivePath);

			if (mode == VersionRestoreMode.KeepBoth && !version.CanRestoreCopy)
				throw new IOException("This folder is the root of its storage and cannot be copied next to itself.");

			if (mode == VersionRestoreMode.Replace)
			{
				if (!version.CanReplace || version.IsDirectory)
					throw new IOException("Only files can be replaced.");
				EnsureReplaceable(destinationParent, liveName);
			}

			// Copy beside the live item first, then give it its access rules and its name: nothing half done is ever visible
			var temporaryName = RestorePrefix + Guid.NewGuid().ToString("N");
			var temporary = Path.Combine(directory, temporaryName);
			var published = false;
			try
			{
				await CopyOutAsync(version, temporary, destinationParent, cancellationToken).ConfigureAwait(false);
				cancellationToken.ThrowIfCancellationRequested();

				if (mode == VersionRestoreMode.KeepBoth)
				{
					// The copy is never open to more people than the item is now
					if (PosixNative.TryStat(destinationParent.Descriptor, liveName, PosixNative.AtSymlinkNofollow, out var live) && !live.IsSymbolicLink)
						CopyAccess(destinationParent, liveName, temporaryName, copyMode => copyMode & (live.Mode | OwnerBits), temporary);

					var name = FileNameGenerator.GenerateUniqueName(directory, RestoredName(version), version.IsDirectory);
					var restored = Path.Combine(directory, name);
					PosixNative.RenameAt(destinationParent.Descriptor, temporaryName, destinationParent.Descriptor, name, false, restored);
					published = true;
					return restored;
				}

				// Only the content goes back: who may reach the file stays as it is today
				if (EnsureReplaceable(destinationParent, liveName) is { } current)
					CopyAccess(destinationParent, liveName, temporaryName, _ => current.Mode, version.LivePath);

				PosixNative.RenameAt(destinationParent.Descriptor, temporaryName, destinationParent.Descriptor, liveName, true, version.LivePath);
				published = true;
				return version.LivePath;
			}
			finally
			{
				if (!published)
					TryDelete(destinationParent, temporaryName);
			}
		}

		/// <inheritdoc/>
		[UnsupportedOSPlatform("windows")]
		public async Task<string> GetPathForOpeningAsync(PreviousVersion version, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(version);
			EnsureStillThere(version);

			if (version.IsDirectory)
			{
				return version.CanOpen
					? version.Path
					: throw new IOException("This snapshot folder can be written to, so it is not opened.");
			}

			if (_isReadOnly(version.Path))
				return version.Path;

			var root = Path.Combine(_cacheDirectory(), OpenCopiesDirectoryName);
			const UnixFileMode privateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
			Directory.CreateDirectory(root, privateMode);
			RemoveOldCopies(root);

			var directory = Path.Combine(root, Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(directory, privateMode);

			var name = Path.GetFileName(version.LivePath);
			var copy = Path.Combine(directory, name);
			using var destinationParent = DirectoryHandle.OpenPath(FileSystemEntry.Canonicalize(directory));
			await CopyOutAsync(version, copy, destinationParent, cancellationToken).ConfigureAwait(false);
			SetMode(destinationParent, name, _ => OwnerRead, copy);
			return copy;
		}

		/// <summary>
		/// Copies out of the snapshot through folder handles opened without following links, so nothing swapped in after the check can
		/// redirect the copy. Never replaces an existing entry, and folders appear only when complete.
		/// </summary>
		private async Task CopyOutAsync(PreviousVersion version, string destination, DirectoryHandle destinationParent, CancellationToken cancellationToken)
		{
			using var root = DirectoryHandle.OpenPath(version.SnapshotRoot);
			using var sourceParent = root.OpenRelativePath(Path.GetDirectoryName(Path.GetRelativePath(version.SnapshotRoot, version.Path)) ?? string.Empty);
			await _fileOperations.CopyRestoreEntryAsync(version.Path, destination, sourceParent, destinationParent, cancellationToken).ConfigureAwait(false);

			var name = Path.GetFileName(destination);
			var copied = PosixNative.StatAt(destinationParent.Descriptor, name, destination);
			if (version.IsDirectory ? !copied.IsDirectory : !copied.IsRegularFile)
			{
				TryDelete(destinationParent, name);
				throw new IOException("The version changed while it was being copied.");
			}
		}

		private static void SetMode(DirectoryHandle parent, string name, Func<PosixStat, uint> mode, string displayPath)
		{
			var descriptor = OpenNoFollow(parent, name, displayPath);
			try
			{
				if (!PosixNative.TryStat(descriptor, out var stat) || !(stat.IsRegularFile || stat.IsDirectory))
					throw new IOException("The copy is not a file or folder.");

				PosixNative.SetMetadata(descriptor, stat with { Mode = stat.Mode & ~0xFFFu | mode(stat) & 0xFFF }, displayPath);
			}
			finally
			{
				PosixNative.Close(descriptor);
			}
		}

		/// <summary>Gives the copy the live item's group and access list, and the permissions <paramref name="mode"/> derives from the copy's.</summary>
		private static void CopyAccess(DirectoryHandle parent, string liveName, string temporaryName, Func<uint, uint> mode, string displayPath)
		{
			var live = OpenNoFollow(parent, liveName, displayPath);
			try
			{
				var temporary = OpenNoFollow(parent, temporaryName, displayPath);
				try
				{
					if (!PosixNative.TryStat(temporary, out var copy))
						throw new IOException("The copy cannot be inspected.");

					// Writable while the attributes are set, and closed to everyone else until they are
					PosixNative.SetMetadata(temporary, copy with { Mode = copy.IsDirectory ? OwnerBits : OwnerRead | OwnerWrite }, displayPath);
					var complete = PosixNative.TryCopyAccess(live, temporary);
					var wanted = mode(copy.Mode) & 0xFFF;
					PosixNative.SetMetadata(temporary, copy with { Mode = complete ? wanted : wanted & ~GroupBits }, displayPath);
				}
				finally
				{
					PosixNative.Close(temporary);
				}
			}
			finally
			{
				PosixNative.Close(live);
			}
		}

		private static int OpenNoFollow(DirectoryHandle parent, string name, string displayPath)
		{
			var descriptor = PosixNative.OpenAt(parent.Descriptor, name, PosixNative.NonBlockingFlags | PosixNative.ONofollow, out var errno);
			return descriptor < 0 ? throw PosixNative.CreateException(errno, displayPath) : descriptor;
		}

		private IReadOnlyList<PreviousVersion> Find(string path, CancellationToken cancellationToken)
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

		private void CollectFromContainer(string level, string container, string relative, string livePath, PosixStat live,
			List<(PreviousVersion, PosixStat)> found, CancellationToken cancellationToken)
		{
			try
			{
				using var levelHandle = DirectoryHandle.OpenPath(level);
				using var containerHandle = levelHandle.OpenRelativePath(container);

				// Someone else must not be able to offer their own files as versions by creating a folder with the right name
				if (!PosixNative.TryStat(levelHandle.Descriptor, out var levelStat) || !PosixNative.TryStat(containerHandle.Descriptor, out var containerStat) ||
					!(containerStat.OwnerUserId == 0 || containerStat.OwnerUserId == levelStat.OwnerUserId || containerStat.OwnerUserId == PosixNative.EffectiveUserId()))
					return;

				var names = containerHandle.ListNames();
				names.Sort((left, right) => CompareSnapshotNames(right, left));
				foreach (var name in names.Take(MaxSnapshots))
				{
					cancellationToken.ThrowIfCancellationRequested();
					CollectFromSnapshot(container, containerHandle, name, relative, livePath, live, found);
				}
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				// Most folders have no snapshots, and a snapshot folder may be closed to this user
			}
		}

		private void CollectFromSnapshot(string kind, DirectoryHandle container, string name, string relative, string livePath, PosixStat live,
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
					var path = relative.Length == 0 ? snapshot.Path : Path.Combine(snapshot.Path, relative);
					found.Add((new PreviousVersion
					{
						Path = path,
						// Browsing a folder allows changing it, so only one that cannot be written to is opened
						CanOpen = !isDirectory || _isReadOnly(path) || ServerReadOnlyContainers.Contains(kind) && _isNetworkPath(path),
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

		/// <summary>Returns the live file, or nothing when it is gone; anything else in its place must not be replaced.</summary>
		private static PosixStat? EnsureReplaceable(DirectoryHandle parent, string name)
		{
			if (!PosixNative.TryStat(parent.Descriptor, name, PosixNative.AtSymlinkNofollow, out var current))
				return null;

			return current.IsRegularFile ? current : throw new IOException("The item is no longer a regular file.");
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

		/// <summary>Numbers (snapper) by value and before other names, the rest (dates, mostly) by character.</summary>
		private static int CompareSnapshotNames(string left, string right)
		{
			var isLeftNumber = ulong.TryParse(left, NumberStyles.None, CultureInfo.InvariantCulture, out var a);
			var isRightNumber = ulong.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out var b);
			if (isLeftNumber && isRightNumber && a != b)
				return a.CompareTo(b);

			return isLeftNumber != isRightNumber ? (isLeftNumber ? -1 : 1) : string.CompareOrdinal(left, right);
		}

		private static bool IsNetworkPath(string path)
		{
			// Shares mounted through gvfs are FUSE, which says nothing about what is behind it
			if (path.Contains("/gvfs/smb-share:", StringComparison.Ordinal) || path.Contains("/gvfs/nfs:", StringComparison.Ordinal))
				return true;

			try
			{
				return new DriveInfo(path).DriveFormat is "nfs" or "nfs4" or "cifs" or "smb" or "smb2" or "smbfs";
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
			{
				return false;
			}
		}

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

		private static void TryDelete(DirectoryHandle parent, string name)
		{
			try
			{
				if (parent.EntryExists(name))
					parent.DeleteEntry(name);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
			}
		}
	}
}
