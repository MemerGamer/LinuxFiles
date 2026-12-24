// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Frozen;
using System.Collections.Generic;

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

		internal const string UpstreamName = "Files";

		// Only strings where "Files" is the app, in every language. "Files & folders", "Image Files" and the like must not be listed here.
		private static readonly FrozenSet<string> brandedKeys = FrozenSet.ToFrozenSet(
		[
			"About",
			"BackgroundRunningNotificationBody",
			"BackgroundRunningNotificationHeader",
			"CannotInitializeGitRepo",
			"CannotReachGitHubError",
			"DesktopColourFiles",
			"DesktopColourSourceDescription",
			"EditSettingsFile",
			"ExceptionNotificationBody",
			"FilesRunningAsAdmin",
			"FilesRunningAsAdminContent",
			"FlattenFolderDialogContent",
			"OpenOnStartupDisabled",
			"OpenTabInExistingInstance",
			"RecycleBinAccessMessage",
			"RestartNotificationText.Text",
			"ReviewFilesSubtitle",
			"SettingsDesktopDefaultFileManager",
			"SettingsDesktopDefaultFileManagerDescription",
			"SettingsOpenInLogin",
			"SettingsSetAsDefaultFileManager",
			"SettingsSetAsOpenDialog",
			"ShowSystemTrayIcon",
			"SponsorSubtitle",
			"UpdateFiles",
			"WelcomeDialogTitle",
		], StringComparer.Ordinal);

		// Some languages translated the name itself. Only strings that Linux and macOS show are listed. A text that is not found (upstream may
		// change its translations) is left as it is. ResourceKeyTests checks this list against the string files.
		internal static readonly FrozenDictionary<string, (string Text, string Replacement)[]> TranslatedNames = new Dictionary<string, (string, string)[]>
		{
			["BackgroundRunningNotificationBody"] =
			[
				("Նիշքերը", Name), // hy-AM
				("Failai", Name), // lt-LT
				("Файлы", Name), // ru-RU
				("Súbory", Name), // sk-SK
				("Filer", Name), // sv-SE
				("Файли", Name), // uk-UA
			],
			["BackgroundRunningNotificationHeader"] =
			[
				("failai", Name), // lt-LT
				("filerna", Name), // sv-SE
				("файли", Name), // uk-UA
			],
			["CannotInitializeGitRepo"] =
			[
				("للملفات", "لـ " + Name), // ar
				("Файловете", Name), // bg
				("Soubory", Name), // cs-CZ
				("فایل ها", Name), // fa-IR
				("File tidak", Name + " tidak"), // id-ID
				("Failai", Name), // lt-LT
				("Filene", Name), // nb-NO
				("Skedarët", Name), // sq-AL
				("Filer", Name), // sv-SE
				("Dosyalar", Name), // tr-TR
			],
			["CannotReachGitHubError"] =
			[
				("Els fitxers", Name), // ca
				("Los archivos", Name), // es-419
				("mga talaksan", Name), // fil-PH
				("failai", Name), // lt-LT
				("Filer", Name), // nb-NO, sv-SE
				("Pliki", Name), // pl-PL
				("Súbory", Name), // sk-SK
				("Skedarët", Name), // sq-AL
			],
			["ExceptionNotificationBody"] =
			[
				("فایل ها", Name), // fa-IR
				("फ़ाइलें", Name), // hi-IN
				("ფაილებს", Name + "-ს"), // ka
				("ឯកសារ", Name), // km-KH
				("파일 프로그램", Name), // ko-KR
				("Failai", Name), // lt-LT
				("Failiem", Name), // lv-LV
				("Skedarët", Name), // sq-AL
			],
			["FilesRunningAsAdmin"] =
			[
				("Failai", Name), // lt-LT
				("Filer", Name), // nb-NO, sv-SE
				("Súbory", Name), // sk-SK
			],
			["FilesRunningAsAdminContent"] =
			[
				("Archivos", Name), // es-419
				("Arquivos", Name), // pt-BR
			],
			["FlattenFolderDialogContent"] =
			[
				("فريق الملفات", "فريق " + Name), // ar
				("Failų komandos", Name + " komandos"), // lt-LT
				("Filteamet", Name + "-teamet"), // sv-SE
			],
			["OpenTabInExistingInstance"] =
			[
				("File", Name), // bg
				("Archivos", Name), // es-419
				("فایل‌ها", Name), // fa-IR
				("Skedarët", Name), // sq-AL
			],
			["ShowSystemTrayIcon"] =
			[
				("الملفات", Name), // ar
				("Αρχείων", Name), // el
				("failų", Name), // lt-LT
			],
			["SponsorSubtitle"] =
			[
				("τα αρχεία", "το " + Name), // el
				("فایل‌ها", Name), // fa-IR
				("failais", Name), // lt-LT
				("skedarët", Name), // sq-AL
				("filer", Name), // sv-SE
			],
		}.ToFrozenDictionary(StringComparer.Ordinal);

		/// <summary>
		/// Returns <paramref name="value"/>, the localized string of <paramref name="key"/>, with the name of this app.
		/// </summary>
		public static string Apply(string key, string value)
		{
			// XAML writes the "." of a key as "/"
			key = key.Replace('/', '.');
			if (!brandedKeys.Contains(key))
				return value;

			if (value.Contains(UpstreamName, StringComparison.Ordinal))
				return value.Replace(UpstreamName, Name, StringComparison.Ordinal);

			if (TranslatedNames.TryGetValue(key, out var names))
			{
				foreach (var (text, replacement) in names)
				{
					if (value.Contains(text, StringComparison.Ordinal))
						return value.Replace(text, replacement, StringComparison.Ordinal);
				}
			}

			return value;
		}
	}
}
