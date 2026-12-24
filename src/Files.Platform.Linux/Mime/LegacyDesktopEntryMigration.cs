// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Files.Platform.Posix.Mime;

#pragma warning disable CA1416 // This assembly only runs on Linux; the Unix file mode APIs are fine.

namespace Files.Platform.Linux.Mime
{
	/// <summary>
	/// Keeps the app the default file manager after its rename: wherever the user's mimeapps.list files name the desktop entry of LinuxFiles,
	/// the entry of Creel is put in front of it. The older entry stays, so going back to the older version works too.
	/// </summary>
	public static class LegacyDesktopEntryMigration
	{
		/// <summary>The desktop entry of the app.</summary>
		public const string DesktopId = "io.github.memergamer.Creel.desktop";

		/// <summary>The desktop entry of the app while it was called LinuxFiles.</summary>
		public const string LegacyDesktopId = "io.github.memergamer.LinuxFiles.desktop";

		// Set in the hidden entry the packages install under the older name, which starts Creel.
		private const string AliasKey = "X-Creel-Alias=true";

		/// <summary>
		/// Updates the current user's files. Does nothing while the entry of Creel is not installed or LinuxFiles itself still is.
		/// Inside a Flatpak the installed entries cannot be seen, so <paramref name="dataMigrated"/> (this start took over the data of the older app)
		/// decides instead. Never throws for I/O errors.
		/// </summary>
		public static void Run(bool dataMigrated)
			=> Run(Environment.GetEnvironmentVariable, dataMigrated);

		/// <summary>
		/// Does the work of <see cref="Run(bool)"/> with injected environment access.
		/// </summary>
		public static void Run(Func<string, string?> getEnvironmentVariable, bool dataMigrated)
		{
			var xdg = new XdgDirectories(getEnvironmentVariable);
			if (getEnvironmentVariable("FLATPAK_ID") is { Length: > 0 })
			{
				if (!dataMigrated)
					return;

				// The sandbox has its own XDG folders; the desktop reads those of the host.
				xdg = new XdgDirectories(name => name switch
				{
					"XDG_CONFIG_HOME" => getEnvironmentVariable("HOST_XDG_CONFIG_HOME"),
					"XDG_DATA_HOME" => getEnvironmentVariable("HOST_XDG_DATA_HOME"),
					_ => getEnvironmentVariable(name),
				});
			}
			else if (FindEntry(xdg, DesktopId) is null || (FindEntry(xdg, LegacyDesktopId) is { } legacy && !IsAlias(legacy)))
			{
				return;
			}

			var names = xdg.CurrentDesktops.Select(desktop => $"{desktop}-mimeapps.list").Append("mimeapps.list").ToArray();
			foreach (var path in names.Select(name => Path.Combine(xdg.ConfigHome, name))
				.Concat(names.Select(name => Path.Combine(xdg.DataHome, "applications", name))))
			{
				try
				{
					Update(path);
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
					Console.Error.WriteLine($"[Files] '{path}' could not be updated to the new name of the app: {ex.Message}");
				}
			}
		}

		/// <summary>
		/// Puts <see cref="DesktopId"/> in front of <see cref="LegacyDesktopId"/> in every association that has only the older one.
		/// Returns null when there is nothing to change.
		/// </summary>
		internal static List<string>? AddNewId(IReadOnlyList<string> lines)
		{
			List<string>? result = null;
			for (var i = 0; i < lines.Count; i++)
			{
				var line = lines[i];
				var separator = line.IndexOf('=');
				if (separator <= 0 || line.TrimStart() is ['#' or '[', ..])
					continue;

				var ids = line[(separator + 1)..].Split(';').ToList();
				var position = ids.FindIndex(id => id.Trim() == LegacyDesktopId);
				if (position < 0 || ids.Exists(id => id.Trim() == DesktopId))
					continue;

				ids.Insert(position, DesktopId);
				result ??= [.. lines];
				result[i] = line[..(separator + 1)] + string.Join(';', ids);
			}

			return result;
		}

		private static void Update(string path)
		{
			if (!File.Exists(path) || AddNewId(File.ReadAllLines(path)) is not { } lines)
				return;

			// Dotfile managers link this file; replace the file behind the link and not the link.
			var target = File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
			var temporary = $"{target}.{Guid.NewGuid():N}.tmp";
			try
			{
				File.WriteAllLines(temporary, lines);
				File.SetUnixFileMode(temporary, File.GetUnixFileMode(target));
				File.Move(temporary, target, overwrite: true);
			}
			finally
			{
				File.Delete(temporary);
			}
		}

		private static string? FindEntry(XdgDirectories xdg, string desktopId)
			=> xdg.AllDataDirs.Select(directory => Path.Combine(directory, "applications", desktopId)).FirstOrDefault(File.Exists);

		private static bool IsAlias(string path)
		{
			try
			{
				return File.ReadLines(path).Any(line => line.Trim() == AliasKey);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				return false;
			}
		}
	}
}
