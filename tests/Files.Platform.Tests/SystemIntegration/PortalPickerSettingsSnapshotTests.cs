// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Linux;
using Files.Platform.Linux.FileChooser;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Files.Platform.Tests.SystemIntegration
{
	[TestClass]
	public sealed class PortalPickerSettingsSnapshotTests
	{
		private static string NewDirectory()
			=> Directory.CreateTempSubdirectory("fsnap-").FullName;

		[TestMethod]
		public void SnapshotCopiesSettingsAndLeavesTheOriginalUntouched()
		{
			var source = NewDirectory();
			var parent = NewDirectory();
			try
			{
				Directory.CreateDirectory(Path.Combine(source, "settings"));
				File.WriteAllText(Path.Combine(source, "settings", "user_settings.json"), "{\"a\":1}");
				File.WriteAllText(Path.Combine(source, "local_settings.json"), "{}");
				File.CreateSymbolicLink(Path.Combine(source, "link"), "/etc/passwd");

				string copied;
				using (var snapshot = PortalPickerSettingsSnapshot.Create(source, parent))
				{
					copied = snapshot.Path;
					Assert.IsTrue(copied.StartsWith(parent, StringComparison.Ordinal));
					Assert.AreEqual("{\"a\":1}", File.ReadAllText(Path.Combine(copied, "settings", "user_settings.json")));
					Assert.IsFalse(File.Exists(Path.Combine(copied, "link")), "symbolic links are not followed");

					// What the picker writes stays in the copy.
					File.WriteAllText(Path.Combine(copied, "settings", "user_settings.json"), "{\"a\":2}");
				}

				Assert.IsFalse(Directory.Exists(copied));
				Assert.AreEqual("{\"a\":1}", File.ReadAllText(Path.Combine(source, "settings", "user_settings.json")));
			}
			finally
			{
				Directory.Delete(source, true);
				Directory.Delete(parent, true);
			}
		}

		[TestMethod]
		public void MissingSourceGivesAnEmptySnapshot()
		{
			var parent = NewDirectory();
			try
			{
				using var snapshot = PortalPickerSettingsSnapshot.Create("/nonexistent/linuxfiles-config", parent);
				Assert.IsTrue(Directory.Exists(snapshot.Path));
				Assert.AreEqual(0, Directory.GetFileSystemEntries(snapshot.Path).Length);
			}
			finally
			{
				Directory.Delete(parent, true);
			}
		}

		[TestMethod]
		public void StaleSnapshotsAreDeletedButRecentOnesAreKept()
		{
			var parent = NewDirectory();
			try
			{
				var recent = PortalPickerSettingsSnapshot.Create("/nonexistent", parent);
				var other = Path.Combine(parent, "unrelated");
				Directory.CreateDirectory(other);

				PortalPickerSettingsSnapshot.DeleteStale(parent, TimeSpan.FromHours(1));
				Assert.IsTrue(Directory.Exists(recent.Path));

				PortalPickerSettingsSnapshot.DeleteStale(parent, TimeSpan.FromSeconds(-1));
				Assert.IsFalse(Directory.Exists(recent.Path));
				Assert.IsTrue(Directory.Exists(other), "only picker snapshots are removed");
			}
			finally
			{
				Directory.Delete(parent, true);
			}
		}

		[TestMethod]
		public void StaleCleanupSkipsADirectoryOthersCanWriteTo()
		{
			var parent = NewDirectory();
			try
			{
				var snapshot = PortalPickerSettingsSnapshot.Create("/nonexistent", parent);
				File.SetUnixFileMode(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherWrite);

				PortalPickerSettingsSnapshot.DeleteStale(parent, TimeSpan.FromSeconds(-1));
				Assert.IsTrue(Directory.Exists(snapshot.Path), "a world-writable parent is never cleaned");

				File.SetUnixFileMode(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
				PortalPickerSettingsSnapshot.DeleteStale(parent, TimeSpan.FromSeconds(-1));
				Assert.IsFalse(Directory.Exists(snapshot.Path));
			}
			finally
			{
				Directory.Delete(parent, true);
			}
		}

		[TestMethod]
		public void PrivateParentIsNeverASharedDirectory()
		{
			var parent = PortalPickerSettingsSnapshot.GetPrivateParent();
			Assert.AreNotEqual("/tmp", parent);
			Assert.AreEqual(UnixFileMode.None, File.GetUnixFileMode(parent) & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite));
		}

		[TestMethod]
		public void ConfigDirectoryVariableReplacesTheSettingsBase()
		{
			var paths = new LinuxAppDataPaths(name => name switch
			{
				LinuxAppDataPaths.ConfigDirectoryVariable => "/run/user/1/linuxfiles-picker-x",
				"XDG_CONFIG_HOME" => "/home/u/.config",
				_ => null,
			}, "/home/u");

			Assert.AreEqual("/run/user/1/linuxfiles-picker-x", paths.ConfigDirectory);
			Assert.AreEqual("/run/user/1/linuxfiles-picker-x/settings/user_settings.json", paths.UserSettingsFilePath);
			Assert.AreEqual("/home/u/.local/share/files", paths.DataDirectory);

			var relative = new LinuxAppDataPaths(name => name == LinuxAppDataPaths.ConfigDirectoryVariable ? "relative/dir" : null, "/home/u");
			Assert.AreEqual("/home/u/.config/files", relative.ConfigDirectory, "a relative override is ignored");
		}

		[TestMethod]
		public async Task RunnerGivesEachPickerItsOwnCopyAndDeletesItAfterwards()
		{
			var source = NewDirectory();
			var parent = NewDirectory();
			var record = Path.Combine(parent, "seen.txt");
			try
			{
				File.WriteAllText(Path.Combine(source, "marker"), "m");
				var runner = new ProcessPortalPickerRunner("/bin/sh",
					["-c", $"cat >/dev/null; echo \"$FILES_CONFIG_DIRECTORY\" > '{record}'; cat \"$FILES_CONFIG_DIRECTORY/marker\" >> '{record}'; echo changed > \"$FILES_CONFIG_DIRECTORY/marker\"; echo '{PortalPickerProtocol.ResultPrefix}{{\"response\":1}}'"],
					() => PortalPickerSettingsSnapshot.Create(source, parent));

				var outcome = await runner.RunAsync(new PortalChooserRequest(), CancellationToken.None);
				Assert.IsNotNull(outcome.Report, outcome.Failure);

				var lines = File.ReadAllLines(record);
				Assert.IsTrue(lines[0].StartsWith(parent, StringComparison.Ordinal));
				Assert.AreEqual("m", lines[1]);
				Assert.IsFalse(Directory.Exists(lines[0]), "the copy is deleted after the picker ended");
				Assert.AreEqual("m", File.ReadAllText(Path.Combine(source, "marker")));
			}
			finally
			{
				Directory.Delete(source, true);
				Directory.Delete(parent, true);
			}
		}
	}
}
