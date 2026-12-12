// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Abstractions.Metadata;
using Files.Platform.Posix.Native;
using Files.Platform.Posix.Previews;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Files.Platform.Posix.Metadata
{
	/// <summary>
	/// Options for <see cref="PosixMediaMetadataService"/>.
	/// </summary>
	public class MediaMetadataOptions
	{
		/// <summary>Gets or sets the per-file metadata probe timeout.</summary>
		public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(2);

		/// <summary>Gets or sets the maximum number of concurrent probes.</summary>
		public int MaxConcurrency { get; set; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

		/// <summary>Gets or sets the maximum number of cached entries.</summary>
		public int MaxCacheEntries { get; set; } = 2048;

		/// <summary>Gets or sets the maximum cumulative bytes read from an image header stream.</summary>
		public long MaxImageHeaderReadBytes { get; set; } = 16L * 1024 * 1024;
	}

	/// <summary>
	/// Reads image dimensions from codec headers using SkiaSharp, off the UI thread with bounded concurrency,
	/// timeouts, and stat-validated caching. Subclasses can add audio/video probing.
	/// </summary>
	public class PosixMediaMetadataService : IMediaMetadataService, IDisposable
	{
		private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
		{
			".png", ".jpg", ".jpeg", ".jfif", ".webp", ".gif", ".bmp",
			".ico", ".wbmp", ".tiff", ".tif", ".heic", ".heif", ".avif", ".dng",
		};

		private static readonly HashSet<string> AudioVideoExtensions = new(StringComparer.OrdinalIgnoreCase)
		{
			".mp3", ".m4a", ".aac", ".flac", ".ogg", ".oga", ".ogv", ".opus",
			".wav", ".wma", ".wmv", ".asf", ".mp4", ".m4v", ".mp4v", ".mkv",
			".webm", ".avi", ".mov", ".qt", ".mpg", ".mpeg", ".mpe", ".mpv",
			".3gp", ".3g2", ".3gpp", ".3gp2", ".aif", ".aiff",
		};

		private readonly MediaMetadataOptions options;
		private readonly SemaphoreSlim concurrencyGate;
		private readonly object cacheGate = new();
		private readonly Dictionary<string, (PosixStat Stamp, MediaMetadata Value)> cache = new(StringComparer.Ordinal);
		private readonly Queue<string> cacheOrder = new();
		private int disposed;

		public PosixMediaMetadataService()
			: this(new MediaMetadataOptions())
		{
		}

		public PosixMediaMetadataService(MediaMetadataOptions options)
		{
			ArgumentNullException.ThrowIfNull(options);
			if (options.MaxConcurrency <= 0)
				throw new ArgumentOutOfRangeException(nameof(options), "MaxConcurrency must be positive.");
			if (options.MaxCacheEntries < 0)
				throw new ArgumentOutOfRangeException(nameof(options), "MaxCacheEntries must not be negative.");
			if (options.Timeout <= TimeSpan.Zero)
				throw new ArgumentOutOfRangeException(nameof(options), "Timeout must be positive.");

			this.options = options;
			concurrencyGate = new SemaphoreSlim(options.MaxConcurrency, options.MaxConcurrency);
		}

		/// <inheritdoc/>
		public async Task<MediaMetadata?> GetMetadataAsync(string path, CancellationToken cancellationToken = default)
		{
			ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
			cancellationToken.ThrowIfCancellationRequested();

			if (string.IsNullOrEmpty(path) || path.Contains('\0') || !Path.IsPathFullyQualified(path))
				return null;

			var ext = Path.GetExtension(path);
			var isImage = ImageExtensions.Contains(ext);
			var isAudioVideo = !isImage && AudioVideoExtensions.Contains(ext);
			if (!isImage && !isAudioVideo)
				return null;

			if (isAudioVideo && !CanProbeAudioVideo)
				return null;

			var fullPath = Path.GetFullPath(path);
			if (!TryGetStat(fullPath, out var stamp) || !stamp.IsRegularFile)
			{
				RemoveFromCache(fullPath);
				return null;
			}

			if (TryGetCached(fullPath, stamp, out var cached))
				return cached;

			await concurrencyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
			try
			{
				// Re-check cache in case a concurrent caller populated it while we waited.
				if (TryGetCached(fullPath, stamp, out cached))
					return cached;

				using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				timeoutCts.CancelAfter(options.Timeout);

				MediaMetadata? result;
				try
				{
					result = isImage
						? await Task.Run(() => ReadImageHeader(fullPath, timeoutCts.Token), timeoutCts.Token).ConfigureAwait(false)
						: await ProbeAudioVideoAsync(fullPath, timeoutCts.Token).ConfigureAwait(false);
				}
				catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
				{
					throw;
				}
				catch (OperationCanceledException)
				{
					// Per-file timeout expired; do not cache so a transient slowdown can retry later.
					return null;
				}

				if (TryGetStat(fullPath, out var after) && after == stamp)
					StoreInCache(fullPath, stamp, result ?? MediaMetadata.Empty);

				return result;
			}
			finally
			{
				concurrencyGate.Release();
			}
		}

		/// <summary>Gets whether this implementation supports audio/video probing.</summary>
		protected virtual bool CanProbeAudioVideo => false;

		/// <summary>Probes audio/video metadata for a verified regular file.</summary>
		protected virtual Task<MediaMetadata?> ProbeAudioVideoAsync(string fullPath, CancellationToken cancellationToken)
			=> Task.FromResult<MediaMetadata?>(null);

		private MediaMetadata? ReadImageHeader(string fullPath, CancellationToken cancellationToken)
		{
			try
			{
				using var raw = PreviewFile.OpenRead(fullPath, cancellationToken);
				if (raw.Length <= 0)
					return null;

				using var bounded = new PreviewReadStream(raw, options.MaxImageHeaderReadBytes, cancellationToken);
				using var codec = SKCodec.Create(bounded);
				if (codec is null)
					return null;

				var info = codec.Info;
				if (info.Width <= 0 || info.Height <= 0)
					return null;

				var swap = codec.EncodedOrigin >= SKEncodedOrigin.LeftTop;
				var width = swap ? info.Height : info.Width;
				var height = swap ? info.Width : info.Height;
				return new MediaMetadata(width, height, null);
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
			{
				return null;
			}
		}

		private static bool TryGetStat(string fullPath, out PosixStat stat)
			=> PosixNative.TryStat(PosixNative.AtFdCwd, fullPath, 0, out stat);

		private bool TryGetCached(string fullPath, PosixStat stamp, out MediaMetadata? value)
		{
			if (options.MaxCacheEntries == 0)
			{
				value = null;
				return false;
			}

			lock (cacheGate)
			{
				if (cache.TryGetValue(fullPath, out var entry) && entry.Stamp == stamp)
				{
					value = entry.Value.HasDimensions || entry.Value.HasDuration ? entry.Value : null;
					return true;
				}
			}

			value = null;
			return false;
		}

		private void StoreInCache(string fullPath, PosixStat stamp, MediaMetadata value)
		{
			if (options.MaxCacheEntries == 0)
				return;

			lock (cacheGate)
			{
				if (!cache.ContainsKey(fullPath))
				{
					while (cache.Count >= options.MaxCacheEntries && cacheOrder.Count > 0)
					{
						var oldest = cacheOrder.Dequeue();
						cache.Remove(oldest);
					}

					cacheOrder.Enqueue(fullPath);
				}

				cache[fullPath] = (stamp, value);
			}
		}

		private void RemoveFromCache(string fullPath)
		{
			lock (cacheGate)
				cache.Remove(fullPath);
		}

		public void Dispose()
		{
			if (Interlocked.Exchange(ref disposed, 1) != 0)
				return;

			concurrencyGate.Dispose();
			GC.SuppressFinalize(this);
		}
	}
}
