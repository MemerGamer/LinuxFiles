// Copyright (c) Files Community
// Licensed under the MIT License.

#pragma warning disable CA1416

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Files.Platform.Abstractions.Trash;
using Files.Platform.Posix.FileOperations;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.Trash
{
	public sealed partial class LinuxTrashServiceTests
	{
		// errno EXDEV for the move out of the trash forces the copy used between file systems
		private void ForceCrossDevice(TrashItem item, int? stagedRenameError = null, Action? temporaryCreated = null)
		{
			_service.Watcher.Dispose();
			_service = CreateService(Uid, fileOperationsHooks: new PosixFileOperationsHooks
			{
				RenameError = (source, _, _) => source == Path.GetFileName(item.TrashedPath) ? 18
					: source.StartsWith(".files-restore-", StringComparison.Ordinal) ? stagedRenameError : null,
				TemporaryFileCreated = _ => temporaryCreated?.Invoke(),
			});
		}

		private async Task<TrashItem> TrashFileAsync(string name = "a.txt", string content = "trashed")
			=> Single(await _service.TrashAsync([WriteFile(Path.Combine(_home, "docs"), name, content)])).Item!;

		[TestMethod]
		[DataRow(false, false)]
		[DataRow(true, false)]
		[DataRow(false, true)]
		[DataRow(true, true)]
		public async Task RestoreTo_OtherFolderAndName_RemovesTrashEntry(bool crossDevice, bool directory)
		{
			var original = Path.Combine(_home, "entry");
			if (directory)
				WriteFile(original, "child", "data");
			else
				WriteFile(_home, "entry", "data");
			var item = Single(await _service.TrashAsync([original])).Item!;
			if (crossDevice)
				ForceCrossDevice(item);
			var destination = Path.Combine(_home, "elsewhere", "renamed");

			var result = await _service.RestoreToAsync(item, destination);

			Assert.IsTrue(result.Succeeded, result.ErrorMessage);
			Assert.AreEqual(destination, result.ResultPath);
			Assert.AreEqual("data", File.ReadAllText(directory ? Path.Combine(destination, "child") : destination));
			Assert.IsFalse(File.Exists(original) || Directory.Exists(original));
			Assert.IsFalse(File.Exists(item.TrashedPath) || Directory.Exists(item.TrashedPath));
			Assert.IsFalse(File.Exists(item.TrashId));
		}

		[TestMethod]
		public async Task RestoreTo_Collision_FailKeepsEverything()
		{
			var item = await TrashFileAsync();
			var destination = WriteFile(Path.Combine(_home, "target"), "a.txt", "existing");

			var result = await _service.RestoreToAsync(item, destination);

			Assert.IsFalse(result.Succeeded);
			Assert.AreEqual("existing", File.ReadAllText(destination));
			Assert.AreEqual("trashed", File.ReadAllText(item.TrashedPath));
			Assert.IsTrue(File.Exists(item.TrashId));
		}

		[TestMethod]
		public async Task RestoreTo_Collision_KeepBothUsesAUniqueName()
		{
			var item = await TrashFileAsync();
			var destination = WriteFile(Path.Combine(_home, "target"), "a.txt", "existing");

			var result = await _service.RestoreToAsync(item, destination, TrashRestoreConflictBehavior.KeepBoth);

			Assert.IsTrue(result.Succeeded, result.ErrorMessage);
			Assert.AreEqual(Path.Combine(_home, "target", "a (2).txt"), result.ResultPath);
			Assert.AreEqual("existing", File.ReadAllText(destination));
			Assert.AreEqual("trashed", File.ReadAllText(result.ResultPath!));
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task RestoreTo_Collision_ReplaceReplacesAFile(bool crossDevice)
		{
			var item = await TrashFileAsync();
			var destination = WriteFile(Path.Combine(_home, "target"), "a.txt", "existing");
			if (crossDevice)
				ForceCrossDevice(item);

			var result = await _service.RestoreToAsync(item, destination, TrashRestoreConflictBehavior.Replace);

			Assert.IsTrue(result.Succeeded, result.ErrorMessage);
			Assert.AreEqual(destination, result.ResultPath);
			Assert.AreEqual("trashed", File.ReadAllText(destination));
			Assert.IsFalse(File.Exists(item.TrashedPath));
			Assert.IsEmpty(Directory.GetFileSystemEntries(Path.Combine(_home, "target"), ".files-*"));
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task RestoreTo_Collision_ReplaceNeverDeletesAFolder(bool trashedIsFolder)
		{
			var original = Path.Combine(_home, "entry");
			var destination = Path.Combine(_home, "target", "entry");
			if (trashedIsFolder)
			{
				WriteFile(original, "child", "trashed");
				WriteFile(Path.GetDirectoryName(destination)!, "entry", "existing");
			}
			else
			{
				WriteFile(_home, "entry", "trashed");
				WriteFile(destination, "child", "existing");
			}
			var item = Single(await _service.TrashAsync([original])).Item!;

			var result = await _service.RestoreToAsync(item, destination, TrashRestoreConflictBehavior.Replace);

			Assert.IsTrue(result.Succeeded, result.ErrorMessage);
			Assert.AreNotEqual(destination, result.ResultPath);
			Assert.AreEqual("existing", File.ReadAllText(trashedIsFolder ? destination : Path.Combine(destination, "child")));
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task RestoreTo_CrossDeviceFailure_KeepsExistingFileAndTrash(bool replace)
		{
			var item = await TrashFileAsync();
			var folder = Path.Combine(_home, "target");
			Directory.CreateDirectory(folder);
			var destination = Path.Combine(folder, "a.txt");
			if (replace)
				File.WriteAllText(destination, "existing");
			// Replacing fails when the finished copy is published; otherwise another program takes the name during the copy
			ForceCrossDevice(item, stagedRenameError: 13, temporaryCreated: replace ? null : () => File.WriteAllText(destination, "existing"));

			var result = await _service.RestoreToAsync(item, destination, replace ? TrashRestoreConflictBehavior.Replace : TrashRestoreConflictBehavior.Fail);

			Assert.IsFalse(result.Succeeded);
			Assert.AreEqual("existing", File.ReadAllText(destination));
			Assert.AreEqual("trashed", File.ReadAllText(item.TrashedPath));
			Assert.IsTrue(File.Exists(item.TrashId));
			Assert.IsEmpty(Directory.GetFileSystemEntries(folder, ".files-*"));
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task RestoreTo_CrossDeviceCancellation_KeepsExistingFileAndTrash(bool replace)
		{
			var item = await TrashFileAsync();
			var folder = Path.Combine(_home, "target");
			Directory.CreateDirectory(folder);
			var destination = Path.Combine(folder, "a.txt");
			if (replace)
				File.WriteAllText(destination, "existing");
			using var cancellation = new CancellationTokenSource();
			ForceCrossDevice(item, temporaryCreated: cancellation.Cancel);

			try
			{
				await _service.RestoreToAsync(item, destination, TrashRestoreConflictBehavior.Replace, cancellation.Token);
				Assert.Fail("The restore should have been cancelled.");
			}
			catch (OperationCanceledException)
			{
			}

			Assert.AreEqual(replace, File.Exists(destination));
			if (replace)
				Assert.AreEqual("existing", File.ReadAllText(destination));
			Assert.AreEqual("trashed", File.ReadAllText(item.TrashedPath));
			Assert.IsTrue(File.Exists(item.TrashId));
			Assert.IsEmpty(Directory.GetFileSystemEntries(folder, ".files-*"));
		}

		[TestMethod]
		public async Task RestoreTo_RelativeOrTrashDestination_IsRejected()
		{
			var item = await TrashFileAsync();

			foreach (var destination in new[] { "relative.txt", Path.Combine(HomeTrash, "files", "other.txt"), "/" })
			{
				var result = await _service.RestoreToAsync(item, destination);

				Assert.IsFalse(result.Succeeded, destination);
			}

			Assert.AreEqual("trashed", File.ReadAllText(item.TrashedPath));
			Assert.IsTrue(File.Exists(item.TrashId));
		}
	}
}
