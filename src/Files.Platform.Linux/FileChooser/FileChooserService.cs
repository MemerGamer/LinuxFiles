// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Linux.DBus;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;

namespace Files.Platform.Linux.FileChooser
{
	/// <summary>Settings of a <see cref="FileChooserService"/>.</summary>
	public sealed class FileChooserServiceOptions
	{
		/// <summary>Gets the bus to serve on; null means the user's session bus.</summary>
		public string? BusAddress { get; init; }

		/// <summary>Gets the well-known name to own.</summary>
		public string BusName { get; init; } = FileChooserService.DefaultBusName;

		/// <summary>Gets how long the service waits without an open request before it ends.</summary>
		public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(3);

		/// <summary>Gets the most requests served at once; more are answered with response 2.</summary>
		public int MaxOpenRequests { get; init; } = 8;

		/// <summary>Gets the runner that shows the picker for a request.</summary>
		public required IPortalPickerRunner Runner { get; init; }
	}

	/// <summary>
	/// The backend of <c>org.freedesktop.impl.portal.FileChooser</c>. It never shows UI itself: each request is handed to an
	/// <see cref="IPortalPickerRunner"/> (a separate process), so a crash of the picker can only end that one request.
	/// Every request gets exactly one reply: 0 chosen, 1 cancelled by the user, 2 anything else.
	/// </summary>
	public sealed class FileChooserService : IAsyncDisposable
	{
		/// <summary>The bus name of the backend; it is named in <c>linuxfiles.portal</c>.</summary>
		public const string DefaultBusName = "org.freedesktop.impl.portal.desktop.linuxfiles";

		/// <summary>The object path every portal backend exports its interfaces on.</summary>
		public const string ObjectPath = "/org/freedesktop/portal/desktop";

		private const string ChooserInterface = "org.freedesktop.impl.portal.FileChooser";
		private const string RequestInterface = "org.freedesktop.impl.portal.Request";
		private const string DBusService = "org.freedesktop.DBus";
		private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

		private static readonly byte[] ChooserIntrospection = Encoding.UTF8.GetBytes($$"""
			<interface name="{{ChooserInterface}}">
			  <method name="OpenFile"><arg type="o" name="handle" direction="in"/><arg type="s" name="app_id" direction="in"/><arg type="s" name="parent_window" direction="in"/><arg type="s" name="title" direction="in"/><arg type="a{sv}" name="options" direction="in"/><arg type="u" name="response" direction="out"/><arg type="a{sv}" name="results" direction="out"/></method>
			  <method name="SaveFile"><arg type="o" name="handle" direction="in"/><arg type="s" name="app_id" direction="in"/><arg type="s" name="parent_window" direction="in"/><arg type="s" name="title" direction="in"/><arg type="a{sv}" name="options" direction="in"/><arg type="u" name="response" direction="out"/><arg type="a{sv}" name="results" direction="out"/></method>
			  <method name="SaveFiles"><arg type="o" name="handle" direction="in"/><arg type="s" name="app_id" direction="in"/><arg type="s" name="parent_window" direction="in"/><arg type="s" name="title" direction="in"/><arg type="a{sv}" name="options" direction="in"/><arg type="u" name="response" direction="out"/><arg type="a{sv}" name="results" direction="out"/></method>
			</interface>
			""");

		private static readonly byte[] RequestIntrospection = Encoding.UTF8.GetBytes($$"""
			<interface name="{{RequestInterface}}">
			  <method name="Close"/>
			</interface>
			""");

		private readonly FileChooserServiceOptions options;
		private readonly ConcurrentDictionary<string, ActiveRequest> active = new(StringComparer.Ordinal);
		private readonly TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly object idleLock = new();
		private DBusConnection? connection;
		private Timer? idleTimer;
		private long repliesSent;
		private bool disposed;

		/// <summary>Creates the service.</summary>
		public FileChooserService(FileChooserServiceOptions options)
		{
			this.options = options;
		}

		/// <summary>Gets the number of requests that have not been answered and cleaned up yet.</summary>
		public int OpenRequestCount => active.Count;

		/// <summary>Gets how many replies were written to the bus; the tests compare it with the number of requests.</summary>
		internal long RepliesSent => Interlocked.Read(ref repliesSent);

		/// <summary>Gets a task that completes when the service ended: idle timeout, lost bus connection or disposal.</summary>
		public Task Ended => ended.Task;

		/// <summary>
		/// Connects and claims the bus name. Returns false when there is no bus or another process already owns the name.
		/// </summary>
		public async Task<bool> StartAsync()
		{
			if (connection is not null)
				return true;

			var bus = await DBusSession.TryConnectAsync(options.BusAddress, ConnectTimeout).ConfigureAwait(false);
			if (bus is null)
				return false;

			try
			{
				bus.AddMethodHandler(new ChooserHandler(this));
				if (!await bus.TryRequestNameAsync(options.BusName, RequestNameOptions.None).ConfigureAwait(false))
				{
					bus.Dispose();
					return false;
				}
			}
			catch (Exception ex) when (ex is DBusExceptionBase or InvalidOperationException or ArgumentException)
			{
				bus.Dispose();
				return false;
			}

			connection = bus;
			_ = bus.DisconnectedAsync().ContinueWith(static (_, state) => ((FileChooserService)state!).End(), this, TaskScheduler.Default);
			RestartIdleTimer();
			return true;
		}

		/// <inheritdoc/>
		public async ValueTask DisposeAsync()
		{
			lock (idleLock)
			{
				if (disposed)
					return;
				disposed = true;
				idleTimer?.Dispose();
			}

			// Every open request is answered (2) and its picker ended before the connection goes away.
			var requests = active.Values.ToArray();
			foreach (var request in requests)
				request.End(CloseReason.Shutdown);
			try
			{
				await Task.WhenAll(requests.Select(r => r.Finished)).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
			}
			catch (TimeoutException)
			{
			}

			var bus = connection;
			connection = null;
			bus?.Dispose();
			End();
		}

		private void End() => ended.TrySetResult();

		private void RestartIdleTimer()
		{
			lock (idleLock)
			{
				if (disposed)
					return;

				idleTimer ??= new Timer(static state => ((FileChooserService)state!).OnIdleTimer(), this, Timeout.Infinite, Timeout.Infinite);
				idleTimer.Change(active.IsEmpty ? options.IdleTimeout : Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
			}
		}

		private void OnIdleTimer()
		{
			// A request that arrived while the timer ran keeps the service alive.
			if (active.IsEmpty)
				End();
			else
				RestartIdleTimer();
		}

		private void Accept(PortalChooserKind kind, MethodContext context)
		{
			var message = context.Request;
			if (context.NoReplyExpected)
				return;

			string handle;
			PortalChooserRequest request;
			try
			{
				if (message.SignatureAsString != "osssa{sv}")
				{
					Reply(context, PortalChooserResult.WithoutResults(PortalRequestSafety.OtherResponse));
					return;
				}

				var reader = message.GetBodyReader();
				handle = reader.ReadObjectPathAsString();
				var appId = reader.ReadString();
				var parentWindow = reader.ReadString();
				var title = reader.ReadString();
				var optionValues = reader.ReadDictionaryOfStringToVariantValue();

				if (handle.Length > PortalChooserRequestParser.MaxHandleLength ||
					!PortalChooserRequestParser.TryParse(kind, appId, parentWindow, title, optionValues, out request))
				{
					Reply(context, PortalChooserResult.WithoutResults(PortalRequestSafety.OtherResponse));
					return;
				}
			}
			catch (Exception ex)
			{
				// Anything unreadable in a call from another process is an answer of 2, never a crash.
				Console.Error.WriteLine($"[Files portal] Rejected an unreadable call: {ex.GetType().Name}");
				Reply(context, PortalChooserResult.WithoutResults(PortalRequestSafety.OtherResponse));
				return;
			}

			var sender = message.SenderAsString ?? string.Empty;
			var entry = new ActiveRequest(this, handle, sender, request, context);
			if (disposed || active.Count >= options.MaxOpenRequests || !active.TryAdd(handle, entry))
			{
				Reply(context, PortalChooserResult.WithoutResults(PortalRequestSafety.OtherResponse));
				return;
			}

			try
			{
				connection!.AddMethodHandler(new RequestHandler(this, handle));
			}
			catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or DBusExceptionBase)
			{
				active.TryRemove(handle, out _);
				Reply(context, PortalChooserResult.WithoutResults(PortalRequestSafety.OtherResponse));
				return;
			}

			// The reply is sent when the picker is done; the context stays alive until then.
			context.DisposesAsynchronously = true;
			RestartIdleTimer();
			_ = entry.RunAsync();
		}

		private void Complete(ActiveRequest request)
		{
			active.TryRemove(request.Handle, out _);
			try
			{
				connection?.RemoveMethodHandler(request.Handle);
			}
			catch (Exception ex) when (ex is InvalidOperationException or DBusExceptionBase or ArgumentException)
			{
			}

			RestartIdleTimer();
		}

		private void CloseRequest(string handle, string sender)
		{
			if (active.TryGetValue(handle, out var request) && request.Sender == sender)
				request.End(CloseReason.Closed);
		}

		/// <summary>Writes a reply with the portal's <c>(ua{sv})</c> signature. Failures to send (caller gone) are ignored.</summary>
		private void Reply(MethodContext context, PortalChooserResult result)
		{
			Interlocked.Increment(ref repliesSent);
			try
			{
				var writer = context.CreateReplyWriter("ua{sv}");
				try
				{
					writer.WriteUInt32(result.Response);
					WriteResults(ref writer, result);
					context.Reply(writer.CreateMessage());
				}
				finally
				{
					writer.Dispose();
				}
			}
			catch (Exception ex) when (ex is DBusExceptionBase or InvalidOperationException or ObjectDisposedException or OperationCanceledException)
			{
			}
		}

		private static void WriteResults(ref MessageWriter writer, PortalChooserResult result)
		{
			var dictionary = writer.WriteDictionaryStart();

			if (result.Response == PortalRequestSafety.SuccessResponse)
			{
				writer.WriteDictionaryEntryStart();
				writer.WriteString("uris");
				writer.WriteSignature("as");
				var uris = writer.WriteArrayStart(DBusType.String);
				foreach (var uri in result.Uris)
					writer.WriteString(uri);
				writer.WriteArrayEnd(uris);

				if (result.CurrentFilter is { } filter)
				{
					writer.WriteDictionaryEntryStart();
					writer.WriteString("current_filter");
					writer.WriteSignature("(sa(us))");
					WriteFilter(ref writer, filter);
				}

				if (result.Choices.Count > 0)
				{
					writer.WriteDictionaryEntryStart();
					writer.WriteString("choices");
					writer.WriteSignature("a(ss)");
					var choices = writer.WriteArrayStart(DBusType.Struct);
					foreach (var choice in result.Choices)
					{
						writer.WriteStructureStart();
						writer.WriteString(choice.Id);
						writer.WriteString(choice.Value);
					}

					writer.WriteArrayEnd(choices);
				}

				if (result.Writable)
				{
					writer.WriteDictionaryEntryStart();
					writer.WriteString("writable");
					writer.WriteVariantBool(true);
				}
			}

			writer.WriteDictionaryEnd(dictionary);
		}

		private static void WriteFilter(ref MessageWriter writer, PortalFilter filter)
		{
			writer.WriteStructureStart();
			writer.WriteString(filter.Name);
			var rules = writer.WriteArrayStart(DBusType.Struct);
			foreach (var rule in filter.Rules)
			{
				writer.WriteStructureStart();
				writer.WriteUInt32(rule.IsMimeType ? 1u : 0u);
				writer.WriteString(rule.Pattern);
			}

			writer.WriteArrayEnd(rules);
		}

		private enum CloseReason
		{
			None,
			Closed,
			CallerGone,
			Shutdown,
		}

		/// <summary>One open request: its reply gate, its picker process and its watch on the caller.</summary>
		private sealed class ActiveRequest
		{
			private readonly FileChooserService owner;
			private readonly MethodContext context;
			private readonly PortalResponseGate gate = new();
			private readonly CancellationTokenSource cancellation = new();
			private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
			private int reason;

			public ActiveRequest(FileChooserService owner, string handle, string sender, PortalChooserRequest request, MethodContext context)
			{
				this.owner = owner;
				Handle = handle;
				Sender = sender;
				Request = request;
				this.context = context;
			}

			public string Handle { get; }

			public string Sender { get; }

			public PortalChooserRequest Request { get; }

			public Task Finished => finished.Task;

			/// <summary>Answers 2 (or nothing more for a vanished caller) and ends the picker. Safe to call from any thread, any number of times.</summary>
			public void End(CloseReason closeReason)
			{
				Interlocked.CompareExchange(ref reason, (int)closeReason, (int)CloseReason.None);
				Respond(PortalChooserResult.WithoutResults(PortalRequestSafety.OtherResponse));
				try
				{
					cancellation.Cancel();
				}
				catch (ObjectDisposedException)
				{
				}
			}

			public async Task RunAsync()
			{
				IDisposable? watch = null;
				try
				{
					watch = await WatchCallerAsync().ConfigureAwait(false);
					var outcome = await owner.options.Runner.RunAsync(Request, cancellation.Token).ConfigureAwait(false);

					if (outcome.Report is null)
					{
						if (outcome.Failure is not null)
							Console.Error.WriteLine($"[Files portal] Picker for {Handle} failed: {outcome.Failure}");
						Respond(PortalChooserResult.WithoutResults(PortalRequestSafety.OtherResponse));
					}
					else
					{
						Respond(PortalChooserResultBuilder.Build(Request, outcome.Report));
					}
				}
				catch (Exception ex)
				{
					// A runner bug must still end in exactly one reply.
					Console.Error.WriteLine($"[Files portal] Request {Handle} failed: {ex.GetType().Name}");
					Respond(PortalChooserResult.WithoutResults(PortalRequestSafety.OtherResponse));
				}
				finally
				{
					watch?.Dispose();
					// An answer that is still pending here means the run ended another way (for example a caller that vanished): send 2.
					Respond(PortalChooserResult.WithoutResults(PortalRequestSafety.OtherResponse));
					owner.Complete(this);
					cancellation.Dispose();
					finished.TrySetResult();
				}
			}

			private void Respond(PortalChooserResult result)
			{
				if (!gate.TryRespond())
					return;

				owner.Reply(context, result);
				context.Dispose();
			}

			private async Task<IDisposable?> WatchCallerAsync()
			{
				var bus = owner.connection;
				if (bus is null || Sender.Length == 0)
					return null;

				IDisposable? subscription = null;
				try
				{
					var rule = new MatchRule
					{
						Type = MessageType.Signal,
						Sender = DBusService,
						Interface = DBusService,
						Member = "NameOwnerChanged",
						Arg0 = Sender,
					};

					subscription = await bus.AddMatchAsync(rule, static (Message message, object? _) =>
					{
						var reader = message.GetBodyReader();
						reader.ReadString();
						reader.ReadString();
						return reader.ReadString();
					}, static (Exception? ex, string newOwner, object? _, object? state) =>
					{
						if (ex is null && newOwner.Length == 0)
							((ActiveRequest)state!).End(CloseReason.CallerGone);
					}, null, this, false, ObserverFlags.None).ConfigureAwait(false);

					// The caller may have left before the match was in place.
					var names = await bus.ListServicesAsync().ConfigureAwait(false);
					if (!names.Contains(Sender, StringComparer.Ordinal))
						End(CloseReason.CallerGone);
				}
				catch (Exception ex) when (ex is DBusExceptionBase or InvalidOperationException or ObjectDisposedException)
				{
					// Without a watch the request still ends through Close, the picker or shutdown.
				}

				return subscription;
			}
		}

		private sealed class ChooserHandler : IPathMethodHandler
		{
			private readonly FileChooserService owner;

			public ChooserHandler(FileChooserService owner)
			{
				this.owner = owner;
			}

			public string Path => ObjectPath;

			public bool HandlesChildPaths => false;

			public ValueTask HandleMethodAsync(MethodContext context)
			{
				var message = context.Request;
				if (context.IsDBusIntrospectRequest)
				{
					context.ReplyIntrospectXml([ChooserIntrospection]);
					return ValueTask.CompletedTask;
				}

				if (message.InterfaceAsString != ChooserInterface)
				{
					context.ReplyUnknownMethodError();
					return ValueTask.CompletedTask;
				}

				switch (message.MemberAsString)
				{
					case "OpenFile": owner.Accept(PortalChooserKind.OpenFile, context); break;
					case "SaveFile": owner.Accept(PortalChooserKind.SaveFile, context); break;
					case "SaveFiles": owner.Accept(PortalChooserKind.SaveFiles, context); break;
					default: context.ReplyUnknownMethodError(); break;
				}

				return ValueTask.CompletedTask;
			}
		}

		private sealed class RequestHandler : IPathMethodHandler
		{
			private readonly FileChooserService owner;

			public RequestHandler(FileChooserService owner, string path)
			{
				this.owner = owner;
				Path = path;
			}

			public string Path { get; }

			public bool HandlesChildPaths => false;

			public ValueTask HandleMethodAsync(MethodContext context)
			{
				var message = context.Request;
				if (context.IsDBusIntrospectRequest)
				{
					context.ReplyIntrospectXml([RequestIntrospection]);
					return ValueTask.CompletedTask;
				}

				if (message.InterfaceAsString != RequestInterface || message.MemberAsString != "Close")
				{
					context.ReplyUnknownMethodError();
					return ValueTask.CompletedTask;
				}

				// Only the caller that started the request (the portal) may end it.
				owner.CloseRequest(Path, message.SenderAsString ?? string.Empty);
				if (!context.NoReplyExpected)
				{
					using var writer = context.CreateReplyWriter(null);
					context.Reply(writer.CreateMessage());
				}

				return ValueTask.CompletedTask;
			}
		}
	}
}
