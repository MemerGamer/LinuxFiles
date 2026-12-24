// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Files.App.Utils.StatusCenter
{
	/// <summary>
	/// The operations of this process that would be cut off if it ended now. Can be read from any thread.
	/// </summary>
	public sealed class PendingOperations
	{
		private readonly Lock gate = new();
		private readonly HashSet<PendingOperation> operations = [];
		private readonly List<string> incompleteFolders = [];
		private TaskCompletionSource? finished;

		/// <summary>Whether any operation is running.</summary>
		public bool Any
		{
			get
			{
				lock (gate)
					return operations.Count > 0;
			}
		}

		/// <summary>Whether the operations were told to stop because the app is closing. An operation that starts later is stopped too, until <see cref="Resume"/>.</summary>
		public bool IsStopping { get; private set; }

		/// <summary>Adds an operation that is cancelled with <paramref name="cancel"/>. It counts until it is disposed.</summary>
		public IDisposable Track(Action cancel)
		{
			var operation = new PendingOperation(this, cancel);
			Add(operation);
			return operation;
		}

		/// <summary>
		/// Adds an operation without a card of its own, or several that belong together, so that the pause between two of them
		/// does not count as the end. It counts until it is disposed.
		/// </summary>
		public PendingOperationScope Begin(CancellationToken cancellationToken = default)
		{
			var scope = new PendingOperationScope(CancellationTokenSource.CreateLinkedTokenSource(cancellationToken));
			scope.Registration = Track(scope.Cancel);
			return scope;
		}

		/// <summary>Cancels every operation. They still count until they have cleaned up.</summary>
		public void StopAll()
		{
			List<PendingOperation> running;
			lock (gate)
			{
				IsStopping = true;
				running = operations.ToList();
			}

			foreach (var operation in running)
				operation.Cancel();
		}

		/// <summary>Remembers folders that an operation left incomplete because the app is closing, to name them when all have stopped.</summary>
		public void AddIncompleteFolders(IEnumerable<string> folders)
		{
			lock (gate)
				incompleteFolders.AddRange(folders);
		}

		/// <summary>Returns the folders of <see cref="AddIncompleteFolders"/> and forgets them.</summary>
		public IReadOnlyList<string> TakeIncompleteFolders()
		{
			lock (gate)
			{
				var folders = incompleteFolders.ToArray();
				incompleteFolders.Clear();
				return folders;
			}
		}

		/// <summary>The app stays open: operations that start from now on run again.</summary>
		public void Resume()
		{
			lock (gate)
				IsStopping = false;
		}

		/// <summary>Completes as soon as no operation is running.</summary>
		public Task WaitAsync()
		{
			lock (gate)
			{
				if (operations.Count == 0)
					return Task.CompletedTask;

				finished ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
				return finished.Task;
			}
		}

		private void Add(PendingOperation operation)
		{
			bool stop;
			lock (gate)
			{
				operations.Add(operation);
				stop = IsStopping;
			}

			if (stop)
				operation.Cancel();
		}

		private void Remove(PendingOperation operation)
		{
			TaskCompletionSource? completed = null;
			lock (gate)
			{
				if (operations.Remove(operation) && operations.Count == 0)
					(completed, finished) = (finished, null);
			}

			completed?.TrySetResult();
		}

		private sealed class PendingOperation(PendingOperations owner, Action cancel) : IDisposable
		{
			public void Cancel() => cancel();

			public void Dispose() => owner.Remove(this);
		}
	}

	/// <summary>A running operation that is not shown as a card, see <see cref="PendingOperations.Begin"/>.</summary>
	public sealed class PendingOperationScope(CancellationTokenSource cancellation) : IDisposable
	{
		internal IDisposable? Registration { get; set; }

		public CancellationToken Token { get; } = cancellation.Token;

		internal void Cancel()
		{
			try
			{
				cancellation.Cancel();
			}
			catch (ObjectDisposedException)
			{
				// It ended in the meantime
			}
		}

		public void Dispose()
		{
			Registration?.Dispose();
			cancellation.Dispose();
		}
	}
}
