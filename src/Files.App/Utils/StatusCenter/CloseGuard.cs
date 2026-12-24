// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Files.App.Utils.StatusCenter
{
	/// <summary>What the user is asked when the app should close while operations are running.</summary>
	public enum CloseQuestion
	{
		/// <summary>Whether to stop the running operations and close.</summary>
		StopOperations,

		/// <summary>Whether to close although the stopped operations have not finished cleaning up.</summary>
		StopWaiting,
	}

	/// <summary>
	/// Keeps the app open while file operations are running, until the user chose to stop them and they have cleaned up.
	/// Used from the UI thread.
	/// </summary>
	/// <param name="operations">The operations that end with the app.</param>
	/// <param name="ask">
	/// Asks the user. Returns true only when the user chose to stop the operations, or to stop waiting for them. The token is
	/// cancelled when the question has become pointless because the operations have ended; the question then has to go away.
	/// </param>
	/// <param name="patience">How long the operations may take to stop before a further request to close asks <see cref="CloseQuestion.StopWaiting"/>.</param>
	/// <param name="tellIncomplete">Tells the user which folders the stopped operations left incomplete, before the app closes.</param>
	public sealed class CloseGuard(PendingOperations operations, Func<CloseQuestion, CancellationToken, Task<bool>> ask, TimeSpan patience, TimeProvider? timeProvider = null, Func<IReadOnlyList<string>, Task>? tellIncomplete = null)
	{
		private readonly TimeProvider time = timeProvider ?? TimeProvider.System;
		private bool isAsking;
		private bool isTelling;
		private bool mayClose;
		private long? stoppingSince;

		/// <summary>
		/// Whether the app may close right now. If not, the user is asked, and <paramref name="close"/> is called later when the
		/// answer allows it; it has to ask again and gets true then.
		/// </summary>
		public bool CanClose(Action close)
		{
			// Closing again is an answer to the message about incomplete folders
			if (isTelling)
				mayClose = true;

			if (mayClose || !operations.Any)
				return true;

			if (isAsking)
				return false;

			if (stoppingSince is null)
				_ = AskToStopAsync(close);
			else if (time.GetElapsedTime(stoppingSince.Value) >= patience)
				_ = AskToStopWaitingAsync(close);

			return false;
		}

		/// <summary>
		/// Has to be called when <c>close</c> did not end the app after all. Without it, everything started later would be stopped at
		/// once, and the next request to close would not ask.
		/// </summary>
		public void StayOpen()
		{
			mayClose = false;
			stoppingSince = null;
			operations.Resume();
		}

		private async Task AskToStopAsync(Action close)
		{
			var (confirmed, finished) = await AskAsync(CloseQuestion.StopOperations);
			if (!confirmed && !finished)
				return;

			if (operations.Any)
			{
				if (!confirmed)
				{
					// Something new started when the last operation ended; it was not part of the question
					CanClose(close);
					return;
				}

				stoppingSince = time.GetTimestamp();
				operations.StopAll();
				await operations.WaitAsync();
				await TellIncompleteAsync();
			}

			Close(close);
		}

		private async Task TellIncompleteAsync()
		{
			var folders = operations.TakeIncompleteFolders();
			if (folders.Count == 0 || mayClose || tellIncomplete is null)
				return;

			isTelling = true;
			try
			{
				await tellIncomplete(folders);
			}
			finally
			{
				isTelling = false;
			}
		}

		private async Task AskToStopWaitingAsync(Action close)
		{
			// Once the operations have ended, the wait that is still running closes the app
			var (confirmed, _) = await AskAsync(CloseQuestion.StopWaiting);
			if (confirmed)
				Close(close);
		}

		private async Task<(bool Confirmed, bool Finished)> AskAsync(CloseQuestion question)
		{
			isAsking = true;
			try
			{
				using var pointless = new CancellationTokenSource();
				var finished = operations.WaitAsync();
				var answer = ask(question, pointless.Token);
				if (await Task.WhenAny(answer, finished) != finished || answer.IsCompleted)
					return (await answer, false);

				pointless.Cancel();
				return (await answer, true);
			}
			finally
			{
				isAsking = false;
			}
		}

		private void Close(Action close)
		{
			if (mayClose)
				return;

			mayClose = true;
			close();
		}
	}
}
