// Copyright (c) Files Community
// Licensed under the MIT License.

using System;

namespace Files.Platform.Posix.Imaging
{
	/// <summary>Uncompressed pixels, row by row from the top, as PNG and BMP store them: pixels smaller than a byte fill it from the highest bit.</summary>
	internal sealed class PixelGrid(byte[] data, int start, int stride, int width, int height, int bitsPerPixel)
	{
		public int Width => width;

		public int Height => height;

		/// <summary>Writes row <paramref name="y"/> of the image that results from a quarter turn. The unused bits at its end are zero.</summary>
		public void ReadTurnedRow(int y, bool clockwise, Span<byte> row)
		{
			// The rows of the turned image are the columns of this one: from the bottom up, starting left, or from the top down, starting right
			var column = clockwise ? y : width - 1 - y;
			var step = clockwise ? -stride : stride;
			var line = start + (clockwise ? (height - 1) * stride : 0);

			if (bitsPerPixel >= 8)
			{
				var size = bitsPerPixel / 8;
				var source = line + column * size;
				for (var x = 0; x < height; x++, source += step)
				{
					for (var i = 0; i < size; i++)
						row[x * size + i] = data[source + i];
				}

				return;
			}

			row.Clear();
			var perByte = 8 / bitsPerPixel;
			var mask = (1 << bitsPerPixel) - 1;
			var shift = 8 - bitsPerPixel * (column % perByte + 1);
			for (var x = 0; x < height; x++, line += step)
			{
				var value = data[line + column / perByte] >> shift & mask;
				row[x / perByte] |= (byte)(value << 8 - bitsPerPixel * (x % perByte + 1));
			}
		}
	}
}
