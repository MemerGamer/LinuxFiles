// Copyright (c) Files Community
// Licensed under the MIT License.

using System;

namespace Files.App.Utils.Storage
{
	/// <summary>
	/// Converts file timestamps (UTC) to local <see cref="DateTimeOffset"/> values for folder listings.
	/// </summary>
	/// <remarks>
	/// <c>(DateTimeOffset)utc.ToLocalTime()</c> looks the local zone's offset up twice per timestamp: once in
	/// <see cref="DateTime.ToLocalTime"/> and again in the implicit <see cref="DateTimeOffset"/> conversion. A listing's
	/// timestamps cluster, so the offset is kept per thread for the 15-minute UTC span it was computed for, and only when
	/// the offset at both ends of that span is the same. Spans that contain an offset change, offsets with seconds
	/// (historical local mean time), and dates near the range limits that <see cref="DateTime.ToLocalTime"/> clamps all
	/// take the original conversion.
	/// </remarks>
	internal static class LocalDateTimeConverter
	{
		private const long SpanTicks = TimeSpan.TicksPerMinute * 15;

		[ThreadStatic]
		private static TimeZoneInfo? t_zone;

		[ThreadStatic]
		private static long t_span;

		[ThreadStatic]
		private static TimeSpan t_offset;

		/// <summary>
		/// Returns the same value as <c>(DateTimeOffset)utc.ToLocalTime()</c>.
		/// </summary>
		public static DateTimeOffset ToLocalDateTimeOffset(DateTime utc)
		{
			// ToLocalTime returns a Local value unchanged and treats Unspecified as UTC, like the cached path below
			if (utc.Kind == DateTimeKind.Local)
				return utc;

			return TryConvert(utc, TimeZoneInfo.Local, out var result) ? result : utc.ToLocalTime();
		}

		/// <summary>
		/// Converts <paramref name="utc"/> into <paramref name="zone"/> through the per-thread offset cache. Returns false
		/// when the caller must take the exact conversion instead.
		/// </summary>
		internal static bool TryConvert(DateTime utc, TimeZoneInfo zone, out DateTimeOffset result)
		{
			var span = utc.Ticks / SpanTicks;
			if (!ReferenceEquals(zone, t_zone) || span != t_span)
			{
				var start = span * SpanTicks;
				var end = start + SpanTicks - 1;
				if (start < TimeSpan.TicksPerDay || end > DateTime.MaxValue.Ticks - TimeSpan.TicksPerDay)
				{
					result = default;
					return false;
				}

				var offset = zone.GetUtcOffset(new DateTime(start, DateTimeKind.Utc));
				if (offset.Ticks % TimeSpan.TicksPerMinute != 0 || offset != zone.GetUtcOffset(new DateTime(end, DateTimeKind.Utc)))
				{
					result = default;
					return false;
				}

				t_zone = zone;
				t_span = span;
				t_offset = offset;
			}

			result = new DateTimeOffset(utc.Ticks + t_offset.Ticks, t_offset);
			return true;
		}
	}
}
