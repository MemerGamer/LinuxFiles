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
	/// Copies and moves to drives that other systems use (USB sticks, Windows partitions). Such drives need a mount, so CI prepares
	/// them (see ci-linux.yml) and passes the folders in environment variables; without them the tests are inconclusive.
	/// </summary>
	[TestClass]
	[SupportedOSPlatform("linux")]
	public sealed class ForeignDriveTests : FileOperationsTestBase
	{
		/// <summary>A drive that does not tell upper from lower case.</summary>
		private const string CaseInsensitiveVariable = "FILES_TEST_CASE_INSENSITIVE_DIR";

		/// <summary>A FAT drive that everyone may write to but that belongs to root, as a line in fstab without uid mounts it.</summary>
		private const string SharedVariable = "FILES_TEST_SHARED_DRIVE_DIR";

		private string _drive = string.Empty;

		private string OpenDrive(string variable)
		{
			var folder = Environment.GetEnvironmentVariable(variable);
			if (string.IsNullOrEmpty(folder))
				Assert.Inconclusive($"{variable} is not set");
			_drive = Path.Combine(folder, "test-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(_drive);
			return _drive;
		}

		[TestCleanup]
		public void CleanDrive()
		{
			if (_drive.Length > 0)
				Directory.Delete(_drive, true);
		}

		private static string[] Contents(string folder)
			=> Directory.GetFiles(folder).Select(File.ReadAllText).Order(StringComparer.Ordinal).ToArray();

		[TestMethod]
		public async Task Rename_OnlyLetterCase_ChangesTheName()
		{
			var file = Write(Path.Combine(OpenDrive(CaseInsensitiveVariable), "longer name.txt"), "content");

			var result = await new PosixFileOperationsService().RenameAsync(file, "Longer Name.txt");

			Assert.IsTrue(result.Succeeded, result.ErrorMessage);
			CollectionAssert.AreEqual(new[] { "Longer Name.txt" }, Directory.GetFiles(_drive).Select(Path.GetFileName).ToArray());
		}

		[TestMethod]
		public async Task Rename_OnlyLetterCase_FailingHalfway_KeepsTheOldName()
		{
			var file = Write(Path.Combine(OpenDrive(CaseInsensitiveVariable), "longer name.txt"), "content");
			var hooks = new PosixFileOperationsHooks { RenameError = (_, destination, _) => destination == "Longer Name.txt" ? 5 : null };

			var result = await new PosixFileOperationsService(null, hooks).RenameAsync(file, "Longer Name.txt");

			Assert.IsFalse(result.Succeeded);
			CollectionAssert.AreEqual(new[] { "longer name.txt" }, Directory.GetFiles(_drive).Select(Path.GetFileName).ToArray());
		}

		[TestMethod]
		[DataRow(false, false)]
		[DataRow(false, true)]
		[DataRow(true, false)]
		[DataRow(true, true)]
		public async Task Replace_NamesThatDifferOnlyInLetterCase_KeepsBothFiles(bool move, bool insideFolder)
		{
			var drive = OpenDrive(CaseInsensitiveVariable);
			var folder = Path.Combine(Src, "folder");
			string[] files = [Write(Path.Combine(folder, "Photo.jpg"), "first"), Write(Path.Combine(folder, "photo.jpg"), "second")];
			Directory.CreateDirectory(Path.Combine(drive, "folder"));
			var service = new PosixFileOperationsService();
			var options = Resolving(ConflictAction.Overwrite);
			string[] sources = insideFolder ? [folder] : files;

			var results = move ? await service.MoveAsync(sources, drive, options) : await service.CopyAsync(sources, drive, options);

			Assert.IsTrue(results.All(result => result.Succeeded), string.Join("; ", results.Select(result => result.ErrorMessage)));
			CollectionAssert.AreEqual(new[] { "first", "second" }, Contents(insideFolder ? Path.Combine(drive, "folder") : drive));
		}

		[TestMethod]
		public async Task Replace_ExistingFileOnCaseInsensitiveDrive_IsStillReplaced()
		{
			var drive = OpenDrive(CaseInsensitiveVariable);
			Write(Path.Combine(drive, "photo.jpg"), "old");
			var source = Write(Path.Combine(Src, "Photo.jpg"), "new");

			var result = (await new PosixFileOperationsService().CopyAsync([source], drive, Resolving(ConflictAction.Overwrite)))[0];

			Assert.IsTrue(result.Succeeded, result.ErrorMessage);
			CollectionAssert.AreEqual(new[] { "new" }, Contents(drive));
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task CopyAndMove_ToDriveOfAnotherOwner_Works(bool move)
		{
			var drive = OpenDrive(SharedVariable);
			var folder = Path.Combine(Src, "folder");
			var file = Write(Path.Combine(folder, "a.txt"), "content");
			File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
			var service = new PosixFileOperationsService();

			var result = move ? (await service.MoveAsync([folder], drive))[0] : (await service.CopyAsync([folder], drive))[0];

			Assert.IsTrue(result.Succeeded, result.ErrorMessage);
			CollectionAssert.AreEqual(new[] { "content" }, Contents(Path.Combine(drive, "folder")));
			Assert.AreEqual(!move, File.Exists(file));
		}
	}
}
