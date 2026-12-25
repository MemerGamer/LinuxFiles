// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using Files.Platform.Abstractions.FileOperations;
using Files.Platform.Posix.FileOperations;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.FileOperations
{
	/// <summary>
	/// What a failed copy or move leaves at the destination is reported, so that the user can be told about it.
	/// </summary>
	[TestClass]
	[SupportedOSPlatform("linux")]
	public sealed class LeftAtDestinationTests : FileOperationsTestBase
	{
		private const UnixFileMode NoWriting = UnixFileMode.UserRead | UnixFileMode.UserExecute;

		private static PosixFileOperationsService CrossDevice(PosixFileOperationsHooks? hooks = null) => new((_, _) => false, hooks);

		private static void RequireUser()
		{
			if (RunningAsRoot())
				Assert.Inconclusive("Root bypasses file permissions.");
		}

		[TestMethod]
		[DataRow("file")]
		[DataRow("link")]
		[DataRow("folder")]
		public async Task Move_OriginalThatCannotBeRemoved_SaysWhereTheCopyIs(string kind)
		{
			RequireUser();
			var source = Path.Combine(Src, "item");
			if (kind == "file")
				Write(source);
			else if (kind == "link")
				File.CreateSymbolicLink(source, "target");
			else
				Write(Path.Combine(source, "sub", "a.txt"));
			if (kind == "folder")
			{
				File.SetUnixFileMode(Path.Combine(source, "sub"), NoWriting);
				File.SetUnixFileMode(source, NoWriting);
			}
			File.SetUnixFileMode(Src, NoWriting);

			var result = (await CrossDevice().MoveAsync([source], Dst))[0];

			Assert.AreEqual(FileOperationErrorKind.AccessDenied, result.ErrorKind, result.ErrorMessage);
			Assert.AreEqual(Path.Combine(Dst, "item"), result.CopiedTo);
			Assert.IsNull(result.IncompleteFolder);
			// Both are kept
			foreach (var item in new[] { source, result.CopiedTo })
			{
				if (kind == "link")
					Assert.AreEqual("target", new FileInfo(item!).LinkTarget);
				else
					Assert.AreEqual("content", File.ReadAllText(kind == "folder" ? Path.Combine(item!, "sub", "a.txt") : item!));
			}
		}

		[TestMethod]
		public async Task Move_KeptBothBesideAnExistingItem_NamesTheNewCopy()
		{
			RequireUser();
			var source = Write(Path.Combine(Src, "a.txt"));
			Write(Path.Combine(Dst, "a.txt"), "other");
			File.SetUnixFileMode(Src, NoWriting);

			var result = (await CrossDevice().MoveAsync([source], Dst, Resolving(ConflictAction.KeepBoth)))[0];

			Assert.AreNotEqual(Path.Combine(Dst, "a.txt"), result.CopiedTo);
			Assert.AreEqual("content", File.ReadAllText(result.CopiedTo!));
		}

		[TestMethod]
		public async Task Move_FolderWithSkippedItemThatCannotBeRemoved_IsNotCalledComplete()
		{
			RequireUser();
			var source = Path.Combine(Src, "folder");
			Write(Path.Combine(source, "sub", "same.txt"), "mine");
			Write(Path.Combine(source, "new.txt"));
			var target = Path.Combine(Dst, "folder");
			Write(Path.Combine(target, "sub", "same.txt"), "theirs");
			File.SetUnixFileMode(source, NoWriting);
			static ValueTask<ConflictResolution> SkipFiles(FileConflict conflict)
				=> ValueTask.FromResult(new ConflictResolution(conflict.SourceIsDirectory ? ConflictAction.Overwrite : ConflictAction.Skip, false));

			var result = (await CrossDevice().MoveAsync([source], Dst, new FileOperationOptions { ConflictResolver = SkipFiles }))[0];

			Assert.AreEqual(FileOperationErrorKind.AccessDenied, result.ErrorKind, result.ErrorMessage);
			Assert.IsNull(result.CopiedTo);
			Assert.AreEqual(target, result.IncompleteFolder);
			Assert.AreEqual("mine", File.ReadAllText(Path.Combine(source, "sub", "same.txt")));
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task CopyOrMove_FolderWithAFileThatFails_IsNamedAsIncomplete(bool move)
		{
			RequireUser();
			var source = Path.Combine(Src, "folder");
			Write(Path.Combine(source, "good.txt"));
			var secret = Write(Path.Combine(source, "sub", "secret.txt"));
			File.SetUnixFileMode(secret, UnixFileMode.None);
			var service = CrossDevice();

			var result = (move ? await service.MoveAsync([source], Dst) : await service.CopyAsync([source], Dst))[0];

			Assert.AreEqual(FileOperationErrorKind.AccessDenied, result.ErrorKind, result.ErrorMessage);
			Assert.AreEqual(Path.Combine(Dst, "folder"), result.IncompleteFolder);
			Assert.IsNull(result.CopiedTo);
			Assert.AreEqual("content", File.ReadAllText(Path.Combine(Dst, "folder", "good.txt")));
			Assert.IsTrue(File.Exists(secret));
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task CopyOrMove_FolderThatStopsRightAfterItWasCreated_IsNamedAsIncomplete(bool move)
		{
			var source = Path.Combine(Src, "folder");
			Write(Path.Combine(source, "a.txt"));
			var service = CrossDevice(new PosixFileOperationsHooks { DirectoryCreated = _ => throw new IOException("gone", 5) });

			var result = (move ? await service.MoveAsync([source], Dst) : await service.CopyAsync([source], Dst))[0];

			Assert.AreEqual(FileOperationErrorKind.DriveUnavailable, result.ErrorKind);
			Assert.AreEqual(Path.Combine(Dst, "folder"), result.IncompleteFolder);
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task CopyOrMove_NothingAtTheDestination_NamesNothing(bool move)
		{
			RequireUser();
			var file = Write(Path.Combine(Src, "a.txt"));
			var folder = Path.Combine(Src, "folder");
			Write(Path.Combine(folder, "b.txt"));
			File.SetUnixFileMode(Dst, NoWriting);
			var service = CrossDevice();

			var results = move ? await service.MoveAsync([file, folder], Dst) : await service.CopyAsync([file, folder], Dst);

			foreach (var result in results)
			{
				Assert.AreEqual(FileOperationStatus.Failed, result.Status);
				Assert.IsNull(result.CopiedTo);
				Assert.IsNull(result.IncompleteFolder);
			}
		}

		[TestMethod]
		public async Task CopyOrMove_ThatWorks_NamesNothing()
		{
			var folder = Path.Combine(Src, "folder");
			Write(Path.Combine(folder, "a.txt"));

			var copied = (await CrossDevice().CopyAsync([folder], Dst))[0];
			var moved = (await CrossDevice().MoveAsync([folder], Path.Combine(Dst, "folder")))[0];

			foreach (var result in new[] { copied, moved })
			{
				Assert.IsTrue(result.Succeeded, result.ErrorMessage);
				Assert.IsNull(result.CopiedTo);
				Assert.IsNull(result.IncompleteFolder);
			}
		}

		// CI mounts such a drive (see ci-linux.yml)
		[TestMethod]
		public async Task Move_FromAReadOnlyDrive_SaysWhereTheCopiesAre()
		{
			var drive = Environment.GetEnvironmentVariable("FILES_TEST_READ_ONLY_DIR");
			if (string.IsNullOrEmpty(drive))
				Assert.Inconclusive("FILES_TEST_READ_ONLY_DIR is not set");
			string[] sources = [Path.Combine(drive, "kept.txt"), Path.Combine(drive, "folder")];

			var results = await new PosixFileOperationsService().MoveAsync(sources, Dst);

			CollectionAssert.AreEqual(new[] { Path.Combine(Dst, "kept.txt"), Path.Combine(Dst, "folder") }, results.Select(result => result.CopiedTo).ToArray());
			foreach (var result in results)
				Assert.AreEqual(FileOperationErrorKind.ReadOnlyDrive, result.ErrorKind, result.ErrorMessage);
			Assert.IsTrue(File.Exists(Path.Combine(drive, "folder", "inside.txt")));
			Assert.IsTrue(File.Exists(Path.Combine(Dst, "folder", "inside.txt")));
		}
	}
}
