// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Files.Platform.Abstractions.FileOperations;
using Files.Platform.Posix.FileOperations;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.FileOperations
{
	[TestClass]
	[SupportedOSPlatform("linux")]
	public sealed class DestinationNameTests : FileOperationsTestBase
	{
		private enum Operation
		{
			Copy,
			Move,
			MoveCrossDevice,
		}

		private static Task<System.Collections.Generic.IReadOnlyList<FileOperationItemResult>> Run(
			int operation, string source, string destinationDirectory, FileOperationOptions options, CancellationToken cancellationToken = default)
		{
			var service = new PosixFileOperationsService((_, _) => (Operation)operation != Operation.MoveCrossDevice);
			return (Operation)operation == Operation.Copy
				? service.CopyAsync([source], destinationDirectory, options, cancellationToken)
				: service.MoveAsync([source], destinationDirectory, options, cancellationToken);
		}

		private static FileOperationOptions Named(string name, FileOperationOptions? options = null)
			=> (options ?? new FileOperationOptions()) with { DestinationName = _ => name };

		[TestMethod]
		[DataRow((int)Operation.Copy)]
		[DataRow((int)Operation.Move)]
		[DataRow((int)Operation.MoveCrossDevice)]
		public async Task NewName_LeavesAnItemWithTheSourceNameAlone(int operation)
		{
			var source = Write(Path.Combine(Src, "a.txt"), "new");
			var unrelated = Write(Path.Combine(Dst, "a.txt"), "unrelated");

			var results = await Run(operation, source, Dst, Named("b.txt", Resolving(ConflictAction.Overwrite)));

			Assert.IsTrue(results[0].Succeeded, results[0].ErrorMessage);
			Assert.AreEqual(Path.Combine(Dst, "b.txt"), results[0].ResultPath);
			Assert.AreEqual("new", File.ReadAllText(Path.Combine(Dst, "b.txt")));
			Assert.AreEqual("unrelated", File.ReadAllText(unrelated));
			Assert.AreEqual((Operation)operation == Operation.Copy, File.Exists(source));
		}

		[TestMethod]
		[DataRow((int)Operation.Copy)]
		[DataRow((int)Operation.Move)]
		[DataRow((int)Operation.MoveCrossDevice)]
		public async Task NewName_CollisionUsesTheRequestedName(int operation)
		{
			var source = Write(Path.Combine(Src, "a.txt"), "new");
			var existing = Write(Path.Combine(Dst, "b.txt"), "existing");

			var failed = await Run(operation, source, Dst, Named("b.txt"));
			Assert.AreEqual(FileOperationErrorKind.AlreadyExists, failed[0].ErrorKind);
			Assert.IsTrue(File.Exists(source));

			var kept = await Run(operation, source, Dst, Named("b.txt", Resolving(ConflictAction.KeepBoth)));
			Assert.AreEqual(Path.Combine(Dst, "b (2).txt"), kept[0].ResultPath);
			Assert.AreEqual("existing", File.ReadAllText(existing));
		}

		[TestMethod]
		[DataRow((int)Operation.Copy)]
		[DataRow((int)Operation.Move)]
		public async Task NewName_InTheSameFolder(int operation)
		{
			var source = Write(Path.Combine(Src, "a.txt"), "new");

			var results = await Run(operation, source, Src, Named("b.txt"));

			Assert.IsTrue(results[0].Succeeded, results[0].ErrorMessage);
			Assert.AreEqual("new", File.ReadAllText(Path.Combine(Src, "b.txt")));
			Assert.AreEqual((Operation)operation == Operation.Copy, File.Exists(source));
		}

		[TestMethod]
		[DataRow((int)Operation.Copy)]
		[DataRow((int)Operation.Move)]
		[DataRow((int)Operation.MoveCrossDevice)]
		public async Task NewName_WithASeparatorIsRejected(int operation)
		{
			var source = Write(Path.Combine(Src, "a.txt"));

			var results = await Run(operation, source, Dst, Named("../escaped"));

			Assert.AreEqual(FileOperationErrorKind.InvalidName, results[0].ErrorKind);
			Assert.IsTrue(File.Exists(source));
			Assert.IsFalse(File.Exists(Path.Combine(Root, "escaped")));
		}

		[TestMethod]
		[DataRow((int)Operation.Copy)]
		[DataRow((int)Operation.MoveCrossDevice)]
		public async Task NewName_CancelledCopyLeavesNothingBehind(int operation)
		{
			var source = Write(Path.Combine(Src, "a.txt"));
			using var cancellation = new CancellationTokenSource();
			var progress = new SyncProgress(_ => cancellation.Cancel());

			var results = await Run(operation, source, Dst, Named("b.txt", new FileOperationOptions { Progress = progress }), cancellation.Token);

			Assert.AreEqual(FileOperationStatus.Cancelled, results[0].Status);
			Assert.IsTrue(File.Exists(source));
			Assert.IsEmpty(Directory.GetFileSystemEntries(Dst));
		}
	}
}
