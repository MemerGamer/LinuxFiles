// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Linq;

namespace Files.Platform.Abstractions.Volumes
{
	/// <summary>
	/// Finds the volume a drive entry stands for.
	/// </summary>
	public static class VolumeLookup
	{
		/// <summary>
		/// Returns the volume mounted exactly at <paramref name="path"/>, or null.
		/// Paths inside a mount don't match: a phone or a network share isn't a volume, and falling back to the mount that contains
		/// its path would rename, eject or format the system drive instead.
		/// </summary>
		public static VolumeInfo? FindByMountPoint(IEnumerable<VolumeInfo> volumes, string path)
		{
			ArgumentNullException.ThrowIfNull(volumes);
			ArgumentException.ThrowIfNullOrEmpty(path);

			var full = Trim(path);
			return volumes.FirstOrDefault(v => v.MountPoints.Any(m => string.Equals(Trim(m), full, StringComparison.Ordinal)));
		}

		private static string Trim(string path)
			=> path.TrimEnd('/') is { Length: > 0 } trimmed ? trimmed : "/";
	}
}
