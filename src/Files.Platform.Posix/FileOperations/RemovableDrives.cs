// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;
using System.Linq;

namespace Files.Platform.Posix.FileOperations
{
	/// <summary>
	/// Tells from sysfs whether a drive is one that people unplug: a USB drive, a memory card or anything else with removable media.
	/// </summary>
	internal static class RemovableDrives
	{
		private const int MaxLayers = 4;

		/// <param name="device">The device a file system is mounted from, such as /dev/sdb1 or /dev/mapper/luks-1234.</param>
		public static bool Contains(string device)
		{
			if (!device.StartsWith("/dev/", StringComparison.Ordinal))
				return false;

			try
			{
				return IsRemovable(Path.GetFileName(File.ResolveLinkTarget(device, true)?.FullName ?? device), "/sys/class/block");
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				return false;
			}
		}

		/// <param name="name">The kernel name, such as sdb1 or dm-0.</param>
		/// <param name="devices">The folder with a link for each block device.</param>
		internal static bool IsRemovable(string name, string devices, int layer = 0)
		{
			try
			{
				if (Directory.ResolveLinkTarget(Path.Combine(devices, name), true)?.FullName is not { } folder)
					return false;

				var disk = File.Exists(Path.Combine(folder, "partition")) ? Path.GetDirectoryName(folder)! : folder;
				if (disk.Split('/').Any(part => part.StartsWith("usb", StringComparison.Ordinal) && part.Length > 3 && char.IsAsciiDigit(part[3]))
					|| Read(disk, "removable") == "1"
					|| Read(disk, "device/type") == "SD") // Storage that is soldered in is also behind a card reader, but is called MMC
					return true;

				// An encrypted drive is a device of its own on top of the real one
				var below = Path.Combine(folder, "slaves");
				return layer < MaxLayers && Directory.Exists(below)
					&& Directory.EnumerateFileSystemEntries(below).Any(entry => IsRemovable(Path.GetFileName(entry), devices, layer + 1));
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				return false;
			}
		}

		private static string? Read(string disk, string attribute)
		{
			var path = Path.Combine(disk, attribute);
			return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
		}
	}
}
