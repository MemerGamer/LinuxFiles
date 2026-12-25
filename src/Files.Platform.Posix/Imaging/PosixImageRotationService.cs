// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Abstractions.Imaging;
using Files.Platform.Posix.FileOperations;
using Files.Platform.Posix.Native;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Files.Platform.Posix.Imaging
{
	/// <inheritdoc/>
	public sealed class PosixImageRotationService(PosixFileOperationsHooks? hooks = null) : IImageRotationService
	{
		// One at a time: a second turn of the same image has to start from the result of the first
		private readonly SemaphoreSlim _gate = new(1, 1);

		/// <inheritdoc/>
		public bool CanRotate(string? extension)
			=> extension?.ToLowerInvariant() is ".png" or ".bmp" or ".jpg" or ".jpeg" or ".jfif" or ".tif" or ".tiff";

		/// <inheritdoc/>
		public async Task RotateAsync(string path, bool clockwise, CancellationToken cancellationToken = default)
		{
			await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
			try
			{
				await Task.Run(() => Rotate(path, clockwise, cancellationToken), cancellationToken).ConfigureAwait(false);
			}
			finally
			{
				_gate.Release();
			}
		}

		private void Rotate(string path, bool clockwise, CancellationToken cancellationToken)
		{
			if (!Path.IsPathRooted(path))
				throw new ImageNotRotatableException("Only local files can be turned.");

			// A link stays a link; the image it leads to is turned
			var target = FileSystemEntry.Canonicalize(path);
			var name = Path.GetFileName(target);

			// Replacing a file only takes a writable folder, but an image that is read-only is meant to stay as it is
			using (File.OpenHandle(target, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
			{
			}

			using var parent = DirectoryHandle.OpenPath(Path.GetDirectoryName(target) ?? "/");
			using var input = PosixNative.OpenFileAt(parent.Descriptor, name, path, false);
			var source = (int)input.SafeFileHandle.DangerousGetHandle();
			if (!PosixNative.TryStat(source, out var original))
				throw new IOException($"'{path}' cannot be inspected.");
			if (original.Size > ImageLimits.MaxFileBytes)
				throw ImageLimits.TooLarge();

			var image = new byte[original.Size];
			input.ReadExactly(image);
			cancellationToken.ThrowIfCancellationRequested();

			var temporaryName = $".files-{Guid.NewGuid():N}.part";
			var temporary = Path.Combine(parent.Path, temporaryName);
			var output = PosixNative.OpenFileAt(parent.Descriptor, temporaryName, temporary, true);
			var published = false;
			var size = 0L;
			try
			{
				using (output)
				{
					hooks?.TemporaryFileCreated?.Invoke(temporary);

					// The new file would belong to this user, and the owner of a private image could not open it any more
					if (!PosixNative.TryKeepOwner((int)output.SafeFileHandle.DangerousGetHandle(), hooks?.SourceOwner?.Invoke() ?? original.OwnerUserId))
						throw new UnauthorizedAccessException($"'{path}' belongs to another user.");

					var buffered = new BufferedStream(output, 256 * 1024);
					try
					{
						WriteRotated(image, clockwise, buffered, cancellationToken);
					}
					catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException)
					{
						// Sizes and offsets in a damaged file can lead anywhere
						throw new ImageNotRotatableException("The image is damaged.", ex);
					}

					buffered.Flush();
					size = output.Length;

					CopyMetadata(source, (int)output.SafeFileHandle.DangerousGetHandle(), original, path);

					// On the disk before it takes the name of the original, so that not even a power cut leaves neither of them
					output.Flush(true);
					PosixNative.CloseWritten(output, hooks?.CloseError?.Invoke(path), path);
				}

				cancellationToken.ThrowIfCancellationRequested();
				if (!PosixNative.SameFileVersion(original, PosixNative.StatAt(parent.Descriptor, name, path)))
					throw new IOException("The image was changed by another program.");

				var onServer = hooks?.IsServer?.Invoke(parent.Path) ?? MountTable.Load().IsServer(parent.Path);
				FileReplacement.Replace(parent, temporaryName, name, size, onServer, path, hooks);
				published = true;
			}
			catch (FileOperationException ex)
			{
				throw new FailedOperationException(ex.Kind, ex.Message);
			}
			finally
			{
				if (!published)
				{
					TryDelete(parent, temporaryName, temporary);
					TryDelete(parent, FileReplacement.GetStoredName(temporaryName), temporary);
				}
			}
		}

		/// <summary>The content decides, as the extension may be wrong. The array is changed on the way.</summary>
		internal static void WriteRotated(byte[] image, bool clockwise, Stream output, CancellationToken cancellationToken)
		{
			ReadOnlySpan<byte> start = image;
			if (start.StartsWith(PngRotation.Signature))
				PngRotation.Rotate(image, clockwise, output, cancellationToken);
			else if (image is [0xFF, 0xD8, 0xFF, ..])
				ImageOrientation.RotateJpeg(image, clockwise, output, cancellationToken);
			else if (start.StartsWith("II*\0"u8) || start.StartsWith("MM\0*"u8))
				ImageOrientation.RotateTiff(image, clockwise, output, cancellationToken);
			else if (start.StartsWith("BM"u8))
				BmpRotation.Rotate(image, clockwise, output, cancellationToken);
			else
				throw new ImageNotRotatableException("The kind of image is not supported.");
		}

		/// <summary>Group, access list, tags and permissions stay; only the time of the change is new.</summary>
		private static void CopyMetadata(int source, int destination, PosixStat original, string path)
		{
			const uint groupBits = 0x38;
			var complete = PosixNative.TryCopyAccess(source, destination) || !OperatingSystem.IsLinux();
			var mode = complete ? original.Mode : original.Mode & ~groupBits;

			// Thumbnails are found by whole seconds, so two turns within one second would show the first one
			var now = DateTimeOffset.UtcNow;
			var seconds = now.ToUnixTimeSeconds();
			if (seconds == original.ModifiedSeconds)
				seconds++;

			var nanoseconds = (uint)(now.Ticks % TimeSpan.TicksPerSecond * 100);
			PosixNative.SetMetadataOfNewFile(destination, original with { Mode = mode, ModifiedSeconds = seconds, ModifiedNanoseconds = nanoseconds }, path);
		}

		private static void TryDelete(DirectoryHandle parent, string name, string displayPath)
		{
			try
			{
				PosixNative.UnlinkAt(parent.Descriptor, name, 0, displayPath);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
			}
		}
	}
}
