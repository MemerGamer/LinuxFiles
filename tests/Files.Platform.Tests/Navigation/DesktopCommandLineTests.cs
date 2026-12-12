// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Storage;
using Files.App.Utils.CommandLine;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.Navigation
{
	[TestClass]
	public sealed class DesktopCommandLineTests
	{
		[TestMethod]
		public void FtpAddress_IsNotResolvedAsALocalPathAndLosesItsPassword()
		{
			var options = DesktopCommandLine.Parse(["ftp://user:secret@cli.example:2121/dir"], "/work");

			Assert.AreEqual("ftp://cli.example:2121/dir", options.Paths[0]);
			Assert.IsTrue(FtpManager.Credentials.TryGetValue("ftp://cli.example:2121", out _));
		}

		[TestMethod]
		public void FtpAddressThatCannotBeSplit_IsDropped()
			=> Assert.AreEqual(0, DesktopCommandLine.Parse(["ftp://user:se@cret@cli.example/"], "/work").Paths.Count);

		[TestMethod]
		[DataRow("sub/dir/", "/work/sub/dir")]
		[DataRow("/abs", "/abs")]
		[DataRow("file:///tmp/a%20b", "/tmp/a b")]
		public void LocalPaths_AreResolved(string argument, string expected)
			=> Assert.AreEqual(expected, DesktopCommandLine.Parse([argument], "/work").Paths[0]);
	}
}
