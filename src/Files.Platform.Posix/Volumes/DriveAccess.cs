// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Files.Platform.Posix.FileOperations;

namespace Files.Platform.Posix.Volumes
{
	/// <summary>
	/// Short file system calls with a time limit. A network share whose server is gone, or a failing drive, can block such a call for
	/// minutes, and nothing can interrupt it.
	/// </summary>
	public static class DriveAccess
	{
		private static readonly ConcurrentDictionary<string, Task> s_unanswered = new(StringComparer.Ordinal);

		/// <summary>
		/// Runs <paramref name="action"/>, which reads from the drive of <paramref name="path"/>. Returns <see langword="false"/> when the
		/// drive does not answer in time, and at once while an earlier call to that drive is still unanswered.
		/// </summary>
		public static bool TryRun<T>(string path, TimeSpan limit, Func<T> action, [MaybeNullWhen(false)] out T result)
			=> TryRunFor(MountTable.Load().GetDriveKey(path), limit, action, out result);

		/// <summary><see cref="TryRun"/> for calls the caller names itself: while one is unanswered, others with the same key fail at once.</summary>
		public static bool TryRunFor<T>(string key, TimeSpan limit, Func<T> action, [MaybeNullWhen(false)] out T result)
		{
			result = default;
			if (s_unanswered.TryGetValue(key, out var earlier))
			{
				if (!earlier.IsCompleted)
					return false;

				s_unanswered.TryRemove(new KeyValuePair<string, Task>(key, earlier));
			}

			// A thread of its own: calls that never return must not use up the thread pool
			var task = Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
			if (Task.WaitAny([task], limit) < 0)
			{
				s_unanswered[key] = task;
				_ = task.ContinueWith(static failed => failed.Exception, TaskContinuationOptions.OnlyOnFaulted);
				return false;
			}

			result = task.GetAwaiter().GetResult();
			return true;
		}
	}
}
