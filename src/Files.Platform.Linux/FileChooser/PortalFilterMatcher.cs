// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Linux.Mime;
using System;

namespace Files.Platform.Linux.FileChooser
{
	/// <summary>Decides whether a file name matches a filter of the calling app.</summary>
	public static class PortalFilterMatcher
	{
		/// <summary>
		/// Returns true when <paramref name="fileName"/> matches one rule of <paramref name="filter"/>. A filter without rules matches everything.
		/// Glob patterns are case-sensitive, as the portal specifies. <paramref name="mimeTypeOf"/> resolves the MIME type implied by the name (it may return null).
		/// </summary>
		public static bool Matches(PortalFilter? filter, string fileName, Func<string, string?>? mimeTypeOf)
		{
			if (filter is null || filter.Rules.Count == 0)
				return true;

			string? mimeType = null;
			var mimeResolved = false;
			foreach (var rule in filter.Rules)
			{
				if (!rule.IsMimeType)
				{
					if (LinuxMimeTypeService.GlobMatch(rule.Pattern, fileName))
						return true;
					continue;
				}

				if (!mimeResolved)
				{
					mimeType = mimeTypeOf?.Invoke(fileName);
					mimeResolved = true;
				}

				if (mimeType is not null && MimeMatches(rule.Pattern, mimeType))
					return true;
			}

			return false;
		}

		/// <summary>Matches a MIME type against a rule such as <c>image/png</c> or <c>image/*</c> (case-insensitive).</summary>
		public static bool MimeMatches(string pattern, string mimeType)
		{
			if (pattern.EndsWith("/*", StringComparison.Ordinal))
				return mimeType.StartsWith(pattern.AsSpan(0, pattern.Length - 1), StringComparison.OrdinalIgnoreCase);

			return string.Equals(pattern, mimeType, StringComparison.OrdinalIgnoreCase);
		}
	}
}
