// Copyright (c) Files Community
// Licensed under the MIT License.

#if STORAGE_HISTORY_TESTS
using Files.Platform.Posix.FileOperations;
using Files.Platform.Linux.Trash;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.Storage;

namespace Files.App.Utils.Storage
{
	[TestClass]
	public sealed class DesktopStorageHistoryTests
	{
		private string root = null!;
		private LinuxTrashService trash = null!;
		private DesktopFilesystemOperations operations = null!;
		private HistoryTestHelpers helpers = null!;
		private StorageHistoryOperations historyOperations = null!;

		private sealed class Progress : IProgress<StatusCenterItemProgressModel>
		{
			public void Report(StatusCenterItemProgressModel value) { }
		}

		private readonly Progress progress = new();

		private static readonly StatusCenterViewModel statusCenter = new();

		[ClassInitialize]
		public static void SetupClass(TestContext _)
			=> Ioc.Default.ConfigureServices(new ServiceCollection().AddSingleton(statusCenter).BuildServiceProvider());

		[TestInitialize]
		public void Setup()
		{
			root = Path.Combine(Path.GetTempPath(), "files-history-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(Path.Combine(root, "source"));
			Directory.CreateDirectory(Path.Combine(root, "destination"));
			trash = new LinuxTrashService(new LinuxTrashOptions { DataHome = Path.Combine(root, "data") });
			operations = new DesktopFilesystemOperations(new PosixFileOperationsService(), trash);
			helpers = new HistoryTestHelpers(operations);
			historyOperations = new StorageHistoryOperations(helpers, operations, CancellationToken.None);
			App.HistoryWrapper.Dispose();
			DialogDisplayHelper.LossQuestions.Clear();
			DialogDisplayHelper.Messages.Clear();
		}

		// Both folders count as one mount, but a rename from one to the other fails, like for a Btrfs subvolume that is not mounted itself
		private sealed class SingleMount : Files.Platform.Linux.Trash.IMountResolver
		{
			public string GetMountPoint(string path) => "/";

			public IReadOnlyList<MountEntry> GetMounts() => [];
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task FolderTheTrashCannotTakeIsKeptOrDeletedAsTheUserSays(bool deletePermanently)
		{
			var folder = Path.Combine("/dev/shm", "files-history-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(folder);
			try
			{
				File.WriteAllText(Path.Combine(folder, "inside.txt"), "content");
				var file = CreateSource();
				var ownTrash = new LinuxTrashService(new LinuxTrashOptions { DataHome = Path.Combine(root, "data"), MountResolver = new SingleMount() });
				if ((await ownTrash.TrashAsync([folder]))[0].Succeeded)
					Assert.Inconclusive("A separate /dev/shm filesystem is required.");
				DialogDisplayHelper.DeletePermanently = deletePermanently;

				var history = await new DesktopFilesystemOperations(new PosixFileOperationsService(), ownTrash)
					.DeleteItemsAsync([new StorableWithPath(folder, FilesystemItemType.Directory), file], progress, false, CancellationToken.None);

				Assert.HasCount(1, DialogDisplayHelper.LossQuestions);
				StringAssert.Contains(DialogDisplayHelper.LossQuestions[0], Path.GetFileName(folder));
				Assert.AreEqual(!deletePermanently, File.Exists(Path.Combine(folder, "inside.txt")));

				// Only the file can be brought back
				RequireHistory(history, FileOperationType.Recycle, file.Path, Path.Combine(root, "data", "Trash", "files", "file.txt"));
				ownTrash.Watcher.Dispose();
			}
			finally
			{
				if (Directory.Exists(folder))
					Directory.Delete(folder, true);
			}
		}

		[TestCleanup]
		public void Cleanup()
		{
			historyOperations.Dispose();
			trash.Watcher.Dispose();
			App.HistoryWrapper.Dispose();
			Directory.Delete(root, true);
		}

		private StorableWithPath CreateSource(string name = "file.txt")
		{
			var path = Path.Combine(root, "source", name);
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllText(path, "original content");
			return new StorableWithPath(path, FilesystemItemType.File);
		}

		private string Destination(string name = "file.txt") => Path.Combine(root, "destination", name);

		private static IStorageHistory RequireHistory(IStorageHistory? history, FileOperationType type, string source, string destination)
		{
			Assert.IsNotNull(history);
			Assert.AreEqual(type, history.OperationType);
			Assert.HasCount(1, history.Source);
			Assert.AreEqual(source, history.Source[0].Path);
			Assert.IsNotNull(history.Destination);
			Assert.HasCount(1, history.Destination);
			Assert.AreEqual(destination, history.Destination[0].Path);
			Assert.IsInstanceOfType<StorableWithPath>(history.Destination[0]);
			Assert.IsNull(history.Destination[0].Storable);
			return history;
		}

		private sealed class Capture(Action<StatusCenterItemProgressModel> report) : IProgress<StatusCenterItemProgressModel>
		{
			public void Report(StatusCenterItemProgressModel value) => report(value);
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task PartlyFailedCopyOrMoveIsNotReportedAsDone(bool move)
		{
			// The drives differ, so the folder goes item by item, and the pipe cannot follow
			var folder = Path.Combine(root, "source", "album");
			Directory.CreateDirectory(folder);
			File.WriteAllText(Path.Combine(folder, "photo.jpg"), "pixels");
			Process.Start("mkfifo", Path.Combine(folder, "pipe")).WaitForExit();
			var target = Path.Combine(root, "destination", "album");
			var transfer = new DesktopFilesystemOperations(new PosixFileOperationsService((_, _) => false), trash);
			var status = ReturnResult.InProgress;
			var card = new Capture(report => status = OperationStatus.Next(status, report.Status!.Value));
			IList<IStorageItemWithPath> source = [new StorableWithPath(folder, FilesystemItemType.Directory)];
			IList<FileNameConflictResolveOptionType> collisions = [FileNameConflictResolveOptionType.GenerateNewName];

			_ = move
				? await transfer.MoveItemsAsync(source, [target], collisions, card, CancellationToken.None)
				: await transfer.CopyItemsAsync(source, [target], collisions, card, CancellationToken.None);
			// FilesystemHelpers reports this while the failure is still on its way through the message loop
			new StatusCenterItemProgressModel(card, status: FileSystemStatusCode.InProgress).ReportStatus(FileSystemStatusCode.Success);

			Assert.IsTrue(File.Exists(Path.Combine(target, "photo.jpg")));
			Assert.IsTrue(Path.Exists(Path.Combine(folder, "pipe")));
			Assert.AreEqual(ReturnResult.Failed, status);
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task DeletingAFolderWithAMountedDriveSaysWhyNot(bool permanently)
		{
			var folder = Path.Combine(root, "source", "work");
			Directory.CreateDirectory(Path.Combine(folder, "drive"));
			var ownTrash = new LinuxTrashService(new LinuxTrashOptions { DataHome = Path.Combine(root, "data"), MountResolver = new MountIn(Path.Combine(folder, "drive")) });
			var hooks = new PosixFileOperationsHooks { MountInside = path => Path.Combine(path, "drive") };
			DialogDisplayHelper.Messages.Clear();

			var history = await new DesktopFilesystemOperations(new PosixFileOperationsService(null, hooks), ownTrash)
				.DeleteAsync(new StorableWithPath(folder, FilesystemItemType.Directory), progress, permanently, CancellationToken.None);

			ownTrash.Watcher.Dispose();
			Assert.IsNull(history);
			Assert.IsTrue(Directory.Exists(Path.Combine(folder, "drive")));
			Assert.IsEmpty(DialogDisplayHelper.LossQuestions);
			CollectionAssert.AreEqual(new[] { "ErrorDialogMountInside" }, DialogDisplayHelper.Messages);
		}

		[TestMethod]
		public async Task MovingAFolderWithAMountedDriveSaysWhyNot()
		{
			var folder = Path.Combine(root, "source", "work");
			Directory.CreateDirectory(Path.Combine(folder, "drive"));
			var hooks = new PosixFileOperationsHooks { MountInside = path => Path.Combine(path, "drive") };
			DialogDisplayHelper.Messages.Clear();

			var history = await new DesktopFilesystemOperations(new PosixFileOperationsService((_, _) => false, hooks), trash)
				.MoveAsync(new StorableWithPath(folder, FilesystemItemType.Directory), Path.Combine(root, "destination", "work"), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None);

			Assert.IsNull(history);
			Assert.IsTrue(Directory.Exists(Path.Combine(folder, "drive")));
			CollectionAssert.AreEqual(new[] { "ErrorDialogMountInside" }, DialogDisplayHelper.Messages);
		}

		private sealed class MountIn(string mountPoint) : Files.Platform.Linux.Trash.IMountResolver
		{
			public string GetMountPoint(string path) => "/";

			public IReadOnlyList<MountEntry> GetMounts() => [new MountEntry(mountPoint, "ext4")];
		}

		[TestMethod]
		[DataRow(false, false)]
		[DataRow(false, true)]
		[DataRow(true, false)]
		[DataRow(true, true)]
		public async Task StoppedCopyOrMoveNamesTheIncompleteFolder(bool move, bool closing)
		{
			var folder = Path.Combine(root, "source", "album");
			Directory.CreateDirectory(folder);
			File.WriteAllText(Path.Combine(folder, "photo"), "content");
			var target = Path.Combine(root, "destination", "album");
			DynamicDialogFactory.IncompleteFolders.Clear();
			using var stop = new CancellationTokenSource();
			var hooks = new PosixFileOperationsHooks { DirectoryCreated = _ => stop.Cancel() };
			var stopped = new DesktopFilesystemOperations(new PosixFileOperationsService((_, _) => false, hooks), trash);
			var source = new StorableWithPath(folder, FilesystemItemType.Directory);

			if (closing)
				statusCenter.PendingOperations.StopAll();
			try
			{
				_ = move
					? await stopped.MoveAsync(source, target, NameCollisionOption.GenerateUniqueName, progress, stop.Token)
					: await stopped.CopyAsync(source, target, NameCollisionOption.GenerateUniqueName, progress, stop.Token);
			}
			finally
			{
				statusCenter.PendingOperations.Resume();
			}

			// While the app closes, it is named together with those of other operations
			var kept = statusCenter.PendingOperations.TakeIncompleteFolders();
			CollectionAssert.AreEqual(closing ? [] : new[] { target }, DynamicDialogFactory.IncompleteFolders);
			CollectionAssert.AreEqual(closing ? new[] { target } : [], kept.ToArray());
			Assert.IsTrue(Directory.Exists(target));
			Assert.AreEqual("content", File.ReadAllText(Path.Combine(folder, "photo")));
		}

		[TestMethod]
		[DataRow(null, false)]
		[DataRow(5, false)]
		[DataRow(null, true)]
		public async Task CopyToARemovableDriveIsNotDoneBeforeTheDriveHasStoredIt(int? syncError, bool stopped)
		{
			using var stop = new CancellationTokenSource();
			var finishing = false;
			var reported = new List<FileSystemStatusCode?>();
			var card = new Capture(report =>
			{
				finishing = report.IsFinishing;
				reported.Add(report.Status);
			});
			var hooks = new PosixFileOperationsHooks
			{
				IsOnRemovableDrive = _ => true,
				BeforeDriveSync = _ =>
				{
					Assert.IsTrue(finishing);
					CollectionAssert.DoesNotContain(reported, FileSystemStatusCode.Success);
					if (stopped)
						stop.Cancel();
				},
				SyncError = _ => syncError,
			};
			var copying = new DesktopFilesystemOperations(new PosixFileOperationsService(null, hooks), trash);
			var source = CreateSource();

			var history = await copying.CopyAsync(source, Destination(), NameCollisionOption.GenerateUniqueName, card, stop.Token);

			Assert.AreEqual(syncError is null && !stopped ? FileSystemStatusCode.Success : FileSystemStatusCode.Generic, reported[^1]);
			// A stopped copy that is there can still be undone; one the drive could not store is not offered as done
			Assert.AreEqual(syncError is null, history is not null);
			CollectionAssert.AreEqual(syncError is null ? [] : new[] { "ErrorDialogDriveUnavailable" }, DialogDisplayHelper.Messages);
			Assert.IsTrue(File.Exists(source.Path));
		}

		[TestMethod]
		public async Task UndoCopyTrashesOnlyTheCopyAndRedoCopiesAgain()
		{
			var source = CreateSource();
			var history = RequireHistory(await operations.CopyAsync(source, Destination(), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None), FileOperationType.Copy, source.Path, Destination());

			Assert.AreEqual(ReturnResult.Success, await historyOperations.Undo(history));
			Assert.AreEqual("original content", File.ReadAllText(source.Path));
			Assert.IsFalse(File.Exists(Destination()));
			AssertTrashedOrAsked(Destination());
			Assert.IsFalse(helpers.RegisteredHistory);

			Assert.AreEqual(ReturnResult.Success, await historyOperations.Redo(history));
			Assert.AreEqual("original content", File.ReadAllText(Destination()));
		}

		private void AssertTrashedOrAsked(params string[] paths)
		{
			// Asks only when the item cannot go to the trash (see DeleteConfirmation)
			Assert.AreEqual(DeleteConfirmationPolicies.PermanentOnly, helpers.LastDeleteConfirmation);
			Assert.IsFalse(helpers.LastDeletePermanently);
			CollectionAssert.AreEquivalent(paths, trash.ListAsync().GetAwaiter().GetResult().Select(item => item.OriginalPath).ToArray());
		}

		[TestMethod]
		[DataRow(FilesystemItemType.File)]
		[DataRow(FilesystemItemType.Directory)]
		public async Task UndoCreateTrashesTheItemAndRedoBringsBackWhatWasWrittenIntoIt(FilesystemItemType type)
		{
			var path = Destination("new");
			var file = type is FilesystemItemType.File ? path : Path.Combine(path, "inside.txt");
			var (history, _) = await operations.CreateAsync(new StorableWithPath(path, type), progress, CancellationToken.None);
			Assert.IsNotNull(history);
			Assert.AreEqual(FileOperationType.CreateNew, history.OperationType);
			File.WriteAllText(file, "written later");

			// The second round also checks that the history follows the new place in the trash
			for (var round = 0; round < 2; round++)
			{
				Assert.AreEqual(ReturnResult.Success, await historyOperations.Undo(history));
				Assert.IsFalse(Path.Exists(path));
				AssertTrashedOrAsked(path);

				Assert.AreEqual(ReturnResult.Success, await historyOperations.Redo(history));
				Assert.AreEqual("written later", File.ReadAllText(file));
				Assert.IsEmpty(await trash.ListAsync());
			}

			Assert.IsFalse(helpers.RegisteredHistory);
		}

		[TestMethod]
		public async Task UndoCreateLinkTrashesTheLinkAndRedoTracksTheNewLink()
		{
			var source = CreateSource();
			var history = await operations.CreateShortcutItemsAsync([source], [Destination("link")], progress, CancellationToken.None);

			Assert.AreEqual(ReturnResult.Success, await historyOperations.Undo(history));
			AssertTrashedOrAsked(Destination("link"));
			Assert.AreEqual("original content", File.ReadAllText(source.Path));

			// Something else took the name in the meantime: the next undo must not touch it
			File.WriteAllText(Destination("link"), "unrelated content");
			Assert.AreEqual(ReturnResult.Success, await historyOperations.Redo(history));
			var link = history.Destination![0].Path;
			Assert.AreNotEqual(Destination("link"), link);
			Assert.AreEqual(source.Path, File.ResolveLinkTarget(link, false)?.FullName);

			Assert.AreEqual(ReturnResult.Success, await historyOperations.Undo(history));
			Assert.AreEqual("unrelated content", File.ReadAllText(Destination("link")));
			Assert.IsFalse(Path.Exists(link));
		}

		[TestMethod]
		public async Task CopyHistoryUsesTheGeneratedDestinationWithoutDeletingTheExistingFile()
		{
			var source = CreateSource();
			File.WriteAllText(Destination(), "existing content");
			var history = await operations.CopyAsync(source, Destination(), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None);
			Assert.IsNotNull(history?.Destination);
			var copiedPath = history.Destination[0].Path;
			Assert.AreNotEqual(Destination(), copiedPath);

			Assert.AreEqual(ReturnResult.Success, await historyOperations.Undo(history));
			Assert.IsFalse(File.Exists(copiedPath));
			Assert.AreEqual("existing content", File.ReadAllText(Destination()));
			Assert.AreEqual("original content", File.ReadAllText(source.Path));
		}

		[TestMethod]
		public async Task UndoMoveRestoresTheSourceAndRedoMovesAgain()
		{
			var source = CreateSource();
			var history = RequireHistory(await operations.MoveAsync(source, Destination(), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None), FileOperationType.Move, source.Path, Destination());
			Assert.IsFalse(File.Exists(source.Path));

			Assert.AreEqual(ReturnResult.Success, await historyOperations.Undo(history));
			Assert.AreEqual("original content", File.ReadAllText(source.Path));
			Assert.IsFalse(File.Exists(Destination()));
			Assert.AreEqual(ReturnResult.Success, await historyOperations.Redo(history));
			Assert.IsFalse(File.Exists(source.Path));
			Assert.AreEqual("original content", File.ReadAllText(Destination()));
		}

		// The folder watcher skips items that an operation took out of the listing, so the operation has to update the view
		[TestMethod]
		[DataRow(true)]
		[DataRow(false)]
		public async Task UndoTakesTheItemOutOfTheOpenFolder(bool move)
		{
			var page = new ShellPage();
			operations = new DesktopFilesystemOperations(new PosixFileOperationsService(), trash, page);
			helpers = new HistoryTestHelpers(operations);
			historyOperations = new StorageHistoryOperations(helpers, operations, CancellationToken.None);
			var source = CreateSource();
			var history = move
				? await operations.MoveAsync(source, Destination(), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None)
				: await operations.CopyAsync(source, Destination(), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None);
			CollectionAssert.AreEqual(move ? new[] { source.Path } : [], page.ViewModel.RemovedFromView);
			page.ViewModel.RemovedFromView.Clear();

			Assert.AreEqual(ReturnResult.Success, await historyOperations.Undo(history!));
			CollectionAssert.AreEqual(new[] { Destination() }, page.ViewModel.RemovedFromView);
		}

		private sealed class ShellPage : IShellPage
		{
			public ShellViewModel ViewModel { get; } = new();

			public IFilesystemHelpers FilesystemHelpers => throw new NotSupportedException();

			public ShellViewModel GetRequiredShellViewModel() => ViewModel;
		}

		[TestMethod]
		public async Task UndoRenameRestoresTheNameAndReportsSuccessBeforeReturning()
		{
			var source = CreateSource();
			var renamed = Path.Combine(root, "source", "renamed.txt");
			var history = RequireHistory(await operations.RenameAsync(source, "renamed.txt", NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None), FileOperationType.Rename, source.Path, renamed);

			Assert.AreEqual(ReturnResult.Success, await historyOperations.Undo(history));
			Assert.IsFalse(File.Exists(renamed));
			Assert.AreEqual("original content", File.ReadAllText(source.Path));
			Assert.AreEqual(ReturnResult.Success, await historyOperations.Redo(history));
			Assert.IsFalse(File.Exists(source.Path));
			Assert.AreEqual("original content", File.ReadAllText(renamed));
		}

		[TestMethod]
		public async Task UndoTrashRestoresTheFileAndRedoRefreshesTheTrashIdentity()
		{
			var source = CreateSource();
			var history = await operations.DeleteAsync(source, progress, false, CancellationToken.None);
			Assert.IsNotNull(history?.Destination);
			var oldTrashPath = history.Destination[0].Path;
			RequireHistory(history, FileOperationType.Recycle, source.Path, oldTrashPath);
			Assert.IsTrue(trash.IsUnderTrash(oldTrashPath));
			App.HistoryWrapper.AddHistory(history);

			Assert.AreEqual(ReturnResult.Success, await historyOperations.Undo(history));
			Assert.AreEqual("original content", File.ReadAllText(source.Path));
			Assert.IsFalse(File.Exists(oldTrashPath));

			var other = CreateSource(Path.Combine("other", "file.txt"));
			await operations.DeleteAsync(other, progress, false, CancellationToken.None);
			Assert.AreEqual(ReturnResult.Success, await historyOperations.Redo(history));
			Assert.AreNotEqual(oldTrashPath, history.Destination[0].Path);
			Assert.AreEqual(ReturnResult.Success, await historyOperations.Undo(history));
			Assert.AreEqual("original content", File.ReadAllText(source.Path));
		}

		[TestMethod]
		public async Task RestoreHistoryCanBeUndoneAndRedoneWithANewTrashIdentity()
		{
			var source = CreateSource();
			var recycled = await operations.DeleteAsync(source, progress, false, CancellationToken.None);
			Assert.IsNotNull(recycled?.Destination);
			var history = RequireHistory(await operations.RestoreFromTrashAsync(recycled.Destination[0], source.Path, progress, CancellationToken.None), FileOperationType.Restore, recycled.Destination[0].Path, source.Path);
			App.HistoryWrapper.AddHistory(history);

			Assert.AreEqual(ReturnResult.Success, await historyOperations.Undo(history));
			Assert.AreEqual(FileOperationType.Restore, history.OperationType);
			Assert.IsFalse(File.Exists(source.Path));
			Assert.AreEqual(ReturnResult.Success, await historyOperations.Redo(history));
			Assert.AreEqual("original content", File.ReadAllText(source.Path));
		}

		[TestMethod]
		public async Task CopyRedoUpdatesTheDestinationBeforeTheNextUndo()
		{
			var source = CreateSource();
			var history = await operations.CopyAsync(source, Destination(), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None);
			Assert.IsNotNull(history);
			Assert.AreEqual(ReturnResult.Success, await historyOperations.Undo(history));
			File.WriteAllText(Destination(), "unrelated content");

			Assert.AreEqual(ReturnResult.Success, await historyOperations.Redo(history));
			Assert.IsNotNull(history.Destination);
			var copiedPath = history.Destination[0].Path;
			Assert.AreNotEqual(Destination(), copiedPath);
			Assert.AreEqual(ReturnResult.Success, await historyOperations.Undo(history));
			Assert.IsFalse(File.Exists(copiedPath));
			Assert.AreEqual("unrelated content", File.ReadAllText(Destination()));
		}

		[TestMethod]
		public async Task RenameUndoWithAnOccupiedOriginalTracksTheActualPathForRedo()
		{
			var source = CreateSource();
			var renamed = Path.Combine(root, "source", "renamed.txt");
			var history = await operations.RenameAsync(source, "renamed.txt", NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None);
			Assert.IsNotNull(history);
			File.WriteAllText(source.Path, "unrelated content");

			Assert.AreEqual(ReturnResult.Success, await historyOperations.Undo(history));
			Assert.AreNotEqual(source.Path, history.Source[0].Path);
			Assert.AreEqual(ReturnResult.Success, await historyOperations.Redo(history));
			Assert.AreEqual("original content", File.ReadAllText(renamed));
			Assert.AreEqual("unrelated content", File.ReadAllText(source.Path));
		}

		[TestMethod]
		public async Task TrashUndoWithAnOccupiedOriginalTracksTheActualPathForRedo()
		{
			var source = CreateSource();
			var history = await operations.DeleteAsync(source, progress, false, CancellationToken.None);
			Assert.IsNotNull(history);
			App.HistoryWrapper.AddHistory(history);
			File.WriteAllText(source.Path, "unrelated content");

			Assert.AreEqual(ReturnResult.Success, await historyOperations.Undo(history));
			var restoredPath = history.Source[0].Path;
			Assert.AreNotEqual(source.Path, restoredPath);
			Assert.AreEqual("original content", File.ReadAllText(restoredPath));
			Assert.AreEqual(ReturnResult.Success, await historyOperations.Redo(history));
			Assert.IsFalse(File.Exists(restoredPath));
			Assert.AreEqual("unrelated content", File.ReadAllText(source.Path));
		}

		[TestMethod]
		public async Task MoveUndoWithAnOccupiedOriginalTracksTheActualPathForRedo()
		{
			var source = CreateSource();
			var history = await operations.MoveAsync(source, Destination(), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None);
			Assert.IsNotNull(history);
			File.WriteAllText(source.Path, "unrelated content");

			Assert.AreEqual(ReturnResult.Success, await historyOperations.Undo(history));
			var restoredPath = history.Source[0].Path;
			Assert.AreNotEqual(source.Path, restoredPath);
			Assert.AreEqual(ReturnResult.Success, await historyOperations.Redo(history));
			Assert.IsFalse(File.Exists(restoredPath));
			Assert.AreEqual("original content", File.ReadAllText(Destination()));
			Assert.AreEqual("unrelated content", File.ReadAllText(source.Path));
		}

		[TestMethod]
		public async Task PermanentDeleteRecordsOnlySuccessfulSourcesAndNoDestination()
		{
			var source = CreateSource();
			var history = await operations.DeleteAsync(source, progress, true, CancellationToken.None);
			Assert.IsNotNull(history);
			Assert.AreEqual(FileOperationType.Delete, history.OperationType);
			Assert.AreEqual(source.Path, history.Source[0].Path);
			Assert.IsNull(history.Destination);
			Assert.AreEqual(ReturnResult.Success, await historyOperations.Undo(history));
			Assert.IsFalse(File.Exists(source.Path));
		}

		[TestMethod]
		[DataRow(false, false)]
		[DataRow(false, true)]
		[DataRow(true, false)]
		[DataRow(true, true)]
		public async Task DeletingATrashedAndANormalFileTogetherTreatsEachAsWhatItIs(bool trashedFirst, bool permanently)
		{
			var normal = CreateSource("normal.txt");
			var trashedSource = CreateSource("trashed.txt");
			var trashedPath = (await operations.DeleteAsync(trashedSource, progress, false, CancellationToken.None))!.Destination![0].Path;
			var trashed = new StorableWithPath(trashedPath, FilesystemItemType.File);

			await operations.DeleteItemsAsync(trashedFirst ? [trashed, normal] : [normal, trashed], progress, permanently, CancellationToken.None);

			// Permanent deletion removes both; the trash takes the normal file and leaves the other one there
			Assert.IsFalse(File.Exists(normal.Path));
			var left = (await trash.ListAsync()).Select(item => item.OriginalPath).Order().ToArray();
			CollectionAssert.AreEqual(permanently ? [] : new[] { normal.Path, trashedSource.Path }, left);
			Assert.AreEqual(left.Length, Directory.GetFiles(Path.Combine(root, "data", "Trash", "info")).Length);
		}

		[TestMethod]
		public async Task DeletingATrashedItemThatIsNotListedIsNotReportedAsDone()
		{
			// As with a drive that does not answer when the trash is listed
			var source = CreateSource();
			var trashedPath = (await operations.DeleteAsync(source, progress, false, CancellationToken.None))!.Destination![0].Path;
			File.Delete(Path.Combine(root, "data", "Trash", "info", "file.txt.trashinfo"));
			var status = new StatusProgress();

			Assert.IsNull(await operations.DeleteAsync(new StorableWithPath(trashedPath, FilesystemItemType.File), status, true, CancellationToken.None));

			Assert.IsTrue(File.Exists(trashedPath));
			Assert.AreEqual(FileSystemStatusCode.Generic, status.Last);
		}

		private sealed class StatusProgress : IProgress<StatusCenterItemProgressModel>
		{
			public FileSystemStatusCode? Last { get; private set; }

			public void Report(StatusCenterItemProgressModel value) => Last = value.Status;
		}

		[TestMethod]
		[DataRow(false, false)]
		[DataRow(true, false)]
		[DataRow(true, true)]
		public async Task CancellingADeleteReturnsInsteadOfThrowing(bool permanently, bool inTrash)
		{
			var source = CreateSource();
			if (inTrash)
				source = new StorableWithPath((await operations.DeleteAsync(source, progress, false, CancellationToken.None))!.Destination![0].Path, FilesystemItemType.File);
			using var cancellation = new CancellationTokenSource();
			cancellation.Cancel();

			Assert.IsNull(await operations.DeleteAsync(source, progress, permanently, cancellation.Token));
			Assert.IsTrue(File.Exists(source.Path));
		}

		[TestMethod]
		public async Task CancellingARestoreReturnsInsteadOfThrowing()
		{
			var source = CreateSource();
			var trashedPath = (await operations.DeleteAsync(source, progress, false, CancellationToken.None))!.Destination![0].Path;
			using var cancellation = new CancellationTokenSource();
			cancellation.Cancel();

			Assert.IsNull(await operations.RestoreFromTrashAsync(new StorableWithPath(trashedPath, FilesystemItemType.File), source.Path, progress, cancellation.Token));
			Assert.IsTrue(File.Exists(trashedPath));
		}

		[TestMethod]
		[DataRow("copy")]
		[DataRow("move")]
		[DataRow("rename")]
		[DataRow("out of the trash")]
		[DataRow("failed merge")]
		[DataRow("stopped merge")]
		public async Task UndoAfterAReplaceSaysSoAndLeavesOlderOperationsAlone(string how)
		{
			var older = CreateSource("older.txt");
			App.HistoryWrapper.AddHistory(await operations.MoveAsync(older, Destination("older.txt"), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None));

			IStorageHistory? history;
			if (how.EndsWith("merge", StringComparison.Ordinal))
			{
				var folder = Path.Combine(root, "source", "album");
				Directory.CreateDirectory(folder);
				Directory.CreateDirectory(Destination("album"));
				File.WriteAllText(Path.Combine(folder, "photo.jpg"), "new");
				File.WriteAllText(Path.Combine(Destination("album"), "photo.jpg"), "old");
				Process.Start("mkfifo", Path.Combine(folder, "pipe")).WaitForExit();
				using var stop = new CancellationTokenSource();
				var hooks = new PosixFileOperationsHooks { CloseError = _ => { if (how == "stopped merge") stop.Cancel(); return null; } };
				history = await new DesktopFilesystemOperations(new PosixFileOperationsService(null, hooks), trash)
					.CopyAsync(new StorableWithPath(folder, FilesystemItemType.Directory), Destination("album"), NameCollisionOption.ReplaceExisting, progress, stop.Token);
			}
			else
			{
				var source = CreateSource();
				File.WriteAllText(Destination(), "replaced");
				if (how == "out of the trash")
					source = new StorableWithPath((await operations.DeleteAsync(source, progress, false, CancellationToken.None))!.Destination![0].Path, FilesystemItemType.File);
				history = how switch
				{
					"copy" => await operations.CopyAsync(source, Destination(), NameCollisionOption.ReplaceExisting, progress, CancellationToken.None),
					"rename" => await operations.RenameAsync(source, "renamed.txt", NameCollisionOption.ReplaceExisting, progress, CancellationToken.None),
					_ => await operations.MoveAsync(source, Destination(), NameCollisionOption.ReplaceExisting, progress, CancellationToken.None),
				};
			}
			App.HistoryWrapper.AddHistory(history);
			DialogDisplayHelper.Messages.Clear();
			var undo = new StorageHistoryHelpers(historyOperations);

			// However often it is chosen
			Assert.AreEqual(ReturnResult.Cancelled, await undo.TryUndo());
			Assert.AreEqual(ReturnResult.Cancelled, await undo.TryUndo());

			CollectionAssert.AreEqual(new[] { "CannotUndoText", "CannotUndoText" }, DialogDisplayHelper.Messages);
			Assert.IsTrue(File.Exists(Destination("older.txt")));
			Assert.IsFalse(File.Exists(older.Path));

			// A new operation can be undone as usual, but undo still stops at the replaced item
			var later = CreateSource("later.txt");
			App.HistoryWrapper.AddHistory(await operations.CopyAsync(later, Destination("later.txt"), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None));
			Assert.AreEqual(ReturnResult.Success, await undo.TryUndo());
			Assert.IsFalse(File.Exists(Destination("later.txt")));
			Assert.AreEqual(ReturnResult.Cancelled, await undo.TryUndo());
			Assert.IsTrue(File.Exists(Destination("older.txt")));
		}

		[TestMethod]
		public async Task AReplaceThatChangedNothingLeavesUndoAsItWas()
		{
			var missing = new StorableWithPath(Path.Combine(root, "source", "missing.txt"), FilesystemItemType.File);

			Assert.IsNull(await operations.CopyAsync(missing, Destination(), NameCollisionOption.ReplaceExisting, progress, CancellationToken.None));
		}

		[TestMethod]
		public async Task RedoThatReplacesAnItemCannotBeUndone()
		{
			var source = CreateSource();
			App.HistoryWrapper.AddHistory(await operations.CopyAsync(source, Destination(), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None));
			var undo = new StorageHistoryHelpers(historyOperations);
			Assert.AreEqual(ReturnResult.Success, await undo.TryUndo());
			File.WriteAllText(Destination(), "replaced");
			helpers.Conflicts = FileNameConflictResolveOptionType.ReplaceExisting;

			Assert.AreEqual(ReturnResult.Success, await undo.TryRedo());
			Assert.AreEqual(ReturnResult.Cancelled, await undo.TryUndo());

			Assert.AreEqual("original content", File.ReadAllText(Destination()));
		}

		[TestMethod]
		public async Task RedoCancelledAtAConflictLeavesTheOtherItemAlone()
		{
			var source = CreateSource();
			App.HistoryWrapper.AddHistory(await operations.CopyAsync(source, Destination(), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None));
			var undo = new StorageHistoryHelpers(historyOperations);
			Assert.AreEqual(ReturnResult.Success, await undo.TryUndo());
			File.WriteAllText(Destination(), "another item");
			helpers.CancelsConflicts = true;

			Assert.AreEqual(ReturnResult.Cancelled, await undo.TryRedo());
			// Nothing was redone, so there is nothing to undo, and the copy can still be redone
			Assert.AreEqual(ReturnResult.Cancelled, await undo.TryUndo());

			Assert.AreEqual("another item", File.ReadAllText(Destination()));
			Assert.IsTrue(App.HistoryWrapper.CanRedo());
		}

		// What could not be redone is not undone afterwards: another item can have the name by then
		[TestMethod]
		[DataRow("copy")]
		[DataRow("move")]
		[DataRow("rename")]
		[DataRow("restore")]
		public async Task UndoAfterAFailedRedoLeavesAnUnrelatedItemAlone(string how)
		{
			App.HistoryWrapper.AddHistory(await operations.CopyAsync(CreateSource("older.txt"), Destination("older.txt"), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None));
			var source = CreateSource();
			var trashed = how == "restore" ? (await operations.DeleteAsync(source, progress, false, CancellationToken.None))!.Destination![0] : null;
			var history = how switch
			{
				"copy" => await operations.CopyAsync(source, Destination(), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None),
				"move" => await operations.MoveAsync(source, Destination(), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None),
				"rename" => await operations.RenameAsync(source, "renamed.txt", NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None),
				_ => await operations.RestoreFromTrashAsync(trashed!, source.Path, progress, CancellationToken.None),
			};
			App.HistoryWrapper.AddHistory(history);
			var undo = new StorageHistoryHelpers(historyOperations);
			var target = history!.Destination![0].Path;
			Assert.AreEqual(ReturnResult.Success, await undo.TryUndo());
			var needed = history.Source[0].Path;
			File.Delete(needed);
			File.WriteAllText(target, "unrelated item");

			Assert.AreNotEqual(ReturnResult.Success, await undo.TryRedo());
			var canRedo = App.HistoryWrapper.CanRedo();
			await undo.TryUndo();

			Assert.IsTrue(File.Exists(target), "The unrelated item is gone.");
			Assert.AreEqual("unrelated item", File.ReadAllText(target));
			Assert.IsTrue(canRedo);
			Assert.IsFalse(Path.Exists(needed));
			// Undo went on with the operation before it
			Assert.IsFalse(File.Exists(Destination("older.txt")));
		}

		[TestMethod]
		[DataRow("trash")]
		[DataRow("move")]
		[DataRow("rename")]
		public async Task RedoAfterAFailedUndoLeavesAnUnrelatedItemAlone(string how)
		{
			App.HistoryWrapper.AddHistory(await operations.CopyAsync(CreateSource("older.txt"), Destination("older.txt"), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None));
			var source = CreateSource();
			var history = how switch
			{
				"trash" => await operations.DeleteAsync(source, progress, false, CancellationToken.None),
				"move" => await operations.MoveAsync(source, Destination(), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None),
				_ => await operations.RenameAsync(source, "renamed.txt", NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None),
			};
			App.HistoryWrapper.AddHistory(history);
			var undo = new StorageHistoryHelpers(historyOperations);
			File.Delete(history!.Destination![0].Path);
			File.WriteAllText(source.Path, "unrelated item");

			Assert.AreNotEqual(ReturnResult.Success, await undo.TryUndo());
			await undo.TryRedo();

			Assert.AreEqual("unrelated item", File.ReadAllText(source.Path));
			Assert.AreEqual(ReturnResult.Success, await undo.TryUndo());
			Assert.IsFalse(File.Exists(Destination("older.txt")));
		}

		[TestMethod]
		public async Task RedoOfOneOfSeveralRenamesCanBeUndoneForThatOne()
		{
			var first = CreateSource("first.txt");
			var second = CreateSource("second.txt");
			string Renamed(string name) => Path.Combine(root, "source", name);
			List<IStorageItemWithPath> renamed = [];
			foreach (var (item, name) in new[] { (first, "first new.txt"), (second, "second new.txt") })
				renamed.Add((await operations.RenameAsync(item, name, NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None))!.Destination![0]);
			App.HistoryWrapper.AddHistory(new StorageHistory(FileOperationType.Rename, [first, second], renamed));
			var undo = new StorageHistoryHelpers(historyOperations);
			Assert.AreEqual(ReturnResult.Success, await undo.TryUndo());
			File.Delete(second.Path);
			File.WriteAllText(Renamed("second new.txt"), "unrelated item");

			await undo.TryRedo();
			Assert.IsTrue(File.Exists(Renamed("first new.txt")));
			await undo.TryUndo();

			Assert.IsTrue(File.Exists(first.Path));
			Assert.AreEqual("unrelated item", File.ReadAllText(Renamed("second new.txt")));
			Assert.IsFalse(File.Exists(second.Path));
		}

		// Its drive has no trash, so undo deleted the new item for good, and there is nothing to bring back
		[TestMethod]
		public async Task RedoOfADeletedNewItemLeavesAnUnrelatedItemAlone()
		{
			var folder = Path.Combine("/dev/shm", "files-history-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(folder);
			var ownTrash = new LinuxTrashService(new LinuxTrashOptions { DataHome = Path.Combine(root, "data"), MountResolver = new SingleMount() });
			try
			{
				var path = Path.Combine(folder, "new folder");
				var unrelated = Path.Combine(path, "unrelated.txt");
				var creating = new DesktopFilesystemOperations(new PosixFileOperationsService(), ownTrash);
				App.HistoryWrapper.AddHistory((await creating.CreateAsync(new StorableWithPath(path, FilesystemItemType.Directory), progress, CancellationToken.None)).Item1);
				var undo = new StorageHistoryHelpers(new StorageHistoryOperations(new HistoryTestHelpers(creating), creating, CancellationToken.None));
				DialogDisplayHelper.DeletePermanently = true;
				Assert.AreEqual(ReturnResult.Success, await undo.TryUndo());
				if (DialogDisplayHelper.LossQuestions.Count == 0)
					Assert.Inconclusive("A separate /dev/shm filesystem is required.");
				Directory.CreateDirectory(path);
				File.WriteAllText(unrelated, "unrelated item");

				await undo.TryRedo();
				await undo.TryUndo();

				Assert.AreEqual("unrelated item", File.ReadAllText(unrelated));
			}
			finally
			{
				ownTrash.Watcher.Dispose();
				Directory.Delete(folder, true);
			}
		}

		// The drives differ, so the folder goes item by item. The first case fails at a pipe, the second is stopped after the first file
		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task UndoOfAPartlyFailedMoveBringsThatPartBack(bool stopped)
		{
			var folder = Path.Combine(root, "source", "album");
			Directory.CreateDirectory(Path.Combine(folder, "day", "morning"));
			var files = new[] { "photo.jpg", "day/noon.jpg", "day/morning/sun.jpg" };
			foreach (var file in files)
				File.WriteAllText(Path.Combine(folder, file), file);
			if (!stopped)
				Process.Start("mkfifo", Path.Combine(folder, "pipe")).WaitForExit();
			using var stop = new CancellationTokenSource();
			var hooks = new PosixFileOperationsHooks { BeforeMoveSourceUnlink = (source, _) => { if (stopped && source.StartsWith(folder + "/", StringComparison.Ordinal)) stop.Cancel(); } };
			var moving = new DesktopFilesystemOperations(new PosixFileOperationsService((_, _) => false, hooks), trash);
			var undo = new StorageHistoryHelpers(new StorageHistoryOperations(new HistoryTestHelpers(moving), moving, CancellationToken.None));
			App.HistoryWrapper.AddHistory(await operations.CopyAsync(CreateSource("older.txt"), Destination("older.txt"), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None));
			var other = CreateSource("other.txt");

			var history = await moving.MoveItemsAsync([other, new StorableWithPath(folder, FilesystemItemType.Directory)], [Destination("other.txt"), Destination("album")],
				[FileNameConflictResolveOptionType.GenerateNewName, FileNameConflictResolveOptionType.GenerateNewName], progress, stop.Token);
			App.HistoryWrapper.AddHistory(history);
			if (!stopped)
				Assert.IsTrue(files.All(file => File.Exists(Path.Combine(Destination("album"), file)) && !File.Exists(Path.Combine(folder, file))));

			Assert.AreEqual(ReturnResult.Success, await undo.TryUndo());

			foreach (var file in files)
				Assert.AreEqual(file, File.ReadAllText(Path.Combine(folder, file)));
			Assert.IsTrue(File.Exists(other.Path));
			Assert.IsEmpty(Directory.Exists(Destination("album")) ? Directory.GetFiles(Destination("album"), "*", SearchOption.AllDirectories) : []);
			Assert.IsTrue(File.Exists(Destination("older.txt")));

			// The same part can be moved again and brought back again
			if (!stopped)
			{
				Assert.AreEqual(ReturnResult.Success, await undo.TryRedo());
				Assert.IsTrue(files.All(file => File.Exists(Path.Combine(Destination("album"), file))));
				Assert.AreEqual(ReturnResult.Success, await undo.TryUndo());
				Assert.IsTrue(files.All(file => File.Exists(Path.Combine(folder, file))));
			}
		}

		// The replaced file is gone as soon as the new one is in its place, also when the original could not be removed after that
		[TestMethod]
		[DataRow("file", false)]
		[DataRow("file", true)]
		[DataRow("link", false)]
		[DataRow("folder", false)]
		public async Task MoveThatFailsAfterItReplacedAnItemCannotBeUndone(string kind, bool cancel)
		{
			var name = kind == "folder" ? "album" : "item.txt";
			var source = Path.Combine(root, "source", name);
			if (kind == "folder")
			{
				Directory.CreateDirectory(source);
				Directory.CreateDirectory(Destination(name));
				File.WriteAllText(Path.Combine(source, "photo.jpg"), "new");
				File.WriteAllText(Path.Combine(Destination(name), "photo.jpg"), "old");
			}
			else
			{
				if (kind == "link")
					File.CreateSymbolicLink(source, "new");
				else
					File.WriteAllText(source, "new");
				File.WriteAllText(Destination(name), "old");
			}

			using var stop = new CancellationTokenSource();
			var hooks = new PosixFileOperationsHooks
			{
				BeforeDeleteEntry = path =>
				{
					if (path != source)
						return;
					if (!cancel)
						throw new UnauthorizedAccessException();
					stop.Cancel();
				},
			};
			var moving = new DesktopFilesystemOperations(new PosixFileOperationsService((_, _) => false, hooks), trash);

			var history = await moving.MoveAsync(new StorableWithPath(source, kind == "folder" ? FilesystemItemType.Directory : FilesystemItemType.File),
				Destination(name), NameCollisionOption.ReplaceExisting, progress, stop.Token);

			Assert.AreEqual(FileOperationType.Irreversible, history?.OperationType);
		}

		[TestMethod]
		[DataRow(28, "ErrorDialogNoSpace")]
		[DataRow(30, "ErrorDialogReadOnlyDrive")]
		[DataRow(999, null)]
		public async Task FailedRestoreNamesTheItemAndTheReason(int errno, string? reason)
		{
			var source = CreateSource("report.txt");
			var trashedPath = (await operations.DeleteAsync(source, progress, false, CancellationToken.None))!.Destination![0].Path;
			var hooks = new PosixFileOperationsHooks { RenameError = (_, _, _) => errno };
			var ownTrash = new LinuxTrashService(new LinuxTrashOptions { DataHome = Path.Combine(root, "data"), FileOperationsHooks = hooks });
			var failing = new DesktopFilesystemOperations(new PosixFileOperationsService(), ownTrash);
			var trashed = new StorableWithPath(trashedPath, FilesystemItemType.File);
			var status = new StatusProgress();

			Assert.IsNull(await failing.RestoreFromTrashAsync(trashed, source.Path, status, CancellationToken.None));
			// The same when it is dragged out of the trash
			Assert.IsNull(await failing.MoveAsync(trashed, Destination("report.txt"), NameCollisionOption.GenerateUniqueName, status, CancellationToken.None));

			ownTrash.Watcher.Dispose();
			var expected = "FailedToRestoreText\n\nreport.txt" + (reason is null ? null : "\n\n" + reason);
			CollectionAssert.AreEqual(new[] { expected, expected }, DialogDisplayHelper.Messages);
			Assert.AreNotEqual(FileSystemStatusCode.Success, status.Last);
			Assert.IsTrue(File.Exists(trashedPath));
		}

		[TestMethod]
		public async Task RestoringSeveralItemsNamesOnlyThoseThatFailed()
		{
			var source = CreateSource();
			var trashed = (await operations.DeleteAsync(source, progress, false, CancellationToken.None))!.Destination![0];
			var missing = new StorableWithPath(Path.Combine(root, "data", "Trash", "files", "gone.txt"), FilesystemItemType.File);
			var status = new StatusProgress();

			var history = await operations.RestoreItemsFromTrashAsync([trashed, missing], [source.Path, Path.Combine(root, "source", "gone.txt")], status, CancellationToken.None);

			RequireHistory(history, FileOperationType.Restore, trashed.Path, source.Path);
			CollectionAssert.AreEqual(new[] { "FailedToRestoreText\n\ngone.txt" }, DialogDisplayHelper.Messages);
			Assert.AreEqual(FileSystemStatusCode.Generic, status.Last);
		}

		[TestMethod]
		[DataRow(ReturnResult.Success, true)]
		[DataRow(ReturnResult.Cancelled, false)]
		[DataRow(ReturnResult.Failed, false)]
		[DataRow(ReturnResult.AccessUnauthorized, false)]
		public async Task OnlyAFinishedMoveEmptiesTheClipboard(ReturnResult result, bool expected)
		{
			var emptied = false;

			var reported = await CutPaste.MoveAsync(() => Task.FromResult(result), () =>
			{
				emptied = true;
				return Task.CompletedTask;
			});

			Assert.AreEqual(expected, emptied);
			Assert.AreEqual(expected, reported);
		}

		[TestMethod]
		public async Task CopyThatCannotWorkSaysWhyInPlainWords()
		{
			var link = Path.Combine(root, "source", "link");
			File.CreateSymbolicLink(link, "target");
			var file = CreateSource();
			var hooks = new PosixFileOperationsHooks { SymlinkError = _ => 95, CloseError = _ => 30 };
			var failing = new DesktopFilesystemOperations(new PosixFileOperationsService(null, hooks), trash);

			await failing.CopyAsync(new StorableWithPath(link, FilesystemItemType.File), Destination("link"), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None);
			await failing.CopyAsync(file, Destination(), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None);

			CollectionAssert.AreEqual(new[] { "ErrorDialogLinksNotSupported", "ErrorDialogReadOnlyDrive" }, DialogDisplayHelper.Messages);
		}

		[TestMethod]
		public async Task MoveWhoseOriginalsCannotBeRemovedNamesTheCopies()
		{
			var folder = Path.Combine(root, "source", "album");
			Directory.CreateDirectory(folder);
			File.WriteAllText(Path.Combine(folder, "photo"), "content");
			var file = CreateSource();
			var hooks = new PosixFileOperationsHooks { BeforeDeleteEntry = _ => throw new IOException("read-only", 30) };
			var failing = new DesktopFilesystemOperations(new PosixFileOperationsService((_, _) => false, hooks), trash);
			var status = new StatusProgress();

			var history = await failing.MoveItemsAsync([file, new StorableWithPath(folder, FilesystemItemType.Directory)], [Destination(), Destination("album")],
				[FileNameConflictResolveOptionType.GenerateNewName, FileNameConflictResolveOptionType.GenerateNewName], status, CancellationToken.None);

			Assert.IsNull(history);
			CollectionAssert.AreEqual(new[] { $"ErrorDialogReadOnlyDrive\n\nCopiesLeftText\n\n{Destination()}\n{Destination("album")}" }, DialogDisplayHelper.Messages);
			Assert.AreNotEqual(FileSystemStatusCode.Success, status.Last);
			Assert.IsTrue(File.Exists(file.Path));
			Assert.IsTrue(File.Exists(Path.Combine(folder, "photo")));
			Assert.IsTrue(File.Exists(Path.Combine(Destination("album"), "photo")));
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task FailedCopyOrMoveNamesTheIncompleteFolder(bool move)
		{
			var folder = Path.Combine(root, "source", "album");
			Directory.CreateDirectory(folder);
			File.WriteAllText(Path.Combine(folder, "photo"), "content");
			var hooks = new PosixFileOperationsHooks { CloseError = _ => 28 };
			var failing = new DesktopFilesystemOperations(new PosixFileOperationsService((_, _) => false, hooks), trash);
			var source = new StorableWithPath(folder, FilesystemItemType.Directory);

			_ = move
				? await failing.MoveAsync(source, Destination("album"), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None)
				: await failing.CopyAsync(source, Destination("album"), NameCollisionOption.GenerateUniqueName, progress, CancellationToken.None);

			CollectionAssert.AreEqual(new[] { $"ErrorDialogNoSpace\n\nFoldersLeftIncompleteText\n\n{Destination("album")}" }, DialogDisplayHelper.Messages);
			Assert.IsTrue(File.Exists(Path.Combine(folder, "photo")));
		}

		// CI mounts a FAT drive (see ci-linux.yml)
		[TestMethod]
		[DataRow("FILES_TEST_CASE_INSENSITIVE_DIR", "ErrorDialogLinksNotSupported")]
		[DataRow("FILES_TEST_READ_ONLY_DIR", "ErrorDialogReadOnlyDrive")]
		public async Task LinkThatCannotBeCreatedSaysWhy(string variable, string reason)
		{
			var folder = Environment.GetEnvironmentVariable(variable);
			if (string.IsNullOrEmpty(folder))
				Assert.Inconclusive($"{variable} is not set");
			var link = Path.Combine(folder, "link-" + Guid.NewGuid().ToString("N"));
			var status = new StatusProgress();

			var history = await operations.CreateShortcutItemsAsync([CreateSource()], [link], status, CancellationToken.None);

			Assert.IsEmpty(history.Destination!);
			CollectionAssert.AreEqual(new[] { reason }, DialogDisplayHelper.Messages);
			Assert.AreNotEqual(FileSystemStatusCode.Success, status.Last);
			Assert.IsFalse(File.Exists(link));
		}

		[TestMethod]
		public async Task PartialCopyFailureRecordsOnlyTheSuccessfulPair()
		{
			var source = CreateSource();
			var missing = new StorableWithPath(Path.Combine(root, "source", "missing.txt"), FilesystemItemType.File);
			var history = await operations.CopyItemsAsync([source, missing], [Destination(), Destination("missing.txt")], [FileNameConflictResolveOptionType.GenerateNewName, FileNameConflictResolveOptionType.GenerateNewName], progress, CancellationToken.None);
			RequireHistory(history, FileOperationType.Copy, source.Path, Destination());
			Assert.AreEqual(ReturnResult.Success, await historyOperations.Undo(history!));
			Assert.AreEqual("original content", File.ReadAllText(source.Path));
		}
	}
}
#endif
