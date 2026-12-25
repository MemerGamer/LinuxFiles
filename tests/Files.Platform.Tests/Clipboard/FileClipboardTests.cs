// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Utils.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Linq;
using Windows.ApplicationModel.DataTransfer;

namespace Files.Platform.Tests.Clipboard
{
	[TestClass]
	[DoNotParallelize]
	public sealed class FileClipboardTests
	{
		[TestMethod]
		public void ClearCut_CutItemsStillThere_ForgetsThem()
		{
			FileClipboard.Set(["/a", "/b"], DataPackageOperation.Move);

			FileClipboard.ClearCut(["/a", "/b"]);

			Assert.IsFalse(FileClipboard.HasItems);
		}

		[TestMethod]
		[DataRow("/other", DataPackageOperation.Move)]
		[DataRow("/other", DataPackageOperation.Copy)]
		[DataRow("/a", DataPackageOperation.Copy)]
		public void ClearCut_SomethingElseSince_KeepsIt(string path, DataPackageOperation operation)
		{
			FileClipboard.Set(["/a"], DataPackageOperation.Move);
			var moved = FileClipboard.Items;
			FileClipboard.Set([path], operation);

			FileClipboard.ClearCut(moved);

			Assert.AreEqual(path, FileClipboard.Items.Single());
			Assert.AreEqual(operation, FileClipboard.Operation);
		}
	}
}
