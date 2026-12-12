// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Files.App.Storage
{
	/// <summary>
	/// Cleans embedded FTP user info from persisted paths, histories and serialized session tab entries.
	/// </summary>
	public static class FtpPersistedPathScrubber
	{
		private static readonly string[] PanePathKeys = ["LeftPaneNavPathParam", "RightPaneNavPathParam"];
		private static readonly string[] PaneSelectKeys = ["LeftPaneSelectItemParam", "RightPaneSelectItemParam"];

		/// <summary>
		/// Returns <see langword="true"/> when <paramref name="text"/> might hold an FTP address with user info.
		/// Used as a cheap pre-filter before parsing JSON or URLs.
		/// </summary>
		public static bool MayContainFtpCredential(string? text)
		{
			if (string.IsNullOrEmpty(text) || !text.Contains('@'))
				return false;

			return text.Contains("ftp://", StringComparison.OrdinalIgnoreCase) ||
				text.Contains("ftps://", StringComparison.OrdinalIgnoreCase) ||
				text.Contains("ftpes://", StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>
		/// Scrubs embedded user info from a persisted path or address.
		/// Returns <see langword="false"/> when the value is an FTP address whose user info cannot be separated safely.
		/// </summary>
		public static bool TryScrubPath(string? path, out string? scrubbed)
		{
			if (!MayContainFtpCredential(path))
			{
				scrubbed = path;
				return true;
			}

			scrubbed = FtpManager.ScrubUrlCredential(path);
			return scrubbed is not null;
		}

		/// <summary>
		/// Scrubs a list of persisted paths in place, dropping any entry whose FTP user info cannot be separated safely.
		/// Returns <see langword="true"/> if the list was modified.
		/// </summary>
		public static bool ScrubPathList(List<string> paths)
		{
			if (paths.Count == 0)
				return false;

			var changed = false;
			for (var i = 0; i < paths.Count; i++)
			{
				var item = paths[i];
				if (!TryScrubPath(item, out var scrubbed))
				{
					paths.RemoveAt(i--);
					changed = true;
				}
				else if (!string.Equals(scrubbed, item, StringComparison.Ordinal))
				{
					paths[i] = scrubbed!;
					changed = true;
				}
			}

			return changed;
		}

		/// <summary>
		/// Scrubs a serialized <c>TabBarItemParameter</c> entry.
		/// Returns <see langword="false"/> when the entry holds an FTP address whose user info cannot be separated safely.
		/// </summary>
		public static bool TryScrubSessionTabEntry(string? rawEntry, out string? scrubbedEntry)
		{
			if (!MayContainFtpCredential(rawEntry))
			{
				scrubbedEntry = rawEntry;
				return true;
			}

			JsonNode? node;
			try
			{
				node = JsonNode.Parse(rawEntry!);
			}
			catch (JsonException)
			{
				if (FtpUrl.IsFtpScheme(rawEntry!.TrimStart()))
					return TryScrubPath(rawEntry, out scrubbedEntry);

				// Malformed entry that contains both an FTP scheme and '@': drop rather than leave potential credentials on disk.
				scrubbedEntry = null;
				return false;
			}

			if (node is JsonValue stringValue && stringValue.TryGetValue<string>(out var directString))
			{
				if (!TryScrubPath(directString, out var scrubbedDirect))
				{
					scrubbedEntry = null;
					return false;
				}

				scrubbedEntry = string.Equals(scrubbedDirect, directString, StringComparison.Ordinal)
					? rawEntry
					: JsonValue.Create(scrubbedDirect)!.ToJsonString();
				return true;
			}

			if (node is not JsonObject root)
			{
				scrubbedEntry = rawEntry;
				return true;
			}

			var changed = false;
			var navParam = root["NavigationParameter"];
			if (navParam is JsonValue navValue && navValue.TryGetValue<string>(out var navPath))
			{
				if (!TryScrubPath(navPath, out var scrubbedPath))
				{
					scrubbedEntry = null;
					return false;
				}

				if (!string.Equals(scrubbedPath, navPath, StringComparison.Ordinal))
				{
					root["NavigationParameter"] = scrubbedPath;
					changed = true;
				}
			}
			else if (navParam is JsonObject paneObj)
			{
				foreach (var key in PanePathKeys)
				{
					if (paneObj[key] is JsonValue pathValue && pathValue.TryGetValue<string>(out var panePath))
					{
						if (!TryScrubPath(panePath, out var scrubbedPanePath))
						{
							scrubbedEntry = null;
							return false;
						}

						if (!string.Equals(scrubbedPanePath, panePath, StringComparison.Ordinal))
						{
							paneObj[key] = scrubbedPanePath;
							changed = true;
						}
					}
				}

				foreach (var key in PaneSelectKeys)
				{
					if (paneObj[key] is JsonValue selectValue && selectValue.TryGetValue<string>(out var selectItem))
					{
						if (!TryScrubPath(selectItem, out var scrubbedSelect))
						{
							paneObj[key] = null;
							changed = true;
						}
						else if (!string.Equals(scrubbedSelect, selectItem, StringComparison.Ordinal))
						{
							paneObj[key] = scrubbedSelect;
							changed = true;
						}
					}
				}
			}

			scrubbedEntry = changed ? root.ToJsonString() : rawEntry;
			return true;
		}

		/// <summary>
		/// Scrubs a list of serialized session tab entries in place, dropping unsafe entries.
		/// Returns <see langword="true"/> if the list was modified.
		/// </summary>
		public static bool ScrubSessionTabList(List<string> entries)
		{
			if (entries.Count == 0)
				return false;

			var changed = false;
			for (var i = 0; i < entries.Count; i++)
			{
				var item = entries[i];
				if (!TryScrubSessionTabEntry(item, out var scrubbed))
				{
					entries.RemoveAt(i--);
					changed = true;
				}
				else if (!string.Equals(scrubbed, item, StringComparison.Ordinal))
				{
					entries[i] = scrubbed!;
					changed = true;
				}
			}

			return changed;
		}
	}
}
