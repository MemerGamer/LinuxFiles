// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Files.Platform.Posix.Watching
{
	/// <summary>
	/// Hands the changes of one watched folder to a callback in bursts. The first change opens a short window, and everything
	/// that arrives inside it is applied together. Only one burst is applied at a time: changes that arrive meanwhile wait for
	/// the next one and never interrupt it, because a drained burst exists nowhere else. Thread-safe.
	/// </summary>
	public sealed class FolderChangeQueue : IDisposable
	{
		private readonly Lock _lock = new();
		private readonly FolderChangeBatch _batch;
		private readonly TimeSpan _window;
		private readonly Func<FolderChangeSnapshot, CancellationToken, Task> _apply;
		private readonly Action<Exception> _onError;
		private readonly CancellationTokenSource _cts = new();
		private readonly CancellationToken _token;
		private bool _isRunning;
		private bool _isDisposed;

		/// <param name="window">How long a burst is collected before it is applied.</param>
		/// <param name="apply">Applies a burst; its token is cancelled when the queue is disposed.</param>
		/// <param name="onError">Called when applying a burst failed. Later bursts are still applied.</param>
		public FolderChangeQueue(
			TimeSpan window,
			Func<FolderChangeSnapshot, CancellationToken, Task> apply,
			Action<Exception> onError,
			int overflowThreshold = FolderChangeBatch.DefaultOverflowThreshold)
		{
			_window = window;
			_apply = apply;
			_onError = onError;
			_batch = new FolderChangeBatch(overflowThreshold);
			_token = _cts.Token;
		}

		/// <inheritdoc cref="FolderChangeBatch.Add"/>
		public void Add(string path)
			=> Enqueue(() => _batch.Add(path));

		/// <inheritdoc cref="FolderChangeBatch.AddRange"/>
		public void AddRange(IReadOnlyCollection<string> paths)
			=> Enqueue(() => _batch.AddRange(paths));

		/// <inheritdoc cref="FolderChangeBatch.AddRename"/>
		public void AddRename(string oldPath, string newPath)
			=> Enqueue(() => _batch.AddRename(oldPath, newPath));

		/// <inheritdoc cref="FolderChangeBatch.RequestFullRefresh"/>
		public void RequestFullRefresh()
			=> Enqueue(_batch.RequestFullRefresh);

		/// <summary>
		/// Drops the waiting changes and cancels the burst being applied.
		/// </summary>
		public void Dispose()
		{
			lock (_lock)
			{
				if (_isDisposed)
					return;

				_isDisposed = true;
			}

			_cts.Cancel();
			_cts.Dispose();
		}

		private void Enqueue(Action record)
		{
			lock (_lock)
			{
				if (_isDisposed)
					return;

				record();

				if (_isRunning || _batch.IsEmpty)
					return;

				_isRunning = true;
			}

			_ = Task.Run(RunAsync);
		}

		private async Task RunAsync()
		{
			while (true)
			{
				try
				{
					await Task.Delay(_window, _token).ConfigureAwait(false);
					await _apply(_batch.Drain(), _token).ConfigureAwait(false);
				}
				catch (OperationCanceledException) when (_token.IsCancellationRequested)
				{
					return;
				}
				catch (Exception ex)
				{
					_onError(ex);
				}

				lock (_lock)
				{
					if (_isDisposed || _batch.IsEmpty)
					{
						_isRunning = false;
						return;
					}
				}
			}
		}
	}
}
