// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Files.Platform.Abstractions.FileOperations;
using Files.Platform.Posix.FileOperations;
using Files.Platform.Posix.Native;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.FileOperations
{
	/// <summary>
	/// Cases in which a copy or move could lose or damage the user's files.
	/// </summary>
	[TestClass]
	[SupportedOSPlatform("linux")]
	public sealed class DataSafetyTests : FileOperationsTestBase
	{
		private static readonly PosixFileOperationsService CrossDevice = new((_, _) => false);

		internal static (int ExitCode, string Output) Run(string file, params string[] arguments)
		{
			var info = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true };
			foreach (var argument in arguments)
				info.ArgumentList.Add(argument);
			using var process = Process.Start(info)!;
			var output = process.StandardOutput.ReadToEnd();
			process.WaitForExit();
			return (process.ExitCode, output.Trim());
		}

		[TestMethod]
		public async Task Move_CrossDevice_LinkWithTargetThatIsNotUtf8_IsNotDamaged()
		{
			var link = Path.Combine(Src, "link");
			Assert.AreEqual(0, Run("sh", "-c", "ln -s \"$(printf 'caf\\351.txt')\" \"$1\"", "sh", link).ExitCode);

			var result = (await CrossDevice.MoveAsync([link], Dst))[0];

			// Either the link arrives unchanged or it stays where it was; a changed target would point to nothing
			var remaining = result.Succeeded ? Path.Combine(Dst, "link") : link;
			Assert.AreEqual("636166e92e747874", Run("sh", "-c", "readlink -n \"$1\" | od -An -tx1 | tr -d ' \\n'", "sh", remaining).Output);
			Assert.IsFalse(!result.Succeeded && FileSystemEntry.GetKind(Path.Combine(Dst, "link")) != EntryKind.None);
		}

		[TestMethod]
		public async Task Copy_FolderThatCannotBeReadToTheEnd_IsReportedAsFailed()
		{
			// A folder whose listing starts to fail while it is open, as on a network share that goes away: the kernel refuses to list
			// map_files of a process that may not be inspected any more.
			if (RunningAsRoot())
				Assert.Inconclusive("root may inspect every process");

			var program = Path.Combine(Src, "sleep");
			File.Copy(File.ResolveLinkTarget("/bin/sleep", true)?.FullName ?? "/bin/sleep", program);
			File.SetUnixFileMode(program, UnixFileMode.UserExecute);
			var info = new ProcessStartInfo("/bin/sh") { RedirectStandardInput = true };
			info.ArgumentList.Add("-c");
			info.ArgumentList.Add("read line; exec \"$0\" 60");
			info.ArgumentList.Add(program);
			using var process = Process.Start(info)!;
			try
			{
				using var directory = DirectoryHandle.OpenPath($"/proc/{process.Id}");
				using var listing = DirectoryHandle.OpenChild(directory.Descriptor, "map_files", "map_files");
				Assert.IsNotEmpty(listing.ListNames());

				process.StandardInput.WriteLine();
				for (var i = 0; i < 200 && File.ReadAllText($"/proc/{process.Id}/comm").Trim() != "sleep"; i++)
					await Task.Delay(10);

				Assert.Throws<Exception>(() => listing.ListNames());
			}
			finally
			{
				process.Kill();
			}
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task CopyAndMove_SparseFile_StaysSparse(bool move)
		{
			const long size = 64L * 1024 * 1024;
			var source = Path.Combine(Src, "disk.img");
			using (var stream = new FileStream(source, FileMode.CreateNew))
			{
				stream.Write("start"u8);
				stream.Position = size / 2;
				stream.Write("middle"u8);
				stream.SetLength(size);
			}

			static long Allocated(string path) => long.Parse(Run("stat", "-c", "%b", path).Output) * 512;
			var expected = Run("sha256sum", source).Output.Split(' ')[0];
			var before = Allocated(source);
			if (before > size / 4)
				Assert.Inconclusive("The temporary folder does not support sparse files.");

			var service = new PosixFileOperationsService((_, _) => false, new PosixFileOperationsHooks { CloneError = _ => 95 });
			var result = (move ? await service.MoveAsync([source], Dst) : await service.CopyAsync([source], Dst))[0];

			Assert.IsTrue(result.Succeeded, result.ErrorMessage);
			var copy = Path.Combine(Dst, "disk.img");
			Assert.AreEqual(size, new FileInfo(copy).Length);
			Assert.AreEqual(expected, Run("sha256sum", copy).Output.Split(' ')[0]);
			Assert.IsLessThan(size / 4, Allocated(copy));
		}

		[TestMethod]
		public async Task Move_CrossDevice_KeepsAttributesOfFilesAndFolders()
		{
			var folder = Path.Combine(Src, "folder");
			var file = Write(Path.Combine(folder, "file.txt"));
			if (!SetAttribute(folder, "folder comment") || !SetAttribute(file, "file comment"))
				Assert.Inconclusive("The temporary folder does not support extended attributes.");
			File.SetUnixFileMode(file, UnixFileMode.UserRead);

			var result = (await CrossDevice.MoveAsync([folder], Dst))[0];

			Assert.IsTrue(result.Succeeded, result.ErrorMessage);
			Assert.AreEqual("folder comment", GetAttribute(Path.Combine(Dst, "folder")));
			Assert.AreEqual("file comment", GetAttribute(Path.Combine(Dst, "folder", "file.txt")));
			Assert.AreEqual(UnixFileMode.UserRead, File.GetUnixFileMode(Path.Combine(Dst, "folder", "file.txt")));
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task CopyAndMove_ErrorReportedWhenTheCopyIsClosed_KeepsSourceAndOldDestination(bool move)
		{
			var source = Write(Path.Combine(Src, "a.txt"), "new");
			var destination = Write(Path.Combine(Dst, "a.txt"), "old");
			var service = new PosixFileOperationsService((_, _) => false, new PosixFileOperationsHooks { CloseError = _ => 122 });

			var options = Resolving(ConflictAction.Overwrite);
			var result = (move ? await service.MoveAsync([source], Dst, options) : await service.CopyAsync([source], Dst, options))[0];

			Assert.AreEqual(FileOperationErrorKind.NoSpace, result.ErrorKind);
			Assert.AreEqual("new", File.ReadAllText(source));
			Assert.AreEqual("old", File.ReadAllText(destination));
			Assert.HasCount(1, Directory.GetFileSystemEntries(Dst));
		}

		[TestMethod]
		[DataRow(28, FileOperationErrorKind.NoSpace)]
		[DataRow(27, FileOperationErrorKind.FileTooLarge)]
		[DataRow(30, FileOperationErrorKind.ReadOnlyDrive)]
		[DataRow(13, FileOperationErrorKind.AccessDenied)]
		[DataRow(5, FileOperationErrorKind.DriveUnavailable)]
		[DataRow(107, FileOperationErrorKind.DriveUnavailable)]
		[DataRow(116, FileOperationErrorKind.DriveUnavailable)]
		public async Task Copy_DriveThatFails_NamesTheReason(int errno, FileOperationErrorKind expected)
		{
			var source = Write(Path.Combine(Src, "a.txt"), "content");
			var service = new PosixFileOperationsService(null, new PosixFileOperationsHooks { CloseError = _ => errno });

			Assert.AreEqual(expected, (await service.CopyAsync([source], Dst))[0].ErrorKind);
			Assert.IsEmpty(Directory.GetFileSystemEntries(Dst));
		}

		[TestMethod]
		[DataRow(1, FileOperationErrorKind.LinksNotSupported)] // FAT
		[DataRow(95, FileOperationErrorKind.LinksNotSupported)] // SMB
		[DataRow(38, FileOperationErrorKind.LinksNotSupported)] // FUSE
		[DataRow(13, FileOperationErrorKind.AccessDenied)]
		[DataRow(30, FileOperationErrorKind.ReadOnlyDrive)]
		public async Task CopyOrMove_LinkThatCannotBeStored_NamesTheReasonAndCopiesTheRest(int errno, FileOperationErrorKind expected)
		{
			foreach (var move in new[] { false, true })
			{
				var folder = Path.Combine(Src, "folder" + move);
				Write(Path.Combine(folder, "a.txt"), "content");
				var link = Path.Combine(folder, "link");
				File.CreateSymbolicLink(link, "target");
				var service = new PosixFileOperationsService((_, _) => false, new PosixFileOperationsHooks { SymlinkError = _ => errno });

				var result = (move ? await service.MoveAsync([folder], Dst) : await service.CopyAsync([folder], Dst))[0];

				Assert.AreEqual(expected, result.ErrorKind, result.ErrorMessage);
				Assert.AreEqual("target", new FileInfo(link).LinkTarget);
				Assert.AreEqual("content", File.ReadAllText(Path.Combine(Dst, Path.GetFileName(folder), "a.txt")));
			}
		}

		// CI mounts such a drive (see ci-linux.yml)
		[TestMethod]
		public async Task ReadOnlyDrive_IsNamedAsTheReason()
		{
			var drive = Environment.GetEnvironmentVariable("FILES_TEST_READ_ONLY_DIR");
			if (string.IsNullOrEmpty(drive))
				Assert.Inconclusive("FILES_TEST_READ_ONLY_DIR is not set");
			var file = Write(Path.Combine(Src, "a.txt"));
			var onDrive = Path.Combine(drive, "kept.txt");
			var service = new PosixFileOperationsService();

			FileOperationItemResult[] results =
			[
				(await service.CopyAsync([file], drive))[0],
				(await service.CopyAsync([Src], drive))[0],
				(await service.MoveAsync([onDrive], Dst))[0],
				(await service.DeleteAsync([onDrive]))[0],
				await service.RenameAsync(onDrive, "other.txt"),
				await service.CreateFolderAsync(drive, "new"),
				await service.CreateFileAsync(drive, "new"),
			];

			foreach (var result in results)
				Assert.AreEqual(FileOperationErrorKind.ReadOnlyDrive, result.ErrorKind, result.ErrorMessage);
			Assert.IsTrue(File.Exists(onDrive));
		}

		// CI locks such a folder with chattr +i (see ci-linux.yml), which only root can do
		[TestMethod]
		public async Task Copy_LinkToALockedFolder_DoesNotBlameTheDrive()
		{
			var locked = Environment.GetEnvironmentVariable("FILES_TEST_LOCKED_DIR");
			if (string.IsNullOrEmpty(locked))
				Assert.Inconclusive("FILES_TEST_LOCKED_DIR is not set");
			var link = Path.Combine(Src, "link");
			File.CreateSymbolicLink(link, "target");
			var file = Write(Path.Combine(Src, "a.txt"));

			foreach (var result in await new PosixFileOperationsService().CopyAsync([link, file], locked))
				Assert.AreEqual(FileOperationErrorKind.AccessDenied, result.ErrorKind, result.ErrorMessage);
			Assert.IsEmpty(Directory.GetFileSystemEntries(locked));
		}

		[TestMethod]
		public async Task Copy_FileTooLargeWhileWriting_NamesTheReason()
		{
			// .NET reports EFBIG from a write like this, not as an IOException
			var source = Write(Path.Combine(Src, "a.txt"), "content");
			var service = new PosixFileOperationsService(null, new PosixFileOperationsHooks { TemporaryFileCreated = _ => throw new ArgumentOutOfRangeException("value") });

			Assert.AreEqual(FileOperationErrorKind.FileTooLarge, (await service.CopyAsync([source], Dst))[0].ErrorKind);
			Assert.IsEmpty(Directory.GetFileSystemEntries(Dst));
		}

		[TestMethod]
		[DataRow("file")]
		[DataRow("link")]
		[DataRow("folder")]
		public async Task Move_CrossDevice_DriveThatCannotStoreTheItem_KeepsTheSource(string kind)
		{
			// The drive was unplugged, turned read-only or lost its server after the copy got its name
			var source = Path.Combine(Src, "item");
			if (kind == "link")
				File.CreateSymbolicLink(source, "target");
			else
				Write(kind == "folder" ? Path.Combine(source, "a.txt") : source, "content");
			var service = new PosixFileOperationsService((_, _) => false, new PosixFileOperationsHooks
			{
				SyncError = path => kind == "folder" && Path.GetFileName(path) == "item" ? null : 5,
			});

			var result = (await service.MoveAsync([source], Dst))[0];

			Assert.IsFalse(result.Succeeded);
			if (kind == "link")
				Assert.AreEqual("target", new FileInfo(source).LinkTarget);
			else
				Assert.AreEqual("content", File.ReadAllText(kind == "folder" ? Path.Combine(source, "a.txt") : source));
		}

		[TestMethod]
		[DataRow(false, false)]
		[DataRow(false, true)]
		[DataRow(true, false)]
		[DataRow(true, true)]
		public async Task ServerThatCutsOffTheFileWithoutAnError_FailsAndKeepsTheFiles(bool move, bool replace)
		{
			// An FTP server that is full, through GVfs: writing, syncing and closing succeed, and only the size tells
			var source = Write(Path.Combine(Src, "a.txt"), "content");
			if (replace)
				Write(Path.Combine(Dst, "a.txt"), "old");
			void CutOff() => File.WriteAllText(Directory.GetFiles(Dst, "*.part").Single(), "con");
			var service = new PosixFileOperationsService((_, _) => false, new PosixFileOperationsHooks
			{
				CloseError = _ =>
				{
					if (replace)
						CutOff();
					return null;
				},
				// It can also become known only now
				RenameError = (name, _, _) =>
				{
					if (!replace && name.EndsWith(".part", StringComparison.Ordinal))
						CutOff();
					return null;
				},
			});
			var options = new FileOperationOptions { ConflictResolver = _ => ValueTask.FromResult(new ConflictResolution(ConflictAction.Overwrite, true)) };

			var result = (move ? await service.MoveAsync([source], Dst, options) : await service.CopyAsync([source], Dst, options))[0];

			Assert.AreEqual(FileOperationErrorKind.VerificationFailed, result.ErrorKind);
			Assert.AreEqual("content", File.ReadAllText(source));
			CollectionAssert.AreEqual(replace ? new[] { "old" } : [], Directory.GetFileSystemEntries(Dst).Select(File.ReadAllText).ToArray());
		}

		[TestMethod]
		public async Task Copy_NameTheDriveRefuses_IsReportedAsInvalidName()
		{
			var source = Write(Path.Combine(Src, "a:b.txt"), "content");
			var service = new PosixFileOperationsService(null, new PosixFileOperationsHooks { RenameError = (_, _, _) => 22, LinkError = (_, _) => 22 });

			var result = (await service.CopyAsync([source], Dst))[0];

			Assert.AreEqual(FileOperationErrorKind.InvalidName, result.ErrorKind);
			Assert.IsEmpty(Directory.GetFileSystemEntries(Dst));
		}

		[TestMethod]
		public async Task Move_CrossDevice_GroupThatCannotBeKept_GivesNobodyNewAccess()
		{
			var folder = Path.Combine(Src, "folder");
			Directory.CreateDirectory(folder);
			var shared = Write(Path.Combine(folder, "shared.txt"), "group only");
			var open = Write(Path.Combine(folder, "open.txt"), "everyone may read");
			File.SetUnixFileMode(shared, (UnixFileMode)0b110_110_000);
			File.SetUnixFileMode(open, (UnixFileMode)0b110_110_100);
			File.SetUnixFileMode(folder, (UnixFileMode)0b111_111_000);
			var service = new PosixFileOperationsService((_, _) => false, new PosixFileOperationsHooks { AccessCopyFails = _ => true });

			var result = (await service.MoveAsync([folder], Dst))[0];

			Assert.IsTrue(result.Succeeded, result.ErrorMessage);
			var moved = Path.Combine(Dst, "folder");
			Assert.AreEqual((UnixFileMode)0b111_000_000, File.GetUnixFileMode(moved));
			Assert.AreEqual((UnixFileMode)0b110_000_000, File.GetUnixFileMode(Path.Combine(moved, "shared.txt")));
			Assert.AreEqual((UnixFileMode)0b110_100_100, File.GetUnixFileMode(Path.Combine(moved, "open.txt")));
		}

		[TestMethod]
		[DataRow(false, false, false)]
		[DataRow(false, false, true)]
		[DataRow(true, false, false)]
		[DataRow(true, false, true)]
		[DataRow(true, true, false)]
		[DataRow(true, true, true)]
		public async Task Replace_SameNameFromTwoFolders_ReplacesTheOldFileButNotTheNewOne(bool move, bool sameDevice, bool insideFolder)
		{
			// Two selected items of one name, as in search results: files, or folders that are merged
			var name = insideFolder ? "folder" : "a.txt";
			var file = insideFolder ? Path.Combine("folder", "a.txt") : "a.txt";
			Write(Path.Combine(Src, "x", file), "first");
			Write(Path.Combine(Src, "y", file), "second");
			if (!insideFolder)
				Write(Path.Combine(Dst, file), "old");
			string[] sources = [Path.Combine(Src, "x", name), Path.Combine(Src, "y", name)];
			var service = new PosixFileOperationsService((_, _) => sameDevice);
			var options = Resolving(ConflictAction.Overwrite);

			var results = move ? await service.MoveAsync(sources, Dst, options) : await service.CopyAsync(sources, Dst, options);

			Assert.IsTrue(results.All(result => result.Succeeded), string.Join("; ", results.Select(result => result.ErrorMessage)));
			var contents = Directory.GetFiles(Dst, "*", SearchOption.AllDirectories).Select(File.ReadAllText).Order(StringComparer.Ordinal).ToArray();
			CollectionAssert.AreEqual(new[] { "first", "second" }, contents);
		}

		[TestMethod]
		public async Task Replace_NamesThatDifferOnlyInLetterCaseOnANormalDrive_StillReplacesBoth()
		{
			string[] sources = [Write(Path.Combine(Src, "Photo.jpg"), "new 1"), Write(Path.Combine(Src, "photo.jpg"), "new 2")];
			Write(Path.Combine(Dst, "Photo.jpg"), "old");
			Write(Path.Combine(Dst, "photo.jpg"), "old");

			await new PosixFileOperationsService().CopyAsync(sources, Dst, Resolving(ConflictAction.Overwrite));

			CollectionAssert.AreEqual(new[] { "new 1", "new 2" }, Directory.GetFiles(Dst).Select(File.ReadAllText).Order(StringComparer.Ordinal).ToArray());
		}

		[TestMethod]
		public void CopyAccess_GroupThatCannotBeKept_NeverOpensTheCopy()
		{
			// The journal folder belongs to a group this user cannot give files to, and has an access list
			const string journal = "/var/log/journal";
			if (RunningAsRoot() || !Directory.Exists(journal))
				Assert.Inconclusive("needs a normal user and " + journal);
			var copy = Path.Combine(Dst, "copy");
			Directory.CreateDirectory(copy, (UnixFileMode)0b111_000_000);
			using var source = DirectoryHandle.OpenChild(PosixNative.AtFdCwd, journal, journal);
			using var destination = DirectoryHandle.OpenChild(PosixNative.AtFdCwd, copy, copy);

			if (PosixNative.TryCopyAccess(source.Descriptor, destination.Descriptor))
				Assert.Inconclusive("the group of " + journal + " could be kept");

			Assert.AreEqual((UnixFileMode)0b111_000_000, File.GetUnixFileMode(copy));
		}

		private static bool SetAttribute(string path, string value)
			=> Files.Platform.Linux.Native.XattrNative.Set(path, "user.xdg.comment", System.Text.Encoding.UTF8.GetBytes(value), out _);

		private static string? GetAttribute(string path)
			=> Files.Platform.Linux.Native.XattrNative.Get(path, "user.xdg.comment", out _) is { } bytes ? System.Text.Encoding.UTF8.GetString(bytes) : null;
	}
}
