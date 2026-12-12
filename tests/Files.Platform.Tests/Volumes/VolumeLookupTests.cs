// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Abstractions.Volumes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.Volumes
{
	[TestClass]
	public sealed class VolumeLookupTests
	{
		private static readonly VolumeInfo Root = Create("root", "/", "/home");
		private static readonly VolumeInfo Stick = Create("stick", "/run/media/user/STICK");
		private static readonly VolumeInfo Unmounted = Create("unmounted");
		private static readonly VolumeInfo[] Volumes = [Root, Stick, Unmounted];

		[TestMethod]
		[DataRow("/", "root")]
		[DataRow("/home", "root")]
		[DataRow("/run/media/user/STICK", "stick")]
		[DataRow("/run/media/user/STICK/", "stick")]
		public void MountPoint_FindsItsVolume(string path, string id)
			=> Assert.AreEqual(id, VolumeLookup.FindByMountPoint(Volumes, path)?.Id);

		[TestMethod]
		[DataRow("/run/user/1000/gvfs/mtp:host=Phone")]
		[DataRow("/mnt/nas")]
		[DataRow("/home/user")]
		[DataRow("/run/media/user/STICK/folder")]
		[DataRow("/run/media/user/STICK2")]
		public void PathOfAnotherDrive_NeverFallsBackToTheMountThatContainsIt(string path)
			=> Assert.IsNull(VolumeLookup.FindByMountPoint(Volumes, path));

		private static VolumeInfo Create(string id, params string[] mountPoints)
			=> new(id, "/dev/" + id, null, "ext4", 0, false, false, false, false, mountPoints);
	}
}
