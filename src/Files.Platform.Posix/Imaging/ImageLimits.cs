// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Abstractions.Imaging;

namespace Files.Platform.Posix.Imaging
{
	/// <summary>How large an image may be. The sizes in a file are only claims, so they are checked before anything is allocated for them.</summary>
	internal static class ImageLimits
	{
		public const long MaxFileBytes = 512L * 1024 * 1024;

		/// <summary>The limit for the pixels, both as they are and turned: other padding can make the result many times larger.</summary>
		public const long MaxPixelBytes = 512L * 1024 * 1024;

		/// <summary>The limit for everything that is in memory at the same time, with the file itself.</summary>
		public const long MaxMemoryBytes = 1024L * 1024 * 1024;

		/// <summary>Whether the rows fit into the limit. It divides, as the product of two sizes from a file can be too large for any number type.</summary>
		public static bool Fits(long rowBytes, int rows, long limit)
			=> rowBytes <= limit / rows;

		public static ImageNotRotatableException TooLarge()
			=> new("The image is too large.");
	}
}
