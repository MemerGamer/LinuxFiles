// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;

namespace Files.App.Helpers
{
	public static partial class PathNormalization
	{
		/// <summary>
		/// Brings different spellings of a path together on systems where "photos" and "Photos" are two folders. The result is still the path
		/// of the same item, unlike the upper-case form the other systems use for comparing.
		/// </summary>
		internal static string NormalizeCaseSensitivePath(string path)
		{
			if (path.StartsWith('/'))
				return Path.GetFullPath(path).TrimEnd('/');

			var trimmed = path.TrimEnd('/');
			var authority = path.IndexOf("://", StringComparison.Ordinal);
			if (authority <= 0 || authority + 3 > trimmed.Length)
				return trimmed;

			// ftp://HOST/Folder: the case of the scheme and the server does not matter, that of the folder does
			var folder = trimmed.IndexOf('/', authority + 3);
			return folder < 0 ? trimmed.ToLowerInvariant() : trimmed[..folder].ToLowerInvariant() + trimmed[folder..];
		}
	}
}
