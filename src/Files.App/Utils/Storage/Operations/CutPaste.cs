// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.App.Utils.Storage
{
	internal static class CutPaste
	{
		/// <summary>
		/// Moves cut items and then empties the clipboard, since the items are no longer where it says. When the move was cancelled or
		/// failed, the clipboard keeps them, so that they can be pasted again. Returns whether the clipboard was emptied.
		/// </summary>
		public static async Task<bool> MoveAsync(Func<Task<ReturnResult>> move, Func<Task> emptyClipboard)
		{
			if (await move() is not ReturnResult.Success)
				return false;

			await emptyClipboard();
			return true;
		}
	}
}
