// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Concurrent;

namespace Files.Platform.Posix.FileOperations
{
	/// <summary>
	/// Diagnostic seams that let tests observe, or interfere between, steps of an operation. Not used in production.
	/// </summary>
	public sealed class PosixFileOperationsHooks
	{
		/// <summary>Returns an errno to simulate a rename failure, or null to invoke libc. Names are fd-relative.</summary>
		public Func<string, string, bool, int?>? RenameError { get; init; }

		/// <summary>Overrides the search for a drive mounted in a folder that is to be deleted or moved item by item; null means there is none.</summary>
		public Func<string, string?>? MountInside { get; init; }

		/// <summary>Overrides whether the destination is on a server. Receives the canonical destination folder.</summary>
		public Func<string, bool>? IsServer { get; init; }

		internal ConcurrentDictionary<ulong, long> UnsupportedRenameMounts { get; } = new();

		/// <summary>Overrides the mount identity used by the rename compatibility cache; null disables caching.</summary>
		public Func<ulong?>? RenameMountId { get; init; }

		/// <summary>Overrides the monotonic clock used to expire rename compatibility cache entries.</summary>
		public Func<long>? RenameCacheTimeMilliseconds { get; init; }

		/// <summary>Returns an errno to simulate a fallback hardlink failure, or null to invoke libc.</summary>
		public Func<string, string, int?>? LinkError { get; init; }

		/// <summary>Returns an errno to simulate a reflink (FICLONE) failure, or null to invoke ioctl.</summary>
		public Func<string, int?>? CloneError { get; init; }

		/// <summary>Returns an errno to simulate a copy_file_range failure, or null to invoke libc.</summary>
		public Func<string, int?>? CopyFileRangeError { get; init; }

		/// <summary>Returns an errno to simulate a failure reported when the finished copy is closed, or null. Receives the source path.</summary>
		public Func<string, int?>? CloseError { get; init; }

		/// <summary>Returns an errno to simulate that the drive could not store a published item for good, or null. Receives the destination path.</summary>
		public Func<string, int?>? SyncError { get; init; }

		/// <summary>Overrides whether the destination of a copy is on a removable drive. Receives the canonical destination folder.</summary>
		public Func<string, bool>? IsOnRemovableDrive { get; init; }

		/// <summary>Invoked before a removable drive is asked to store everything that was copied to it. Receives the destination folder.</summary>
		public Action<string>? BeforeDriveSync { get; init; }

		/// <summary>Returns true to simulate that the group or access list of a moved item could not be carried over. Receives the source path.</summary>
		public Func<string, bool>? AccessCopyFails { get; init; }

		/// <summary>Returns an errno to simulate that a symbolic link cannot be created, or null to invoke libc. Receives the destination path.</summary>
		public Func<string, int?>? SymlinkError { get; init; }

		/// <summary>Overrides the owner of an image that is about to be replaced by a turned one.</summary>
		public Func<uint>? SourceOwner { get; init; }

		/// <summary>Returns true to simulate that a temporary file cannot be removed, as when its server is gone. Receives its path.</summary>
		public Func<string, bool>? TemporaryStays { get; init; }

		/// <summary>Returns an errno to simulate fallback source removal or rollback failure, or null to invoke libc.</summary>
		public Func<string, int?>? RenameUnlinkError { get; init; }

		/// <summary>Invoked right after the temporary file of a copy was created, before any data is written.</summary>
		public Action<string>? TemporaryFileCreated { get; init; }

		/// <summary>Invoked right after a destination folder was created, before its content is copied.</summary>
		public Action<string>? DirectoryCreated { get; init; }

		/// <summary>Invoked after a source file or folder was classified and right before it is opened for copying.</summary>
		public Action<string>? BeforeOpenSource { get; init; }

		/// <summary>Invoked after both parents are opened and conflicts resolved, before a move acts.</summary>
		public Action<string, string>? BeforeMoveEntry { get; init; }

		/// <summary>Invoked after an entry was classified and right before it is deleted or descended into.</summary>
		public Action<string>? BeforeDeleteEntry { get; init; }

		/// <summary>Invoked after move source verification, before the final quarantine checks and rename.</summary>
		public Action<string>? AfterMoveSourceVerified { get; init; }

		/// <summary>Invoked after an atomic quarantine rename, before verification and deletion.</summary>
		public Action<string, string>? MoveSourceQuarantined { get; init; }

		/// <summary>Invoked before the final held-fd and entry checks immediately preceding move source unlink.</summary>
		public Action<string, string>? BeforeMoveSourceUnlink { get; init; }
	}
}
