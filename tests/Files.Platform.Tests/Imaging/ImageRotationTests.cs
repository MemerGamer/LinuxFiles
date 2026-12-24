// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Abstractions.Imaging;
using Files.Platform.Posix.FileOperations;
using Files.Platform.Posix.Imaging;
using Files.Platform.Posix.Native;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkiaSharp;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Files.Platform.Tests.Imaging
{
	[TestClass]
	[SupportedOSPlatform("linux")]
	public sealed partial class ImageRotationTests
	{
		private readonly PosixImageRotationService _service = new();
		private string _dir = string.Empty;

		[TestInitialize]
		public void Setup()
		{
			_dir = Directory.CreateTempSubdirectory("files-rotate-").FullName;
		}

		[TestCleanup]
		public void Cleanup()
			=> Directory.Delete(_dir, true);

		[TestMethod]
		[DataRow(true)]
		[DataRow(false)]
		public async Task Png_TurnsThePixels_InAFolderWithMixedCase(bool clockwise)
		{
			// The path used to be changed to upper case, so that nothing happened
			var folder = Directory.CreateDirectory(Path.Combine(_dir, "My Photos 100% #1")).FullName;
			var path = Path.Combine(folder, "Holiday Picture.png");
			using var before = CreatePicture(5, 3);
			File.WriteAllBytes(path, Encode(before, SKEncodedImageFormat.Png));

			await _service.RotateAsync(path, clockwise);

			using var after = SKBitmap.Decode(path);
			AssertTurned(before, after, clockwise);
			CollectionAssert.AreEqual(new[] { "Holiday Picture.png" }, Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).ToArray());
		}

		[TestMethod]
		[DataRow(0, 1, false)]
		[DataRow(0, 2, true)]
		[DataRow(0, 4, false)]
		[DataRow(0, 8, true)]
		[DataRow(0, 16, false)]
		[DataRow(3, 1, true)]
		[DataRow(3, 2, false)]
		[DataRow(3, 4, true)]
		[DataRow(3, 8, false)]
		[DataRow(2, 8, true)]
		[DataRow(2, 16, true)]
		[DataRow(4, 8, false)]
		[DataRow(4, 16, true)]
		[DataRow(6, 8, true)]
		[DataRow(6, 16, false)]
		public async Task Png_EveryPixelLayout_KeepsItsPixels(int colorType, int depth, bool interlaced)
		{
			foreach (var (width, height) in new[] { (13, 9), (1, 7), (2, 1), (8, 8) })
			{
				var path = Path.Combine(_dir, "layout.png");
				var original = CreatePng(width, height, colorType, depth, interlaced);
				File.WriteAllBytes(path, original);
				using var before = SKBitmap.Decode(original);
				Assert.IsNotNull(before);

				await _service.RotateAsync(path, true);
				using var right = SKBitmap.Decode(path);
				AssertTurned(before, right, true);

				await _service.RotateAsync(path, false);
				using var back = SKBitmap.Decode(path);
				AssertSame(before, back);
			}
		}

		[TestMethod]
		public async Task Png_KeepsTextsColorsAndResolution()
		{
			var path = Path.Combine(_dir, "chunks.png");
			var density = new byte[9];
			BinaryPrimitives.WriteInt32BigEndian(density, 1000);
			BinaryPrimitives.WriteInt32BigEndian(density.AsSpan(4), 2000);
			density[8] = 1;
			var text = "Comment\0My picture"u8.ToArray();
			var gamma = new byte[] { 0, 0, 0xB1, 0x8F };
			var tail = "own data"u8.ToArray();
			File.WriteAllBytes(path, [.. CreatePng(4, 2, 2, 8, false, ("gAMA", gamma), ("pHYs", density), ("tEXt", text), ("pOSN", [1])), .. tail]);

			await _service.RotateAsync(path, true);

			var result = File.ReadAllBytes(path);
			var chunks = ReadChunks(result);
			CollectionAssert.AreEqual(new[] { "IHDR", "gAMA", "pHYs", "tEXt", "IDAT", "IEND" }, chunks.Select(x => x.Type).ToArray(), "A chunk that depends on the pixels does not stay");
			CollectionAssert.AreEqual(gamma, chunks[1].Data);
			Assert.AreEqual(2000, BinaryPrimitives.ReadInt32BigEndian(chunks[2].Data));
			Assert.AreEqual(1000, BinaryPrimitives.ReadInt32BigEndian(chunks[2].Data.AsSpan(4)));
			CollectionAssert.AreEqual(text, chunks[3].Data);
			CollectionAssert.AreEqual(tail, result[^tail.Length..]);
		}

		[TestMethod]
		public async Task Png_Animated_IsRefusedAndStays()
			=> await AssertRefusedAsync("animated.png", CreatePng(4, 2, 2, 8, false, ("acTL", new byte[8])));

		[TestMethod]
		public async Task DamagedImages_AreRefusedAndStay()
		{
			var png = CreatePng(40, 30, 2, 8, false);
			var flipped = (byte[])png.Clone();
			flipped[png.Length / 2] ^= 0x40;
			await AssertRefusedAsync("flipped.png", flipped);
			await AssertRefusedAsync("cut.png", png[..(png.Length / 2)]);
			await AssertRefusedAsync("text.png", "This is no picture"u8.ToArray());
			await AssertRefusedAsync("empty.jpg", []);

			var jpeg = CreateJpeg(8, 6);
			await AssertRefusedAsync("cut.jpg", jpeg[..12]);
			await AssertRefusedAsync("animation.gif", "GIF89a\u0001\0\u0001\0"u8.ToArray());

			var bitmap = CreateBmp(6, 4, 24, topDown: false);
			await AssertRefusedAsync("cut.bmp", bitmap[..^5]);

			// A TIFF directory that leads back to itself, and one outside of the file
			var tiff = CreateTiff(littleEndian: true, [6]);
			BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(8 + 2 + 2 * 12), 8);
			await AssertRefusedAsync("loop.tif", tiff);
			BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(4), 0xFFFFFFF0);
			await AssertRefusedAsync("outside.tif", tiff);
		}

		[TestMethod]
		[DataRow(int.MaxValue, int.MaxValue, 32)]
		[DataRow(int.MaxValue, -int.MaxValue, 32)]
		[DataRow(int.MaxValue, int.MaxValue, 1)]
		[DataRow(1 << 30, 1 << 30, 32)]
		[DataRow(int.MaxValue, 1, 32)]
		[DataRow(1, int.MaxValue, 32)]
		[DataRow(100_000, 100_000, 24)]
		public async Task Bmp_ImpossibleSize_IsRefusedEarly(int width, int height, int bitsPerPixel)
		{
			var bitmap = CreateBmp(6, 4, bitsPerPixel, topDown: false);
			BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(18), width);
			BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(22), height);
			await AssertRefusedEarlyAsync("size.bmp", bitmap);
		}

		[TestMethod]
		public async Task Bmp_ResultFarLargerThanTheFile_IsRefusedEarly()
		{
			// One row of single bits: each of them becomes a row of four bytes
			const int width = 150_000_000;
			var bitmap = new byte[62 + (width + 31) / 32 * 4];
			CreateBmp(6, 1, 1, topDown: false).AsSpan(0, 62).CopyTo(bitmap);
			BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(18), width);
			await AssertRefusedEarlyAsync("wide.bmp", bitmap);
		}

		[TestMethod]
		[DataRow(int.MaxValue, int.MaxValue, 6, 16)]
		[DataRow(int.MaxValue, int.MaxValue, 6, 8)]
		[DataRow(1 << 30, 1 << 30, 6, 16)]
		[DataRow(int.MaxValue, 1, 0, 1)]
		[DataRow(1, int.MaxValue, 0, 1)]
		[DataRow(20_000, 20_000, 6, 8)]
		// Within the limit for the pixels, but not with the rows that are needed at the same time
		[DataRow(1, 100_000_000, 6, 8)]
		// Within every limit, but far more than so few bytes can hold
		[DataRow(10_000, 12_000, 6, 8)]
		public async Task Png_ImpossibleSize_IsRefusedEarly(int width, int height, int colorType, int depth)
		{
			foreach (var interlaced in new[] { false, true })
			{
				var png = CreatePng(6, 4, colorType, depth, interlaced);
				BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
				BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
				BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), Crc(png[12..29]));
				await AssertRefusedEarlyAsync("size.png", png);
			}
		}

		[TestMethod]
		public async Task Png_OfOneColor_IsNotTakenForImpossible()
		{
			// Nothing compresses better, so this comes closest to the limit
			var path = Path.Combine(_dir, "black.png");
			using var black = new SKBitmap(new SKImageInfo(1200, 900, SKColorType.Rgba8888, SKAlphaType.Opaque));
			black.Erase(SKColors.Black);
			File.WriteAllBytes(path, Encode(black, SKEncodedImageFormat.Png));

			await _service.RotateAsync(path, true);
			await _service.RotateAsync(path, true);

			using var after = SKBitmap.Decode(path);
			Assert.AreEqual((1200, 900), (after.Width, after.Height));
			Assert.AreEqual(SKColors.Black, after.GetPixel(1199, 899));
		}

		[TestMethod]
		public async Task Tiff_OverlappingDirectories_AreRefusedEarly()
		{
			const int directories = 1000, entries = 5000, distance = 8;
			var tiff = new byte[8 + directories * distance + 2 + entries * 12 + 4];
			"II*\0"u8.CopyTo(tiff);
			BinaryPrimitives.WriteInt32LittleEndian(tiff.AsSpan(4), 8);
			for (var i = 0; i < directories; i++)
			{
				var start = 8 + i * distance;
				BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(start), entries);
				BinaryPrimitives.WriteInt32LittleEndian(tiff.AsSpan(start + 2 + entries * 12), i == directories - 1 ? 0 : start + distance);
			}

			await AssertRefusedEarlyAsync("overlapping.tif", tiff);
		}

		[TestMethod]
		public async Task Tiff_OverlappingXmpPackets_AreRefusedEarly()
		{
			var tiff = CreateTiffWithXmp(pages: 100, packet: new byte[50_000], shared: false);
			await AssertRefusedEarlyAsync("packets.tif", tiff);
		}

		[TestMethod]
		public async Task Tiff_PagesWithOneXmpPacket_AreTurned()
		{
			var path = Path.Combine(_dir, "shared.tif");
			File.WriteAllBytes(path, CreateTiffWithXmp(pages: 100, packet: "<x tiff:Orientation=\"1\"/>"u8.ToArray(), shared: true));

			await _service.RotateAsync(path, true);

			var result = File.ReadAllBytes(path);
			CollectionAssert.AreEqual(Enumerable.Repeat(6, 100).ToArray(), ReadTiffOrientations(result, true));
			StringAssert.Contains(Encoding.Latin1.GetString(result), "tiff:Orientation=\"6\"");
		}

		[TestMethod]
		public async Task Jpeg_WithMillionsOfSegments_IsRefusedEarly()
		{
			var jpeg = new byte[2 + 4 * 2_000_000];
			jpeg[0] = 0xFF;
			jpeg[1] = 0xD8;
			for (var i = 2; i < jpeg.Length; i += 4)
				new byte[] { 0xFF, 0xE5, 0, 2 }.CopyTo(jpeg, i);
			await AssertRefusedEarlyAsync("segments.jpg", jpeg);
		}

		[TestMethod]
		public void Cancel_StopsEveryKindOfImage()
		{
			foreach (var image in new[] { CreatePng(5, 5, 2, 8, false), CreatePng(5, 5, 2, 8, true), CreateBmp(6, 4, 24, false), CreateTiff(true, [1, 0]), CreateJpeg(8, 6, exifOrientation: 3) })
				Assert.ThrowsExactly<OperationCanceledException>(() => PosixImageRotationService.WriteRotated(image, true, Stream.Null, new CancellationToken(true)));
		}

		[TestMethod]
		public void Cancel_StopsBetweenTheRows()
		{
			var png = CreateNoise(1000, 700);
			foreach (var (image, enough) in new[] { (png, 100_000), (CreateBmp(1000, 700, 24, false), 5000) })
			{
				using var source = new CancellationTokenSource();
				using var output = new CancelingStream(source, enough);

				Assert.ThrowsExactly<OperationCanceledException>(() => PosixImageRotationService.WriteRotated(image, true, output, source.Token));

				Assert.IsLessThan(image.Length / 2, output.Length, "The rest is not written any more");
			}
		}

		[TestMethod]
		public async Task Cancel_LeavesTheOriginalAndNothingElse()
		{
			var path = Path.Combine(_dir, "photo.png");
			var original = CreatePng(20, 10, 2, 8, false);
			File.WriteAllBytes(path, original);
			using var source = new CancellationTokenSource();
			var hooks = new PosixFileOperationsHooks { TemporaryFileCreated = _ => source.Cancel() };

			await Assert.ThrowsAsync<OperationCanceledException>(() => new PosixImageRotationService(hooks).RotateAsync(path, true, source.Token));

			CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
			Assert.HasCount(1, Directory.GetFileSystemEntries(_dir));
		}

		[TestMethod]
		public async Task RandomDamage_NeverChangesTheImageWithoutBeingRead()
		{
			// Whatever the bytes say, the result is either a finished image or the untouched original
			var random = new Random(5);
			var path = Path.Combine(_dir, "random");
			foreach (var original in new[] { CreateJpeg(8, 6, exifOrientation: 3), CreateTiff(true, [1, 0]), CreateBmp(6, 4, 8, true), CreatePng(5, 5, 3, 4, true) })
			{
				for (var i = 0; i < 300; i++)
				{
					var damaged = (byte[])original.Clone();
					for (var j = random.Next(1, 4); j > 0; j--)
						damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
					File.WriteAllBytes(path, damaged);
					try
					{
						await _service.RotateAsync(path, true);
					}
					catch (ImageNotRotatableException)
					{
						CollectionAssert.AreEqual(damaged, File.ReadAllBytes(path));
					}

					Assert.HasCount(1, Directory.GetFileSystemEntries(_dir));
				}
			}
		}

		[TestMethod]
		[DataRow(0, true, 6)]
		[DataRow(0, false, 8)]
		[DataRow(1, true, 6)]
		[DataRow(6, true, 3)]
		[DataRow(3, true, 8)]
		[DataRow(8, true, 1)]
		[DataRow(6, false, 1)]
		[DataRow(2, true, 7)]
		[DataRow(4, false, 7)]
		[DataRow(5, true, 2)]
		public async Task Jpeg_ChangesOnlyTheOrientation(int before, bool clockwise, int after)
		{
			var path = Path.Combine(_dir, "photo.jpg");
			var original = CreateJpeg(16, 8, before);
			File.WriteAllBytes(path, original);
			using var shownBefore = DecodeUpright(original);

			await _service.RotateAsync(path, clockwise);

			var result = File.ReadAllBytes(path);
			using var codec = SKCodec.Create(new MemoryStream(result));
			Assert.AreEqual((SKEncodedOrigin)after, codec.EncodedOrigin);
			using var shownAfter = DecodeUpright(result);
			AssertTurned(shownBefore, shownAfter, clockwise);

			// Not encoded again: from the start of the pixel data on, every byte is the same
			CollectionAssert.AreEqual(original[FindScan(original)..], result[FindScan(result)..]);
		}

		[TestMethod]
		public async Task Jpeg_KeepsTheOtherMetadata()
		{
			var path = Path.Combine(_dir, "photo.jpg");
			var xmp = "http://ns.adobe.com/xap/1.0/\0<x tiff:Orientation=\"1\" xmp:Rating=\"5\"/>";
			var original = CreateJpeg(16, 8, exifOrientation: null, exifModel: "Camera", xmp: xmp);
			File.WriteAllBytes(path, original);

			await _service.RotateAsync(path, true);

			var result = Encoding.Latin1.GetString(File.ReadAllBytes(path));
			StringAssert.Contains(result, "Camera\0");
			StringAssert.Contains(result, "tiff:Orientation=\"6\" xmp:Rating=\"5\"");
			using var codec = SKCodec.Create(path);
			Assert.AreEqual(SKEncodedOrigin.RightTop, codec.EncodedOrigin);

			// The tag was added in order, before the model would come after it
			var tiff = File.ReadAllBytes(path)[(result.IndexOf("Exif\0\0", StringComparison.Ordinal) + 6)..];
			var directory = (int)BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan(4));
			Assert.AreEqual(2, BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(directory)));
			Assert.AreEqual(0x0110, BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(directory + 2)));
			Assert.AreEqual(0x0112, BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(directory + 14)));
		}

		[TestMethod]
		[DataRow(true)]
		[DataRow(false)]
		public async Task Tiff_TurnsEveryPage(bool littleEndian)
		{
			// The second page has no orientation of its own
			var path = Path.Combine(_dir, "pages.tiff");
			var original = CreateTiff(littleEndian, [6, 0, 3]);
			File.WriteAllBytes(path, original);

			await _service.RotateAsync(path, true);

			var result = File.ReadAllBytes(path);
			CollectionAssert.AreEqual(new[] { 3, 6, 8 }, ReadTiffOrientations(result, littleEndian));

			await _service.RotateAsync(path, false);
			CollectionAssert.AreEqual(new[] { 6, 1, 3 }, ReadTiffOrientations(File.ReadAllBytes(path), littleEndian));
		}

		[TestMethod]
		[DataRow(1, false)]
		[DataRow(4, true)]
		[DataRow(8, false)]
		[DataRow(24, false)]
		[DataRow(24, true)]
		[DataRow(32, false)]
		public async Task Bmp_TurnsThePixels(int bitsPerPixel, bool topDown)
		{
			var path = Path.Combine(_dir, "picture.bmp");
			var original = CreateBmp(7, 5, bitsPerPixel, topDown);
			File.WriteAllBytes(path, original);
			using var before = SKBitmap.Decode(original);
			Assert.IsNotNull(before);

			await _service.RotateAsync(path, true);

			using var after = SKBitmap.Decode(path);
			AssertTurned(before, after, true);
			Assert.AreEqual(new FileInfo(path).Length, BinaryPrimitives.ReadUInt32LittleEndian(File.ReadAllBytes(path).AsSpan(2)));

			await _service.RotateAsync(path, false);
			CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
		}

		[TestMethod]
		public async Task FailureHalfway_LeavesTheOriginalAndNothingElse()
		{
			var path = Path.Combine(_dir, "photo.png");
			var original = CreatePng(20, 10, 2, 8, false);
			File.WriteAllBytes(path, original);
			var time = File.GetLastWriteTimeUtc(path);

			foreach (var hooks in new[]
			{
				new PosixFileOperationsHooks { TemporaryFileCreated = _ => throw new IOException("The disk is full.") },
				new PosixFileOperationsHooks { CloseError = _ => 28 },
				new PosixFileOperationsHooks { RenameError = (_, _, _) => 5 },
			})
			{
				await Assert.ThrowsAsync<IOException>(() => new PosixImageRotationService(hooks).RotateAsync(path, true));
				CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
				Assert.AreEqual(time, File.GetLastWriteTimeUtc(path));
				Assert.HasCount(1, Directory.GetFileSystemEntries(_dir));
			}
		}

		[TestMethod]
		public async Task ChangeByAnotherProgram_IsNotOverwritten()
		{
			var path = Path.Combine(_dir, "photo.png");
			File.WriteAllBytes(path, CreatePng(20, 10, 2, 8, false));
			var edited = CreatePng(6, 6, 2, 8, false);
			var hooks = new PosixFileOperationsHooks { TemporaryFileCreated = _ => File.WriteAllBytes(path, edited) };

			await Assert.ThrowsAsync<IOException>(() => new PosixImageRotationService(hooks).RotateAsync(path, true));

			CollectionAssert.AreEqual(edited, File.ReadAllBytes(path));
			Assert.HasCount(1, Directory.GetFileSystemEntries(_dir));
		}

		[TestMethod]
		public async Task PermissionsAndTagsStay_AndTheTimeIsNew()
		{
			var path = Path.Combine(_dir, "photo.jpg");
			File.WriteAllBytes(path, CreateJpeg(8, 6));
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
			var hasTags = setxattr(path, "user.xdg.tags", "holiday"u8.ToArray(), 7, 0) == 0;

			var times = new List<long>();
			for (var i = 0; i < 2; i++)
			{
				await _service.RotateAsync(path, true);
				times.Add(new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeSeconds());
			}

			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(path));
			Assert.AreNotEqual(times[0], times[1], "Thumbnails tell versions of a file apart by whole seconds");
			if (hasTags)
			{
				var value = new byte[16];
				Assert.AreEqual(7, getxattr(path, "user.xdg.tags", value, value.Length));
				Assert.AreEqual("holiday", Encoding.UTF8.GetString(value, 0, 7));
			}
		}

		[TestMethod]
		public async Task Link_StaysALink_AndItsImageIsTurned()
		{
			var folder = Directory.CreateDirectory(Path.Combine(_dir, "real")).FullName;
			var image = Path.Combine(folder, "photo.png");
			File.WriteAllBytes(image, CreatePng(20, 10, 2, 8, false));
			var link = Path.Combine(_dir, "link.png");
			File.CreateSymbolicLink(link, "real/photo.png");

			await _service.RotateAsync(link, true);

			Assert.AreEqual("real/photo.png", new FileInfo(link).LinkTarget);
			using var after = SKBitmap.Decode(image);
			Assert.AreEqual(10, after.Width);
		}

		[TestMethod]
		public async Task ReadOnlyImage_IsNotReplaced()
		{
			if (Environment.IsPrivilegedProcess)
				Assert.Inconclusive("Permissions do not stop this user.");

			var path = Path.Combine(_dir, "photo.png");
			var original = CreatePng(20, 10, 2, 8, false);
			File.WriteAllBytes(path, original);
			File.SetUnixFileMode(path, UnixFileMode.UserRead);

			await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _service.RotateAsync(path, true));

			CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
		}

		[TestMethod]
		public async Task ImageOfSomeoneElse_KeepsItsOwnerOrStays()
		{
			const uint owner = 12345;
			var path = Path.Combine(_dir, "photo.png");
			var original = CreatePng(20, 10, 2, 8, false);
			File.WriteAllBytes(path, original);
			var service = new PosixImageRotationService(new PosixFileOperationsHooks { SourceOwner = () => owner });

			if (Environment.IsPrivilegedProcess)
			{
				await service.RotateAsync(path, true);
				Assert.IsTrue(PosixNative.TryStat(PosixNative.AtFdCwd, path, PosixNative.AtSymlinkNofollow, out var turned, out _));
				Assert.AreEqual(owner, turned.OwnerUserId);
				return;
			}

			await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.RotateAsync(path, true));

			CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
			Assert.HasCount(1, Directory.GetFileSystemEntries(_dir));
		}

		[TestMethod]
		public async Task TwoTurnsAtOnce_BothCount()
		{
			var path = Path.Combine(_dir, "photo.png");
			var original = CreatePng(20, 10, 2, 8, false);
			File.WriteAllBytes(path, original);

			await Task.WhenAll(_service.RotateAsync(path, true), _service.RotateAsync(path, true));

			using var before = SKBitmap.Decode(original);
			using var after = SKBitmap.Decode(path);
			Assert.AreEqual(20, after.Width);
			Assert.AreEqual(before.GetPixel(0, 0), after.GetPixel(19, 9));
		}

		[TestMethod]
		[DataRow(".PNG", true)]
		[DataRow(".jpg", true)]
		[DataRow(".tiff", true)]
		[DataRow(".gif", false)]
		[DataRow(".jxr", false)]
		[DataRow(null, false)]
		public void CanRotate_OnlyWhatWorks(string? extension, bool expected)
			=> Assert.AreEqual(expected, _service.CanRotate(extension));

		[LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
		private static partial int setxattr(string path, string name, byte[] value, nint size, int flags);

		[LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
		private static partial nint getxattr(string path, string name, byte[] value, nint size);

		private async Task AssertRefusedAsync(string name, byte[] content)
		{
			var folder = Directory.CreateDirectory(Path.Combine(_dir, "refused")).FullName;
			var path = Path.Combine(folder, name);
			File.WriteAllBytes(path, content);

			await Assert.ThrowsExactlyAsync<ImageNotRotatableException>(() => _service.RotateAsync(path, true), name);

			CollectionAssert.AreEqual(content, File.ReadAllBytes(path), name);
			Assert.HasCount(1, Directory.GetFileSystemEntries(folder), name);
			File.Delete(path);
		}

		/// <summary>Refused before anything of the claimed size is allocated or written.</summary>
		private async Task AssertRefusedEarlyAsync(string name, byte[] content)
		{
			var copy = (byte[])content.Clone();
			using var output = new CancelingStream(new CancellationTokenSource(), long.MaxValue);
			var before = GC.GetAllocatedBytesForCurrentThread();
			Assert.ThrowsExactly<ImageNotRotatableException>(() => PosixImageRotationService.WriteRotated(copy, true, output, CancellationToken.None), name);
			Assert.IsLessThan(4L * 1024 * 1024, GC.GetAllocatedBytesForCurrentThread() - before, name);
			Assert.AreEqual(0, output.Length, name);

			await AssertRefusedAsync(name, content);
		}

		private static void AssertTurned(SKBitmap before, SKBitmap after, bool clockwise)
		{
			Assert.AreEqual((before.Height, before.Width), (after.Width, after.Height));
			for (var y = 0; y < before.Height; y++)
			{
				for (var x = 0; x < before.Width; x++)
				{
					var turned = clockwise ? after.GetPixel(before.Height - 1 - y, x) : after.GetPixel(y, before.Width - 1 - x);
					Assert.AreEqual(before.GetPixel(x, y), turned, $"{x},{y}");
				}
			}
		}

		private static void AssertSame(SKBitmap expected, SKBitmap actual)
		{
			Assert.AreEqual((expected.Width, expected.Height), (actual.Width, actual.Height));
			for (var y = 0; y < expected.Height; y++)
			{
				for (var x = 0; x < expected.Width; x++)
					Assert.AreEqual(expected.GetPixel(x, y), actual.GetPixel(x, y), $"{x},{y}");
			}
		}

		private static SKBitmap CreatePicture(int width, int height)
		{
			var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
			for (var y = 0; y < height; y++)
			{
				for (var x = 0; x < width; x++)
					bitmap.SetPixel(x, y, new SKColor((byte)(x * 255 / width), (byte)(y * 255 / height), (byte)((x + y) % 2 * 200)));
			}

			return bitmap;
		}

		private static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format)
		{
			using var image = SKImage.FromBitmap(bitmap);
			using var data = image.Encode(format, 95);
			return data.ToArray();
		}

		/// <summary>Decodes a picture as a viewer that knows orientations shows it. This is written apart from the code under test.</summary>
		private static SKBitmap DecodeUpright(byte[] image)
		{
			using var codec = SKCodec.Create(new MemoryStream(image));
			using var stored = SKBitmap.Decode(codec);
			var (w, h) = (stored.Width, stored.Height);
			Func<int, int, (int X, int Y)> place = (int)codec.EncodedOrigin switch
			{
				2 => (x, y) => (w - 1 - x, y),
				3 => (x, y) => (w - 1 - x, h - 1 - y),
				4 => (x, y) => (x, h - 1 - y),
				5 => (x, y) => (y, x),
				6 => (x, y) => (h - 1 - y, x),
				7 => (x, y) => (h - 1 - y, w - 1 - x),
				8 => (x, y) => (y, w - 1 - x),
				_ => (x, y) => (x, y),
			};
			var swap = (int)codec.EncodedOrigin >= 5;
			var shown = new SKBitmap(swap ? h : w, swap ? w : h);
			for (var y = 0; y < h; y++)
			{
				for (var x = 0; x < w; x++)
				{
					var (toX, toY) = place(x, y);
					shown.SetPixel(toX, toY, stored.GetPixel(x, y));
				}
			}

			return shown;
		}

		private static int FindScan(byte[] jpeg)
			=> jpeg.AsSpan().IndexOf([(byte)0xFF, (byte)0xDA]);

		private static byte[] CreateJpeg(int width, int height, int? exifOrientation = 0, string? exifModel = null, string? xmp = null)
		{
			using var picture = CreatePicture(width, height);
			var jpeg = Encode(picture, SKEncodedImageFormat.Jpeg);
			var segments = new List<byte>();
			if (exifOrientation is > 0 || exifModel is not null)
			{
				// One entry in a little-endian directory at 8, and the text behind it
				var tiff = new byte[26];
				"II*\0"u8.CopyTo(tiff);
				tiff[4] = 8;
				tiff[8] = 1;
				var entry = tiff.AsSpan(10);
				BinaryPrimitives.WriteUInt16LittleEndian(entry, (ushort)(exifModel is null ? 0x0112 : 0x0110));
				BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], (ushort)(exifModel is null ? 3 : 2));
				BinaryPrimitives.WriteInt32LittleEndian(entry[4..], exifModel is null ? 1 : exifModel.Length + 1);
				BinaryPrimitives.WriteInt32LittleEndian(entry[8..], exifModel is null ? exifOrientation!.Value : 26);
				AddSegment([.. "Exif\0\0"u8, .. tiff, .. Encoding.ASCII.GetBytes(exifModel is null ? "" : exifModel + "\0")]);
			}

			if (xmp is not null)
				AddSegment(Encoding.UTF8.GetBytes(xmp));

			// After the JFIF segment
			var jfif = 4 + BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(4));
			return [.. jpeg[..jfif], .. segments, .. jpeg[jfif..]];

			void AddSegment(byte[] body)
				=> segments.AddRange([0xFF, 0xE1, (byte)((body.Length + 2) >> 8), (byte)(body.Length + 2), .. body]);
		}

		/// <summary>Pages without an orientation. They have one packet together, or each its own that begins a byte after the one before.</summary>
		private static byte[] CreateTiffWithXmp(int pages, byte[] packet, bool shared)
		{
			const int size = 2 + 2 * 12 + 4;
			var tiff = new byte[8 + pages * size + packet.Length + pages];
			"II*\0"u8.CopyTo(tiff);
			BinaryPrimitives.WriteInt32LittleEndian(tiff.AsSpan(4), 8);
			packet.CopyTo(tiff, 8 + pages * size);
			for (var i = 0; i < pages; i++)
			{
				var start = 8 + i * size;
				tiff[start] = 2;
				WriteEntry(start + 2, 0x0100, 3, 1, 77);
				WriteEntry(start + 14, 700, 1, packet.Length, 8 + pages * size + (shared ? 0 : i));
				BinaryPrimitives.WriteInt32LittleEndian(tiff.AsSpan(start + 26), i == pages - 1 ? 0 : start + size);
			}

			return tiff;

			void WriteEntry(int position, ushort tag, ushort type, int count, int value)
			{
				BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(position), tag);
				BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(position + 2), type);
				BinaryPrimitives.WriteInt32LittleEndian(tiff.AsSpan(position + 4), count);
				BinaryPrimitives.WriteInt32LittleEndian(tiff.AsSpan(position + 8), value);
			}
		}

		private static byte[] CreateNoise(int width, int height)
		{
			var pixels = new byte[width * height * 4];
			new Random(3).NextBytes(pixels);
			using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
			Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
			return Encode(bitmap, SKEncodedImageFormat.Png);
		}

		/// <summary>One directory for each orientation, with a width before the place of the tag; 0 leaves the tag out.</summary>
		private static byte[] CreateTiff(bool littleEndian, int[] orientations)
		{
			using var stream = new MemoryStream();
			stream.Write(littleEndian ? "II*\0"u8 : "MM\0*"u8);
			Write32(8);
			for (var i = 0; i < orientations.Length; i++)
			{
				var count = orientations[i] == 0 ? 1 : 2;
				Write16(count);
				WriteEntry(0x0100, 77);
				if (orientations[i] != 0)
					WriteEntry(0x0112, orientations[i]);
				Write32(i == orientations.Length - 1 ? 0 : (int)stream.Position + 4);
			}

			return stream.ToArray();

			void WriteEntry(int tag, int value)
			{
				Write16(tag);
				Write16(3);
				Write32(1);
				Write16(value);
				Write16(0);
			}

			void Write16(int value)
				=> stream.Write(littleEndian ? [(byte)value, (byte)(value >> 8)] : [(byte)(value >> 8), (byte)value]);

			void Write32(int value)
			{
				Write16(littleEndian ? value & 0xFFFF : value >> 16);
				Write16(littleEndian ? value >> 16 : value & 0xFFFF);
			}
		}

		private static int[] ReadTiffOrientations(byte[] tiff, bool littleEndian)
		{
			var result = new List<int>();
			for (var position = Read(4, 4); position != 0;)
			{
				var count = Read(position, 2);
				var entries = Enumerable.Range(0, count).Select(x => position + 2 + x * 12).ToArray();
				Assert.AreEqual(77, Read(entries.Single(x => Read(x, 2) == 0x0100) + 8, 2));
				CollectionAssert.AreEqual(entries.Select(x => Read(x, 2)).Order().ToArray(), entries.Select(x => Read(x, 2)).ToArray());
				result.Add(Read(entries.Single(x => Read(x, 2) == 0x0112) + 8, 2));
				position = Read(position + 2 + count * 12, 4);
			}

			return [.. result];

			int Read(int position, int size)
			{
				var bytes = tiff.AsSpan(position, size).ToArray();
				if (littleEndian)
					Array.Reverse(bytes);
				return bytes.Aggregate(0, (value, x) => value << 8 | x);
			}
		}

		private static byte[] CreateBmp(int width, int height, int bitsPerPixel, bool topDown)
		{
			var colors = bitsPerPixel <= 8 ? 1 << bitsPerPixel : 0;
			var stride = (width * bitsPerPixel + 31) / 32 * 4;
			var pixels = 54 + colors * 4;
			var data = new byte[pixels + stride * height];
			"BM"u8.CopyTo(data);
			foreach (var (position, value) in new[] { (2, data.Length), (10, pixels), (14, 40), (18, width), (22, topDown ? -height : height), (34, stride * height), (38, 1000), (42, 2000) })
				BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(position), value);
			data[26] = 1;
			data[28] = (byte)bitsPerPixel;
			for (var i = 0; i < colors; i++)
			{
				data[54 + i * 4] = (byte)(i * 37);
				data[55 + i * 4] = (byte)(i * 91);
				data[56 + i * 4] = (byte)(255 - i);
			}

			for (var y = 0; y < height; y++)
			{
				// Only the bits of pixels are set, not the padding
				for (var bit = 0; bit < width * bitsPerPixel; bit++)
				{
					if ((bit * 7 + y * 13) % 5 < 2)
						data[pixels + y * stride + bit / 8] |= (byte)(0x80 >> bit % 8);
				}
			}

			return data;
		}

		private static byte[] CreatePng(int width, int height, int colorType, int depth, bool interlaced, params (string Type, byte[] Data)[] extra)
		{
			var bitsPerPixel = depth * colorType switch { 2 => 3, 4 => 2, 6 => 4, _ => 1 };
			using var rows = new MemoryStream();
			var passes = interlaced
				? new[] { (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2) }
				: [(0, 0, 1, 1)];
			foreach (var (startX, startY, stepX, stepY) in passes)
			{
				var xs = Enumerable.Range(0, width).Where(x => x >= startX && (x - startX) % stepX == 0).ToArray();
				if (xs.Length == 0)
					continue;

				byte[] above = [];
				for (var y = startY; y < height; y += stepY)
				{
					var row = new byte[(xs.Length * bitsPerPixel + 7) / 8];
					for (var i = 0; i < xs.Length; i++)
					{
						for (var bit = 0; bit < bitsPerPixel; bit++)
						{
							if ((xs[i] * 11 + y * 7 + bit * 3 + xs[i] * y) % 5 < 2)
								row[(i * bitsPerPixel + bit) / 8] |= (byte)(0x80 >> (i * bitsPerPixel + bit) % 8);
						}
					}

					// The filter "up", so that reading has something to undo
					rows.WriteByte(2);
					rows.Write([.. row.Select((x, i) => (byte)(x - (above.Length == 0 ? 0 : above[i])))]);
					above = row;
				}
			}

			using var compressed = new MemoryStream();
			using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, true))
				zlib.Write(rows.ToArray());

			var header = new byte[13];
			BinaryPrimitives.WriteInt32BigEndian(header, width);
			BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
			header[8] = (byte)depth;
			header[9] = (byte)colorType;
			header[12] = (byte)(interlaced ? 1 : 0);

			using var png = new MemoryStream();
			png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
			WriteChunk("IHDR", header);
			if (colorType == 3)
				WriteChunk("PLTE", [.. Enumerable.Range(0, (1 << depth) * 3).Select(x => (byte)(x * 53))]);
			foreach (var (type, data) in extra)
				WriteChunk(type, data);

			// Split, as most programs do
			var pixels = compressed.ToArray();
			WriteChunk("IDAT", pixels[..(pixels.Length / 2)]);
			WriteChunk("IDAT", pixels[(pixels.Length / 2)..]);
			WriteChunk("IEND", []);
			return png.ToArray();

			void WriteChunk(string type, byte[] data)
			{
				byte[] body = [.. Encoding.ASCII.GetBytes(type), .. data];
				var number = new byte[4];
				BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
				png.Write(number);
				png.Write(body);
				BinaryPrimitives.WriteUInt32BigEndian(number, Crc(body));
				png.Write(number);
			}
		}

		private static List<(string Type, byte[] Data)> ReadChunks(byte[] png)
		{
			var chunks = new List<(string, byte[])>();
			for (var position = 8; chunks.Count == 0 || chunks[^1].Item1 != "IEND";)
			{
				var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(position));
				chunks.Add((Encoding.ASCII.GetString(png, position + 4, 4), png[(position + 8)..(position + 8 + length)]));
				Assert.AreEqual(Crc(png[(position + 4)..(position + 8 + length)]), BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(position + 8 + length)));
				position += length + 12;
			}

			return chunks;
		}

		private static uint Crc(byte[] data)
		{
			var crc = uint.MaxValue;
			foreach (var value in data)
			{
				crc ^= value;
				for (var bit = 0; bit < 8; bit++)
					crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
			}

			return ~crc;
		}

		/// <summary>Only counts what is written, and cancels once it is enough.</summary>
		private sealed class CancelingStream(CancellationTokenSource source, long enough) : Stream
		{
			private long _written;

			public override bool CanRead => false;

			public override bool CanSeek => false;

			public override bool CanWrite => true;

			public override long Length => _written;

			public override long Position { get => _written; set => throw new NotSupportedException(); }

			public override void Write(ReadOnlySpan<byte> buffer)
			{
				_written += buffer.Length;
				if (_written >= enough)
					source.Cancel();
			}

			public override void Write(byte[] buffer, int offset, int count)
				=> Write(buffer.AsSpan(offset, count));

			public override void Flush()
			{
			}

			public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

			public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

			public override void SetLength(long value) => throw new NotSupportedException();
		}
	}
}
