// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Files.App.Storage.Archives
{
	/// <summary>
	/// Per-archive cache of zip filename encodings, keyed by container path and validated with a file stamp.
	/// User-chosen encodings take precedence over auto-detected encodings.
	/// </summary>
	public static class ArchiveEncodingCache
	{
		private readonly record struct FileStamp(long Length, long LastWriteTimeUtcTicks)
		{
			public static bool TryCapture(string path, out FileStamp stamp)
			{
				try
				{
					var info = new FileInfo(path);
					if (info.Exists)
					{
						stamp = new FileStamp(info.Length, info.LastWriteTimeUtc.Ticks);
						return true;
					}
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
				{
				}

				stamp = default;
				return false;
			}
		}

		private sealed record CachedEntry(FileStamp Stamp, Encoding? Encoding, bool IsUserChosen, bool IsUndetermined);

		private static readonly ConcurrentDictionary<string, CachedEntry> Entries = new(StringComparer.Ordinal);

		/// <summary>
		/// Host-supplied detector for raw legacy zip entry name bytes.
		/// </summary>
		public static Func<byte[], Encoding?>? DefaultDetector { get; set; }

		/// <summary>
		/// Looks up a cached encoding for <paramref name="containerPath"/> when its file stamp matches.
		/// </summary>
		public static bool TryGetForContext(string containerPath, out Encoding? encoding, out bool isUserChosen)
		{
			if (TryGetValidEntry(containerPath, out var entry))
			{
				encoding = entry.Encoding;
				isUserChosen = entry.IsUserChosen;
				return true;
			}

			encoding = null;
			isUserChosen = false;
			return false;
		}

		/// <summary>
		/// Looks up an active encoding for UI state (returns true when user-chosen or when legacy non-UTF-8 entries were found).
		/// </summary>
		public static bool TryGetForContainerPath(string containerPath, out Encoding? encoding)
		{
			if (TryGetValidEntry(containerPath, out var entry) && (entry.IsUserChosen || entry.IsUndetermined))
			{
				encoding = entry.Encoding;
				return true;
			}

			encoding = null;
			return false;
		}

		/// <summary>
		/// Records an explicit user-chosen encoding (including <see langword="null"/> for Default) for the current archive stamp.
		/// </summary>
		public static void SetUserEncoding(string containerPath, Encoding? encoding)
		{
			if (!FileStamp.TryCapture(containerPath, out var stamp))
				return;

			Entries[containerPath] = new CachedEntry(stamp, encoding, IsUserChosen: true, IsUndetermined: true);
		}

		/// <summary>
		/// Records an auto-detection result unless the user has already chosen an encoding for the same file stamp.
		/// </summary>
		public static void SetDetectedEncoding(string containerPath, Encoding? encoding, bool isUndetermined)
		{
			if (!FileStamp.TryCapture(containerPath, out var stamp))
				return;

			Entries.AddOrUpdate(
				containerPath,
				_ => new CachedEntry(stamp, encoding, IsUserChosen: false, isUndetermined),
				(_, existing) => existing.Stamp == stamp && existing.IsUserChosen
					? existing
					: new CachedEntry(stamp, encoding, IsUserChosen: false, isUndetermined));
		}

		public static void Invalidate(string containerPath)
			=> Entries.TryRemove(containerPath, out _);

		public static void Clear()
			=> Entries.Clear();

		private static bool TryGetValidEntry(string containerPath, out CachedEntry entry)
		{
			entry = default!;
			if (string.IsNullOrEmpty(containerPath) || !FileStamp.TryCapture(containerPath, out var stamp))
			{
				if (!string.IsNullOrEmpty(containerPath))
					Entries.TryRemove(containerPath, out _);
				return false;
			}

			if (!Entries.TryGetValue(containerPath, out var existing))
				return false;

			if (existing.Stamp != stamp)
			{
				Entries.TryRemove(new KeyValuePair<string, CachedEntry>(containerPath, existing));
				return false;
			}

			entry = existing;
			return true;
		}
	}
}
