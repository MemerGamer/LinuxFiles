// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;

namespace Files.Platform.Posix.Navigation
{
	/// <summary>
	/// Reads what was typed or pasted into the address bar.
	/// </summary>
	public static class TypedPath
	{
		/// <summary>
		/// Removes the quotes that "Copy as path" puts around a path. Quotes are legal in Linux file names, so other input is kept.
		/// </summary>
		public static string Unquote(string input)
		{
			var text = input.AsSpan().Trim();
			if (text.Length <= 2 || text[0] != '"' || text[^1] != '"')
				return input;

			var inner = text[1..^1];
			return inner[0] is '/' or '~' || !inner.Contains('"') ? inner.ToString() : input;
		}

		/// <summary>
		/// Finds a folder typed without its path in the shown folder, or returns null when there is none.
		/// </summary>
		public static string? FindSubfolder(string input, string? folder)
		{
			if (input.Length == 0 || Path.IsPathRooted(input) || input.Contains('\0') || !Path.IsPathRooted(folder))
				return null;

			var path = Path.Combine(folder!, input);
			return Directory.Exists(path) ? path : null;
		}
	}
}
