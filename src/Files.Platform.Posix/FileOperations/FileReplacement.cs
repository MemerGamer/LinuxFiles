// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;
using Files.Platform.Abstractions.FileOperations;
using Files.Platform.Posix.Native;

namespace Files.Platform.Posix.FileOperations
{
	/// <summary>
	/// Puts a complete new file in the place of an existing one. The old file goes only when the new one is known to be stored.
	/// </summary>
	internal static class FileReplacement
	{
		private const string TemporaryExtension = ".part";
		private const string StoredExtension = ".stored.part";

		/// <summary>The second name a temporary file can have, see <see cref="Replace"/>.</summary>
		public static string GetStoredName(string temporaryName)
			=> temporaryName.EndsWith(TemporaryExtension, StringComparison.Ordinal)
				? temporaryName[..^TemporaryExtension.Length] + StoredExtension
				: temporaryName + StoredExtension;

		/// <summary>
		/// Replaces <paramref name="name"/> with the temporary file next to it. When this fails, the old file still has its name, and the
		/// caller removes the temporary file under both of its names.
		/// </summary>
		public static void Replace(DirectoryHandle parent, string temporaryName, string name, long size, bool onServer, string displayPath, PosixFileOperationsHooks? hooks)
		{
			var source = temporaryName;
			if (onServer)
			{
				// A server that is full may say so only when the file is closed. GVfs does that a moment after the app did, at the latest
				// when the file is renamed, and reports the full size until then. So give it another name before asking for the size.
				source = GetStoredName(temporaryName);
				PosixNative.RenameAt(parent.Descriptor, temporaryName, parent.Descriptor, source, true, displayPath, hooks);
			}

			VerifyStoredSize(parent, source, displayPath, size);
			if (PosixNative.TryRenameAt(parent.Descriptor, source, parent.Descriptor, name, true, out var errno, hooks))
				return;
			if (!onServer || PosixNative.IsCrossDevice(errno) || !TryReplaceInSteps(parent, source, name, displayPath, hooks))
				throw PosixNative.CreateException(errno, displayPath);
		}

		/// <summary>
		/// Some servers do not rename over an existing file. The old file then gets another name first, which everyone can see and
		/// understand, because it stays if the connection drops right now. False when nothing has changed.
		/// </summary>
		private static bool TryReplaceInSteps(DirectoryHandle parent, string source, string name, string displayPath, PosixFileOperationsHooks? hooks)
		{
			var oldName = $"{name}.old-{Guid.NewGuid().ToString("N")[..8]}";
			bool Rename(string from, string to) => PosixNative.TryRenameAt(parent.Descriptor, from, parent.Descriptor, to, true, out _, hooks);

			var setAside = Rename(name, oldName);
			if (setAside && Rename(source, name))
			{
				try
				{
					PosixNative.UnlinkAt(parent.Descriptor, oldName, 0, displayPath);
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
					// The new file is in place; the old one is only in the way
				}
				return true;
			}

			// An answer can get lost although the server did what it was asked, so look before believing it
			if (!setAside && !Exists(parent, oldName))
				return false;
			if (Rename(oldName, name) || !Exists(parent, oldName))
				return false;
			throw new FileOperationException(
				FileOperationErrorKind.OldFileRenamed,
				$"The file could not be replaced, and the old one could not get its name back. It is called '{oldName}' now.",
				Path.Combine(Path.GetDirectoryName(displayPath) ?? "/", oldName));
		}

		// Unknown counts as existing: the user should look for it there
		private static bool Exists(DirectoryHandle parent, string name)
			=> PosixNative.TryStat(parent.Descriptor, name, PosixNative.AtSymlinkNofollow, out _, out var errno) || !PosixNative.IsNotFound(errno);

		/// <summary>
		/// Checks that the drive really has the whole file. An FTP server that is full says so only after the last byte, and GVfs keeps
		/// that to itself: every call succeeds, but the file is cut off. It must neither pass as a copy nor cost the original.
		/// </summary>
		public static void VerifyStoredSize(DirectoryHandle parent, string name, string displayPath, long expected)
		{
			const int forceSync = 0x2000; // AT_STATX_FORCE_SYNC: ask the server, not the cache
			if (!PosixNative.TryStat(parent.Descriptor, name, PosixNative.AtSymlinkNofollow | forceSync, out var stat, out var errno))
				throw PosixNative.CreateException(errno, displayPath);
			if ((long)stat.Size < expected)
				throw new FileOperationException(FileOperationErrorKind.NotStored, "The drive did not store the whole file.", displayPath);
		}
	}
}
