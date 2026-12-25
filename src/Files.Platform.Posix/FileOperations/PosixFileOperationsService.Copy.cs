// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Files.Platform.Abstractions.FileOperations;
using Files.Platform.Posix.Native;
using Microsoft.Win32.SafeHandles;

namespace Files.Platform.Posix.FileOperations
{
	public sealed partial class PosixFileOperationsService
	{
		private const int CopyBufferSize = 1024 * 1024;

		/// <summary>The unit in which holes of a sparse file are recognised and left out of the copy.</summary>
		private const int SparseBlockSize = 64 * 1024;

		/// <summary>copy_file_range chunks: large enough to amortise syscalls, small enough to report progress and check cancellation.</summary>
		private const long KernelCopyChunkSize = 8 * 1024 * 1024;

		/// <summary>copy_file_range retries for a chunk interrupted (EINTR) before anything was transferred; past this, the managed loop takes over.</summary>
		private const int MaxKernelCopyEintrRetries = 16;

		// Errnos of the kernel fast-copy primitives that only mean "not supported here"; anything else is a real error.
		private const int Eintr = 4;
		private const int Eperm = 1;
		private const int Ebadf = 9;
		private const int Eacces = 13;
		private const int Exdev = 18;
		private const int Einval = 22;
		private const int Enotty = 25;
		private const int Enosys = 38;
		private const int Eopnotsupp = 95;

		internal async Task CopyRestoreEntryAsync(string source, string destination, DirectoryHandle sourceParent, DirectoryHandle destinationParent, CancellationToken cancellationToken)
		{
			var context = new FileOperationContext(null, cancellationToken, _hooks);
			var sourceStat = PosixNative.StatAt(sourceParent.Descriptor, Path.GetFileName(source), source);
			if (!sourceStat.IsDirectory)
			{
				var entry = await CopyEntryAsync(source, destination, context, verifySource: true, destinationParent, sourceParent).ConfigureAwait(false);
				if (entry.Status != FileOperationStatus.Succeeded)
					throw new FailedOperationException(entry.ErrorKind, entry.ErrorMessage ?? "The trashed item could not be copied.");
				return;
			}

			var temporaryName = ".files-restore-" + Guid.NewGuid().ToString("N");
			var temporary = Path.Combine(Path.GetDirectoryName(destination)!, temporaryName);
			PosixNative.MkdirAt(destinationParent.Descriptor, temporaryName, 0x1C0, temporary);
			var temporaryStat = PosixNative.StatAt(destinationParent.Descriptor, temporaryName, temporary);
			var published = false;
			try
			{
				using var staging = DirectoryHandle.OpenChild(destinationParent.Descriptor, temporaryName, temporary);
				if (!staging.IsSameEntry(temporaryStat))
					throw new IOException("The restore staging folder changed.");
				_hooks?.DirectoryCreated?.Invoke(temporary);
				var result = await CopyDirectoryAsync(source, temporary, context, verifySource: true, sourceParent, destinationParent, merge: true, staging).ConfigureAwait(false);
				if (result.Status != FileOperationStatus.Succeeded)
					throw new FailedOperationException(result.ErrorKind, result.ErrorMessage ?? "The trashed folder could not be copied.");
				cancellationToken.ThrowIfCancellationRequested();
				if (!PosixNative.SameEntry(temporaryStat, PosixNative.StatAt(destinationParent.Descriptor, temporaryName, temporary)))
					throw new IOException("The restore staging folder changed.");
				PosixNative.RenameAt(destinationParent.Descriptor, temporaryName, destinationParent.Descriptor, Path.GetFileName(destination), false, destination, _hooks);
				published = true;
			}
			finally
			{
				if (!published && destinationParent.EntryExists(temporaryName))
				{
					if (!PosixNative.SameEntry(temporaryStat, PosixNative.StatAt(destinationParent.Descriptor, temporaryName, temporary)))
						throw new IOException("The restore staging folder changed; its replacement was left untouched.");
					destinationParent.DeleteEntry(temporaryName);
				}
			}
		}

		private async Task<Outcome> CopyTopLevelAsync(string source, string? newName, string destinationDirectory, FileOperationContext context, DirectoryHandle sourceParent, DirectoryHandle destinationParent)
		{
			var name = Path.GetFileName(source);
			var targetName = newName ?? name;
			// A name with a separator would place the item outside the destination folder
			if (FileNameGenerator.Validate(targetName) is { } invalid)
				return Outcome.Fail(invalid, "The name is not valid for the file system.", source);

			var sourceKind = FileSystemEntry.GetKindAt(sourceParent.Descriptor, name);
			if (sourceKind == EntryKind.None)
				return Outcome.Fail(FileOperationErrorKind.NotFound, "The source does not exist.", source);

			var followedKind = sourceKind == EntryKind.Symlink && context.FollowSymlinks ? FileSystemEntry.GetKindFollowing(source) : sourceKind;
			var destinationCanonical = FileSystemEntry.Canonicalize(destinationDirectory);

			if (followedKind == EntryKind.Directory)
			{
				var sourceCanonical = sourceKind == EntryKind.Symlink ? FileSystemEntry.Canonicalize(source) : FileSystemEntry.CanonicalizeEntry(source);
				if (FileSystemEntry.IsSameOrInside(destinationCanonical, sourceCanonical))
					return Outcome.Fail(FileOperationErrorKind.InvalidDestination, "A folder cannot be copied into itself.", destinationDirectory);
			}

			var destination = Path.Combine(destinationDirectory, targetName);
			if (PosixNative.TryStat(sourceParent.Descriptor, out var parentStat) && destinationParent.IsSameEntry(parentStat))
			{
				// Copying next to the original always keeps both
				var unique = FileNameGenerator.GenerateUniqueName(targetName, followedKind == EntryKind.Directory, destinationParent.EntryExists);
				destination = Path.Combine(destinationDirectory, unique);
			}

			return await CopyEntryAsync(source, destination, context, verifySource: false, destinationParent, sourceParent).ConfigureAwait(false);
		}

		/// <summary>Copies one entry (recursively for folders) to <paramref name="destination"/>, applying the conflict policy.</summary>
		private async Task<Outcome> CopyEntryAsync(string source, string destination, FileOperationContext context, bool verifySource, DirectoryHandle destinationParent, DirectoryHandle? parent = null)
		{
			context.CancellationToken.ThrowIfCancellationRequested();

			var sourceKind = parent is null ? FileSystemEntry.GetKind(source) : FileSystemEntry.GetKindAt(parent.Descriptor, Path.GetFileName(source));
			if (sourceKind == EntryKind.Symlink && context.FollowSymlinks)
				sourceKind = FileSystemEntry.GetKindFollowing(source);

			if (sourceKind == EntryKind.None)
				return Outcome.Fail(FileOperationErrorKind.NotFound, "The source does not exist (or is a broken link).", source);

			if (sourceKind == EntryKind.Special)
				return Outcome.Fail(FileOperationErrorKind.UnsupportedFileType, "FIFOs, sockets and device files cannot be copied.", source);

			try
			{
				ThrowIfInvalidName(destination);

				var sourceIsDirectory = sourceKind == EntryKind.Directory;
				var resolved = await ResolveConflictAsync(context, source, destination, sourceIsDirectory, FileSystemEntry.GetKindAt(destinationParent.Descriptor, Path.GetFileName(destination)), destinationParent).ConfigureAwait(false);
				if (resolved.Early is { } early)
					return early;

				destination = resolved.Destination;
				ThrowIfInvalidName(destination);

				return sourceKind switch
				{
					EntryKind.Directory => await CopyDirectoryAsync(source, destination, context, verifySource, parent, destinationParent, resolved.Replace).ConfigureAwait(false),
					EntryKind.Symlink => CopyLink(source, destination, resolved.Replace, context, parent, destinationParent),
					_ => await CopyFileAsync(source, destination, resolved.Replace, context, verifySource, parent, destinationParent).ConfigureAwait(false),
				};
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception ex) when (ex is not OutOfMemoryException)
			{
				return Outcome.FromException(ex, ex is FileOperationException ? destination : source);
			}
		}

		private async Task<Outcome> CopyDirectoryAsync(string source, string destination, FileOperationContext context, bool verifySource, DirectoryHandle? parent, DirectoryHandle destinationParent, bool merge, DirectoryHandle? staging = null)
		{
			string? canonical = null;
			string? left = null;
			if (context.FollowSymlinks)
			{
				canonical = FileSystemEntry.Canonicalize(source);
				if (!context.ActiveDirectories.Add(canonical))
					return Outcome.Skipped();
			}

			try
			{
				using var handle = OpenSourceDirectory(source, parent, context);
				if (!PosixNative.TryStat(handle.Descriptor, out var metadata))
					throw new IOException($"Cannot inspect '{source}'.");
				if (destinationParent.IsSameOrInside(metadata))
					return Outcome.Fail(FileOperationErrorKind.InvalidDestination, "A folder cannot be copied into itself.", destination);
				var destinationName = Path.GetFileName(destination);
				var created = staging is null && !destinationParent.EntryExists(destinationName);
				if (!created && !merge)
					throw PosixNative.CreateException(17, destination);
				if (created)
				{
					PosixNative.MkdirAt(destinationParent.Descriptor, destinationName, 0x1C0, destination);
					left = destination;
					context.Hooks?.DirectoryCreated?.Invoke(destination);
				}
				using var destinationHandle = staging is null
					? DirectoryHandle.OpenChild(destinationParent.Descriptor, destinationName, destination)
					: DirectoryHandle.OpenChild(staging.Descriptor, ".", destination);
				left = destination;

				var result = Outcome.Success(destination);
				try
				{
					foreach (var name in handle.ListNames())
					{
						var childOutcome = await CopyEntryAsync(Path.Combine(source, name), Path.Combine(destination, name), context, verifySource, destinationHandle, context.FollowSymlinks ? null : handle).ConfigureAwait(false);
						result = result.Combine(childOutcome, destination);
					}
				}
				catch (OperationCanceledException)
				{
					// The outermost folder is the last one to get here
					context.IncompleteFolder = destination;
					throw;
				}

				if (created || staging is not null)
				{
					if (verifySource)
						metadata = CopyAccess(handle.Descriptor, destinationHandle.Descriptor, metadata, source, context);
					ApplyDirectoryMetadata(destinationHandle, metadata, destination);
				}

				context.ItemDone(source);
				return result.In(destination);
			}
			catch (Exception ex) when (left is not null && ex is not (OperationCanceledException or OutOfMemoryException))
			{
				return Outcome.FromException(ex, ex is FileOperationException ? destination : source).In(left);
			}
			finally
			{
				if (canonical is not null)
					context.ActiveDirectories.Remove(canonical);
			}
		}

		/// <summary>
		/// Gives a moved item the group, access list and user attributes of its source and returns the metadata to apply. When the group
		/// or the list cannot be carried over, the group bits would admit other people than before, so they are cut to what everyone has.
		/// </summary>
		private static PosixStat CopyAccess(int sourceFd, int destinationFd, PosixStat metadata, string source, FileOperationContext context)
		{
			var complete = PosixNative.TryCopyAccess(sourceFd, destinationFd) && context.Hooks?.AccessCopyFails?.Invoke(source) != true;
			if (complete || !OperatingSystem.IsLinux())
				return metadata;

			const uint groupBits = 0x38;
			return metadata with { Mode = metadata.Mode & (~groupBits | (metadata.Mode & 0x7) << 3) };
		}

		private static void ApplyDirectoryMetadata(DirectoryHandle destination, PosixStat metadata, string displayPath)
		{
			try
			{
				PosixNative.SetMetadata(destination.Descriptor, metadata, displayPath);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				// Directory metadata is best effort; the content was copied.
			}
		}

		/// <summary>Opens a source folder; unless links are followed, a link swapped in after the kind check is refused.</summary>
		private static DirectoryHandle OpenSourceDirectory(string source, DirectoryHandle? parent, FileOperationContext context)
		{
			context.Hooks?.BeforeOpenSource?.Invoke(source);
			var handle = DirectoryHandle.TryOpen(
				parent?.Descriptor ?? PosixNative.AtFdCwd,
				parent is null ? source : Path.GetFileName(source),
				source,
				!context.FollowSymlinks,
				out var errno);

			if (handle is not null)
				return handle;

			if (!context.FollowSymlinks && PosixNative.IsNotFollowedError(errno))
				throw new FileOperationException(FileOperationErrorKind.VerificationFailed, "The source folder was replaced while it was being copied.", source);

			throw PosixNative.CreateException(errno, source);
		}

		/// <summary>Opens a source file without blocking and verifies on the descriptor that it is a regular file.</summary>
		private static FileStream OpenSourceFile(string source, DirectoryHandle? parent, FileOperationContext context, out PosixStat stat)
		{
			context.Hooks?.BeforeOpenSource?.Invoke(source);
			var flags = PosixNative.NonBlockingFlags | (context.FollowSymlinks ? 0 : PosixNative.ONofollow);
			var descriptor = PosixNative.OpenAt(
				parent?.Descriptor ?? PosixNative.AtFdCwd,
				parent is null ? source : Path.GetFileName(source),
				flags,
				out var errno);

			if (descriptor < 0)
			{
				if (!context.FollowSymlinks && PosixNative.IsNotFollowedError(errno))
					throw new FileOperationException(FileOperationErrorKind.VerificationFailed, "The source was replaced by a link while it was being copied.", source);

				throw PosixNative.CreateException(errno, source);
			}

			if (!PosixNative.TryStat(descriptor, out stat) || !stat.IsRegularFile)
			{
				PosixNative.Close(descriptor);
				throw new FileOperationException(FileOperationErrorKind.UnsupportedFileType, "Only regular files can be copied.", source);
			}

			return new FileStream(new SafeFileHandle(descriptor, true), FileAccess.Read, 1, false);
		}

		private static Outcome CopyLink(string source, string destination, bool replace, FileOperationContext context, DirectoryHandle? parent, DirectoryHandle destinationParent)
		{
			// Copied byte for byte: a target that is not valid UTF-8 would not survive a string
			var target = PosixNative.ReadLinkBytesAt(parent?.Descriptor ?? PosixNative.AtFdCwd, parent is null ? source : Path.GetFileName(source), source);
			var name = replace ? Path.GetFileName(TemporaryPathNextTo(destination)) : Path.GetFileName(destination);
			PosixNative.SymlinkAt(target, destinationParent.Descriptor, name, destination, context.Hooks?.SymlinkError?.Invoke(destination));
			var published = !replace;
			if (replace)
			{
				try
				{
					context.CancellationToken.ThrowIfCancellationRequested();
					PosixNative.RenameAt(destinationParent.Descriptor, name, destinationParent.Descriptor, Path.GetFileName(destination), true, destination, context.Hooks);
					context.ReplacedFiles = published = true;
				}
				finally
				{
					if (!published)
						RemoveTemporary(destinationParent, Path.Combine(Path.GetDirectoryName(destination)!, name), context);
				}
			}

			context.ItemDone(source);
			return Outcome.Success(destination);
		}

		private static async Task<Outcome> CopyFileAsync(string source, string destination, bool replace, FileOperationContext context, bool verifySource, DirectoryHandle? parent, DirectoryHandle destinationParent, Action<FileStream, PosixStat>? afterPublish = null, PosixStat? expectedSource = null)
		{
			var temporary = TemporaryPathNextTo(destination);
			long length = 0;
			long copied = 0;
			var completed = false;
			var temporaryCreated = false;
			// Written down before the upload, as the app may end while a server does not answer
			using var note = context.ToServer ? context.NoteTemporary(temporary, TemporaryNames(temporary)) : null;

			try
			{
				await using var input = OpenSourceFile(source, parent, context, out var sourceStat);
				if (expectedSource is { } expected && !PosixNative.SameFileVersion(expected, sourceStat))
					throw new FileOperationException(FileOperationErrorKind.VerificationFailed, "The source changed while it was being copied.", source);
				length = (long)sourceStat.Size;

				var output = PosixNative.OpenFileAt(destinationParent.Descriptor, Path.GetFileName(temporary), temporary, true);
				temporaryCreated = true;
				await using (output.ConfigureAwait(false))
				{
					context.Hooks?.TemporaryFileCreated?.Invoke(temporary);
					if (afterPublish is not null && replace && parent!.EntryExists(Path.GetFileName(temporary)))
						return AlreadyInPlace(source, destination);
					if (!TryKernelCopy(input, output, sourceStat, source, context, out copied))
					{
						var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
						try
						{
							int read;
							var sparse = IsSparse(sourceStat);
							while ((read = await input.ReadAsync(buffer.AsMemory(0, CopyBufferSize), context.CancellationToken).ConfigureAwait(false)) > 0)
							{
								if (sparse)
									await WriteSparseAsync(output, buffer.AsMemory(0, read), context.CancellationToken).ConfigureAwait(false);
								else
									await output.WriteAsync(buffer.AsMemory(0, read), context.CancellationToken).ConfigureAwait(false);
								copied += read;
								context.AddBytes(read, source);
							}

							// A hole at the end was only skipped
							if (sparse)
								output.SetLength(copied);
						}
						finally
						{
							ArrayPool<byte>.Shared.Return(buffer);
						}
					}

					await output.FlushAsync(context.CancellationToken).ConfigureAwait(false);
					// Like cp or gio, a plain copy leaves content to kernel writeback: a per-file fsync costs a full
					// journal commit per copied file and dominated small-file copies. The rename below still publishes
					// atomically, so no partial destination is ever visible. A cross-device move (afterPublish deletes
					// the source) syncs the content here and the new name below, so that neither a crash nor an
					// unplugged drive right after the move can lose the only copy.
					if (afterPublish is not null)
						output.Flush(true);
					if (output.Length != copied)
						throw new FileOperationException(FileOperationErrorKind.VerificationFailed, "The copied file does not have the expected size.", destination);
					if (verifySource && (!PosixNative.TryStat((int)input.SafeFileHandle.DangerousGetHandle(), out var after) || !PosixNative.SameFileVersion(sourceStat, after) || (long)after.Size != copied))
						throw new FileOperationException(FileOperationErrorKind.VerificationFailed, "The source changed while it was being copied.", source);
					// A move removes the original, so the group, access list and user attributes (comments, tags) go along
					var metadata = verifySource
						? CopyAccess((int)input.SafeFileHandle.DangerousGetHandle(), (int)output.SafeFileHandle.DangerousGetHandle(), sourceStat, source, context)
						: sourceStat;
					PosixNative.SetMetadataOfNewFile((int)output.SafeFileHandle.DangerousGetHandle(), metadata, temporary);
					PosixNative.CloseWritten(output, context.Hooks?.CloseError?.Invoke(source), destination);
				}

				context.CancellationToken.ThrowIfCancellationRequested();
				if (replace)
				{
					FileReplacement.Replace(destinationParent, Path.GetFileName(temporary), Path.GetFileName(destination), copied, context.ToServer, destination, context.Hooks);
					completed = true;
					context.ReplacedFiles = true;
				}
				else
				{
					PosixNative.RenameAt(destinationParent.Descriptor, Path.GetFileName(temporary), destinationParent.Descriptor, Path.GetFileName(destination), false, destination, context.Hooks);
					completed = true;
					VerifyNewFile(destinationParent, Path.GetFileName(destination), destination, copied);
				}
				if (afterPublish is not null)
				{
					SyncPublished(destinationParent, destination, context);
					afterPublish(input, sourceStat);
				}
				return Outcome.Success(destination);
			}
			finally
			{
				if (completed || !temporaryCreated || RemoveTemporary(destinationParent, temporary, context, note is not null))
					note?.Forget();

				context.AddBytes(Math.Max(0, length - copied), source);
				context.ItemDone(source);
			}
		}

		/// <summary>
		/// Copies the content with kernel-assisted primitives when available: a whole-file reflink clone (FICLONE,
		/// instant on btrfs/XFS), then a copy_file_range loop (in-kernel copy within and across filesystems on modern
		/// kernels). Returns false — with the destination truncated back to empty and <paramref name="copied"/> reset
		/// to zero — when neither is supported, and the caller falls back to the managed loop. Progress reported for
		/// kernel-copied bytes is rolled back on that fallback, so the managed loop can report the full size again
		/// without inflating the totals. Cancellation is honored between chunks, real I/O errors still throw, and
		/// unsupported errnos only pick the next stage of the chain.
		/// </summary>
		private static bool TryKernelCopy(FileStream input, FileStream output, PosixStat sourceStat, string source, FileOperationContext context, out long copied)
		{
			var inputFd = (int)input.SafeFileHandle.DangerousGetHandle();
			var outputFd = (int)output.SafeFileHandle.DangerousGetHandle();
			var hooks = context.Hooks;
			var length = (long)sourceStat.Size;
			copied = 0;

			// 1) Reflink: one atomic whole-file clone; failures leave the empty destination unchanged.
			if (PosixNative.TryCloneFile(inputFd, outputFd, hooks?.CloneError?.Invoke(source), out _))
			{
				copied = output.Length;
				context.AddBytes(copied, source);
				return true;
			}

			// statx reports Size 0 for /proc and /sys files and for files that grew after the stat, yet they are
			// readable: the loop below would run zero iterations and publish an empty output that passes the size
			// check. Let the managed loop read to EOF instead.
			if (length == 0)
				return false;

			// copy_file_range may write out holes; the managed loop keeps them
			if (IsSparse(sourceStat))
				return false;

			// 2) copy_file_range: per-chunk in-kernel copy, cancellable like the managed loop below.
			var reported = 0L;
			var interrupted = 0;
			long sourceOffset = 0;
			long destinationOffset = 0;
			while (copied < length)
			{
				context.CancellationToken.ThrowIfCancellationRequested();
				var copiedNow = PosixNative.TryCopyFileRange(inputFd, ref sourceOffset, outputFd, ref destinationOffset, Math.Min(KernelCopyChunkSize, length - copied), hooks?.CopyFileRangeError?.Invoke(source), out var errno);
				if (copiedNow < 0)
				{
					if (errno == Eintr)
					{
						// Nothing was transferred; retry the same chunk. A persistent interruption storm must not spin
						// forever, so give up on the kernel path after a bounded number of interrupted retries.
						if (++interrupted <= MaxKernelCopyEintrRetries)
							continue;
						break;
					}
					if (!IsKernelCopyUnsupported(errno))
						throw PosixNative.CreateException(errno, source);
					break;
				}
				if (copiedNow == 0)
					break; // The source ended early; the managed fallback re-reads whatever is left at the source.

				copied += copiedNow;
				reported += copiedNow;
				context.AddBytes(copiedNow, source);
			}

			if (copied >= length)
				return true;

			// Unsupported or short: reset the destination so the managed loop writes from the start, and take the
			// kernel-copied bytes back out of the progress, so re-copying from zero cannot double-count them.
			if (reported > 0)
				context.AddBytes(-reported, source);
			// Mostly nothing was written yet, and files on FTP servers (through GVfs) can neither be resized nor rewound.
			if (output.Length != 0)
			{
				output.SetLength(0);
				input.Position = 0;
				output.Position = 0;
			}
			copied = 0;
			return false;
		}

		/// <summary>Whether the file occupies clearly less space than its size (disk images, preallocated downloads).</summary>
		private static bool IsSparse(PosixStat stat)
			=> stat.Size >= SparseBlockSize && stat.AllocatedBytes is { } allocated && allocated < stat.Size;

		/// <summary>
		/// Writes a buffer but skips blocks of zeros, which read back the same. The content decides, not what the file system reports
		/// as holes, so a wrong report cannot damage the copy.
		/// </summary>
		private static async ValueTask WriteSparseAsync(FileStream output, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
		{
			while (!data.IsEmpty)
			{
				var block = data[..Math.Min(SparseBlockSize, data.Length)];
				if (block.Span.ContainsAnyExcept((byte)0))
					await output.WriteAsync(block, cancellationToken).ConfigureAwait(false);
				else
					output.Seek(block.Length, SeekOrigin.Current);
				data = data[block.Length..];
			}
		}

		private static bool IsKernelCopyUnsupported(int errno)
			=> errno is Eperm or Ebadf or Eacces or Exdev or Einval or Enotty or Enosys or Eopnotsupp;

		/// <summary>A new file that was cut off must not look like a copy.</summary>
		private static void VerifyNewFile(DirectoryHandle parent, string name, string destination, long expected)
		{
			try
			{
				FileReplacement.VerifyStoredSize(parent, name, destination, expected);
			}
			catch (FileOperationException)
			{
				TryUnlink(parent, name, destination);
				throw;
			}
		}

		/// <summary>Must succeed before the original of a moved item is deleted.</summary>
		private static void SyncPublished(DirectoryHandle parent, string destination, FileOperationContext context)
			=> PosixNative.SyncEntryAt(parent.Descriptor, Path.GetFileName(destination), destination, context.Hooks?.SyncError?.Invoke(destination));

		/// <summary>
		/// The outcome for a move whose source and destination folder are one, although they belong to different drives as far as the
		/// system knows: a share and the shared folder itself, or two mounts of one share. Replacing the item with itself and then
		/// deleting the original would delete the only copy.
		/// </summary>
		private static Outcome AlreadyInPlace(string source, string destination)
			=> Path.GetFileName(source) == Path.GetFileName(destination)
				? Outcome.Success(destination)
				: Outcome.Fail(FileOperationErrorKind.InvalidDestination, "The source and the destination are in the same folder.", source);

		/// <summary>Whether both are one folder: a new entry in the second shows up in the first. False when the second cannot be written to.</summary>
		private static bool IsSameFolder(DirectoryHandle first, DirectoryHandle second, string secondPath)
		{
			if (PosixNative.TryStat(first.Descriptor, out var firstStat) && PosixNative.TryStat(second.Descriptor, out var secondStat)
				&& firstStat.DevMajor == secondStat.DevMajor && firstStat.DevMinor == secondStat.DevMinor)
				return firstStat.Inode == secondStat.Inode;

			var probe = Path.GetFileName(TemporaryPathNextTo(Path.Combine(secondPath, "x")));
			try
			{
				PosixNative.OpenFileAt(second.Descriptor, probe, secondPath, true).Dispose();
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				return false;
			}

			try
			{
				return first.EntryExists(probe);
			}
			finally
			{
				TryUnlink(second, probe, secondPath);
			}
		}

		private static string[] TemporaryNames(string temporary)
			=> [Path.GetFileName(temporary), FileReplacement.GetStoredName(Path.GetFileName(temporary))];

		/// <summary>Removes a temporary file. When that fails, it is noted, so that the next transfer to this drive or server removes it.</summary>
		private static bool RemoveTemporary(DirectoryHandle parent, string temporary, FileOperationContext context, bool noted = false)
		{
			var names = TemporaryNames(temporary);
			var removed = context.Hooks?.TemporaryStays?.Invoke(temporary) != true;
			foreach (var name in names)
				removed = removed && TryUnlink(parent, name, temporary);
			if (!removed && !noted)
				context.NoteTemporary(temporary, names)?.Dispose();
			return removed;
		}

		/// <summary>Returns false when the entry may still be there.</summary>
		private static bool TryUnlink(DirectoryHandle parent, string name, string displayPath)
		{
			try
			{
				PosixNative.UnlinkAt(parent.Descriptor, name, 0, displayPath);
				return true;
			}
			catch (FileNotFoundException)
			{
				// Everything on a drive or server that is gone is not found either
				return PosixNative.TryStat(parent.Descriptor, ".", 0, out _);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				return false;
			}
		}
	}
}
