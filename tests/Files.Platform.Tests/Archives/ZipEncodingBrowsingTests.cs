// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Storage.Archives;
using Files.Core.Storage.Enums;
using Files.Platform.Abstractions.Archives;
using Files.Platform.Posix.Archives;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OwlCore.Storage;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UtfUnknown;

namespace Files.Platform.Tests.Archives
{
	[TestClass]
	[SupportedOSPlatform("linux")]
	public sealed class ZipEncodingBrowsingTests
	{
		private string _root = null!;
		private Func<byte[], Encoding?>? _previousDetector;

		[TestInitialize]
		public void Setup()
		{
			Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
			_root = Path.Combine(Path.GetTempPath(), "files-zip-browse-enc-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(_root);
			ArchiveEncodingCache.Clear();
			_previousDetector = ArchiveEncodingCache.DefaultDetector;
			ArchiveEncodingCache.DefaultDetector = DetectEncoding;
		}

		[TestCleanup]
		public void Cleanup()
		{
			ArchiveEncodingCache.DefaultDetector = _previousDetector;
			ArchiveEncodingCache.Clear();
			if (Directory.Exists(_root))
				Directory.Delete(_root, recursive: true);
		}

		[TestMethod]
		public async Task LegacyShiftJisZip_BrowsesWithDecodedNamesAndRoundTripsAllPaths()
		{
			var service = new PosixArchiveService();
			var route = new ArchiveStorableRoute(service);
			var shiftJis = Encoding.GetEncoding(932);
			const string folderName = "日本語ドキュメント";
			const string subFolderName = "サブフォルダ";
			const string fileName = "新規テキスト文書.txt";
			const string fileBody = "こんにちは世界";

			var zipPath = Path.Combine(_root, "legacy-sjis.zip");
			WriteStoredZip(zipPath, [
				(Encoding.ASCII.GetBytes("ascii.txt"), 0x0000, "a"u8.ToArray()),
				(shiftJis.GetBytes($"{folderName}/{subFolderName}/{fileName}"), 0x0000, Encoding.UTF8.GetBytes(fileBody)),
				(shiftJis.GetBytes($"{folderName}/設定ファイル一覧.txt"), 0x0000, "b"u8.ToArray()),
				(shiftJis.GetBytes($"{folderName}/バックアップデータ.txt"), 0x0000, "c"u8.ToArray()),
			]);

			// Root browsing shows decoded folder name.
			var rootResult = await route.TryGetAsync(zipPath);
			Assert.AreEqual(StorableStatus.Success, rootResult.Status);
			var rootFolder = (ArchiveFolder)rootResult.Item!;
			var rootChildren = await ReadAllItemsAsync(rootFolder);
			CollectionAssert.AreEquivalent(new[] { "ascii.txt", folderName }, rootChildren.Select(x => x.Name).ToArray());

			// Open subfolder and nested subfolder using decoded IDs.
			var subFolderResult = await route.TryGetAsync($"{zipPath}/{folderName}/{subFolderName}");
			Assert.AreEqual(StorableStatus.Success, subFolderResult.Status);
			var subFolder = (ArchiveFolder)subFolderResult.Item!;
			Assert.AreEqual(subFolderName, subFolder.Name);
			var subChildren = await ReadAllItemsAsync(subFolder);
			Assert.AreEqual(1, subChildren.Count);
			Assert.AreEqual(fileName, subChildren[0].Name);

			// Open & Preview round-trip by decoded path.
			var decodedEntryPath = $"{zipPath}/{folderName}/{subFolderName}/{fileName}";
			var fileResult = await route.TryGetAsync(decodedEntryPath);
			Assert.AreEqual(StorableStatus.Success, fileResult.Status);
			var entryFile = (ArchiveEntryFile)fileResult.Item!;
			Assert.AreEqual(decodedEntryPath, entryFile.Id);
			Assert.AreEqual(fileName, entryFile.Name);

			using (var stream = await entryFile.OpenStreamAsync(FileAccess.Read))
			using (var reader = new StreamReader(stream, Encoding.UTF8))
			{
				Assert.AreEqual(fileBody, await reader.ReadToEndAsync());
			}

			// Copy out round-trip with decoded filename.
			var outDir = Directory.CreateDirectory(Path.Combine(_root, "copied-out")).FullName;
			var copiedOutPath = Path.Combine(outDir, entryFile.Name);
			await using (var src = await entryFile.OpenStreamAsync(FileAccess.Read))
			await using (var dst = File.Create(copiedOutPath))
			{
				await src.CopyToAsync(dst);
			}
			Assert.AreEqual(fileBody, await File.ReadAllTextAsync(copiedOutPath, Encoding.UTF8));

			// Navigating Up and Back with decoded paths.
			var parent = (ArchiveFolder)(await entryFile.GetParentAsync())!;
			Assert.AreEqual($"{zipPath}/{folderName}/{subFolderName}", parent.Id);
			var grandParent = (ArchiveFolder)(await parent.GetParentAsync())!;
			Assert.AreEqual($"{zipPath}/{folderName}", grandParent.Id);
			var backToGrandParent = await route.TryGetAsync(grandParent.Id);
			Assert.AreEqual(StorableStatus.Success, backToGrandParent.Status);
			var grandParentItems = await ReadAllItemsAsync((ArchiveFolder)backToGrandParent.Item!);
			CollectionAssert.Contains(grandParentItems.Select(x => x.Name).ToArray(), subFolderName);
		}

		[TestMethod]
		public async Task UserChosenEncoding_OverridesAutoDetection_IncludingExplicitDefault()
		{
			var service = new PosixArchiveService();
			var route = new ArchiveStorableRoute(service);
			var shiftJis = Encoding.GetEncoding(932);
			var win1251 = Encoding.GetEncoding(1251);

			// Bytes that are valid in both encodings; auto-detect picks Shift-JIS.
			const string sjisName = "日本語ドキュメント/設定ファイル一覧.txt";
			var rawBytes = shiftJis.GetBytes(sjisName);
			var expected1251 = win1251.GetString(rawBytes);

			var zipPath = Path.Combine(_root, "override.zip");
			WriteStoredZip(zipPath, [
				(rawBytes, 0x0000, "payload"u8.ToArray()),
				(shiftJis.GetBytes("日本語ドキュメント/新規テキスト文書.txt"), 0x0000, "p2"u8.ToArray()),
			]);

			// Auto-detected first.
			var autoFolder = (ArchiveFolder)(await route.TryGetAsync(zipPath)).Item!;
			CollectionAssert.Contains((await ReadAllItemsAsync(autoFolder)).Select(x => x.Name).ToArray(), "日本語ドキュメント");

			// Explicit user choice overrides detection.
			ArchiveEncodingCache.SetUserEncoding(zipPath, win1251);
			Assert.IsTrue(ArchiveEncodingCache.TryGetForContainerPath(zipPath, out var active));
			Assert.AreEqual(win1251.CodePage, active?.CodePage);

			var expectedFolder1251 = expected1251.Split('/')[0];
			var overriddenFolder = (ArchiveFolder)(await route.TryGetAsync(zipPath)).Item!;
			var overriddenItems = await ReadAllItemsAsync(overriddenFolder);
			CollectionAssert.Contains(overriddenItems.Select(x => x.Name).ToArray(), expectedFolder1251);

			// Opening the entry under the overridden decoded path works too.
			var overriddenFile = (ArchiveEntryFile)(await route.TryGetAsync($"{zipPath}/{expected1251}")).Item!;
			using (var stream = await overriddenFile.OpenStreamAsync(FileAccess.Read))
			using (var reader = new StreamReader(stream))
				Assert.AreEqual("payload", await reader.ReadToEndAsync());

			// Explicit Default (null) disables auto-detection rather than falling back to Shift-JIS.
			ArchiveEncodingCache.SetUserEncoding(zipPath, null);
			var defaultFolder = (ArchiveFolder)(await route.TryGetAsync(zipPath)).Item!;
			var defaultItems = await ReadAllItemsAsync(defaultFolder);
			Assert.IsFalse(defaultItems.Any(x => x.Name == "日本語ドキュメント"));
		}

		[TestMethod]
		public async Task StampCheck_InvalidatesCacheWhenArchiveIsReplacedOnDisk()
		{
			var service = new PosixArchiveService();
			var route = new ArchiveStorableRoute(service);
			var shiftJis = Encoding.GetEncoding(932);
			var win1251 = Encoding.GetEncoding(1251);

			var zipPath = Path.Combine(_root, "changing.zip");
			WriteStoredZip(zipPath, [
				(shiftJis.GetBytes("日本語ドキュメント/新規テキスト文書.txt"), 0x0000, "sjis"u8.ToArray()),
				(shiftJis.GetBytes("日本語ドキュメント/設定ファイル一覧.txt"), 0x0000, "sjis2"u8.ToArray()),
			]);

			// Populate cache (and set a user choice to verify stamp invalidates stale user choice too).
			var first = (ArchiveFolder)(await route.TryGetAsync(zipPath)).Item!;
			CollectionAssert.Contains((await ReadAllItemsAsync(first)).Select(x => x.Name).ToArray(), "日本語ドキュメント");
			ArchiveEncodingCache.SetUserEncoding(zipPath, shiftJis);

			// Replace the zip file with Windows-1251 content and a different length + mtime.
			WriteStoredZip(zipPath, [
				(win1251.GetBytes("Документы/Отчет_за_год_большое_имя.txt"), 0x0000, "1251-1"u8.ToArray()),
				(win1251.GetBytes("Документы/Резервная_копия.txt"), 0x0000, "1251-2"u8.ToArray()),
				(win1251.GetBytes("Документы/Список_файлов.txt"), 0x0000, "1251-3"u8.ToArray()),
			]);
			File.SetLastWriteTimeUtc(zipPath, DateTime.UtcNow.AddSeconds(5));

			var second = (ArchiveFolder)(await route.TryGetAsync(zipPath)).Item!;
			var secondNames = (await ReadAllItemsAsync(second)).Select(x => x.Name).ToArray();
			CollectionAssert.Contains(secondNames, "Документы");
		}

		[TestMethod]
		public async Task AsciiAndUtf8Zips_AvoidRedundantScanningAndReListing()
		{
			var countingService = new CountingArchiveService(new PosixArchiveService());
			var route = new ArchiveStorableRoute(countingService);

			// Pure ASCII zip: ReadUndeterminedZipEntryNameBytesAsync is never called.
			var asciiZip = Path.Combine(_root, "ascii.zip");
			WriteStoredZip(asciiZip, [
				(Encoding.ASCII.GetBytes("dir/readme.txt"), 0x0000, "hello"u8.ToArray()),
			]);

			var asciiRoot = (ArchiveFolder)(await route.TryGetAsync(asciiZip)).Item!;
			Assert.AreEqual("dir", (await ReadAllItemsAsync(asciiRoot)).Single().Name);
			Assert.AreEqual(0, countingService.ReadUndeterminedCalls);
			Assert.AreEqual(1, countingService.ListForBrowsingCalls);

			// Re-opening subfolder uses cache; still 0 undetermined scans and 1 listing per route call.
			var asciiSub = (ArchiveFolder)(await route.TryGetAsync($"{asciiZip}/dir")).Item!;
			Assert.AreEqual("readme.txt", (await ReadAllItemsAsync(asciiSub)).Single().Name);
			Assert.AreEqual(0, countingService.ReadUndeterminedCalls);
			Assert.AreEqual(2, countingService.ListForBrowsingCalls);

			// UTF-8 flagged zip: checked at most once, never re-listed, and cached across subsequent opens.
			countingService.ResetCounts();
			var utf8Zip = Path.Combine(_root, "utf8.zip");
			WriteStoredZip(utf8Zip, [
				(Encoding.UTF8.GetBytes("日本語/テスト.txt"), 0x0800, "world"u8.ToArray()),
			]);

			var utf8Root = (ArchiveFolder)(await route.TryGetAsync(utf8Zip)).Item!;
			Assert.AreEqual("日本語", (await ReadAllItemsAsync(utf8Root)).Single().Name);
			Assert.AreEqual(1, countingService.ReadUndeterminedCalls);
			Assert.AreEqual(1, countingService.ListForBrowsingCalls);
			Assert.IsFalse(ArchiveEncodingCache.TryGetForContainerPath(utf8Zip, out _));

			var utf8File = (ArchiveEntryFile)(await route.TryGetAsync($"{utf8Zip}/日本語/テスト.txt")).Item!;
			using (var stream = await utf8File.OpenStreamAsync(FileAccess.Read))
			using (var reader = new StreamReader(stream))
				Assert.AreEqual("world", await reader.ReadToEndAsync());
			Assert.AreEqual(1, countingService.ReadUndeterminedCalls);
			Assert.AreEqual(2, countingService.ListForBrowsingCalls);
		}

		[TestMethod]
		public async Task DecodedParentSegments_AreRejectedDuringBrowsingAndOpen()
		{
			var service = new PosixArchiveService();
			var route = new ArchiveStorableRoute(service);
			var shiftJis = Encoding.GetEncoding(932);

			// Legacy Shift-JIS archive containing a traversal entry.
			var sjisTraversal = Path.Combine(_root, "sjis-traversal.zip");
			WriteStoredZip(sjisTraversal, [
				(shiftJis.GetBytes("日本語ドキュメント/新規テキスト文書.txt"), 0x0000, "ok"u8.ToArray()),
				(shiftJis.GetBytes("日本語ドキュメント/../../outside.txt"), 0x0000, "bad"u8.ToArray()),
			]);

			Assert.AreEqual(StorableStatus.Error, (await route.TryGetAsync(sjisTraversal)).Status);
			await Assert.ThrowsAsync<ArchiveSecurityException>(() => service.OpenEntryAsync(sjisTraversal, "日本語ドキュメント/../../outside.txt", null, shiftJis));

			// Entry whose raw bytes contain NO ".." at all, but decode to "../evil.txt" under the chosen encoding.
			var customEncoding = new DecodedParentSegmentEncoding();
			var encodedTraversal = Path.Combine(_root, "decoded-traversal.zip");
			var rawEntry = new byte[] { 0x80, 0x81, (byte)'/', (byte)'e', (byte)'v', (byte)'i', (byte)'l', (byte)'.', (byte)'t', (byte)'x', (byte)'t' };
			WriteStoredZip(encodedTraversal, [(rawEntry, 0x0000, "bad"u8.ToArray())]);

			ArchiveEncodingCache.SetUserEncoding(encodedTraversal, customEncoding);
			Assert.AreEqual(StorableStatus.Error, (await route.TryGetAsync(encodedTraversal)).Status);
			await Assert.ThrowsAsync<ArchiveSecurityException>(() => service.OpenEntryAsync(encodedTraversal, "../evil.txt", null, customEncoding));
		}

		private static Encoding? DetectEncoding(byte[] nameBytes)
		{
			var detected = CharsetDetector.DetectFromBytes(nameBytes).Detected;
			return detected is { Confidence: > 0.5f, Encoding: { } encoding } ? encoding : null;
		}

		private static async Task<List<IStorableChild>> ReadAllItemsAsync(ArchiveFolder folder)
		{
			var items = new List<IStorableChild>();
			await foreach (var item in folder.GetItemsAsync())
				items.Add(item);
			return items;
		}

		private static void WriteStoredZip(string path, IReadOnlyList<(byte[] NameBytes, ushort Flags, byte[] Data)> entries)
		{
			using var fs = File.Create(path);
			using var writer = new BinaryWriter(fs);
			var cdRecords = new List<(uint Offset, byte[] NameBytes, ushort Flags, uint Crc, uint Size)>();

			foreach (var (nameBytes, flags, data) in entries)
			{
				var offset = (uint)fs.Position;
				var crc = Crc32.Update(0, data, data.Length);

				writer.Write(0x04034B50u);
				writer.Write((ushort)20);
				writer.Write(flags);
				writer.Write((ushort)0);
				writer.Write((ushort)0);
				writer.Write((ushort)0);
				writer.Write(crc);
				writer.Write((uint)data.Length);
				writer.Write((uint)data.Length);
				writer.Write((ushort)nameBytes.Length);
				writer.Write((ushort)0);
				writer.Write(nameBytes);
				writer.Write(data);

				cdRecords.Add((offset, nameBytes, flags, crc, (uint)data.Length));
			}

			var cdStart = (uint)fs.Position;
			foreach (var rec in cdRecords)
			{
				writer.Write(0x02014B50u);
				writer.Write((ushort)20);
				writer.Write((ushort)20);
				writer.Write(rec.Flags);
				writer.Write((ushort)0);
				writer.Write((ushort)0);
				writer.Write((ushort)0);
				writer.Write(rec.Crc);
				writer.Write(rec.Size);
				writer.Write(rec.Size);
				writer.Write((ushort)rec.NameBytes.Length);
				writer.Write((ushort)0);
				writer.Write((ushort)0);
				writer.Write((ushort)0);
				writer.Write((ushort)0);
				writer.Write(0u);
				writer.Write(rec.Offset);
				writer.Write(rec.NameBytes);
			}

			var cdSize = (uint)fs.Position - cdStart;
			writer.Write(0x06054B50u);
			writer.Write((ushort)0);
			writer.Write((ushort)0);
			writer.Write((ushort)cdRecords.Count);
			writer.Write((ushort)cdRecords.Count);
			writer.Write(cdSize);
			writer.Write(cdStart);
			writer.Write((ushort)0);
		}

		private sealed class CountingArchiveService(IArchiveService inner) : IArchiveService
		{
			public int ListForBrowsingCalls { get; private set; }
			public int ReadUndeterminedCalls { get; private set; }

			public void ResetCounts()
			{
				ListForBrowsingCalls = 0;
				ReadUndeterminedCalls = 0;
			}

			public IReadOnlyList<ArchiveFormat> CreatableFormats => inner.CreatableFormats;
			public bool IsArchiveFileName(string path) => inner.IsArchiveFileName(path);
			public string GetExtension(ArchiveFormat format) => inner.GetExtension(format);
			public string GetDefaultExtractFolderName(string archivePath) => inner.GetDefaultExtractFolderName(archivePath);
			public Task<ArchiveListing> ListAsync(string archivePath, string? password = null, Encoding? fileNameEncoding = null, CancellationToken cancellationToken = default)
				=> inner.ListAsync(archivePath, password, fileNameEncoding, cancellationToken);

			public Task<ArchiveListing> ListForBrowsingAsync(string archivePath, string? password = null, Encoding? fileNameEncoding = null, CancellationToken cancellationToken = default)
			{
				ListForBrowsingCalls++;
				return inner.ListForBrowsingAsync(archivePath, password, fileNameEncoding, cancellationToken);
			}

			public Task<Stream> OpenEntryAsync(string archivePath, string entryPath, string? password = null, CancellationToken cancellationToken = default)
				=> inner.OpenEntryAsync(archivePath, entryPath, password, cancellationToken);

			public Task<Stream> OpenEntryAsync(string archivePath, string entryPath, string? password, Encoding? fileNameEncoding, CancellationToken cancellationToken = default)
				=> inner.OpenEntryAsync(archivePath, entryPath, password, fileNameEncoding, cancellationToken);

			public Task<ArchiveListing> ListPreviewAsync(string archivePath, CancellationToken cancellationToken = default)
				=> inner.ListPreviewAsync(archivePath, cancellationToken);

			public Task<bool> IsEncryptedAsync(string archivePath, CancellationToken cancellationToken = default)
				=> inner.IsEncryptedAsync(archivePath, cancellationToken);

			public Task<byte[]?> ReadUndeterminedZipEntryNameBytesAsync(string archivePath, CancellationToken cancellationToken = default)
			{
				ReadUndeterminedCalls++;
				return inner.ReadUndeterminedZipEntryNameBytesAsync(archivePath, cancellationToken);
			}

			public Task<ArchiveResult> ExtractAsync(string archivePath, string destinationFolder, ArchiveExtractOptions? options = null, CancellationToken cancellationToken = default)
				=> inner.ExtractAsync(archivePath, destinationFolder, options, cancellationToken);

			public Task<ArchiveResult> TestAsync(string archivePath, string? password = null, ArchiveLimits? limits = null, CancellationToken cancellationToken = default)
				=> inner.TestAsync(archivePath, password, limits, cancellationToken);

			public Task<ArchiveResult> CreateAsync(IReadOnlyList<string> sources, string archivePath, ArchiveCreateOptions? options = null, CancellationToken cancellationToken = default)
				=> inner.CreateAsync(sources, archivePath, options, cancellationToken);
		}

		// Decodes [0x80, 0x81] into ".." so raw bytes contain no parent segment until decoded.
		private sealed class DecodedParentSegmentEncoding : Encoding
		{
			public override int GetByteCount(char[] chars, int index, int count) => count;
			public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex)
			{
				for (var i = 0; i < charCount; i++)
					bytes[byteIndex + i] = (byte)chars[charIndex + i];
				return charCount;
			}
			public override int GetCharCount(byte[] bytes, int index, int count) => count;
			public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex)
			{
				var written = 0;
				for (var i = 0; i < byteCount; i++)
				{
					var b = bytes[byteIndex + i];
					chars[charIndex + written++] = b is 0x80 or 0x81 ? '.' : (char)b;
				}
				return written;
			}
			public override int GetMaxByteCount(int charCount) => charCount;
			public override int GetMaxCharCount(int byteCount) => byteCount;
		}
	}
}
