// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;

namespace Files.App.Utils.Storage
{
	/// <summary>
	/// Compares paths the way the platform's file systems do: on Linux "data" and "Data" are two different items.
	/// </summary>
	internal static class FilePathComparison
	{
		public static StringComparison Comparison { get; } = OperatingSystem.IsLinux()
			? StringComparison.Ordinal
			: StringComparison.OrdinalIgnoreCase;

		public static bool AreSame(string? first, string? second)
			=> string.Equals(first, second, Comparison);

		/// <summary>Whether a path is the same as, or a parent of, another one. Both come without a trailing separator.</summary>
		public static bool IsSameOrAncestor(string? trimmedPath, string trimmedOtherPath)
		{
			if (string.IsNullOrEmpty(trimmedPath))
				return false;

			if (AreSame(trimmedPath, trimmedOtherPath))
				return true;

			// Match the separator too, so C:\folder isn't treated as an ancestor of C:\folder2
			return trimmedOtherPath.Length > trimmedPath.Length &&
				trimmedOtherPath.StartsWith(trimmedPath, Comparison) &&
				(trimmedOtherPath[trimmedPath.Length] == Path.DirectorySeparatorChar ||
				trimmedOtherPath[trimmedPath.Length] == Path.AltDirectorySeparatorChar);
		}
	}
}
