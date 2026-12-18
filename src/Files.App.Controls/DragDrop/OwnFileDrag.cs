// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Files.App.Controls.DragDrop
{
	/// <summary>
	/// Decides which drops are the drop of a drag that this window started itself with the X11 drag source. On X11 such a drag arrives at the
	/// window as a drop from another application, and reading its data would block, so the items come from the drag.
	/// </summary>
	/// <remarks>
	/// A drop is bound to the drag by its session (the data view of the drop, one object for all events of a drop), and only while the host
	/// reports the drag as running, which it does only while this application owns the XDND selection. A drop from another program never
	/// sees the items of an earlier drag, whatever time has passed.
	/// </remarks>
	public sealed class OwnFileDrag
	{
		private readonly object _gate = new();
		private readonly ConditionalWeakTable<object, IReadOnlyList<string>> _boundItems = new();

		/// <summary>
		/// Gets the items of the own drag that <paramref name="dropSession"/> belongs to, or null when the drop is not the one of an own drag.
		/// </summary>
		/// <param name="dropSession">An object that stays the same for all events of one drop (its data view).</param>
		/// <param name="runningDragPaths">The items of the drag that this application runs right now, or null when none runs.</param>
		public IReadOnlyList<string>? ItemsForDrop(object dropSession, IReadOnlyList<string>? runningDragPaths)
		{
			lock (_gate)
			{
				if (_boundItems.TryGetValue(dropSession, out var bound))
					return bound;

				if (runningDragPaths is null)
					return null;

				_boundItems.Add(dropSession, runningDragPaths);
				return runningDragPaths;
			}
		}
	}
}
