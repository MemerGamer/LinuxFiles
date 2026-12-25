// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;
using System.Linq;
using Files.Platform.Posix.Native;

namespace Files.Platform.Posix.FileOperations
{
	/// <summary>
	/// Remembers temporary files that could not be removed, because the server or drive was gone, and removes them when something is
	/// copied to that server or drive again.
	/// </summary>
	/// <remarks>
	/// Only files with a note here are removed, never files that merely have such a name: another computer may be uploading right now.
	/// There is one note for each file, in the state folder of the app. It is locked while the file is being written, so another
	/// running copy of the app leaves that file alone, and it stays when the app ends unexpectedly.
	/// </remarks>
	internal sealed class LeftoverFiles(Func<string> getFolder)
	{
		private const string Extension = ".leftover";

		/// <summary>Notes the names a temporary file may have. Null when that is not possible, which must not stop the copy.</summary>
		public Note? Add(string root, string folder, params string[] names)
		{
			try
			{
				var notes = Directory.CreateDirectory(getFolder()).FullName;
				var stream = new FileStream(Path.Combine(notes, Guid.NewGuid().ToString("N") + Extension), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
				using (var writer = new StreamWriter(stream, leaveOpen: true))
					writer.Write(string.Join('\0', [root, folder, .. names]));
				return new Note(stream);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				return null;
			}
		}

		/// <summary>Removes what is left on the drive or server with the given root, which has to be connected.</summary>
		public void RemoveFrom(string root)
		{
			string[] notes;
			try
			{
				notes = Directory.GetFiles(getFolder(), "*" + Extension);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				return;
			}

			foreach (var path in notes)
			{
				try
				{
					using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
					using var reader = new StreamReader(stream);
					var note = reader.ReadToEnd().Split('\0');
					if (note.Length < 3 || (note[0] == root && note[2..].All(name => TryRemove(note[1], name))))
						File.Delete(path);
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
					// Being written, or the server does not let us: next time
				}
			}
		}

		private static bool TryRemove(string folder, string name)
		{
			try
			{
				using var parent = DirectoryHandle.OpenPath(folder);
				PosixNative.UnlinkAt(parent.Descriptor, name, 0, Path.Combine(folder, name));
				return true;
			}
			catch (FileNotFoundException)
			{
				return true;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				return false;
			}
		}

		/// <summary>The note about one temporary file. Disposing it without <see cref="Forget"/> leaves the file to the next transfer.</summary>
		public sealed class Note(FileStream stream) : IDisposable
		{
			/// <summary>The temporary file has got its final name or is gone.</summary>
			public void Forget()
			{
				try
				{
					File.Delete(stream.Name);
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
				}
			}

			public void Dispose() => stream.Dispose();
		}
	}
}
