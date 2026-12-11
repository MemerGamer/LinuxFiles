// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Reflection;

namespace Files.App.Utils.Storage
{
	/// <summary>
	/// Replaces the whole contents of a <see cref="ObservableCollection{T}"/> that is used as a
	/// ListViewBase SelectedItems list with one collection notification, instead of one notification
	/// per item.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Uno's <c>ListViewBase.OnSelectedItemsCollectionChanged</c> runs for every SelectedItems mutation
	/// and re-syncs its private <c>_oldSelectedItems</c> copy of the whole selection plus container
	/// bookkeeping, so a bulk selection of n items costs O(n²) even when the items source answers
	/// Contains/IndexOf from the hash lookup of <see cref="IIndexLookupSource"/>. Official Uno 7.2 ships
	/// SelectAll/SelectRange/DeselectRange on Skia as [Uno.NotImplemented] stubs, so the app cannot use a
	/// single bulk API and has to change notifications instead.
	/// </para>
	/// <para>
	/// This class fills the ObservableCollection's underlying list directly (bypassing the per-item
	/// notifications) and then raises the stored CollectionChanged delegates exactly once, with a
	/// notification describing the requested change. Uno's handler derives its container bookkeeping from
	/// the notification's items, not from the collection, so the notification only needs to carry the
	/// items whose realized containers must change selection state; unrealized items have no container to
	/// update. The handler still reads the collection itself for the authoritative selection, so the end
	/// state of every Uno structure (SelectedItems, _oldSelectedItems, SelectedIndex, realized container
	/// IsSelected, SelectionChanged subscribers) matches the per-item mutation.
	/// </para>
	/// <para>
	/// The scope resolves the framework internals by name ("items" on Collection&lt;T&gt;,
	/// "CollectionChanged" on ObservableCollection&lt;T&gt;) and verifies that the expected subscriber
	/// (the ListViewBase) is really wired to the event; anything unexpected returns null from
	/// <see cref="Begin"/> and the caller must fall back to the per-item mutation. PropertyChanged
	/// notifications (Count/indexer) are not raised for the replacement; nothing subscribes to those on
	/// a ListViewBase SelectedItems list.
	/// </para>
	/// </remarks>
	public sealed class SelectedItemsBatch
	{
		// Resolved once per process; null when the runtime's private shape is not what we expect.
		// Collection<T> declares "items" as IList<T> (it holds a List<T> at runtime).
		private static readonly FieldInfo? InnerListField =
			FindField(typeof(ObservableCollection<object>), "items", typeof(IList<object>));

		private static readonly FieldInfo? CollectionChangedField =
			FindField(typeof(ObservableCollection<object>), "CollectionChanged", typeof(NotifyCollectionChangedEventHandler));

		private readonly ObservableCollection<object> _collection;
		private readonly List<object> _innerList;
		private readonly NotifyCollectionChangedEventHandler _handlers;
		private bool _completed;

		private SelectedItemsBatch(ObservableCollection<object> collection, List<object> innerList, NotifyCollectionChangedEventHandler handlers)
		{
			_collection = collection;
			_innerList = innerList;
			_handlers = handlers;
		}

		/// <summary>
		/// Starts a batch replacement over the collection. Returns null when the collection is null, the
		/// framework internals are not available, or <paramref name="expectedSubscriber"/> is not among the
		/// subscribed CollectionChanged handlers.
		/// </summary>
		public static SelectedItemsBatch? Begin(ObservableCollection<object>? collection, object expectedSubscriber)
		{
			if (collection is null || expectedSubscriber is null)
				return null;

			if (InnerListField is null || CollectionChangedField is null)
				return null;

			if (InnerListField.GetValue(collection) is not List<object> innerList)
				return null;

			if (CollectionChangedField.GetValue(collection) is not NotifyCollectionChangedEventHandler handlers)
				return null;

			// The subscriber that consumes the single notification must be wired to this event; the
			// delegate target is the ListViewBase instance that subscribed in its constructor.
			foreach (var handler in handlers.GetInvocationList())
			{
				if (ReferenceEquals(handler.Target, expectedSubscriber))
					return new SelectedItemsBatch(collection, innerList, handlers);
			}

			return null;
		}

		/// <summary>
		/// Replaces the collection's contents with <paramref name="finalContents"/> and raises exactly one
		/// CollectionChanged notification. Returns false when the batch was already completed.
		/// </summary>
		/// <param name="finalContents">The full contents the collection must hold afterwards.</param>
		/// <param name="notificationNewItems">The added items the notification should describe (realized items).</param>
		/// <param name="notificationOldItems">The removed items the notification should describe (realized items).</param>
		public bool Complete(IList<object> finalContents, IList<object> notificationNewItems, IList<object> notificationOldItems)
		{
			if (_completed)
				return false;

			_completed = true;

			_innerList.Clear();
			for (var i = 0; i < finalContents.Count; i++)
				_innerList.Add(finalContents[i]);

			// The IList-taking ctor overloads only apply to types implementing the NON-generic IList;
			// an IList<object> argument silently binds to the single-item (object) overloads and the whole
			// list would reach the subscriber wrapped as one changed item. object[] implements IList.
			object[] newItems = notificationNewItems.Cast<object>().ToArray();
			object[] oldItems = notificationOldItems.Cast<object>().ToArray();

			NotifyCollectionChangedEventArgs args;
			if (newItems.Length > 0 && oldItems.Length > 0)
			{
				args = new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Replace, newItems, oldItems);
			}
			else if (newItems.Length > 0)
			{
				args = new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, newItems);
			}
			else
			{
				// Removals only (and the empty case): describe the removals so the subscriber updates
				// the realized containers; with neither list populated nothing observed changes anyway.
				args = new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, oldItems, -1);
			}

			// Deliver the one notification to every subscriber exactly like the collection itself would.
			_handlers.Invoke(_collection, args);
			return true;
		}

		private static FieldInfo? FindField(Type? startType, string name, Type expectedType)
		{
			try
			{
				for (var current = startType; current is not null; current = current.BaseType)
				{
					var field = current.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
					if (field is not null && expectedType.IsAssignableFrom(field.FieldType))
						return field;
				}
			}
			catch (Exception)
			{
				// Reflection is best-effort: callers fall back to the per-item mutation.
			}

			return null;
		}
	}
}
