// Copyright (c) Files Community
// Licensed under the MIT License.

// LocalDateTimeConverter caches a zone offset per 15-minute UTC span; every converted value must keep the instant and
// carry exactly the offset the zone has at that instant, across DST transitions, 30/45-minute zones and historical
// local mean time offsets, and the Local entry point must match (DateTimeOffset)utc.ToLocalTime().

using System;
using System.Collections.Generic;
using Files.App.Utils.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.Listing
{
	[TestClass]
	public sealed class LocalDateTimeConverterTests
	{
		private static readonly string[] ZoneIds =
		[
			"UTC",
			"Europe/Budapest",
			"Europe/Amsterdam",
			"America/New_York",
			"America/St_Johns",
			"Australia/Lord_Howe",
			"Asia/Kathmandu",
			"Pacific/Chatham",
		];

		private static readonly int[] Years = [1890, 1910, 1937, 1990, 2024, 2038];

		private static IEnumerable<DateTime> Samples()
		{
			// Every 7 minutes plus a few seconds walks across span edges and transition instants from both sides
			foreach (var year in Years)
			{
				var start = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
				var end = start.AddYears(1);
				for (var t = start; t < end; t = t.AddMinutes(7).AddSeconds(13))
					yield return t;
			}
		}

		[TestMethod]
		public void CachedOffsetMatchesTheZoneAtEveryInstant()
		{
			var tested = 0;
			foreach (var id in ZoneIds)
			{
				TimeZoneInfo zone;
				try { zone = TimeZoneInfo.FindSystemTimeZoneById(id); }
				catch (TimeZoneNotFoundException) { continue; }

				tested++;
				foreach (var utc in Samples())
				{
					if (!LocalDateTimeConverter.TryConvert(utc, zone, out var result))
						continue;

					Assert.AreEqual(utc.Ticks, result.UtcTicks, $"{id} {utc:O}: instant changed");
					Assert.AreEqual(zone.GetUtcOffset(utc), result.Offset, $"{id} {utc:O}: wrong offset");
				}
			}

			Assert.IsTrue(tested > 1, "No time zones were available to test");
		}

		[TestMethod]
		public void LocalConversionMatchesToLocalTime()
		{
			foreach (var utc in Samples())
			{
				DateTimeOffset expected = utc.ToLocalTime();
				var actual = LocalDateTimeConverter.ToLocalDateTimeOffset(utc);
				Assert.AreEqual(expected.UtcTicks, actual.UtcTicks, utc.ToString("O"));
				Assert.AreEqual(expected.Offset, actual.Offset, utc.ToString("O"));
			}
		}

		[TestMethod]
		public void EdgeValuesMatchToLocalTime()
		{
			DateTime[] values =
			[
				new DateTime(1, 1, 1, 3, 0, 0, DateTimeKind.Utc),
				new DateTime(9999, 12, 31, 20, 0, 0, DateTimeKind.Utc),
				new DateTime(2024, 6, 1, 12, 0, 0, DateTimeKind.Unspecified),
				new DateTime(2024, 6, 1, 12, 0, 0, DateTimeKind.Local),
			];

			foreach (var value in values)
			{
				DateTimeOffset expected = value.ToLocalTime();
				var actual = LocalDateTimeConverter.ToLocalDateTimeOffset(value);
				Assert.AreEqual(expected, actual, value.ToString("O"));
				Assert.AreEqual(expected.Offset, actual.Offset, value.ToString("O"));
			}
		}
	}
}
