// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Files.Platform.Linux.FileChooser
{
	/// <summary>Converts between local paths and the <c>file://</c> URIs of the portal.</summary>
	public static class PortalUri
	{
		/// <summary>Builds the <c>file://</c> URI of an absolute path. Returns false when the path is not an absolute, clean path.</summary>
		public static bool TryFromPath(string? path, out string uri)
		{
			uri = string.Empty;
			if (!PortalRequestSafety.TryNormalizeAbsolutePath(path, out var normalized))
				return false;

			var builder = new StringBuilder("file://", normalized.Length + 16);
			foreach (var segment in normalized.Split('/'))
			{
				if (segment.Length == 0)
					continue;
				builder.Append('/').Append(Uri.EscapeDataString(segment));
			}

			if (builder.Length == "file://".Length)
				builder.Append('/');

			uri = builder.ToString();
			return uri.Length <= PortalRequestSafety.MaxPathBytes * 3;
		}

		/// <summary>
		/// Reads a <c>file://</c> URI (no authority, or <c>localhost</c>) into an absolute normalized path. Everything else is rejected.
		/// </summary>
		public static bool TryToPath(string? uri, out string path)
		{
			path = string.Empty;
			if (uri is null || uri.Length > PortalRequestSafety.MaxPathBytes * 3 || !PortalFileChooserService.TryGetLocalPath(uri, out var raw))
				return false;

			return PortalRequestSafety.TryNormalizeAbsolutePath(raw, out path);
		}
	}

	/// <summary>
	/// Checks what a picker process reports against the request it was started for, and builds the answer for the portal.
	/// The child is our own code, but a crash or a bug must never turn into a wrong answer for the calling app.
	/// </summary>
	public static class PortalChooserResultBuilder
	{
		/// <summary>
		/// Validates <paramref name="report"/>. Returns <see cref="PortalChooserResult.WithoutResults"/>(2) for anything inconsistent.
		/// </summary>
		public static PortalChooserResult Build(PortalChooserRequest request, PortalPickerReport? report, Func<string, bool>? exists = null)
		{
			if (report is null)
				return PortalChooserResult.WithoutResults(PortalRequestSafety.OtherResponse);

			if (report.Response == PortalRequestSafety.CancelledResponse)
				return PortalChooserResult.WithoutResults(PortalRequestSafety.CancelledResponse);

			if (report.Response != PortalRequestSafety.SuccessResponse || report.Uris is null || report.Uris.Count == 0)
				return PortalChooserResult.WithoutResults(PortalRequestSafety.OtherResponse);

			var maxUris = request.Kind == PortalChooserKind.OpenFile && request.Multiple ? PortalChooserRequestParser.MaxFiles : 1;
			if (report.Uris.Count > maxUris)
				return PortalChooserResult.WithoutResults(PortalRequestSafety.OtherResponse);

			var paths = new List<string>(report.Uris.Count);
			foreach (var uri in report.Uris)
			{
				if (!PortalUri.TryToPath(uri, out var path))
					return PortalChooserResult.WithoutResults(PortalRequestSafety.OtherResponse);
				paths.Add(path);
			}

			var uris = new List<string>();
			if (request.Kind == PortalChooserKind.SaveFiles)
			{
				// The picker chose a folder; the names come from the caller and are made unique here.
				var folder = paths[0];
				exists ??= static p => File.Exists(p) || Directory.Exists(p) || (new FileInfo(p).LinkTarget is not null);
				var taken = new HashSet<string>(StringComparer.Ordinal);
				foreach (var name in request.Files)
				{
					var unique = MakeUnique(folder, name, exists, taken);
					if (!PortalUri.TryFromPath(Path.Combine(folder, unique), out var fileUri))
						return PortalChooserResult.WithoutResults(PortalRequestSafety.OtherResponse);
					uris.Add(fileUri);
				}
			}
			else
			{
				foreach (var path in paths)
				{
					if (!PortalUri.TryFromPath(path, out var uri))
						return PortalChooserResult.WithoutResults(PortalRequestSafety.OtherResponse);
					uris.Add(uri);
				}
			}

			PortalFilter? filter = null;
			if (report.FilterIndex >= 0 && report.FilterIndex < request.Filters.Count)
				filter = request.Filters[report.FilterIndex];

			var answers = new List<PortalChoiceAnswer>();
			foreach (var choice in request.Choices)
			{
				var answer = report.Choices?.FirstOrDefault(a => a.Id == choice.Id);
				var value = choice.Initial;
				if (answer is not null)
				{
					if (choice.IsBoolean ? answer.Value is "true" or "false" : choice.Options.Any(o => o.Id == answer.Value))
						value = answer.Value;
				}

				answers.Add(new PortalChoiceAnswer(choice.Id, value));
			}

			return new PortalChooserResult(PortalRequestSafety.SuccessResponse, uris, filter, answers, request.Kind == PortalChooserKind.OpenFile && request.Writable);
		}

		/// <summary>Returns <paramref name="name"/>, or <c>name (2).ext</c>, <c>name (3).ext</c>… when it exists or was already given out.</summary>
		public static string MakeUnique(string folder, string name, Func<string, bool> exists, ISet<string> taken)
		{
			var candidate = name;
			var extension = Path.GetExtension(name);
			var stem = name[..^extension.Length];
			if (stem.Length == 0)
			{
				// ".bashrc" is a name without an extension.
				stem = name;
				extension = string.Empty;
			}

			for (var i = 2; taken.Contains(candidate) || exists(Path.Combine(folder, candidate)); i++)
			{
				candidate = $"{stem} ({i}){extension}";
				if (i > 10_000)
					break;
			}

			taken.Add(candidate);
			return candidate;
		}
	}
}
