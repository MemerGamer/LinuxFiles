// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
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
	/// Replacing files on servers, and temporary files that stay on them, without a server. <see cref="FtpServerTests"/> uses a real one.
	/// </summary>
	[TestClass]
	[SupportedOSPlatform("linux")]
	public sealed class ServerReplaceTests : FileOperationsTestBase
	{
		private string Notes => Path.Combine(Root, "state", "leftovers");

		private PosixFileOperationsService Service(PosixFileOperationsHooks hooks) => new((_, _) => false, hooks, () => Notes);

		private static Dictionary<string, string> Contents(string folder)
			=> Directory.GetFiles(folder).ToDictionary(path => Path.GetFileName(path), File.ReadAllText);

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task Replace_ServerThatRefusesEveryRename_PutsTheOldFileBack(bool move)
		{
			var source = Write(Path.Combine(Src, "a.txt"), "new");
			Write(Path.Combine(Dst, "a.txt"), "old");
			var service = Service(new PosixFileOperationsHooks
			{
				IsServer = _ => true,
				RenameError = (from, to, _) => to == "a.txt" && from.EndsWith(".part", StringComparison.Ordinal) ? 5 : null,
			});

			var options = Resolving(ConflictAction.Overwrite);
			var result = (move ? await service.MoveAsync([source], Dst, options) : await service.CopyAsync([source], Dst, options))[0];

			Assert.AreEqual(FileOperationErrorKind.DriveUnavailable, result.ErrorKind, result.ErrorMessage);
			Assert.AreEqual("new", File.ReadAllText(source));
			CollectionAssert.AreEqual(new Dictionary<string, string> { ["a.txt"] = "old" }, Contents(Dst));
		}

		[TestMethod]
		public async Task Replace_ServerThatIsGoneHalfway_SaysWhereTheOldFileIs()
		{
			var source = Write(Path.Combine(Src, "a.txt"), "new");
			Write(Path.Combine(Dst, "a.txt"), "old");
			var service = Service(new PosixFileOperationsHooks { IsServer = _ => true, RenameError = (_, to, _) => to == "a.txt" ? 5 : null });

			var result = (await service.CopyAsync([source], Dst, Resolving(ConflictAction.Overwrite)))[0];

			Assert.AreEqual(FileOperationErrorKind.OldFileRenamed, result.ErrorKind, result.ErrorMessage);
			Assert.AreEqual("old", File.ReadAllText(result.ErrorPath!));
			Assert.IsTrue(Path.GetFileName(result.ErrorPath!).StartsWith("a.txt.old-", StringComparison.Ordinal));
			Assert.HasCount(1, Directory.GetFiles(Dst));
		}

		[TestMethod]
		public async Task Replace_LocalDriveThatRefuses_DoesNotTouchTheOldFile()
		{
			var source = Write(Path.Combine(Src, "a.txt"), "new");
			Write(Path.Combine(Dst, "a.txt"), "old");
			var renamed = new List<string>();
			var service = Service(new PosixFileOperationsHooks { RenameError = (from, _, _) => { renamed.Add(from); return 1; } });

			var result = (await service.CopyAsync([source], Dst, Resolving(ConflictAction.Overwrite)))[0];

			Assert.AreEqual(FileOperationErrorKind.AccessDenied, result.ErrorKind);
			Assert.HasCount(1, renamed);
			CollectionAssert.AreEqual(new Dictionary<string, string> { ["a.txt"] = "old" }, Contents(Dst));
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task TemporaryFileThatStays_IsRemovedByTheNextTransferAndOnlyIt(bool server)
		{
			var folder = Path.Combine(Src, "folder");
			var source = Write(Path.Combine(folder, "a.txt"));
			// Another computer may be uploading this one, and a rename can leave an item of the user under such a name
			var foreign = Write(Path.Combine(Dst, $".files-{Guid.NewGuid():N}.part"), "foreign");
			var link = Path.Combine(Root, "link");
			Directory.CreateSymbolicLink(link, Dst);
			var gone = true;
			var hooks = new PosixFileOperationsHooks { IsServer = _ => server, CloseError = _ => gone ? 5 : null, TemporaryStays = _ => gone };

			Assert.IsFalse((await Service(hooks).CopyAsync([folder], link))[0].Succeeded);
			Assert.HasCount(1, Directory.GetFiles(Path.Combine(Dst, "folder"), ".files-*"));
			Assert.HasCount(1, Directory.GetFiles(Notes));

			// Still gone, so it stays noted
			Directory.Delete(Src, true);
			gone = false;
			var next = (await Service(hooks).CopyAsync([Write(Path.Combine(Src, "b.txt"), "next")], Dst))[0];

			Assert.IsTrue(next.Succeeded, next.ErrorMessage);
			Assert.IsEmpty(Directory.GetFiles(Path.Combine(Dst, "folder")));
			CollectionAssert.AreEquivalent(new Dictionary<string, string> { [Path.GetFileName(foreign)] = "foreign", ["b.txt"] = "next" }, Contents(Dst));
			Assert.IsEmpty(Directory.GetFiles(Notes));
		}

		[TestMethod]
		public async Task TemporaryFileThatIsBeingWritten_IsLeftAlone()
		{
			// Two copies to one server at the same time, as from two windows or two running copies of the app
			var source = Write(Path.Combine(Src, "a.txt"));
			var other = Write(Path.Combine(Src, "b.txt"));
			var plain = new PosixFileOperationsHooks { IsServer = _ => true };
			var service = Service(new PosixFileOperationsHooks
			{
				IsServer = _ => true,
				TemporaryFileCreated = path =>
				{
					Assert.IsTrue(Service(plain).CopyAsync([other], Dst).GetAwaiter().GetResult()[0].Succeeded);
					Assert.IsTrue(File.Exists(path));
				},
			});

			var result = (await service.CopyAsync([source], Dst))[0];

			Assert.IsTrue(result.Succeeded, result.ErrorMessage);
			Assert.HasCount(2, Directory.GetFiles(Dst));
			Assert.IsEmpty(Directory.GetFiles(Notes));
		}

		[TestMethod]
		public void Leftovers_OfAnotherDrive_StayNoted()
		{
			var leftovers = new LeftoverFiles(() => Notes);
			var file = Write(Path.Combine(Dst, "x.part"));
			leftovers.Add("/drive", Dst, "x.part")!.Dispose();

			leftovers.RemoveFrom("/other");
			Assert.IsTrue(File.Exists(file));
			Assert.HasCount(1, Directory.GetFiles(Notes));

			leftovers.RemoveFrom("/drive");
			Assert.IsFalse(File.Exists(file));
			Assert.IsEmpty(Directory.GetFiles(Notes));
		}

		[TestMethod]
		[DataRow("/run/user/1000/gvfs/ftp:host=a/folder", "/run/user/1000/gvfs/ftp:host=a", true)]
		[DataRow("/mnt/share/folder", "/mnt/share", true)]
		[DataRow("/media/stick/folder", "/media/stick", false)]
		[DataRow("/home/user", "/", false)]
		public void MountTable_TellsServersFromDrives(string path, string root, bool server)
		{
			var table = Path.Combine(Root, "mountinfo");
			File.WriteAllLines(table,
			[
				"1 0 8:1 / / rw - ext4 /dev/sda1 rw",
				"2 1 0:50 / /run/user/1000/gvfs rw - fuse.gvfsd-fuse gvfsd-fuse rw",
				"3 1 0:51 / /mnt/share rw - cifs //server/share rw",
				"4 1 8:17 / /media/stick rw - fuseblk /dev/sdb1 rw",
			]);
			var mounts = MountTable.Load(table);

			Assert.AreEqual(root, mounts.GetRoot(path));
			Assert.AreEqual(server, mounts.IsServer(path));
		}
	}
}
