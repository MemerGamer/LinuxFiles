// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using Files.Platform.Posix.FileOperations;
using Microsoft.Win32.SafeHandles;

namespace Files.Platform.Posix.Native
{
	internal static unsafe partial class PosixNative
	{
		private const int RenameCacheLimit = 128;
		private const long RenameCacheLifetimeMilliseconds = 60_000;
		private static readonly ConcurrentDictionary<ulong, long> s_noRename2 = new();

		public static bool IsCrossDevice(int errno) => errno == 18;

		public static bool SameEntry(PosixStat first, PosixStat second)
			=> first.Inode == second.Inode && first.DevMajor == second.DevMajor && first.DevMinor == second.DevMinor && first.FileType == second.FileType;

		public static bool SameFileVersion(PosixStat first, PosixStat second)
			=> SameEntry(first, second) && first.Size == second.Size
				&& first.ModifiedSeconds == second.ModifiedSeconds && first.ModifiedNanoseconds == second.ModifiedNanoseconds
				&& first.ChangedSeconds == second.ChangedSeconds && first.ChangedNanoseconds == second.ChangedNanoseconds;

		public static PosixStat StatAt(int dirfd, string name, string displayPath)
		{
			if (!TryStat(dirfd, name, AtSymlinkNofollow, out var stat, out var errno))
				throw CreateException(errno, displayPath);
			return stat;
		}

		// Strict atomic rename: quarantine must never use the compatibility check/rename or link/unlink paths.
		public static bool TryQuarantineRename(int dirfd, string source, string destination, out int errno, PosixFileOperationsHooks? hooks, Action? beforeRename = null)
		{
			try
			{
				var injected = hooks?.RenameError?.Invoke(source, destination, false);
				beforeRename?.Invoke();
				errno = injected
					?? (renameat2(dirfd, source, dirfd, destination, 1) == 0 ? 0 : Marshal.GetLastPInvokeError());
			}
			catch (EntryPointNotFoundException)
			{
				errno = 38;
			}
			return errno == 0;
		}

		/// <summary>Exchanges two entries in one step (RENAME_EXCHANGE). False when the file system or system cannot do that.</summary>
		public static bool TryExchangeAt(int firstFd, string first, int secondFd, string second, string displayPath)
		{
			if (s_isMacOS)
				return false;
			try
			{
				if (renameat2(firstFd, first, secondFd, second, 2) == 0)
					return true;
			}
			catch (EntryPointNotFoundException)
			{
				return false;
			}

			var errno = Marshal.GetLastPInvokeError();
			return errno is EINVAL or ENOSYS or EOPNOTSUPP ? false : throw CreateException(errno, displayPath);
		}

		public static bool TryRenameAt(int sourceFd, string source, int destinationFd, string destination, bool replace, out int errno, PosixFileOperationsHooks? hooks = null)
		{
			var cache = hooks?.UnsupportedRenameMounts ?? s_noRename2;
			if (!TryStat(sourceFd, string.Empty, AtEmptyPath, out var parent, out errno))
				return false;
			var mount = hooks?.RenameMountId is { } mountId ? mountId() : parent.MountId;
			var now = hooks?.RenameCacheTimeMilliseconds?.Invoke() ?? Environment.TickCount64;
			var cached = mount is { } id && cache.TryGetValue(id, out var timestamp) && now - timestamp < RenameCacheLifetimeMilliseconds;
			if (replace || !cached)
			{
				var injected = hooks?.RenameError?.Invoke(source, destination, replace);
				if (injected is { } error)
					errno = error;
				else
				{
					try
					{
						var result = replace ? renameat(sourceFd, source, destinationFd, destination)
							: renameat2(sourceFd, source, destinationFd, destination, 1);
						errno = result == 0 ? 0 : Marshal.GetLastPInvokeError();
					}
					catch (EntryPointNotFoundException) when (!replace)
					{
						errno = 38; // ENOSYS
					}
				}
				if (errno == 0)
					return true;
				if (replace || errno is not (22 or 38)) // EINVAL / ENOSYS
					return false;
				// EINVAL is ambiguous for directories (including a move into itself). Only remember
				// a simple non-directory rename to an absent name on the same mount; never cache ENOSYS.
				if (errno == 22 && mount is { } unsupported && IsEntryName(source) && IsEntryName(destination)
					&& TryStat(sourceFd, source, AtSymlinkNofollow, out var entry, out _) && !entry.IsDirectory
					&& TryStat(destinationFd, string.Empty, AtEmptyPath, out var destinationParent, out _)
					&& parent.MountId is not null && parent.MountId == destinationParent.MountId
					&& !TryStat(destinationFd, destination, AtSymlinkNofollow, out _, out var destinationError) && IsNotFound(destinationError))
				{
					lock (cache)
					{
						if (cache.Count >= RenameCacheLimit)
							cache.Clear();
						cache[unsupported] = now;
					}
				}
			}

			if (!TryStat(sourceFd, source, AtSymlinkNofollow, out var stat, out errno))
				return false;
			if (stat.IsDirectory)
				return TryCheckedRenameAt(sourceFd, source, destinationFd, destination, out errno);

			// With flags=0 linkat links the entry itself, including symlinks, and atomically rejects EEXIST.
			errno = hooks?.LinkError?.Invoke(source, destination)
				?? (linkat(sourceFd, source, destinationFd, destination, 0) == 0 ? 0 : Marshal.GetLastPInvokeError());
			if (errno != 0)
				return errno is 1 or 95 or 38 or 31 // EPERM / EOPNOTSUPP / ENOSYS / EMLINK
					&& TryCheckedRenameAt(sourceFd, source, destinationFd, destination, out errno);

			errno = TryRenameUnlink(sourceFd, source, hooks);
			if (errno == 0)
				return true;

			if (IsNotFound(errno))
				return false;

			// A failed source unlink is a failed move. Roll back only our hardlink, never a replacement.
			if (TryStat(sourceFd, source, AtSymlinkNofollow, out var currentSource, out _) && SameEntry(stat, currentSource))
			{
				if (TryStat(destinationFd, destination, AtSymlinkNofollow, out var linked, out var rollbackError))
				{
					if (stat.Inode != 0 && SameEntry(stat, linked) && TryRenameUnlink(destinationFd, destination, hooks) == 0)
						return false;
				}
				else if (IsNotFound(rollbackError))
					return false;
			}
			else
			{
				return false;
			}

			throw new IOException($"Source removal failed with errno {errno}; rollback could not safely remove '{destination}'. Both names may remain.");
		}

		private static bool IsEntryName(string name) => name.Length > 0 && name is not ("." or "..") && !name.Contains('/');

		private static int TryRenameUnlink(int dirfd, string name, PosixFileOperationsHooks? hooks)
			=> hooks?.RenameUnlinkError?.Invoke(name) ?? (unlinkat(dirfd, name, 0) == 0 ? 0 : Marshal.GetLastPInvokeError());

		private static bool TryCheckedRenameAt(int sourceFd, string source, int destinationFd, string destination, out int errno)
		{
			if (TryStat(destinationFd, destination, AtSymlinkNofollow, out _, out errno))
			{
				errno = 17; // EEXIST, including dangling symlinks
				return false;
			}
			if (!IsNotFound(errno))
				return false;
			// Without RENAME_NOREPLACE, directories and entries that cannot be hardlinked retain a check/rename race.
			var result = renameat(sourceFd, source, destinationFd, destination);
			errno = result == 0 ? 0 : Marshal.GetLastPInvokeError();
			if (IsCrossDevice(errno))
				return false;
			if (result != 0)
				throw new IOException($"Checked rename failed for '{destination}' with errno {errno}: {CreateException(errno, destination).Message}", errno);
			return true;
		}

		public static void RenameAt(int sourceFd, string source, int destinationFd, string destination, bool replace, string displayPath, PosixFileOperationsHooks? hooks = null)
		{
			if (!TryRenameAt(sourceFd, source, destinationFd, destination, replace, out var errno, hooks))
				throw CreateException(errno, displayPath);
		}

		public static void MkdirAt(int dirfd, string name, uint mode, string displayPath)
		{
			if (mkdirat(dirfd, name, mode) != 0)
				throw CreateException(Marshal.GetLastPInvokeError(), displayPath);
		}

		public static void SymlinkAt(string target, int dirfd, string name, string displayPath)
		{
			if (symlinkat(target, dirfd, name) != 0)
				throw CreateLinkException(Marshal.GetLastPInvokeError(), dirfd, displayPath);
		}

		// FAT and exFAT answer EPERM, shares and servers one of the others; a missing permission is EACCES. A folder locked with
		// "chattr +i" also answers EPERM, to everything.
		private static Exception CreateLinkException(int errno, int dirfd, string displayPath)
			=> (errno == 1 && !IsLocked(dirfd)) || (s_isMacOS ? errno is 45 or 78 or 102 : errno is 38 or 95) // ENOTSUP, ENOSYS, EOPNOTSUPP
				? new LinksNotSupportedException(displayPath)
				: CreateException(errno, displayPath);

		private static bool IsLocked(int dirfd)
		{
			const ulong immutable = 0x10; // STATX_ATTR_IMMUTABLE
			return TryGetMountInfo(dirfd, string.Empty, AtEmptyPath, out var info) && (info.Attributes & immutable) != 0;
		}

		/// <summary>Creates a link with exactly the given target bytes (without the terminating NUL).</summary>
		public static void SymlinkAt(ReadOnlySpan<byte> target, int dirfd, string name, string displayPath, int? injectedError = null)
		{
			if (injectedError is { } injected)
				throw CreateLinkException(injected, dirfd, displayPath);

			var terminated = new byte[target.Length + 1];
			target.CopyTo(terminated);
			fixed (byte* pointer = terminated)
			{
				if (symlinkat(pointer, dirfd, name) != 0)
					throw CreateLinkException(Marshal.GetLastPInvokeError(), dirfd, displayPath);
			}
		}

		/// <summary>
		/// Closes a written file and reports a failure. Network file systems can report only here that data did not arrive
		/// (server full, quota, connection lost), and disposing the stream would hide it.
		/// </summary>
		public static void CloseWritten(FileStream stream, int? injectedError, string displayPath)
		{
			var handle = stream.SafeFileHandle;
			var fd = (int)handle.DangerousGetHandle();
			handle.SetHandleAsInvalid();
			var errno = close(fd) == 0 ? 0 : Marshal.GetLastPInvokeError();
			errno = injectedError ?? errno;

			// The descriptor is gone after EINTR as well
			if (errno is not (0 or EINTR))
				throw CreateException(errno, displayPath);
		}

		/// <summary>
		/// Waits until the drive has stored an item that was just given its name: its content and properties, and the entry in its folder.
		/// Without the second step a power cut or an unplugged drive can leave the old name, and on FAT an empty file or nothing at all.
		/// </summary>
		public static void SyncEntryAt(int dirfd, string name, string displayPath, int? injectedError = null)
		{
			// A link has no content of its own, and a file without read permission cannot be opened: for both the folder has to do
			var fd = OpenAt(dirfd, name, NonBlockingFlags | ONofollow, out var errno);
			if (fd >= 0)
				SyncAndClose(fd, displayPath, injectedError);
			else if (!IsNotFollowedError(errno) && errno is not (1 or 13)) // EPERM / EACCES
				throw CreateException(errno, displayPath);

			fd = OpenAt(dirfd, ".", ReadOnlyFlags | ODirectory, out errno);
			if (fd >= 0)
				SyncAndClose(fd, displayPath, injectedError);
			else if (errno is not (1 or 13)) // A folder that may be written to but not listed
				throw CreateException(errno, displayPath);
		}

		/// <summary>
		/// Stores the entries of a folder and of the folders above it on the same drive, as far as they can be opened. FAT does not do
		/// that along with an item, so an item in a folder that was only just created would be lost together with the folder.
		/// </summary>
		public static void SyncFolderAndParents(int dirfd)
		{
			var fd = OpenAt(dirfd, ".", ReadOnlyFlags | ODirectory, out _);
			while (fd >= 0 && TryStat(fd, out var current))
			{
				_ = fsync(fd);
				var parent = OpenAt(fd, "..", ReadOnlyFlags | ODirectory, out _);
				close(fd);
				fd = parent;
				if (fd >= 0 && (!TryStat(fd, out var above) || SameEntry(current, above) || above.DevMajor != current.DevMajor || above.DevMinor != current.DevMinor))
					break;
			}
			if (fd >= 0)
				close(fd);
		}

		private static void SyncAndClose(int fd, string displayPath, int? injectedError)
		{
			int errno;
			do
			{
				errno = fsync(fd) == 0 ? 0 : Marshal.GetLastPInvokeError();
			}
			while (errno == EINTR);
			close(fd);
			errno = injectedError ?? errno;

			// Some network file systems cannot do this for folders. A drive that became read-only (EROFS) did lose something.
			if (errno is not (0 or EINVAL or ENOSYS or EOPNOTSUPP) && !(s_isMacOS && errno is (45 or 78 or 102)))
				throw CreateException(errno, displayPath);
		}

		/// <summary>Waits until everything written to the file system of an open directory is stored (Linux only).</summary>
		public static void SyncFileSystem(int dirfd, string displayPath, int? injectedError = null)
		{
			using var folder = DirectoryHandle.OpenChild(dirfd, ".", displayPath);
			SyncFileSystemOf(folder, displayPath, injectedError);
		}

		/// <summary>
		/// The same for a folder that was opened for reading. The system also reports what it could not store before this call, but only
		/// since the folder was opened.
		/// </summary>
		public static void SyncFileSystemOf(DirectoryHandle folder, string displayPath, int? injectedError = null)
		{
			int errno;
			do
			{
				errno = syncfs(folder.Descriptor) == 0 ? 0 : Marshal.GetLastPInvokeError();
			}
			while (errno == EINTR);
			errno = injectedError ?? errno;
			if (errno is not (0 or EINVAL or ENOSYS or EOPNOTSUPP))
				throw CreateException(errno, displayPath);
		}

		public static FileStream OpenFileAt(int dirfd, string name, string displayPath, bool create)
		{
			var flags = NonBlockingFlags | ONofollow | (create ? 1 | OCreate | OExclusive : 0); // O_WRONLY | O_CREAT | O_EXCL
			var fd = openat(dirfd, name, flags, 0x180); // 0600
			if (fd < 0)
				throw CreateException(Marshal.GetLastPInvokeError(), displayPath);

			// openat is variadic, so on Apple arm64 the mode argument is not delivered and the file is
			// created with an arbitrary mode; apply it explicitly through the descriptor.
			if (create && s_isMacOS && fchmod(fd, 0x180) != 0)
			{
				var errno = Marshal.GetLastPInvokeError();
				close(fd);
				throw CreateException(errno, displayPath);
			}

			var handle = new SafeFileHandle(fd, true);
			try
			{
				// A descriptor this call created with O_CREAT|O_EXCL is a regular file by construction; only
				// opened entries can still be directories, links or special files and need the check.
				if (!create && (!TryStat(fd, out var stat) || !stat.IsRegularFile))
					throw new IOException($"'{displayPath}' is not a regular file.");
				return new FileStream(handle, create ? FileAccess.Write : FileAccess.Read, 1, false);
			}
			catch
			{
				handle.Dispose();
				throw;
			}
		}

		public static void SetMetadata(int fd, PosixStat stat, string displayPath)
		{
			ChangeModeOfDescriptor(fd, false, stat.Mode & (stat.IsDirectory ? 0x3FFu : 0x1FFu), displayPath);
			if (!SetModifiedTime(fd, stat))
				throw CreateException(Marshal.GetLastPInvokeError(), displayPath);
		}

		private static bool SetModifiedTime(int fd, PosixStat stat)
		{
			long* times = stackalloc long[4] { 0, 0x3FFFFFFE, stat.ModifiedSeconds, stat.ModifiedNanoseconds }; // UTIME_OMIT for atime
			return futimens(fd, times) == 0;
		}

		/// <summary>
		/// <see cref="SetMetadata"/> for a file this process has just created. FAT and similar drives assign every file to a fixed owner;
		/// when that is someone else, only the drive's own options decide about access, and the refusal must not fail the copy.
		/// </summary>
		public static void SetMetadataOfNewFile(int fd, PosixStat stat, string displayPath)
		{
			try
			{
				SetMetadata(fd, stat, displayPath);
			}
			catch (UnauthorizedAccessException) when (TryStat(fd, out var created) && created.OwnerUserId != EffectiveUserId())
			{
				_ = SetModifiedTime(fd, stat);
			}
			catch (IOException ex) when (ex.HResult is EINVAL or ENOSYS or EOPNOTSUPP)
			{
				// Shares opened through GVfs keep no permissions
				_ = SetModifiedTime(fd, stat);
			}
		}

		// Fast-copy primitives (Linux). Failures only pick the next stage of the copy chain (reflink, copy_file_range,
		// managed loop), so these return errno instead of throwing. macOS short-circuits both stages to "unsupported"
		// (FICLONE's request code is Linux-only and Darwin's variadic ioctl cannot be invoked through a fixed
		// signature; copy_file_range does not exist on Darwin), so macOS copies keep the managed loop.

		private const int FicloneRequest = 0x40049409; // _IOW(0x94, 9, int): clone the whole source file.
		private const long CopyFileRangeMaxCount = 0x7ffff000; // Per-call limit from copy_file_range(2).
		private const int EINVAL = 22;
		private const int ENOSYS = 38;
		private const int EOPNOTSUPP = 95;

		/// <summary>Whole-file reflink clone (ioctl FICLONE). False with errno on failure; the destination is left unchanged.</summary>
		public static bool TryCloneFile(int sourceFd, int destinationFd, int? injectedError, out int errno)
		{
			if (injectedError is { } error)
			{
				errno = error;
				return false;
			}

			if (s_isMacOS)
			{
				errno = EOPNOTSUPP;
				return false;
			}

			errno = ioctl(destinationFd, FicloneRequest, sourceFd) == 0 ? 0 : Marshal.GetLastPInvokeError();
			return errno == 0;
		}

		/// <summary>
		/// One in-kernel chunk copy (copy_file_range) at explicit offsets. Returns -1 with errno on failure,
		/// 0 at the end of the source, otherwise the bytes copied (short copies are possible and expected).
		/// </summary>
		public static unsafe long TryCopyFileRange(int sourceFd, ref long sourceOffset, int destinationFd, ref long destinationOffset, long count, int? injectedError, out int errno)
		{
			if (injectedError is { } error)
			{
				errno = error;
				return -1;
			}

			if (s_isMacOS)
			{
				errno = ENOSYS;
				return -1;
			}

			try
			{
				var source = sourceOffset;
				var destination = destinationOffset;
				var copied = (long)copy_file_range(sourceFd, &source, destinationFd, &destination, (nuint)Math.Min(count, CopyFileRangeMaxCount), 0);
				if (copied < 0)
				{
					errno = Marshal.GetLastPInvokeError();
					return -1;
				}

				sourceOffset = source;
				destinationOffset = destination;
				errno = 0;
				return copied;
			}
			catch (EntryPointNotFoundException)
			{
				errno = ENOSYS; // libc without the symbol (glibc < 2.28): the managed loop takes over.
				return -1;
			}
		}

		[LibraryImport("libc", EntryPoint = "fsync", SetLastError = true)]
		private static partial int fsync(int fd);

		[LibraryImport("libc", EntryPoint = "syncfs", SetLastError = true)]
		private static partial int syncfs(int fd);

		[LibraryImport("libc", SetLastError = true)]
		private static partial int ioctl(int fd, ulong request, int arg);

		// ssize_t: pointer-sized signed, like readlinkat in PosixNative.cs.
		[LibraryImport("libc", SetLastError = true)]
		private static unsafe partial nint copy_file_range(int fdIn, long* offsetIn, int fdOut, long* offsetOut, nuint count, uint flags);

		[LibraryImport("libc", EntryPoint = "linkat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
		private static partial int linkat(int sourceFd, string source, int destinationFd, string destination, int flags);

		[LibraryImport("libc", EntryPoint = "renameat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
		private static partial int renameat(int sourceFd, string source, int destinationFd, string destination);

		[LibraryImport("libc", EntryPoint = "renameat2", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
		private static partial int renameat2(int sourceFd, string source, int destinationFd, string destination, uint flags);

		[LibraryImport("libc", EntryPoint = "mkdirat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
		private static partial int mkdirat(int dirfd, string name, uint mode);

		[LibraryImport("libc", EntryPoint = "symlinkat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
		private static partial int symlinkat(string target, int dirfd, string name);

		[LibraryImport("libc", EntryPoint = "symlinkat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
		private static partial int symlinkat(byte* target, int dirfd, string name);

		[LibraryImport("libc", EntryPoint = "futimens", SetLastError = true)]
		private static partial int futimens(int fd, long* times);
	}
}
