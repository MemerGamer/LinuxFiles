// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Posix.Previews;
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;

namespace Files.Platform.Posix.Archives
{
	/// <summary>
	/// Safely inspects ZIP central directory headers on untrusted files to collect raw filename bytes
	/// from legacy (non-UTF-8-flagged) entries that contain non-ASCII bytes.
	/// </summary>
	internal static class ZipNameEncodingReader
	{
		private const uint EocdSignature = 0x06054B50;
		private const uint Zip64LocatorSignature = 0x07064B50;
		private const uint Zip64EocdSignature = 0x06064B50;
		private const uint CentralDirHeaderSignature = 0x02014B50;
		private const ushort Utf8Flag = 0x0800;

		private const int MaxEocdSearchBytes = 65535 + 22;
		private const long MaxCentralDirectoryBytes = 32L * 1024 * 1024;
		private const long MaxStreamReadBytes = MaxCentralDirectoryBytes + MaxEocdSearchBytes + 1024;
		private const int MaxEntries = 10_000;
		private const int MaxCollectedNameBytes = 256 * 1024;

		public static byte[]? ReadUndeterminedEntryNameBytes(string archivePath, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(archivePath) ||
				!string.Equals(Path.GetExtension(archivePath), ".zip", StringComparison.OrdinalIgnoreCase))
			{
				return null;
			}

			using var raw = PreviewFile.OpenRead(archivePath, cancellationToken);
			if (!raw.CanSeek || raw.Length < 22)
				return null;

			using var stream = new PreviewReadStream(raw, MaxStreamReadBytes, cancellationToken);
			if (!TryLocateCentralDirectory(stream, out var cdOffset, out var cdSize, out var entryCount, cancellationToken))
				return null;

			if (cdSize <= 0 || cdSize > MaxCentralDirectoryBytes || cdOffset + cdSize > stream.Length)
				return null;

			stream.Position = cdOffset;
			var cdRemaining = cdSize;
			var header = new byte[46];
			var nameBuffer = new byte[4096];
			using var collected = new MemoryStream();
			var seen = 0;

			while (cdRemaining >= 46 && seen < MaxEntries)
			{
				cancellationToken.ThrowIfCancellationRequested();
				stream.ReadExactly(header);
				cdRemaining -= 46;

				if (BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0, 4)) != CentralDirHeaderSignature)
					return null;

				var flags = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(8, 2));
				var nameLen = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(28, 2));
				var extraLen = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(30, 2));
				var commentLen = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(32, 2));

				var variableLen = (long)nameLen + extraLen + commentLen;
				if (variableLen > cdRemaining)
					return null;

				if (nameLen > 0 && (flags & Utf8Flag) == 0 && collected.Length < MaxCollectedNameBytes)
				{
					var target = nameLen <= nameBuffer.Length ? nameBuffer.AsSpan(0, nameLen) : new byte[nameLen];
					stream.ReadExactly(target);
					if (HasNonAscii(target))
					{
						if (collected.Length > 0)
							collected.WriteByte((byte)'\n');

						var toWrite = (int)Math.Min(target.Length, MaxCollectedNameBytes - collected.Length);
						if (toWrite > 0)
							collected.Write(target[..toWrite]);
					}

					var skip = (long)extraLen + commentLen;
					if (skip > 0)
						stream.Seek(skip, SeekOrigin.Current);
				}
				else if (variableLen > 0)
				{
					stream.Seek(variableLen, SeekOrigin.Current);
				}

				cdRemaining -= variableLen;
				seen++;
				if (entryCount > 0 && (ulong)seen >= entryCount)
					break;
			}

			return collected.Length > 0 ? collected.ToArray() : null;
		}

		private static bool HasNonAscii(ReadOnlySpan<byte> bytes)
		{
			foreach (var b in bytes)
			{
				if (b >= 0x80)
					return true;
			}

			return false;
		}

		private static bool TryLocateCentralDirectory(
			Stream stream,
			out long cdOffset,
			out long cdSize,
			out ulong entryCount,
			CancellationToken cancellationToken)
		{
			cdOffset = 0;
			cdSize = 0;
			entryCount = 0;

			var tailLength = (int)Math.Min(stream.Length, MaxEocdSearchBytes);
			var tailStart = stream.Length - tailLength;
			stream.Position = tailStart;
			var tail = new byte[tailLength];
			stream.ReadExactly(tail);

			var eocdIndex = -1;
			for (var i = tailLength - 22; i >= 0; i--)
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i, 4)) != EocdSignature)
					continue;

				var commentLen = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20, 2));
				if (i + 22 + commentLen == tailLength)
				{
					eocdIndex = i;
					break;
				}
			}

			if (eocdIndex < 0)
				return false;

			var eocd = tail.AsSpan(eocdIndex, 22);
			var disk = BinaryPrimitives.ReadUInt16LittleEndian(eocd.Slice(4, 2));
			var cdDisk = BinaryPrimitives.ReadUInt16LittleEndian(eocd.Slice(6, 2));
			if (disk != 0 || cdDisk != 0)
				return false;

			var rawEntries = BinaryPrimitives.ReadUInt16LittleEndian(eocd.Slice(10, 2));
			var rawSize = BinaryPrimitives.ReadUInt32LittleEndian(eocd.Slice(12, 4));
			var rawOffset = BinaryPrimitives.ReadUInt32LittleEndian(eocd.Slice(16, 4));

			if (rawEntries != ushort.MaxValue && rawSize != uint.MaxValue && rawOffset != uint.MaxValue)
			{
				entryCount = rawEntries;
				cdSize = rawSize;
				cdOffset = rawOffset;
				return cdOffset >= 0 && cdSize >= 0 && cdOffset + cdSize <= tailStart + eocdIndex;
			}

			// Zip64 EOCD Locator sits 20 bytes immediately before the standard EOCD.
			var eocdFileOffset = tailStart + eocdIndex;
			if (eocdFileOffset < 20)
				return false;

			var locator = new byte[20];
			if (eocdIndex >= 20)
			{
				tail.AsSpan(eocdIndex - 20, 20).CopyTo(locator);
			}
			else
			{
				stream.Position = eocdFileOffset - 20;
				stream.ReadExactly(locator);
			}

			if (BinaryPrimitives.ReadUInt32LittleEndian(locator.AsSpan(0, 4)) != Zip64LocatorSignature)
				return false;

			var zip64EocdOffset = BinaryPrimitives.ReadUInt64LittleEndian(locator.AsSpan(8, 8));
			if (zip64EocdOffset > (ulong)stream.Length - 56)
				return false;

			var zip64 = new byte[56];
			stream.Position = (long)zip64EocdOffset;
			stream.ReadExactly(zip64);

			if (BinaryPrimitives.ReadUInt32LittleEndian(zip64.AsSpan(0, 4)) != Zip64EocdSignature)
				return false;

			if (BinaryPrimitives.ReadUInt32LittleEndian(zip64.AsSpan(16, 4)) != 0 ||
				BinaryPrimitives.ReadUInt32LittleEndian(zip64.AsSpan(20, 4)) != 0)
			{
				return false;
			}

			var totalEntries64 = BinaryPrimitives.ReadUInt64LittleEndian(zip64.AsSpan(32, 8));
			var cdSize64 = BinaryPrimitives.ReadUInt64LittleEndian(zip64.AsSpan(40, 8));
			var cdOffset64 = BinaryPrimitives.ReadUInt64LittleEndian(zip64.AsSpan(48, 8));

			if (cdSize64 > (ulong)MaxCentralDirectoryBytes || cdOffset64 > (ulong)long.MaxValue)
				return false;

			entryCount = totalEntries64;
			cdSize = (long)cdSize64;
			cdOffset = (long)cdOffset64;
			return cdOffset <= (long)zip64EocdOffset - cdSize;
		}
	}
}
