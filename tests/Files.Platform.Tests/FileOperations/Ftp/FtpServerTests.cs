// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using Files.Platform.Abstractions.FileOperations;
using Files.Platform.Posix.FileOperations;
using Files.Platform.Posix.Imaging;
using Microsoft.Win32.SafeHandles;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.FileOperations
{
	/// <summary>
	/// Copies and moves to an FTP server that is opened through GVfs, as the desktop does it. CI runs these tests with
	/// <c>run-with-ftp-server.sh</c>, which starts a server on this computer; without it they are inconclusive.
	/// </summary>
	[TestClass]
	[SupportedOSPlatform("linux")]
	public sealed partial class FtpServerTests : FileOperationsTestBase
	{
		/// <summary>The server as the file manager sees it.</summary>
		private const string MountVariable = "FILES_TEST_FTP_DIR";

		/// <summary>The folder that the server serves.</summary>
		private const string ServerVariable = "FILES_TEST_FTP_SERVER_DIR";

		/// <summary>The address to connect to again.</summary>
		private const string AddressVariable = "FILES_TEST_FTP_ADDRESS";

		private string _serverRoot = string.Empty;

		// A folder of its own for each test, as GVfs remembers the content of folders for a while
		private string _mount = string.Empty;

		private string _server = string.Empty;

		[TestInitialize]
		public void OpenServer()
		{
			var mount = Environment.GetEnvironmentVariable(MountVariable) ?? string.Empty;
			_serverRoot = Environment.GetEnvironmentVariable(ServerVariable) ?? string.Empty;
			if (mount.Length == 0 || _serverRoot.Length == 0)
				Assert.Inconclusive($"{MountVariable} and {ServerVariable} are not set");
			ResetServer();
			var name = Guid.NewGuid().ToString("N");
			_mount = Path.Combine(mount, name);
			_server = Path.Combine(_serverRoot, name);
			Directory.CreateDirectory(_mount);
		}

		[TestCleanup]
		public void ResetServer()
		{
			if (_serverRoot.Length == 0)
				return;
			foreach (var setting in new[] { "quota", "late", "slow", "no-replace", "offline" })
				File.Delete($"{_serverRoot}.{setting}");
			foreach (var folder in Directory.GetDirectories(_serverRoot))
				Directory.Delete(folder, true);
		}

		private bool IsConnected()
		{
			try
			{
				return Directory.GetFiles(_mount).Length > 0;
			}
			catch (IOException)
			{
				return false;
			}
		}

		/// <summary>GVfs gives up a server that drops the connection, and the user opens it again.</summary>
		private async Task ReconnectAsync()
		{
			File.Delete($"{_serverRoot}.offline");
			// It can look connected for a moment before GVfs notices
			var answers = 0;
			for (var i = 0; i < 50 && answers < 5; i++)
			{
				await Task.Delay(100);
				if (IsConnected())
				{
					answers++;
					continue;
				}
				answers = 0;
				using var process = Process.Start(new ProcessStartInfo("gio", ["mount", Environment.GetEnvironmentVariable(AddressVariable)!]) { RedirectStandardInput = true })!;
				process.StandardInput.Close();
				await process.WaitForExitAsync();
			}
			Assert.AreEqual(5, answers);
		}

		private void Set(string setting, string value = "") => File.WriteAllText($"{_serverRoot}.{setting}", value);

		private Dictionary<string, string> Stored()
			=> Directory.GetFiles(_server, "*", SearchOption.AllDirectories).ToDictionary(path => Path.GetRelativePath(_server, path), File.ReadAllText);

		private static async Task<FileOperationItemResult> TransferAsync(bool move, string source, string destination, PosixFileOperationsHooks? hooks = null)
		{
			var service = new PosixFileOperationsService(null, hooks);
			var options = Resolving(ConflictAction.Overwrite);
			return (move ? await service.MoveAsync([source], destination, options) : await service.CopyAsync([source], destination, options))[0];
		}

		[TestMethod]
		[DataRow(false, 200, false)]
		[DataRow(true, 200, false)]
		[DataRow(false, 200, true)]
		[DataRow(true, 200, true)]
		[DataRow(false, 3_000_000, false)]
		[DataRow(true, 3_000_000, false)]
		public async Task Replace_ServerWithRoom_ReplacesTheFile(bool move, int size, bool slow)
		{
			if (slow)
				Set("slow");
			var content = new string('n', size);
			var source = Write(Path.Combine(Src, "a.txt"), content);
			File.WriteAllText(Path.Combine(_server, "a.txt"), "old");

			var result = await TransferAsync(move, source, _mount);

			Assert.IsTrue(result.Succeeded, result.ErrorMessage);
			Assert.AreEqual(content, Stored()["a.txt"]);
			Assert.HasCount(1, Stored());
			Assert.AreEqual(!move, File.Exists(source));
		}

		[TestMethod]
		[DataRow(false, 200, false)]
		[DataRow(true, 200, false)]
		[DataRow(false, 200, true)]
		[DataRow(true, 200, true)]
		[DataRow(false, 3_000_000, false)]
		[DataRow(true, 3_000_000, false)]
		[DataRow(false, 3_000_000, true)]
		[DataRow(true, 3_000_000, true)]
		public async Task Replace_ServerThatIsFull_KeepsTheOldFile(bool move, int size, bool late)
		{
			// Some servers notice only at the end that the file does not fit, after GVfs has said that all is well
			if (late)
				Set("late");
			var source = Write(Path.Combine(Src, "a.txt"), new string('n', size));
			File.WriteAllText(Path.Combine(_server, "a.txt"), "old");
			Set("quota", (size - 10).ToString());

			var result = await TransferAsync(move, source, _mount);

			Assert.IsFalse(result.Succeeded);
			Assert.IsTrue(File.Exists(source));
			CollectionAssert.AreEqual(new Dictionary<string, string> { ["a.txt"] = "old" }, Stored());
		}

		[LibraryImport("libc", EntryPoint = "dup")]
		private static partial int Duplicate(int descriptor);

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task Replace_ServerThatIsFullAndGVfsThatClosesLate_KeepsTheOldFile(bool move)
		{
			// GVfs closes a file some time after the app does, and only then the server says that it is full. Until then GVfs reports
			// the full size. A second descriptor makes sure that it is late.
			var source = Write(Path.Combine(Src, "a.txt"), new string('n', 200));
			File.WriteAllText(Path.Combine(_server, "a.txt"), "old");
			Set("quota", "100");
			SafeFileHandle? second = null;

			var result = await TransferAsync(move, source, _mount, new PosixFileOperationsHooks
			{
				TemporaryFileCreated = path =>
				{
					var descriptor = Directory.GetFiles("/proc/self/fd").First(link => new FileInfo(link).LinkTarget == path);
					second = new SafeFileHandle(Duplicate(int.Parse(Path.GetFileName(descriptor))), true);
				},
			});

			Assert.IsNotNull(second);
			second.Dispose();
			Assert.IsFalse(result.Succeeded);
			Assert.IsTrue(File.Exists(source));

			// The file that was still open goes when it is closed
			for (var i = 0; i < 100 && Stored().Count > 1; i++)
				await Task.Delay(50);
			CollectionAssert.AreEqual(new Dictionary<string, string> { ["a.txt"] = "old" }, Stored());
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task Replace_ServerThatDoesNotRenameOverAFile_ReplacesTheFile(bool move)
		{
			var source = Write(Path.Combine(Src, "a.txt"), "new");
			File.WriteAllText(Path.Combine(_server, "a.txt"), "old");
			Set("no-replace");

			var result = await TransferAsync(move, source, _mount);

			Assert.IsTrue(result.Succeeded, result.ErrorMessage);
			CollectionAssert.AreEqual(new Dictionary<string, string> { ["a.txt"] = "new" }, Stored());
			Assert.AreEqual(!move, File.Exists(source));
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task Transfer_ConnectionThatDrops_RemovesTheTemporaryFileTheNextTime(bool insideFolder)
		{
			var source = Write(Path.Combine(Src, "folder", "a.txt"), new string('n', 3_000_000));
			var notes = Path.Combine(Root, "leftovers");
			PosixFileOperationsService Create(PosixFileOperationsHooks? hooks = null) => new(null, hooks, () => notes);
			var foreign = Path.Combine(_server, $".files-{Guid.NewGuid():N}.part");
			File.WriteAllText(foreign, "from another computer");
			var dropping = Create(new PosixFileOperationsHooks { CloseError = _ => { Set("offline"); return null; } });

			var failed = (await dropping.CopyAsync([insideFolder ? Path.GetDirectoryName(source)! : source], _mount))[0];
			Assert.IsFalse(failed.Succeeded);
			Assert.HasCount(2, Directory.GetFiles(_server, ".files-*.part", SearchOption.AllDirectories), failed.ErrorMessage);
			await ReconnectAsync();

			var next = (await Create().CopyAsync([Write(Path.Combine(Src, "b.txt"), "next")], _mount))[0];

			Assert.IsTrue(next.Succeeded, next.ErrorMessage);
			CollectionAssert.AreEqual(
				new[] { Path.GetFileName(foreign), "b.txt" }.Order(StringComparer.Ordinal).ToArray(),
				Stored().Keys.Order(StringComparer.Ordinal).ToArray());
			Assert.IsEmpty(Directory.GetFiles(notes));
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task Rotate_Image_NeverCostsTheImage(bool full)
		{
			// A bitmap of 40 x 20 pixels
			var image = new byte[54 + 40 * 3 * 20];
			"BM"u8.CopyTo(image);
			BitConverter.TryWriteBytes(image.AsSpan(2), image.Length);
			image[10] = 54;
			image[14] = 40;
			image[18] = 40;
			image[22] = 20;
			image[26] = 1;
			image[28] = 24;
			var stored = Path.Combine(_server, "a.bmp");
			File.WriteAllBytes(stored, image);
			if (full)
				Set("quota", (image.Length + 1000).ToString());

			Exception? error = null;
			try
			{
				await new PosixImageRotationService().RotateAsync(Path.Combine(_mount, "a.bmp"), true);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				error = ex;
			}

			Assert.HasCount(1, Directory.GetFiles(_server), error?.Message);
			if (full || error is not null)
				CollectionAssert.AreEqual(image, File.ReadAllBytes(stored));
			Assert.IsFalse(full && error is null);
			if (error is null)
				Assert.AreEqual(20, File.ReadAllBytes(stored)[18]);
		}
	}
}
