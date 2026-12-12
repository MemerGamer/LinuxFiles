// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Files.App.Utils.CommandLine
{
	/// <summary>
	/// Filters the paths of a FileManager1.ShowItemProperties request, which any application on the session bus can send.
	/// </summary>
	public static class PropertiesRequest
	{
		/// <summary>The most properties windows one request can open.</summary>
		public const int MaxItems = 5;

		// The sender is untrusted and each check can touch a slow mount, so a long list must not cause as many checks
		private const int MaxCheckedPaths = 4 * MaxItems;

		/// <summary>
		/// Returns the first <see cref="MaxItems"/> distinct absolute paths for which <paramref name="exists"/> is true.
		/// </summary>
		public static IReadOnlyList<string> Select(IEnumerable<string> paths, Func<string, bool> exists)
			=> paths
				.Where(path => path.StartsWith('/') && !path.Contains('\0'))
				.Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)))
				.Distinct(StringComparer.Ordinal)
				.Take(MaxCheckedPaths)
				.Where(exists)
				.Take(MaxItems)
				.ToList();
	}
}
