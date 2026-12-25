// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Files.Platform.Posix.Native;

namespace Files.Platform.Posix.FileOperations
{
	/// <summary>
	/// Maps paths to mounts using /proc/self/mountinfo, to predict whether rename(2) can work between two paths
	/// and whether they are on the same drive.
	/// </summary>
	internal sealed class MountTable
	{
		private const string GvfsFileSystem = "fuse.gvfsd-fuse";

		private readonly Dictionary<string, Mount> _mounts;

		private MountTable(Dictionary<string, Mount> mounts)
		{
			_mounts = mounts;
		}

		public static MountTable Load(string mountInfoPath = "/proc/self/mountinfo")
		{
			var mounts = new Dictionary<string, Mount>(StringComparer.Ordinal);
			try
			{
				foreach (var line in File.ReadLines(mountInfoPath))
				{
					var fields = line.Split(' ');
					if (fields.Length <= 4)
						continue;

					// id parent major:minor root mountpoint opts [optional...] - fstype source superopts
					var separator = Array.IndexOf(fields, "-", 5);
					var hasType = separator >= 0 && fields.Length > separator + 2;
					var mountPoint = Unescape(fields[4]);
					mounts[mountPoint] = new Mount(
						fields[0],
						mountPoint,
						hasType ? fields[separator + 1] : string.Empty,
						hasType ? Unescape(fields[separator + 2]) : string.Empty,
						fields[2]); // later entries are stacked on top
				}
			}
			catch (IOException)
			{
			}
			catch (UnauthorizedAccessException)
			{
			}

			return new MountTable(mounts);
		}

		/// <summary>Returns <see langword="true"/> unless both canonical paths are known to be on different mounts.</summary>
		public bool IsSameMount(string canonicalPathA, string canonicalPathB)
		{
			var a = FindMount(canonicalPathA)?.Id;
			var b = FindMount(canonicalPathB)?.Id;
			if (a is not null && b is not null)
				return a == b;

			// macOS has no /proc/self/mountinfo; compare the device instead.
			if (TryGetDevice(canonicalPathA, out var deviceA) && TryGetDevice(canonicalPathB, out var deviceB))
				return deviceA == deviceB;

			return true;
		}

		/// <summary>Returns a mount point that is the canonical path or lies inside it, or null.</summary>
		public string? FindInside(string canonicalPath)
			=> (OperatingSystem.IsMacOS() ? DriveInfo.GetDrives().Select(drive => drive.Name) : _mounts.Keys) // macOS has no mount table to read
				.FirstOrDefault(mountPoint => FileSystemEntry.IsSameOrInside(mountPoint, canonicalPath));

		/// <summary>
		/// Returns a text that is the same for all paths on one drive. Never touches the drive itself.
		/// </summary>
		public string GetDriveKey(string path)
		{
			// Addresses such as ftp://host/folder: the server is the drive
			if (!path.StartsWith('/'))
			{
				var authority = path.IndexOf("://", StringComparison.Ordinal);
				var end = authority < 0 ? -1 : path.IndexOf('/', authority + 3);
				return authority < 0 ? string.Empty : end < 0 ? path : path[..end];
			}

			if (FindMount(path) is not { } mount)
			{
				// macOS has no mount table to read, but mounts the other drives here
				const string Volumes = "/Volumes/";
				return path.StartsWith(Volumes, StringComparison.Ordinal) ? Volumes + FirstName(path[Volumes.Length..]) : "/";
			}

			// One mount holds all network shares and phones of the desktop, each in a folder of its own
			if (mount.FileSystem == GvfsFileSystem)
				return $"{mount.Device}/{FirstName(path[mount.MountPoint.Length..].TrimStart('/'))}";

			// Btrfs subvolumes have their own device numbers, so compare the partition where there is one
			return mount.Source.StartsWith("/dev/", StringComparison.Ordinal) && mount.Source != "/dev/fuse"
				? mount.Source
				: mount.Device;
		}

		/// <summary>
		/// Returns the folder in which the drive or server of a canonical path appears. A drive that is connected again usually appears
		/// in the same folder. Never touches the drive itself.
		/// </summary>
		public string GetRoot(string canonicalPath)
		{
			if (FindMount(canonicalPath) is { } mount)
				return mount.FileSystem == GvfsFileSystem ? Path.Combine(mount.MountPoint, FirstName(canonicalPath[mount.MountPoint.Length..].TrimStart('/'))) : mount.MountPoint;

			var key = GetDriveKey(canonicalPath); // macOS
			return key.Length > 0 ? key : "/";
		}

		/// <summary>
		/// Whether a canonical path is on a server, as far as the mounts tell. Programs that mount a server through FUSE cannot be told
		/// from other FUSE programs, so all of them count, except for real drives (fuseblk).
		/// </summary>
		public bool IsServer(string canonicalPath)
			=> FindMount(canonicalPath)?.FileSystem is { } type
				&& (type == "fuse" || type.StartsWith("fuse.", StringComparison.Ordinal) || type is "nfs" or "nfs4" or "cifs" or "smb3" or "9p" or "afs" or "ceph");

		private static string FirstName(string relativePath)
		{
			var end = relativePath.IndexOf('/');
			return end < 0 ? relativePath : relativePath[..end];
		}

		private static bool TryGetDevice(string path, out uint device)
		{
			device = 0;
			if (!PosixNative.TryStat(PosixNative.AtFdCwd, path, PosixNative.AtSymlinkNofollow, out var stat))
				return false;

			device = stat.DevMajor;
			return true;
		}

		private Mount? FindMount(string canonicalPath)
		{
			var current = canonicalPath;
			while (true)
			{
				if (_mounts.TryGetValue(current, out var mount))
					return mount;

				var parent = Path.GetDirectoryName(current);
				if (parent is null)
					return null;

				current = parent;
			}
		}

		private sealed record Mount(string Id, string MountPoint, string FileSystem, string Source, string Device);

		/// <summary>Whether the path is on a USB drive, a memory card or another drive that people unplug.</summary>
		public bool IsOnRemovableDrive(string canonicalPath)
			=> FindMount(canonicalPath) is { } mount && RemovableDrives.Contains(mount.Source);

		private static string Unescape(string value)
		{
			if (!value.Contains('\\'))
				return value;

			var builder = new StringBuilder(value.Length);
			for (var i = 0; i < value.Length; i++)
			{
				if (value[i] == '\\' && IsOctal(value, i + 1))
				{
					builder.Append((char)Convert.ToInt32(value.Substring(i + 1, 3), 8));
					i += 3;
				}
				else
				{
					builder.Append(value[i]);
				}
			}

			return builder.ToString();
		}

		private static bool IsOctal(string value, int start)
			=> start + 3 <= value.Length && value.AsSpan(start, 3).IndexOfAnyExceptInRange('0', '7') < 0;
	}
}
