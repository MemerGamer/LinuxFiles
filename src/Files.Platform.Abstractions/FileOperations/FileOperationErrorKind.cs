// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.Platform.Abstractions.FileOperations
{
	/// <summary>
	/// Describes why a file operation failed for an item.
	/// </summary>
	public enum FileOperationErrorKind
	{
		/// <summary>The cause could not be classified.</summary>
		Unknown = 0,

		/// <summary>The source or a required directory does not exist.</summary>
		NotFound,

		/// <summary>The caller lacks permission.</summary>
		AccessDenied,

		/// <summary>The drive is mounted read-only, or the system made it read-only after an error.</summary>
		ReadOnlyDrive,

		/// <summary>The destination has no space left (or the quota is exhausted).</summary>
		NoSpace,

		/// <summary>The resulting name exceeds the file system limit.</summary>
		NameTooLong,

		/// <summary>The requested name is empty or contains forbidden characters.</summary>
		InvalidName,

		/// <summary>The item is busy.</summary>
		InUse,

		/// <summary>The folder is or holds a mounted drive or share, which deleting or moving the folder must not reach into.</summary>
		MountInside,

		/// <summary>The destination exists and no conflict resolver consented to replace it.</summary>
		AlreadyExists,

		/// <summary>The destination is the source itself or lies inside it.</summary>
		InvalidDestination,

		/// <summary>A file cannot replace a folder, or the other way around.</summary>
		TypeMismatch,

		/// <summary>The copied data did not match the source, so the destination was discarded.</summary>
		VerificationFailed,

		/// <summary>The drive or server did not store the whole file and gave no reason, as an FTP server that is full.</summary>
		NotStored,

		/// <summary>The server stopped answering while a file was replaced. The old file is still there, under the name in the error path.</summary>
		OldFileRenamed,

		/// <summary>FIFOs, sockets and device files are never copied.</summary>
		UnsupportedFileType,

		/// <summary>The drive or server cannot store symbolic links.</summary>
		LinksNotSupported,

		/// <summary>The file system of the destination cannot hold a file of this size, such as 4 GB on FAT32.</summary>
		FileTooLarge,

		/// <summary>The drive or server is gone, does not answer or reports errors.</summary>
		DriveUnavailable,
	}
}
