// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Abstractions.Imaging;
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;

namespace Files.Platform.Posix.Imaging
{
	/// <summary>Turns uncompressed Windows bitmaps.</summary>
	internal static class BmpRotation
	{
		private const int FileHeaderSize = 14;
		private const int InfoHeaderSize = 40;
		private const int V5HeaderSize = 124;

		public static void Rotate(byte[] image, bool clockwise, Stream output, CancellationToken cancellationToken = default)
		{
			if (image.Length < FileHeaderSize + InfoHeaderSize)
				throw Damaged();

			var pixels = ReadUInt32(image, 10);
			var headerSize = ReadUInt32(image, 14);
			var width = ReadInt32(image, 18);
			var storedHeight = ReadInt32(image, 22);
			var bitsPerPixel = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(28));
			var compression = ReadUInt32(image, 30);

			// 0 is uncompressed; 3 and 6 are as well, with masks that say where the colors are
			if (headerSize < InfoHeaderSize || compression is not (0 or 3 or 6) || bitsPerPixel is not (1 or 4 or 8 or 16 or 24 or 32))
				throw new ImageNotRotatableException("The kind of bitmap is not supported.");

			if (width <= 0 || storedHeight is 0 or int.MinValue || pixels < FileHeaderSize + headerSize)
				throw Damaged();

			var height = Math.Abs(storedHeight);
			var stride = GetStride(width, bitsPerPixel);
			var turnedStride = GetStride(height, bitsPerPixel);
			if (!ImageLimits.Fits(stride, height, image.Length - pixels))
				throw Damaged();
			if (!ImageLimits.Fits(turnedStride, width, ImageLimits.MaxPixelBytes))
				throw ImageLimits.TooLarge();

			var size = stride * height;
			var end = pixels + size;
			var turnedSize = turnedStride * width;

			// Stored from the bottom up unless the height is negative
			var bottomUp = storedHeight > 0;
			var grid = new PixelGrid(image, (int)(bottomUp ? end - stride : pixels), (int)(bottomUp ? -stride : stride), width, height, bitsPerPixel);

			var header = image[..(int)pixels];
			var growth = (int)(turnedSize - size);
			WriteInt32(header, 2, (int)(image.Length + growth));
			WriteInt32(header, 18, height);
			WriteInt32(header, 22, bottomUp ? width : -width);
			WriteInt32(header, 34, (int)turnedSize);
			header.AsSpan(38, 4).CopyTo(header.AsSpan(42));
			image.AsSpan(42, 4).CopyTo(header.AsSpan(38));

			// The color profile follows the pixels, and its place counts from the start of the second header
			if (headerSize >= V5HeaderSize && ReadUInt32(header, FileHeaderSize + 112) is var profile && FileHeaderSize + profile >= end)
				WriteInt32(header, FileHeaderSize + 112, (int)(profile + growth));

			output.Write(header);
			var row = new byte[turnedStride];
			for (var y = 0; y < width; y++)
			{
				cancellationToken.ThrowIfCancellationRequested();
				grid.ReadTurnedRow(bottomUp ? width - 1 - y : y, clockwise, row);
				output.Write(row);
			}

			output.Write(image.AsSpan((int)end));
		}

		private static long GetStride(int width, int bitsPerPixel)
			=> ((long)width * bitsPerPixel + 31) / 32 * 4;

		private static long ReadUInt32(byte[] data, int position)
			=> BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position));

		private static int ReadInt32(byte[] data, int position)
			=> BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(position));

		private static void WriteInt32(byte[] data, int position, int value)
			=> BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(position), value);

		private static ImageNotRotatableException Damaged()
			=> new("The image is damaged.");
	}
}
