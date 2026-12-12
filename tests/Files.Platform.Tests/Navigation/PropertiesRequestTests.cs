// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Utils.CommandLine;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Linq;

namespace Files.Platform.Tests.Navigation
{
	[TestClass]
	public sealed class PropertiesRequestTests
	{
		[TestMethod]
		public void Select_DropsRelativeMissingAndDuplicatePaths()
		{
			var selected = PropertiesRequest.Select(
				["relative", "/a/b/", "/a/b", "/a/./c/../b", "/missing", "/nul\0", "/d"],
				path => path != "/missing");

			CollectionAssert.AreEqual(new[] { "/a/b", "/d" }, selected.ToArray());
		}

		[TestMethod]
		public void Select_CapsTheNumberOfWindows()
		{
			var paths = Enumerable.Range(0, 1000).Select(i => "/f" + i).ToList();

			var selected = PropertiesRequest.Select(paths, _ => true);

			CollectionAssert.AreEqual(paths.Take(PropertiesRequest.MaxItems).ToArray(), selected.ToArray());
		}

		[TestMethod]
		public void Select_CapsTheNumberOfExistenceChecks()
		{
			var checks = 0;

			var selected = PropertiesRequest.Select(Enumerable.Range(0, 1000).Select(i => "/missing" + i), _ => { checks++; return false; });

			Assert.AreEqual(0, selected.Count);
			Assert.AreEqual(4 * PropertiesRequest.MaxItems, checks);
		}
	}
}
