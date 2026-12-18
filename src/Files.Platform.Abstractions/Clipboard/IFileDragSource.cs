// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Files.Platform.Abstractions.Clipboard
{
	/// <summary>
	/// The result of dragging files out of the application window.
	/// </summary>
	public enum FileDragOutcome
	{
		/// <summary>The drag ended without a drop on another application (cancelled, dropped on nothing, or unsupported).</summary>
		None,

		/// <summary>The receiving application accepted the files as a copy.</summary>
		Copy,

		/// <summary>The receiving application accepted the files as a move.</summary>
		Move,
	}

	/// <summary>
	/// The modifier keys held while files are dragged.
	/// </summary>
	[System.Flags]
	public enum FileDragModifiers
	{
		None = 0,
		Control = 1,
		Shift = 2,
		Alt = 4,
	}

	/// <summary>
	/// Offers files to other applications while the user drags them over windows outside this application.
	/// </summary>
	public interface IFileDragSource
	{
		/// <summary>
		/// Gets whether dragging files to other applications is supported in this session.
		/// </summary>
		bool IsDragSupported { get; }

		/// <summary>
		/// Gets the modifier keys held during the drag that is running, as the display server reports them. A drag from the window of this
		/// application reaches its drop targets as a drop from another application, without modifier keys.
		/// </summary>
		FileDragModifiers HeldModifiers { get; }

		/// <summary>
		/// Gets the items of the drag that this application runs right now and whose data it offers, or null when there is none. It is
		/// null as soon as another application takes the drag data over, so a drop that has another source is never taken for this drag.
		/// </summary>
		IReadOnlyList<string>? RunningDragPaths { get; }

		/// <summary>
		/// Reads the files that the source of a drag from another application offers, for a drop on a window of this application. Call it
		/// while the drag is over the window: the source gives the data up when the drop is finished. The data is read with a short time
		/// limit and treated as untrusted (local <c>file:</c> addresses only, limited in size and count).
		/// </summary>
		/// <returns>The absolute paths, empty when the source offers none or does not answer in time; null when this host cannot read them.</returns>
		Task<IReadOnlyList<string>?> ReadDroppedFilesAsync(CancellationToken cancellationToken = default);

		/// <summary>
		/// Tracks the pointer while the primary button is held and drops <paramref name="paths"/> on the application under it, if any.
		/// Windows of this process are ignored, because in-app drags are handled by the UI framework.
		/// </summary>
		Task<FileDragOutcome> DragFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default);
	}
}
