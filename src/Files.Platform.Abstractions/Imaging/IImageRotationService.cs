// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Files.Platform.Abstractions.Imaging
{
	/// <summary>
	/// Turns image files by a quarter. A file is only replaced by a complete new one, so a failure leaves the original as it was.
	/// </summary>
	public interface IImageRotationService
	{
		/// <summary>Whether files with this extension (with the dot) can be turned.</summary>
		bool CanRotate(string? extension);

		/// <summary>Turns the image a quarter to the right, or to the left.</summary>
		/// <exception cref="ImageNotRotatableException">The file is damaged, or not of a supported kind.</exception>
		/// <exception cref="IOException">The file could not be read or replaced.</exception>
		/// <exception cref="UnauthorizedAccessException">The file or its folder does not permit it, or the file belongs to someone else.</exception>
		Task RotateAsync(string path, bool clockwise, CancellationToken cancellationToken = default);
	}

	/// <summary>The image is damaged, or uses a format or feature that cannot be turned without losing something.</summary>
	public sealed class ImageNotRotatableException(string message, Exception? innerException = null) : Exception(message, innerException);
}
