// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;
using System.Threading;
using Files.Platform.Posix.Volumes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.Volumes
{
	[TestClass]
	public sealed class DriveAccessTests
	{
		private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(50);
		private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

		[TestMethod]
		public void DriveThatDoesNotAnswer_IsLeftAloneUntilItAnswers()
		{
			var key = Guid.NewGuid().ToString();
			using var answer = new ManualResetEventSlim();
			using var answered = new ManualResetEventSlim();

			Assert.IsFalse(DriveAccess.TryRunFor(key, Short, () => { answer.Wait(); answered.Set(); return 1; }, out _));

			// Not asked again while the first call hangs, and other drives are not affected
			var asked = false;
			Assert.IsFalse(DriveAccess.TryRunFor(key, Long, () => asked = true, out _));
			Assert.IsFalse(asked);
			Assert.IsTrue(DriveAccess.TryRunFor(Guid.NewGuid().ToString(), Long, () => 2, out var other));
			Assert.AreEqual(2, other);

			answer.Set();
			answered.Wait();
			var result = 0;
			Assert.IsTrue(SpinWait.SpinUntil(() => DriveAccess.TryRunFor(key, Long, () => 3, out result), Long));
			Assert.AreEqual(3, result);
		}

		[TestMethod]
		public void ErrorOfTheDrive_ReachesTheCaller()
			=> Assert.ThrowsExactly<IOException>(() => DriveAccess.TryRunFor<int>(Guid.NewGuid().ToString(), Long, () => throw new IOException(), out _));
	}
}
