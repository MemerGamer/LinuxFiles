// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.App.Utils.Storage
{
	public sealed partial class StorageHistoryWrapper : IDisposable
	{
		private int index = -1;

		private List<IStorageHistory> histories = [];

		public bool CanRedo() => index + 1 < histories.Count;
		public bool CanUndo() => index >= 0 && histories.Count > 0;

		public IStorageHistory GetCurrentHistory() => histories[index];

		public void AddHistory(IStorageHistory? history)
		{
			if (history is not null)
			{
				++index;
				histories.Insert(index, history);
				histories.RemoveRange(index + 1, histories.Count - index - 1);
			}
		}

		/// <summary>Removes one operation, and leaves those before and after it.</summary>
		public void RemoveHistory(IStorageHistory history)
		{
			var position = histories.IndexOf(history);
			if (position < 0)
				return;

			histories.RemoveAt(position);
			if (position <= index)
				--index;
		}

		/// <summary>Makes an operation that is not in effect the next one to redo.</summary>
		public void MarkUndone(IStorageHistory history)
		{
			// Another operation may have been added meanwhile. Redo cannot reach this one below it, and undo must not
			if (CanUndo() && ReferenceEquals(histories[index], history))
				--index;
			else
				RemoveHistory(history);
		}

		public void IncreaseIndex() => ++index;

		public void Dispose()
		{
			histories.Clear();
			index = -1;
		}
	}
}
