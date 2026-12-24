// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.FileOperations
{
	/// <summary>The app builds every paste, drop and move destination with this method.</summary>
	[TestClass]
	public sealed class PathCombineTests
	{
		[TestMethod]
		[DataRow("/home/me", "a.txt", "/home/me/a.txt")]
		[DataRow("/home/me", @"notes\2024.txt", @"/home/me/notes\2024.txt")]
		[DataRow(@"/home/me/back\slash", "a.txt", @"/home/me/back\slash/a.txt")]
		[DataRow("ftp://host/dir", "a.txt", "ftp://host/dir/a.txt")]
		[DataRow("", "a.txt", "a.txt")]
		public void Combine_KeepsBackslashesThatBelongToTheName(string folder, string name, string expected)
			=> Assert.AreEqual(expected, PathNormalization.Combine(folder, name));
	}
}
