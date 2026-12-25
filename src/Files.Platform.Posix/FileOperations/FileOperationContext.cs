// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Files.Platform.Abstractions.FileOperations;
using Files.Platform.Posix.Native;

namespace Files.Platform.Posix.FileOperations
{
	/// <summary>
	/// Mutable state shared by every step of one batch operation.
	/// </summary>
	internal sealed class FileOperationContext
	{
		private readonly FileOperationOptions _options;
		private ConflictResolution? _sticky;
		private long _itemsTotal;
		private long _bytesTotal;

		public FileOperationContext(FileOperationOptions? options, CancellationToken cancellationToken, PosixFileOperationsHooks? hooks = null)
		{
			Hooks = hooks;
			_options = options ?? new FileOperationOptions();
			CancellationToken = cancellationToken;
		}

		public PosixFileOperationsHooks? Hooks { get; }

		public CancellationToken CancellationToken { get; }

		/// <summary>The mounts when the operation first needed them.</summary>
		public MountTable Mounts => _mounts ??= MountTable.Load();

		private MountTable? _mounts;

		/// <summary>The destination folder as the caller gave it, and without links on the way.</summary>
		public (string Given, string Canonical)? Destination { get; set; }

		/// <summary>Remembers temporary files that could not be removed; null when nothing is remembered.</summary>
		public LeftoverFiles? Leftovers { get; init; }

		/// <summary>Whether the destination is on a server, which may notice only at the end that a file does not fit.</summary>
		public bool ToServer => _toServer ??= Destination is { } destination
			&& (Hooks?.IsServer is { } isServer ? isServer(destination.Canonical) : Mounts.IsServer(destination.Canonical));

		private bool? _toServer;

		/// <summary>Notes a temporary file at the given path, under all names it may have.</summary>
		public LeftoverFiles.Note? NoteTemporary(string path, params string[] names)
		{
			if (Leftovers is null || Destination is not { } destination)
				return null;
			var folder = Path.GetFullPath(Path.GetRelativePath(destination.Given, Path.GetDirectoryName(path)!), destination.Canonical);
			return Leftovers.Add(Mounts.GetRoot(destination.Canonical), folder, names);
		}

		public bool FollowSymlinks => _options.FollowSymlinks;

		public bool UserCancelled { get; private set; }

		public bool IsCancelled => UserCancelled || CancellationToken.IsCancellationRequested;

		/// <summary>The destination folder that was being filled when the current item was cancelled.</summary>
		public string? IncompleteFolder { get; set; }

		/// <summary>Whether the current item has replaced existing files.</summary>
		public bool ReplacedFiles { get; set; }

		/// <summary>Whether everything is copied and the drive is still storing it.</summary>
		public bool IsFinishing { get; set; }

		public long ItemsDone { get; private set; }

		public long BytesDone { get; private set; }

		/// <summary>Canonical paths of folders currently being walked through symbolic links, to detect cycles.</summary>
		public HashSet<string> ActiveDirectories { get; } = new(StringComparer.Ordinal);

		/// <summary>Whether the folder a move goes to is known to be stored on its drive.</summary>
		public bool DestinationFolderSynced { get; set; }

		// Destinations of this operation; the key treats names as one that a drive may treat as one (letter case, Unicode form, dots at the end)
		private readonly Dictionary<string, string> _placed = new(StringComparer.OrdinalIgnoreCase);
		private readonly HashSet<string> _placedVariants = new(StringComparer.Ordinal);

		/// <summary>Remembers a file or new folder this operation puts at a destination. Only needed when something may be replaced.</summary>
		public void NotePlaced(string destination)
		{
			if (_options.ConflictResolver is not null && !_placed.TryAdd(GetKey(destination), destination))
				_placedVariants.Add(destination);
		}

		/// <summary>
		/// Whether the existing item at the path was put there by this operation, itself or as part of a new folder. The user agreed to
		/// replace what was there before, never an item of the same operation.
		/// </summary>
		public bool WasPlaced(string destination)
		{
			for (var path = destination; !string.IsNullOrEmpty(path); path = Path.GetDirectoryName(path))
			{
				if (_placed.TryGetValue(GetKey(path), out var placed) &&
					(placed == path || _placedVariants.Contains(path) || IsSameEntry(placed, path)))
					return true;
				if (IsShortName(Path.GetFileName(path)) && IsShortNameOfPlaced(path))
					return true;
			}

			return false;
		}

		private static string GetKey(string path)
		{
			var key = path.Normalize();
			return key.AsSpan().IndexOfAny('.', ' ') < 0 ? key : string.Join('/', key.Split('/').Select(name => name.TrimEnd('.', ' ')));
		}

		/// <summary>Whether FAT may have made this name up for an item with a longer one, such as LONGFI~1.TXT.</summary>
		private static bool IsShortName(string name)
		{
			var tilde = name.IndexOf('~');
			return tilde is > 0 and < 7 && name.Length is > 2 and <= 12 && name.Length > tilde + 1 && char.IsAsciiDigit(name[tilde + 1]);
		}

		private bool IsShortNameOfPlaced(string path)
		{
			var folder = Path.GetDirectoryName(path);
			return _placed.Values.Concat(_placedVariants).Any(placed => Path.GetDirectoryName(placed) == folder && IsSameEntry(placed, path));
		}

		private static bool IsSameEntry(string first, string second)
			=> PosixNative.TryStat(PosixNative.AtFdCwd, first, PosixNative.AtSymlinkNofollow, out var firstStat, out _)
				&& PosixNative.TryStat(PosixNative.AtFdCwd, second, PosixNative.AtSymlinkNofollow, out var secondStat, out _)
				&& PosixNative.SameEntry(firstStat, secondStat);

		public void PathChanged(string source, string? destination, bool recursive = false, bool xattrStale = false)
			=> _options.PathChanged?.Invoke(source, destination, recursive, xattrStale);

		public void AddTotals(long items, long bytes)
		{
			_itemsTotal += items;
			_bytesTotal += bytes;
		}

		public void ItemDone(string path)
		{
			ItemsDone++;
			Report(path);
		}

		public void AddBytes(long bytes, string path)
		{
			BytesDone += bytes;
			Report(path);
		}

		/// <summary>Raises the processed counters to at least the given values so totals are reached even for skipped or failed items.</summary>
		public void Reconcile(long items, long bytes)
		{
			ItemsDone = Math.Max(ItemsDone, items);
			BytesDone = Math.Max(BytesDone, bytes);
			Report(null);
		}

		public void Report(string? current)
		{
			_options.Progress?.Report(new FileOperationProgress(
				ItemsDone,
				Math.Max(_itemsTotal, ItemsDone),
				BytesDone,
				Math.Max(_bytesTotal, BytesDone),
				current)
			{
				IsFinishing = IsFinishing,
			});
		}

		/// <summary>Asks the resolver; returns <see langword="null"/> when there is none.</summary>
		public async ValueTask<ConflictResolution?> ResolveAsync(FileConflict conflict)
		{
			if (_sticky is { } sticky)
				return sticky;

			if (_options.ConflictResolver is not { } resolver)
				return null;

			var resolution = await resolver(conflict).ConfigureAwait(false);
			if (resolution.Action == ConflictAction.Cancel)
				UserCancelled = true;
			else if (resolution.ApplyToAll)
				_sticky = resolution;

			return resolution;
		}
	}
}
