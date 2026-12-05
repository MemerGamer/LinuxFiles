using CommunityToolkit.WinUI;
using Microsoft.UI.Dispatching;
using System.Runtime.InteropServices;

namespace Files.App.Extensions
{
	// Window.DispatcherQueue seems to be null sometimes.
	// We don't know why, but as a workaround, we invoke the function directly if DispatcherQueue is null.
	public static class DispatcherQueueExtensions
	{
		public static Task EnqueueOrInvokeAsync(this DispatcherQueue? dispatcher, Func<Task> function, DispatcherQueuePriority priority = DispatcherQueuePriority.Normal)
		{
			return SafetyExtensions.IgnoreExceptions(async () =>
			{
				if (dispatcher is not null)
				{
					try
					{
						await dispatcher.EnqueueAsync(function, priority);
					}
					catch (InvalidOperationException ex) when (ex.Message is "Failed to enqueue the operation")
					{
					}
					return;
				}

				await function();
			}, App.Logger, typeof(COMException));
		}

		public static Task<T?> EnqueueOrInvokeAsync<T>(this DispatcherQueue? dispatcher, Func<Task<T>> function, DispatcherQueuePriority priority = DispatcherQueuePriority.Normal)
		{
			return SafetyExtensions.IgnoreExceptions(async () =>
			{
				if (dispatcher is not null)
				{
					try
					{
						return await dispatcher.EnqueueAsync(function, priority);
					}
					catch (InvalidOperationException ex) when (ex.Message is "Failed to enqueue the operation")
					{
						return default;
					}
				}

				return await function();
			}, App.Logger, typeof(COMException));
		}

		public static Task EnqueueOrInvokeAsync(this DispatcherQueue? dispatcher, Action function, DispatcherQueuePriority priority = DispatcherQueuePriority.Normal)
		{
			return SafetyExtensions.IgnoreExceptions(async () =>
			{
				if (dispatcher is not null)
				{
					try
					{
						await dispatcher.EnqueueAsync(function, priority);
					}
					catch (InvalidOperationException ex) when (ex.Message is "Failed to enqueue the operation")
					{
					}
					return;
				}

				function();
			}, App.Logger, typeof(COMException));
		}

		public static Task<T?> EnqueueOrInvokeAsync<T>(this DispatcherQueue? dispatcher, Func<T> function, DispatcherQueuePriority priority = DispatcherQueuePriority.Normal)
		{
			return SafetyExtensions.IgnoreExceptions(async () =>
			{
				if (dispatcher is not null)
				{
					try
					{
						return await dispatcher.EnqueueAsync(function, priority);
					}
					catch (InvalidOperationException ex) when (ex.Message is "Failed to enqueue the operation")
					{
						return default;
					}
				}

				return function();
			}, App.Logger, typeof(COMException));
		}

		/// <summary>
		/// Runs <paramref name="callback"/> once, <paramref name="interval"/> after the last call.
		/// Replaces CommunityToolkit.WinUI.Extensions' Debounce, whose 8.x builds are still compiled
		/// against the pre-7.0 Uno assemblies (upstream unoplatform/uno#24297).
		/// </summary>
		public static void Debounce(this DispatcherQueueTimer timer, Action callback, TimeSpan interval, bool reschedule = true)
		{
			if (timer.IsRunning && !reschedule)
				return;

			timer.Stop();

			void Handler(DispatcherQueueTimer sender, object? args)
			{
				sender.Tick -= Handler;
				sender.Stop();
				callback();
			}

			timer.Tick += Handler;
			timer.Interval = interval;
			timer.Start();
		}

	}
}
