// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Collections.Generic;
using System.Linq;
using Files.Platform.Posix.FileOperations;

namespace Files.Platform.Posix.Volumes
{
	/// <summary>
	/// Tells whether paths are on the same drive, where Windows would compare the drive letters.
	/// </summary>
	public static class DriveComparer
	{
		/// <summary>
		/// Returns <see langword="true"/> when at least one item is on the drive of the destination.
		/// Looks only at the text of the paths and the mount table, so a network mount that doesn't answer can't block it.
		/// </summary>
		public static bool AnyOnSameDrive(IEnumerable<string> paths, string? destination)
			=> !string.IsNullOrEmpty(destination) && AnyOnSameDrive(paths, destination, MountTable.Load());

		internal static bool AnyOnSameDrive(IEnumerable<string> paths, string destination, MountTable mounts)
		{
			var drive = mounts.GetDriveKey(destination);
			return paths.Any(path => !string.IsNullOrEmpty(path) && mounts.GetDriveKey(path) == drive);
		}
	}
}
