// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.App.Utils.Storage
{
	public sealed partial class StorageHistoryHelpers : IDisposable
	{
		private IStorageHistoryOperations? operations;

		private static SemaphoreSlim semaphore = new SemaphoreSlim(1, 1);

		public StorageHistoryHelpers(IStorageHistoryOperations storageHistoryOperations)
			=> operations = storageHistoryOperations;

		public async Task<ReturnResult> TryUndo()
		{
			var operations = this.operations ?? throw new ObjectDisposedException(nameof(StorageHistoryHelpers));

			if (App.HistoryWrapper.CanUndo())
			{
				if (!await semaphore.WaitAsync(0))
				{
					return ReturnResult.InProgress;
				}
				var history = App.HistoryWrapper.GetCurrentHistory();
				ReturnResult? result = null;
				try
				{
					result = await operations.Undo(history);
					return result.Value;
				}
				finally
				{
					// What was not undone must not be redone: another item can have the name by then
					if (operations.HasReplayed)
						App.HistoryWrapper.MarkUndone(history);
					else if (result is not ReturnResult.Cancelled)
						App.HistoryWrapper.RemoveHistory(history);

					semaphore.Release();
				}
			}

			return ReturnResult.Cancelled;
		}

		public async Task<ReturnResult> TryRedo()
		{
			var operations = this.operations ?? throw new ObjectDisposedException(nameof(StorageHistoryHelpers));

			if (App.HistoryWrapper.CanRedo())
			{
				if (!await semaphore.WaitAsync(0))
				{
					return ReturnResult.InProgress;
				}
				App.HistoryWrapper.IncreaseIndex();
				var history = App.HistoryWrapper.GetCurrentHistory();
				try
				{
					return await operations.Redo(history);
				}
				finally
				{
					// Nothing was redone. Undo would otherwise act on an unrelated item that has the name now
					if (!operations.HasReplayed)
						App.HistoryWrapper.MarkUndone(history);

					semaphore.Release();
				}
			}

			return ReturnResult.Cancelled;
		}

		public void Dispose()
		{
			operations?.Dispose();
			operations = null;
		}
	}
}
