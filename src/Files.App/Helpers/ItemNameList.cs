// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Linq;

namespace Files.App.Helpers
{
	/// <summary>Formats the names of files for a message, one per line.</summary>
	public static class ItemNameList
	{
		private const int MaxLines = 8;
		private const int MaxNameLength = 80;

		/// <param name="more">Text for the names that are left out, given their number.</param>
		public static string Format(IReadOnlyList<string> names, Func<int, string> more)
		{
			// One line too many is not worth a line that says so
			var shown = names.Count <= MaxLines + 1 ? names.Count : MaxLines;
			var lines = names.Take(shown).Select(ToLine);
			if (shown < names.Count)
				lines = lines.Append(more(names.Count - shown));

			return string.Join('\n', lines);
		}

		// A file name may contain line breaks, which would look like further names
		private static string ToLine(string name)
		{
			var line = string.Concat(name.Select(c => char.IsControl(c) ? '\uFFFD' : c));
			if (line.Length <= MaxNameLength)
				return line;

			// The end of a path tells more than its beginning
			if (line[0] == '/')
			{
				var start = line.Length - MaxNameLength;
				return "\u2026" + line[(char.IsLowSurrogate(line[start]) ? start + 1 : start)..];
			}

			// Not between the two halves of a character
			var end = char.IsHighSurrogate(line[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength;
			return line[..end] + "\u2026";
		}
	}
}
