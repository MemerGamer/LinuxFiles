// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Files.Platform.Abstractions.FileOperations;
using Files.Platform.Posix.FileOperations;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.FileOperations
{
	/// <summary>
	/// A copy to a drive that people unplug is only done when the drive has stored it.
	/// </summary>
	[TestClass]
	[SupportedOSPlatform("linux")]
	public sealed class RemovableDriveTests : FileOperationsTestBase
	{
		private readonly List<string> _synced = [];

		private PosixFileOperationsService CreateService(Action? duringSync = null, int? syncError = null, bool removable = true) => new((_, _) => false, new PosixFileOperationsHooks
		{
			IsOnRemovableDrive = _ => removable,
			BeforeDriveSync = folder =>
			{
				lock (_synced)
					_synced.Add(folder);
				duringSync?.Invoke();
			},
			SyncError = path => path == Dst ? syncError : null,
		});

		private string[] CreateSources()
		{
			var folder = Path.Combine(Src, "folder");
			for (var i = 0; i < 20; i++)
				Write(Path.Combine(folder, $"{i}.txt"));
			return [Write(Path.Combine(Src, "a.txt")), folder];
		}

		[TestMethod]
		public async Task Copy_ToARemovableDrive_IsDoneOnlyWhenTheDriveHasStoredItAll()
		{
			var allThere = false;
			var progress = new SyncProgress();
			var finishingReported = false;
			var service = CreateService(() =>
			{
				allThere = File.Exists(Path.Combine(Dst, "a.txt")) && Directory.GetFiles(Path.Combine(Dst, "folder")).Length == 20;
				finishingReported = progress.Reports[^1].IsFinishing;
			});

			var results = await service.CopyAsync(CreateSources(), Dst, new FileOperationOptions { Progress = progress });

			Assert.IsTrue(results.All(result => result.Succeeded));
			CollectionAssert.AreEqual(new[] { Dst }, _synced, "Once for all files");
			Assert.IsTrue(allThere);
			Assert.IsTrue(finishingReported, "The user has to know what is still going on");
			Assert.IsFalse(progress.Reports[0].IsFinishing);
		}

		[TestMethod]
		public async Task Copy_ToAnInternalDrive_DoesNotWait()
		{
			var progress = new SyncProgress();

			var results = await CreateService(removable: false).CopyAsync(CreateSources(), Dst, new FileOperationOptions { Progress = progress });

			Assert.IsTrue(results.All(result => result.Succeeded));
			Assert.IsEmpty(_synced);
			Assert.IsFalse(progress.Reports.Any(report => report.IsFinishing));
		}

		[TestMethod]
		public async Task Copy_ToTheFolderOfTheTests_IsNotTakenForARemovableDrive()
		{
			var service = new PosixFileOperationsService(null, new PosixFileOperationsHooks { BeforeDriveSync = _synced.Add });

			// Without the override, from the mounts and devices of this computer
			await service.CopyAsync(CreateSources(), Dst);

			if (_synced.Count > 0)
				Assert.Inconclusive("The temporary folder is on a removable drive.");
		}

		[TestMethod]
		[Timeout(30000)]
		public async Task Copy_CancelledWhileTheDriveIsStoring_ReturnsAtOnceAndKeepsTheCopies()
		{
			using var stop = new CancellationTokenSource();
			using var release = new ManualResetEventSlim();
			var service = CreateService(() =>
			{
				stop.Cancel();
				release.Wait();
			});

			try
			{
				var results = await service.CopyAsync(CreateSources(), Dst, null, stop.Token);

				Assert.IsTrue(results.All(result => result.Succeeded));
				Assert.IsTrue(File.Exists(Path.Combine(Dst, "a.txt")));
			}
			finally
			{
				release.Set();
			}
		}

		[TestMethod]
		public async Task Copy_CancelledBefore_DoesNotWaitForTheDrive()
		{
			using var stop = new CancellationTokenSource();
			var progress = new SyncProgress(report =>
			{
				if (report.ItemsProcessed > 2)
					stop.Cancel();
			});

			await CreateService().CopyAsync(CreateSources(), Dst, new FileOperationOptions { Progress = progress }, stop.Token);

			Assert.IsEmpty(_synced);
		}

		[TestMethod]
		public async Task Copy_DriveThatCannotStoreIt_IsNotReportedAsDone()
		{
			var sources = CreateSources();
			var results = await CreateService(syncError: 5).CopyAsync([.. sources, Path.Combine(Src, "missing")], Dst);

			CollectionAssert.AreEqual(new FileOperationErrorKind?[] { FileOperationErrorKind.DriveUnavailable, FileOperationErrorKind.DriveUnavailable, FileOperationErrorKind.NotFound },
				results.Select(result => result.ErrorKind).ToArray());
			CollectionAssert.AreEqual(sources, results.Take(2).Select(result => result.Source).ToArray());
			Assert.IsTrue(sources.All(Path.Exists));
		}

		[TestMethod]
		public async Task Copy_NothingCopied_DoesNotWaitForTheDrive()
		{
			await CreateService().CopyAsync([Path.Combine(Src, "missing")], Dst);

			Assert.IsEmpty(_synced);
		}

		[TestMethod]
		[DataRow("nvme0n1p2", false)]
		[DataRow("sda1", false)]
		[DataRow("sdb1", true)]
		[DataRow("sdb", true)]
		[DataRow("mmcblk0p1", true)]
		[DataRow("mmcblk1p1", false)]
		[DataRow("sr0", true)]
		[DataRow("dm-0", true)]
		[DataRow("dm-1", false)]
		[DataRow("unknown", false)]
		public void RemovableDrives_AreToldFromSysfs(string name, bool expected)
		{
			// The same layout as in /sys, with the parts that matter
			var devices = Path.Combine(Root, "sys", "class");
			Directory.CreateDirectory(devices);
			AddDisk("pci0000:00/nvme/nvme0/nvme0n1", "0", "nvme0n1p2");
			AddDisk("pci0000:00/ata1/host0/block/sda", "0", "sda1");
			// A USB drive that says of itself that it is fixed, as most large ones do
			AddDisk("pci0000:00/usb2/2-1/2-1:1.0/host4/block/sdb", "0", "sdb1");
			Write(Path.Combine(AddDisk("pci0000:00/mmc_host/mmc0/mmc0:0001/block/mmcblk0", "0", "mmcblk0p1"), "device", "type"), "SD\n");
			Write(Path.Combine(AddDisk("pci0000:00/mmc_host/mmc1/mmc1:0001/block/mmcblk1", "0", "mmcblk1p1"), "device", "type"), "MMC\n");
			AddDisk("pci0000:00/ata2/host1/block/sr0", "1");
			Directory.CreateDirectory(Path.Combine(AddDisk("virtual/block/dm-0", "0"), "slaves", "sdb1"));
			Directory.CreateDirectory(Path.Combine(AddDisk("virtual/block/dm-1", "0"), "slaves", "nvme0n1p2"));

			Assert.AreEqual(expected, RemovableDrives.IsRemovable(name, devices));

			string AddDisk(string path, string removable, string? partition = null)
			{
				var disk = Path.Combine(Root, "sys", "devices", path);
				Write(Path.Combine(disk, "removable"), removable + "\n");
				Link(disk);
				if (partition is not null)
				{
					Write(Path.Combine(disk, partition, "partition"), "1\n");
					Link(Path.Combine(disk, partition));
				}
				return disk;
			}

			void Link(string folder) => Directory.CreateSymbolicLink(Path.Combine(devices, Path.GetFileName(folder)), Path.GetRelativePath(devices, folder));
		}
	}
}
