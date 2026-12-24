// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Utils.StatusCenter;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Files.Platform.Tests.StatusCenter
{
	[TestClass]
	public sealed class CloseGuardTests
	{
		private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
		private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

		private readonly PendingOperations _operations = new();
		private readonly List<(CloseQuestion Question, TaskCompletionSource<bool> Answer)> _asked = [];
		private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly List<IReadOnlyList<string>> _told = [];
		private readonly TaskCompletionSource _read = new();
		private readonly ManualTime _time = new();
		private readonly CloseGuard _guard;
		private int _closeCount;

		public CloseGuardTests()
			=> _guard = new CloseGuard(_operations, AskAsync, Patience, _time, folders =>
			{
				_told.Add(folders);
				return _read.Task;
			});

		private sealed class ManualTime : TimeProvider
		{
			public long Now { get; set; }
			public override long TimestampFrequency => TimeSpan.TicksPerSecond;
			public override long GetTimestamp() => Now;
		}

		private async Task<bool> AskAsync(CloseQuestion question, CancellationToken pointless)
		{
			var answer = new TaskCompletionSource<bool>();
			using var registration = pointless.Register(() => answer.TrySetResult(false));
			_asked.Add((question, answer));
			return await answer.Task;
		}

		// What the window does: it asks for permission again when it is told to close
		private void Close()
		{
			if (!_guard.CanClose(Close))
				return;

			_closeCount++;
			_closed.TrySetResult();
		}

		[TestMethod]
		public void NothingRunning_ClosesWithoutAsking()
		{
			_operations.Begin().Dispose();

			Close();

			Assert.AreEqual(1, _closeCount);
			Assert.IsEmpty(_asked);
		}

		[TestMethod]
		public void KeepWorking_LeavesTheOperationAloneAndAsksAgainNextTime()
		{
			using var copy = _operations.Begin();

			Close();
			Close(); // An impatient second click does not ask twice
			Assert.HasCount(1, _asked);
			Assert.AreEqual(CloseQuestion.StopOperations, _asked[0].Question);
			_asked[0].Answer.SetResult(false);

			Assert.AreEqual(0, _closeCount);
			Assert.IsFalse(copy.Token.IsCancellationRequested);
			Assert.IsFalse(_operations.IsStopping);

			Close();
			Assert.HasCount(2, _asked);
			Assert.AreEqual(0, _closeCount);
		}

		[TestMethod]
		public async Task Stop_CancelsEverythingAndWaitsForTheCleanup()
		{
			var copy = _operations.Begin();
			var cancelledCards = 0;
			var card = _operations.Track(() => cancelledCards++);

			Close();
			_asked[0].Answer.SetResult(true);
			Assert.IsTrue(copy.Token.IsCancellationRequested);
			Assert.AreEqual(1, cancelledCards);

			copy.Dispose();
			await Task.Delay(50);
			Assert.AreEqual(0, _closeCount, "The other operation is still cleaning up");

			card.Dispose();
			await _closed.Task.WaitAsync(Timeout);
			Assert.AreEqual(1, _closeCount);
			Assert.HasCount(1, _asked);
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task Stop_NamesIncompleteFoldersBeforeClosing(bool closesAgain)
		{
			var copy = _operations.Begin();
			Close();
			_asked[0].Answer.SetResult(true);
			_operations.AddIncompleteFolders(["/usb/album"]);
			copy.Dispose();

			for (var i = 0; i < 100 && _told.Count == 0; i++)
				await Task.Delay(20);
			Assert.HasCount(1, _told);
			Assert.AreEqual("/usb/album", _told[0][0]);
			Assert.AreEqual(0, _closeCount, "The message was not read yet");

			if (closesAgain)
				Close();
			_read.SetResult();
			await _closed.Task.WaitAsync(Timeout);
			await Task.Delay(50);
			Assert.AreEqual(1, _closeCount);
		}

		[TestMethod]
		public async Task OperationThatStartsWhileStopping_IsStoppedToo()
		{
			var first = _operations.Begin();
			Close();
			_asked[0].Answer.SetResult(true);

			var second = _operations.Begin();
			Assert.IsTrue(second.Token.IsCancellationRequested);
			first.Dispose();
			await Task.Delay(50);
			Assert.AreEqual(0, _closeCount);

			second.Dispose();
			await _closed.Task.WaitAsync(Timeout);
		}

		[TestMethod]
		public async Task OperationsEndWhileAsking_TakesTheQuestionAwayAndCloses()
		{
			var copy = _operations.Begin();
			Close();

			copy.Dispose();

			await _closed.Task.WaitAsync(Timeout);
			Assert.IsTrue(_asked[0].Answer.Task.IsCompleted);
			Assert.IsFalse(copy.Token.IsCancellationRequested);
		}

		[TestMethod]
		public async Task CleanupThatHangs_CanBeLeftBehindAfterAWhile()
		{
			using var stuck = _operations.Begin();
			Close();
			_asked[0].Answer.SetResult(true);

			Close();
			Assert.HasCount(1, _asked, "It just started to clean up");

			_time.Now += Patience.Ticks;
			Close();
			Assert.HasCount(2, _asked);
			Assert.AreEqual(CloseQuestion.StopWaiting, _asked[1].Question);
			_asked[1].Answer.SetResult(false);
			Assert.AreEqual(0, _closeCount);

			Close();
			_asked[2].Answer.SetResult(true);
			await _closed.Task.WaitAsync(Timeout);
			Assert.AreEqual(1, _closeCount);
		}

		[TestMethod]
		[DataRow(true)]
		[DataRow(false)]
		public async Task WindowThatStaysOpen_WorksAndAsksAsBefore(bool stop)
		{
			// The last tab closes, but another one was opened while the operations ended
			var tabClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			var copy = _operations.Begin();
			_guard.CanClose(() =>
			{
				_guard.StayOpen();
				tabClosed.SetResult();
			});
			if (stop)
				_asked[0].Answer.SetResult(true);
			copy.Dispose();
			await tabClosed.Task.WaitAsync(Timeout);

			using var next = _operations.Begin();
			Assert.IsFalse(_operations.IsStopping);
			Assert.IsFalse(next.Token.IsCancellationRequested);
			Close();
			Assert.AreEqual(0, _closeCount);
			Assert.HasCount(2, _asked);
			Assert.AreEqual(CloseQuestion.StopOperations, _asked[1].Question);
		}

		[TestMethod]
		public void Scope_FollowsTheTokenOfItsCaller()
		{
			using var caller = new CancellationTokenSource();
			using var scope = _operations.Begin(caller.Token);

			caller.Cancel();

			Assert.IsTrue(scope.Token.IsCancellationRequested);
			Assert.IsTrue(_operations.Any);
		}
	}
}
