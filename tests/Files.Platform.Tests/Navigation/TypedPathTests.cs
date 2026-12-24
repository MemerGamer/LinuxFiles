// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;
using Files.Platform.Posix.Navigation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.Navigation
{
	[TestClass]
	public sealed class TypedPathTests
	{
		[TestMethod]
		[DataRow("\"/home/me/My files\"", "/home/me/My files")]
		[DataRow(" \"/home/me/a\" ", "/home/me/a")]
		[DataRow("\"~/a\"", "~/a")]
		[DataRow("\"/a/say \"hi\"/b\"", "/a/say \"hi\"/b")]
		[DataRow("\"Homework\"", "Homework")]
		[DataRow("\"ftp://user@host/a\"", "ftp://user@host/a")]
		public void Unquote_RemovesTheQuotesOfACopiedPath(string input, string expected)
			=> Assert.AreEqual(expected, TypedPath.Unquote(input));

		[TestMethod]
		[DataRow("")]
		[DataRow("\"")]
		[DataRow("\"\"")]
		[DataRow("/a/\"b\"")]
		[DataRow("\"/a")]
		[DataRow("\"my app\" \"an argument\"")]
		public void Unquote_KeepsOtherInput(string input)
			=> Assert.AreEqual(input, TypedPath.Unquote(input));

		[TestMethod]
		public void FindSubfolder_FindsOnlyFoldersOfTheShownFolder()
		{
			var root = Directory.CreateTempSubdirectory("files-typed-").FullName;
			try
			{
				var homework = Directory.CreateDirectory(Path.Combine(root, "Homework")).FullName;
				var nested = Directory.CreateDirectory(Path.Combine(homework, "math")).FullName;
				File.WriteAllText(Path.Combine(root, "notes.txt"), string.Empty);

				Assert.AreEqual(homework, TypedPath.FindSubfolder("Homework", root));
				Assert.AreEqual(nested, TypedPath.FindSubfolder("Homework/math", root));
				Assert.IsNull(TypedPath.FindSubfolder("notes.txt", root));
				Assert.IsNull(TypedPath.FindSubfolder("absent", root));
				Assert.IsNull(TypedPath.FindSubfolder(string.Empty, root));
				Assert.IsNull(TypedPath.FindSubfolder(homework, root));
				Assert.IsNull(TypedPath.FindSubfolder("Homework", "Home"));
				Assert.IsNull(TypedPath.FindSubfolder("Homework", null));
			}
			finally
			{
				Directory.Delete(root, recursive: true);
			}
		}
	}
}
