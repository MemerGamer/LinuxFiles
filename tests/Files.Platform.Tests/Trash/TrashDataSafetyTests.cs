// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Files.App.Data.Enums;
using Files.App.Utils.Storage;
using Files.Platform.Abstractions.FileOperations;
using Files.Platform.Abstractions.Trash;
using Files.Platform.Linux.Trash;
using Files.Platform.Posix.FileOperations;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.Trash
{
	/// <summary>
	/// Cases in which moving to the trash or emptying it could lose, damage or hide the user's files.
	/// </summary>
	[TestClass]
	[SupportedOSPlatform("linux")]
	public sealed class TrashDataSafetyTests
	{
		private string _root = null!;
		private string? _otherFileSystem;

		private string Docs => Path.Combine(_root, "docs");

		private string FilesDirectory => Path.Combine(_root, "data", "Trash", "files");

		private string InfoDirectory => Path.Combine(_root, "data", "Trash", "info");

		private sealed class SingleMount : IMountResolver
		{
			public string GetMountPoint(string path) => "/";

			public IReadOnlyList<MountEntry> GetMounts() => [];
		}

		[TestInitialize]
		public void Setup()
		{
			_root = Path.Combine(Path.GetTempPath(), "files-trash-safety-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(Docs);
		}

		[TestCleanup]
		public void Cleanup()
		{
			foreach (var folder in new[] { _root, _otherFileSystem }.Where(Directory.Exists))
			{
				foreach (var directory in Directory.EnumerateDirectories(folder!, "*", SearchOption.AllDirectories))
					File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
				Directory.Delete(folder!, true);
			}
		}

		private LinuxTrashService CreateService(Func<DateTime>? now = null, PosixFileOperationsHooks? hooks = null, Action<string>? beforeWriteInfo = null) => new(new LinuxTrashOptions
		{
			DataHome = Path.Combine(_root, "data"),
			MountResolver = new SingleMount(),
			LocalNow = now ?? (() => DateTime.Now),
			FileOperationsHooks = hooks,
			BeforeWriteInfo = beforeWriteInfo,
		});

		/// <summary>A folder the trash cannot be reached from with a rename although both are on one mount, like a Btrfs subvolume.</summary>
		private string OtherFileSystem()
		{
			var stat = new Files.Platform.Posix.FileStat.PosixFileStatService();
			if (!stat.TryGetFileId(_root, out var first) || !stat.TryGetFileId("/dev/shm", out var second) || first.Device == second.Device)
				Assert.Inconclusive("A separate /dev/shm filesystem is required.");

			_otherFileSystem = Path.Combine("/dev/shm", "files-trash-safety-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(_otherFileSystem);
			return _otherFileSystem;
		}

		private static string Write(string path, string content = "content")
		{
			File.WriteAllText(path, content);
			return path;
		}

		[TestMethod]
		public async Task Trash_LinkOnAnotherFileSystem_KeepsTheLink()
		{
			var folder = OtherFileSystem();
			var target = Write(Path.Combine(folder, "target.txt"));
			var link = Path.Combine(folder, "link");
			File.CreateSymbolicLink(link, target);

			var service = CreateService();
			var result = (await service.TrashAsync([link]))[0];

			Assert.IsTrue(result.Succeeded, result.ErrorMessage);
			Assert.AreEqual(target, new FileInfo(Path.Combine(FilesDirectory, "link")).LinkTarget);
			Assert.IsTrue(File.Exists(target));

			Assert.IsTrue((await service.RestoreAsync([result.Item!]))[0].Succeeded);
			Assert.AreEqual(target, new FileInfo(link).LinkTarget);
		}

		[TestMethod]
		public async Task Trash_FileOnAnotherFileSystem_ArrivesCompleteAndCanBeRestored()
		{
			var file = Write(Path.Combine(OtherFileSystem(), "a.txt"));
			var modified = new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc);
			File.SetLastWriteTimeUtc(file, modified);

			var service = CreateService();
			var result = (await service.TrashAsync([file]))[0];

			Assert.IsTrue(result.Succeeded, result.ErrorMessage);
			Assert.IsFalse(File.Exists(file));
			Assert.AreEqual(modified, File.GetLastWriteTimeUtc(Path.Combine(FilesDirectory, "a.txt")));
			Assert.IsTrue((await service.RestoreAsync([result.Item!]))[0].Succeeded);
			Assert.AreEqual("content", File.ReadAllText(file));
		}

		[TestMethod]
		public async Task Trash_FileThatCannotBeRemovedFromAnotherFileSystem_FailsAndLeavesNoHiddenCopy()
		{
			if (Environment.UserName == "root")
				Assert.Inconclusive("root may remove files from every folder");

			var folder = Path.Combine(OtherFileSystem(), "read-only");
			Directory.CreateDirectory(folder);
			var file = Write(Path.Combine(folder, "a.txt"));
			File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);

			var result = (await CreateService().TrashAsync([file]))[0];

			Assert.IsFalse(result.Succeeded);
			Assert.AreEqual("content", File.ReadAllText(file));
			Assert.IsEmpty(Directory.GetFileSystemEntries(FilesDirectory));
			Assert.IsEmpty(Directory.GetFileSystemEntries(InfoDirectory));
		}

		// CI mounts such a drive (see ci-linux.yml)
		[TestMethod]
		[DataRow("kept.txt")]
		[DataRow("folder")]
		public async Task Trash_ItemOnAReadOnlyDrive_SaysSoAndDoesNotOfferToDeleteItForGood(string name)
		{
			var drive = Environment.GetEnvironmentVariable("FILES_TEST_READ_ONLY_DIR");
			if (string.IsNullOrEmpty(drive))
				Assert.Inconclusive("FILES_TEST_READ_ONLY_DIR is not set");

			var result = (await CreateService().TrashAsync([Path.Combine(drive, name)]))[0];

			Assert.AreEqual(FileOperationErrorKind.ReadOnlyDrive, result.ErrorKind, result.ErrorMessage);
			Assert.IsFalse(result.TrashUnavailable);
			Assert.IsTrue(Path.Exists(Path.Combine(drive, name)));
			Assert.IsFalse(Directory.Exists(FilesDirectory) && Directory.EnumerateFileSystemEntries(FilesDirectory).Any());
		}

		[TestMethod]
		public async Task Trash_FolderOnAnotherFileSystem_FailsAndLeavesNothingBehind()
		{
			var folder = Path.Combine(OtherFileSystem(), "folder");
			Directory.CreateDirectory(folder);
			Write(Path.Combine(folder, "a.txt"));

			var result = (await CreateService().TrashAsync([folder]))[0];

			// Tells the app to offer permanent deletion
			Assert.IsTrue(result.TrashUnavailable);

			Assert.IsFalse(result.Succeeded);
			Assert.IsTrue(File.Exists(Path.Combine(folder, "a.txt")));
			Assert.IsEmpty(Directory.GetFileSystemEntries(FilesDirectory));
			Assert.IsEmpty(Directory.GetFileSystemEntries(InfoDirectory));
		}

		[TestMethod]
		[Timeout(20000, CooperativeCancellation = true)]
		public async Task Trash_FifoOnAnotherFileSystem_FailsWithoutWaiting()
		{
			var fifo = Path.Combine(OtherFileSystem(), "pipe");
			using (var process = System.Diagnostics.Process.Start("mkfifo", [fifo]))
				process.WaitForExit();

			var trash = CreateService().TrashAsync([fifo]);
			if (await Task.WhenAny(trash, Task.Delay(3000)) != trash)
			{
				// Lets the blocked reader go before the test fails
				using (new FileStream(fifo, FileMode.Open, FileAccess.Write)) { }
				Assert.Fail("Moving a pipe to the trash waits for a writer.");
			}

			Assert.IsFalse((await trash)[0].Succeeded);
			Assert.IsTrue(File.Exists(fifo));
			Assert.IsEmpty(Directory.GetFileSystemEntries(FilesDirectory));
			Assert.IsEmpty(Directory.GetFileSystemEntries(InfoDirectory));
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task Trash_LongName_CanBeTrashedAndRestored(bool folder)
		{
			// 83 characters, 249 bytes: valid, but too long for "name.trashinfo"
			var path = Path.Combine(Docs, new string('文', 81) + ".txt");
			if (folder)
				Directory.CreateDirectory(path);
			else
				Write(path);

			var service = CreateService();
			var results = await service.TrashAsync([path]);
			Assert.IsTrue(results[0].Succeeded, results[0].ErrorMessage);

			// A second item with the same name needs a number behind the shortened name
			if (folder)
				Directory.CreateDirectory(path);
			else
				Write(path, "second");
			var second = (await service.TrashAsync([path]))[0];
			Assert.IsTrue(second.Succeeded, second.ErrorMessage);
			Assert.HasCount(2, await service.ListAsync());

			Assert.IsTrue((await service.RestoreAsync([results[0].Item!]))[0].Succeeded);
			Assert.IsTrue(folder ? Directory.Exists(path) : File.ReadAllText(path) == "content");
		}

		[TestMethod]
		public async Task Empty_ItemThatCannotBeDeleted_StaysListed()
		{
			var service = CreateService(hooks: new PosixFileOperationsHooks
			{
				BeforeDeleteEntry = path =>
				{
					if (path.EndsWith("files/locked", StringComparison.Ordinal))
						throw new UnauthorizedAccessException();
				},
			});
			Assert.IsTrue((await service.TrashAsync([Write(Path.Combine(Docs, "locked")), Write(Path.Combine(Docs, "free"))])).All(r => r.Succeeded));

			var failures = await service.EmptyAsync();

			// Named the way the user knows it, not only counted
			Assert.HasCount(1, failures);
			Assert.IsFalse(failures[0].Succeeded);
			Assert.AreEqual(Path.Combine(Docs, "locked"), failures[0].Item?.OriginalPath);

			var left = await service.ListAsync();
			Assert.HasCount(1, left);
			Assert.AreEqual(Path.Combine(Docs, "locked"), left[0].OriginalPath);
			Assert.HasCount(1, Directory.GetFileSystemEntries(InfoDirectory));
		}

		[TestMethod]
		public async Task Trash_InfoThatCannotBeWritten_FailsOnceAndLeavesNothingBehind()
		{
			var file = Write(Path.Combine(Docs, "a.txt"));
			var attempts = 0;
			var service = CreateService(beforeWriteInfo: _ =>
			{
				if (++attempts <= 5)
					throw new IOException("No space left on device");
			});

			var result = (await service.TrashAsync([file]))[0];

			Assert.IsFalse(result.Succeeded);
			Assert.AreEqual(1, attempts);
			Assert.IsTrue(File.Exists(file));
			Assert.IsEmpty(Directory.GetFileSystemEntries(InfoDirectory));
		}

		[TestMethod]
		// The user expects the trash, but it cannot be used: always ask before the item is gone for good
		[DataRow(DeleteConfirmationPolicies.Never, false, false, false, true)]
		[DataRow(DeleteConfirmationPolicies.PermanentOnly, false, false, false, true)]
		[DataRow(DeleteConfirmationPolicies.Always, false, false, false, true)]
		// Chosen by the user: Delete permanently, and deleting inside the trash
		[DataRow(DeleteConfirmationPolicies.Never, true, false, true, false)]
		[DataRow(DeleteConfirmationPolicies.Never, true, false, false, false)]
		[DataRow(DeleteConfirmationPolicies.Never, false, true, false, false)]
		[DataRow(DeleteConfirmationPolicies.PermanentOnly, true, false, true, true)]
		[DataRow(DeleteConfirmationPolicies.PermanentOnly, false, true, false, true)]
		[DataRow(DeleteConfirmationPolicies.Always, false, false, true, true)]
		[DataRow(DeleteConfirmationPolicies.PermanentOnly, false, false, true, false)]
		[DataRow(DeleteConfirmationPolicies.Never, false, false, true, false)]
		public void Delete_AsksBeforeAnItemIsUnexpectedlyGoneForGood(DeleteConfirmationPolicies policy, bool permanently, bool inTrash, bool canBeTrashed, bool expected)
			=> Assert.AreEqual(expected, DeleteConfirmation.IsRequired(policy, permanently, inTrash, canBeTrashed));

		[TestMethod]
		public void Delete_SelectionWithATrashedItem_IsNotInTheTrashAsAWhole()
		{
			// Search results can hold both; the normal files must not go for good without a question
			static bool IsUnderTrash(string path) => path.StartsWith("/trash/", StringComparison.Ordinal);

			Assert.IsFalse(DeleteConfirmation.IsInTrash(["/home/a", "/trash/b"], IsUnderTrash));
			Assert.IsFalse(DeleteConfirmation.IsInTrash(["/trash/b", "/home/a"], IsUnderTrash));
			Assert.IsTrue(DeleteConfirmation.IsInTrash(["/trash/a", "/trash/b"], IsUnderTrash));
			Assert.IsFalse(DeleteConfirmation.IsInTrash([], IsUnderTrash));
		}

		[TestMethod]
		public async Task Trash_NameTakenByAnotherProgramDuringTheCopy_LeavesItsFileAlone()
		{
			var file = Write(Path.Combine(OtherFileSystem(), "a.txt"));
			var foreign = Path.Combine(FilesDirectory, "a.txt");
			var service = CreateService(hooks: new PosixFileOperationsHooks { TemporaryFileCreated = _ => File.WriteAllText(foreign, "foreign") });

			var result = (await service.TrashAsync([file]))[0];

			Assert.IsFalse(result.Succeeded);
			Assert.AreEqual("content", File.ReadAllText(file));
			Assert.AreEqual("foreign", File.ReadAllText(foreign));
			Assert.IsEmpty(Directory.GetFileSystemEntries(InfoDirectory));
		}

		[TestMethod]
		public async Task Trash_FileSavedAgainDuringTheCopy_KeepsTheOldVersionListed()
		{
			var file = Write(Path.Combine(OtherFileSystem(), "a.txt"), "old version");
			var service = CreateService(hooks: new PosixFileOperationsHooks
			{
				// Like an editor: write a new file, then rename it over the old one
				BeforeDeleteEntry = _ => File.Move(Write(file + ".new", "new version"), file, true),
			});

			var result = (await service.TrashAsync([file]))[0];

			Assert.IsFalse(result.Succeeded);
			Assert.AreEqual("new version", File.ReadAllText(file));
			var listed = await service.ListAsync();
			Assert.HasCount(1, listed);
			Assert.AreEqual(file, listed[0].OriginalPath);
			Assert.AreEqual("old version", File.ReadAllText(listed[0].TrashedPath));
		}

		[TestMethod]
		public async Task DeletePermanently_CancelledBetweenItems_ReportsWhatWasDeleted()
		{
			using var cancellation = new CancellationTokenSource();
			var service = CreateService(hooks: new PosixFileOperationsHooks { BeforeDeleteEntry = _ => cancellation.Cancel() });
			var items = (await service.TrashAsync([Write(Path.Combine(Docs, "first")), Write(Path.Combine(Docs, "second"))])).Select(result => result.Item!).ToList();

			var results = await service.DeletePermanentlyAsync(items, cancellation.Token);

			Assert.HasCount(1, results);
			Assert.IsTrue(results[0].Succeeded);
			Assert.HasCount(1, await service.ListAsync());
		}

		[TestMethod]
		public async Task Trash_CancelledBetweenItems_ReportsWhatWasMoved()
		{
			using var cancellation = new CancellationTokenSource();
			var first = Write(Path.Combine(Docs, "first"));
			var second = Write(Path.Combine(Docs, "second"));
			var service = CreateService(now: () =>
			{
				cancellation.Cancel();
				return DateTime.Now;
			});

			var results = await service.TrashAsync([first, second], cancellation.Token);

			// Without the result there would be nothing to undo
			Assert.HasCount(1, results);
			Assert.IsTrue(results[0].Succeeded);
			Assert.AreEqual(first, results[0].Item!.OriginalPath);
			Assert.IsTrue(File.Exists(second));
		}

		[TestMethod]
		public async Task Restore_CancelledBetweenItems_ReportsWhatWasRestored()
		{
			var first = Write(Path.Combine(Docs, "first"));
			var second = Write(Path.Combine(Docs, "second"));
			using var cancellation = new CancellationTokenSource();
			var service = CreateService(hooks: new PosixFileOperationsHooks
			{
				RenameError = (_, destination, _) =>
				{
					if (destination == "first")
						cancellation.Cancel();
					return null;
				},
			});
			var items = (await service.TrashAsync([first, second])).Select(result => result.Item!).ToList();

			var results = await service.RestoreAsync(items, cancellationToken: cancellation.Token);

			Assert.HasCount(1, results);
			Assert.IsTrue(results[0].Succeeded, results[0].ErrorMessage);
			Assert.IsTrue(File.Exists(first));
			Assert.IsFalse(File.Exists(second));
		}
	}
}
