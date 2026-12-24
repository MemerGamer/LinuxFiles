// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Files.Platform.Abstractions;
using Files.Platform.Abstractions.FileOperations;
using Files.Platform.Abstractions.Trash;
using Files.Platform.MacOS;
using Files.Platform.Posix.FileOperations;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.Trash
{
	// TrashAsync is only exercised where it refuses: it goes through NSFileManager, which uses the real user trash.
	[TestClass]
	public sealed class MacOSTrashServiceTests
	{
		private string root = null!;
		private string trash = null!;
		private MacOSTrashService service = null!;

		[TestInitialize]
		public void Initialize()
		{
			root = Path.Combine(Path.GetTempPath(), $"mactrash-{Guid.NewGuid():N}");
			trash = Path.Combine(root, "home", ".Trash");
			Directory.CreateDirectory(trash);
			service = new MacOSTrashService(Path.Combine(root, "home"), new TestAppDataPaths(Path.Combine(root, "data")));
		}

		[TestCleanup]
		public void Cleanup()
		{
			try { Directory.Delete(root, recursive: true); }
			catch (IOException) { }
		}

		[TestMethod]
		public async Task ListAsyncDoesNotWalkDirectoriesTrashedByOtherApps()
		{
			var folder = Directory.CreateDirectory(Path.Combine(trash, "Project")).FullName;
			File.WriteAllBytes(Path.Combine(folder, "a.bin"), new byte[1000]);
			File.WriteAllBytes(Path.Combine(trash, "note.txt"), new byte[42]);

			var items = await service.ListAsync();

			var directory = items.Single(item => item.TrashedPath == folder);
			Assert.IsTrue(directory.IsDirectory);
			Assert.AreEqual(0, directory.Size, "A directory is not sized, so a large tree cannot stall the listing.");
			Assert.IsFalse(directory.IsValid, "The original location of an item trashed elsewhere is unknown.");
			Assert.AreEqual(42, items.Single(item => item.OriginalPath == "note.txt").Size);
		}

		[TestMethod]
		public async Task ListAsyncAndHasItemsAsyncIgnoreFinderBookkeepingFiles()
		{
			File.WriteAllText(Path.Combine(trash, ".DS_Store"), string.Empty);
			File.WriteAllText(Path.Combine(trash, ".localized"), string.Empty);

			Assert.AreEqual(0, (await service.ListAsync()).Count);
			Assert.IsFalse(await service.HasItemsAsync());

			File.WriteAllText(Path.Combine(trash, "note.txt"), "x");

			Assert.AreEqual(1, (await service.ListAsync()).Count);
			Assert.IsTrue(await service.HasItemsAsync());
		}

		[TestMethod]
		public async Task ListAsyncSkipsCorruptedIndexLinesAndKeepsTheRest()
		{
			var trashed = Path.Combine(trash, "report.txt");
			File.WriteAllBytes(trashed, new byte[7]);
			static string Encode(string value) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(value));
			var deleted = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
			Directory.CreateDirectory(Path.Combine(root, "data"));
			File.WriteAllLines(Path.Combine(root, "data", "trash-index.tsv"),
			[
				"not base64!\tx\t1\t1\t0",
				$"{Encode("/gone")}\t{Encode("/a")}\t{long.MaxValue}\t1\t0",
				$"{Encode(trashed)}\t{Encode("/Users/me/report.txt")}\t{deleted.UtcTicks}\t7\t0",
			]);

			var item = (await service.ListAsync()).Single();

			Assert.AreEqual(trashed, item.TrashedPath);
			Assert.AreEqual("/Users/me/report.txt", item.OriginalPath, "The valid line after the corrupted ones is still read.");
			Assert.AreEqual(deleted, item.DeletionDate);
		}

		[TestMethod]
		public async Task ListAsyncKeepsATrashedBrokenSymlink()
		{
			var trashed = Path.Combine(trash, "dangling");
			File.CreateSymbolicLink(trashed, Path.Combine(root, "missing-target"));
			static string Encode(string value) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(value));
			Directory.CreateDirectory(Path.Combine(root, "data"));
			File.WriteAllLines(Path.Combine(root, "data", "trash-index.tsv"),
				[$"{Encode(trashed)}\t{Encode("/Users/me/dangling")}\t{DateTimeOffset.UtcNow.UtcTicks}\t0\t0"]);

			var item = (await service.ListAsync()).Single(i => i.TrashedPath == trashed);

			Assert.AreEqual("/Users/me/dangling", item.OriginalPath, "A broken link is still an item in the trash.");
		}

		[TestMethod]
		public async Task EmptyAsyncDeletesOnlyItemsOfTheTrash()
		{
			string Create(params string[] parts)
			{
				var path = Path.Combine([root, .. parts]);
				Directory.CreateDirectory(Path.GetDirectoryName(path)!);
				File.WriteAllText(path, "content");
				return path;
			}

			static string Encode(string value) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(value));
			string[] trashed = [Create("home", ".Trash", "a.txt"), Create("usb", ".Trashes", "501", "b.txt")];
			var document = Create("home", "Documents", "c.txt");
			var detour = Path.Combine(trash, "..", "Documents", "c.txt");
			Directory.CreateDirectory(Path.Combine(root, "data"));
			File.WriteAllLines(Path.Combine(root, "data", "trash-index.tsv"),
				trashed.Append(document).Append(detour).Append(Path.Combine(root, "home")).Select(path => $"{Encode(path)}\t{Encode("/x")}\t{DateTimeOffset.UtcNow.UtcTicks}\t0\t0"));

			await service.EmptyAsync();

			Assert.IsTrue(File.Exists(document));
			Assert.IsFalse(trashed.Any(File.Exists));
		}

		[TestMethod]
		[DataRow("trash")]
		[DataRow("delete")]
		[DataRow("empty")]
		public async Task AFolderWithAMountedDriveIsLeftWhole(string operation)
		{
			var folder = Path.Combine(operation == "trash" ? root : trash, "Project");
			var file = Path.Combine(folder, "a.txt");
			Directory.CreateDirectory(folder);
			File.WriteAllText(file, "content");
			File.WriteAllText(Path.Combine(trash, "other.txt"), "content");
			var mounted = new MacOSTrashService(Path.Combine(root, "home"), new TestAppDataPaths(Path.Combine(root, "data")),
				path => path == folder ? Path.Combine(path, "drive") : null);

			var result = operation switch
			{
				"trash" => await mounted.TrashAsync([folder]),
				"delete" => await mounted.DeletePermanentlyAsync([new TrashItem(folder, folder, DateTimeOffset.UtcNow, 0, true, folder)]),
				_ => await mounted.EmptyAsync(),
			};

			Assert.AreEqual(FileOperationErrorKind.MountInside, result.Single().ErrorKind);
			Assert.AreEqual(folder, result.Single().Source);
			Assert.IsTrue(File.Exists(file));
			Assert.AreEqual(operation != "empty", File.Exists(Path.Combine(trash, "other.txt")));
		}

		// CI mounts a drive in a trashed folder (see ci-linux.yml and ci-macos.yml)
		[TestMethod]
		[DataRow(true, "sub")]
		[DataRow(false, "sub")]
		[DataRow(true, "sub/drive")]
		public async Task EmptyAsyncKeepsWhatIsOnARealMountedDrive(bool known, string item)
		{
			var mounted = Environment.GetEnvironmentVariable("FILES_TEST_MOUNTED_DIR");
			if (string.IsNullOrEmpty(mounted))
				Assert.Inconclusive("FILES_TEST_MOUNTED_DIR is not set");
			var home = Path.Combine(mounted, "mac");
			var folder = Path.Combine(home, ".Trash", "sub");
			var precious = Path.Combine(folder, "drive", "mac", "precious.txt");
			var neighbour = Path.Combine(folder, "a.txt");
			Directory.CreateDirectory(Path.GetDirectoryName(precious)!);
			File.WriteAllText(precious, "the only copy");
			File.WriteAllText(neighbour, "content");
			var paths = new TestAppDataPaths(Path.Combine(root, "data"));
			// When the mount is not known in advance, as with one that was just added, it is noticed on the way
			var service = known ? new MacOSTrashService(home, paths) : new MacOSTrashService(home, paths, _ => null);
			var path = Path.Combine(home, ".Trash", item);

			var results = item == "sub"
				? await service.EmptyAsync()
				: await service.DeletePermanentlyAsync([new TrashItem(path, path, DateTimeOffset.UtcNow, 0, true, path)]);

			Assert.AreEqual("the only copy", File.ReadAllText(precious));
			Assert.AreEqual(FileOperationErrorKind.MountInside, results.Single().ErrorKind, results.Single().ErrorMessage);
			if (known)
				Assert.IsTrue(File.Exists(neighbour));
		}

		// Outside the trash the shared file operations delete, and they look for the drive first on macOS as well
		[TestMethod]
		public async Task DeletingAFolderWithARealMountedDriveLeavesItWhole()
		{
			var mounted = Environment.GetEnvironmentVariable("FILES_TEST_MOUNTED_DIR");
			if (string.IsNullOrEmpty(mounted))
				Assert.Inconclusive("FILES_TEST_MOUNTED_DIR is not set");
			var folder = Path.Combine(mounted, "mac", ".Trash", "sub");
			var neighbour = Path.Combine(folder, "a.txt");
			File.WriteAllText(neighbour, "content");

			var result = (await new PosixFileOperationsService().DeleteAsync([folder]))[0];

			Assert.AreEqual(FileOperationErrorKind.MountInside, result.ErrorKind, result.ErrorMessage);
			Assert.IsTrue(File.Exists(neighbour));
		}

		[TestMethod]
		public async Task DeletingRemovesTheWholeFolderAndOnlyTheLinksInIt()
		{
			var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
			File.WriteAllText(Path.Combine(outside, "kept.txt"), "content");
			var folder = Path.Combine(trash, "Project");
			Directory.CreateDirectory(Path.Combine(folder, "sub", "deeper"));
			File.WriteAllText(Path.Combine(folder, "sub", "deeper", "a.txt"), "content");
			Directory.CreateSymbolicLink(Path.Combine(folder, "sub", "link"), outside);
			Directory.CreateSymbolicLink(Path.Combine(trash, "link"), outside);
			File.CreateSymbolicLink(Path.Combine(trash, "dangling"), Path.Combine(root, "missing"));

			Assert.IsEmpty(await service.EmptyAsync());

			Assert.IsEmpty(Directory.GetFileSystemEntries(trash));
			Assert.IsTrue(File.Exists(Path.Combine(outside, "kept.txt")));
		}

		[TestMethod]
		public void IsListingRestrictedIsFalseForAReadableTrash()
		{
			Assert.IsFalse(service.IsListingRestricted());
		}

		private sealed class TestAppDataPaths(string directory) : IAppDataPaths
		{
			public string ConfigDirectory => directory;
			public string DataDirectory => directory;
			public string CacheDirectory => directory;
			public string StateDirectory => directory;
			public string LogDirectory => directory;
			public string TempDirectory => directory;
			public string SettingsDirectory => directory;
			public string UserSettingsFilePath => Path.Combine(directory, "user_settings.json");
			public string FileTagsSettingsFilePath => Path.Combine(directory, "filetags.json");
			public string LocalSettingsFilePath => Path.Combine(directory, "local_settings.json");
			public void EnsureDirectoriesExist() => Directory.CreateDirectory(directory);
		}
	}
}
