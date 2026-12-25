// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Linq;

namespace Files.Platform.Abstractions.Clipboard
{
	/// <summary>
	/// A list of file system paths together with the operation requested on paste.
	/// </summary>
	/// <param name="Paths">Absolute local paths.</param>
	/// <param name="Operation">Whether the paste copies or moves the files.</param>
	public sealed record ClipboardFileList(IReadOnlyList<string> Paths, ClipboardOperation Operation)
	{
		/// <summary>Whether both hold the same paths in the same order, for the same operation.</summary>
		public bool HasSameContent(ClipboardFileList? other)
			=> other is not null && Operation == other.Operation && Paths.SequenceEqual(other.Paths, StringComparer.Ordinal);
	}
}
