// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Files.App.Controls.DragDrop
{
	/// <summary>
	/// Reads the files of a drop from another program once per drop and never for longer than a time limit. On X11 the framework reads the
	/// data of such a drop only when a handler asks for it, which can be after the source has taken it back (the source gives it up when
	/// the drop is finished), and it waits for a source that never answers; the host reads it from the drag source itself while the drag is
	/// over the window.
	/// </summary>
	public sealed class ExternalFileDrop
	{
		/// <summary>The time a drop may wait for its files; a source that is slower or silent gives no files, and the window stays usable.</summary>
		public static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(2);

		private readonly object _gate = new();
		private readonly ConditionalWeakTable<object, Task<IReadOnlyList<string>>> _reads = new();

		/// <summary>
		/// Gets whether the files of a drop have to be read from the drag source by the host: only for a drop from another program that
		/// offers a file list, on a framework host that does not deliver the data reliably.
		/// </summary>
		/// <param name="hostReadsFromSource">Whether this host can read from the drag source (X11 with a connection, not Wayland).</param>
		/// <param name="offersUriList">Whether the drop offers <c>text/uri-list</c>.</param>
		/// <param name="isOwnDrag">Whether the drop is the drop of a drag that this window started (its items are known).</param>
		public static bool ShouldReadFromSource(bool hostReadsFromSource, bool offersUriList, bool isOwnDrag)
			=> hostReadsFromSource && offersUriList && !isOwnDrag;

		/// <summary>
		/// Gets the files of <paramref name="dropSession"/>. The first call of a drop starts <paramref name="read"/>, later calls (every
		/// drag-over event and the drop) share its result. Never throws: a read that fails or does not finish within <paramref name="limit"/> gives no files.
		/// </summary>
		/// <param name="dropSession">An object that stays the same for all events of one drop (its data view).</param>
		/// <param name="read">Reads the files from the drag source; it is given a token that is cancelled at the limit.</param>
		/// <param name="limit">The time limit; <see cref="DefaultLimit"/> when null.</param>
		public Task<IReadOnlyList<string>> ItemsForDrop(object dropSession, Func<CancellationToken, Task<IReadOnlyList<string>>> read, TimeSpan? limit = null)
		{
			lock (_gate)
			{
				if (_reads.TryGetValue(dropSession, out var existing))
					return existing;

				var started = ReadWithinLimit(read, limit ?? DefaultLimit);
				_reads.Add(dropSession, started);
				return started;
			}
		}

		private static async Task<IReadOnlyList<string>> ReadWithinLimit(Func<CancellationToken, Task<IReadOnlyList<string>>> read, TimeSpan limit)
		{
			using var cts = new CancellationTokenSource(limit);
			try
			{
				// One timer for both: with a second one the wait could end first and dispose the token before it cancels the read
				return await read(cts.Token).WaitAsync(cts.Token).ConfigureAwait(false);
			}
			catch (Exception)
			{
				// Timeout, cancellation or a broken connection: no files, and the caller goes on
				return [];
			}
		}
	}
}
