// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace Files.Platform.Linux.FileChooser
{
	/// <summary>Safety helpers shared by the FileChooser portal request handler. Everything a caller sends is untrusted.</summary>
	public static class PortalRequestSafety
	{
		internal const uint SuccessResponse = 0;
		internal const uint CancelledResponse = 1;
		internal const uint OtherResponse = 2;

		/// <summary>The longest file name Linux accepts, in bytes.</summary>
		public const int MaxFileNameBytes = 255;

		/// <summary>The longest absolute path accepted from a caller, in bytes.</summary>
		public const int MaxPathBytes = 4096;

		/// <summary>The longest title, app id or label shown to the user, in characters.</summary>
		public const int MaxTextLength = 256;

		/// <summary>Reduces an untrusted suggested name to one file name, never a path. Returns empty when nothing safe is left.</summary>
		public static string SanitizeSuggestedName(string? name)
		{
			if (string.IsNullOrWhiteSpace(name))
				return string.Empty;

			// NUL and other control characters never belong in a name a user is asked to confirm.
			foreach (var c in name)
			{
				if (char.IsControl(c) || IsBidiControl(c))
					return string.Empty;
			}

			var leaf = name.Replace('\\', '/');
			leaf = leaf[(leaf.LastIndexOf('/') + 1)..];
			if (string.IsNullOrWhiteSpace(leaf) || leaf is "." or "..")
				return string.Empty;

			if (Encoding.UTF8.GetByteCount(leaf) > MaxFileNameBytes)
				return string.Empty;

			return leaf;
		}

		/// <summary>
		/// Makes caller text safe to show as plain text: control and bidirectional override characters are dropped and the length is capped.
		/// </summary>
		public static string CleanText(string? text, int maxLength = MaxTextLength)
		{
			if (string.IsNullOrEmpty(text))
				return string.Empty;

			var builder = new StringBuilder(Math.Min(text.Length, maxLength));
			foreach (var rune in text.EnumerateRunes())
			{
				if (builder.Length + rune.Utf16SequenceLength > maxLength)
					break;
				if (Rune.IsControl(rune) || (rune.IsBmp && IsBidiControl((char)rune.Value)) || rune.Value == 0xFFFD)
					continue;
				builder.Append(rune.ToString());
			}

			return builder.ToString().Trim();
		}

		/// <summary>Removes the mnemonic underscores of an accept label (<c>_Open</c> becomes <c>Open</c>, <c>__</c> becomes <c>_</c>).</summary>
		public static string StripMnemonic(string? label)
		{
			var clean = CleanText(label);
			if (clean.Length == 0 || !clean.Contains('_'))
				return clean;

			var builder = new StringBuilder(clean.Length);
			for (var i = 0; i < clean.Length; i++)
			{
				if (clean[i] != '_')
				{
					builder.Append(clean[i]);
				}
				else if (i + 1 < clean.Length && clean[i + 1] == '_')
				{
					builder.Append('_');
					i++;
				}
			}

			return builder.ToString().Trim();
		}

		/// <summary>
		/// Decodes a null-terminated byte path (<c>ay</c>) into an absolute, normalized path, or returns false when it is not one.
		/// </summary>
		public static bool TryDecodePath(byte[]? bytes, out string path)
		{
			path = string.Empty;
			if (bytes is null || bytes.Length == 0 || bytes.Length > MaxPathBytes + 1)
				return false;

			var length = bytes.Length;
			if (bytes[length - 1] == 0)
				length--;
			if (length == 0 || Array.IndexOf(bytes, (byte)0, 0, length) >= 0)
				return false;

			string text;
			try
			{
				text = new UTF8Encoding(false, true).GetString(bytes, 0, length);
			}
			catch (ArgumentException)
			{
				return false;
			}

			return TryNormalizeAbsolutePath(text, out path);
		}

		/// <summary>Normalizes an absolute path (removes <c>.</c>, <c>..</c> and repeated separators). Returns false for anything else.</summary>
		public static bool TryNormalizeAbsolutePath(string? text, out string path)
		{
			path = string.Empty;
			if (string.IsNullOrEmpty(text) || text[0] != '/' || text.Length > MaxPathBytes || text.Contains('\0'))
				return false;

			foreach (var c in text)
			{
				if (char.IsControl(c))
					return false;
			}

			path = Path.GetFullPath(text);
			if (path.Length > 1)
				path = path.TrimEnd('/');
			return path.Length > 0;
		}

		/// <summary>Parses the X11 window id of a portal window identifier (<c>x11:1a2b</c>). Returns false for anything else.</summary>
		public static bool TryParseX11Window(string? parentWindow, out ulong windowId)
		{
			windowId = 0;
			const string Prefix = "x11:";
			if (parentWindow is null || !parentWindow.StartsWith(Prefix, StringComparison.Ordinal) || parentWindow.Length > Prefix.Length + 16)
				return false;

			return ulong.TryParse(parentWindow.AsSpan(Prefix.Length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out windowId) && windowId != 0;
		}

		private static bool IsBidiControl(char c) => c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069' or '\u200E' or '\u200F' or '\u061C';
	}

	/// <summary>Ensures a portal request can emit at most one Response.</summary>
	internal sealed class PortalResponseGate
	{
		private int hasResponded;

		/// <summary>Returns true only for the first caller that attempts to respond.</summary>
		internal bool TryRespond() => Interlocked.Exchange(ref hasResponded, 1) == 0;

		/// <summary>Gets whether a response was already claimed.</summary>
		internal bool HasResponded => Volatile.Read(ref hasResponded) != 0;
	}
}
