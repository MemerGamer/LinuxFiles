// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Abstractions.Imaging;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Files.Platform.Posix.Imaging
{
	/// <summary>
	/// Turns JPEG and TIFF images by changing only their orientation tag, so that no pixel is encoded again and all other metadata stays.
	/// </summary>
	internal static class ImageOrientation
	{
		private const ushort OrientationTag = 0x0112;
		private const ushort XmpTag = 700;
		private const ushort TypeShort = 3;
		private const ushort TypeLong = 4;
		private const int EntrySize = 12;
		private const int MaxSegmentLength = 0xFFFF;
		private const int MaxSegments = 0xFFFF;
		private const int MaxImageDirectories = 4096;

		private static ReadOnlySpan<byte> ExifHeader => "Exif\0\0"u8;

		private static ReadOnlySpan<byte> XmpHeader => "http://ns.adobe.com/xap/1.0/\0"u8;

		// What each of the eight orientations (0 is unused) becomes after a further quarter turn
		private static ReadOnlySpan<byte> AfterRight => [0, 6, 7, 8, 5, 2, 3, 4, 1];

		private static ReadOnlySpan<byte> AfterLeft => [0, 8, 5, 6, 7, 4, 1, 2, 3];

		public static ushort Turn(ushort orientation, bool clockwise)
			=> (clockwise ? AfterRight : AfterLeft)[orientation is >= 1 and <= 8 ? orientation : 1];

		/// <summary>Writes the turned JPEG; the pixel data is copied byte for byte.</summary>
		public static void RotateJpeg(byte[] image, bool clockwise, Stream output, CancellationToken cancellationToken = default)
		{
			var (segments, end) = ReadJpegHeader(image, cancellationToken);

			var exif = segments.FindIndex(x => HasHeader(image, x, ExifHeader));
			ushort orientation;
			byte[] exifSegment;
			if (exif >= 0)
			{
				var tiff = image[(segments[exif].Start + 4 + ExifHeader.Length)..segments[exif].End];
				(var added, orientation) = TurnDirectories(tiff, clockwise, firstOnly: true, cancellationToken);
				exifSegment = BuildExifSegment([.. tiff, .. added.SelectMany(x => x)]);
			}
			else
			{
				orientation = Turn(1, clockwise);
				exifSegment = BuildExifSegment(BuildMinimalTiff(orientation));
			}

			// Without a tag of its own the image gets one after the JFIF segments, which have to stay first
			var insertAt = exif >= 0 ? -1 : segments.TakeWhile(x => x.Marker == 0xE0).Count();

			output.Write(image.AsSpan(0, 2));
			for (var i = 0; i < segments.Count; i++)
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (i == insertAt)
					output.Write(exifSegment);

				if (i == exif)
				{
					output.Write(exifSegment);
					continue;
				}

				var segment = image.AsSpan(segments[i].Start, segments[i].End - segments[i].Start);
				if (HasHeader(image, segments[i], XmpHeader))
					SetXmpOrientation(segment, orientation);
				output.Write(segment);
			}

			if (insertAt == segments.Count)
				output.Write(exifSegment);

			output.Write(image.AsSpan(end));
		}

		/// <summary>Writes the turned TIFF, with every page turned.</summary>
		public static void RotateTiff(byte[] image, bool clockwise, Stream output, CancellationToken cancellationToken = default)
		{
			var (added, _) = TurnDirectories(image, clockwise, firstOnly: false, cancellationToken);
			output.Write(image);
			foreach (var data in added)
				output.Write(data);
		}

		/// <summary>Reads the segments up to the start of the pixel data.</summary>
		private static (List<Segment> Segments, int End) ReadJpegHeader(byte[] image, CancellationToken cancellationToken)
		{
			var segments = new List<Segment>();
			var position = 2;
			while (true)
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (position + 4 > image.Length || image[position] != 0xFF || segments.Count > MaxSegments)
					throw Damaged();

				var start = position;

				// Any number of fill bytes may precede a marker
				while (position + 1 < image.Length && image[position + 1] == 0xFF)
					position++;

				if (position + 4 > image.Length)
					throw Damaged();

				var marker = image[position + 1];
				if (marker == 0xDA)
					return (segments, start);

				// Markers without a length, or the end, do not belong before the pixel data
				if (marker is < 0xC0 or (>= 0xD0 and <= 0xD9))
					throw Damaged();

				var end = position + 2 + BinaryPrimitives.ReadUInt16BigEndian(image.AsSpan(position + 2));
				if (end < position + 4 || end > image.Length)
					throw Damaged();

				segments.Add(new Segment(marker, position, end));
				position = end;
			}
		}

		private static bool HasHeader(byte[] image, Segment segment, ReadOnlySpan<byte> header)
			=> segment.Marker == 0xE1 && image.AsSpan(segment.Start + 4, segment.End - segment.Start - 4).StartsWith(header);

		private static byte[] BuildExifSegment(byte[] tiff)
		{
			var length = 2 + ExifHeader.Length + tiff.Length;
			if (length > MaxSegmentLength)
				throw new ImageNotRotatableException("The image has no room for an orientation tag.");

			var segment = new byte[2 + length];
			segment[0] = 0xFF;
			segment[1] = 0xE1;
			BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(2), (ushort)length);
			ExifHeader.CopyTo(segment.AsSpan(4));
			tiff.CopyTo(segment, 4 + ExifHeader.Length);
			return segment;
		}

		private static byte[] BuildMinimalTiff(ushort orientation)
		{
			var tiff = new byte[26];
			"MM\0*"u8.CopyTo(tiff);
			BinaryPrimitives.WriteUInt32BigEndian(tiff.AsSpan(4), 8);
			BinaryPrimitives.WriteUInt16BigEndian(tiff.AsSpan(8), 1);
			WriteOrientationEntry(tiff.AsSpan(10), orientation, littleEndian: false);
			return tiff;
		}

		/// <summary>
		/// Turns the first, or every, image directory in place. Returns what has to follow the data now, and the new orientation of the first directory.
		/// </summary>
		private static (List<byte[]> Added, ushort First) TurnDirectories(byte[] tiff, bool clockwise, bool firstOnly, CancellationToken cancellationToken)
		{
			if (tiff.Length < 8)
				throw Damaged();

			var little = tiff.AsSpan(0, 4).SequenceEqual("II*\0"u8);
			if (!little && !tiff.AsSpan(0, 4).SequenceEqual("MM\0*"u8))
				throw new ImageNotRotatableException("The kind of TIFF data is not supported.");

			ushort first = 0;
			var added = new List<byte[]>();
			long end = tiff.Length;
			var (pointerData, pointer) = (tiff, 4);
			var visited = new HashSet<uint>();
			long directoryBytes = 0;
			var packets = new Dictionary<(uint Position, uint Length), ushort>();
			long packetBytes = 0;
			while (ReadUInt32(pointerData, pointer, little) is var offset and not 0)
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (!visited.Add(offset) || visited.Count > MaxImageDirectories || offset < 8 || offset > tiff.Length - 2)
					throw Damaged();

				var start = (int)offset;
				var count = ReadUInt16(tiff, start, little);
				var next = start + 2 + count * EntrySize;

				// Some writers leave out the pointer to the next directory in Exif data
				var hasNext = next <= tiff.Length - 4;
				if (next > tiff.Length || !hasNext && !firstOnly)
					throw Damaged();

				// Directories have a place of their own, so together they fit into the file. This also limits what is added
				directoryBytes += next - start;
				if (directoryBytes > tiff.Length)
					throw Damaged();

				var entries = Enumerable.Range(0, count).Select(x => start + 2 + x * EntrySize).ToArray();
				var entry = Array.Find(entries, x => ReadUInt16(tiff, x, little) == OrientationTag);
				ushort orientation;
				if (entry != 0)
				{
					var type = ReadUInt16(tiff, entry + 2, little);
					if (type is not (TypeShort or TypeLong) || ReadUInt32(tiff, entry + 4, little) != 1)
						throw Damaged();

					var current = type == TypeShort ? ReadUInt16(tiff, entry + 8, little) : ReadUInt32(tiff, entry + 8, little);
					orientation = Turn((ushort)Math.Min(current, ushort.MaxValue), clockwise);
					WriteOrientationEntry(tiff.AsSpan(entry), orientation, little);
					(pointerData, pointer) = (tiff, next);
				}
				else
				{
					// The directory moves to the end with one more entry; everything else keeps its place, as it is found by offsets
					orientation = Turn(1, clockwise);
					var moved = MoveDirectory(tiff, start, entries, hasNext ? next : null, orientation, little);

					// Directories begin at an even offset
					if ((end & 1) != 0)
					{
						added.Add([0]);
						end++;
					}

					WriteUInt32(pointerData, pointer, (uint)end, little);
					added.Add(moved);
					end += moved.Length;
					(pointerData, pointer) = (moved, moved.Length - 4);
					hasNext = true;
				}

				if (Array.Find(entries, x => ReadUInt16(tiff, x, little) == XmpTag) is var xmp and not 0)
				{
					// Pages may share a packet, but different packets do not overlap
					var packet = (Position: ReadUInt32(tiff, xmp + 8, little), Length: ReadUInt32(tiff, xmp + 4, little));
					if ((long)packet.Position + packet.Length <= tiff.Length)
					{
						if (!packets.ContainsKey(packet) && (packetBytes += packet.Length) > tiff.Length)
							throw Damaged();
						packets[packet] = orientation;
					}
				}

				if (first == 0)
					first = orientation;
				if (firstOnly || !hasNext)
					break;
			}

			foreach (var (packet, orientation) in packets)
				SetXmpOrientation(tiff.AsSpan((int)packet.Position, (int)packet.Length), orientation);

			return first == 0 ? throw Damaged() : (added, first);
		}

		private static byte[] MoveDirectory(byte[] tiff, int start, int[] entries, int? next, ushort orientation, bool little)
		{
			var data = new byte[2 + (entries.Length + 1) * EntrySize + 4];
			var before = entries.TakeWhile(x => ReadUInt16(tiff, x, little) < OrientationTag).Count() * EntrySize;
			var after = entries.Length * EntrySize - before;
			WriteUInt16(data, checked((ushort)(entries.Length + 1)), little);
			tiff.AsSpan(start + 2, before).CopyTo(data.AsSpan(2));
			WriteOrientationEntry(data.AsSpan(2 + before), orientation, little);
			tiff.AsSpan(start + 2 + before, after).CopyTo(data.AsSpan(2 + before + EntrySize));
			if (next is { } pointer)
				tiff.AsSpan(pointer, 4).CopyTo(data.AsSpan(data.Length - 4));

			return data;
		}

		/// <summary>Some programs prefer the copy of the tag in the XMP packet, so it has to say the same. It is always a single digit.</summary>
		private static void SetXmpOrientation(Span<byte> xmp, ushort orientation)
		{
			var name = "tiff:Orientation"u8;
			for (var position = 0; xmp[position..].IndexOf(name) is >= 0 and var found;)
			{
				position += found + name.Length;
				var rest = xmp[position..];

				// tiff:Orientation="6" or <tiff:Orientation>6</tiff:Orientation>
				var digit = rest.StartsWith("=\""u8) || rest.StartsWith("='"u8) ? 2 : rest.StartsWith(">"u8) ? 1 : -1;
				if (digit > 0 && digit + 1 < rest.Length && rest[digit] is >= (byte)'1' and <= (byte)'8' && rest[digit + 1] is (byte)'"' or (byte)'\'' or (byte)'<')
					rest[digit] = (byte)('0' + orientation);
			}
		}

		private static void WriteOrientationEntry(Span<byte> entry, ushort orientation, bool littleEndian)
		{
			WriteUInt16(entry, OrientationTag, littleEndian);
			WriteUInt16(entry[2..], TypeShort, littleEndian);
			if (littleEndian)
				BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], 1);
			else
				BinaryPrimitives.WriteUInt32BigEndian(entry[4..], 1);
			WriteUInt16(entry[8..], orientation, littleEndian);
			entry[10..12].Clear();
		}

		private static ushort ReadUInt16(byte[] data, int position, bool littleEndian)
			=> littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position)) : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position));

		private static uint ReadUInt32(byte[] data, int position, bool littleEndian)
			=> littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position)) : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position));

		private static void WriteUInt16(Span<byte> data, ushort value, bool littleEndian)
		{
			if (littleEndian)
				BinaryPrimitives.WriteUInt16LittleEndian(data, value);
			else
				BinaryPrimitives.WriteUInt16BigEndian(data, value);
		}

		private static void WriteUInt32(byte[] data, int position, uint value, bool littleEndian)
		{
			if (littleEndian)
				BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(position), value);
			else
				BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(position), value);
		}

		private static ImageNotRotatableException Damaged()
			=> new("The image is damaged.");

		private readonly record struct Segment(byte Marker, int Start, int End);
	}
}
