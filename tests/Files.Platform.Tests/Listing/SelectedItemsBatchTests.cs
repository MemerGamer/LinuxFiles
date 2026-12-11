// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Files.App.Utils.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Files.Platform.Tests.Listing
{
	[TestClass]
	public sealed class SelectedItemsBatchTests
	{
		private sealed class RecordingSubscriber
		{
			public List<(object? Sender, NotifyCollectionChangedEventArgs Args)> Events { get; } = new();

			public void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
			{
				Events.Add((sender, e));
			}
		}

		private static void Fill(ObservableCollection<object> collection, params object[] items)
		{
			foreach (var item in items)
				collection.Add(item);
		}

		[TestMethod]
		public void Begin_ReturnsScope_WhenExpectedSubscriberIsSubscribed()
		{
			var subscriber = new RecordingSubscriber();
			var collection = new ObservableCollection<object>();
			collection.CollectionChanged += subscriber.OnCollectionChanged;

			Assert.IsNotNull(SelectedItemsBatch.Begin(collection, subscriber));
		}

		[TestMethod]
		public void Begin_ReturnsNull_WhenExpectedSubscriberIsNotSubscribed()
		{
			var subscriber = new RecordingSubscriber();
			var other = new RecordingSubscriber();
			var collection = new ObservableCollection<object>();
			collection.CollectionChanged += other.OnCollectionChanged;

			Assert.IsNull(SelectedItemsBatch.Begin(collection, subscriber));
		}

		[TestMethod]
		public void Begin_ReturnsNull_WhenNothingIsSubscribed()
		{
			var collection = new ObservableCollection<object>();

			Assert.IsNull(SelectedItemsBatch.Begin(collection, new object()));
		}

		[TestMethod]
		public void Begin_ReturnsNull_ForNullCollection()
		{
			Assert.IsNull(SelectedItemsBatch.Begin(null, new object()));
		}

		[TestMethod]
		public void Complete_ReplacesContents_AndRaisesOneReplaceNotification()
		{
			var subscriber = new RecordingSubscriber();
			var collection = new ObservableCollection<object>();
			collection.CollectionChanged += subscriber.OnCollectionChanged;
			Fill(collection, "a", "b", "c");

			var final = new List<object> { "c", "d", "e" };
			var notificationNew = new List<object> { "d", "e" };
			var notificationOld = new List<object> { "a", "b" };
			subscriber.Events.Clear(); // the setup notifications are not under test

			var batch = SelectedItemsBatch.Begin(collection, subscriber)!;
			Assert.IsTrue(batch.Complete(final, notificationNew, notificationOld));

			// The collection holds exactly the final contents.
			CollectionAssert.AreEqual(final, collection.ToList());

			// Exactly one notification, describing the requested change.
			Assert.AreEqual(1, subscriber.Events.Count);
			var (sender, args) = subscriber.Events[0];
			Assert.AreSame(collection, sender);
			Assert.AreEqual(NotifyCollectionChangedAction.Replace, args.Action);
			CollectionAssert.AreEqual(notificationNew, args.NewItems!.Cast<object>().ToList());
			CollectionAssert.AreEqual(notificationOld, args.OldItems!.Cast<object>().ToList());
		}

		[TestMethod]
		public void Complete_AddOnly_RaisesAddNotification()
		{
			var subscriber = new RecordingSubscriber();
			var collection = new ObservableCollection<object>();
			collection.CollectionChanged += subscriber.OnCollectionChanged;

			var final = new List<object> { "a", "b", "c" };
			var notificationNew = new List<object> { "b", "c" };

			var batch = SelectedItemsBatch.Begin(collection, subscriber)!;
			Assert.IsTrue(batch.Complete(final, notificationNew, new List<object>()));

			CollectionAssert.AreEqual(final, collection.ToList());
			Assert.AreEqual(1, subscriber.Events.Count);
			Assert.AreEqual(NotifyCollectionChangedAction.Add, subscriber.Events[0].Args.Action);
			CollectionAssert.AreEqual(notificationNew, subscriber.Events[0].Args.NewItems!.Cast<object>().ToList());
		}

		[TestMethod]
		public void Complete_RemoveOnly_RaisesRemoveNotification()
		{
			var subscriber = new RecordingSubscriber();
			var collection = new ObservableCollection<object>();
			collection.CollectionChanged += subscriber.OnCollectionChanged;
			Fill(collection, "a", "b", "c");

			var notificationOld = new List<object> { "a", "b" };
			subscriber.Events.Clear(); // the setup notifications are not under test

			var batch = SelectedItemsBatch.Begin(collection, subscriber)!;
			Assert.IsTrue(batch.Complete(new List<object> { "c" }, new List<object>(), notificationOld));

			CollectionAssert.AreEqual(new List<object> { "c" }, collection.ToList());
			Assert.AreEqual(1, subscriber.Events.Count);
			Assert.AreEqual(NotifyCollectionChangedAction.Remove, subscriber.Events[0].Args.Action);
			CollectionAssert.AreEqual(notificationOld, subscriber.Events[0].Args.OldItems!.Cast<object>().ToList());
		}

		[TestMethod]
		public void Complete_IsOneShot()
		{
			var subscriber = new RecordingSubscriber();
			var collection = new ObservableCollection<object>();
			collection.CollectionChanged += subscriber.OnCollectionChanged;

			var batch = SelectedItemsBatch.Begin(collection, subscriber)!;
			Assert.IsTrue(batch.Complete(new List<object> { "a" }, new List<object> { "a" }, new List<object>()));
			Assert.IsFalse(batch.Complete(new List<object> { "b" }, new List<object> { "b" }, new List<object>()));

			Assert.AreEqual(1, subscriber.Events.Count);
			CollectionAssert.AreEqual(new List<object> { "a" }, collection.ToList());
		}

		[TestMethod]
		public void Complete_RunsEverySubscriber()
		{
			var first = new RecordingSubscriber();
			var second = new RecordingSubscriber();
			var collection = new ObservableCollection<object>();
			collection.CollectionChanged += first.OnCollectionChanged;
			collection.CollectionChanged += second.OnCollectionChanged;

			var batch = SelectedItemsBatch.Begin(collection, first)!;
			Assert.IsTrue(batch.Complete(new List<object> { "a" }, new List<object> { "a" }, new List<object>()));

			Assert.AreEqual(1, first.Events.Count);
			Assert.AreEqual(1, second.Events.Count);
		}

		[TestMethod]
		public void Complete_DoesNotRaisePerItemNotifications()
		{
			// Ten thousand items must arrive as one notification, not one per item.
			var subscriber = new RecordingSubscriber();
			var collection = new ObservableCollection<object>();
			collection.CollectionChanged += subscriber.OnCollectionChanged;
			Fill(collection, "old-1", "old-2");

			var final = new List<object>();
			for (var i = 0; i < 10_000; i++)
				final.Add($"item-{i}");

			var batch = SelectedItemsBatch.Begin(collection, subscriber)!;
			subscriber.Events.Clear(); // the setup notifications are not under test
			Assert.IsTrue(batch.Complete(final, new List<object> { final[0] }, new List<object> { "old-1" }));

			CollectionAssert.AreEqual(final, collection.ToList());
			Assert.AreEqual(1, subscriber.Events.Count);
		}
	}
}
