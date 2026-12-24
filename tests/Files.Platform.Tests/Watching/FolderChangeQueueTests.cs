// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Files.Platform.Posix.Watching;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.Watching
{
	[TestClass]
	public sealed class FolderChangeQueueTests
	{
		private static readonly TimeSpan Window = TimeSpan.FromMilliseconds(20);
		private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

		[TestMethod]
		public async Task ChangesDuringAnApplyDoNotInterruptIt()
		{
			var applied = new ConcurrentQueue<string>();
			var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			var running = 0;
			var overlapped = false;
			var cancelled = false;

			using var queue = new FolderChangeQueue(Window, async (snapshot, token) =>
			{
				overlapped |= Interlocked.Increment(ref running) != 1;
				started.TrySetResult();
				await release.Task;
				cancelled |= token.IsCancellationRequested;
				foreach (var path in snapshot.Paths)
					applied.Enqueue(path);
				Interlocked.Decrement(ref running);
				if (snapshot.Paths.Contains("/a/late"))
					second.TrySetResult();
			}, ex => Assert.Fail(ex.ToString()));

			queue.Add("/a/early");
			await started.Task.WaitAsync(Limit);
			queue.Add("/a/late");
			await Task.Delay(Window * 5);
			release.SetResult();
			await second.Task.WaitAsync(Limit);

			CollectionAssert.AreEqual(new[] { "/a/early", "/a/late" }, applied.ToArray());
			Assert.IsFalse(overlapped, "Two bursts were applied at the same time.");
			Assert.IsFalse(cancelled, "A new change cancelled the burst being applied.");
		}

		[TestMethod]
		public async Task ManyChangesFromSeveralThreadsAllArrive()
		{
			const int Threads = 4, PerThread = 1000;
			var seen = new HashSet<string>(StringComparer.Ordinal);
			var all = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

			using var queue = new FolderChangeQueue(TimeSpan.FromMilliseconds(1), async (snapshot, _) =>
			{
				await Task.Yield();
				seen.UnionWith(snapshot.Paths);
				if (seen.Count == Threads * PerThread)
					all.TrySetResult();
			}, ex => Assert.Fail(ex.ToString()), overflowThreshold: int.MaxValue);

			await Task.WhenAll(Enumerable.Range(0, Threads).Select(t => Task.Run(() =>
			{
				for (var i = 0; i < PerThread; i++)
				{
					queue.Add($"/a/{t}-{i}");
					if (i % 50 == 0)
						Thread.Sleep(1);
				}
			})));

			await all.Task.WaitAsync(Limit);
		}

		[TestMethod]
		public async Task AFailedApplyIsReportedAndLaterChangesStillArrive()
		{
			var errors = new ConcurrentQueue<Exception>();
			var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

			using var queue = new FolderChangeQueue(Window, (snapshot, _) =>
			{
				if (snapshot.Paths.Contains("/a/bad"))
					throw new IOException("bad");
				arrived.TrySetResult();
				return Task.CompletedTask;
			}, ex => { errors.Enqueue(ex); failed.TrySetResult(); });

			queue.Add("/a/bad");
			await failed.Task.WaitAsync(Limit);
			queue.Add("/a/good");
			await arrived.Task.WaitAsync(Limit);
			Assert.AreEqual(1, errors.Count);
		}

		[TestMethod]
		public async Task DisposeCancelsTheApplyAndDropsTheRest()
		{
			var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			var applies = 0;
			var errors = 0;

			var queue = new FolderChangeQueue(Window, async (_, token) =>
			{
				Interlocked.Increment(ref applies);
				started.TrySetResult();
				try { await Task.Delay(Timeout.Infinite, token); }
				finally { ended.TrySetResult(); }
			}, _ => Interlocked.Increment(ref errors));

			queue.Add("/a/x");
			await started.Task.WaitAsync(Limit);
			queue.Add("/a/y");
			queue.Dispose();
			queue.Dispose();
			queue.Add("/a/z");
			await ended.Task.WaitAsync(Limit);
			await Task.Delay(Window * 5);

			Assert.AreEqual(1, applies);
			Assert.AreEqual(0, errors);
		}

		[TestMethod]
		public void AddRange_NeverTurnsTheBurstIntoAFullRefresh()
		{
			var batch = new FolderChangeBatch(overflowThreshold: 10);
			batch.AddRange([]);
			Assert.IsTrue(batch.IsEmpty);

			batch.AddRange(Enumerable.Range(0, 100).Select(i => "/a/" + i).ToArray());
			batch.Add("/a/live");
			Assert.IsFalse(batch.IsEmpty);

			var snapshot = batch.Drain();
			Assert.IsFalse(snapshot.FullRefresh);
			Assert.AreEqual(101, snapshot.Paths.Count);
		}

		[TestMethod]
		public void ListingDiff_FindsAddedAndRemovedItemsOfTheFolderOnly()
		{
			var root = Directory.CreateTempSubdirectory("files-diff-").FullName;
			try
			{
				string At(string name) => Path.Combine(root, name);
				foreach (var name in new[] { "kept", "added", "Case", ".hidden", "filtered" })
					File.WriteAllText(At(name), string.Empty);
				File.CreateSymbolicLink(At("broken"), At("nowhere"));

				// ".shown" is listed although the rule hides it now, and it is still on disk: nothing to do
				File.WriteAllText(At(".shown"), string.Empty);
				var changed = FolderListingDiff.GetChangedPaths(
					root,
					[At("kept"), At("removed"), At("case"), At(".shown"), "/elsewhere/removed", Path.Combine(root, "sub", "deep")],
					entry => !entry.Name.StartsWith('.') && entry.Name != "filtered");

				CollectionAssert.AreEquivalent(new[] { At("added"), At("Case"), At("broken"), At("removed"), At("case") }, changed.ToArray());
			}
			finally
			{
				Directory.Delete(root, recursive: true);
			}
		}

		[TestMethod]
		public void ListingDiff_LeavesOutNamesThatDecodeToTheSameText()
		{
			var root = Directory.CreateTempSubdirectory("files-diff-").FullName;
			try
			{
				// Two names that differ only in a byte that is not valid UTF-8; .NET can't create them itself
				using (var shell = System.Diagnostics.Process.Start("sh", ["-c", "cd \"$1\" && : >\"$(printf 'bad\\376')\" && : >\"$(printf 'bad\\377')\"", "sh", root])!)
					shell.WaitForExit();
				var listed = Directory.GetFiles(root);
				if (listed.Length != 2)
					Assert.Inconclusive("The file system accepts only UTF-8 names.");

				Assert.AreEqual(listed[0], listed[1]);
				File.WriteAllText(Path.Combine(root, "added"), string.Empty);

				CollectionAssert.AreEqual(new[] { Path.Combine(root, "added") }, FolderListingDiff.GetChangedPaths(root, listed, _ => true).ToArray());
			}
			finally
			{
				// .NET can't delete the two files either
				using var shell = System.Diagnostics.Process.Start("rm", ["-rf", "--", root])!;
				shell.WaitForExit();
			}
		}

		[TestMethod]
		public void ListingDiff_ComparesTheItemsOfAFolderWithAReplacementCharacterInItsName()
		{
			var root = Directory.CreateTempSubdirectory("files-diff-\uFFFD-").FullName;
			try
			{
				File.WriteAllText(Path.Combine(root, "kept"), string.Empty);

				CollectionAssert.AreEqual(
					new[] { Path.Combine(root, "removed") },
					FolderListingDiff.GetChangedPaths(root, [Path.Combine(root, "kept"), Path.Combine(root, "removed")], _ => true).ToArray());
			}
			finally
			{
				Directory.Delete(root, recursive: true);
			}
		}
	}
}
