// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.Navigation
{
	[TestClass]
	public sealed class CaseSensitivePathTests
	{
		[TestMethod]
		[DataRow("/home/Me/Photos/", "/home/Me/Photos")]
		[DataRow("/home/Me//Photos/../Music", "/home/Me/Music")]
		[DataRow("/", "")]
		[DataRow("/a/100%25 #1?/x", "/a/100%25 #1?/x")]
		[DataRow("Home", "Home")]
		[DataRow("ftp://SERVER/Folder/", "ftp://server/Folder")]
		[DataRow("SMB://Server", "smb://server")]
		[DataRow("network:///", "network:")]
		public void Normalize_KeepsThePathOfTheSameItem(string path, string expected)
			=> Assert.AreEqual(expected, PathNormalization.NormalizeCaseSensitivePath(path));

		[TestMethod]
		public void Normalize_KeepsFoldersThatDifferInCaseApart()
			=> Assert.AreNotEqual(PathNormalization.NormalizeCaseSensitivePath("/data/photos"), PathNormalization.NormalizeCaseSensitivePath("/data/Photos"));
	}
}
