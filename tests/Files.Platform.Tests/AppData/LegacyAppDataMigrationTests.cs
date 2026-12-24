// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Files.App.Helpers;
using Files.Platform.Linux;
using Files.Platform.MacOS;
using Files.Platform.Posix.AppData;
using Files.Platform.Posix.FileOperations;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.AppData
{
	/// <summary>
	/// The move from the folders of LinuxFiles to those of Creel. Everything happens in a temporary folder.
	/// </summary>
	[TestClass]
	public sealed class LegacyAppDataMigrationTests
	{
		private string _root = null!;

		private string Old => Path.Combine(_root, "files");

		private string New => Path.Combine(_root, "creel");

		[TestInitialize]
		public void Setup()
			=> _root = Directory.CreateTempSubdirectory("creel-migration-").FullName;

		[TestCleanup]
		public void Cleanup()
		{
			File.SetUnixFileMode(_root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			Directory.Delete(_root, true);
		}

		[TestMethod]
		public void CopiesEverythingAndKeepsTheOldFolder()
		{
			Write(Old, "settings/user_settings.json", "{\"a\":1}");
			Write(Old, "local_settings.json", "{}");
			Write(Old, "debug.log", "log");
			File.SetUnixFileMode(Path.Combine(Old, "local_settings.json"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
			var before = Snapshot(Old);

			Assert.AreEqual(Old, LegacyAppDataMigration.Resolve(New, Old));
			Assert.AreEqual(LegacyAppDataMigrationResult.Migrated, LegacyAppDataMigration.Migrate(New, Old));

			Assert.AreEqual(New, LegacyAppDataMigration.Resolve(New, Old));
			Assert.AreEqual("{\"a\":1}", Read(New, "settings/user_settings.json"));
			Assert.AreEqual("{}", Read(New, "local_settings.json"));
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(New, "local_settings.json")));
			Assert.IsFalse(File.Exists(Path.Combine(New, "debug.log")));
			CollectionAssert.AreEqual(before, Snapshot(Old), "the old folder is the backup");
			AssertNoLeftovers();
		}

		[TestMethod]
		public void SecondRunDoesNotTouchNewerSettings()
		{
			Write(Old, "user_settings.json", "old");
			LegacyAppDataMigration.Migrate(New, Old);
			Write(New, "user_settings.json", "changed in Creel");
			File.Delete(Path.Combine(Old, "user_settings.json"));
			Write(Old, "added_later.json", "x");

			Assert.AreEqual(LegacyAppDataMigrationResult.AlreadySettled, LegacyAppDataMigration.Migrate(New, Old));

			Assert.AreEqual("changed in Creel", Read(New, "user_settings.json"));
			Assert.IsFalse(File.Exists(Path.Combine(New, "added_later.json")));
		}

		[TestMethod]
		public void WhenBothFoldersExistTheNewFilesWinAndMissingOnesAreAdded()
		{
			Write(Old, "settings/user_settings.json", "old");
			Write(Old, "settings/filetags.json", "old tags");
			Write(Old, "layouts/one.json", "one");
			Write(New, "settings/user_settings.json", "new");

			Assert.AreEqual(LegacyAppDataMigrationResult.Migrated, LegacyAppDataMigration.Migrate(New, Old));

			Assert.AreEqual("new", Read(New, "settings/user_settings.json"));
			Assert.AreEqual("old tags", Read(New, "settings/filetags.json"));
			Assert.AreEqual("one", Read(New, "layouts/one.json"));
			AssertNoLeftovers();
		}

		[TestMethod]
		public void ANewUserStartsInTheNewFolderAndAnOldFolderThatAppearsLaterIsIgnored()
		{
			Assert.AreEqual(New, LegacyAppDataMigration.Resolve(New, Old));
			Assert.AreEqual(LegacyAppDataMigrationResult.NothingToMigrate, LegacyAppDataMigration.Migrate(New, Old));

			Write(Old, "user_settings.json", "old");

			Assert.AreEqual(LegacyAppDataMigrationResult.AlreadySettled, LegacyAppDataMigration.Migrate(New, Old));
			Assert.AreEqual(New, LegacyAppDataMigration.Resolve(New, Old));
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void AnInterruptionAtAnyStepLosesNothing(bool newFolderExists)
		{
			for (var stopAt = 0; ; stopAt++)
			{
				Directory.Delete(_root, true);
				Write(Old, "a.json", "a");
				Write(Old, "sub/b.json", "b");
				Write(Old, "sub/c.json", "c");
				if (newFolderExists)
				{
					Write(New, "a.json", "newer a");
					Write(New, "sub/d.json", "d");
				}

				// Migrate does not handle this exception, so it ends there as it would when killed. A killed process also leaves its staging folder.
				var step = 0;
				var finished = false;
				try
				{
					LegacyAppDataMigration.Migrate(New, [Old], TimeSpan.FromSeconds(1), _ =>
					{
						if (step++ == stopAt)
							throw new InterruptedException();
					});
					finished = true;
				}
				catch (InterruptedException)
				{
					Assert.AreEqual(Old, LegacyAppDataMigration.Resolve(New, Old), "an unfinished copy must not be used");
					Directory.CreateDirectory(Path.Combine(_root, ".creel-migrating-stale/sub"));
				}

				Assert.AreEqual(finished ? LegacyAppDataMigrationResult.AlreadySettled : LegacyAppDataMigrationResult.Migrated, LegacyAppDataMigration.Migrate(New, Old));
				Assert.AreEqual(newFolderExists ? "newer a" : "a", Read(New, "a.json"));
				Assert.AreEqual("b", Read(New, "sub/b.json"));
				Assert.AreEqual("c", Read(New, "sub/c.json"));
				Assert.AreEqual("a", Read(Old, "a.json"));
				if (newFolderExists)
					Assert.AreEqual("d", Read(New, "sub/d.json"));
				AssertNoLeftovers();

				if (finished)
				{
					Assert.IsTrue(stopAt >= 4, "every copy and the final move must have been interrupted once");
					return;
				}
			}
		}

		[TestMethod]
		public void AFailedCopyKeepsTheOldFolderInUseAndIsRepeated()
		{
			if (Environment.IsPrivilegedProcess)
				Assert.Inconclusive("root can write everywhere");

			Write(Old, "user_settings.json", "old");
			File.SetUnixFileMode(_root, UnixFileMode.UserRead | UnixFileMode.UserExecute);

			Assert.AreEqual(LegacyAppDataMigrationResult.Failed, LegacyAppDataMigration.Migrate(New, Old));
			Assert.AreEqual(Old, LegacyAppDataMigration.Resolve(New, Old));

			File.SetUnixFileMode(_root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			Assert.AreEqual(LegacyAppDataMigrationResult.Migrated, LegacyAppDataMigration.Migrate(New, Old));
			Assert.AreEqual("old", Read(New, "user_settings.json"));
		}

		[TestMethod]
		public void AnUnreadableFileFailsInsteadOfBeingSkipped()
		{
			if (Environment.IsPrivilegedProcess)
				Assert.Inconclusive("root can read everything");

			Write(Old, "a.json", "a");
			File.SetUnixFileMode(Path.Combine(Old, "a.json"), UnixFileMode.None);

			Assert.AreEqual(LegacyAppDataMigrationResult.Failed, LegacyAppDataMigration.Migrate(New, Old));
			Assert.IsFalse(Directory.Exists(New));
			AssertNoLeftovers();
		}

		[TestMethod]
		public void LinkedFilesAreCopiedAndLinkedFoldersStayLinks()
		{
			Write(_root, "dotfiles/user_settings.json", "mine");
			Write(_root, "dotfiles/themes/x.xaml", "x");
			Directory.CreateDirectory(Old);
			File.CreateSymbolicLink(Path.Combine(Old, "user_settings.json"), "../dotfiles/user_settings.json");
			File.CreateSymbolicLink(Path.Combine(Old, "themes"), "../dotfiles/themes");
			File.CreateSymbolicLink(Path.Combine(Old, "loop"), ".");

			Assert.AreEqual(LegacyAppDataMigrationResult.Migrated, LegacyAppDataMigration.Migrate(New, Old));

			Assert.IsNull(new FileInfo(Path.Combine(New, "user_settings.json")).LinkTarget);
			Assert.AreEqual("mine", Read(New, "user_settings.json"));
			Assert.AreEqual(Path.Combine(FileSystemEntry.Canonicalize(_root), "dotfiles", "themes"), new FileInfo(Path.Combine(New, "themes")).LinkTarget);
			Assert.AreEqual("x", Read(New, "themes/x.xaml"));
		}

		[TestMethod]
		public void AFolderLinkedInsideTheOldFolderLeadsToTheCopy()
		{
			Write(Old, "real/user_settings.json", "old");
			Directory.CreateDirectory(Path.Combine(Old, "sub"));
			File.CreateSymbolicLink(Path.Combine(Old, "settings"), "real");
			File.CreateSymbolicLink(Path.Combine(Old, "absolute"), Path.Combine(Old, "real"));
			File.CreateSymbolicLink(Path.Combine(Old, "sub", "up"), "../real");

			Assert.AreEqual(LegacyAppDataMigrationResult.Migrated, LegacyAppDataMigration.Migrate(New, Old));
			foreach (var folder in new[] { "settings", "absolute", "sub/up" })
			{
				Assert.AreEqual("old", Read(New, folder + "/user_settings.json"));
				Write(New, folder + "/user_settings.json", "changed in Creel");
				Assert.AreEqual("old", Read(Old, "real/user_settings.json"), "the old folder is the backup");
				Write(New, folder + "/user_settings.json", "old");
			}

			Directory.Delete(Old, true);
			Assert.AreEqual("old", Read(New, "settings/user_settings.json"));
		}

		[TestMethod]
		public void RelativeLinksStillLeadToTheirFolderWhenTheOldFolderIsALink()
		{
			Write(_root, "dotfiles/creel-settings/user_settings.json", "mine");
			Directory.CreateDirectory(Path.Combine(_root, "dotfiles/config/files"));
			File.CreateSymbolicLink(Old, "dotfiles/config/files");
			File.CreateSymbolicLink(Path.Combine(_root, "dotfiles/config/files/settings"), "../../creel-settings");

			Assert.AreEqual(LegacyAppDataMigrationResult.Migrated, LegacyAppDataMigration.Migrate(New, Old));

			Assert.AreEqual("mine", Read(New, "settings/user_settings.json"));
		}

		[TestMethod]
		public async Task ProcessesThatStartTogetherMigrateOnce()
		{
			for (var i = 0; i < 50; i++)
				Write(Old, $"{i}.json", i.ToString());

			var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Factory.StartNew(
				() => LegacyAppDataMigration.Migrate(New, Old), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)));

			Assert.AreEqual(1, results.Count(result => result is LegacyAppDataMigrationResult.Migrated));
			Assert.AreEqual(5, results.Count(result => result is LegacyAppDataMigrationResult.AlreadySettled));
			Assert.AreEqual("49", Read(New, "49.json"));
			AssertNoLeftovers();
		}

		[TestMethod]
		public void LinuxFoldersAreTakenOverTogether()
		{
			Write(_root, ".config/files/settings/user_settings.json", "settings");
			Write(_root, ".local/share/files/database.db", "db");
			Write(_root, ".local/share/Files/Settings/Local.dat", "uno");
			Write(_root, ".local/state/files/previous-file-manager", "org.gnome.Nautilus.desktop");
			var environment = Env([]);

			var before = new LinuxAppDataPaths(environment, _root);
			Assert.AreEqual(Path.Combine(_root, ".config/files"), before.ConfigDirectory);
			Assert.AreEqual(Path.Combine(_root, ".local/share/files"), before.DataDirectory);
			Assert.AreEqual(Path.Combine(_root, ".local/share/Files"), before.PackageDataDirectory);

			Assert.IsTrue(LinuxAppDataPaths.MigrateLegacyFolders(environment, _root));
			Assert.IsFalse(LinuxAppDataPaths.MigrateLegacyFolders(environment, _root));

			var after = new LinuxAppDataPaths(environment, _root);
			Assert.AreEqual("settings", File.ReadAllText(after.UserSettingsFilePath));
			Assert.AreEqual("db", Read(after.DataDirectory, "database.db"));
			Assert.AreEqual("uno", Read(after.PackageDataDirectory, "Settings/Local.dat"));
			Assert.AreEqual("org.gnome.Nautilus.desktop", Read(after.StateDirectory, "previous-file-manager"));
			Assert.AreEqual(Path.Combine(_root, ".local/share/creel"), after.DataDirectory);
			Assert.AreEqual(after.DataDirectory, after.PackageDataDirectory);
		}

		[TestMethod]
		public void APickerWithItsOwnSettingsFolderLeavesTheSettingsAlone()
		{
			Write(_root, ".config/files/settings/user_settings.json", "settings");
			var picker = Path.Combine(_root, "picker");

			LinuxAppDataPaths.MigrateLegacyFolders(Env(new() { [LinuxAppDataPaths.ConfigDirectoryVariable] = picker }), _root);

			Assert.IsFalse(Directory.Exists(Path.Combine(_root, ".config/creel")));
			Assert.IsFalse(Directory.Exists(picker));
		}

		[TestMethod]
		public void AFlatpakReadsTheFoldersOfTheOlderAppId()
		{
			var sandbox = Path.Combine(_root, ".var/app/io.github.memergamer.Creel");
			Write(_root, ".var/app/io.github.memergamer.LinuxFiles/config/files/settings/user_settings.json", "settings");
			Write(_root, ".var/app/io.github.memergamer.LinuxFiles/data/Files/Settings/Local.dat", "uno");
			var environment = Env(new()
			{
				["FLATPAK_ID"] = "io.github.memergamer.Creel",
				["XDG_CONFIG_HOME"] = Path.Combine(sandbox, "config"),
				["XDG_DATA_HOME"] = Path.Combine(sandbox, "data"),
				["XDG_STATE_HOME"] = Path.Combine(sandbox, ".local/state"),
			});

			Assert.IsTrue(LinuxAppDataPaths.MigrateLegacyFolders(environment, _root));

			Assert.AreEqual("settings", Read(sandbox, "config/creel/settings/user_settings.json"));
			Assert.AreEqual("uno", Read(sandbox, "data/creel/Settings/Local.dat"));
		}

		// "MacOS" in the name makes the macOS CI run this one too.
		[TestMethod]
		public void MacOSApplicationSupportIsTakenOver()
		{
			var support = Path.Combine(_root, "Library", "Application Support");
			Write(support, "Files/Settings/user_settings.json", "settings");
			Assert.AreEqual(Path.Combine(support, "Files"), new MacOSAppDataPaths(_root, "/tmp").ConfigDirectory);

			Assert.IsTrue(MacOSAppDataPaths.MigrateLegacyFolders(_root));
			Assert.IsFalse(MacOSAppDataPaths.MigrateLegacyFolders(_root));

			var paths = new MacOSAppDataPaths(_root, "/tmp");
			Assert.AreEqual(Path.Combine(support, "Creel"), paths.ConfigDirectory);
			Assert.AreEqual("settings", File.ReadAllText(paths.UserSettingsFilePath));
			Assert.IsTrue(File.Exists(Path.Combine(support, "Files", "Settings", "user_settings.json")));
		}

		[TestMethod]
		public void OnlyStringsAboutTheAppGetItsName()
		{
			Assert.AreEqual("Welcome to Creel!", AppBranding.Apply("WelcomeDialogTitle", "Welcome to Files!"));
			Assert.AreEqual("Files & folders", AppBranding.Apply("FilesAndFolders", "Files & folders"));
			Assert.AreEqual("Files", AppBranding.Apply("Files", "Files"));
			Assert.AreEqual("A Creel újraindítása szükséges", AppBranding.Apply("RestartNotificationText/Text", "A Files újraindítása szükséges"));
			Assert.AreEqual("Creel について", AppBranding.Apply("About", "Files について"));
			Assert.AreEqual("Kur dingo Creel?", AppBranding.Apply("BackgroundRunningNotificationHeader", "Kur dingo failai?"));
		}

		private static Func<string, string?> Env(Dictionary<string, string> variables)
			=> name => variables.GetValueOrDefault(name);

		private static void Write(string directory, string name, string content)
		{
			var path = Path.Combine(directory, name);
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllText(path, content);
		}

		private static string Read(string directory, string name) => File.ReadAllText(Path.Combine(directory, name));

		private static string[] Snapshot(string directory)
			=> [.. Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(path => $"{path}={File.ReadAllText(path)}")];

		private void AssertNoLeftovers()
			=> Assert.IsEmpty(Directory.EnumerateFileSystemEntries(_root, ".creel-migrating*").ToArray());

		private sealed class InterruptedException : Exception;
	}
}
