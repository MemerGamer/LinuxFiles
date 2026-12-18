// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Controls.DragDrop;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Files.Platform.Tests.DragDrop
{
	[TestClass]
	public sealed class ExternalFileDropTests
	{
		private static readonly IReadOnlyList<string> Listed = ["/home/u/a.txt", "/home/u/b c.txt"];

		[TestMethod]
		[DataRow(true, true, false, true)]
		[DataRow(false, true, false, false)] // Wayland: the host delivers the data
		[DataRow(true, false, false, false)] // no file list in the drop
		[DataRow(true, true, true, false)] // the drop of an own drag takes the items of the drag
		public void ShouldReadFromSource_OnlyForAFileListFromAnotherProgramOnX11(bool x11, bool offersUriList, bool own, bool expected)
			=> Assert.AreEqual(expected, ExternalFileDrop.ShouldReadFromSource(x11, offersUriList, own));

		[TestMethod]
		public async Task ReadsOncePerDrop_ForEveryDragOverAndTheDrop()
		{
			var drop = new ExternalFileDrop();
			var session = new object();
			var reads = 0;
			Task<IReadOnlyList<string>> Read(CancellationToken _)
			{
				Interlocked.Increment(ref reads);
				return Task.FromResult(Listed);
			}

			for (var i = 0; i < 5; i++)
				CollectionAssert.AreEqual(Listed.ToArray(), (await drop.ItemsForDrop(session, Read)).ToArray());

			Assert.AreEqual(1, reads);
		}

		[TestMethod]
		public async Task NextDrop_ReadsAgain()
		{
			var drop = new ExternalFileDrop();
			var reads = 0;
			Task<IReadOnlyList<string>> Read(CancellationToken _)
			{
				Interlocked.Increment(ref reads);
				return Task.FromResult(Listed);
			}

			await drop.ItemsForDrop(new object(), Read);
			await drop.ItemsForDrop(new object(), Read);

			Assert.AreEqual(2, reads);
		}

		[TestMethod]
		public async Task SilentSource_GivesNoFilesAtTheLimit_AndTheNextDropStillWorks()
		{
			var drop = new ExternalFileDrop();
			var clock = Stopwatch.StartNew();

			// A source that never answers: the read never completes (and does not even look at its token)
			var silent = await drop.ItemsForDrop(new object(), _ => new TaskCompletionSource<IReadOnlyList<string>>().Task, TimeSpan.FromMilliseconds(200));

			Assert.AreEqual(0, silent.Count);
			Assert.IsTrue(clock.ElapsedMilliseconds < 3000, $"took {clock.ElapsedMilliseconds} ms");
			CollectionAssert.AreEqual(Listed.ToArray(), (await drop.ItemsForDrop(new object(), _ => Task.FromResult(Listed))).ToArray());
		}

		[TestMethod]
		public async Task SlowSource_IsCancelledAtTheLimit()
		{
			var drop = new ExternalFileDrop();
			var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

			var items = await drop.ItemsForDrop(new object(), ct =>
			{
				ct.Register(() => cancelled.TrySetResult(true));
				return new TaskCompletionSource<IReadOnlyList<string>>().Task;
			}, TimeSpan.FromMilliseconds(100));

			Assert.AreEqual(0, items.Count);
			Assert.IsTrue(await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5)));
		}

		[TestMethod]
		public async Task FailingRead_GivesNoFiles_AndDoesNotThrow()
		{
			var drop = new ExternalFileDrop();

			Assert.AreEqual(0, (await drop.ItemsForDrop(new object(), _ => throw new InvalidOperationException("no connection"))).Count);
			Assert.AreEqual(0, (await drop.ItemsForDrop(new object(), _ => Task.FromException<IReadOnlyList<string>>(new InvalidOperationException()))).Count);
		}
	}
}
