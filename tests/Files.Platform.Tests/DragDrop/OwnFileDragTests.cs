// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Controls.DragDrop;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.DragDrop
{
	[TestClass]
	public sealed class OwnFileDragTests
	{
		private static readonly string[] OwnItems = ["/home/u/a.txt", "/home/u/b.txt"];

		[TestMethod]
		public void DropOfRunningDrag_GetsItsItems()
		{
			var drag = new OwnFileDrag();
			Assert.AreSame(OwnItems, drag.ItemsForDrop(new object(), OwnItems));
		}

		[TestMethod]
		public void DropOfOwnDrag_KeepsItsItemsAfterTheDragEnded()
		{
			// The drop handlers go on after the drag source returned
			var drag = new OwnFileDrag();
			var drop = new object();
			Assert.AreSame(OwnItems, drag.ItemsForDrop(drop, OwnItems));
			Assert.AreSame(OwnItems, drag.ItemsForDrop(drop, null));
		}

		[TestMethod]
		public void DropFromAnotherProgram_AfterOwnDragEnded_GetsNoOwnItems()
		{
			// The unsafe case: the files of the previous drag must never be moved or copied by a drop that has another source
			var drag = new OwnFileDrag();
			Assert.AreSame(OwnItems, drag.ItemsForDrop(new object(), OwnItems));
			Assert.IsNull(drag.ItemsForDrop(new object(), null));
		}

		[TestMethod]
		public void DropFromAnotherProgram_TakingOverTheDragData_GetsNoOwnItems()
		{
			// Another program took the drag data over, so the host reports no running drag
			var drag = new OwnFileDrag();
			var own = new object();
			Assert.AreSame(OwnItems, drag.ItemsForDrop(own, OwnItems));
			Assert.IsNull(drag.ItemsForDrop(new object(), null));
			Assert.AreSame(OwnItems, drag.ItemsForDrop(own, null));
		}

		[TestMethod]
		public void SecondDrag_GetsItsOwnItems()
		{
			var drag = new OwnFileDrag();
			string[] next = ["/home/u/c.txt"];
			var first = new object();
			var second = new object();
			Assert.AreSame(OwnItems, drag.ItemsForDrop(first, OwnItems));
			Assert.AreSame(next, drag.ItemsForDrop(second, next));
			Assert.AreSame(OwnItems, drag.ItemsForDrop(first, null));
		}
	}
}
