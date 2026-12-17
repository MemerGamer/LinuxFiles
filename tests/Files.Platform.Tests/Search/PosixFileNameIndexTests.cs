// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Abstractions.Search;
using Files.Platform.Linux;
using Files.Platform.Posix.Enumeration;
using Files.Platform.Posix.Search;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;

namespace Files.Platform.Tests.Search
{
	[TestClass]
	[UnsupportedOSPlatform("windows")]
	public sealed class PosixFileNameIndexTests
	{
		private string _root = null!;
		private string _indexPath = null!;
		private string _mountInfoPath = null!;

		[TestInitialize]
		public void Setup()
		{
			_root = Path.Combine(Path.GetTempPath(), "files-index-" + Guid.NewGuid().ToString("N"));
			_indexPath = Path.Combine(_root, "cache", "file-name-index.bin");
			_mountInfoPath = Path.Combine(_root, "mountinfo");

			Directory.CreateDirectory(Path.Combine(_root, "picked", "sub", "deep"));
			Directory.CreateDirectory(Path.Combine(_root, "unpicked"));
			File.WriteAllText(_mountInfoPath, string.Empty);
			File.WriteAllText(Path.Combine(_root, "picked", "Report.TXT"), "hello");
			File.WriteAllText(Path.Combine(_root, "picked", "sub", "notes.md"), "world");
			File.WriteAllText(Path.Combine(_root, "picked", "sub", "deep", "deep-report.txt"), "needle");
			File.WriteAllText(Path.Combine(_root, "picked", ".hidden-report"), "secret");
			File.WriteAllText(Path.Combine(_root, "unpicked", "other-report.txt"), "outside");
		}

		[TestCleanup]
		public void Cleanup()
		{
			try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
		}

		private PosixFileNameIndex CreateIndex(int maxEntries = PosixFileNameIndex.DefaultMaxEntries)
			=> new(() => _indexPath, maxEntries, _mountInfoPath);

		private static async Task<List<string>> SearchAsync(IFileSearchService service, string root, string pattern, FileSearchOptions? options = null, CancellationToken token = default)
		{
			var list = new List<string>();
			await foreach (var match in service.SearchAsync(root, pattern, options, token))
				list.Add(Path.GetRelativePath(root, match.Entry.FullPath));
			list.Sort(StringComparer.Ordinal);
			return list;
		}

		[TestMethod]
		public async Task DisabledByDefault_AndFallsBackToDiskWalk()
		{
			using var index = CreateIndex();
			var service = new PosixFileSearchService(new PosixFileSystemEnumerator(), index);

			Assert.AreEqual(0, index.Status.Entries);
			Assert.AreEqual(0, index.Status.DiskBytes);
			Assert.IsNull(index.Status.UpdatedUtc);
			Assert.IsFalse(File.Exists(_indexPath));

			var hits = await SearchAsync(service, Path.Combine(_root, "picked"), "report", new FileSearchOptions { AllowStaleIndex = true });
			CollectionAssert.AreEqual(new[] { "Report.TXT", "sub/deep/deep-report.txt" }, hits);
		}

		[TestMethod]
		public async Task IndexedFolder_FindsSubstringAndWildcard_WhileUnpickedFallsBack()
		{
			using var index = CreateIndex();
			var picked = Path.Combine(_root, "picked");
			var unpicked = Path.Combine(_root, "unpicked");

			index.Configure(new FileNameIndexOptions { Enabled = true, Folders = [picked] });
			await index.RefreshAsync();

			Assert.IsTrue(index.Status.Entries >= 5);
			Assert.IsTrue(index.Status.DiskBytes > 0);
			Assert.IsNotNull(index.Status.UpdatedUtc);

			var service = new PosixFileSearchService(new PosixFileSystemEnumerator(), index);

			CollectionAssert.AreEqual(
				new[] { "Report.TXT", "sub/deep/deep-report.txt" },
				await SearchAsync(service, picked, "REPORT", new FileSearchOptions { AllowStaleIndex = true }));

			CollectionAssert.AreEqual(
				new[] { "Report.TXT", "sub/deep/deep-report.txt" },
				await SearchAsync(service, picked, "*.txt", new FileSearchOptions { AllowStaleIndex = true }));

			CollectionAssert.AreEqual(
				new[] { "notes.md" },
				await SearchAsync(service, Path.Combine(picked, "sub"), "n?tes.*", new FileSearchOptions { AllowStaleIndex = true }));

			CollectionAssert.AreEqual(
				new[] { "other-report.txt" },
				await SearchAsync(service, unpicked, "report", new FileSearchOptions { AllowStaleIndex = true }));

			CollectionAssert.AreEqual(
				new[] { "sub/deep/deep-report.txt" },
				await SearchAsync(service, picked, "needle", new FileSearchOptions { SearchContent = true }));
		}

		[TestMethod]
		public async Task HiddenFiles_RespectsIndexAndSearchOptions()
		{
			using var index = CreateIndex();
			var picked = Path.Combine(_root, "picked");
			var service = new PosixFileSearchService(new PosixFileSystemEnumerator(), index);

			index.Configure(new FileNameIndexOptions { Enabled = true, Folders = [picked], IncludeHidden = false });
			await index.RefreshAsync();

			CollectionAssert.DoesNotContain(
				await SearchAsync(service, picked, "report", new FileSearchOptions { IncludeHidden = false, AllowStaleIndex = true }),
				".hidden-report");

			// Requesting hidden items when index excluded them falls back to disk and still finds them.
			CollectionAssert.Contains(
				await SearchAsync(service, picked, "report", new FileSearchOptions { IncludeHidden = true, AllowStaleIndex = true }),
				".hidden-report");

			index.Configure(new FileNameIndexOptions { Enabled = true, Folders = [picked], IncludeHidden = true });
			await index.RefreshAsync();

			CollectionAssert.DoesNotContain(
				await SearchAsync(service, picked, "report", new FileSearchOptions { IncludeHidden = false, AllowStaleIndex = true }),
				".hidden-report");
			CollectionAssert.Contains(
				await SearchAsync(service, picked, "report", new FileSearchOptions { IncludeHidden = true, AllowStaleIndex = true }),
				".hidden-report");
		}

		[TestMethod]
		public async Task SymlinksAndSnapshots_AreNotDescendedInto()
		{
			var picked = Path.Combine(_root, "picked");
			Directory.CreateSymbolicLink(Path.Combine(picked, "loop"), picked);
			Directory.CreateDirectory(Path.Combine(picked, ".snapshots", "1"));
			File.WriteAllText(Path.Combine(picked, ".snapshots", "1", "snap-report.txt"), "old");

			using var index = CreateIndex();
			index.Configure(new FileNameIndexOptions { Enabled = true, Folders = [picked], IncludeHidden = true });
			await index.RefreshAsync();

			var service = new PosixFileSearchService(new PosixFileSystemEnumerator(), index);
			var hits = await SearchAsync(service, picked, "report", new FileSearchOptions { IncludeHidden = true, AllowStaleIndex = true });
			CollectionAssert.AreEqual(new[] { ".hidden-report", "Report.TXT", "sub/deep/deep-report.txt" }, hits);
		}

		[TestMethod]
		public async Task NetworkAndFuseMounts_AreSkippedUnlessExplicitlyPicked()
		{
			var picked = Path.Combine(_root, "picked");
			var mount = Path.Combine(picked, "nas");
			Directory.CreateDirectory(mount);
			File.WriteAllText(Path.Combine(mount, "nas-report.txt"), "remote");

			var resolvedMount = Path.GetFullPath(mount);
			File.WriteAllText(_mountInfoPath, $"100 1 0:50 / {resolvedMount} rw,relatime - nfs4 server:/share rw\n");

			using var index = CreateIndex();
			var service = new PosixFileSearchService(new PosixFileSystemEnumerator(), index);

			index.Configure(new FileNameIndexOptions { Enabled = true, Folders = [picked] });
			await index.RefreshAsync();

			var hits = await SearchAsync(service, picked, "nas-report", new FileSearchOptions { AllowStaleIndex = true });
			Assert.IsEmpty(hits);

			// Explicitly picking the mount indexes it.
			index.Configure(new FileNameIndexOptions { Enabled = true, Folders = [mount] });
			await index.RefreshAsync();

			hits = await SearchAsync(service, mount, "nas-report", new FileSearchOptions { AllowStaleIndex = true });
			CollectionAssert.AreEqual(new[] { "nas-report.txt" }, hits);
		}

		[TestMethod]
		public async Task Freshness_FullSearchRefreshesAndDeletedCandidatesAreFiltered()
		{
			var picked = Path.Combine(_root, "picked");
			using var index = CreateIndex();
			var service = new PosixFileSearchService(new PosixFileSystemEnumerator(), index);

			index.Configure(new FileNameIndexOptions { Enabled = true, Folders = [picked] });
			await index.RefreshAsync();

			// Delete a file after scan: stale index search still never returns a missing entry.
			File.Delete(Path.Combine(picked, "Report.TXT"));
			var staleHits = await SearchAsync(service, picked, "report", new FileSearchOptions { AllowStaleIndex = true });
			CollectionAssert.AreEqual(new[] { "sub/deep/deep-report.txt" }, staleHits);

			// Create a new file: full search (AllowStaleIndex = false) refreshes the folder and finds it.
			File.WriteAllText(Path.Combine(picked, "sub", "fresh-report.txt"), "new");
			var fullHits = await SearchAsync(service, picked, "report", new FileSearchOptions { AllowStaleIndex = false });
			CollectionAssert.AreEqual(new[] { "sub/deep/deep-report.txt", "sub/fresh-report.txt" }, fullHits);
		}

		[TestMethod]
		public async Task FullSearch_FindsFilesInMountsTheIndexLeavesOut()
		{
			var picked = Path.Combine(_root, "picked");
			var mount = Path.Combine(picked, "nas");
			Directory.CreateDirectory(mount);
			File.WriteAllText(Path.Combine(mount, "nas-report.txt"), "remote");
			File.WriteAllText(_mountInfoPath, $"100 1 0:50 / {mount} rw,relatime - nfs4 server:/share rw\n");

			using var index = CreateIndex();
			index.Configure(new FileNameIndexOptions { Enabled = true, Folders = [picked] });
			await index.RefreshAsync();

			var service = new PosixFileSearchService(new PosixFileSystemEnumerator(), index);
			CollectionAssert.AreEqual(
				new[] { "nas/nas-report.txt" },
				await SearchAsync(service, picked, "nas-report", new FileSearchOptions { AllowStaleIndex = false }));
		}

		[TestMethod]
		public async Task FullSearch_DoesNotWaitForARunningScan()
		{
			var picked = Path.Combine(_root, "picked");
			using var blocked = new ManualResetEventSlim();
			using var scanning = new ManualResetEventSlim();
			var isBlocking = false;

			// The scan asks for the file path while it holds the gate
			using var index = new PosixFileNameIndex(() =>
			{
				if (Volatile.Read(ref isBlocking))
				{
					scanning.Set();
					blocked.Wait();
				}

				return _indexPath;
			}, PosixFileNameIndex.DefaultMaxEntries, _mountInfoPath);
			index.Configure(new FileNameIndexOptions { Enabled = true, Folders = [picked] });
			await index.RefreshAsync();

			Volatile.Write(ref isBlocking, true);
			var scan = Task.Run(() => index.RefreshAsync());
			try
			{
				Assert.IsTrue(scanning.Wait(TimeSpan.FromSeconds(10)));

				var service = new PosixFileSearchService(new PosixFileSystemEnumerator(), index);
				var options = new FileSearchOptions { AllowStaleIndex = false, Timeout = TimeSpan.FromSeconds(10) };
				CollectionAssert.AreEqual(new[] { "other-report.txt" }, await SearchAsync(service, Path.Combine(_root, "unpicked"), "report", options));
				CollectionAssert.AreEqual(new[] { "Report.TXT", "sub/deep/deep-report.txt" }, await SearchAsync(service, picked, "report", options));
			}
			finally
			{
				Volatile.Write(ref isBlocking, false);
				blocked.Set();
				await scan;
			}
		}

		[TestMethod]
		public async Task FullSearch_WaitsForAScanThatEndsSoon()
		{
			var picked = Path.Combine(_root, "picked");
			using var blocked = new ManualResetEventSlim();
			using var scanning = new ManualResetEventSlim();
			var isBlocking = false;
			using var index = new PosixFileNameIndex(() =>
			{
				if (Volatile.Read(ref isBlocking))
				{
					scanning.Set();
					blocked.Wait();
				}

				return _indexPath;
			}, PosixFileNameIndex.DefaultMaxEntries, _mountInfoPath);
			index.Configure(new FileNameIndexOptions { Enabled = true, Folders = [picked] });
			await index.RefreshAsync();

			Volatile.Write(ref isBlocking, true);
			var scan = Task.Run(() => index.RefreshAsync());
			try
			{
				Assert.IsTrue(scanning.Wait(TimeSpan.FromSeconds(10)));
				var refresh = index.RefreshFolderAsync(picked, CancellationToken.None);
				Assert.IsFalse(refresh.IsCompleted);

				Volatile.Write(ref isBlocking, false);
				blocked.Set();
				Assert.IsTrue(await refresh);
			}
			finally
			{
				blocked.Set();
				await scan;
			}
		}

		[TestMethod]
		public async Task Refresh_FollowsFoldersAddedRenamedAndRemoved()
		{
			var picked = Path.Combine(_root, "picked");
			using var index = CreateIndex();
			var service = new PosixFileSearchService(new PosixFileSystemEnumerator(), index);
			var options = new FileSearchOptions { AllowStaleIndex = true };
			index.Configure(new FileNameIndexOptions { Enabled = true, Folders = [picked] });
			await index.RefreshAsync();

			Directory.Move(Path.Combine(picked, "sub", "deep"), Path.Combine(picked, "sub", "moved"));
			Directory.CreateDirectory(Path.Combine(picked, "added"));
			File.WriteAllText(Path.Combine(picked, "added", "new-report.txt"), string.Empty);
			await index.RefreshAsync();
			CollectionAssert.AreEqual(new[] { "Report.TXT", "added/new-report.txt", "sub/moved/deep-report.txt" }, await SearchAsync(service, picked, "report", options));
			Assert.AreEqual(7, index.Status.Entries);

			// Through the full search, which refreshes only the searched folder
			Directory.Delete(Path.Combine(picked, "sub", "moved"), recursive: true);
			CollectionAssert.AreEqual(Array.Empty<string>(), await SearchAsync(service, Path.Combine(picked, "sub"), "report"));
			CollectionAssert.AreEqual(new[] { "Report.TXT", "added/new-report.txt" }, await SearchAsync(service, picked, "report", options));
			Assert.AreEqual(5, index.Status.Entries);
		}

		[TestMethod]
		public async Task PersistenceAndDelete_SavesWithPrivateModeReloadsAndDeletes()
		{
			var picked = Path.Combine(_root, "picked");
			var options = new FileNameIndexOptions { Enabled = true, Folders = [picked] };

			using (var first = CreateIndex())
			{
				first.Configure(options);
				await first.RefreshAsync();
				Assert.IsTrue(File.Exists(_indexPath));
				Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(_indexPath));
			}

			using (var second = CreateIndex())
			{
				second.Configure(options);
				await second.RefreshAsync();
				var service = new PosixFileSearchService(new PosixFileSystemEnumerator(), second);
				var hits = await SearchAsync(service, picked, "report", new FileSearchOptions { AllowStaleIndex = true });
				CollectionAssert.AreEqual(new[] { "Report.TXT", "sub/deep/deep-report.txt" }, hits);

				await second.DeleteAsync();
				Assert.IsFalse(File.Exists(_indexPath));
				Assert.AreEqual(0, second.Status.Entries);
				Assert.AreEqual(0, second.Status.DiskBytes);
			}
		}

		[TestMethod]
		public async Task EntryLimit_MarksOversizedFolderAsNotIndexed()
		{
			var picked = Path.Combine(_root, "picked");
			using var index = CreateIndex(maxEntries: 2);
			index.Configure(new FileNameIndexOptions { Enabled = true, Folders = [picked] });
			await index.RefreshAsync();

			CollectionAssert.AreEqual(new[] { picked }, index.Status.NotIndexed.ToArray());
			Assert.AreEqual(0, index.Status.Entries);

			var service = new PosixFileSearchService(new PosixFileSystemEnumerator(), index);
			var hits = await SearchAsync(service, picked, "report", new FileSearchOptions { AllowStaleIndex = true });
			CollectionAssert.AreEqual(new[] { "Report.TXT", "sub/deep/deep-report.txt" }, hits);
		}

		[TestMethod]
		public void AddLinuxPlatform_RegistersFileNameIndexAndSearchService()
		{
			using var provider = new ServiceCollection().AddLinuxPlatform().BuildServiceProvider();

			var index = provider.GetRequiredService<IFileNameIndex>();
			var search = provider.GetRequiredService<IFileSearchService>();

			Assert.IsInstanceOfType<PosixFileNameIndex>(index);
			Assert.IsInstanceOfType<PosixFileSearchService>(search);
		}
	}
}
