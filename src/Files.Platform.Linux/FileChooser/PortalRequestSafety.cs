// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;
using System.Threading;

namespace Files.Platform.Linux.FileChooser
{
	/// <summary>Safety helpers shared by the FileChooser portal request handler.</summary>
	internal static class PortalRequestSafety
	{
		internal const uint SuccessResponse = 0;
		internal const uint CancelledResponse = 1;
		internal const uint OtherResponse = 2;

		/// <summary>Reduces an untrusted suggested name to one file name, never a path.</summary>
		internal static string SanitizeSuggestedName(string? name)
		{
			if (string.IsNullOrWhiteSpace(name) || name.IndexOf('\0') >= 0)
				return string.Empty;

			var leaf = name.Replace('\\', '/');
			leaf = leaf[(leaf.LastIndexOf('/') + 1)..];
			if (leaf is "." or "..")
				return string.Empty;

			// Path.GetFileName also strips platform-specific path components where applicable.
			return Path.GetFileName(leaf);
		}
	}

	/// <summary>Ensures a portal request can emit at most one Response signal.</summary>
	internal sealed class PortalResponseGate
	{
		private int hasResponded;

		/// <summary>Returns true only for the first caller that attempts to respond.</summary>
		internal bool TryRespond() => Interlocked.Exchange(ref hasResponded, 1) == 0;
	}
}
