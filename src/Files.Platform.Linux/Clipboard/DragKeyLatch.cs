// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.Platform.Linux.Clipboard
{
	/// <summary>
	/// Remembers the modifier keys held during a drag, as sampled from the pointer state of the X server.
	/// </summary>
	internal sealed class DragKeyLatch
	{
		private volatile int _mask;

		/// <summary>Gets the modifier mask (X11 state bits) of the latest sample that counts.</summary>
		public int Mask => _mask;

		/// <summary>Takes a sample of the pointer state.</summary>
		public void Observe(uint mask, bool buttonDown) => _mask = (int)mask;

		/// <summary>Forgets the keys of the previous drag.</summary>
		public void Reset() => _mask = 0;
	}
}
