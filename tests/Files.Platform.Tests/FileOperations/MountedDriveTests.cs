// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Files.Platform.Abstractions.FileOperations;
using Files.Platform.Linux.Trash;
using Files.Platform.Posix.FileOperations;
using Files.Platform.Posix.Native;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.FileOperations
{
	/// <summary>
	/// Deleting a folder, or moving it to another drive, stops at a drive that is mounted in it. CI prepares the mounts (see ci-linux.yml) and passes the folders in
	/// environment variables; without them those tests are inconclusive.
	/// </summary>
	[TestClass]
	public sealed class MountedDriveTests : FileOperationsTestBase
	{
		private const string MountedVariable = "FILES_TEST_MOUNTED_DIR";
		private const string BtrfsVariable = "FILES_TEST_BTRFS_DIR";

		private static string RequireFolder(string variable)
		{
			var folder = Environment.GetEnvironmentVariable(variable);
			if (string.IsNullOrEmpty(folder))
				Assert.Inconclusive($"{variable} is not set");
			return folder;
		}

		// The home trash is the only one, so that no other trash of this computer is emptied
		private sealed class OnlyHome(params string[] mounts) : IMountResolver
		{
			public string GetMountPoint(string realPath) => "/";

			public IReadOnlyList<MountEntry> GetMounts() => [.. mounts.Select(mount => new MountEntry(mount, "ext4"))];
		}

		[TestMethod]
		public async Task Delete_FolderWithAMountedDrive_DeletesNothing()
		{
			var file = Write(Path.Combine(Src, "folder", "a.txt"), "content");
			var folder = Path.GetDirectoryName(file)!;
			var asked = new List<string>();
			var service = new PosixFileOperationsService(null, new PosixFileOperationsHooks
			{
				MountInside = path =>
				{
					asked.Add(path);
					return Path.Combine(path, "drive");
				},
			});

			var result = (await service.DeleteAsync([folder]))[0];

			Assert.AreEqual(FileOperationErrorKind.MountInside, result.ErrorKind);
			CollectionAssert.AreEqual(new[] { FileSystemEntry.CanonicalizeEntry(folder) }, asked);
			Assert.IsTrue(File.Exists(file));
		}

		[TestMethod]
		[DataRow("sub", true)]
		[DataRow("sub", false)]
		[DataRow("sub/drive", true)]
		[DataRow("sub/drive", false)]
		public async Task Delete_RealMount_KeepsWhatIsOnTheDrive(string item, bool known)
		{
			var root = RequireFolder(MountedVariable);
			var precious = Write(Path.Combine(root, "drive", "folder", "precious.txt"), "the only copy");
			var neighbour = Write(Path.Combine(root, "deleted", "sub", "a.txt"), "content");
			// When the mount is not known in advance, as with one that was just added, it is noticed on the way
			var service = new PosixFileOperationsService(null, known ? null : new PosixFileOperationsHooks { MountInside = _ => null });

			var result = (await service.DeleteAsync([Path.Combine(root, "deleted", item)]))[0];

			Assert.AreEqual("the only copy", File.ReadAllText(precious));
			Assert.AreEqual(FileOperationErrorKind.MountInside, result.ErrorKind, result.ErrorMessage);
			if (known)
				Assert.IsTrue(File.Exists(neighbour));
		}

		[TestMethod]
		[DataRow(true)]
		[DataRow(false)]
		public async Task Move_FolderWithAMountedDrive_IsRefusedOnlyForAnotherDrive(bool sameDrive)
		{
			var file = Write(Path.Combine(Src, "folder", "a.txt"), "content");
			var service = new PosixFileOperationsService((_, _) => sameDrive, new PosixFileOperationsHooks { MountInside = path => Path.Combine(path, "drive") });

			var result = (await service.MoveAsync([Path.GetDirectoryName(file)!], Dst))[0];

			// On the same drive the folder is only renamed, and the mounted drive goes along untouched
			Assert.AreEqual(sameDrive, result.Succeeded, result.ErrorMessage);
			Assert.AreEqual(sameDrive ? null : FileOperationErrorKind.MountInside, result.ErrorKind);
			Assert.AreEqual(!sameDrive, File.Exists(file));
			Assert.AreEqual(sameDrive, Directory.Exists(Path.Combine(Dst, "folder")));
		}

		[TestMethod]
		[DataRow("sub", true)]
		[DataRow("sub", false)]
		[DataRow("sub/drive", true)]
		[DataRow("sub/drive", false)]
		public async Task Move_RealMount_KeepsWhatIsOnTheDrive(string item, bool known)
		{
			var root = RequireFolder(MountedVariable);
			var precious = Write(Path.Combine(root, "drive", "folder", "precious.txt"), "the only copy");
			var neighbour = Write(Path.Combine(root, "moved", "sub", "a.txt"), "content");
			var service = new PosixFileOperationsService((_, _) => false, known ? null : new PosixFileOperationsHooks { MountInside = _ => null });

			var result = (await service.MoveAsync([Path.Combine(root, "moved", item)], Dst))[0];

			Assert.AreEqual("the only copy", File.ReadAllText(precious));
			Assert.AreEqual(FileOperationErrorKind.MountInside, result.ErrorKind, result.ErrorMessage);
			Assert.IsFalse(Directory.Exists(Path.Combine(Dst, item == "sub" ? "sub/drive" : "drive")));
			if (known)
			{
				Assert.IsTrue(File.Exists(neighbour));
				Assert.IsEmpty(Directory.GetFileSystemEntries(Dst));
			}
		}

		[TestMethod]
		[DataRow(true)]
		[DataRow(false)]
		public async Task Move_RealMount_MergeOnTheSameDriveKeepsWhatIsOnTheDrive(bool known)
		{
			var root = RequireFolder(MountedVariable);
			var precious = Write(Path.Combine(root, "drive", "folder", "precious.txt"), "the only copy");
			var target = Directory.CreateDirectory(Path.Combine(root, "target-" + Guid.NewGuid().ToString("N"))).FullName;
			Directory.CreateDirectory(Path.Combine(target, "sub"));
			var service = new PosixFileOperationsService(null, known ? null : new PosixFileOperationsHooks { MountInside = _ => null });
			var options = new FileOperationOptions { ConflictResolver = _ => ValueTask.FromResult(new ConflictResolution(ConflictAction.Overwrite, true)) };

			var result = (await service.MoveAsync([Path.Combine(root, "moved", "sub")], target, options))[0];

			Assert.AreEqual("the only copy", File.ReadAllText(precious));
			Assert.AreEqual(FileOperationErrorKind.MountInside, result.ErrorKind, result.ErrorMessage);
			Assert.IsFalse(Directory.Exists(Path.Combine(target, "sub", "drive")));
		}

		[TestMethod]
		[DataRow(true)]
		[DataRow(false)]
		public async Task DeletingATrashedFolderWithAMountedDrive_DeletesNothingInIt(bool empty)
		{
			var data = Path.Combine(Root, "data");
			var trashedPath = Path.Combine(data, "Trash", "files", "folder");
			var trash = new LinuxTrashService(new LinuxTrashOptions { DataHome = data, MountResolver = new OnlyHome(Path.Combine(FileSystemEntry.Canonicalize(trashedPath), "drive")) });
			var file = Write(Path.Combine(Src, "folder", "a.txt"), "content");
			Assert.IsTrue((await trash.TrashAsync([Path.GetDirectoryName(file)!]))[0].Succeeded);
			var item = (await trash.ListAsync()).Single();

			var failure = (empty ? await trash.EmptyAsync() : await trash.DeletePermanentlyAsync([item])).Single();

			Assert.AreEqual(FileOperationErrorKind.MountInside, failure.ErrorKind, failure.ErrorMessage);
			Assert.IsTrue(File.Exists(Path.Combine(trashedPath, "a.txt")));
			Assert.HasCount(1, await trash.ListAsync(), "It can still be restored");
			trash.Watcher.Dispose();
		}

		[TestMethod]
		public async Task Trash_RealMount_IsRefused()
		{
			var root = RequireFolder(MountedVariable);
			var precious = Write(Path.Combine(root, "drive", "precious.txt"), "the only copy");
			var trash = new LinuxTrashService(new LinuxTrashOptions { DataHome = Path.Combine(Root, "data") });

			var result = (await trash.TrashAsync([Path.Combine(root, "trashed")]))[0];

			trash.Watcher.Dispose();
			Assert.AreEqual(FileOperationErrorKind.MountInside, result.ErrorKind, result.ErrorMessage);
			Assert.IsFalse(result.TrashUnavailable, "Nor may it offer to delete the folder for good");
			Assert.IsTrue(File.Exists(Path.Combine(root, "trashed", "sub", "drive", "precious.txt")));
			Assert.IsTrue(File.Exists(precious));
		}

		[TestMethod]
		[DataRow(true)]
		[DataRow(false)]
		public async Task EmptyTrash_RealMountInATrashedFolder_KeepsWhatIsOnTheDrive(bool empty)
		{
			var root = RequireFolder(MountedVariable);
			var precious = Write(Path.Combine(root, "drive", "folder", "precious.txt"), "the only copy");
			var data = Path.Combine(root, "data");
			foreach (var folder in new[] { "Trash", "Trash/files", "Trash/info" })
				File.SetUnixFileMode(Directory.CreateDirectory(Path.Combine(data, folder)).FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			Write(Path.Combine(data, "Trash", "info", "folder.trashinfo"), "[Trash Info]\nPath=/somewhere/folder\nDeletionDate=2026-12-24T10:00:00\n");
			var other = Write(Path.Combine(data, "Trash", "files", "other"), "content");
			var trash = new LinuxTrashService(new LinuxTrashOptions { DataHome = data, MountResolver = new OnlyHome() });
			var item = (await trash.ListAsync()).Single();

			var failure = (empty ? await trash.EmptyAsync() : await trash.DeletePermanentlyAsync([item])).Single();

			trash.Watcher.Dispose();
			Assert.AreEqual("the only copy", File.ReadAllText(precious));
			Assert.IsFalse(failure.Succeeded);
			Assert.AreEqual(FileOperationErrorKind.MountInside, failure.ErrorKind, failure.ErrorMessage);
			Assert.AreEqual(!empty, File.Exists(other), "Everything else is deleted as usual");
		}

		[TestMethod]
		public async Task FolderWithABtrfsSubvolume_IsNoOtherDrive()
		{
			var drive = RequireFolder(BtrfsVariable);
			var root = Directory.CreateDirectory(Path.Combine(drive, "test-" + Guid.NewGuid().ToString("N"))).FullName;
			var trash = new LinuxTrashService(new LinuxTrashOptions { DataHome = Path.Combine(root, "data") });
			foreach (var name in new[] { "deleted", "trashed" })
			{
				Directory.CreateDirectory(Path.Combine(root, name));
				var created = DataSafetyTests.Run("btrfs", "subvolume", "create", Path.Combine(root, name, "volume"));
				Write(Path.Combine(root, name, "volume", "a.txt"), "content");
				Assert.AreNotEqual(PosixNative.StatAt(PosixNative.AtFdCwd, root, root).DevMinor, PosixNative.StatAt(PosixNative.AtFdCwd, Path.Combine(root, name, "volume"), root).DevMinor, created.Output);
			}

			var deleted = (await new PosixFileOperationsService().DeleteAsync([Path.Combine(root, "deleted")]))[0];
			var trashed = (await trash.TrashAsync([Path.Combine(root, "trashed")]))[0];

			Assert.IsTrue(deleted.Succeeded, deleted.ErrorMessage);
			Assert.IsTrue(trashed.Succeeded, trashed.ErrorMessage);
			var emptied = (await trash.DeletePermanentlyAsync([trashed.Item!]))[0];
			trash.Watcher.Dispose();
			Assert.IsTrue(emptied.Succeeded, emptied.ErrorMessage);
			Assert.IsFalse(Directory.Exists(trashed.Item!.TrashedPath));
		}

		[TestMethod]
		public void MountIdOfOlderKernels_IsTheSame()
		{
			if (!OperatingSystem.IsLinux())
				Assert.Inconclusive("Linux only");
			using var folder = DirectoryHandle.OpenPath(FileSystemEntry.Canonicalize(Src));
			Assert.IsTrue(PosixNative.TryStat(folder.Descriptor, out var stat));
			if (stat.MountId is null)
				Assert.Inconclusive("The kernel does not report it with statx");

			Assert.AreEqual(stat.MountId, PosixNative.ReadMountId(folder.Descriptor));
		}
	}
}
