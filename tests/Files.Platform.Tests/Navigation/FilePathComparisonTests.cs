// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using Files.App.Utils.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.Navigation
{
	[TestClass]
	public sealed class FilePathComparisonTests
	{
		[TestMethod]
		public void OnLinuxUpperAndLowerCaseAreDifferentItems()
		{
			Assert.AreEqual(!OperatingSystem.IsLinux(), FilePathComparison.AreSame("/home/me/data", "/home/me/Data"));
			Assert.AreEqual(!OperatingSystem.IsLinux(), FilePathComparison.IsSameOrAncestor("/home/me/data", "/home/me/Data"));
			Assert.AreEqual(!OperatingSystem.IsLinux(), FilePathComparison.IsSameOrAncestor("/home/me/data", "/home/me/Data/photos"));
		}

		[TestMethod]
		[DataRow("/home/me", "/home/me", true)]
		[DataRow("/home/me", "/home/me/data/photos", true)]
		[DataRow("/home/me", "/home/me2", false)]
		[DataRow("/home/me/data", "/home/me", false)]
		[DataRow("", "/home/me", false)]
		[DataRow(null, "/home/me", false)]
		public void FindsTheItemItselfAndItsParents(string? path, string other, bool expected)
			=> Assert.AreEqual(expected, FilePathComparison.IsSameOrAncestor(path, other));
	}
}
