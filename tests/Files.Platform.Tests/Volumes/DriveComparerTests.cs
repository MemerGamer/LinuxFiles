// Copyright (c) Files Community
// Licensed under the MIT License.

using System.IO;
using Files.Platform.Posix.FileOperations;
using Files.Platform.Posix.Volumes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.Volumes
{
	[TestClass]
	public sealed class DriveComparerTests
	{
		private const string MountInfo = """
			28 1 0:25 /@ / rw,noatime shared:1 - btrfs /dev/nvme0n1p2 rw,subvol=/@
			40 28 0:25 /@home /home rw,noatime shared:20 - btrfs /dev/nvme0n1p2 rw,subvol=/@home
			41 28 0:26 /@data /data rw,noatime shared:21 - btrfs /dev/nvme0n1p2 rw,subvol=/@data
			42 28 0:40 / /tmp rw,nosuid shared:22 - tmpfs tmpfs rw
			43 28 0:41 / /dev/shm rw,nosuid shared:23 - tmpfs tmpfs rw
			44 28 8:17 / /run/media/me/My\040Stick rw,nosuid shared:24 - vfat /dev/sdb1 rw
			45 28 8:33 / /run/media/me/Backup rw,nosuid - ext4 /dev/sdc1 rw
			46 28 0:50 / /mnt/nas rw shared:25 - nfs4 nas:/export rw
			47 28 0:51 / /mnt/nas2 rw shared:26 - nfs4 nas:/export2 rw
			48 28 0:60 / /run/user/1000/gvfs rw,nosuid shared:27 - fuse.gvfsd-fuse gvfsd-fuse rw
			49 28 0:61 / /mnt/fuse-a rw shared:28 - fuse /dev/fuse rw
			50 28 0:62 / /mnt/fuse-b rw shared:29 - fuse /dev/fuse rw
			""";

		[TestMethod]
		[DataRow("/home/me/a.txt", "/home/me/Documents", true, DisplayName = "same folder tree")]
		[DataRow("/home/me/a.txt", "/data/photos", true, DisplayName = "subvolumes of one partition")]
		[DataRow("/home/me/a.txt", "/run/media/me/My Stick", false, DisplayName = "to a USB stick")]
		[DataRow("/run/media/me/My Stick/a.txt", "/home/me", false, DisplayName = "from a USB stick")]
		[DataRow("/run/media/me/My Stick/a.txt", "/run/media/me/My Stick/b", true, DisplayName = "within a USB stick")]
		[DataRow("/run/media/me/My Stick/a.txt", "/run/media/me/Backup", false, DisplayName = "between two USB drives")]
		[DataRow("/tmp/a.txt", "/home/me", false, DisplayName = "from a memory file system")]
		[DataRow("/tmp/a.txt", "/dev/shm", false, DisplayName = "two memory file systems")]
		[DataRow("/mnt/nas/a.txt", "/mnt/nas2", false, DisplayName = "two network mounts")]
		[DataRow("/mnt/fuse-a/a.txt", "/mnt/fuse-b", false, DisplayName = "two unnamed FUSE mounts")]
		[DataRow("/run/user/1000/gvfs/smb-share:server=a,share=x/1", "/run/user/1000/gvfs/smb-share:server=b,share=y", false, DisplayName = "two desktop shares")]
		[DataRow("/run/user/1000/gvfs/smb-share:server=a,share=x/1", "/run/user/1000/gvfs/smb-share:server=a,share=x/sub", true, DisplayName = "within a desktop share")]
		[DataRow("ftp://one.example/a.txt", "ftp://one.example/sub", true, DisplayName = "within an FTP server")]
		[DataRow("ftp://one.example/a.txt", "ftp://two.example/sub", false, DisplayName = "two FTP servers")]
		[DataRow("ftp://one.example/a.txt", "/home/me", false, DisplayName = "from an FTP server")]
		public void ComparesDrives(string item, string destination, bool expected)
			=> Assert.AreEqual(expected, DriveComparer.AnyOnSameDrive([item], destination, Load(MountInfo)));

		[TestMethod]
		[DataRow("/Users/me/a.txt", "/Users/me/Documents", true)]
		[DataRow("/Users/me/a.txt", "/Volumes/Stick", false)]
		[DataRow("/Volumes/Stick/a.txt", "/Volumes/Stick/b", true)]
		[DataRow("/Volumes/Stick/a.txt", "/Volumes/Backup", false)]
		public void WithoutAMountTableUsesTheVolumesFolder(string item, string destination, bool expected)
			=> Assert.AreEqual(expected, DriveComparer.AnyOnSameDrive([item], destination, MountTable.Load("/nonexistent/mountinfo")));

		[TestMethod]
		public void NoItemsOrNoDestinationIsNotTheSameDrive()
		{
			Assert.IsFalse(DriveComparer.AnyOnSameDrive([], "/home/me"));
			Assert.IsFalse(DriveComparer.AnyOnSameDrive(["/home/me/a.txt"], null));
			Assert.IsFalse(DriveComparer.AnyOnSameDrive([string.Empty], "/home/me"));
		}

		[TestMethod]
		public void IncompleteLinesAreSkippedOrUseTheDeviceNumber()
		{
			var mounts = Load("broken\n28 1 8:1 / / rw\n29 28 8:2 / /mnt rw");
			Assert.IsTrue(DriveComparer.AnyOnSameDrive(["/a"], "/b", mounts));
			Assert.IsFalse(DriveComparer.AnyOnSameDrive(["/a"], "/mnt/b", mounts));
		}

		private static MountTable Load(string text)
		{
			var path = Path.GetTempFileName();
			try
			{
				File.WriteAllText(path, text);
				return MountTable.Load(path);
			}
			finally
			{
				File.Delete(path);
			}
		}
	}
}
