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
		private const string DefaultAclName = "system.posix_acl_default";
		private const string NfsAclName = "system.nfs4_acl";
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

		[LibraryImport("libc", EntryPoint = "fremovexattr", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
		private static partial int fremovexattr(int fd, string name);

		/// <summary>Gives a new file the owner of the one it replaces, which only root can do for someone else.</summary>
		public static bool TryKeepOwner(int fd, uint owner)
			=> TryStat(fd, out var created) && (created.OwnerUserId == owner || fchown(fd, owner, uint.MaxValue) == 0);

		/// <summary>
		/// Gives the destination the group, access list and user attributes (tags) of the source. Returns <see langword="false"/> when the
		/// group or an access list could not be made equal, so that the caller must not grant the group anything.
		/// </summary>
		public static bool TryCopyAccess(int sourceFd, int destinationFd)
		{
			// Extended attributes are only handled on Linux; macOS has other calls
			if (!OperatingSystem.IsLinux())
				return false;

			var complete = TryGetGroup(sourceFd, out var group) && TryGetGroup(destinationFd, out var current) &&
				(group == current || fchown(destinationFd, uint.MaxValue, group) == 0);

			// An access list would open the destination at once, and to the wrong group when the group could not be kept
			var copyLists = complete;

			// Asked for by name, not found in the list, so that a failed listing cannot hide one
			complete &= TryMatchAccessList(sourceFd, destinationFd, AccessAclName, copyLists);
			if (TryStat(sourceFd, out var source) && source.IsDirectory)
				complete &= TryMatchAccessList(sourceFd, destinationFd, DefaultAclName, copyLists);

			if (ListAttributes(sourceFd) is not { } names)
				return false;

			foreach (var name in names)
			{
				if (name.StartsWith(UserAttributePrefix, StringComparison.Ordinal))
					_ = TryCopyAttribute(sourceFd, destinationFd, name);
				else if (name == NfsAclName)
					complete = false;
			}

			return complete;
		}

		/// <summary>Copies the list, or removes the one the destination inherited from its folder when the source has none or it must not be copied.</summary>
		private static bool TryMatchAccessList(int sourceFd, int destinationFd, string name, bool copy)
		{
			if (copy && fgetxattr(sourceFd, name, null, 0) >= 0)
				return TryCopyAttribute(sourceFd, destinationFd, name);

			return (!copy || IsAbsent(Marshal.GetLastPInvokeError())) && (fremovexattr(destinationFd, name) == 0 || IsAbsent(Marshal.GetLastPInvokeError()));
		}

		private static bool IsAbsent(int errno)
		{
			const int noData = 61;
			const int notSupported = 95;
			return errno is noData or notSupported;
		}

		private static bool TryGetGroup(int fd, out uint group)
		{
			const uint statxGroup = 0x10;
			group = 0;
			Span<byte> buffer = stackalloc byte[StatxBufferSize];
			if (!TryStatx(fd, string.Empty, AtEmptyPath, statxGroup, buffer, out _) || (BitConverter.ToUInt32(buffer) & statxGroup) == 0)
				return false;

			group = BitConverter.ToUInt32(buffer[24..]);
			return true;
		}

		/// <summary>The attribute names, or nothing when they cannot be read.</summary>
		private static string[]? ListAttributes(int fd)
		{
			var buffer = new byte[MaxAttributeBytes];
			fixed (byte* pointer = buffer)
			{
				var length = (int)flistxattr(fd, pointer, buffer.Length);
				if (length < 0)
					return IsAbsent(Marshal.GetLastPInvokeError()) ? [] : null;

				return Encoding.UTF8.GetString(buffer, 0, length).Split('\0', StringSplitOptions.RemoveEmptyEntries);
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
