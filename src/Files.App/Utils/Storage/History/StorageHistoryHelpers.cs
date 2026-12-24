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
				bool keepHistory = false;
				try
				{
					ReturnResult result = await operations.Undo(App.HistoryWrapper.GetCurrentHistory());
					keepHistory = result is ReturnResult.Cancelled;
					return result;
				}
				finally
				{
					if (!keepHistory)
						App.HistoryWrapper.DecreaseIndex();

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
				try
				{
					App.HistoryWrapper.IncreaseIndex();
					ReturnResult result = await operations.Redo(App.HistoryWrapper.GetCurrentHistory());

					// Nothing was redone. Undo would otherwise act on the item that was in the way
					if (result is ReturnResult.Cancelled)
						App.HistoryWrapper.DecreaseIndex();
					return result;
				}
				finally
				{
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
