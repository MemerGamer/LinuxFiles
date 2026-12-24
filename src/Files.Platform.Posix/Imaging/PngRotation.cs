// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Abstractions.Imaging;
using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Threading;

namespace Files.Platform.Posix.Imaging
{
	/// <summary>Turns PNG images. The format is lossless, so the pixels keep their exact values, and the colors, texts and other chunks stay.</summary>
	internal static class PngRotation
	{
		private const uint Header = 0x49484452; // IHDR
		private const uint Data = 0x49444154; // IDAT
		private const uint End = 0x49454E44; // IEND
		private const uint Animation = 0x6163544C; // acTL
		private const uint PhysicalSize = 0x70485973; // pHYs
		private const uint SafeToCopy = 0x20;
		private const int DataChunkSize = 256 * 1024;

		// Deflate stores at best 258 bytes in two bits
		private const int MaxCompressionRatio = 1032;

		// The rows that are in memory next to the pixels while they are read and written
		private const int RowsWhileReading = 2;
		private const int RowsWhileWriting = 4;

		// The columns and rows each of the seven passes of an interlaced image starts at, and the distance between them
		private static readonly (int X, int Y, int StepX, int StepY)[] s_passes =
			[(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)];

		private static readonly uint[] s_crcTable = BuildCrcTable();

		public static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

		public static void Rotate(byte[] image, bool clockwise, Stream output, CancellationToken cancellationToken = default)
		{
			var position = Signature.Length;
			var (type, body) = ReadChunk(image, ref position);
			if (type != Header || body.Length != 13)
				throw Damaged();

			var header = image[body];
			var width = BinaryPrimitives.ReadInt32BigEndian(header);
			var height = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4));
			var bitsPerPixel = GetBitsPerPixel(header[8], header[9]);
			if (width <= 0 || height <= 0 || header[10] != 0 || header[11] != 0 || header[12] > 1)
				throw Damaged();

			// Each row is stored with one more byte for its filter
			var stride = GetStride(width, bitsPerPixel);
			var turnedStride = GetStride(height, bitsPerPixel);
			if (!ImageLimits.Fits(stride + 1, height, ImageLimits.MaxPixelBytes) || !ImageLimits.Fits(turnedStride + 1, width, ImageLimits.MaxPixelBytes) ||
				image.Length + stride * height + stride * RowsWhileReading + turnedStride * RowsWhileWriting > ImageLimits.MaxMemoryBytes)
			{
				throw ImageLimits.TooLarge();
			}

			var pixels = ReadPixels(image, position, width, height, bitsPerPixel, header[12] == 1, cancellationToken);
			var grid = new PixelGrid(pixels, 0, (int)stride, width, height, bitsPerPixel);

			BinaryPrimitives.WriteInt32BigEndian(header, height);
			BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), width);
			header[12] = 0;
			output.Write(Signature);
			WriteChunk(output, Header, header);

			var pixelsWritten = false;
			while (type != End)
			{
				cancellationToken.ThrowIfCancellationRequested();
				(type, body) = ReadChunk(image, ref position);
				if (type == Data)
				{
					if (!pixelsWritten)
						WritePixels(output, grid, clockwise, bitsPerPixel, isPalette: header[9] == 3, cancellationToken);
					pixelsWritten = true;
				}
				else if (type == PhysicalSize && body.Length == 9)
				{
					var size = image[body];
					image.AsSpan(body.Start, 4).CopyTo(size.AsSpan(4));
					image.AsSpan(body.Start + 4, 4).CopyTo(size);
					WriteChunk(output, type, size);
				}
				else if (StaysValid(type))
				{
					WriteChunk(output, type, image.AsSpan(body.Start, body.Length));
				}
			}

			// Some programs keep their own data behind the image
			output.Write(image.AsSpan(position));
		}

		/// <summary>A chunk says itself whether it still applies when the pixels change; of the others, these do not depend on where a pixel is.</summary>
		private static bool StaysValid(uint type)
			=> (type & SafeToCopy) != 0 || type is End
				or 0x504C5445 // PLTE
				or 0x74524E53 // tRNS
				or 0x67414D41 // gAMA
				or 0x6348524D // cHRM
				or 0x73524742 // sRGB
				or 0x69434350 // iCCP
				or 0x63494350 // cICP
				or 0x6D444356 // mDCV
				or 0x634C4C49 // cLLI
				or 0x73424954 // sBIT
				or 0x624B4744 // bKGD
				or 0x68495354 // hIST
				or 0x73504C54 // sPLT
				or 0x65584966 // eXIf
				or 0x74494D45; // tIME

		private static int GetBitsPerPixel(byte depth, byte colorType)
			=> (colorType, depth) switch
			{
				(0, 1 or 2 or 4 or 8 or 16) => depth,
				(3, 1 or 2 or 4 or 8) => depth,
				(2, 8 or 16) => depth * 3,
				(4, 8 or 16) => depth * 2,
				(6, 8 or 16) => depth * 4,
				_ => throw Damaged(),
			};

		private static long GetStride(int width, int bitsPerPixel)
			=> ((long)width * bitsPerPixel + 7) / 8;

		/// <summary>Reads the chunk at a position, and checks it: a damaged image must not be written again as if it were a good one.</summary>
		private static (uint Type, ChunkBody Body) ReadChunk(byte[] image, ref int position)
		{
			if (position > image.Length - 12)
				throw Damaged();

			var length = BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(position));
			if (length > image.Length - position - 12)
				throw Damaged();

			var type = BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(position + 4));
			var body = new ChunkBody(position + 8, (int)length);
			var crc = UpdateCrc(uint.MaxValue, image.AsSpan(position + 4, body.Length + 4)) ^ uint.MaxValue;
			if (crc != BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(body.Start + body.Length)))
				throw Damaged();

			position = body.Start + body.Length + 4;
			return (type, body);
		}

		private static byte[] ReadPixels(byte[] image, int position, int width, int height, int bitsPerPixel, bool interlaced, CancellationToken cancellationToken)
		{
			var compressed = new DataChunkReader(image, position);
			long compressedLength = 0;
			for (uint type = 0; type != End;)
			{
				cancellationToken.ThrowIfCancellationRequested();
				(type, var body) = ReadChunk(image, ref position);
				if (type == Data)
					compressedLength += body.Length;
				else if (type == Animation)
					throw new ImageNotRotatableException("Animated images are not supported.");
			}

			var stride = (int)GetStride(width, bitsPerPixel);
			var length = (long)stride * height;
			if (length > compressedLength * MaxCompressionRatio)
				throw Damaged();

			var pixels = new byte[length];
			try
			{
				using var data = new ZLibStream(compressed, CompressionMode.Decompress);
				if (!interlaced)
				{
					ReadRows(data, stride, height, bitsPerPixel, (y, row) => row.CopyTo(pixels.AsSpan(y * stride)), cancellationToken);
				}
				else
				{
					foreach (var pass in s_passes)
					{
						var columns = (width - pass.X + pass.StepX - 1) / pass.StepX;
						var rows = (height - pass.Y + pass.StepY - 1) / pass.StepY;
						if (columns > 0 && rows > 0)
							ReadRows(data, (int)GetStride(columns, bitsPerPixel), rows, bitsPerPixel, (y, row) => Scatter(row, pixels.AsSpan((pass.Y + y * pass.StepY) * stride, stride), columns, pass.X, pass.StepX, bitsPerPixel), cancellationToken);
					}
				}

				// Reading to the end also checks the checksum of the pixels
				if (data.ReadByte() >= 0)
					throw Damaged();
			}
			catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
			{
				throw Damaged(ex);
			}

			return pixels;
		}

		private static void ReadRows(Stream data, int stride, int rows, int bitsPerPixel, RowReader read, CancellationToken cancellationToken)
		{
			var distance = Math.Max(1, bitsPerPixel / 8);
			var previous = new byte[stride];
			var row = new byte[stride];
			for (var y = 0; y < rows; y++)
			{
				cancellationToken.ThrowIfCancellationRequested();
				var filter = data.ReadByte();
				data.ReadExactly(row);
				Unfilter(filter, row, previous, distance);
				read(y, row);
				(row, previous) = (previous, row);
			}
		}

		private static void Scatter(ReadOnlySpan<byte> from, Span<byte> to, int columns, int first, int step, int bitsPerPixel)
		{
			for (var i = 0; i < columns; i++)
			{
				var x = first + i * step;
				if (bitsPerPixel >= 8)
				{
					var size = bitsPerPixel / 8;
					from.Slice(i * size, size).CopyTo(to[(x * size)..]);
				}
				else
				{
					var perByte = 8 / bitsPerPixel;
					var value = from[i / perByte] >> 8 - bitsPerPixel * (i % perByte + 1) & (1 << bitsPerPixel) - 1;
					to[x / perByte] |= (byte)(value << 8 - bitsPerPixel * (x % perByte + 1));
				}
			}
		}

		private static void Unfilter(int filter, Span<byte> row, ReadOnlySpan<byte> above, int distance)
		{
			switch (filter)
			{
				case 0:
					break;
				case 1:
					for (var i = distance; i < row.Length; i++)
						row[i] += row[i - distance];
					break;
				case 2:
					for (var i = 0; i < row.Length; i++)
						row[i] += above[i];
					break;
				case 3:
					for (var i = 0; i < row.Length; i++)
						row[i] += (byte)((i < distance ? 0 : row[i - distance]) + above[i] >> 1);
					break;
				case 4:
					for (var i = 0; i < row.Length; i++)
						row[i] += i < distance ? above[i] : Paeth(row[i - distance], above[i], above[i - distance]);
					break;
				default:
					throw Damaged();
			}
		}

		private static void WritePixels(Stream output, PixelGrid grid, bool clockwise, int bitsPerPixel, bool isPalette, CancellationToken cancellationToken)
		{
			var stride = (int)GetStride(grid.Height, bitsPerPixel);
			var distance = Math.Max(1, bitsPerPixel / 8);
			var previous = new byte[stride];
			var row = new byte[stride];
			var best = new byte[stride + 1];
			var candidate = new byte[stride + 1];

			// The recommendation of the format: palettes and tiny pixels are not filtered
			var useFilters = !isPalette && bitsPerPixel >= 8;

			using var chunks = new BufferedStream(new DataChunkStream(output), DataChunkSize);
			using var data = new ZLibStream(chunks, CompressionLevel.Optimal);
			for (var y = 0; y < grid.Width; y++)
			{
				cancellationToken.ThrowIfCancellationRequested();
				grid.ReadTurnedRow(y, clockwise, row);
				best[0] = 0;
				row.CopyTo(best, 1);
				if (useFilters)
				{
					var bestSum = GetSum(best);
					for (byte filter = 1; filter <= 4; filter++)
					{
						Filter(filter, row, previous, candidate, distance);
						if (GetSum(candidate) is var sum && sum < bestSum)
						{
							bestSum = sum;
							(best, candidate) = (candidate, best);
						}
					}
				}

				data.Write(best);
				(row, previous) = (previous, row);
			}
		}

		private static void Filter(byte filter, ReadOnlySpan<byte> row, ReadOnlySpan<byte> above, Span<byte> result, int distance)
		{
			result[0] = filter;
			result = result[1..];
			for (var i = 0; i < row.Length; i++)
			{
				var left = i < distance ? (byte)0 : row[i - distance];
				var aboveLeft = i < distance ? (byte)0 : above[i - distance];
				result[i] = (byte)(row[i] - filter switch
				{
					1 => left,
					2 => above[i],
					3 => left + above[i] >> 1,
					_ => Paeth(left, above[i], aboveLeft),
				});
			}
		}

		/// <summary>The usual estimate of how well a filtered row compresses: small differences, of either sign, are good.</summary>
		private static long GetSum(ReadOnlySpan<byte> filtered)
		{
			long sum = 0;
			foreach (var value in filtered[1..])
				sum += Math.Abs((int)(sbyte)value);
			return sum;
		}

		private static byte Paeth(byte left, byte above, byte aboveLeft)
		{
			var estimate = left + above - aboveLeft;
			var toLeft = Math.Abs(estimate - left);
			var toAbove = Math.Abs(estimate - above);
			var toAboveLeft = Math.Abs(estimate - aboveLeft);
			return toLeft <= toAbove && toLeft <= toAboveLeft ? left : toAbove <= toAboveLeft ? above : aboveLeft;
		}

		private static void WriteChunk(Stream output, uint type, ReadOnlySpan<byte> body)
		{
			Span<byte> number = stackalloc byte[4];
			BinaryPrimitives.WriteInt32BigEndian(number, body.Length);
			output.Write(number);
			BinaryPrimitives.WriteUInt32BigEndian(number, type);
			output.Write(number);
			output.Write(body);
			BinaryPrimitives.WriteUInt32BigEndian(number, UpdateCrc(UpdateCrc(uint.MaxValue, number), body) ^ uint.MaxValue);
			output.Write(number);
		}

		private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> data)
		{
			foreach (var value in data)
				crc = s_crcTable[(byte)(crc ^ value)] ^ crc >> 8;
			return crc;
		}

		private static uint[] BuildCrcTable()
		{
			var table = new uint[256];
			for (uint i = 0; i < table.Length; i++)
			{
				var value = i;
				for (var bit = 0; bit < 8; bit++)
					value = (value & 1) != 0 ? 0xEDB88320 ^ value >> 1 : value >> 1;
				table[i] = value;
			}

			return table;
		}

		private static ImageNotRotatableException Damaged(Exception? innerException = null)
			=> new("The image is damaged.", innerException);

		private delegate void RowReader(int y, ReadOnlySpan<byte> row);

		private readonly record struct ChunkBody(int Start, int Length)
		{
			public static implicit operator Range(ChunkBody body)
				=> body.Start..(body.Start + body.Length);
		}

		/// <summary>Reads the content of the IDAT chunks from a position on as one stream, without a copy of it. The chunks have to be checked before the first read.</summary>
		private sealed class DataChunkReader(byte[] image, int position) : Stream
		{
			private ChunkBody _rest;

			public override bool CanRead => true;

			public override bool CanSeek => false;

			public override bool CanWrite => false;

			public override long Length => throw new NotSupportedException();

			public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

			public override int Read(Span<byte> buffer)
			{
				while (_rest.Length == 0)
				{
					var length = BinaryPrimitives.ReadInt32BigEndian(image.AsSpan(position));
					var type = BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(position + 4));
					if (type == End)
						return 0;
					if (type == Data)
						_rest = new ChunkBody(position + 8, length);
					position += length + 12;
				}

				var count = Math.Min(buffer.Length, _rest.Length);
				image.AsSpan(_rest.Start, count).CopyTo(buffer);
				_rest = new ChunkBody(_rest.Start + count, _rest.Length - count);
				return count;
			}

			public override int Read(byte[] buffer, int offset, int count)
				=> Read(buffer.AsSpan(offset, count));

			public override void Flush()
			{
			}

			public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

			public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

			public override void SetLength(long value) => throw new NotSupportedException();
		}

		/// <summary>Writes everything it is given as IDAT chunks.</summary>
		private sealed class DataChunkStream(Stream output) : Stream
		{
			public override bool CanRead => false;

			public override bool CanSeek => false;

			public override bool CanWrite => true;

			public override long Length => throw new NotSupportedException();

			public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

			public override void Write(ReadOnlySpan<byte> buffer)
			{
				if (!buffer.IsEmpty)
					WriteChunk(output, Data, buffer);
			}

			public override void Write(byte[] buffer, int offset, int count)
				=> Write(buffer.AsSpan(offset, count));

			public override void Flush()
			{
			}

			public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

			public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

			public override void SetLength(long value) => throw new NotSupportedException();
		}
	}
}
