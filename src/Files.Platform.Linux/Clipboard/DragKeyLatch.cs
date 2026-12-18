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

		/// <summary>
		/// Takes a sample of the pointer state. Only samples with the button down count: the drop is handled after the button went up,
		/// and keys let go of a moment after the button must still count for it.
		/// </summary>
		public void Observe(uint mask, bool buttonDown)
		{
			if (buttonDown)
				_mask = (int)mask;
		}

		/// <summary>Forgets the keys of the previous drag.</summary>
		public void Reset() => _mask = 0;
	}
}
