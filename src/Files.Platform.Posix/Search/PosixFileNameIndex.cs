// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Abstractions.Search;
using Files.Platform.Posix.FileOperations;
using Files.Platform.Posix.Native;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SystemEnumeration = System.IO.Enumeration;

namespace Files.Platform.Posix.Search
{
	/// <summary>
	/// A file name index: for every folder below the picked ones, the names in it and the time the folder last changed. A refresh only asks
	/// each folder for that time and lists the ones that changed, so it is much cheaper than walking the tree. Nothing runs while idle
	/// except that refresh every <see cref="RefreshInterval"/>.
	/// </summary>
	public sealed class PosixFileNameIndex : IFileNameIndex, IDisposable
	{
		/// <summary>Beyond this many names the folder being scanned is not indexed, which bounds memory and disk use.</summary>
		public const int DefaultMaxEntries = 3_000_000;

		/// <summary>How long suggestions keep answering from the index before a refresh is started behind them.</summary>
		private static readonly TimeSpan SuggestionStaleness = TimeSpan.FromSeconds(30);

		private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(10);

		/// <summary>A refresh usually ends within this time, and waiting for it is much quicker than walking the disk.</summary>
		private static readonly TimeSpan ScanWait = TimeSpan.FromSeconds(2);

		/// <summary>Folder times have the granularity of the kernel tick, so a folder changed this recently is listed again next time.</summary>
		private static readonly TimeSpan RacyWindow = TimeSpan.FromSeconds(2);

		private static readonly byte[] Magic = "LFNI"u8.ToArray();
		private const int FormatVersion = 1;

		private readonly Func<string> _filePath;
		private readonly int _maxEntries;
		private readonly string _mountInfoPath;
		private readonly SemaphoreSlim _scanGate = new(1, 1);
		private readonly object _stateLock = new();

		private FileNameIndexOptions _options = new();
		private CancellationTokenSource _generation = new();
		private IndexData? _data;
		private Timer? _timer;
		private DateTime _refreshedUtc;
		private int _backgroundRefresh;
		private bool _isScanning;
		private IReadOnlyList<string> _notIndexed = [];

		public PosixFileNameIndex(Func<string> filePath, int maxEntries = DefaultMaxEntries, string mountInfoPath = "/proc/self/mountinfo")
		{
			_filePath = filePath;
			_maxEntries = maxEntries;
			_mountInfoPath = mountInfoPath;
		}

		/// <inheritdoc/>
		public event EventHandler? StatusChanged;

		/// <inheritdoc/>
		public FileNameIndexStatus Status
		{
			get
			{
				lock (_stateLock)
				{
					var data = _data;
					long disk = 0;
					try
					{
						var file = new FileInfo(_filePath());
						disk = file.Exists ? file.Length : 0;
					}
					catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
					{
					}

					return new FileNameIndexStatus
					{
						IsScanning = _isScanning,
						Entries = data?.Entries ?? 0,
						DiskBytes = disk,
						UpdatedUtc = data is null || _refreshedUtc == DateTime.MinValue ? null : _refreshedUtc,
						NotIndexed = _notIndexed,
					};
				}
			}
		}

		/// <inheritdoc/>
		public void Configure(FileNameIndexOptions options)
		{
			ArgumentNullException.ThrowIfNull(options);

			CancellationToken token;
			lock (_stateLock)
			{
				if (options.Enabled == _options.Enabled && options.IncludeHidden == _options.IncludeHidden && options.Folders.SequenceEqual(_options.Folders))
					return;

				_options = options with { Folders = [.. options.Folders] };
				_generation.Cancel();
				_generation = new CancellationTokenSource();
				token = _generation.Token;

				_timer?.Dispose();
				_timer = null;
				_notIndexed = [];
				if (!options.Enabled)
				{
					_data = null;
					_refreshedUtc = default;
				}
				else
				{
					_timer = new Timer(_ => RefreshInBackground(), null, RefreshInterval, RefreshInterval);
				}
			}

			if (!options.Enabled)
			{
				StatusChanged?.Invoke(this, EventArgs.Empty);
				return;
			}

			_ = Task.Run(() => RefreshQuietlyAsync(token));
		}

		/// <inheritdoc/>
		public async Task RefreshAsync(CancellationToken cancellationToken = default)
		{
			FileNameIndexOptions options;
			CancellationTokenSource linked;
			lock (_stateLock)
			{
				options = _options;
				linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _generation.Token);
			}

			using (linked)
			{
				if (!options.Enabled)
					return;

				await _scanGate.WaitAsync(linked.Token).ConfigureAwait(false);
				try
				{
					SetScanning(true);
					await Task.Run(() => Scan(options, linked.Token), linked.Token).ConfigureAwait(false);
				}
				finally
				{
					SetScanning(false);
					_scanGate.Release();
				}
			}
		}

		/// <inheritdoc/>
		public async Task DeleteAsync()
		{
			lock (_stateLock)
			{
				_options = new FileNameIndexOptions();
				_generation.Cancel();
				_generation = new CancellationTokenSource();
				_timer?.Dispose();
				_timer = null;
				_data = null;
				_notIndexed = [];
			}

			// A scan that is still unwinding must not write the file back afterwards
			await _scanGate.WaitAsync().ConfigureAwait(false);
			try
			{
				lock (_stateLock)
				{
					_data = null;
					_refreshedUtc = default;
				}

				var path = _filePath();
				File.Delete(path);
				File.Delete(path + ".new");
			}
			catch (Exception ex) when (ex is DirectoryNotFoundException)
			{
			}
			finally
			{
				_scanGate.Release();
			}

			StatusChanged?.Invoke(this, EventArgs.Empty);
		}

		public void Dispose()
		{
			lock (_stateLock)
			{
				_generation.Cancel();
				_timer?.Dispose();
				_timer = null;
			}
		}

		/// <summary>
		/// Returns the matching paths below <paramref name="rootPath"/>, shallowest first, or <see langword="null"/> when the index cannot
		/// answer. The paths are candidates: the caller checks that they still exist.
		/// </summary>
		internal IEnumerable<string>? TryFind(string rootPath, string pattern, FileSearchOptions options, CancellationToken cancellationToken)
		{
			IndexData? data;
			lock (_stateLock)
				data = _data;

			if (data is null || options.SearchContent || (options.IncludeHidden && !data.IncludeHidden))
				return null;

			var root = Normalize(rootPath);
			if (root is null || !data.Folders.ContainsKey(root))
				return null;

			if (options.AllowStaleIndex && DateTime.UtcNow - _refreshedUtc > SuggestionStaleness)
				RefreshInBackground();

			return Find(data, root, pattern, options, cancellationToken);
		}

		/// <summary>
		/// Brings the folder and everything below it up to date, so that a full search misses nothing. Returns <see langword="false"/> when
		/// the index cannot promise that, so that the caller walks the disk: the folder is not indexed, a long scan is running, or scans
		/// leave out a mount below the folder.
		/// </summary>
		internal async Task<bool> RefreshFolderAsync(string rootPath, CancellationToken cancellationToken)
		{
			var root = Normalize(rootPath);
			if (root is null || !IsIndexed(root, out _))
				return false;

			// A scan of a large tree can take longer than the search is allowed to
			if (!await _scanGate.WaitAsync(ScanWait, cancellationToken).ConfigureAwait(false))
				return false;

			try
			{
				return await Task.Run(() =>
				{
					if (!IsIndexed(root, out var data))
						return false;

					var mounts = LoadMounts();
					var prefix = root.EndsWith('/') ? root : root + "/";
					if (mounts.Any(x => x.Key.StartsWith(prefix, StringComparison.Ordinal) && IsSkippedFileSystem(x.Value)))
						return false;

					var seen = new Dictionary<string, Folder>(StringComparer.Ordinal);
					var entries = 0L;
					var complete = ScanTree(root, data.IncludeHidden, data.Folders, seen, ref entries, mounts, cancellationToken);
					var known = data.Folders.Keys.Where(x => x == root || x.StartsWith(prefix, StringComparison.Ordinal));
					if (complete && !HasChanged(data.Folders, known.Count(), seen))
						return true;

					var folders = new Dictionary<string, Folder>(data.Folders, StringComparer.Ordinal);
					foreach (var path in known)
						folders.Remove(path);
					if (complete)
					{
						foreach (var (path, folder) in seen)
							folders[path] = folder;
					}

					Publish(data, new IndexData(data.IncludeHidden, folders));
					return complete;
				}, cancellationToken).ConfigureAwait(false);
			}
			finally
			{
				_scanGate.Release();
			}
		}

		private bool IsIndexed(string root, [NotNullWhen(true)] out IndexData? data)
		{
			lock (_stateLock)
				data = _data;

			return data is not null && data.Folders.ContainsKey(root);
		}

		private void Publish(IndexData previous, IndexData next)
		{
			lock (_stateLock)
			{
				// Turned off or deleted while the folder was being read
				if (ReferenceEquals(_data, previous))
					_data = next;
			}
		}

		private void RefreshInBackground()
		{
			if (Interlocked.Exchange(ref _backgroundRefresh, 1) == 1)
				return;

			CancellationToken token;
			lock (_stateLock)
				token = _generation.Token;

			_ = Task.Run(async () =>
			{
				try
				{
					await RefreshQuietlyAsync(token).ConfigureAwait(false);
				}
				finally
				{
					Interlocked.Exchange(ref _backgroundRefresh, 0);
				}
			});
		}

		private async Task RefreshQuietlyAsync(CancellationToken token)
		{
			try
			{
				await RefreshAsync(token).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				// Searches fall back to walking the disk
			}
		}

		private void SetScanning(bool value)
		{
			lock (_stateLock)
				_isScanning = value;

			StatusChanged?.Invoke(this, EventArgs.Empty);
		}

		private void Scan(FileNameIndexOptions options, CancellationToken token)
		{
			IndexData? previous;
			lock (_stateLock)
				previous = _data;

			// Start from the file of the last run: unchanged folders are not listed again, and searches work while catching up
			if (previous is null && Load(options) is { } loaded)
			{
				previous = loaded;
				lock (_stateLock)
				{
					token.ThrowIfCancellationRequested();
					_data = loaded;
					_refreshedUtc = DateTime.MinValue;
				}

				StatusChanged?.Invoke(this, EventArgs.Empty);
			}

			var reusable = previous is not null && previous.IncludeHidden == options.IncludeHidden
				? previous.Folders
				: new Dictionary<string, Folder>(StringComparer.Ordinal);
			var folders = new Dictionary<string, Folder>(reusable.Count, StringComparer.Ordinal);
			var notIndexed = new List<string>();
			var mounts = LoadMounts();
			var entries = 0L;

			// Parents first, so a picked folder inside another one is read only once
			foreach (var picked in options.Folders.OrderBy(x => x.Length))
			{
				var root = Normalize(picked);
				if (root is null)
				{
					notIndexed.Add(picked);
					continue;
				}

				if (folders.ContainsKey(root))
					continue;

				var tree = folders.Count == 0 ? folders : new Dictionary<string, Folder>(StringComparer.Ordinal);
				var before = entries;
				if (ScanTree(root, options.IncludeHidden, reusable, tree, ref entries, mounts, token))
				{
					if (tree != folders)
					{
						foreach (var (path, folder) in tree)
							folders[path] = folder;
					}
				}
				else
				{
					if (tree == folders)
						folders.Clear();
					entries = before;
					notIndexed.Add(picked);
				}
			}

			// Keeping the old data when nothing changed lets the new copy go at once, instead of after the next refresh
			var changed = previous is null || previous.IncludeHidden != options.IncludeHidden || HasChanged(previous.Folders, previous.Folders.Count, folders);
			var data = changed ? new IndexData(options.IncludeHidden, folders) : previous!;

			lock (_stateLock)
			{
				token.ThrowIfCancellationRequested();
				_data = data;
				_notIndexed = notIndexed;
				_refreshedUtc = DateTime.UtcNow;
			}

			if (changed || !File.Exists(_filePath()))
				Save(data, token);
		}

		/// <summary>Whether a scan found anything else than the <paramref name="count"/> folders known before. Unchanged folders are reused as they are.</summary>
		private static bool HasChanged(Dictionary<string, Folder> known, int count, Dictionary<string, Folder> seen)
			=> count != seen.Count || seen.Any(x => !known.TryGetValue(x.Key, out var old) || !ReferenceEquals(old, x.Value));

		/// <summary>Reads the tree below <paramref name="root"/>. False when the root cannot be read or the tree is too large.</summary>
		private bool ScanTree(string root, bool includeHidden, Dictionary<string, Folder> reusable, Dictionary<string, Folder> result,
			ref long entries, IReadOnlyDictionary<string, string> mounts, CancellationToken token)
		{
			// Known folders keep their path string, so that refreshing a large tree does not make a new one for each
			var knownPaths = reusable.GetAlternateLookup<ReadOnlySpan<char>>();
			var buffer = new char[4096];
			var pending = new Queue<string>();
			pending.Enqueue(root);
			while (pending.TryDequeue(out var path))
			{
				token.ThrowIfCancellationRequested();

				// Never through a link: the root was resolved, and links below it are listed as names only
				if (!PosixNative.TryStat(PosixNative.AtFdCwd, path, PosixNative.AtSymlinkNofollow, out var stat) || !stat.IsDirectory)
				{
					if (path == root)
						return false;
					continue;
				}

				var modified = stat.ModifiedSeconds * 1_000_000_000 + stat.ModifiedNanoseconds;
				if (!reusable.TryGetValue(path, out var folder) || folder.Modified != modified)
				{
					var remaining = _maxEntries - entries;
					folder = ReadFolder(path, modified, includeHidden, remaining, token, out var overCap);
					if (overCap)
						return false;
					if (folder is null)
					{
						if (path == root)
							return false;
						continue;
					}
				}

				result[path] = folder;
				entries += folder.Count;
				if (entries > _maxEntries)
					return false;

				foreach (var name in folder.Subfolders)
				{
					var separator = path.EndsWith('/') ? "" : "/";
					string? child = null;
					if (path.Length + separator.Length + name.Length <= buffer.Length)
					{
						path.CopyTo(buffer);
						separator.CopyTo(buffer.AsSpan(path.Length));
						name.CopyTo(buffer.AsSpan(path.Length + separator.Length));
						knownPaths.TryGetValue(buffer.AsSpan(0, path.Length + separator.Length + name.Length), out child, out _);
					}

					child ??= path + separator + name;
					if (!mounts.TryGetValue(child, out var type) || !IsSkippedFileSystem(type))
						pending.Enqueue(child);
				}
			}

			return true;
		}

		private static Folder? ReadFolder(string path, long modified, bool includeHidden, long maxEntries, CancellationToken token, out bool overCap)
		{
			overCap = false;
			try
			{
				var names = new StringBuilder("/");
				var subfolders = new List<string>();
				var count = 0;
				var entries = new SystemEnumeration.FileSystemEnumerable<(string Name, bool IsFolder)>(
					path,
					static (ref SystemEnumeration.FileSystemEntry entry) => (entry.FileName.ToString(), entry.IsDirectory && (entry.Attributes & FileAttributes.ReparsePoint) == 0),
					new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false, ReturnSpecialDirectories = false });

				foreach (var (name, isFolder) in entries)
				{
					token.ThrowIfCancellationRequested();

					var hidden = name.StartsWith('.');
					if (hidden && !includeHidden)
						continue;

					count++;
					if (count > maxEntries)
					{
						overCap = true;
						return null;
					}

					names.Append(name).Append('/');

					// Snapshot folders would index every old copy of everything
					if (isFolder && name is not (".snapshots" or ".snapshot" or "#snapshot" or "@Recently-Snapshot" or ".zfs"))
						subfolders.Add(name);
				}

				var recent = DateTime.UnixEpoch.AddTicks(modified / 100) > DateTime.UtcNow - RacyWindow;
				return new Folder(recent ? 0 : modified, names.ToString(), count, [.. subfolders]);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
			{
				return null;
			}
		}

		private static IEnumerable<string> Find(IndexData data, string root, string pattern, FileSearchOptions options, CancellationToken token)
		{
			var wildcard = pattern.AsSpan().IndexOfAny('*', '?') >= 0;
			var matcher = wildcard ? PosixFileSearchService.CreateNameMatcher(pattern) : null;
			if (!wildcard && pattern.Contains('/'))
				yield break;

			var pending = new Queue<(string Path, int Depth)>();
			pending.Enqueue((root, 0));
			while (pending.TryDequeue(out var next))
			{
				token.ThrowIfCancellationRequested();
				if (!data.Folders.TryGetValue(next.Path, out var folder))
					continue;

				var prefix = next.Path.EndsWith('/') ? next.Path : next.Path + "/";
				var names = folder.Names;
				var position = 1;
				while (position < names.Length)
				{
					int start;
					if (matcher is null)
					{
						var hit = names.AsSpan(position).IndexOf(pattern, StringComparison.OrdinalIgnoreCase);
						if (hit < 0)
							break;
						start = names.LastIndexOf('/', position + hit) + 1;
					}
					else
					{
						start = position;
					}

					var end = names.IndexOf('/', start);
					position = end + 1;
					var name = names[start..end];
					if ((matcher is null || matcher(name)) && (options.IncludeHidden || !name.StartsWith('.')))
						yield return prefix + name;
				}

				if (next.Depth < options.MaxDepth)
				{
					foreach (var name in folder.Subfolders)
					{
						if (options.IncludeHidden || !name.StartsWith('.'))
							pending.Enqueue((prefix + name, next.Depth + 1));
					}
				}
			}
		}

		private static string? Normalize(string path)
		{
			if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path))
				return null;

			try
			{
				var resolved = FileSystemEntry.Canonicalize(Path.GetFullPath(path));
				return resolved.Length > 1 ? resolved.TrimEnd('/') : resolved;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
			{
				return null;
			}
		}

		/// <summary>Mount point to file system type.</summary>
		private IReadOnlyDictionary<string, string> LoadMounts()
		{
			var mounts = new Dictionary<string, string>(StringComparer.Ordinal);
			try
			{
				foreach (var line in File.ReadLines(_mountInfoPath))
				{
					var fields = line.Split(' ');
					var separator = Array.IndexOf(fields, "-");
					if (separator > 4 && separator + 1 < fields.Length)
						mounts[fields[4].Replace("\\040", " ").Replace("\\011", "\t").Replace("\\012", "\n").Replace("\\134", "\\")] = fields[separator + 1];
				}
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
			}

			return mounts;
		}

		/// <summary>Network and virtual file systems, which are only indexed when the user picks them.</summary>
		private static bool IsSkippedFileSystem(string type)
			=> type.StartsWith("fuse.", StringComparison.Ordinal) || type is "nfs" or "nfs4" or "cifs" or "smb3" or "smbfs" or "9p" or "ceph"
				or "glusterfs" or "afs" or "ncpfs" or "davfs" or "autofs" or "proc" or "sysfs" or "devtmpfs" or "devpts" or "cgroup" or "cgroup2"
				or "securityfs" or "debugfs" or "tracefs" or "configfs" or "bpf" or "pstore" or "mqueue" or "hugetlbfs" or "fusectl" or "binfmt_misc"
				or "efivarfs" or "ramfs" or "nsfs" or "rpc_pipefs";

		private IndexData? Load(FileNameIndexOptions options)
		{
			try
			{
				using var stream = File.OpenRead(_filePath());
				using var reader = new BinaryReader(stream, Encoding.UTF8);
				if (!reader.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic) || reader.ReadInt32() != FormatVersion)
					return null;

				var includeHidden = reader.ReadBoolean();
				var rootCount = reader.ReadInt32();
				var roots = new List<string>();
				for (var i = 0; i < rootCount; i++)
					roots.Add(reader.ReadString());

				// Built for other settings: scan afresh rather than answer for folders that are no longer picked
				if (includeHidden != options.IncludeHidden || !roots.SequenceEqual(options.Folders))
					return null;

				var count = reader.ReadInt32();
				var folders = new Dictionary<string, Folder>(StringComparer.Ordinal);
				var entries = 0L;
				for (var i = 0; i < count; i++)
				{
					var path = reader.ReadString();
					var modified = reader.ReadInt64();
					var names = reader.ReadString();
					var nameCount = reader.ReadInt32();
					var subfolderCount = reader.ReadInt32();
					entries += nameCount;
					if (entries > _maxEntries || subfolderCount < 0 || subfolderCount > nameCount || names.Length == 0 || names[0] != '/' || names[^1] != '/')
						return null;

					var subfolders = new string[subfolderCount];
					for (var j = 0; j < subfolderCount; j++)
						subfolders[j] = reader.ReadString();

					folders[path] = new Folder(modified, names, nameCount, subfolders);
				}

				return new IndexData(includeHidden, folders);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or FormatException or OverflowException)
			{
				return null;
			}
		}

		private void Save(IndexData data, CancellationToken token)
		{
			FileNameIndexOptions options;
			lock (_stateLock)
				options = _options;

			var path = _filePath();
			var temporary = path + ".new";
			try
			{
				Directory.CreateDirectory(Path.GetDirectoryName(path)!);
				File.Delete(temporary);

				// The names of the user's files are for the user's eyes only
				var mode = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
				if (!OperatingSystem.IsWindows())
					mode.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

				using (var stream = new FileStream(temporary, mode))
				using (var writer = new BinaryWriter(stream, Encoding.UTF8))
				{
					writer.Write(Magic);
					writer.Write(FormatVersion);
					writer.Write(data.IncludeHidden);
					writer.Write(options.Folders.Count);
					foreach (var root in options.Folders)
						writer.Write(root);

					writer.Write(data.Folders.Count);
					foreach (var (folderPath, folder) in data.Folders)
					{
						token.ThrowIfCancellationRequested();
						writer.Write(folderPath);
						writer.Write(folder.Modified);
						writer.Write(folder.Names);
						writer.Write(folder.Count);
						writer.Write(folder.Subfolders.Length);
						foreach (var name in folder.Subfolders)
							writer.Write(name);
					}
				}

				token.ThrowIfCancellationRequested();
				File.Move(temporary, path, overwrite: true);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
			{
				// The index still works from memory; the next run scans again
				try { File.Delete(temporary); }
				catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { }
			}
		}

		/// <summary>One folder: its change time, its names as "/a/b/" (a name cannot contain a slash) and the folders among them.</summary>
		private sealed record Folder(long Modified, string Names, int Count, string[] Subfolders);

		private sealed class IndexData(bool includeHidden, Dictionary<string, Folder> folders)
		{
			public bool IncludeHidden { get; } = includeHidden;

			/// <summary>Never changed after publication, so searches read it without a lock.</summary>
			public Dictionary<string, Folder> Folders { get; } = folders;

			public long Entries { get; } = folders.Values.Sum(x => (long)x.Count);
		}
	}
}
