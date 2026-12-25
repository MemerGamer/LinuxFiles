// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Abstractions.FileOperations;
using Files.App.Utils.FileTags;
using Files.Platform.Abstractions.Trash;
using Microsoft.Extensions.Logging;
using System.IO;
using Windows.Storage;

namespace Files.App.Utils.Storage
{
	/// <summary>
	/// <see cref="IFilesystemOperations"/> backed by the Linux platform services
	/// (<see cref="IFileOperationsService"/> and <see cref="ITrashService"/>).
	/// </summary>
	public sealed class DesktopFilesystemOperations : IFilesystemOperations
	{
		private readonly IFileOperationsService _fileOperations;

		private readonly ITrashService _trash;

		private readonly IShellPage? _associatedInstance;

		public DesktopFilesystemOperations(IShellPage? associatedInstance)
			: this(Ioc.Default.GetRequiredService<IFileOperationsService>(), Ioc.Default.GetRequiredService<ITrashService>(), associatedInstance)
		{
		}

		internal DesktopFilesystemOperations(IFileOperationsService fileOperations, ITrashService trash, IShellPage? associatedInstance = null)
		{
			_fileOperations = fileOperations;
			_trash = trash;
			_associatedInstance = associatedInstance;
		}

		/// <summary>Synchronous <see cref="IProgress{T}"/> that feeds <see cref="FileOperationProgress"/> into a status center model.</summary>
		private sealed class ProgressAdapter(StatusCenterItemProgressModel model, long baseItems, long baseBytes) : IProgress<FileOperationProgress>
		{
			private long _lastItems;

			public long Items { get; private set; }

			public long Bytes { get; private set; }

			public void Report(FileOperationProgress value)
			{
				model.ItemsCount = baseItems + value.ItemsTotal;
				model.TotalSize = baseBytes + value.BytesTotal;
				model.EnumerationCompleted = true;
				model.IsFinishing = value.IsFinishing;
				if (value.CurrentItem is { } name)
					model.FileName = Path.GetFileName(name);
				model.SetProcessedSize(baseBytes + value.BytesProcessed);
				var delta = value.ItemsProcessed - _lastItems;
				if (delta > 0)
					model.AddProcessedItemsCount(delta);
				_lastItems = value.ItemsProcessed;
				Items = value.ItemsTotal;
				Bytes = value.BytesTotal;
				model.Report();
			}
		}

		private static FileSystemStatusCode ToStatusCode(FileOperationErrorKind? kind)
			=> kind switch
			{
				FileOperationErrorKind.NotFound => FileSystemStatusCode.NotFound,
				FileOperationErrorKind.AccessDenied => FileSystemStatusCode.Unauthorized,
				FileOperationErrorKind.NameTooLong => FileSystemStatusCode.NameTooLong,
				FileOperationErrorKind.InUse => FileSystemStatusCode.InUse,
				FileOperationErrorKind.AlreadyExists => FileSystemStatusCode.AlreadyExists,
				FileOperationErrorKind.TypeMismatch => FileSystemStatusCode.NotAFolder,
				_ => FileSystemStatusCode.Generic,
			};

		private static async Task ShowErrorAsync(FileOperationErrorKind? kind, string? path = null, bool deleting = false)
		{
			if (FileOperationErrorText.Get(kind) is not { } text)
			{
				App.Logger.LogWarning("File operation failed ({Kind}) for {Path}", kind, LogPathHelper.RedactPath(path ?? string.Empty));
				return;
			}

			var title = kind switch
			{
				FileOperationErrorKind.NotFound => Strings.FileNotFoundDialogTitle.GetLocalizedResource(),
				FileOperationErrorKind.AlreadyExists => Strings.ItemAlreadyExistsDialogTitle.GetLocalizedResource(),
				FileOperationErrorKind.AccessDenied => Strings.AccessDenied.GetLocalizedResource(),
				_ => Strings.ErrorDialogThisActionCannotBeDone.GetLocalizedResource(),
			};
			if (kind is FileOperationErrorKind.AccessDenied)
				text = deleting ? Strings.AccessDeniedDeleteDialogText.GetLocalizedResource() : Strings.AccessDeniedCreateDialogText.GetLocalizedResource();
			if (kind is FileOperationErrorKind.OldFileRenamed && path is not null)
				text = $"{text}\n\n{Path.GetFileName(path)}";
			await DialogDisplayHelper.ShowDialogAsync(title, text);
		}

		private static Task ShowRestoreFailedAsync(IReadOnlyList<TrashOperationResult> failures, IEnumerable<TrashItem> items)
			=> DialogDisplayHelper.ShowDialogAsync(Strings.FailedToRestore.GetLocalizedResource(), FileOperationErrorText.ForRestore(failures, items));

		/// <summary>Says why a copy or move failed, and names what it left at the destination.</summary>
		private static async Task ShowTransferErrorAsync(FileOperationItemResult failure, IReadOnlyList<string> copies, IReadOnlyList<string> incomplete)
		{
			if (copies.Count == 0 && incomplete.Count == 0)
			{
				await ShowErrorAsync(failure.ErrorKind, failure.ErrorPath ?? failure.Source);
				return;
			}

			var reason = failure switch
			{
				{ ErrorKind: FileOperationErrorKind.AccessDenied, CopiedTo: not null } => Strings.AccessDeniedDeleteDialogText.GetLocalizedResource(),
				_ => FileOperationErrorText.Get(failure.ErrorKind),
			};
			await DialogDisplayHelper.ShowDialogAsync(Strings.IncompleteFoldersTitle.GetLocalizedResource(), FileOperationErrorText.ForTransfer(reason, copies, incomplete));
		}

		private static async Task ShowIncompleteFoldersAsync(IReadOnlyList<string> folders)
		{
			// While the app closes, they are named together when all operations have stopped
			var operations = Ioc.Default.GetRequiredService<StatusCenterViewModel>().PendingOperations;
			if (operations.IsStopping)
				operations.AddIncompleteFolders(folders);
			else
				await DynamicDialogFactory.ShowFor_IncompleteFolders(folders);
		}

		// The trash does not take these items, usually folders on another file system. Keeping them is the default.
		private static async Task<bool> ConfirmPermanentDeletionAsync(IReadOnlyList<string> paths)
		{
			var names = ItemNameList.Format([.. paths.Select(path => Path.GetFileName(path))], count => Strings.AndMoreItems.GetLocalizedFormatResource(count));
			return await DialogDisplayHelper.ConfirmLossAsync(
				Strings.TrashUnavailableTitle.GetLocalizedResource(),
				$"{Strings.TrashUnavailableText.GetLocalizedResource()}\n\n{names}",
				Strings.KeepItems.GetLocalizedResource(),
				Strings.DeletePermanently.GetLocalizedResource());
		}

		// Maps the resolution the user already chose in the conflict dialog onto the service's per-conflict resolver.
		private static FileOperationOptions OptionsFor(FileNameConflictResolveOptionType collision, IProgress<FileOperationProgress>? progress)
		{
			Func<FileConflict, ValueTask<ConflictResolution>>? resolver = null;
			if (collision != FileNameConflictResolveOptionType.None)
			{
				var action = collision switch
				{
					FileNameConflictResolveOptionType.ReplaceExisting => ConflictAction.Overwrite,
					FileNameConflictResolveOptionType.Skip => ConflictAction.Skip,
					_ => ConflictAction.KeepBoth,
				};
				resolver = _ => ValueTask.FromResult(new ConflictResolution(action, true));
			}

			return new FileOperationOptions { Progress = progress, ConflictResolver = resolver, PathChanged = FileTagsHelper.UpdatePath };
		}

		/// <summary>What a move across drives has moved so far. A folder that is complete stands for everything in it.</summary>
		private sealed class MovedItems
		{
			private readonly List<(string Source, string Destination)> _items = [];

			public void Add(string source, string? destination)
			{
				// Merged into an existing folder, so only the items in it can be moved back
				if (destination is null)
					return;

				// The items of a folder come right before the folder itself
				var inside = source + "/";
				var count = _items.Count;
				while (count > 0 && _items[count - 1].Source.StartsWith(inside, StringComparison.Ordinal))
					count--;
				_items.RemoveRange(count, _items.Count - count);
				_items.Add((source, destination));
			}

			public IEnumerable<(string Source, string Destination)> Inside(HashSet<string> folders)
				=> folders.Count == 0 ? [] : _items.Where(item =>
				{
					for (var path = item.Source; path is not null; path = Path.GetDirectoryName(path))
					{
						if (folders.Contains(path))
							return true;
					}
					return false;
				});
		}

		private static IStorageItemWithPath FromResult(string path, FilesystemItemType type)
			=> new StorableWithPath(path, type);

		// The view has to show the change itself: the folder watcher finds these items gone from the listing already, and does nothing
		private async Task RemoveFromViewAsync(IEnumerable<string> paths)
		{
			if (_associatedInstance is null)
				return;

			try
			{
				await _associatedInstance.GetRequiredShellViewModel().RemoveFilesOrFoldersAsync([.. paths]);
			}
			catch (Exception ex)
			{
				App.Logger.LogDebug(ex, "Could not remove items from the view.");
			}
		}

		// LINUX-TODO(storage): migrate the creation result with UIFilesystemHelpers in P4-H.
		public async Task<(IStorageHistory?, IStorageItem?)> CreateAsync(IStorageItemWithPath source, IProgress<StatusCenterItemProgressModel> process, CancellationToken cancellationToken, bool asAdmin = false)
		{
			StatusCenterItemProgressModel fsProgress = new(process, true, FileSystemStatusCode.InProgress, 1);
			fsProgress.Report();

			var parent = Path.GetDirectoryName(source.Path.TrimEnd('/')) ?? "/";
			var name = Path.GetFileName(source.Path.TrimEnd('/'));

			var result = source.ItemType == FilesystemItemType.File
				? await _fileOperations.CreateFileAsync(parent, name, FileCreationCollision.GenerateUniqueName, cancellationToken)
				: await _fileOperations.CreateFolderAsync(parent, name, FileCreationCollision.GenerateUniqueName, cancellationToken);

			if (!result.Succeeded || result.ResultPath is null)
			{
				fsProgress.ReportStatus(ToStatusCode(result.ErrorKind));
				await ShowErrorAsync(result.ErrorKind, source.Path);
				return (null, null);
			}

			fsProgress.ReportStatus(FileSystemStatusCode.Success);

			var item = FromResult(result.ResultPath, source.ItemType);
			IStorageItem? storageItem = null;
			try
			{
				storageItem = source.ItemType == FilesystemItemType.File
					? await StorageFile.GetFileFromPathAsync(result.ResultPath)
					: await StorageFolder.GetFolderFromPathAsync(result.ResultPath);
			}
			catch (Exception ex)
			{
				App.Logger.LogDebug(ex, "Could not open the newly created item as a storage item.");
			}

			return (new StorageHistory(FileOperationType.CreateNew, item.CreateList(), null), storageItem);
		}

		public async Task<IStorageHistory> CreateShortcutItemsAsync(IList<IStorageItemWithPath> source, IList<string> destination, IProgress<StatusCenterItemProgressModel> progress, CancellationToken cancellationToken)
		{
			var createdSources = new List<IStorageItemWithPath>();
			var createdDestination = new List<IStorageItemWithPath>();
			FileOperationErrorKind? failure = null;

			StatusCenterItemProgressModel fsProgress = new(progress, true, FileSystemStatusCode.InProgress, source.Count);
			fsProgress.Report();

			// Shortcuts are symbolic links on Linux.
			foreach (var (src, dest) in source.Zip(destination))
			{
				if (string.IsNullOrEmpty(src.Path) || string.IsNullOrEmpty(dest))
					continue;

				try
				{
					var linkPath = dest.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? dest[..^4] : dest;
					var directory = Path.GetDirectoryName(linkPath)!;
					var placeholder = await _fileOperations.CreateFileAsync(directory, Path.GetFileName(linkPath), FileCreationCollision.GenerateUniqueName, cancellationToken);
					if (!placeholder.Succeeded || placeholder.ResultPath is null)
					{
						failure ??= placeholder.ErrorKind;
						continue;
					}

					File.Delete(placeholder.ResultPath);
					File.CreateSymbolicLink(placeholder.ResultPath, src.Path);
					createdSources.Add(src);
					createdDestination.Add(FromResult(placeholder.ResultPath, FilesystemItemType.File));
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
					App.Logger.LogWarning(ex, "Could not create a symbolic link.");
					// A file could be created there just before
					failure ??= FileOperationErrorKind.LinksNotSupported;
				}

				fsProgress.AddProcessedItemsCount(1);
				fsProgress.Report();
			}

			fsProgress.ReportStatus(createdSources.Count == source.Count ? FileSystemStatusCode.Success : FileSystemStatusCode.Generic);
			if (failure is not null)
				await ShowErrorAsync(failure);

			return new StorageHistory(FileOperationType.CreateLink, createdSources, createdDestination);
		}


		public Task<IStorageHistory?> CopyAsync(IStorageItemWithPath source, string destination, NameCollisionOption collision, IProgress<StatusCenterItemProgressModel> progress, CancellationToken cancellationToken)
			=> CopyItemsAsync(source.CreateList(), destination.CreateList(), collision.ConvertBack().CreateList(), progress, cancellationToken);


		public Task<IStorageHistory?> CopyItemsAsync(IList<IStorageItemWithPath> source, IList<string> destination, IList<FileNameConflictResolveOptionType> collisions, IProgress<StatusCenterItemProgressModel> progress, CancellationToken cancellationToken, bool asAdmin = false)
			=> TransferAsync(false, source, destination, collisions, progress, cancellationToken);


		public Task<IStorageHistory?> MoveAsync(IStorageItemWithPath source, string destination, NameCollisionOption collision, IProgress<StatusCenterItemProgressModel> progress, CancellationToken cancellationToken)
			=> MoveItemsAsync(source.CreateList(), destination.CreateList(), collision.ConvertBack().CreateList(), progress, cancellationToken);


		public Task<IStorageHistory?> MoveItemsAsync(IList<IStorageItemWithPath> source, IList<string> destination, IList<FileNameConflictResolveOptionType> collisions, IProgress<StatusCenterItemProgressModel> progress, CancellationToken cancellationToken, bool asAdmin = false)
			=> TransferAsync(true, source, destination, collisions, progress, cancellationToken);

		private async Task<IStorageHistory?> TransferAsync(
			bool move,
			IList<IStorageItemWithPath> source,
			IList<string> destination,
			IList<FileNameConflictResolveOptionType> collisions,
			IProgress<StatusCenterItemProgressModel> progress,
			CancellationToken cancellationToken)
		{
			StatusCenterItemProgressModel fsProgress = new(progress, false, FileSystemStatusCode.InProgress, source.Count) { ReportsItsEnd = true };
			fsProgress.Report();

			var entries = new List<(IStorageItemWithPath Src, string Dest, FileNameConflictResolveOptionType Collision)>();
			for (var i = 0; i < source.Count && i < destination.Count; i++)
			{
				var collision = i < collisions.Count ? collisions[i] : FileNameConflictResolveOptionType.None;
				if (collision == FileNameConflictResolveOptionType.Skip || string.IsNullOrWhiteSpace(source[i].Path))
					continue;

				// Moving an item onto itself is a no-op
				if (move && string.Equals(source[i].Path.TrimEnd('/'), destination[i].TrimEnd('/'), StringComparison.Ordinal))
					continue;

				entries.Add((source[i], destination[i], collision));
			}

			var doneSources = new List<IStorageItemWithPath>();
			var doneDestinations = new List<IStorageItemWithPath>();
			var overwritten = false;
			FileOperationItemResult? firstFailure = null;
			var cancelled = false;
			var incomplete = new List<string>();
			var copies = new List<string>();
			var restoreFailures = new List<TrashOperationResult>();
			var trashed = new Dictionary<string, TrashItem>(StringComparer.Ordinal);
			long baseItems = 0, baseBytes = 0;

			// Items leaving the trash also lose their .trashinfo, which a plain move would leave behind
			var restored = 0;
			if (move && _trash.CanRestoreToPath)
			{
				// Asked once per folder: the check looks up every trash folder, and a move can have thousands of items
				var folders = new Dictionary<string, bool>(StringComparer.Ordinal);
				bool IsInTrash(string path)
				{
					var folder = Path.GetDirectoryName(path.TrimEnd('/')) ?? "/";
					if (!folders.TryGetValue(folder, out var inTrash))
						folders[folder] = inTrash = _trash.IsUnderTrash(folder);
					return inTrash;
				}

				var leaving = await Task.Run(() => entries.Where(e => IsInTrash(e.Src.Path) && !IsInTrash(e.Dest)).ToList());
				if (leaving.Count > 0)
				{
					trashed = (await _trash.ListAsync()).ToDictionary(i => i.TrashedPath, StringComparer.Ordinal);
					foreach (var entry in leaving)
					{
						// Something inside a trashed folder has no .trashinfo of its own and is moved as usual
						if (!trashed.TryGetValue(entry.Src.Path.TrimEnd('/'), out var item))
							continue;

						entries.Remove(entry);
						if (cancellationToken.IsCancellationRequested)
						{
							cancelled = true;
							continue;
						}

						var behavior = entry.Collision switch
						{
							FileNameConflictResolveOptionType.ReplaceExisting => TrashRestoreConflictBehavior.Replace,
							FileNameConflictResolveOptionType.GenerateNewName => TrashRestoreConflictBehavior.KeepBoth,
							_ => TrashRestoreConflictBehavior.Fail,
						};

						TrashOperationResult result;
						try
						{
							result = await _trash.RestoreToAsync(item, entry.Dest, behavior, cancellationToken);
						}
						catch (OperationCanceledException)
						{
							cancelled = true;
							continue;
						}

						if (result.Succeeded && result.ResultPath is not null)
						{
							FileTagsHelper.UpdatePath(entry.Src.Path, result.ResultPath, true, result.XattrStale);
							if (entry.Collision == FileNameConflictResolveOptionType.ReplaceExisting && result.ResultPath == entry.Dest)
								overwritten = true;

							restored++;
							doneSources.Add(entry.Src);
							doneDestinations.Add(FromResult(result.ResultPath, entry.Src.ItemType));
							WarnAboutRestore([result]);
						}
						else
						{
							App.Logger.LogWarning("Moving an item out of the trash failed: {Message}", result.ErrorMessage);
							restoreFailures.Add(result);
						}

						fsProgress.AddProcessedItemsCount(1);
						fsProgress.Report();
					}
				}
			}

			// Items going to the same folder with the same conflict policy share one service call (and one progress run)
			foreach (var group in entries.GroupBy(e => (Dir: Path.GetDirectoryName(e.Dest.TrimEnd('/')) ?? "/", e.Collision)))
			{
				var batch = group.ToList();

				// The requested names, which can differ from the source names
				var names = new Dictionary<string, string>(StringComparer.Ordinal);
				foreach (var e in batch)
					names[e.Src.Path] = Path.GetFileName(e.Dest.TrimEnd('/'));

				var adapter = new ProgressAdapter(fsProgress, baseItems, baseBytes);
				var moved = new MovedItems();
				var options = OptionsFor(group.Key.Collision, adapter) with { DestinationName = path => names.GetValueOrDefault(path) };
				if (move)
				{
					options = options with
					{
						PathChanged = (source, destination, recursive, xattrStale) =>
						{
							FileTagsHelper.UpdatePath(source, destination, recursive, xattrStale);
							moved.Add(source, destination);
						},
					};
				}
				var paths = batch.Select(e => e.Src.Path).ToList();

				var results = move
					? await _fileOperations.MoveAsync(paths, group.Key.Dir, options, cancellationToken)
					: await _fileOperations.CopyAsync(paths, group.Key.Dir, options, cancellationToken);

				baseItems += adapter.Items;
				baseBytes += adapter.Bytes;

				var unfinished = new HashSet<string>(StringComparer.Ordinal);
				foreach (var result in results)
				{
					if (!result.Succeeded)
						unfinished.Add(result.Source.TrimEnd('/'));

					var entry = batch.FirstOrDefault(e => e.Src.Path == result.Source);
					if (entry.Src is null)
						continue;

					// Also when the item failed or was cancelled after that
					overwritten |= result.ReplacedFiles;

					if (result.Status == FileOperationStatus.Cancelled)
					{
						cancelled = true;
						if (result.ResultPath is not null)
						{
							incomplete.Add(result.ResultPath);
							overwritten |= entry.Collision == FileNameConflictResolveOptionType.ReplaceExisting;
						}
						continue;
					}

					if (!result.Succeeded)
					{
						if (result.Status == FileOperationStatus.Failed)
							firstFailure ??= result;
						if (result.CopiedTo is { } copy)
							copies.Add(copy);
						if (result.IncompleteFolder is { } folder)
							incomplete.Add(folder);
						// An error inside the folder: files next to it may already have been replaced
						overwritten |= entry.Collision == FileNameConflictResolveOptionType.ReplaceExisting &&
							result.ErrorKind is not FileOperationErrorKind.MountInside && result.ErrorPath is { } inside &&
							inside != entry.Src.Path && inside != entry.Dest;
						continue;
					}

					var resultPath = result.ResultPath ?? entry.Dest;

					if (entry.Collision == FileNameConflictResolveOptionType.ReplaceExisting && resultPath == entry.Dest)
						overwritten = true;

					doneSources.Add(entry.Src);
					doneDestinations.Add(FromResult(resultPath, entry.Src.ItemType));
				}

				// A folder that was moved in part: undo brings back that part
				foreach (var (itemSource, itemDestination) in moved.Inside(unfinished))
				{
					var itemType = Directory.Exists(itemDestination) ? FilesystemItemType.Directory : FilesystemItemType.File;
					doneSources.Add(FromResult(itemSource, itemType));
					doneDestinations.Add(FromResult(itemDestination, itemType));
				}
			}

			if (move)
				await RemoveFromViewAsync(doneSources.Select(source => source.Path));

			if (cancelled || cancellationToken.IsCancellationRequested)
			{
				fsProgress.ReportStatus(FileSystemStatusCode.Generic);
				if (incomplete.Count > 0)
					await ShowIncompleteFoldersAsync(incomplete);
				if (firstFailure is not null && copies.Count > 0)
					await ShowTransferErrorAsync(firstFailure, copies, []);
			}
			else if (firstFailure is not null || restoreFailures.Count > 0)
			{
				fsProgress.ReportStatus(ToStatusCode(firstFailure?.ErrorKind ?? restoreFailures[0].ErrorKind));
				if (restoreFailures.Count > 0)
					await ShowRestoreFailedAsync(restoreFailures, trashed.Values);
				if (firstFailure is not null)
					await ShowTransferErrorAsync(firstFailure, copies, incomplete);
			}
			else
			{
				fsProgress.ReportStatus(FileSystemStatusCode.Success);
			}

			// What was replaced cannot be brought back. Undoing a restore puts the items back into the trash with fresh metadata; a mix
			// cannot be undone in one step
			if (overwritten || (restored > 0 && restored != doneSources.Count))
				return new StorageHistory(FileOperationType.Irreversible, doneSources, doneDestinations);

			if (doneSources.Count == 0)
				return null;

			var type = restored > 0 ? FileOperationType.Restore : move ? FileOperationType.Move : FileOperationType.Copy;
			return new StorageHistory(type, doneSources, doneDestinations);
		}


		public Task<IStorageHistory?> DeleteAsync(IStorageItemWithPath source, IProgress<StatusCenterItemProgressModel> progress, bool permanently, CancellationToken cancellationToken)
			=> DeleteItemsAsync(source.CreateList(), progress, permanently, cancellationToken);


		public async Task<IStorageHistory?> DeleteItemsAsync(IList<IStorageItemWithPath> source, IProgress<StatusCenterItemProgressModel> progress, bool permanently, CancellationToken cancellationToken, bool asAdmin = false)
		{
			StatusCenterItemProgressModel fsProgress = new(progress, true, FileSystemStatusCode.InProgress, source.Count);
			fsProgress.Report();

			var distinct = source.Where(s => !string.IsNullOrWhiteSpace(s.Path)).DistinctBy(s => s.Path).ToList();
			var paths = distinct.Select(s => s.Path).ToList();
			permanently |= await Task.Run(() => DeleteConfirmation.IsInTrash(paths, _trash.IsUnderTrash));
			var trashedPaths = permanently ? await Task.Run(() => paths.Where(_trash.IsUnderTrash).ToHashSet(StringComparer.Ordinal)) : [];
			paths.RemoveAll(trashedPaths.Contains);

			var succeeded = new List<(IStorageItemWithPath Src, string? ResultPath)>();
			var refusedByTrash = new List<string>();
			FileOperationErrorKind? failureKind = null;
			var failed = false;

			if (!permanently)
			{
				foreach (var result in await RunCancellableAsync(() => _trash.TrashAsync(paths, cancellationToken)))
				{
					if (result.Succeeded)
					{
						var src = distinct.First(s => s.Path == result.Source);
						var trashedPath = result.Item?.TrashedPath ?? result.ResultPath;
						FileTagsHelper.UpdatePath(src.Path, trashedPath, true, result.XattrStale);
						succeeded.Add((src, trashedPath));
					}
					else
					{
						App.Logger.LogWarning("Trash failed: {Message}", result.ErrorMessage);
						if (result.TrashUnavailable)
						{
							refusedByTrash.Add(result.Source);
						}
						else
						{
							failed = true;
							failureKind ??= result.ErrorKind;
						}
					}
				}
			}

			// Deleted for good only if the user says so now; these are not part of the history, which could not bring them back
			var deletePermanently = permanently ? paths : [];
			var deletedInstead = new List<string>();
			if (refusedByTrash.Count > 0)
			{
				if (!cancellationToken.IsCancellationRequested && await ConfirmPermanentDeletionAsync(refusedByTrash))
					deletePermanently = refusedByTrash;
				else
					failed = true;
			}

			if (trashedPaths.Count > 0)
			{
				var trashItems = (await _trash.ListAsync()).Where(i => trashedPaths.Contains(i.TrashedPath)).ToList();
				// The list leaves out drives that do not answer, and items without information of their own
				if (trashItems.Count < trashedPaths.Count)
					failed = true;
				foreach (var result in await RunCancellableAsync(() => _trash.DeletePermanentlyAsync(trashItems, cancellationToken)))
				{
					var src = distinct.FirstOrDefault(s => s.Path == result.Source || s.Path == result.Item?.TrashedPath);
					if (result.Succeeded && src is not null)
					{
						FileTagsHelper.UpdatePath(src.Path, null, true, false);
						succeeded.Add((src, null));
					}
					else if (!result.Succeeded)
					{
						failed = true;
						failureKind ??= result.ErrorKind;
					}
				}
			}

			if (deletePermanently.Count > 0)
			{
				var adapter = new ProgressAdapter(fsProgress, 0, 0);
				var results = await _fileOperations.DeleteAsync(deletePermanently, new FileOperationOptions { Progress = adapter, PathChanged = FileTagsHelper.UpdatePath }, cancellationToken);
				foreach (var result in results)
				{
					if (result.Succeeded)
					{
						if (permanently)
							succeeded.Add((distinct.First(s => s.Path == result.Source), null));
						else
							deletedInstead.Add(result.Source);
					}
					else if (result.Status == FileOperationStatus.Failed)
					{
						failed = true;
						failureKind ??= result.ErrorKind;
					}
				}
			}

			await RemoveFromViewAsync(succeeded.Select(s => s.Src.Path).Concat(deletedInstead));

			if (failed)
			{
				fsProgress.ReportStatus(ToStatusCode(failureKind));
				await ShowErrorAsync(failureKind, deleting: true);
			}
			else
			{
				fsProgress.ReportStatus(cancellationToken.IsCancellationRequested ? FileSystemStatusCode.Generic : FileSystemStatusCode.Success);
			}

			if (succeeded.Count == 0)
				return null;

			if (!permanently)
			{
				return new StorageHistory(
					FileOperationType.Recycle,
					succeeded.Select(s => s.Src).ToList(),
					succeeded.Select(s => FromResult(s.ResultPath ?? string.Empty, s.Src.ItemType)).ToList());
			}

			return new StorageHistory(FileOperationType.Delete, succeeded.Select(s => s.Src).ToList(), null);
		}


		public async Task<IStorageHistory?> RenameAsync(IStorageItemWithPath source, string newName, NameCollisionOption collision, IProgress<StatusCenterItemProgressModel> progress, CancellationToken cancellationToken, bool asAdmin = false)
		{
			StatusCenterItemProgressModel fsProgress = new(progress, true, FileSystemStatusCode.InProgress);
			fsProgress.Report();

			var options = collision switch
			{
				NameCollisionOption.ReplaceExisting => OptionsFor(FileNameConflictResolveOptionType.ReplaceExisting, null),
				NameCollisionOption.GenerateUniqueName => OptionsFor(FileNameConflictResolveOptionType.GenerateNewName, null),
				_ => OptionsFor(FileNameConflictResolveOptionType.None, null),
			};

			var result = await _fileOperations.RenameAsync(source.Path, newName, options, cancellationToken);
			if (!result.Succeeded || result.ResultPath is null)
			{
				fsProgress.ReportStatus(ToStatusCode(result.ErrorKind));
				if (result.ErrorKind == FileOperationErrorKind.NotFound)
					await DialogDisplayHelper.ShowDialogAsync(Strings.RenameErrorItemDeletedTitle.GetLocalizedResource(), Strings.RenameErrorItemDeletedText.GetLocalizedResource());
				else
					await ShowErrorAsync(result.ErrorKind, source.Path);
				return null;
			}

			fsProgress.ReportStatus(FileSystemStatusCode.Success);

			var type = collision == NameCollisionOption.ReplaceExisting ? FileOperationType.Irreversible : FileOperationType.Rename;
			return new StorageHistory(type, source, FromResult(result.ResultPath, source.ItemType));
		}



		public Task<IStorageHistory?> RestoreFromTrashAsync(IStorageItemWithPath source, string destination, IProgress<StatusCenterItemProgressModel> progress, CancellationToken cancellationToken)
			=> RestoreItemsFromTrashAsync(source.CreateList(), destination.CreateList(), progress, cancellationToken);

		public async Task<IStorageHistory?> RestoreItemsFromTrashAsync(IList<IStorageItemWithPath> source, IList<string> destination, IProgress<StatusCenterItemProgressModel> progress, CancellationToken cancellationToken, bool asAdmin = false)
		{
			StatusCenterItemProgressModel fsProgress = new(progress, true, FileSystemStatusCode.InProgress, source.Count);
			fsProgress.Report();

			var paths = source.Select(s => s.Path).ToHashSet();
			var items = (await _trash.ListAsync()).Where(i => paths.Contains(i.TrashedPath)).ToList();

			// Where each item should go, when that is not where it came from
			var elsewhere = new Dictionary<string, string>(StringComparer.Ordinal);
			if (_trash.CanRestoreToPath)
			{
				foreach (var (src, dest) in source.Zip(destination))
				{
					var item = items.FirstOrDefault(i => i.TrashedPath == src.Path);
					if (item is not null && !string.IsNullOrEmpty(dest) && !string.Equals(dest.TrimEnd('/'), item.OriginalPath.TrimEnd('/'), StringComparison.Ordinal))
						elsewhere[item.TrashedPath] = dest;
				}
			}

			var results = new List<TrashOperationResult>();
			var cancelled = false;
			try
			{
				results.AddRange(await _trash.RestoreAsync(items.Where(i => !elsewhere.ContainsKey(i.TrashedPath)).ToList(), TrashRestoreConflictBehavior.KeepBoth, cancellationToken));
				foreach (var item in items.Where(i => elsewhere.ContainsKey(i.TrashedPath)))
					results.Add(await _trash.RestoreToAsync(item, elsewhere[item.TrashedPath], TrashRestoreConflictBehavior.KeepBoth, cancellationToken));
			}
			catch (OperationCanceledException)
			{
				// What was already restored is still recorded below
				cancelled = true;
			}

			var movedSources = new List<IStorageItemWithPath>();
			var movedDestinations = new List<IStorageItemWithPath>();
			foreach (var result in results.Where(r => r.Succeeded))
			{
				var src = source.FirstOrDefault(s => s.Path == result.Source || s.Path == result.Item?.TrashedPath);
				if (src is null)
					continue;

				FileTagsHelper.UpdatePath(src.Path, result.ResultPath ?? result.Item?.OriginalPath, true, result.XattrStale);
				movedSources.Add(src);
				movedDestinations.Add(FromResult(result.ResultPath ?? result.Item?.OriginalPath ?? string.Empty, src.ItemType));
			}

			WarnAboutRestore(results);

			// The trash also stops without an exception, after the first item
			cancelled |= cancellationToken.IsCancellationRequested && results.Count < items.Count;

			// The list leaves out drives that do not answer, and items without information of their own
			var listed = items.Select(i => i.TrashedPath).ToHashSet(StringComparer.Ordinal);
			var failures = results.Where(r => !r.Succeeded)
				.Concat(paths.Where(path => !listed.Contains(path)).Select(path => TrashOperationResult.Failure(path, "The item is not listed in the trash.")))
				.ToList();
			foreach (var failure in failures)
				App.Logger.LogWarning("Trash restore failed: {Message}", failure.ErrorMessage);

			fsProgress.ReportStatus(!cancelled && failures.Count == 0 && movedSources.Count > 0 ? FileSystemStatusCode.Success : FileSystemStatusCode.Generic);
			if (!cancelled && failures.Count > 0)
				await ShowRestoreFailedAsync(failures, items);

			return movedSources.Count == 0 ? null : new StorageHistory(FileOperationType.Restore, movedSources, movedDestinations);
		}

		// The trash throws when it is cancelled before the first item is done. An exception that leaves an operation ends the app.
		private static async Task<IReadOnlyList<TrashOperationResult>> RunCancellableAsync(Func<Task<IReadOnlyList<TrashOperationResult>>> operation)
		{
			try
			{
				return await operation();
			}
			catch (OperationCanceledException)
			{
				return [];
			}
		}

		// A successful restore can still report that something was left behind in the trash
		private static void WarnAboutRestore(IReadOnlyList<TrashOperationResult> results)
		{
			var warned = results.Where(r => r.Succeeded && !string.IsNullOrEmpty(r.ErrorMessage)).ToList();
			if (warned.Count == 0)
				return;

			App.Logger.LogWarning("Trash restore completed with {Count} cleanup warning(s): {Message}", warned.Count, warned[0].ErrorMessage);
			StatusCenterHelper.AddCard_RestoreWarning(warned.Select(r => r.ResultPath ?? r.Item?.OriginalPath).OfType<string>());
		}

		public void Dispose()
		{
		}
	}
}
