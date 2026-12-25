// Copyright (c) Files Community
// Licensed under the MIT License.

// This assembly only runs on Linux; the Unix file mode APIs are always available here.
#pragma warning disable CA1416

using Files.Platform.Abstractions.FileOperations;
using Files.Platform.Abstractions.Trash;
using Files.Platform.Posix.FileOperations;
using Files.Platform.Posix.Volumes;
using Files.Platform.Linux.Native;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Files.Platform.Linux.Trash
{
	/// <summary>
	/// Implements <see cref="ITrashService"/> following the FreeDesktop.org Trash specification 1.0.
	/// </summary>
	public sealed class LinuxTrashService : ITrashService
	{
		private const string FilesDirectoryName = "files";
		private const string InfoDirectoryName = "info";
		private const int MaxUniqueNameAttempts = 10000;
		private const int MaxMetadataBytes = 64 * 1024;
		private const string OutsideVolumeMessage = "Original location outside the volume";

		private const UnixFileMode PrivateDirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

		private static readonly HashSet<string> PseudoFileSystems = new(StringComparer.Ordinal)
		{
			"proc", "sysfs", "devtmpfs", "devpts", "cgroup", "cgroup2", "securityfs", "debugfs", "tracefs", "configfs",
			"pstore", "bpf", "autofs", "mqueue", "hugetlbfs", "fusectl", "binfmt_misc", "efivarfs", "selinuxfs", "nsfs",
		};

		/// <summary>How long a drive may take to tell something about its trash; without an answer it is left out.</summary>
		private static readonly TimeSpan DriveAnswerLimit = TimeSpan.FromSeconds(1);

		/// <summary>The same when the trash is emptied: a drive that has to start up first should not be missed.</summary>
		private static readonly TimeSpan EmptyAnswerLimit = TimeSpan.FromSeconds(10);

		private static readonly TimeSpan LinkAnswerLimit = TimeSpan.FromMilliseconds(300);

		private readonly LinuxTrashOptions _options;
		private readonly TrashWatcher _watcher;

		/// <summary>
		/// Initializes the service using the current environment.
		/// </summary>
		public LinuxTrashService()
			: this(new LinuxTrashOptions())
		{
		}

		/// <summary>
		/// Initializes the service using explicit environment inputs.
		/// </summary>
		public LinuxTrashService(LinuxTrashOptions options)
		{
			_options = options;
			_watcher = new TrashWatcher(GetWatchedDirectories);
		}

		/// <inheritdoc/>
		public ITrashChangeNotifier Watcher => _watcher;

		private string HomeRoot => Path.Combine(Path.GetFullPath(_options.DataHome), "Trash");

		/// <inheritdoc/>
		public bool IsSupported(string? path)
		{
			if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path))
				return false;

			try
			{
				var full = Path.GetFullPath(path).TrimEnd('/');
				if (full.Length == 0 || !EntryExists(full) || IsUnderTrash(full, waits: true))
					return false;

				var realPath = Path.Combine(RealPath(Path.GetDirectoryName(full)!), Path.GetFileName(full));
				return ResolveLocation(realPath, create: false, out _) is not null;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
			{
				return false;
			}
		}

		/// <inheritdoc/>
		public bool IsUnderTrash(string? path) => IsUnderTrash(path, waits: false);

		/// <param name="waits">
		/// For an operation on the item itself, away from the UI thread: it has to wait for the drive anyway, and a guess could put an
		/// item of the trash into the trash again.
		/// </param>
		private bool IsUnderTrash(string? path, bool waits)
		{
			if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path))
				return false;

			try
			{
				// Asked on the UI thread for every folder that comes into view: no drive but the one of the path may be touched
				var full = Path.GetFullPath(path);
				if (IsInTrashLocation(full, waits))
					return true;

				// One question for all items of a folder: on a drive that hangs, each would hold up the window and keep a thread
				string real;
				if (waits)
					real = RealPath(full);
				else if (!DriveAccess.TryRunFor("links in " + Path.GetDirectoryName(full), LinkAnswerLimit, () => RealPath(full), out real!))
					return false;

				return real != full && IsInTrashLocation(real, waits);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
			{
				return false;
			}
		}

		private bool IsInTrashLocation(string path, bool waits)
		{
			if (MountInfoMountResolver.IsUnder(path, HomeRoot))
				return Directory.Exists(HomeRoot) && IsTrusted(new TrashLocation(HomeRoot, null));

			return path.Contains("/.Trash", StringComparison.Ordinal) &&
				GetLocations(path, waits ? null : DriveAnswerLimit).Any(location => MountInfoMountResolver.IsUnder(path, location.Root));
		}

		/// <inheritdoc/>
		public bool IsListingRestricted() => false;

		/// <inheritdoc/>
		public Task<IReadOnlyList<TrashOperationResult>> TrashAsync(IEnumerable<string> paths, CancellationToken cancellationToken = default)
		{
			var list = paths.ToList();
			return Task.Run<IReadOnlyList<TrashOperationResult>>(() =>
			{
				var results = new List<TrashOperationResult>(list.Count);
				foreach (var path in list)
				{
					try
					{
						cancellationToken.ThrowIfCancellationRequested();
						results.Add(Guard(path, () => TrashOne(path, cancellationToken)));
					}
					catch (OperationCanceledException) when (results.Count > 0)
					{
						// The caller needs to know what was moved, or it could not be undone
						break;
					}
				}

				return results;
			}, cancellationToken);
		}

		/// <inheritdoc/>
		public Task<IReadOnlyList<TrashItem>> ListAsync(CancellationToken cancellationToken = default)
		{
			return Task.Run<IReadOnlyList<TrashItem>>(() => ListCore(cancellationToken), cancellationToken);
		}

		/// <inheritdoc/>
		public Task<IReadOnlyList<TrashOperationResult>> RestoreAsync(IEnumerable<TrashItem> items, TrashRestoreConflictBehavior conflictBehavior = TrashRestoreConflictBehavior.Fail, CancellationToken cancellationToken = default)
		{
			var list = items.ToList();
			return Task.Run<IReadOnlyList<TrashOperationResult>>(async () =>
			{
				var results = new List<TrashOperationResult>(list.Count);
				foreach (var item in list)
				{
					try
					{
						cancellationToken.ThrowIfCancellationRequested();
						results.Add(await RestoreOneAsync(item, conflictBehavior, cancellationToken).ConfigureAwait(false));
					}
					catch (OperationCanceledException) when (results.Count > 0)
					{
						break;
					}
					catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
					{
						results.Add(Failure(item.TrashedPath, ex));
					}
				}

				return results;
			}, cancellationToken);
		}

		/// <inheritdoc/>
		public bool CanRestoreToPath => true;

		/// <inheritdoc/>
		public Task<TrashOperationResult> RestoreToAsync(TrashItem item, string destination, TrashRestoreConflictBehavior conflictBehavior = TrashRestoreConflictBehavior.Fail, CancellationToken cancellationToken = default)
		{
			return Task.Run(async () =>
			{
				try
				{
					if (string.IsNullOrEmpty(destination) || !Path.IsPathRooted(destination) || destination.Contains('\0'))
						return TrashOperationResult.Failure(item.TrashedPath, "The destination must be an absolute path.");

					var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
					if (!IsValidEntryName(Path.GetFileName(full)) || IsUnderTrash(Path.GetDirectoryName(full), waits: true))
						return TrashOperationResult.Failure(item.TrashedPath, "The destination is not valid.");

					return await RestoreOneAsync(item, conflictBehavior, cancellationToken, full).ConfigureAwait(false);
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
				{
					return Failure(item.TrashedPath, ex);
				}
			}, cancellationToken);
		}

		/// <inheritdoc/>
		public Task<IReadOnlyList<TrashOperationResult>> DeletePermanentlyAsync(IEnumerable<TrashItem> items, CancellationToken cancellationToken = default)
		{
			var list = items.ToList();
			return Task.Run<IReadOnlyList<TrashOperationResult>>(() =>
			{
				var results = new List<TrashOperationResult>(list.Count);
				foreach (var item in list)
				{
					if (results.Count > 0 && cancellationToken.IsCancellationRequested)
						break;

					cancellationToken.ThrowIfCancellationRequested();
					results.Add(Guard(item.TrashedPath, () => DeleteOne(item)));
				}

				return results;
			}, cancellationToken);
		}

		/// <inheritdoc/>
		public Task<IReadOnlyList<TrashOperationResult>> EmptyAsync(CancellationToken cancellationToken = default)
		{
			return Task.Run<IReadOnlyList<TrashOperationResult>>(() =>
			{
				var failures = new List<TrashOperationResult>();
				var unanswered = new List<string>();
				var locations = GetLocations(null, EmptyAnswerLimit, unanswered);
				failures.AddRange(unanswered.Select(drive => TrashOperationResult.Failure(drive, "The drive does not answer.")));
				foreach (var location in locations)
				{
					cancellationToken.ThrowIfCancellationRequested();

					try
					{
						using var root = OpenTrashRoot(location);
						using var files = OpenOptionalTrustedChild(root.Descriptor, FilesDirectoryName, location.FilesDirectory);
						foreach (var child in new[] { FilesDirectoryName, InfoDirectoryName })
						{
							var path = Path.Combine(location.Root, child);
							using var directory = DirectoryHandle.TryOpen(root.Descriptor, child, path, true, out var errno);
							if (directory is null)
							{
								if (PosixNative.IsNotFound(errno)) continue;
								failures.Add(TrashOperationResult.Failure(path, PosixNative.CreateException(errno, path).Message));
								continue;
							}
							ValidateTrustedDirectory(directory);
							var mounts = _options.MountResolver.GetMounts();
							var realPath = RealPath(path);
							foreach (var name in directory.ListNames())
							{
								cancellationToken.ThrowIfCancellationRequested();
								// An item that is still there needs its information to be listed and restored
								if (child == InfoDirectoryName && files is not null &&
									name.EndsWith(TrashInfoFile.Extension, StringComparison.Ordinal) &&
									files.EntryExists(name[..^TrashInfoFile.Extension.Length]))
									continue;
								try
								{
									// Looked up first, so that the folder is not left half deleted
									ThrowIfMountInside(mounts, Path.Combine(realPath, name));
									_options.FileOperationsHooks?.BeforeDeleteEntry?.Invoke(Path.Combine(directory.Path, name));
									directory.DeleteEntry(name);
								}
								catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
								{
									failures.Add(Failure(Path.Combine(path, name), ex));
								}
							}
						}
						new DirectorySizesCache(location.Root, root).Clear();
					}
					catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
					{
						failures.Add(Failure(location.Root, ex));
					}
				}

				if (failures.Count == 0)
					return failures;

				// What is left is still listed, so its original name is known
				var left = ListCore(CancellationToken.None).ToLookup(item => item.TrashedPath, StringComparer.Ordinal);
				return failures.Select(failure => failure with { Item = left[failure.Source].FirstOrDefault() }).ToList();
			}, cancellationToken);
		}

		/// <inheritdoc/>
		public async Task<long> GetSizeAsync(CancellationToken cancellationToken = default)
		{
			var items = await ListAsync(cancellationToken).ConfigureAwait(false);
			return items.Sum(i => i.Size);
		}

		/// <inheritdoc/>
		public Task<bool> HasItemsAsync(CancellationToken cancellationToken = default)
		{
			return Task.Run(() =>
			{
				foreach (var location in GetLocations(null, DriveAnswerLimit))
				{
					cancellationToken.ThrowIfCancellationRequested();

					foreach (var directory in new[] { location.FilesDirectory, location.InfoDirectory })
					{
						if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
							return true;
					}
				}

				return false;
			}, cancellationToken);
		}

		private static TrashOperationResult Guard(string source, Func<TrashOperationResult> action)
		{
			try
			{
				return action();
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
			{
				return Failure(source, ex) with { TrashUnavailable = ex is TrashOnOtherFileSystemException };
			}
		}

		private static TrashOperationResult Failure(string source, Exception exception)
			=> TrashOperationResult.Failure(source, exception.Message) with { ErrorKind = FileOperationErrors.Classify(exception) };

		private static void ThrowIfMountInside(IReadOnlyList<MountEntry> mounts, string realPath)
		{
			if (mounts.FirstOrDefault(mount => MountInfoMountResolver.IsUnder(mount.MountPoint, realPath)) is { } inside)
				throw new MountInsideException(inside.MountPoint);
		}

		#region Trash

		private TrashOperationResult TrashOne(string path, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path))
				return TrashOperationResult.Failure(path, "The path must be absolute.");

			var full = Path.GetFullPath(path).TrimEnd('/');
			if (full.Length == 0)
				return TrashOperationResult.Failure(path, "The root directory cannot be trashed.");

			if (!EntryExists(full))
				return TrashOperationResult.Failure(path, "The item does not exist.");

			if (IsUnderTrash(full, waits: true))
				return TrashOperationResult.Failure(path, "The item is already in the trash.");

			var realPath = Path.Combine(RealPath(Path.GetDirectoryName(full)!), Path.GetFileName(full));

			// Nothing can be taken off such a drive, so the item must neither be copied first nor be offered for permanent deletion
			var folder = Path.GetDirectoryName(realPath)!;
			if (PosixNative.IsOnReadOnlyFileSystem(folder))
				throw PosixNative.CreateException(30, folder); // EROFS

			// The drive would move into the trash with the folder, and could not be unmounted by its usual path any more
			if (IsDirectoryEntry(full))
				ThrowIfMountInside(_options.MountResolver.GetMounts(), realPath);

			var location = ResolveLocation(realPath, create: true, out var topDir);
			if (location is null)
				return TrashOperationResult.Failure(path, "No usable trash directory was found.") with { TrashUnavailable = true };

			// The system would call this an invalid name
			if (MountInfoMountResolver.IsUnder(RealPath(location.Root), realPath))
				return TrashOperationResult.Failure(path, "The trash is inside this folder.") with { ErrorKind = FileOperationErrorKind.InvalidDestination };

			var storedPath = topDir is null ? full : Path.GetRelativePath(topDir, realPath);
			var isDirectory = IsDirectoryEntry(full);
			var size = isDirectory ? ComputeDirectorySize(full) : GetFileLength(full);

			var name = ReserveName(location, Path.GetFileName(full), storedPath, out var infoPath);
			var trashedPath = Path.Combine(location.FilesDirectory, name);

			bool copied;
			var copyKept = false;
			try
			{
				copied = MoveIntoTrash(realPath, location, name, isDirectory, ref copyKept, cancellationToken);
			}
			catch
			{
				// A copy that has to stay needs its information, or nobody would find it
				if (!copyKept)
					TryDelete(infoPath);
				throw;
			}

			var info = new FileInfo(infoPath);
			if (isDirectory)
				new DirectorySizesCache(location.Root).Set(name, size, new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeSeconds());

			var deletionDate = ReadDeletionDate(infoPath, CancellationToken.None) ?? new DateTimeOffset(_options.LocalNow());
			var item = new TrashItem(trashedPath, full, deletionDate, size, isDirectory, infoPath);
			return TrashOperationResult.Success(path, trashedPath, item) with { XattrStale = copied };
		}

		/// <summary>
		/// Moves an entry to its reserved name and returns whether it had to be copied, which happens when the trash is on another file
		/// system. Links stay links, and an incomplete copy never gets the final name.
		/// Folders are not copied: what is written into one meanwhile would be deleted without being in the trash. A trash at the top of
		/// a Btrfs subvolume is no way out, because the specification only knows trashes at mount points and no program would list it.
		/// </summary>
		private bool MoveIntoTrash(string source, TrashLocation location, string name, bool isDirectory, ref bool copyKept, CancellationToken cancellationToken)
		{
			var destination = Path.Combine(location.FilesDirectory, name);
			var sourceName = Path.GetFileName(source);
			using var parent = DirectoryHandle.OpenPath(Path.GetDirectoryName(source)!);
			using var root = OpenTrashRoot(location);
			using var files = OpenTrustedChild(root.Descriptor, FilesDirectoryName, location.FilesDirectory);
			var stat = PosixNative.StatAt(parent.Descriptor, sourceName, source);
			if (PosixNative.TryRenameAt(parent.Descriptor, sourceName, files.Descriptor, name, false, out var errno))
				return false;
			if (!PosixNative.IsCrossDevice(errno))
				throw PosixNative.CreateException(errno, source);
			if (isDirectory)
				throw new TrashOnOtherFileSystemException(source);

			var operations = new PosixFileOperationsService(null, _options.FileOperationsHooks);
			var options = new FileOperationOptions { DestinationName = _ => name };
			var result = operations.MoveAsync([source], location.FilesDirectory, options, cancellationToken).GetAwaiter().GetResult()[0];

			// The copy was complete but the original could not be removed. The copy is dropped only when it is certain to be ours and the
			// original is still in its place. "Already exists" means that another program took the name: that entry is not ours.
			if (!result.Succeeded && result.ErrorKind is not FileOperationErrorKind.AlreadyExists &&
				PosixNative.TryStat(files.Descriptor, name, PosixNative.AtSymlinkNofollow, out var copy, out _))
			{
				copyKept = true;
				if (copy.FileType == stat.FileType && copy.Size == stat.Size && (stat.IsSymbolicLink || copy.ModifiedSeconds == stat.ModifiedSeconds) &&
					PosixNative.TryStat(parent.Descriptor, sourceName, PosixNative.AtSymlinkNofollow, out var remaining, out _) &&
					PosixNative.SameEntry(stat, remaining))
				{
					files.DeleteEntry(name);
					copyKept = false;
				}
			}

			return result.Status switch
			{
				FileOperationStatus.Succeeded => true,
				FileOperationStatus.Cancelled => throw new OperationCanceledException(cancellationToken),
				_ => throw new FailedOperationException(result.ErrorKind, result.ErrorMessage ?? $"'{destination}' could not be created."),
			};
		}

		/// <summary>
		/// Atomically reserves a unique name by creating its <c>.trashinfo</c> file with <see cref="FileMode.CreateNew"/>.
		/// </summary>
		private string ReserveName(TrashLocation location, string baseName, string storedPath, out string infoPath)
		{
			var content = TrashInfoFile.Serialize(storedPath, _options.LocalNow());

			for (var attempt = 1; attempt <= MaxUniqueNameAttempts; attempt++)
			{
				var name = GetStoredName(baseName, attempt == 1 ? string.Empty : $".{attempt}");
				var candidateInfo = Path.Combine(location.InfoDirectory, name + TrashInfoFile.Extension);

				if (EntryExists(Path.Combine(location.FilesDirectory, name)))
					continue;

				FileStream stream;
				try
				{
					stream = new FileStream(candidateInfo, new FileStreamOptions
					{
						Mode = FileMode.CreateNew,
						Access = FileAccess.Write,
						Share = FileShare.None,
						UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
					});
				}
				catch (IOException) when (EntryExists(candidateInfo))
				{
					continue;
				}

				try
				{
					using (stream)
					{
						_options.BeforeWriteInfo?.Invoke(candidateInfo);
						stream.Write(new UTF8Encoding(false).GetBytes(content));
					}
				}
				catch
				{
					// The name was free, so another one would not help (the disk may be full)
					TryDelete(candidateInfo);
					throw;
				}

				infoPath = candidateInfo;
				return name;
			}

			throw new IOException("Could not find a unique name in the trash.");
		}

		/// <summary>The name inside the trash, shortened when it would be too long with the suffix and the extension of the info file.</summary>
		private static string GetStoredName(string baseName, string suffix)
		{
			const int maxNameBytes = 255;
			var available = maxNameBytes - TrashInfoFile.Extension.Length - suffix.Length;
			if (Encoding.UTF8.GetByteCount(baseName) <= available)
				return baseName + suffix;

			var length = 0;
			foreach (var rune in baseName.EnumerateRunes())
			{
				available -= rune.Utf8SequenceLength;
				if (available < 0)
					break;
				length += rune.Utf16SequenceLength;
			}
			return baseName[..length] + suffix;
		}

		#endregion

		#region List

		private IReadOnlyList<TrashItem> ListCore(CancellationToken cancellationToken)
		{
			var result = new List<TrashItem>();

			foreach (var location in GetLocations(null, DriveAnswerLimit))
			{
				try
				{
					using var root = OpenTrashRoot(location);
					using var files = OpenTrustedChild(root.Descriptor, FilesDirectoryName, location.FilesDirectory);
					using var info = OpenTrustedChild(root.Descriptor, InfoDirectoryName, location.InfoDirectory);
					var cache = new DirectorySizesCache(location.Root, root);
					foreach (var infoName in info.ListNames().Where(n => n.EndsWith(TrashInfoFile.Extension, StringComparison.Ordinal)))
					{
						cancellationToken.ThrowIfCancellationRequested();
						var item = TryReadItem(location, Path.Combine(location.InfoDirectory, infoName), cache, info, files, cancellationToken);
						if (item is not null)
							result.Add(item);
					}
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
				}
			}

			return result;
		}

		private TrashItem? TryReadItem(TrashLocation location, string infoPath, DirectorySizesCache cache, DirectoryHandle info, DirectoryHandle files, CancellationToken cancellationToken)
		{
			try
			{
				var fileName = Path.GetFileName(infoPath);
				var name = fileName[..^TrashInfoFile.Extension.Length];
				var trashedPath = Path.Combine(location.FilesDirectory, name);

				// Orphaned or corrupt .trashinfo files are ignored.
				if (!IsValidEntryName(name) || !files.EntryExists(name))
					return null;

				using var stream = OpenMetadataAt(info.Descriptor, fileName, infoPath);
				if (!TrashInfoFile.TryParse(ReadMetadata(stream, cancellationToken), out var storedPath, out var date))
					return null;

				var originalPath = ResolveOriginalPath(location, storedPath, out var invalidReason) ?? storedPath;

				if (!PosixNative.TryStat(stream.SafeFileHandle.DangerousGetHandle().ToInt32(), out var metadataStat))
					return null;
				var infoMtime = new DateTimeOffset(metadataStat.ModifiedUtc);
				var deletionDate = date is { } d
					? new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Unspecified), TimeZoneInfo.Local.GetUtcOffset(d))
					: infoMtime;

				var isDirectory = IsDirectoryEntry(trashedPath);
				long size;
				if (!isDirectory)
				{
					size = GetFileLength(trashedPath);
				}
				else if (!cache.TryGet(name, infoMtime.ToUnixTimeSeconds(), out size))
				{
					size = ComputeDirectorySize(trashedPath);
					cache.Set(name, size, infoMtime.ToUnixTimeSeconds());
				}

				return new TrashItem(trashedPath, originalPath, deletionDate, size, isDirectory, infoPath, invalidReason);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
			{
				return null;
			}
		}

		private static DateTimeOffset? ReadDeletionDate(string infoPath, CancellationToken cancellationToken)
		{
			try
			{
				if (TrashInfoFile.TryParse(ReadMetadata(infoPath, cancellationToken), out _, out var date) && date is { } d)
					return new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Unspecified), TimeZoneInfo.Local.GetUtcOffset(d));
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
			}

			return null;
		}

		#endregion

		#region Restore and delete

		private async Task<TrashOperationResult> RestoreOneAsync(TrashItem item, TrashRestoreConflictBehavior conflictBehavior, CancellationToken cancellationToken, string? chosenDestination = null)
		{
			if (!TryGetItemLocation(item, out var location, out var name, out var infoPath))
				return TrashOperationResult.Failure(item.TrashedPath, "The item is not located in a trash folder.");

			using var trashRoot = OpenTrashRoot(location);
			using var files = OpenTrustedChild(trashRoot.Descriptor, FilesDirectoryName, location.FilesDirectory);
			using var info = OpenTrustedChild(trashRoot.Descriptor, InfoDirectoryName, location.InfoDirectory);
			if (!files.EntryExists(name))
				return TrashOperationResult.Failure(item.TrashedPath, "The trashed item no longer exists.") with { ErrorKind = FileOperationErrorKind.NotFound };

			// A destination chosen by the user needs no metadata; the volume containment below only guards stored paths.
			var destination = chosenDestination;
			if (destination is null)
			{
				// Re-derive the destination from the pinned .trashinfo, never from the caller-supplied item.
				using var infoStream = OpenMetadataAt(info.Descriptor, name + TrashInfoFile.Extension, infoPath);
				if (!TrashInfoFile.TryParse(ReadMetadata(infoStream, cancellationToken), out var storedPath, out _))
					return TrashOperationResult.Failure(item.TrashedPath, "The .trashinfo file is invalid.");

				destination = ResolveOriginalPath(location, storedPath, out var invalidReason);
				if (destination is null)
					return TrashOperationResult.Failure(item.TrashedPath, invalidReason!);
			}

			var parentPath = RealPath(Path.GetDirectoryName(destination)!);
			var topPath = location.TopDirectory is null || chosenDestination is not null ? null : RealPath(location.TopDirectory);
			if (topPath is not null && !MountInfoMountResolver.IsUnder(parentPath, topPath))
				return TrashOperationResult.Failure(item.TrashedPath, OutsideVolumeMessage);

			using var top = topPath is null ? null : DirectoryHandle.OpenPath(topPath);
			using var parent = top is null
				? DirectoryHandle.OpenPath(parentPath, create: true)
				: top.OpenRelativePath(Path.GetRelativePath(topPath!, parentPath), create: true);
			if (top is not null && (!PosixNative.TryStat(top.Descriptor, out var topStat) || !parent.IsSameOrInside(topStat)))
				return TrashOperationResult.Failure(item.TrashedPath, OutsideVolumeMessage);

			var destinationName = Path.GetFileName(destination);
			var replace = false;
			if (parent.EntryExists(destinationName))
			{
				// A chosen destination can be any item the user has: replace only a file with a file, atomically and after the
				// new content is complete, and never delete a folder.
				var behavior = conflictBehavior;
				if (chosenDestination is not null && behavior is TrashRestoreConflictBehavior.Replace)
				{
					if (PosixNative.StatAt(files.Descriptor, name, item.TrashedPath).IsDirectory ||
						PosixNative.StatAt(parent.Descriptor, destinationName, destination).IsDirectory)
						behavior = TrashRestoreConflictBehavior.KeepBoth;
					else
						replace = true;
				}

				switch (behavior)
				{
					case TrashRestoreConflictBehavior.Replace:
						if (!replace)
							parent.DeleteEntry(destinationName);
						break;
					case TrashRestoreConflictBehavior.KeepBoth:
						destination = GetUniqueDestination(destination, parent);
						destinationName = Path.GetFileName(destination);
						break;
					default:
						return TrashOperationResult.Failure(item.TrashedPath, "The destination already exists.") with { ErrorKind = FileOperationErrorKind.AlreadyExists };
				}
			}

			_options.BeforeRestoreMove?.Invoke(item.TrashedPath, destination);
			cancellationToken.ThrowIfCancellationRequested();
			PosixStat? copiedSource = null;
			if (!PosixNative.TryRenameAt(files.Descriptor, name, parent.Descriptor, destinationName, replace, out var errno, _options.FileOperationsHooks))
			{
				if (!PosixNative.IsCrossDevice(errno))
					throw PosixNative.CreateException(errno, destination);
				var sourceStat = PosixNative.StatAt(files.Descriptor, name, item.TrashedPath);
				var operations = new PosixFileOperationsService(null, _options.FileOperationsHooks);
				if (replace)
					await CopyOverFileAsync(operations, item.TrashedPath, destination, files, parent, cancellationToken).ConfigureAwait(false);
				else
					await operations.CopyRestoreEntryAsync(item.TrashedPath, destination, files, parent, cancellationToken).ConfigureAwait(false);
				PosixNative.SyncFileSystem(parent.Descriptor, destination, _options.FileOperationsHooks?.SyncError?.Invoke(destination));
				copiedSource = sourceStat;
			}

			// Publication commits the restore. Retire metadata before deleting any remaining trash data
			// so a cleanup failure cannot offer the already-restored item for restoration again.
			string? warning = null;
			var retiredInfo = ".files-restored-" + Guid.NewGuid().ToString("N");
			var infoName = name + TrashInfoFile.Extension;
			try
			{
				PosixNative.RenameAt(info.Descriptor, infoName, info.Descriptor, retiredInfo, false, infoPath);
				infoName = retiredInfo;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				warning = "The item was restored, but trash metadata could not be retired: " + ex.Message;
			}

			if (copiedSource is { } expected)
			{
				try
				{
					_options.FileOperationsHooks?.BeforeDeleteEntry?.Invoke(item.TrashedPath);
					if (!PosixNative.SameEntry(expected, PosixNative.StatAt(files.Descriptor, name, item.TrashedPath)))
						throw new IOException("The trashed item changed while it was being restored.");
					files.DeleteEntry(name);
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
				{
					warning = "The item was restored, but a copy remains in the trash: " + ex.Message;
				}
			}
			try
			{
				PosixNative.UnlinkAt(info.Descriptor, infoName, 0, infoPath);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				warning = (warning is null ? "The item was restored, but trash metadata cleanup failed: " : warning + " Metadata cleanup failed: ") + ex.Message;
			}
			new DirectorySizesCache(location.Root, trashRoot).Remove([name]);

			// Successful restores may carry a cleanup warning in ErrorMessage; ResultPath remains usable.
			return new TrashOperationResult(item.TrashedPath, true, warning, destination) { XattrStale = copiedSource is not null };
		}

		// Copies next to the existing file first, so it survives a failed or cancelled copy
		private async Task CopyOverFileAsync(PosixFileOperationsService operations, string source, string destination, DirectoryHandle files, DirectoryHandle parent, CancellationToken cancellationToken)
		{
			var temporaryName = ".files-restore-" + Guid.NewGuid().ToString("N");
			var temporary = Path.Combine(Path.GetDirectoryName(destination)!, temporaryName);
			var published = false;
			try
			{
				await operations.CopyRestoreEntryAsync(source, temporary, files, parent, cancellationToken).ConfigureAwait(false);
				PosixNative.RenameAt(parent.Descriptor, temporaryName, parent.Descriptor, Path.GetFileName(destination), true, destination, _options.FileOperationsHooks);
				published = true;
			}
			finally
			{
				if (!published && parent.EntryExists(temporaryName))
					parent.DeleteEntry(temporaryName);
			}
		}

		private TrashOperationResult DeleteOne(TrashItem item)
		{
			if (!TryGetItemLocation(item, out var location, out var name, out var infoPath))
				return TrashOperationResult.Failure(item.TrashedPath, "The item is not located in a trash folder.");

			using var root = OpenTrashRoot(location);
			using var files = OpenTrustedChild(root.Descriptor, FilesDirectoryName, location.FilesDirectory);
			using var info = OpenOptionalTrustedChild(root.Descriptor, InfoDirectoryName, location.InfoDirectory);
			if (files.EntryExists(name))
			{
				ThrowIfMountInside(_options.MountResolver.GetMounts(), Path.Combine(RealPath(location.FilesDirectory), name));
				_options.FileOperationsHooks?.BeforeDeleteEntry?.Invoke(item.TrashedPath);
				files.DeleteEntry(name);
			}
			if (info is not null && info.EntryExists(name + TrashInfoFile.Extension))
				info.DeleteEntry(name + TrashInfoFile.Extension);
			new DirectorySizesCache(location.Root, root).Remove([name]);

			return TrashOperationResult.Success(item.TrashedPath);
		}

		/// <summary>
		/// Maps an item to one of the known, trusted trash folders; arbitrary paths named <c>files/x</c> are rejected.
		/// </summary>
		private bool TryGetItemLocation(TrashItem item, out TrashLocation location, out string name, out string infoPath)
		{
			location = null!;
			name = infoPath = string.Empty;

			if (!Path.IsPathRooted(item.TrashedPath))
				return false;

			var trashedPath = Path.GetFullPath(item.TrashedPath);
			var filesDirectory = Path.GetDirectoryName(trashedPath);
			if (filesDirectory is null || Path.GetFileName(filesDirectory) != FilesDirectoryName)
				return false;

			var root = Path.GetDirectoryName(filesDirectory)!;
			name = Path.GetFileName(trashedPath);
			if (!IsValidEntryName(name))
				return false;

			var match = GetLocations(trashedPath, null).FirstOrDefault(l => l.Root == root);
			if (match is null)
				return false;

			location = match;
			infoPath = Path.Combine(root, InfoDirectoryName, name + TrashInfoFile.Extension);
			return true;
		}

		private static bool IsValidEntryName(string name)
		{
			return name.Length > 0 && name != "." && name != ".." && !name.Contains('/') && !name.Contains('\0');
		}

		/// <summary>
		/// Resolves the stored <c>Path</c> to an absolute location. Home trash entries must be absolute; topdir trash entries
		/// must stay inside the top directory. Returns <see langword="null"/> and a reason otherwise.
		/// </summary>
		private static string? ResolveOriginalPath(TrashLocation location, string storedPath, out string? invalidReason)
		{
			invalidReason = null;

			if (location.TopDirectory is null)
			{
				if (Path.IsPathRooted(storedPath))
					return Path.GetFullPath(storedPath);

				invalidReason = "The stored original path is not absolute.";
				return null;
			}

			var top = Path.GetFullPath(location.TopDirectory);
			var candidate = Path.GetFullPath(Path.IsPathRooted(storedPath) ? storedPath : Path.Combine(top, storedPath));
			var prefix = top.EndsWith('/') ? top : top + "/";

			if (!candidate.StartsWith(prefix, StringComparison.Ordinal) || candidate.Length == prefix.Length)
			{
				invalidReason = OutsideVolumeMessage;
				return null;
			}

			return candidate;
		}

		private static string GetUniqueDestination(string destination, DirectoryHandle parent)
		{
			var directory = Path.GetDirectoryName(destination)!;
			var stem = Path.GetFileNameWithoutExtension(destination);
			var extension = Path.GetExtension(destination);

			for (var i = 2; i < MaxUniqueNameAttempts; i++)
			{
				var candidate = Path.Combine(directory, $"{stem} ({i.ToString(CultureInfo.InvariantCulture)}){extension}");
				if (!parent.EntryExists(Path.GetFileName(candidate)))
					return candidate;
			}

			throw new IOException("Could not find a unique restore name.");
		}

		#endregion

		#region Locations

		private IEnumerable<string> GetWatchedDirectories()
		{
			EnsureLayout(new TrashLocation(HomeRoot, null));
			return GetLocations(null, DriveAnswerLimit).Select(l => l.FilesDirectory).Where(Directory.Exists).ToList();
		}

		/// <summary>
		/// Gets the existing trash folders: the home trash plus any valid per-mount trash of this user, without drives that do not
		/// answer. With <paramref name="path"/>, only drives that can contain it are asked.
		/// </summary>
		/// <param name="limit">How long each drive may take, or null to wait for as long as it does.</param>
		/// <param name="unanswered">Receives the mount points of the drives that were left out.</param>
		private List<TrashLocation> GetLocations(string? path, TimeSpan? limit, List<string>? unanswered = null)
		{
			var locations = new List<TrashLocation>();

			var home = new TrashLocation(HomeRoot, null);
			if (Directory.Exists(HomeRoot) && IsTrusted(home))
				locations.Add(home);

			string homeMount;
			try
			{
				homeMount = MountOf(HomeRoot);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				return locations;
			}

			var seen = new HashSet<string>(StringComparer.Ordinal) { homeMount };
			foreach (var mount in _options.MountResolver.GetMounts())
			{
				if (PseudoFileSystems.Contains(mount.FileSystemType) || !seen.Add(mount.MountPoint) ||
					(path is not null && !MountInfoMountResolver.IsUnder(path, mount.MountPoint)))
					continue;

				try
				{
					if (limit is null)
						locations.AddRange(GetLocationsOnDrive(mount.MountPoint));
					else if (DriveAccess.TryRunFor(mount.MountPoint, limit.Value, () => GetLocationsOnDrive(mount.MountPoint), out var found))
						locations.AddRange(found);
					else
						unanswered?.Add(mount.MountPoint);
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
				}
			}

			return locations;
		}

		private List<TrashLocation> GetLocationsOnDrive(string mountPoint)
		{
			var locations = new List<TrashLocation>();
			var shared = GetSharedTrashRoot(mountPoint);
			var sharedLocation = shared is null ? null : new TrashLocation(shared, mountPoint);
			if (sharedLocation is not null && Directory.Exists(shared) && IsTrusted(sharedLocation))
				locations.Add(sharedLocation);

			var perUser = GetPerUserTrashRoot(mountPoint);
			var perUserLocation = new TrashLocation(perUser, mountPoint);
			if (Directory.Exists(perUser) && IsTrusted(perUserLocation))
				locations.Add(perUserLocation);
			return locations;
		}

		/// <summary>
		/// Picks the trash folder for an item (spec section "Trash directories"). Returns <see langword="null"/> when none is usable.
		/// </summary>
		private TrashLocation? ResolveLocation(string realPath, bool create, out string? topDirectory)
		{
			topDirectory = null;

			var home = new TrashLocation(HomeRoot, null);
			var mount = _options.MountResolver.GetMountPoint(Path.GetDirectoryName(realPath) ?? "/");

			if (mount == MountOf(HomeRoot))
				return PrepareLocation(home, create);

			// 1. $topdir/.Trash/$uid, only when $topdir/.Trash is a sticky, non-symlink directory.
			var shared = GetSharedTrashRoot(mount);
			if (shared is not null)
			{
				var location = PrepareLocation(new TrashLocation(shared, mount), create);
				if (location is not null)
				{
					topDirectory = mount;
					return location;
				}
			}

			// 2. $topdir/.Trash-$uid
			var fallback = PrepareLocation(new TrashLocation(GetPerUserTrashRoot(mount), mount), create);
			if (fallback is not null)
			{
				topDirectory = mount;
				return fallback;
			}

			// 3. The spec permits falling back to the home trash when the top directory is unusable.
			return PrepareLocation(home, create);
		}

		private TrashLocation? PrepareLocation(TrashLocation location, bool create)
		{
			// A trash directory that another user pre-created, symlinked or made writable must never be used.
			if (EntryExists(location.Root) && !IsTrusted(location))
				return null;

			if (!create)
				return location;

			try
			{
				EnsureLayout(location);
				return !IsTrusted(location) ? null : location;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				return null;
			}
		}

		/// <summary>
		/// Checks that a trash and its <c>files</c>/<c>info</c> subdirectories are real directories owned by the current
		/// user that are not writable by group or others.
		/// </summary>
		private bool IsTrusted(TrashLocation location)
		{
			var forbidden = UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;

			foreach (var directory in new[] { location.Root, location.FilesDirectory, location.InfoDirectory })
			{
				if (!EntryExists(directory))
				{
					if (directory == location.Root)
						return false;

					continue;
				}

				if (!_options.OwnershipInspector.TryGetInfo(directory, out var info) ||
					!info.IsDirectory ||
					info.IsSymbolicLink ||
					info.OwnerUserId != _options.UserId ||
					(info.Mode & forbidden) != 0)
				{
					return false;
				}
			}

			return true;
		}

		private string? GetSharedTrashRoot(string topDirectory)
		{
			var shared = Path.Combine(topDirectory, ".Trash");

			try
			{
				var info = new DirectoryInfo(shared);
				if (!info.Exists || info.LinkTarget is not null)
					return null;

				if ((File.GetUnixFileMode(shared) & UnixFileMode.StickyBit) == 0)
					return null;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				return null;
			}

			return Path.Combine(shared, _options.UserId.ToString(CultureInfo.InvariantCulture));
		}

		private string GetPerUserTrashRoot(string topDirectory)
		{
			return Path.Combine(topDirectory, ".Trash-" + _options.UserId.ToString(CultureInfo.InvariantCulture));
		}

		private string MountOf(string path)
		{
			var current = Path.GetFullPath(path);
			while (!Directory.Exists(current) && Path.GetDirectoryName(current) is { } parent)
				current = parent;

			return _options.MountResolver.GetMountPoint(RealPath(current));
		}

		private static void EnsureLayout(TrashLocation location)
		{
			foreach (var directory in new[] { location.Root, location.FilesDirectory, location.InfoDirectory })
			{
				if (Directory.Exists(directory))
					continue;

				Directory.CreateDirectory(Path.GetDirectoryName(directory)!);
				Directory.CreateDirectory(directory, PrivateDirectoryMode);
			}
		}

		#endregion

		#region File system helpers

		private static bool EntryExists(string path)
		{
			return Directory.Exists(path) || File.Exists(path) || new FileInfo(path).LinkTarget is not null;
		}

		private static bool IsDirectoryEntry(string path)
		{
			return Directory.Exists(path) && new DirectoryInfo(path).LinkTarget is null;
		}

		private static long GetFileLength(string path)
		{
			try
			{
				return new FileInfo(path).Length;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				return 0;
			}
		}

		private static long ComputeDirectorySize(string path)
		{
			long total = 0;
			var options = new EnumerationOptions
			{
				RecurseSubdirectories = true,
				IgnoreInaccessible = true,
				AttributesToSkip = FileAttributes.ReparsePoint,
			};

			foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", options))
			{
				try
				{
					total += file.Length;
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
				}
			}

			return total;
		}

		private static void TryDelete(string path)
		{
			try
			{
				File.Delete(path);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
			}
		}

		private DirectoryHandle OpenTrashRoot(TrashLocation location)
		{
			var parentPath = Path.GetDirectoryName(location.Root)!;
			var sharedTrash = location.TopDirectory is not null && Path.GetFileName(parentPath) == ".Trash";
			// Resolve ordinary ancestors once; trash containers remain no-follow relative to the pinned fd.
			using var ancestor = DirectoryHandle.OpenPath(location.ResolvedAncestor);
			using var sharedDirectory = sharedTrash ? DirectoryHandle.OpenChild(ancestor.Descriptor, ".Trash", parentPath) : null;
			var parent = sharedDirectory ?? ancestor;
			if (sharedTrash)
			{
				if (!PosixNative.TryStat(parent.Descriptor, out var shared) || (shared.Mode & 0x200) == 0)
					throw new IOException("Shared trash directory is not sticky.");
			}
			return OpenTrustedChild(parent.Descriptor, Path.GetFileName(location.Root), location.Root);
		}

		private DirectoryHandle OpenTrustedChild(int descriptor, string name, string path)
		{
			var directory = DirectoryHandle.OpenChild(descriptor, name, path);
			try { ValidateTrustedDirectory(directory); return directory; }
			catch { directory.Dispose(); throw; }
		}

		private DirectoryHandle? OpenOptionalTrustedChild(int descriptor, string name, string path)
		{
			try { return OpenTrustedChild(descriptor, name, path); }
			catch (FileNotFoundException) { return null; }
		}

		private void ValidateTrustedDirectory(DirectoryHandle directory)
		{
			if (!PosixNative.TryStat(directory.Descriptor, out var stat) || !stat.IsDirectory ||
				stat.OwnerUserId != _options.UserId || (stat.Mode & 0x12) != 0)
				throw new IOException("Trash directory is not trusted.");
		}

		private static FileStream OpenMetadataAt(int descriptor, string name, string path)
		{
			var stat = PosixNative.StatAt(descriptor, name, path);
			if (!stat.IsRegularFile || stat.Size > MaxMetadataBytes)
				throw new IOException("Trash metadata is not a bounded regular file.");
			// OpenFileAt also validates the opened inode and refuses links or blocking special files.
			return PosixNative.OpenFileAt(descriptor, name, path, false);
		}

		private static string ReadMetadata(string path, CancellationToken cancellationToken)
		{
			using var parent = DirectoryHandle.OpenPath(Path.GetDirectoryName(path)!);
			using var stream = OpenMetadataAt(parent.Descriptor, Path.GetFileName(path), path);
			return ReadMetadata(stream, cancellationToken);
		}

		private static string ReadMetadata(FileStream stream, CancellationToken cancellationToken)
		{
			if (stream.Length > MaxMetadataBytes)
				throw new IOException("Trash metadata is too large.");
			var bytes = new byte[MaxMetadataBytes + 1];
			var count = 0;
			while (count < bytes.Length)
			{
				cancellationToken.ThrowIfCancellationRequested();
				var read = stream.Read(bytes, count, Math.Min(4096, bytes.Length - count));
				if (read == 0)
					break;
				count += read;
			}
			if (count > MaxMetadataBytes)
				throw new IOException("Trash metadata is too large.");
			using var reader = new StreamReader(new MemoryStream(bytes, 0, count), Encoding.UTF8);
			return reader.ReadToEnd();
		}

		/// <summary>
		/// Resolves symbolic links in every component of <paramref name="path"/>, like <c>realpath(3)</c>.
		/// </summary>
		internal static string RealPath(string path)
		{
			var pending = new List<string>(Path.GetFullPath(path).Split('/', StringSplitOptions.RemoveEmptyEntries));
			var current = "/";
			var links = 0;

			for (var i = 0; i < pending.Count; i++)
			{
				var segment = pending[i];
				if (segment == ".")
					continue;

				if (segment == "..")
				{
					current = Path.GetDirectoryName(current) ?? "/";
					continue;
				}

				var candidate = Path.Combine(current, segment);
				string? target;
				try
				{
					target = new FileInfo(candidate).LinkTarget;
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
					target = null;
				}

				if (target is null || ++links > 40)
				{
					current = candidate;
					continue;
				}

				if (Path.IsPathRooted(target))
					current = "/";

				pending.InsertRange(i + 1, target.Split('/', StringSplitOptions.RemoveEmptyEntries));
			}

			return current;
		}

		#endregion

		private sealed class TrashOnOtherFileSystemException(string path)
			: IOException($"'{path}' is a folder on another file system than the trash.");

		private sealed record TrashLocation(string Root, string? TopDirectory)
		{
			// Capture ordinary ancestors before path-based trust checks can observe a replacement.
			public string ResolvedAncestor { get; } = RealPath(TopDirectory is not null && Path.GetFileName(Path.GetDirectoryName(Root)) == ".Trash"
				? Path.GetDirectoryName(Path.GetDirectoryName(Root)!)!
				: Path.GetDirectoryName(Root)!);

			public string FilesDirectory => Path.Combine(Root, FilesDirectoryName);

			public string InfoDirectory => Path.Combine(Root, InfoDirectoryName);
		}
	}
}
