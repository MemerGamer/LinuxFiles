// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Files.Platform.Linux.Mime;
using Files.Platform.Posix.Mime;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.Mime
{
	/// <summary>
	/// The default file manager survives the rename from LinuxFiles to Creel. Everything happens in a temporary folder.
	/// </summary>
	[TestClass]
	public sealed class LegacyDesktopEntryMigrationTests
	{
		private const string New = LegacyDesktopEntryMigration.DesktopId;
		private const string Old = LegacyDesktopEntryMigration.LegacyDesktopId;

		private string _root = null!;
		private Dictionary<string, string> _environment = null!;

		private string UserList => Path.Combine(_root, "config", "mimeapps.list");

		[TestInitialize]
		public void Setup()
		{
			_root = Directory.CreateTempSubdirectory("creel-mimeapps-").FullName;
			_environment = new()
			{
				["HOME"] = _root,
				["XDG_CONFIG_HOME"] = Path.Combine(_root, "config"),
				["XDG_DATA_HOME"] = Path.Combine(_root, "data"),
				["XDG_DATA_DIRS"] = Path.Combine(_root, "system"),
				["XDG_CURRENT_DESKTOP"] = "KDE",
			};
		}

		[TestCleanup]
		public void Cleanup() => Directory.Delete(_root, true);

		[TestMethod]
		public async Task TheDefaultMovesToTheNewEntryAndOtherLinesStay()
		{
			Install("system", New);
			Write(UserList, $"# mine\n[Default Applications]\ntext/plain=kate.desktop\ninode/directory={Old};\n\n[Added Associations]\ninode/directory=org.gnome.Nautilus.desktop;{Old};\n");
			Write(Path.Combine(_root, "config", "kde-mimeapps.list"), $"[Default Applications]\ninode/directory={Old}\n");
			Write(Path.Combine(_root, "data", "applications", "mimeapps.list"), $"[Default Applications]\ninode/directory={Old}\n");

			Run();
			Run();

			Assert.AreEqual(
				$"# mine\n[Default Applications]\ntext/plain=kate.desktop\ninode/directory={New};{Old};\n\n[Added Associations]\ninode/directory=org.gnome.Nautilus.desktop;{New};{Old};\n",
				File.ReadAllText(UserList));
			Assert.AreEqual($"[Default Applications]\ninode/directory={New};{Old}\n", File.ReadAllText(Path.Combine(_root, "config", "kde-mimeapps.list")));
			Assert.AreEqual($"[Default Applications]\ninode/directory={New};{Old}\n", File.ReadAllText(Path.Combine(_root, "data", "applications", "mimeapps.list")));
			Assert.HasCount(2, Directory.GetFiles(Path.Combine(_root, "config")));

			var registry = new LinuxApplicationRegistry(new XdgDirectories(name => _environment.GetValueOrDefault(name)), CultureInfo.InvariantCulture, new FakeLocator("creel"));
			Assert.AreEqual(New, (await registry.GetDefaultApplicationAsync("inode/directory"))?.Id);
		}

		[TestMethod]
		public void AnotherDefaultIsNotReplaced()
		{
			Install("system", New);
			Write(UserList, "[Default Applications]\ninode/directory=org.kde.dolphin.desktop\n");
			var written = File.GetLastWriteTimeUtc(UserList);

			Run();

			Assert.AreEqual("[Default Applications]\ninode/directory=org.kde.dolphin.desktop\n", File.ReadAllText(UserList));
			Assert.AreEqual(written, File.GetLastWriteTimeUtc(UserList));
		}

		[TestMethod]
		[DataRow(false, null, false, DisplayName = "Creel has no desktop entry")]
		[DataRow(true, "", false, DisplayName = "LinuxFiles is still installed")]
		[DataRow(true, "X-Creel-Alias=true", true, DisplayName = "Only the hidden alias has the older name")]
		public void DependsOnTheInstalledEntries(bool newInstalled, string? oldEntry, bool changes)
		{
			if (newInstalled)
				Install("data", New);
			if (oldEntry is not null)
				Install("system", Old, oldEntry);
			Write(UserList, $"[Default Applications]\ninode/directory={Old}\n");

			Run();

			Assert.AreEqual(changes, File.ReadAllText(UserList).Contains(New, StringComparison.Ordinal));
		}

		[TestMethod]
		public void AFlatpakChangesTheHostOnlyWhenItTookOverTheData()
		{
			_environment["FLATPAK_ID"] = "io.github.memergamer.Creel";
			var host = Path.Combine(_root, ".config", "mimeapps.list");
			Write(host, $"[Default Applications]\ninode/directory={Old}\n");

			Run(dataMigrated: false);
			Assert.DoesNotContain(New, File.ReadAllText(host));

			Run(dataMigrated: true);
			Assert.AreEqual($"[Default Applications]\ninode/directory={New};{Old}\n", File.ReadAllText(host));
		}

		[TestMethod]
		public void ALinkedListStaysALink()
		{
			Install("system", New);
			var target = Path.Combine(_root, "dotfiles", "mimeapps.list");
			Write(target, $"[Default Applications]\ninode/directory={Old}\n");
			Directory.CreateDirectory(Path.GetDirectoryName(UserList)!);
			File.CreateSymbolicLink(UserList, target);

			Run();

			Assert.AreEqual(target, new FileInfo(UserList).LinkTarget);
			Assert.Contains(New, File.ReadAllText(target));
		}

		private void Run(bool dataMigrated = false)
			=> LegacyDesktopEntryMigration.Run(name => _environment.GetValueOrDefault(name), dataMigrated);

		private void Install(string dataDirectory, string id, string extra = "")
			=> Write(Path.Combine(_root, dataDirectory, "applications", id), $"[Desktop Entry]\nType=Application\nName=Creel\nExec=creel %U\nMimeType=inode/directory;\n{extra}\n");

		private static void Write(string path, string content)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllText(path, content);
		}
	}
}
