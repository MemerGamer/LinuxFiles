// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;

namespace Files.App.Controls.DragDrop
{
	/// <summary>
	/// Decides which drops are the drop of a drag that this window started itself with the X11 drag source. On X11 such a drag arrives at the
	/// window as a drop from another application, and reading its data would block, so the items come from the drag.
	/// </summary>
	public sealed class OwnFileDrag
	{
		private static readonly long GraceMilliseconds = 3000;

		private readonly object _gate = new();
		private IReadOnlyList<string>? _paths;
		private long _lastRunningTick;

		/// <summary>
		/// Gets the items of the own drag that <paramref name="dropSession"/> belongs to, or null when the drop is not the one of an own drag.
		/// </summary>
		/// <param name="dropSession">An object that stays the same for all events of one drop (its data view).</param>
		/// <param name="runningDragPaths">The items of the drag that this application runs right now, or null when none runs.</param>
		public IReadOnlyList<string>? ItemsForDrop(object dropSession, IReadOnlyList<string>? runningDragPaths)
		{
			lock (_gate)
			{
				var now = Environment.TickCount64;
				if (runningDragPaths is not null)
				{
					_paths = runningDragPaths;
					_lastRunningTick = now;
					return runningDragPaths;
				}

				// The drop is handled a moment after the drag source returned, so the list stays for a short grace period
				return _paths is not null && now - _lastRunningTick <= GraceMilliseconds ? _paths : null;
			}
		}
	}
}
