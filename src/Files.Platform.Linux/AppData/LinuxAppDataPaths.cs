// Copyright (c) Files Community
// Licensed under the MIT License.

using System.IO;
using System;
using Files.Platform.Abstractions;
using Files.Platform.Posix.AppData;

namespace Files.Platform.Linux
{
	/// <summary>
	/// Resolves app directories following the XDG Base Directory specification.
	/// </summary>
	public sealed class LinuxAppDataPaths : IAppDataPaths
	{
		/// <summary>
		/// The folder name used under each XDG base directory.
		/// </summary>
		public const string AppFolderName = "creel";

		// The app was called LinuxFiles before: its own files were in "files" and those of Uno's ApplicationData in "Files".
		private const string LegacyAppFolderName = "files";
		private const string LegacyPackageFolderName = "Files";
		private const string LegacyFlatpakId = "io.github.memergamer.LinuxFiles";

		/// <summary>
		/// Names an absolute directory that replaces the settings base directory (<c>$XDG_CONFIG_HOME/creel</c>). The file chooser picker
		/// process uses it to work on a throwaway copy of the settings, so it never changes the settings of the normal app.
		/// </summary>
		public const string ConfigDirectoryVariable = "FILES_CONFIG_DIRECTORY";

		private const string SettingsFolderName = "settings";

		/// <summary>
		/// Initializes a new instance using the process environment.
		/// </summary>
		public LinuxAppDataPaths()
			: this(Environment.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
		{
		}

		/// <summary>
		/// Initializes a new instance with injected environment access.
		/// </summary>
		public LinuxAppDataPaths(Func<string, string?> getEnvironmentVariable, string home)
		{
			var locations = new Locations(getEnvironmentVariable, home);
			ConfigDirectory = GetConfigOverride(getEnvironmentVariable) ?? LegacyAppDataMigration.Resolve(locations.Config, locations.LegacyConfig);
			DataDirectory = LegacyAppDataMigration.Resolve(locations.Data, locations.LegacyData);
			PackageDataDirectory = LegacyAppDataMigration.Resolve(locations.Data, locations.LegacyPackageData);
			CacheDirectory = Path.Combine(XdgBase(getEnvironmentVariable, "XDG_CACHE_HOME", home, ".cache"), AppFolderName);
			StateDirectory = LegacyAppDataMigration.Resolve(locations.State, locations.LegacyState);
			LogDirectory = Path.Combine(StateDirectory, "logs");

			var tmp = getEnvironmentVariable("TMPDIR");
			TempDirectory = !string.IsNullOrEmpty(tmp) && Path.IsPathRooted(tmp) ? tmp : "/tmp";

			SettingsDirectory = Path.Combine(ConfigDirectory, SettingsFolderName);
			UserSettingsFilePath = Path.Combine(SettingsDirectory, "user_settings.json");
			FileTagsSettingsFilePath = Path.Combine(SettingsDirectory, "filetags.json");
			LocalSettingsFilePath = Path.Combine(ConfigDirectory, "local_settings.json");
		}

		/// <summary>
		/// Copies the settings, data and state of LinuxFiles, the earlier name of the app, to the folders of the current name. Call it before
		/// anything reads them. The older folders stay as a backup, and stay in use when the copy fails. Returns true when something was copied.
		/// </summary>
		public static bool MigrateLegacyFolders()
			=> MigrateLegacyFolders(Environment.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

		/// <summary>
		/// Does the work of <see cref="MigrateLegacyFolders()"/> with injected environment access.
		/// </summary>
		public static bool MigrateLegacyFolders(Func<string, string?> getEnvironmentVariable, string home)
		{
			var locations = new Locations(getEnvironmentVariable, home);
			var migrated = false;

			// A process with its own settings folder (the file chooser window) works on a copy its parent already made.
			if (GetConfigOverride(getEnvironmentVariable) is null)
				migrated |= LegacyAppDataMigration.Migrate(locations.Config, locations.LegacyConfig) is LegacyAppDataMigrationResult.Migrated;

			migrated |= LegacyAppDataMigration.Migrate(locations.Data, locations.LegacyData, locations.LegacyPackageData) is LegacyAppDataMigrationResult.Migrated;
			migrated |= LegacyAppDataMigration.Migrate(locations.State, locations.LegacyState) is LegacyAppDataMigrationResult.Migrated;
			return migrated;
		}

		/// <inheritdoc/>
		public string ConfigDirectory { get; }

		/// <inheritdoc/>
		public string DataDirectory { get; }

		/// <summary>
		/// Gets the root of Uno's <c>ApplicationData</c> folders (<c>LocalState</c>, <c>Settings</c>...). The same as <see cref="DataDirectory"/>,
		/// except while a failed migration keeps the app on the older folders.
		/// </summary>
		public string PackageDataDirectory { get; }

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

		private static string? GetConfigOverride(Func<string, string?> getEnvironmentVariable)
			=> getEnvironmentVariable(ConfigDirectoryVariable) is { Length: > 0 } value && Path.IsPathRooted(value) ? value : null;

		private static string XdgBase(Func<string, string?> getEnv, string variable, string home, string relativeDefault)
		{
			// The spec requires ignoring relative values.
			var value = getEnv(variable);
			return !string.IsNullOrEmpty(value) && Path.IsPathRooted(value)
				? value
				: Path.Combine(home, relativeDefault);
		}

		/// <summary>
		/// The current folders and the ones earlier versions used.
		/// </summary>
		private readonly struct Locations
		{
			public Locations(Func<string, string?> getEnvironmentVariable, string home)
			{
				var config = XdgBase(getEnvironmentVariable, "XDG_CONFIG_HOME", home, ".config");
				var data = XdgBase(getEnvironmentVariable, "XDG_DATA_HOME", home, ".local/share");
				var state = XdgBase(getEnvironmentVariable, "XDG_STATE_HOME", home, ".local/state");
				Config = Path.Combine(config, AppFolderName);
				Data = Path.Combine(data, AppFolderName);
				State = Path.Combine(state, AppFolderName);

				// Inside a Flatpak the XDG folders belong to the app id, so the older ones are in the folder of the older id.
				if (getEnvironmentVariable("FLATPAK_ID") is { Length: > 0 })
				{
					var sandbox = Path.Combine(home, ".var", "app", LegacyFlatpakId);
					config = Path.Combine(sandbox, "config");
					data = Path.Combine(sandbox, "data");
					state = Path.Combine(sandbox, ".local", "state");
				}

				LegacyConfig = Path.Combine(config, LegacyAppFolderName);
				LegacyData = Path.Combine(data, LegacyAppFolderName);
				LegacyPackageData = Path.Combine(data, LegacyPackageFolderName);
				LegacyState = Path.Combine(state, LegacyAppFolderName);
			}

			public string Config { get; }

			public string Data { get; }

			public string State { get; }

			public string LegacyConfig { get; }

			public string LegacyData { get; }

			public string LegacyPackageData { get; }

			public string LegacyState { get; }
		}
	}
}
