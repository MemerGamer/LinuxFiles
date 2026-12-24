// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Frozen;

namespace Files.App.Helpers
{
	/// <summary>
	/// Puts the name of this app into the localized strings that name it. The strings come from upstream Files in about 50 languages and say
	/// "Files"; changing them here keeps the string files identical to upstream, so its translations and fixes still merge.
	/// </summary>
	internal static class AppBranding
	{
		/// <summary>The name of the app.</summary>
		public const string Name = "Creel";

		private const string UpstreamName = "Files";

		// Only strings where "Files" is the app. "Files & folders", "Image Files" and the like must not be listed here.
		private static readonly FrozenSet<string> brandedKeys = FrozenSet.ToFrozenSet(
		[
			"BackgroundRunningNotificationBody",
			"BackgroundRunningNotificationHeader",
			"CannotInitializeGitRepo",
			"CannotReachGitHubError",
			"DesktopColourFiles",
			"DesktopColourSourceDescription",
			"ExceptionNotificationBody",
			"FilesRunningAsAdmin",
			"FilesRunningAsAdminContent",
			"OpenOnStartupDisabled",
			"OpenTabInExistingInstance",
			"RecycleBinAccessMessage",
			"SettingsDesktopDefaultFileManager",
			"SettingsDesktopDefaultFileManagerDescription",
			"SettingsOpenInLogin",
			"SettingsSetAsDefaultFileManager",
			"SettingsSetAsOpenDialog",
			"ShowSystemTrayIcon",
			"UpdateFiles",
			"WelcomeDialogTitle",
		], StringComparer.Ordinal);

		/// <summary>
		/// Returns <paramref name="value"/>, the localized string of <paramref name="key"/>, with the name of this app.
		/// </summary>
		public static string Apply(string key, string value)
			=> brandedKeys.Contains(key) ? value.Replace(UpstreamName, Name, StringComparison.Ordinal) : value;
	}
}
