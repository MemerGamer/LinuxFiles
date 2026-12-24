// Copyright (c) Files Community
// Licensed under the MIT License.

using System.IO;
using System.Diagnostics.CodeAnalysis;
using Windows.Storage;

namespace Files.App.Utils.Storage
{
	public sealed partial class StorageHistoryOperations : IStorageHistoryOperations
	{
		private IFilesystemHelpers? helpers;
		private IFilesystemOperations? operations;

		private readonly CancellationToken cancellationToken;

		public bool HasReplayed { get; private set; }

		public StorageHistoryOperations(IShellPage associatedInstance, CancellationToken cancellationToken)
			: this(associatedInstance.FilesystemHelpers, FilesystemOperationsFactory.Create(associatedInstance), cancellationToken)
		{
		}

		internal StorageHistoryOperations(IFilesystemHelpers helpers, IFilesystemOperations operations, CancellationToken cancellationToken)
		{
			this.cancellationToken = cancellationToken;
			this.helpers = helpers;
			this.operations = operations;
		}

		public async Task<ReturnResult> Undo(IStorageHistory history)
		{
			HasReplayed = false;
			var helpers = this.helpers ?? throw new ObjectDisposedException(nameof(StorageHistoryOperations));
			var operations = this.operations ?? throw new ObjectDisposedException(nameof(StorageHistoryOperations));
			ReturnResult returnStatus = ReturnResult.InProgress;
			HistoryProgress progress = new();

			switch (history.OperationType)
			{
				case FileOperationType.CreateNew: // Opposite: Trash created items
					if (!IsHistoryNull(history.Source))
						return await TrashAsync(helpers, history.Source, replayed => UpdateCreatedHistory(history, replayed));
					break;
				case FileOperationType.CreateLink: // Opposite: Trash created items
					var createdLinks = history.Destination;
					if (!IsHistoryNull(createdLinks))
						return await TrashCopiesAsync(helpers, createdLinks);
					break;
				case FileOperationType.Rename: // Opposite: Restore original item names
					var renamedItems = history.Destination;
					if (!IsHistoryNull(history.Source) && !IsHistoryNull(renamedItems))
					{
						UpdateHistory(history, await RenameAsync(operations, renamedItems, history.Source, progress), true);
					}
					break;
				case FileOperationType.Copy: // Opposite: Trash copied items
					var copiedItems = history.Destination;
					if (!IsHistoryNull(copiedItems))
						return await TrashCopiesAsync(helpers, copiedItems);
					break;
				case FileOperationType.Move: // Opposite: Move the items to original directory
					var movedItems = history.Destination;
					if (!IsHistoryNull(history.Source) && !IsHistoryNull(movedItems))
					{
						return await helpers.MoveItemsAsync(movedItems, history.Source.Select(item => item.Path), false, false, replayed => UpdateHistory(history, replayed, true));
					}
					break;
				case FileOperationType.Extract: // Opposite: No opposite for archive extraction
					returnStatus = ReturnResult.Success;
					Debugger.Break();
					break;
				case FileOperationType.Recycle: // Opposite: Restore recycled items
					var recycledItems = history.Destination;
					if (!IsHistoryNull(history.Source) && !IsHistoryNull(recycledItems))
					{
						returnStatus = await helpers.RestoreItemsFromTrashAsync(recycledItems, history.Source.Select(item => item.Path), false, replayed => UpdateHistory(history, replayed, true));
					}
					break;
				case FileOperationType.Restore: // Opposite: Move restored items to Recycle Bin
					var restoredItems = history.Destination;
					if (!IsHistoryNull(restoredItems))
					{
						var newHistory = await operations.DeleteItemsAsync(restoredItems, progress, false, cancellationToken);
						// We need to change the recycled item paths (since IDs are different) - for Redo() to work
						UpdateHistory(history, newHistory, true);
					}
					break;
				case FileOperationType.Delete: // Opposite: No opposite for pernament deletion
					returnStatus = ReturnResult.Success;
					break;
				case FileOperationType.Irreversible: // Stays the current operation, so that undo never reaches an older one
					await DialogDisplayHelper.ShowDialogAsync(Strings.CannotUndoTitle.GetLocalizedResource(), Strings.CannotUndoText.GetLocalizedResource());
					return ReturnResult.Cancelled;
			}

			return progress.Status ?? returnStatus;
		}

		public async Task<ReturnResult> Redo(IStorageHistory history)
		{
			HasReplayed = false;
			var helpers = this.helpers ?? throw new ObjectDisposedException(nameof(StorageHistoryOperations));
			var operations = this.operations ?? throw new ObjectDisposedException(nameof(StorageHistoryOperations));
			ReturnResult returnStatus = ReturnResult.InProgress;
			HistoryProgress progress = new();

			switch (history.OperationType)
			{
				case FileOperationType.CreateNew: // Undone items are restored from the trash; what was deleted permanently cannot be redone
					break;
				case FileOperationType.CreateLink:
					var linkDestinations = history.Destination;
					if (!IsHistoryNull(history.Source) && !IsHistoryNull(linkDestinations))
					{
						var replayed = await operations.CreateShortcutItemsAsync(history.Source,
							await linkDestinations.Select(item => item.Path).ToListAsync(), progress, cancellationToken);
						UpdateHistory(history, replayed, false);
					}
					break;
				case FileOperationType.Rename:
					var renameDestinations = history.Destination;
					if (!IsHistoryNull(history.Source) && !IsHistoryNull(renameDestinations))
					{
						UpdateHistory(history, await RenameAsync(operations, history.Source, renameDestinations, progress), false);
					}
					break;
				case FileOperationType.Copy:
					var copyDestinations = history.Destination;
					if (!IsHistoryNull(history.Source) && !IsHistoryNull(copyDestinations))
					{
						return await helpers.CopyItemsAsync(history.Source, copyDestinations.Select(item => item.Path), false, false, replayed => UpdateHistory(history, replayed, false));
					}
					break;
				case FileOperationType.Move:
					var moveDestinations = history.Destination;
					if (!IsHistoryNull(history.Source) && !IsHistoryNull(moveDestinations))
					{
						return await helpers.MoveItemsAsync(history.Source, moveDestinations.Select(item => item.Path), false, false, replayed => UpdateHistory(history, replayed, false));
					}
					break;
				case FileOperationType.Extract:
					returnStatus = ReturnResult.Success;
					Debugger.Break();
					break;
				case FileOperationType.Recycle: // Recycle PASS
					var recycleDestinations = history.Destination;
					if (!IsHistoryNull(history.Source) && !IsHistoryNull(recycleDestinations))
					{
						var newHistory = await operations.DeleteItemsAsync(history.Source, progress, false, cancellationToken);
						// We need to change the recycled item paths (since IDs are different) - for Undo() to work
						UpdateHistory(history, newHistory, false);
					}
					break;
				case FileOperationType.Restore:
					var restoreDestinations = history.Destination;
					if (!IsHistoryNull(history.Source) && !IsHistoryNull(restoreDestinations))
					{
						return await helpers.RestoreItemsFromTrashAsync(history.Source, restoreDestinations.Select(item => item.Path), false, replayed => UpdateHistory(history, replayed, false));
					}
					break;
				case FileOperationType.Delete:
					returnStatus = ReturnResult.Success;
					break;
			}

			return progress.Status ?? returnStatus;
		}

		public void Dispose()
		{
			helpers?.Dispose();
			helpers = null;

			operations?.Dispose();
			operations = null;
		}

		// The items may have been changed since they were made, so they are not deleted for good without asking
		private static Task<ReturnResult> TrashAsync(IFilesystemHelpers helpers, IEnumerable<IStorageItemWithPath> items, Action<IStorageHistory?>? historyCallback = null)
			=> helpers.DeleteItemsAsync(items, DeleteConfirmationPolicies.PermanentOnly, false, false, historyCallback);

		// Redo makes the copies again, so it does not matter whether they went to the trash or were deleted for good
		private async Task<ReturnResult> TrashCopiesAsync(IFilesystemHelpers helpers, IEnumerable<IStorageItemWithPath> copies)
		{
			var result = await TrashAsync(helpers, copies, replayed => HasReplayed = replayed is not null);
			HasReplayed |= result is ReturnResult.Success;
			return result;
		}

		// Items that could not be renamed are left out
		private async Task<IStorageHistory> RenameAsync(IFilesystemOperations operations, IList<IStorageItemWithPath> items, IList<IStorageItemWithPath> names, HistoryProgress progress)
		{
			List<IStorageItemWithPath> sources = [], destinations = [];
			foreach (var (item, name) in items.Zip(names))
			{
				var renamed = await operations.RenameAsync(item, Path.GetFileName(name.Path), NameCollisionOption.GenerateUniqueName, progress, cancellationToken);
				if (renamed?.Destination is not { Count: > 0 })
					continue;

				sources.Add(item);
				destinations.Add(renamed.Destination[0]);
			}

			return new StorageHistory(FileOperationType.Rename, sources, destinations);
		}

		// Redo brings a created item back from the trash, with everything that was written into it
		private void UpdateCreatedHistory(IStorageHistory history, IStorageHistory? replayed)
		{
			if (replayed is not { OperationType: FileOperationType.Recycle, Destination: not null })
				return;

			history.Modify(new StorageHistory(FileOperationType.Restore, replayed.Destination, replayed.Source));
			HasReplayed = true;
		}

		private void UpdateHistory(IStorageHistory history, IStorageHistory? replayed, bool reverse)
		{
			if (replayed?.Destination is null)
				return;

			// Redo replaced something, so it cannot be undone again. An undo that did can still be redone
			var irreversible = replayed.OperationType is FileOperationType.Irreversible;
			if (replayed.Source.Count == 0 && (reverse || !irreversible))
				return;

			history.Modify(new StorageHistory(irreversible && !reverse ? FileOperationType.Irreversible : history.OperationType,
				reverse ? replayed.Destination : replayed.Source,
				reverse ? replayed.Source : replayed.Destination));
			HasReplayed = true;
		}

		private sealed class HistoryProgress : IProgress<StatusCenterItemProgressModel>
		{
			private StatusCenterItemProgressModel? model;

			// The model can reach its terminal status while its last notification is throttled.
			public ReturnResult? Status => model?.Status?.ToStatus();

			public void Report(StatusCenterItemProgressModel value) => model = value;
		}

		private static bool IsHistoryNull([NotNullWhen(false)] IEnumerable<IStorageItemWithPath>? source)
			=> source is null || !source.All(HasPath);

		private static bool HasPath(IStorageItemWithPath item) => item is not null && !string.IsNullOrWhiteSpace(item.Path);
	}
}
