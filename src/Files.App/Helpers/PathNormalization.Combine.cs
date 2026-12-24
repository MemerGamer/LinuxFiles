// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;

namespace Files.App.Helpers
{
	public static partial class PathNormalization
	{
		public static string Combine(string folder, string name)
		{
			if (string.IsNullOrEmpty(folder))
				return name;

			// Handle case where name is a rooted path (e.g., "E:\")
			if (Path.IsPathRooted(name))
			{
				var root = Path.GetPathRoot(name);
				if (!string.IsNullOrEmpty(root) && name.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) == root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
					// Just use the drive letter
					name = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, ':');
			}

			// A backslash is an ordinary character in Linux names; turning it into a slash would address another folder
			return Path.Combine(folder, name);
		}
	}
}
