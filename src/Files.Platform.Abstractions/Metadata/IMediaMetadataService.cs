// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Threading;
using System.Threading.Tasks;

namespace Files.Platform.Abstractions.Metadata
{
	/// <summary>
	/// Lightweight media dimensions and duration read from file headers without full decoding.
	/// </summary>
	public sealed record MediaMetadata(int? Width, int? Height, TimeSpan? Duration)
	{
		/// <summary>Gets an empty metadata instance.</summary>
		public static MediaMetadata Empty { get; } = new(null, null, null);

		/// <summary>Gets whether valid positive dimensions were found.</summary>
		public bool HasDimensions => Width is > 0 && Height is > 0;

		/// <summary>Gets whether a valid positive duration was found.</summary>
		public bool HasDuration => Duration is { Ticks: > 0 };
	}

	/// <summary>
	/// Reads image dimensions and audio/video duration off the UI thread with caching, timeouts, and cancellation.
	/// </summary>
	public interface IMediaMetadataService
	{
		/// <summary>
		/// Returns media metadata for <paramref name="path"/>, or <see langword="null"/> when the file is not
		/// a supported media/image format, cannot be read safely, or times out.
		/// </summary>
		Task<MediaMetadata?> GetMetadataAsync(string path, CancellationToken cancellationToken = default);
	}
}
