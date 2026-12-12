// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Storage;
using Files.App.Utils.Serialization.Implementation;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Files.App.Utils.Serialization
{
	/// <summary>
	/// Scrubs stored FTP addresses with embedded user info from persisted settings on load/import.
	/// </summary>
	internal static class FtpSettingsScrubber
	{
		private static readonly string[] PathListKeys =
		[
			"PathHistoryList",
			"TabsOnStartupList",
			"PreviousSearchQueriesList",
			"PreviousArchiveExtractionLocations",
		];

		private static readonly string[] SessionTabListKeys =
		[
			"LastSessionTabList",
			"LastCrashedTabList",
		];

		private static readonly string[] PathStringKeys =
		[
			"OpenSpecificPageOnStartupPath",
			"AppThemeBackgroundImageSource",
		];

		public static bool ScrubUserSettings(IJsonSettingsDatabase? database)
		{
			if (database is null)
				return false;

			var data = database is DefaultJsonSettingsDatabase defaultDb
				? defaultDb.GetSettingsSnapshot()
				: database.ExportSettings();

			if (data.Count == 0)
				return false;

			var anyChanged = false;

			foreach (var key in PathStringKeys)
			{
				if (!data.TryGetValue(key, out var element) || element.ValueKind != JsonValueKind.String)
					continue;

				var value = element.GetString();
				if (!FtpPersistedPathScrubber.MayContainFtpCredential(value))
					continue;

				var next = FtpPersistedPathScrubber.TryScrubPath(value, out var scrubbed)
					? (scrubbed ?? string.Empty)
					: string.Empty;
				if (!string.Equals(next, value, StringComparison.Ordinal))
					anyChanged |= database.SetValue(key, next);
			}

			foreach (var key in PathListKeys)
			{
				if (data.TryGetValue(key, out var element))
					anyChanged |= ScrubArrayKey(database, key, element, isSessionTabList: false);
			}

			foreach (var key in SessionTabListKeys)
			{
				if (data.TryGetValue(key, out var element))
					anyChanged |= ScrubArrayKey(database, key, element, isSessionTabList: true);
			}

			return anyChanged;
		}

		private static bool ScrubArrayKey(IJsonSettingsDatabase database, string key, JsonElement element, bool isSessionTabList)
		{
			if (element.ValueKind != JsonValueKind.Array)
				return false;

			var mayContainCredential = false;
			var allStrings = true;
			foreach (var item in element.EnumerateArray())
			{
				if (item.ValueKind != JsonValueKind.String)
				{
					allStrings = false;
					continue;
				}

				if (!mayContainCredential && FtpPersistedPathScrubber.MayContainFtpCredential(item.GetString()))
					mayContainCredential = true;
			}

			if (!mayContainCredential)
				return false;

			if (allStrings)
			{
				var list = new List<string>(element.GetArrayLength());
				foreach (var item in element.EnumerateArray())
					list.Add(item.GetString()!);

				var modified = isSessionTabList
					? FtpPersistedPathScrubber.ScrubSessionTabList(list)
					: FtpPersistedPathScrubber.ScrubPathList(list);

				return modified && database.SetValue(key, list);
			}

			// Preserve non-string elements if a settings array has mixed/malformed entries.
			var array = new JsonArray();
			var mixedModified = false;
			foreach (var item in element.EnumerateArray())
			{
				if (item.ValueKind != JsonValueKind.String)
				{
					array.Add(JsonNode.Parse(item.GetRawText()));
					continue;
				}

				var value = item.GetString();
				string? scrubbed;
				var keep = isSessionTabList
					? FtpPersistedPathScrubber.TryScrubSessionTabEntry(value, out scrubbed)
					: FtpPersistedPathScrubber.TryScrubPath(value, out scrubbed);

				if (!keep)
				{
					mixedModified = true;
					continue;
				}

				if (!string.Equals(scrubbed, value, StringComparison.Ordinal))
					mixedModified = true;

				array.Add(scrubbed);
			}

			if (!mixedModified)
				return false;

			using var doc = JsonDocument.Parse(array.ToJsonString());
			return database.SetValue(key, doc.RootElement.Clone());
		}
	}
}
