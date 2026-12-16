// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Files.Platform.Abstractions.Search
{
	/// <summary>What the optional file name index covers.</summary>
	public sealed record FileNameIndexOptions
	{
		/// <summary>Gets whether the index is used at all; it is off unless the user turns it on.</summary>
		public bool Enabled { get; init; }

		/// <summary>Gets the folders the user picked.</summary>
		public IReadOnlyList<string> Folders { get; init; } = [];

		/// <summary>Gets whether hidden files and folders are indexed.</summary>
		public bool IncludeHidden { get; init; }
	}

	/// <summary>The state of the index, for the settings page.</summary>
	public sealed record FileNameIndexStatus
	{
		public bool IsScanning { get; init; }

		/// <summary>Gets the number of indexed files and folders.</summary>
		public long Entries { get; init; }

		/// <summary>Gets the size of the index file in bytes; zero when there is none.</summary>
		public long DiskBytes { get; init; }

		public DateTime? UpdatedUtc { get; init; }

		/// <summary>Gets the picked folders that are searched the slow way: missing, unreadable or too large to index.</summary>
		public IReadOnlyList<string> NotIndexed { get; init; } = [];
	}

	/// <summary>
	/// An optional index of the file names below folders the user picks. Network and virtual file systems mounted below those folders are
	/// left out. Searches that the index cannot answer walk the disk as before.
	/// </summary>
	public interface IFileNameIndex
	{
		/// <summary>Raised on a background thread when <see cref="Status"/> changes.</summary>
		event EventHandler? StatusChanged;

		FileNameIndexStatus Status { get; }

		/// <summary>
		/// Applies the settings. Turning the index on loads it and catches up in the background; turning it off keeps the file, see
		/// <see cref="DeleteAsync"/>.
		/// </summary>
		void Configure(FileNameIndexOptions options);

		/// <summary>Waits until the folders that are configured now have been scanned.</summary>
		Task RefreshAsync(CancellationToken cancellationToken = default);

		/// <summary>Stops indexing and removes the index from memory and disk.</summary>
		Task DeleteAsync();
	}
}
