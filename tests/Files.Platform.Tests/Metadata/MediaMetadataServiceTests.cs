// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Abstractions.Metadata;
using Files.Platform.Linux;
using Files.Platform.Linux.Metadata;
using Files.Platform.Linux.Thumbnails;
using Files.Platform.Posix;
using Files.Platform.Posix.Launching;
using Files.Platform.Posix.Metadata;
using Files.Platform.Tests.Thumbnails;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;

namespace Files.Platform.Tests.Metadata
{
	[TestClass]
	[SupportedOSPlatform("linux")]
	public sealed class MediaMetadataServiceTests
	{
		private string _dir = string.Empty;

		[TestInitialize]
		public void Setup()
		{
			_dir = Path.Combine(Path.GetTempPath(), "files-meta-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(_dir);
		}

		[TestCleanup]
		public void Cleanup()
		{
			if (Directory.Exists(_dir))
				Directory.Delete(_dir, recursive: true);
		}

		[TestMethod]
		public void DiRegistration_RegistersPosixAndLinuxServices()
		{
			using var posix = new ServiceCollection().AddPosixPlatform().BuildServiceProvider();
			Assert.IsInstanceOfType<PosixMediaMetadataService>(posix.GetRequiredService<IMediaMetadataService>());

			using var linux = new ServiceCollection().AddLinuxPlatform().BuildServiceProvider();
			Assert.IsInstanceOfType<LinuxMediaMetadataService>(linux.GetRequiredService<IMediaMetadataService>());
		}

		[TestMethod]
		public async Task ImageDimensions_ReadsPngAndSwapsOrientationWhenExifRotated()
		{
			using var service = new PosixMediaMetadataService();

			var pngPath = Path.Combine(_dir, "sample.png");
			await File.WriteAllBytesAsync(pngPath, TestImages.CreatePng(37, 19));
			var pngMeta = await service.GetMetadataAsync(pngPath);

			Assert.IsNotNull(pngMeta);
			Assert.AreEqual(37, pngMeta.Width);
			Assert.AreEqual(19, pngMeta.Height);
			Assert.IsNull(pngMeta.Duration);

			var rotatedJpegPath = Path.Combine(_dir, "rotated.jpg");
			await File.WriteAllBytesAsync(rotatedJpegPath, CreateJpegWithExifOrientation(40, 20, orientation: 6));
			var rotatedMeta = await service.GetMetadataAsync(rotatedJpegPath);

			Assert.IsNotNull(rotatedMeta);
			Assert.AreEqual(20, rotatedMeta.Width);
			Assert.AreEqual(40, rotatedMeta.Height);
		}

		[TestMethod]
		public async Task NonMediaCorruptMissingAndFifo_ReturnNullWithoutBlocking()
		{
			using var service = new PosixMediaMetadataService();

			var txtPath = Path.Combine(_dir, "notes.txt");
			await File.WriteAllTextAsync(txtPath, "hello");
			Assert.IsNull(await service.GetMetadataAsync(txtPath));

			var corruptPath = Path.Combine(_dir, "broken.png");
			await File.WriteAllBytesAsync(corruptPath, [1, 2, 3, 4, 5]);
			Assert.IsNull(await service.GetMetadataAsync(corruptPath));

			Assert.IsNull(await service.GetMetadataAsync(Path.Combine(_dir, "missing.png")));
			Assert.IsNull(await service.GetMetadataAsync(_dir));
			Assert.IsNull(await service.GetMetadataAsync("relative.png"));

			var fifoPath = Path.Combine(_dir, "pipe.png");
			RunTool("mkfifo", [fifoPath]);
			var meta = await service.GetMetadataAsync(fifoPath).WaitAsync(TimeSpan.FromSeconds(2));
			Assert.IsNull(meta);
		}

		[TestMethod]
		public async Task Cache_HitsWhenUnchangedAndInvalidatesWhenFileChanges()
		{
			var mediaPath = Path.Combine(_dir, "clip.mp4");
			await File.WriteAllBytesAsync(mediaPath, [0x00, 0x01, 0x02, 0x03]);

			var runner = new FakeProbeRunner("[STREAM]\ncodec_type=video\nwidth=640\nheight=360\n[/STREAM]\n[FORMAT]\nduration=12.5\n[/FORMAT]\n");
			var options = new LinuxMediaMetadataOptions
			{
				SandboxProbes = true,
				IsSandboxAvailable = () => true,
			};
			using var service = new LinuxMediaMetadataService(options, new FakeLocator("/usr/bin/ffprobe"), runner);

			var first = await service.GetMetadataAsync(mediaPath);
			var second = await service.GetMetadataAsync(mediaPath);

			Assert.IsNotNull(first);
			Assert.AreEqual(640, first.Width);
			Assert.AreEqual(360, first.Height);
			Assert.AreEqual(TimeSpan.FromSeconds(12.5), first.Duration);
			Assert.AreEqual(first, second);
			Assert.AreEqual(1, runner.Calls.Count, "Second lookup for unchanged file should hit cache.");

			// Modify file size and mtime so stat stamp changes.
			await File.WriteAllBytesAsync(mediaPath, [0x00, 0x01, 0x02, 0x03, 0x04, 0x05]);
			runner.Output = "[STREAM]\ncodec_type=video\nwidth=1280\nheight=720\n[/STREAM]\n[FORMAT]\nduration=30.0\n[/FORMAT]\n";

			var third = await service.GetMetadataAsync(mediaPath);
			Assert.IsNotNull(third);
			Assert.AreEqual(1280, third.Width);
			Assert.AreEqual(720, third.Height);
			Assert.AreEqual(2, runner.Calls.Count);
		}

		[TestMethod]
		public async Task AudioVideoProbe_UsesSandboxAndNoShellInterpolation()
		{
			var weirdPath = Path.Combine(_dir, "song $(touch pwned); 'test'.mp3");
			await File.WriteAllBytesAsync(weirdPath, [0x49, 0x44, 0x33, 0x03]);

			var runner = new FakeProbeRunner("[FORMAT]\nduration=4.25\n[/FORMAT]\n");
			var sandboxedOptions = new LinuxMediaMetadataOptions
			{
				SandboxProbes = true,
				IsSandboxAvailable = () => true,
			};
			using var sandboxed = new LinuxMediaMetadataService(sandboxedOptions, new FakeLocator("/usr/bin/ffprobe"), runner);

			var meta = await sandboxed.GetMetadataAsync(weirdPath);
			Assert.IsNotNull(meta);
			Assert.AreEqual(TimeSpan.FromSeconds(4.25), meta.Duration);
			var call = runner.Calls.Single();
			Assert.AreEqual("bwrap", call.FileName);
			CollectionAssert.Contains(call.Arguments.ToList(), "/usr/bin/ffprobe");
			CollectionAssert.Contains(call.Arguments.ToList(), "file:" + weirdPath);
			CollectionAssert.Contains(call.Arguments.ToList(), "-protocol_whitelist");

			// When sandbox is unavailable and AllowUnsandboxedProbes is false, probing is skipped.
			var blockedRunner = new FakeProbeRunner("[FORMAT]\nduration=4.25\n[/FORMAT]\n");
			var blockedOptions = new LinuxMediaMetadataOptions
			{
				SandboxProbes = false,
				IsSandboxAvailable = () => false,
				AllowUnsandboxedProbes = false,
			};
			using var blocked = new LinuxMediaMetadataService(blockedOptions, new FakeLocator("/usr/bin/ffprobe"), blockedRunner);
			Assert.IsNull(await blocked.GetMetadataAsync(weirdPath));
			Assert.AreEqual(0, blockedRunner.Calls.Count);
		}

		[TestMethod]
		public async Task CancellationAndTimeout_DoNotCacheIncompleteResults()
		{
			var mediaPath = Path.Combine(_dir, "slow.mkv");
			await File.WriteAllBytesAsync(mediaPath, [0x1A, 0x45, 0xDF, 0xA3]);

			var runner = new BlockingProbeRunner("[FORMAT]\nduration=9.0\n[/FORMAT]\n");
			var options = new LinuxMediaMetadataOptions
			{
				Timeout = TimeSpan.FromMilliseconds(80),
				AllowUnsandboxedProbes = true,
				SandboxProbes = false,
			};
			using var service = new LinuxMediaMetadataService(options, new FakeLocator("/usr/bin/ffprobe"), runner);

			// Per-file timeout returns null and does not poison the cache.
			var timedOut = await service.GetMetadataAsync(mediaPath);
			Assert.IsNull(timedOut);

			// Caller cancellation throws OperationCanceledException and does not cache.
			using var cts = new CancellationTokenSource(40);
			await Assert.ThrowsAsync<OperationCanceledException>(() => service.GetMetadataAsync(mediaPath, cts.Token));

			// Once probe completes promptly, it succeeds and caches.
			runner.Delay = TimeSpan.Zero;
			var meta = await service.GetMetadataAsync(mediaPath);
			Assert.IsNotNull(meta);
			Assert.AreEqual(TimeSpan.FromSeconds(9), meta.Duration);
		}

		[TestMethod]
		public void ParseFfprobeOutput_HandlesVideoAudioCoverArtAndMalformedValues()
		{
			var video = LinuxMediaMetadataService.ParseFfprobeOutput(
				"""
				[STREAM]
				codec_type=video
				width=1920
				height=1080
				DISPOSITION:attached_pic=0
				[/STREAM]
				[STREAM]
				codec_type=audio
				[/STREAM]
				[FORMAT]
				duration=65.500000
				[/FORMAT]
				""");
			Assert.AreEqual(new MediaMetadata(1920, 1080, TimeSpan.FromSeconds(65.5)), video);

			var mp3WithCover = LinuxMediaMetadataService.ParseFfprobeOutput(
				"""
				[STREAM]
				codec_type=audio
				duration=183.2
				[/STREAM]
				[STREAM]
				codec_type=video
				width=500
				height=500
				DISPOSITION:attached_pic=1
				[/STREAM]
				[FORMAT]
				duration=N/A
				[/FORMAT]
				""");
			Assert.IsNotNull(mp3WithCover);
			Assert.IsNull(mp3WithCover.Width);
			Assert.IsNull(mp3WithCover.Height);
			Assert.AreEqual(TimeSpan.FromSeconds(183.2), mp3WithCover.Duration);

			Assert.IsNull(LinuxMediaMetadataService.ParseFfprobeOutput("[FORMAT]\nduration=N/A\n[/FORMAT]"));
			Assert.IsNull(LinuxMediaMetadataService.ParseFfprobeOutput("[FORMAT]\nduration=-5\n[/FORMAT]"));
		}

		[TestMethod]
		public async Task RealFfprobeInBubblewrap_ReadsSyntheticWavDuration()
		{
			if (!BubblewrapSandbox.IsAvailable() || !File.Exists("/usr/bin/ffmpeg") || !File.Exists("/usr/bin/ffprobe"))
				return;

			var wavPath = Path.Combine(_dir, "tone.wav");
			RunTool("ffmpeg", ["-nostdin", "-v", "error", "-f", "lavfi", "-i", "anullsrc=r=8000:cl=mono", "-t", "2", "-y", wavPath]);

			using var service = new LinuxMediaMetadataService();
			var meta = await service.GetMetadataAsync(wavPath);

			Assert.IsNotNull(meta);
			Assert.IsTrue(meta.HasDuration);
			Assert.IsTrue(meta.Duration!.Value >= TimeSpan.FromSeconds(1.8) && meta.Duration.Value <= TimeSpan.FromSeconds(2.2),
				$"Unexpected duration: {meta.Duration}");
		}

		private static void RunTool(string fileName, IReadOnlyList<string> arguments)
		{
			var psi = new ProcessStartInfo(fileName) { UseShellExecute = false };
			foreach (var arg in arguments)
				psi.ArgumentList.Add(arg);

			using var process = Process.Start(psi)!;
			process.WaitForExit();
			Assert.AreEqual(0, process.ExitCode, $"{fileName} failed with exit code {process.ExitCode}");
		}

		private static byte[] CreateJpegWithExifOrientation(int width, int height, ushort orientation)
		{
			using var bitmap = new SKBitmap(width, height);
			bitmap.Erase(SKColors.Blue);
			using var image = SKImage.FromBitmap(bitmap);
			using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
			var jpeg = data.ToArray();

			// Minimal TIFF little-endian EXIF APP1 block containing tag 0x0112 (Orientation).
			byte[] app1Payload =
			[
				(byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
				(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0,
				1, 0,
				0x12, 0x01, // Tag: Orientation
				3, 0,       // Type: SHORT
				1, 0, 0, 0, // Count: 1
				(byte)(orientation & 0xFF), (byte)(orientation >> 8), 0, 0,
				0, 0, 0, 0,
			];
			var segmentLen = app1Payload.Length + 2;
			using var ms = new MemoryStream(jpeg.Length + segmentLen + 2);
			ms.Write(jpeg, 0, 2); // SOI (FF D8)
			ms.WriteByte(0xFF);
			ms.WriteByte(0xE1); // APP1
			ms.WriteByte((byte)(segmentLen >> 8));
			ms.WriteByte((byte)(segmentLen & 0xFF));
			ms.Write(app1Payload, 0, app1Payload.Length);
			ms.Write(jpeg, 2, jpeg.Length - 2);
			return ms.ToArray();
		}

		private sealed class FakeLocator(string path) : IExecutableLocator
		{
			public string? Locate(string name) => name == "ffprobe" ? path : null;
		}

		private sealed class FakeProbeRunner(string output) : IMediaProbeRunner
		{
			public string Output { get; set; } = output;
			public List<(string FileName, IReadOnlyList<string> Arguments)> Calls { get; } = new();

			public Task<string?> RunAsync(string fileName, IReadOnlyList<string> arguments, int maxOutputBytes, CancellationToken cancellationToken)
			{
				cancellationToken.ThrowIfCancellationRequested();
				Calls.Add((fileName, arguments));
				return Task.FromResult<string?>(Output);
			}
		}

		private sealed class BlockingProbeRunner(string output) : IMediaProbeRunner
		{
			public TimeSpan Delay { get; set; } = TimeSpan.FromSeconds(5);

			public async Task<string?> RunAsync(string fileName, IReadOnlyList<string> arguments, int maxOutputBytes, CancellationToken cancellationToken)
			{
				if (Delay > TimeSpan.Zero)
					await Task.Delay(Delay, cancellationToken).ConfigureAwait(false);
				return output;
			}
		}
	}
}
