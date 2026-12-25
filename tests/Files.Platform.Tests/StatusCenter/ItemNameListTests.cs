// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Linq;

namespace Files.Platform.Tests.StatusCenter
{
	[TestClass]
	public sealed class ItemNameListTests
	{
		[TestMethod]
		[DataRow(1, 1, null)]
		[DataRow(9, 9, null)]
		[DataRow(10, 9, "+2")]
		[DataRow(500, 9, "+492")]
		public void Format_ListsTheFirstNamesAndCountsTheRest(int count, int lines, string? last)
		{
			var result = ItemNameList.Format([.. Enumerable.Range(1, count).Select(i => $"file {i}")], more => $"+{more}").Split('\n');

			Assert.HasCount(lines, result);
			Assert.AreEqual("file 1", result[0]);
			Assert.AreEqual(last ?? $"file {count}", result[^1]);
		}

		[TestMethod]
		public void Format_KeepsEachNameOnOneShortLine()
		{
			var result = ItemNameList.Format(["a\nb", new string('x', 79) + "\U0001F600y"], _ => "");

			Assert.AreEqual("a\uFFFDb\n" + new string('x', 79) + "\u2026", result);
		}

		[TestMethod]
		public void Format_KeepsTheEndOfALongPath()
		{
			var end = new string('x', 70) + "/photo.jpg";

			var result = ItemNameList.Format(["/home/" + end[1..], "/\U0001F600" + end[1..]], _ => "");

			Assert.AreEqual($"\u2026/{end[1..]}\n\u2026{end[1..]}", result);
		}
	}
}
