// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Abstractions.Archives;
using Files.Platform.Posix.Archives;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UtfUnknown;

namespace Files.Platform.Tests.Archives
{
	[TestClass]
	[SupportedOSPlatform("linux")]
	public sealed class ZipNameEncodingTests
	{
		private string _dir = string.Empty;

		[TestInitialize]
		public void Setup()
		{
			Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
			_dir = Path.Combine(Path.GetTempPath(), "files-zipenc-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(_dir);
		}

		[TestCleanup]
		public void Cleanup()
		{
			if (Directory.Exists(_dir))
				Directory.Delete(_dir, recursive: true);
		}

		[TestMethod]
		public async Task AsciiAndUtf8FlaggedZips_ReturnNull()
		{
			var service = new PosixArchiveService();

			var asciiZip = Path.Combine(_dir, "ascii.zip");
			WriteStoredZip(asciiZip, [(Encoding.ASCII.GetBytes("folder/readme.txt"), 0x0000, "hello"u8.ToArray())]);
			Assert.IsNull(await service.ReadUndeterminedZipEntryNameBytesAsync(asciiZip));

			var utf8Zip = Path.Combine(_dir, "utf8.zip");
			WriteStoredZip(utf8Zip, [(Encoding.UTF8.GetBytes("日本語/テスト.txt"), 0x0800, "world"u8.ToArray())]);
			Assert.IsNull(await service.ReadUndeterminedZipEntryNameBytesAsync(utf8Zip));
		}

		[TestMethod]
		public async Task LegacyShiftJisZip_DetectsEncodingAndExtractsCorrectly()
		{
			var service = new PosixArchiveService();
			var shiftJis = Encoding.GetEncoding(932);
			string[] names =
			[
				"ascii.txt",
				"日本語ドキュメント/新規テキスト文書.txt",
				"日本語ドキュメント/設定ファイル一覧.txt",
				"日本語ドキュメント/バックアップデータ.txt",
			];

			var entries = new List<(byte[] NameBytes, ushort Flags, byte[] Data)>
			{
				(Encoding.ASCII.GetBytes(names[0]), 0x0000, "a"u8.ToArray()),
				(shiftJis.GetBytes(names[1]), 0x0000, "b"u8.ToArray()),
				(shiftJis.GetBytes(names[2]), 0x0000, "c"u8.ToArray()),
				(shiftJis.GetBytes(names[3]), 0x0000, "d"u8.ToArray()),
			};

			var zipPath = Path.Combine(_dir, "legacy-sjis.zip");
			WriteStoredZip(zipPath, entries, comment: "legacy zip comment"u8.ToArray());

			var rawBytes = await service.ReadUndeterminedZipEntryNameBytesAsync(zipPath);
			Assert.IsNotNull(rawBytes);

			var detected = CharsetDetector.DetectFromBytes(rawBytes).Detected;
			Assert.IsNotNull(detected);
			Assert.IsTrue(detected.Confidence > 0.5f);
			Assert.AreEqual(shiftJis.CodePage, detected.Encoding.CodePage);

			// Verify SharpCompress extraction decodes the legacy names properly when given the detected encoding.
			var outDir = Path.Combine(_dir, "out");
			var result = await service.ExtractAsync(zipPath, outDir, new ArchiveExtractOptions { FileNameEncoding = detected.Encoding });
			Assert.IsTrue(result.Succeeded, result.Error);
			foreach (var name in names)
				Assert.IsTrue(File.Exists(Path.Combine(outDir, name)), $"Missing extracted entry: {name}");
		}

		[TestMethod]
		public async Task LegacyWindows1251Zip_DetectsCyrillicEncoding()
		{
			var service = new PosixArchiveService();
			var win1251 = Encoding.GetEncoding(1251);
			string[] names =
			[
				"Документы/Отчет_за_год.txt",
				"Документы/Резервная_копия.txt",
				"Документы/Список_файлов.txt",
			];

			var entries = new List<(byte[] NameBytes, ushort Flags, byte[] Data)>();
			foreach (var name in names)
				entries.Add((win1251.GetBytes(name), 0x0000, "data"u8.ToArray()));

			var zipPath = Path.Combine(_dir, "legacy-1251.zip");
			WriteStoredZip(zipPath, entries);

			var rawBytes = await service.ReadUndeterminedZipEntryNameBytesAsync(zipPath);
			Assert.IsNotNull(rawBytes);

			var detected = CharsetDetector.DetectFromBytes(rawBytes).Detected;
			Assert.IsNotNull(detected);
			Assert.IsTrue(detected.Confidence > 0.5f);
			Assert.AreEqual(win1251.CodePage, detected.Encoding.CodePage);
		}

		[TestMethod]
		public async Task NonZipCorruptMissingAndFifo_ReturnNullSafely()
		{
			var service = new PosixArchiveService();

			var tarPath = Path.Combine(_dir, "archive.tar.gz");
			await File.WriteAllBytesAsync(tarPath, [0x1F, 0x8B, 0x08, 0x00]);
			Assert.IsNull(await service.ReadUndeterminedZipEntryNameBytesAsync(tarPath));

			var corruptZip = Path.Combine(_dir, "corrupt.zip");
			await File.WriteAllBytesAsync(corruptZip, new byte[64]);
			Assert.IsNull(await service.ReadUndeterminedZipEntryNameBytesAsync(corruptZip));

			Assert.IsNull(await service.ReadUndeterminedZipEntryNameBytesAsync(Path.Combine(_dir, "missing.zip")));

			var fifoZip = Path.Combine(_dir, "fifo.zip");
			var psi = new ProcessStartInfo("mkfifo") { UseShellExecute = false };
			psi.ArgumentList.Add(fifoZip);
			using (var proc = Process.Start(psi)!)
			{
				await proc.WaitForExitAsync();
				Assert.AreEqual(0, proc.ExitCode);
			}

			var result = await service.ReadUndeterminedZipEntryNameBytesAsync(fifoZip).WaitAsync(TimeSpan.FromSeconds(2));
			Assert.IsNull(result);
		}

		[TestMethod]
		public async Task Zip64DirectoryOffsetThatOverflows_IsRejected()
		{
			var path = Path.Combine(_dir, "zip64-overflow.zip");
			using (var writer = new BinaryWriter(File.Create(path)))
			{
				writer.Write(0x06064B50u); // Zip64 EOCD signature
				writer.Write(44UL);        // Record size
				writer.Write((ushort)45);
				writer.Write((ushort)45);
				writer.Write(0u);
				writer.Write(0u);
				writer.Write(1UL);
				writer.Write(1UL);
				writer.Write(100UL);       // Central directory size
				writer.Write((ulong)long.MaxValue - 10); // Offset + size wraps around
				writer.Write(0x07064B50u); // Zip64 locator signature
				writer.Write(0u);
				writer.Write(0UL);
				writer.Write(1u);
				writer.Write(0x06054B50u); // EOCD signature
				writer.Write(0u);
				writer.Write(ushort.MaxValue);
				writer.Write(ushort.MaxValue);
				writer.Write(uint.MaxValue);
				writer.Write(uint.MaxValue);
				writer.Write((ushort)0);
			}

			Assert.IsNull(await new PosixArchiveService().ReadUndeterminedZipEntryNameBytesAsync(path));
		}

		private static void WriteStoredZip(string path, IReadOnlyList<(byte[] NameBytes, ushort Flags, byte[] Data)> entries, byte[]? comment = null)
		{
			using var fs = File.Create(path);
			using var writer = new BinaryWriter(fs);
			var cdRecords = new List<(uint Offset, byte[] NameBytes, ushort Flags, uint Crc, uint Size)>();

			foreach (var (nameBytes, flags, data) in entries)
			{
				var offset = (uint)fs.Position;
				var crc = Crc32.Update(0, data, data.Length);

				writer.Write(0x04034B50u); // Local file header signature
				writer.Write((ushort)20);  // Version needed
				writer.Write(flags);
				writer.Write((ushort)0);   // Compression: stored
				writer.Write((ushort)0);   // Mod time
				writer.Write((ushort)0);   // Mod date
				writer.Write(crc);
				writer.Write((uint)data.Length);
				writer.Write((uint)data.Length);
				writer.Write((ushort)nameBytes.Length);
				writer.Write((ushort)0);   // Extra length
				writer.Write(nameBytes);
				writer.Write(data);

				cdRecords.Add((offset, nameBytes, flags, crc, (uint)data.Length));
			}

			var cdStart = (uint)fs.Position;
			foreach (var rec in cdRecords)
			{
				writer.Write(0x02014B50u); // Central directory header signature
				writer.Write((ushort)20);  // Version made by
				writer.Write((ushort)20);  // Version needed
				writer.Write(rec.Flags);
				writer.Write((ushort)0);   // Compression: stored
				writer.Write((ushort)0);   // Mod time
				writer.Write((ushort)0);   // Mod date
				writer.Write(rec.Crc);
				writer.Write(rec.Size);
				writer.Write(rec.Size);
				writer.Write((ushort)rec.NameBytes.Length);
				writer.Write((ushort)0);   // Extra length
				writer.Write((ushort)0);   // Comment length
				writer.Write((ushort)0);   // Disk number start
				writer.Write((ushort)0);   // Internal file attributes
				writer.Write(0u);          // External file attributes
				writer.Write(rec.Offset);
				writer.Write(rec.NameBytes);
			}

			var cdSize = (uint)fs.Position - cdStart;
			writer.Write(0x06054B50u); // EOCD signature
			writer.Write((ushort)0);   // Disk number
			writer.Write((ushort)0);   // Start disk
			writer.Write((ushort)cdRecords.Count);
			writer.Write((ushort)cdRecords.Count);
			writer.Write(cdSize);
			writer.Write(cdStart);
			writer.Write((ushort)(comment?.Length ?? 0));
			if (comment is { Length: > 0 })
				writer.Write(comment);
		}
	}
}
