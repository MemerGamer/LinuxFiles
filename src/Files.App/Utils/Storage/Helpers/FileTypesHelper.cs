// Copyright (c) Files Community
// SPDX-License-Identifier: MPL-2.0

using Files.Platform.Abstractions.Mime;
using System.Collections.Concurrent;

namespace Files.App.Utils.Storage
{
	/// <summary>
	/// Resolves the localized type name for a file extension through the freedesktop.org
	/// shared-mime-info database (for example ".txt" produces "plain text document" in the UI language).
	/// </summary>
	public static class FileTypesHelper
	{
		// The type name is identical for every file of an extension, so cache it by extension.
		private static readonly ConcurrentDictionary<string, string> typeNameCache = new(StringComparer.OrdinalIgnoreCase);

		public static string GetLocalizedTypeName(string? extension)
		{
			if (string.IsNullOrEmpty(extension))
				return string.Empty;

			if (OperatingSystem.IsWindows())
				return string.Empty;

			return typeNameCache.GetOrAdd(extension, static ext => ResolveFromMimeDatabase(ext));
		}

		private static string ResolveFromMimeDatabase(string extension)
		{
			try
			{
				var service = Ioc.Default.GetService<IMimeTypeService>();
				if (service is null)
					return string.Empty;

				// The globs database keys on the file name, so a name carrying just the extension is enough.
				var fileName = extension.StartsWith('.') ? "file" + extension : "file." + extension;
				var mimeType = service.GetMimeTypeAsync(fileName).GetAwaiter().GetResult();
				if (string.IsNullOrEmpty(mimeType))
					return string.Empty;

				return service.GetDescriptionAsync(mimeType).GetAwaiter().GetResult() ?? string.Empty;
			}
			catch (Exception)
			{
				// Type names are cosmetic; the callers fall back to "ext File" when empty.
				return string.Empty;
			}
		}
	}
}
