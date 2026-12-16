// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Files.Platform.Posix.Native
{
	/// <summary>What decides who may reach a file beyond its permission bits: group, POSIX ACL and the user's own attributes.</summary>
	internal static unsafe partial class PosixNative
	{
		private const string AccessAclName = "system.posix_acl_access";
		private const string UserAttributePrefix = "user.";
		private const int MaxAttributeBytes = 64 * 1024;

		[LibraryImport("libc", EntryPoint = "fchown", SetLastError = true)]
		private static partial int fchown(int fd, uint owner, uint group);

		[LibraryImport("libc", EntryPoint = "flistxattr", SetLastError = true)]
		private static partial nint flistxattr(int fd, byte* list, nint size);

		[LibraryImport("libc", EntryPoint = "fgetxattr", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
		private static partial nint fgetxattr(int fd, string name, byte* value, nint size);

		[LibraryImport("libc", EntryPoint = "fsetxattr", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
		private static partial int fsetxattr(int fd, string name, byte* value, nint size, int flags);

		/// <summary>
		/// Gives the destination file the group, access list and user attributes (tags) of the source file. Returns <see langword="false"/> when
		/// the group or the access list could not be reproduced, so that the caller must not grant the group anything.
		/// </summary>
		public static bool TryCopyAccess(int sourceFd, int destinationFd)
		{
			// Extended attributes are only handled on Linux; macOS has other calls
			if (!OperatingSystem.IsLinux())
				return false;

			var complete = TryGetGroup(sourceFd, out var group) && TryGetGroup(destinationFd, out var current) &&
				(group == current || fchown(destinationFd, uint.MaxValue, group) == 0);

			foreach (var name in ListAttributes(sourceFd))
			{
				var isAccessList = name == AccessAclName;
				if (!isAccessList && !name.StartsWith(UserAttributePrefix, StringComparison.Ordinal))
					continue;

				var copied = TryCopyAttribute(sourceFd, destinationFd, name);
				if (isAccessList && !copied)
					complete = false;
			}

			return complete;
		}

		private static bool TryGetGroup(int fd, out uint group)
		{
			const uint statxGroup = 0x10;
			group = 0;
			if (!TryStatx(fd, string.Empty, AtEmptyPath, statxGroup, out var buffer, out _) || (BitConverter.ToUInt32(buffer, 0) & statxGroup) == 0)
				return false;

			group = BitConverter.ToUInt32(buffer, 24);
			return true;
		}

		private static string[] ListAttributes(int fd)
		{
			var buffer = new byte[MaxAttributeBytes];
			fixed (byte* pointer = buffer)
			{
				var length = (int)flistxattr(fd, pointer, buffer.Length);
				return length <= 0 ? [] : Encoding.UTF8.GetString(buffer, 0, length).Split('\0', StringSplitOptions.RemoveEmptyEntries);
			}
		}

		private static bool TryCopyAttribute(int sourceFd, int destinationFd, string name)
		{
			var buffer = new byte[MaxAttributeBytes];
			fixed (byte* pointer = buffer)
			{
				var length = fgetxattr(sourceFd, name, pointer, buffer.Length);
				return length >= 0 && fsetxattr(destinationFd, name, pointer, length, 0) == 0;
			}
		}
	}
}
