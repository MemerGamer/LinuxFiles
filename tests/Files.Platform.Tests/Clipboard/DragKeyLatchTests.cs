// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Linux.Clipboard;
using Files.Platform.Linux.Native;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.Clipboard
{
	[TestClass]
	public sealed class DragKeyLatchTests
	{
		private const uint Ctrl = X11Native.ControlMask;
		private const uint Shift = X11Native.ShiftMask;

		[TestMethod]
		public void KeysAreFollowedWhileTheButtonIsDown()
		{
			var latch = new DragKeyLatch();
			latch.Observe(Ctrl, buttonDown: true);
			Assert.AreEqual((int)Ctrl, latch.Mask);
			latch.Observe(Ctrl | Shift, buttonDown: true);
			Assert.AreEqual((int)(Ctrl | Shift), latch.Mask);
			latch.Observe(0, buttonDown: true);
			Assert.AreEqual(0, latch.Mask);
		}

		[TestMethod]
		public void KeysReleasedRightAfterTheButton_AreStillHeldForTheDrop()
		{
			// The drop is handled after the button went up; letting go of Ctrl a moment later must not turn a copy into a move
			var latch = new DragKeyLatch();
			latch.Observe(Ctrl, buttonDown: true);
			latch.Observe(0, buttonDown: false);
			Assert.AreEqual((int)Ctrl, latch.Mask);
		}

		[TestMethod]
		public void Reset_ForgetsTheKeysOfTheLastDrag()
		{
			var latch = new DragKeyLatch();
			latch.Observe(Shift, buttonDown: true);
			latch.Reset();
			Assert.AreEqual(0, latch.Mask);
		}
	}
}
