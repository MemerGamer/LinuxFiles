// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Files.Platform.Abstractions.Versions
{
	/// <summary>One older version of a file or folder, found in a storage snapshot.</summary>
	public sealed record PreviousVersion
	{
		/// <summary>Gets the path of the version inside the snapshot.</summary>
		public required string Path { get; init; }

		/// <summary>Gets the path of the item this is a version of.</summary>
		public required string LivePath { get; init; }

		/// <summary>Gets the folder of the snapshot that mirrors the live tree; <see cref="Path"/> is below it.</summary>
		public required string SnapshotRoot { get; init; }

		/// <summary>Gets the name the storage gave the snapshot. Untrusted text.</summary>
		public required string SnapshotName { get; init; }

		/// <summary>Gets when the snapshot was taken, when the storage records it.</summary>
		public DateTime? SnapshotTimeUtc { get; init; }

		/// <summary>Gets when the content of this version was last changed.</summary>
		public required DateTime ModifiedUtc { get; init; }

		/// <summary>Gets the size in bytes (0 for folders).</summary>
		public long Size { get; init; }

		public bool IsDirectory { get; init; }

		/// <summary>Gets whether the version can be opened without risking a write into the snapshot.</summary>
		public required bool CanOpen { get; init; }

		/// <summary>Gets whether a copy of this version can be restored next to the live item.</summary>
		public bool CanRestoreCopy { get; init; }

		/// <summary>Gets whether this version can overwrite the live item (files only).</summary>
		public bool CanReplace { get; init; }
	}

	public enum VersionRestoreMode
	{
		/// <summary>Copy the version next to the live item under a new name.</summary>
		KeepBoth,

		/// <summary>Overwrite the live file with the version.</summary>
		Replace,
	}

	/// <summary>
	/// Older versions of files and folders kept by snapshot capable storage (ZFS, Btrfs, NAS). Nothing is ever written into a snapshot.
	/// </summary>
	public interface IPreviousVersionsService
	{
		/// <summary>
		/// Lists the versions of <paramref name="path"/>, newest first. Versions of a file that look the same as the live file are left out.
		/// Returns an empty list when the storage keeps no snapshots.
		/// </summary>
		Task<IReadOnlyList<PreviousVersion>> FindAsync(string path, CancellationToken cancellationToken = default);

		/// <summary>Restores a version and returns the path written. Never call this without the user's consent.</summary>
		/// <exception cref="System.IO.IOException">The version is gone or the copy failed; the live item is unchanged by a failed replace.</exception>
		Task<string> RestoreAsync(PreviousVersion version, VersionRestoreMode mode, CancellationToken cancellationToken = default);

		/// <summary>
		/// Returns a path that is safe to open: the version itself when it is read-only, otherwise a private read-only copy of the file, so that
		/// no application can save into the snapshot. A folder that can be written to (<see cref="PreviousVersion.CanOpen"/>) is refused.
		/// </summary>
		Task<string> GetPathForOpeningAsync(PreviousVersion version, CancellationToken cancellationToken = default);
	}
}
