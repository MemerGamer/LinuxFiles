// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;
using Files.Platform.Abstractions;
using Files.Platform.Posix.AppData;

namespace Files.Platform.MacOS
{
	/// <summary>
	/// Resolves app directories following the macOS Library layout
	/// (<c>~/Library/Application Support</c>, <c>~/Library/Caches</c>, <c>~/Library/Logs</c>).
	/// </summary>
	public sealed class MacOSAppDataPaths : IAppDataPaths
	{
		/// <summary>
		/// The folder name used under each Library directory.
		/// </summary>
		public const string AppFolderName = "Creel";

		// The app used this folder while it was called LinuxFiles.
		private const string LegacyAppFolderName = "Files";

		private const string SettingsFolderName = "Settings";

		/// <summary>
		/// Initializes a new instance using the current user and process environment.
		/// </summary>
		public MacOSAppDataPaths()
			: this(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Path.GetTempPath())
		{
		}

		/// <summary>
		/// Initializes a new instance with an explicit home and temp directory.
		/// </summary>
		public MacOSAppDataPaths(string home, string tempDirectory)
		{
			var library = Path.Combine(home, "Library");
			var appSupport = LegacyAppDataMigration.Resolve(GetAppSupport(home, AppFolderName), GetAppSupport(home, LegacyAppFolderName));

			ConfigDirectory = appSupport;
			DataDirectory = appSupport;
			StateDirectory = appSupport;
			CacheDirectory = Path.Combine(library, "Caches", AppFolderName);
			LogDirectory = Path.Combine(library, "Logs", AppFolderName);
			TempDirectory = tempDirectory;

			SettingsDirectory = Path.Combine(appSupport, SettingsFolderName);
			UserSettingsFilePath = Path.Combine(SettingsDirectory, "user_settings.json");
			FileTagsSettingsFilePath = Path.Combine(SettingsDirectory, "filetags.json");
			LocalSettingsFilePath = Path.Combine(appSupport, "local_settings.json");
		}

		/// <summary>
		/// Copies the settings and data the app kept under its earlier name to the current folder. Call it before anything reads them.
		/// The older folder stays as a backup, and stays in use when the copy fails.
		/// </summary>
		public static bool MigrateLegacyFolders()
			=> MigrateLegacyFolders(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

		/// <summary>
		/// Does the work of <see cref="MigrateLegacyFolders()"/> below <paramref name="home"/>.
		/// </summary>
		public static bool MigrateLegacyFolders(string home)
			=> LegacyAppDataMigration.Migrate(GetAppSupport(home, AppFolderName), GetAppSupport(home, LegacyAppFolderName)) is LegacyAppDataMigrationResult.Migrated;

		private static string GetAppSupport(string home, string folderName)
			=> Path.Combine(home, "Library", "Application Support", folderName);

		/// <inheritdoc/>
		public string ConfigDirectory { get; }

		/// <inheritdoc/>
		public string DataDirectory { get; }

		/// <inheritdoc/>
		public string CacheDirectory { get; }

		/// <inheritdoc/>
		public string StateDirectory { get; }

		/// <inheritdoc/>
		public string LogDirectory { get; }

		/// <inheritdoc/>
		public string TempDirectory { get; }

		/// <inheritdoc/>
		public string SettingsDirectory { get; }

		/// <inheritdoc/>
		public string UserSettingsFilePath { get; }

		/// <inheritdoc/>
		public string FileTagsSettingsFilePath { get; }

		/// <inheritdoc/>
		public string LocalSettingsFilePath { get; }

		/// <inheritdoc/>
		public void EnsureDirectoriesExist()
		{
			Directory.CreateDirectory(ConfigDirectory);
			Directory.CreateDirectory(DataDirectory);
			Directory.CreateDirectory(CacheDirectory);
			Directory.CreateDirectory(StateDirectory);
			Directory.CreateDirectory(LogDirectory);
			Directory.CreateDirectory(SettingsDirectory);
		}
	}
}
