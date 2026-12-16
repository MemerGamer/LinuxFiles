// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Abstractions.Versions;
using Files.Platform.Posix.FileOperations;
using Files.Platform.Posix.Versions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Files.Platform.Tests.Versions
{
	/// <summary>Snapshot layouts built from ordinary folders, which is what the service sees on real storage.</summary>
	[TestClass]
	public sealed class PreviousVersionsTests
	{
		private static readonly DateTime Old = new(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);
		private static readonly DateTime Middle = new(2026, 2, 1, 8, 0, 0, DateTimeKind.Utc);
		private static readonly DateTime Current = new(2026, 3, 1, 8, 0, 0, DateTimeKind.Utc);

		private string _root = null!;
		private string _cache = null!;
		private bool _readOnly;
		private bool _network;
		private PosixPreviousVersionsService _service = null!;

		[TestInitialize]
		public void Setup()
		{
			var temp = Path.Combine(Path.GetTempPath(), "files-versions-" + Guid.NewGuid().ToString("N"));
			_root = Path.Combine(temp, "data");
			_cache = Path.Combine(temp, "cache");
			Directory.CreateDirectory(_root);
			_readOnly = false;
			_network = false;
			_service = new(new PosixFileOperationsService(), () => _cache, _ => _readOnly, _ => _network);
		}

		[TestCleanup]
		public void Cleanup()
		{
			try { Directory.Delete(Path.GetDirectoryName(_root)!, recursive: true); } catch (IOException) { }
		}

		private string Write(string relative, string content, DateTime modified)
		{
			var path = Path.Combine(_root, relative);
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllText(path, content);
			File.SetLastWriteTimeUtc(path, modified);
			return path;
		}

		[TestMethod]
		public async Task Find_ListsDistinctOlderVersionsNewestFirst()
		{
			Write(".zfs/snapshot/daily-1/docs/a.txt", "one", Old);
			Write(".zfs/snapshot/daily-2/docs/a.txt", "one", Old);
			Write(".zfs/snapshot/daily-3/docs/a.txt", "two!", Middle);
			Write(".zfs/snapshot/daily-4/docs/a.txt", "three", Current);
			var live = Write("docs/a.txt", "three", Current);

			var versions = await _service.FindAsync(live);

			CollectionAssert.AreEqual(new[] { "daily-3", "daily-2" }, versions.Select(x => x.SnapshotName).ToArray());
			Assert.AreEqual("two!", File.ReadAllText(versions[0].Path));
			Assert.IsTrue(versions[0].CanReplace);
			Assert.IsTrue(versions[0].CanRestoreCopy);
		}

		[TestMethod]
		public async Task Find_ReturnsNothingWithoutSnapshots()
		{
			var live = Write("a.txt", "x", Current);

			Assert.AreEqual(0, (await _service.FindAsync(live)).Count);
		}

		[TestMethod]
		public async Task Find_ReadsSnapperLayoutAndItsDate()
		{
			Write(".snapshots/7/snapshot/a.txt", "old", Old);
			Write(".snapshots/7/info.xml", "<?xml version=\"1.0\"?>\n<snapshot>\n  <date>2026-02-03 04:05:06</date>\n</snapshot>\n", Old);
			var live = Write("a.txt", "newer", Current);

			var version = (await _service.FindAsync(live)).Single();

			Assert.AreEqual("7", version.SnapshotName);
			Assert.AreEqual(new DateTime(2026, 2, 3, 4, 5, 6, DateTimeKind.Utc), version.SnapshotTimeUtc);
			Assert.AreEqual(Path.Combine(_root, ".snapshots/7/snapshot/a.txt"), version.Path);
		}

		[TestMethod]
		[DataRow("#snapshot")]
		[DataRow(".snapshot")]
		[DataRow("@Recently-Snapshot")]
		public async Task Find_ReadsNasLayouts(string container)
		{
			Write($"{container}/GMT-2026.01.01/a.txt", "old", Old);
			var live = Write("a.txt", "newer", Current);

			Assert.AreEqual("GMT-2026.01.01", (await _service.FindAsync(live)).Single().SnapshotName);
		}

		[TestMethod]
		public async Task Find_NeverFollowsLinksInsideSnapshots()
		{
			var outside = Write("outside/secret.txt", "secret", Old);
			Directory.CreateDirectory(Path.Combine(_root, ".snapshot/final"));
			File.CreateSymbolicLink(Path.Combine(_root, ".snapshot/final/a.txt"), outside);
			Directory.CreateDirectory(Path.Combine(_root, ".snapshot/parent"));
			Directory.CreateSymbolicLink(Path.Combine(_root, ".snapshot/parent/docs"), Path.Combine(_root, "outside"));
			Directory.CreateSymbolicLink(Path.Combine(_root, ".snapshot/root"), Path.Combine(_root, "outside"));
			var live = Write("a.txt", "live", Current);
			var nested = Write("docs/secret.txt", "live", Current);

			Assert.AreEqual(0, (await _service.FindAsync(live)).Count);
			Assert.AreEqual(0, (await _service.FindAsync(nested)).Count);
		}

		[TestMethod]
		public async Task Find_IgnoresLinkedSnapshotFolderAndOtherTypes()
		{
			Write("elsewhere/s1/a.txt", "old", Old);
			Directory.CreateSymbolicLink(Path.Combine(_root, "#snapshot"), Path.Combine(_root, "elsewhere"));
			Directory.CreateDirectory(Path.Combine(_root, ".snapshot/s1/a.txt"));
			var live = Write("a.txt", "live", Current);

			Assert.AreEqual(0, (await _service.FindAsync(live)).Count);
		}

		[TestMethod]
		public async Task Find_OffersNothingForAPathInsideASnapshot()
		{
			var inside = Write(".snapshot/s1/a.txt", "old", Old);
			Write(".snapshot/s2/a.txt", "older", Old);

			Assert.AreEqual(0, (await _service.FindAsync(inside)).Count);
		}

		[TestMethod]
		public async Task Replace_OverwritesTheLiveFileAndKeepsTheSnapshot()
		{
			var snapshot = Write(".snapshot/s1/a.txt", "old", Old);
			var live = Write("a.txt", "newer", Current);
			var version = (await _service.FindAsync(live)).Single();

			Assert.AreEqual(live, await _service.RestoreAsync(version, VersionRestoreMode.Replace));

			Assert.AreEqual("old", File.ReadAllText(live));
			Assert.AreEqual(Old, File.GetLastWriteTimeUtc(live));
			Assert.AreEqual("old", File.ReadAllText(snapshot));
			CollectionAssert.AreEquivalent(new[] { "a.txt" }, Directory.GetFiles(_root).Select(Path.GetFileName).ToArray());
		}

		[TestMethod]
		public async Task KeepBoth_AddsACopyAndLeavesTheLiveFile()
		{
			Write(".snapshot/s1/a.txt", "old", Old);
			var live = Write("a.txt", "newer", Current);
			var version = (await _service.FindAsync(live)).Single();
			var stamp = Old.ToLocalTime().ToString("yyyy-MM-dd HH-mm", System.Globalization.CultureInfo.InvariantCulture);

			var first = await _service.RestoreAsync(version, VersionRestoreMode.KeepBoth);
			var second = await _service.RestoreAsync(version, VersionRestoreMode.KeepBoth);

			Assert.AreEqual($"a ({stamp}).txt", Path.GetFileName(first));
			Assert.AreEqual($"a ({stamp}) (2).txt", Path.GetFileName(second));
			Assert.AreEqual("old", File.ReadAllText(second));
			Assert.AreEqual("newer", File.ReadAllText(live));
		}

		[TestMethod]
		public async Task Replace_RefusesWhenTheLiveFileBecameALink()
		{
			Write(".snapshot/s1/a.txt", "old", Old);
			var live = Write("a.txt", "newer", Current);
			var other = Write("other.txt", "other", Current);
			var version = (await _service.FindAsync(live)).Single();
			File.Delete(live);
			File.CreateSymbolicLink(live, other);

			await Assert.ThrowsExactlyAsync<IOException>(() => _service.RestoreAsync(version, VersionRestoreMode.Replace));

			Assert.AreEqual("other", File.ReadAllText(other));
			Assert.AreEqual(other, new FileInfo(live).LinkTarget);
		}

		[TestMethod]
		public async Task Restore_FailsWhenTheVersionWasSwappedForALink()
		{
			var snapshot = Write(".snapshot/s1/a.txt", "old", Old);
			var live = Write("a.txt", "newer", Current);
			var secret = Write("secret.txt", "secret", Current);
			var version = (await _service.FindAsync(live)).Single();
			File.Delete(snapshot);
			File.CreateSymbolicLink(snapshot, secret);

			await Assert.ThrowsAsync<IOException>(() => _service.RestoreAsync(version, VersionRestoreMode.Replace));
			await Assert.ThrowsAsync<IOException>(() => _service.GetPathForOpeningAsync(version));

			Assert.AreEqual("newer", File.ReadAllText(live));
		}

		[TestMethod]
		public async Task Folder_CanOnlyBeRestoredAsACopy()
		{
			Write(".snapshot/s1/docs/kept.txt", "kept", Old);
			Write(".snapshot/s1/docs/removed.txt", "removed", Old);
			var live = Path.GetDirectoryName(Write("docs/kept.txt", "kept", Old))!;

			var version = (await _service.FindAsync(live)).Single();
			Assert.IsTrue(version.IsDirectory);
			Assert.IsFalse(version.CanReplace);
			await Assert.ThrowsExactlyAsync<IOException>(() => _service.RestoreAsync(version, VersionRestoreMode.Replace));

			var copy = await _service.RestoreAsync(version, VersionRestoreMode.KeepBoth);

			Assert.AreEqual("removed", File.ReadAllText(Path.Combine(copy, "removed.txt")));
			CollectionAssert.AreEquivalent(new[] { "kept.txt" }, Directory.GetFiles(live).Select(Path.GetFileName).ToArray());
		}

		[TestMethod]
		public async Task Folder_IsOnlyOpenedWhenItCannotBeWrittenTo()
		{
			Write(".snapshots/s1/docs/a.txt", "a", Old);
			Write("#snapshot/s2/docs/a.txt", "a", Old);
			var live = Path.GetDirectoryName(Write("docs/a.txt", "a", Current))!;

			var writable = await _service.FindAsync(live);
			Assert.IsTrue(writable.All(x => !x.CanOpen));
			await Assert.ThrowsExactlyAsync<IOException>(() => _service.GetPathForOpeningAsync(writable[0]));

			// A NAS keeps its own snapshot folders read-only; a .snapshots folder carries no such promise
			_network = true;
			var shared = await _service.FindAsync(live);
			Assert.IsTrue(shared.Single(x => x.SnapshotName == "s2").CanOpen);
			Assert.IsFalse(shared.Single(x => x.SnapshotName == "s1").CanOpen);

			_readOnly = true;
			Assert.IsTrue((await _service.FindAsync(live)).All(x => x.CanOpen));
		}

		[TestMethod]
		public async Task Replace_KeepsTheLivePermissions()
		{
			var snapshot = Write(".snapshot/s1/a.txt", "old", Old);
			File.SetUnixFileMode(snapshot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
			var live = Write("a.txt", "newer", Current);
			File.SetUnixFileMode(live, UnixFileMode.UserRead | UnixFileMode.UserWrite);

			await _service.RestoreAsync((await _service.FindAsync(live)).Single(), VersionRestoreMode.Replace);

			Assert.AreEqual("old", File.ReadAllText(live));
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(live));
			Assert.AreEqual(Old, File.GetLastWriteTimeUtc(live));
		}

		[TestMethod]
		public async Task Replace_KeepsTheTagsOfTheLiveFile()
		{
			Write(".snapshot/s1/a.txt", "old", Old);
			var live = Write("a.txt", "newer", Current);
			File.SetUnixFileMode(live, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
			if (!Files.Platform.Linux.Native.XattrNative.Set(live, "user.xdg.tags", "blue"u8, out _))
				Assert.Inconclusive("The temporary folder has no extended attributes.");

			await _service.RestoreAsync((await _service.FindAsync(live)).Single(), VersionRestoreMode.Replace);

			Assert.AreEqual("old", File.ReadAllText(live));
			CollectionAssert.AreEqual("blue"u8.ToArray(), Files.Platform.Linux.Native.XattrNative.Get(live, "user.xdg.tags", out _));
		}

		[TestMethod]
		public async Task KeepBoth_IsNotOpenToMorePeopleThanTheLiveItem()
		{
			const UnixFileMode shared = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
			const UnixFileMode own = UnixFileMode.UserRead | UnixFileMode.UserWrite;
			File.SetUnixFileMode(Write(".snapshot/s1/a.txt", "old", Old), shared);
			var live = Write("a.txt", "newer", Current);
			File.SetUnixFileMode(live, own);

			var restored = await _service.RestoreAsync((await _service.FindAsync(live)).Single(), VersionRestoreMode.KeepBoth);

			Assert.AreEqual(own, File.GetUnixFileMode(restored));
			Assert.AreEqual(2, Directory.GetFiles(_root).Length);
		}

		[TestMethod]
		public async Task Restore_RefusesAFolderThatBecameALink()
		{
			Write(".snapshot/s1/docs/a.txt", "old", Old);
			var live = Write("docs/a.txt", "newer", Current);
			var version = (await _service.FindAsync(live)).Single();
			var elsewhere = Path.Combine(_root, "elsewhere");
			Directory.Move(Path.Combine(_root, "docs"), elsewhere);
			Directory.CreateSymbolicLink(Path.Combine(_root, "docs"), elsewhere);

			await Assert.ThrowsAsync<IOException>(() => _service.RestoreAsync(version, VersionRestoreMode.Replace));

			Assert.AreEqual("newer", File.ReadAllText(Path.Combine(elsewhere, "a.txt")));
		}

		[TestMethod]
		public async Task Open_GivesAPrivateReadOnlyCopyUnlessTheSnapshotIsReadOnly()
		{
			var snapshot = Write(".snapshot/s1/a.txt", "old", Old);
			var live = Write("a.txt", "newer", Current);
			var version = (await _service.FindAsync(live)).Single();

			var copy = await _service.GetPathForOpeningAsync(version);

			Assert.IsTrue(copy.StartsWith(_cache + "/", StringComparison.Ordinal), copy);
			Assert.AreEqual("a.txt", Path.GetFileName(copy));
			Assert.AreEqual("old", File.ReadAllText(copy));
			Assert.AreEqual(UnixFileMode.UserRead, File.GetUnixFileMode(copy));

			_readOnly = true;
			Assert.AreEqual(snapshot, await _service.GetPathForOpeningAsync(version));
		}
	}
}
