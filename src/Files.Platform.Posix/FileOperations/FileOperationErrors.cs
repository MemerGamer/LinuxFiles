// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;
using Files.Platform.Abstractions.FileOperations;
using Files.Platform.Posix.Native;

namespace Files.Platform.Posix.FileOperations
{
	/// <summary>
	/// A failure detected by the service itself (as opposed to one raised by the file system).
	/// </summary>
	internal sealed class FileOperationException : Exception
	{
		public FileOperationErrorKind Kind { get; }

		public string? Path { get; }

		public FileOperationException(FileOperationErrorKind kind, string message, string? path = null)
			: base(message)
		{
			Kind = kind;
			Path = path;
		}
	}

	/// <summary>
	/// An operation on another item that this one needed has failed; carries its reason to the outer result.
	/// </summary>
	internal sealed class FailedOperationException(FileOperationErrorKind? kind, string message) : IOException(message)
	{
		public FileOperationErrorKind Kind { get; } = kind ?? FileOperationErrorKind.Unknown;
	}

	/// <summary>
	/// The result of one internal step, merged into a <see cref="FileOperationItemResult"/> by the batch driver.
	/// </summary>
	internal readonly record struct Outcome(
		FileOperationStatus Status,
		string? ResultPath = null,
		FileOperationErrorKind? ErrorKind = null,
		string? ErrorMessage = null,
		string? ErrorPath = null)
	{
		/// <summary>What a failed item left at the destination: its copy or, when not <see cref="IsComplete"/>, a folder with a part of it.</summary>
		public string? LeftAt { get; init; }

		/// <summary>Whether everything of the item is at the destination, also when the original could not be removed.</summary>
		public bool IsComplete { get; init; }

		public static Outcome Success(string? resultPath) => new(FileOperationStatus.Succeeded, resultPath) { IsComplete = true };

		public static Outcome Skipped() => new(FileOperationStatus.Skipped);

		public static Outcome Fail(FileOperationErrorKind kind, string message, string? path)
			=> new(FileOperationStatus.Failed, null, kind, message, path);

		public static Outcome FromException(Exception exception, string? path)
		{
			if (exception is FileOperationException own)
				return Fail(own.Kind, own.Message, own.Path ?? path);

			return Fail(FileOperationErrors.Classify(exception), exception.Message, path);
		}

		/// <summary>Keeps the first failure; otherwise the item is successful.</summary>
		public Outcome Combine(Outcome child, string? resultPath)
		{
			var combined = Status == FileOperationStatus.Failed ? this
				: child.Status == FileOperationStatus.Failed ? child with { ResultPath = null, LeftAt = null }
				: Success(resultPath);
			return combined with { IsComplete = IsComplete && child.IsComplete };
		}

		/// <summary>Notes the folder at the destination, when this is a failure.</summary>
		public Outcome In(string folder) => Status == FileOperationStatus.Failed ? this with { LeftAt = folder } : this;
	}

	internal static class FileOperationErrors
	{
		private const int EPERM = 1;
		private const int ENOENT = 2;
		private const int EACCES = 13;
		private const int EBUSY = 16;
		private const int EEXIST = 17;
		private const int EINVAL = 22;
		private const int ETXTBSY = 26;
		private const int ENOSPC = 28;
		private const int EROFS = 30;
		private const int ENAMETOOLONG = 36;
		private const int EDQUOT = 122;
		private const int EFBIG = 27;

		public static FileOperationErrorKind Classify(Exception exception)
		{
			switch (exception)
			{
				case MountInsideException:
					return FileOperationErrorKind.MountInside;
				case LinksNotSupportedException:
					return FileOperationErrorKind.LinksNotSupported;
				case FailedOperationException failed:
					return failed.Kind;
				case UnauthorizedAccessException { HResult: EROFS }:
					return FileOperationErrorKind.ReadOnlyDrive;
				case UnauthorizedAccessException:
					return FileOperationErrorKind.AccessDenied;
				case FileNotFoundException:
				case DirectoryNotFoundException:
					return FileOperationErrorKind.NotFound;
				case ArgumentOutOfRangeException:
					// What .NET makes of EFBIG when a stream is written or resized
					return FileOperationErrorKind.FileTooLarge;
				case PathTooLongException:
					return FileOperationErrorKind.NameTooLong;
				case IOException io:
					// On Unix .NET stores the raw errno in HResult
					return io.HResult switch
					{
						ENOSPC or EDQUOT => FileOperationErrorKind.NoSpace,
						ENAMETOOLONG => FileOperationErrorKind.NameTooLong,
						// Windows drives and network shares refuse names like "a:b" with this
						EINVAL => FileOperationErrorKind.InvalidName,
						EACCES or EPERM => FileOperationErrorKind.AccessDenied,
						EROFS => FileOperationErrorKind.ReadOnlyDrive,
						EBUSY or ETXTBSY => FileOperationErrorKind.InUse,
						ENOENT => FileOperationErrorKind.NotFound,
						EEXIST => FileOperationErrorKind.AlreadyExists,
						EFBIG => FileOperationErrorKind.FileTooLarge,
						_ => IsDriveUnavailable(io.HResult) ? FileOperationErrorKind.DriveUnavailable : FileOperationErrorKind.Unknown,
					};
				default:
					return FileOperationErrorKind.Unknown;
			}
		}

		// EIO, ENXIO and ENODEV; the network errors have other numbers on macOS
		private static bool IsDriveUnavailable(int errno)
			=> errno is 5 or 6 or 19 || (OperatingSystem.IsMacOS()
				? errno is 53 or 54 or 57 or 60 or 64 or 65 or 70 // ECONNABORTED, ECONNRESET, ENOTCONN, ETIMEDOUT, EHOSTDOWN, EHOSTUNREACH, ESTALE
				: errno is 103 or 104 or 107 or 108 or 110 or 112 or 113 or 116 or 121); // The same, ESHUTDOWN and EREMOTEIO
	}
}
