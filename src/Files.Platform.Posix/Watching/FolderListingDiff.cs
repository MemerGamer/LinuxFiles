// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Files.Platform.Posix.Watching
{
	/// <summary>
	/// Compares a finished listing with the folder on disk, to find the changes made before the watcher was started.
	/// </summary>
	public static class FolderListingDiff
	{
		/// <param name="folder">The listed folder, without a trailing separator.</param>
		/// <param name="listedPaths">The paths of the listed items; items outside the folder are ignored.</param>
		/// <param name="isShown">Whether the listing shows an entry that exists on disk.</param>
		/// <remarks>Names that are not valid UTF-8 are left out: several files can decode to the same text, so they can't be told apart.</remarks>
		/// <returns>The paths that are on disk but not listed, and those listed but no longer on disk.</returns>
		public static IReadOnlyList<string> GetChangedPaths(string folder, IEnumerable<string> listedPaths, Func<FileSystemInfo, bool> isShown)
		{
			var missing = listedPaths
				.Where(path => string.Equals(Path.GetDirectoryName(path), folder, StringComparison.Ordinal) && !IsAmbiguous(Path.GetFileName(path)))
				.ToHashSet(StringComparer.Ordinal);
			var changed = new List<string>();

			foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
			{
				if (IsAmbiguous(entry.Name))
					continue;

				var path = Path.Combine(folder, entry.Name);
				if (!missing.Remove(path) && isShown(entry))
					changed.Add(path);
			}

			changed.AddRange(missing);
			return changed;
		}

		private static bool IsAmbiguous(string name) => name.Contains('\uFFFD');
	}
}
