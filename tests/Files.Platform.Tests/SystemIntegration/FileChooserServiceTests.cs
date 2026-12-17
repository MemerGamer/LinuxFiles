// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Linux.DBus;
using Files.Platform.Linux.FileChooser;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;

namespace Files.Platform.Tests.SystemIntegration
{
	/// <summary>
	/// Runs the portal backend on a private bus (never the session bus) with fake picker processes (shell scripts), and talks to it
	/// like xdg-desktop-portal does.
	/// </summary>
	[TestClass]
	public sealed class FileChooserServiceTests
	{
		private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);
		private const string ChooserInterface = "org.freedesktop.impl.portal.FileChooser";

		private delegate void ValueWriter(ref MessageWriter writer);

		private sealed class Options
		{
			public List<(string Key, ValueWriter Write)> Entries { get; } = [];

			public Options Add(string key, ValueWriter write)
			{
				Entries.Add((key, write));
				return this;
			}

			public Options Bool(string key, bool value) => Add(key, (ref MessageWriter w) => w.WriteVariantBool(value));

			public Options Text(string key, string value) => Add(key, (ref MessageWriter w) => w.WriteVariantString(value));

			public Options Path(string key, string value) => Add(key, (ref MessageWriter w) =>
			{
				w.WriteSignature("ay");
				w.WriteArray(Encoding.UTF8.GetBytes(value + "\0"));
			});

			public Options Filters(params (string Name, (uint Kind, string Pattern)[] Rules)[] filters) => Add("filters", (ref MessageWriter w) =>
			{
				w.WriteSignature("a(sa(us))");
				var array = w.WriteArrayStart(DBusType.Struct);
				foreach (var filter in filters)
				{
					w.WriteStructureStart();
					w.WriteString(filter.Name);
					var rules = w.WriteArrayStart(DBusType.Struct);
					foreach (var rule in filter.Rules)
					{
						w.WriteStructureStart();
						w.WriteUInt32(rule.Kind);
						w.WriteString(rule.Pattern);
					}

					w.WriteArrayEnd(rules);
				}

				w.WriteArrayEnd(array);
			});

			public Options FileNames(params string[] names) => Add("files", (ref MessageWriter w) =>
			{
				w.WriteSignature("aay");
				var array = w.WriteArrayStart(DBusType.Array);
				foreach (var name in names)
					w.WriteArray(Encoding.UTF8.GetBytes(name + "\0"));
				w.WriteArrayEnd(array);
			});
		}

		private sealed record Reply(uint Response, Dictionary<string, VariantValue> Results);

		private sealed class Harness : IAsyncDisposable
		{
			private readonly PrivateBus bus;
			private readonly string tempDirectory;

			private Harness(PrivateBus bus, FileChooserService service, DBusConnection client, string tempDirectory)
			{
				this.bus = bus;
				Service = service;
				Client = client;
				this.tempDirectory = tempDirectory;
			}

			public FileChooserService Service { get; }

			public DBusConnection Client { get; private set; }

			public string BusAddress => bus.Address;

			public string Temp => tempDirectory;

			public static async Task<Harness> StartAsync(IPortalPickerRunner runner, TimeSpan? idle = null, int maxOpen = 8)
			{
				var bus = PrivateBus.Start();
				var temp = Directory.CreateTempSubdirectory("fcs-").FullName;
				var service = new FileChooserService(new FileChooserServiceOptions { BusAddress = bus.Address, Runner = runner, IdleTimeout = idle ?? TimeSpan.FromMinutes(5), MaxOpenRequests = maxOpen });
				Assert.IsTrue(await service.StartAsync(), "the service must claim its name on the private bus");
				var client = await DBusSession.TryConnectAsync(bus.Address, Wait) ?? throw new AssertFailedException("no bus");
				return new Harness(bus, service, client, temp);
			}

			public static string Script(string body) => body;

			public Task<Reply> CallAsync(string member, string handle, Options? options = null, string title = "Pick", string appId = "org.example.App", DBusConnection? from = null)
			{
				var connection = from ?? Client;
				var writer = connection.GetMessageWriter();
				MessageBuffer message;
				try
				{
					writer.WriteMethodCallHeader(FileChooserService.DefaultBusName, FileChooserService.ObjectPath, ChooserInterface, member, "osssa{sv}");
					writer.WriteObjectPath(handle);
					writer.WriteString(appId);
					writer.WriteString("x11:1a2b");
					writer.WriteString(title);
					var dictionary = writer.WriteDictionaryStart();
					foreach (var (key, write) in options?.Entries ?? [])
					{
						writer.WriteDictionaryEntryStart();
						writer.WriteString(key);
						write(ref writer);
					}

					writer.WriteDictionaryEnd(dictionary);
					message = writer.CreateMessage();
				}
				finally
				{
					writer.Dispose();
				}

				return ReadReplyAsync(connection, message);
			}

			private static async Task<Reply> ReadReplyAsync(DBusConnection connection, MessageBuffer message)
				=> await connection.CallMethodAsync(message, static (Message m, object? _) =>
				{
					var reader = m.GetBodyReader();
					var code = reader.ReadUInt32();
					return new Reply(code, reader.ReadDictionaryOfStringToVariantValue());
				}, null).WaitAsync(Wait);

			public async Task CloseAsync(string handle)
			{
				var writer = Client.GetMessageWriter();
				MessageBuffer message;
				try
				{
					writer.WriteMethodCallHeader(FileChooserService.DefaultBusName, handle, "org.freedesktop.impl.portal.Request", "Close");
					message = writer.CreateMessage();
				}
				finally
				{
					writer.Dispose();
				}

				await Client.CallMethodAsync(message).WaitAsync(Wait);
			}

			public async Task WaitUntilAsync(Func<bool> condition, string what)
			{
				var deadline = DateTime.UtcNow + Wait;
				while (!condition())
				{
					if (DateTime.UtcNow > deadline)
						Assert.Fail("Timed out waiting for " + what);
					await Task.Delay(20);
				}
			}

			public void ReplaceClient(DBusConnection client) => Client = client;

			public async ValueTask DisposeAsync()
			{
				Client.Dispose();
				await Service.DisposeAsync();
				bus.Dispose();
				try
				{
					Directory.Delete(tempDirectory, true);
				}
				catch (IOException)
				{
				}
			}
		}

		private static ProcessPortalPickerRunner Shell(string script) => new("/bin/sh", ["-c", script]);

		private static string ResultLine(string json) => PortalPickerProtocol.ResultPrefix + json;

		private static string Chosen(params string[] uris)
			=> "printf '%s\\n' '" + ResultLine("{\"response\":0,\"uris\":[" + string.Join(",", uris.Select(u => "\"" + u + "\"")) + "],\"filterIndex\":-1}") + "'";

		private static string[] Uris(Reply reply) => reply.Results["uris"].GetArray<string>();

		[TestMethod]
		public async Task ChosenFileIsReturnedWithTheRequestDeliveredToTheChild()
		{
			var capture = Path.Combine(Path.GetTempPath(), "fcs-req-" + Guid.NewGuid().ToString("N") + ".json");
			try
			{
				await using var harness = await Harness.StartAsync(Shell($"cat > '{capture}'; " + Chosen("file:///tmp/a%20b.txt")));
				var reply = await harness.CallAsync("OpenFile", "/org/freedesktop/portal/desktop/request/t/one",
					new Options().Bool("multiple", true).Text("accept_label", "_Choose").Filters(("Images", [(0u, "*.png"), (1u, "image/jpeg")])), "Pick \u202E a file", "org.example.App");

				Assert.AreEqual(0u, reply.Response);
				CollectionAssert.AreEqual(new[] { "file:///tmp/a%20b.txt" }, Uris(reply));

				var json = await File.ReadAllTextAsync(capture);
				Assert.IsTrue(PortalPickerProtocol.TryReadRequest(new StringReader(json), out var request));
				Assert.AreEqual(PortalChooserKind.OpenFile, request.Kind);
				Assert.AreEqual("Pick  a file", request.Title, "the bidi override is dropped");
				Assert.AreEqual("Choose", request.AcceptLabel);
				Assert.IsTrue(request.Multiple);
				Assert.AreEqual("Images", request.Filters.Single().Name);

				await harness.WaitUntilAsync(() => harness.Service.OpenRequestCount == 0, "request cleanup");
				Assert.AreEqual(1, harness.Service.RepliesSent);
			}
			finally
			{
				File.Delete(capture);
			}
		}

		[TestMethod]
		public async Task CurrentFilterAndChoicesComeBackAsTheCallerOfferedThem()
		{
			var line = "{\"response\":0,\"uris\":[\"file:///tmp/x\"],\"filterIndex\":1,\"choices\":[{\"id\":\"re\",\"value\":\"true\"}]}";
			await using var harness = await Harness.StartAsync(Shell("cat >/dev/null; printf '%s\\n' '" + ResultLine(line) + "'"));
			var reply = await harness.CallAsync("OpenFile", "/org/freedesktop/portal/desktop/request/t/f",
				new Options().Filters(("A", [(0u, "*.a")]), ("B", [(1u, "text/plain")])).Add("choices", (ref MessageWriter w) =>
				{
					w.WriteSignature("a(ssa(ss)s)");
					var array = w.WriteArrayStart(DBusType.Struct);
					w.WriteStructureStart();
					w.WriteString("re");
					w.WriteString("Reencode");
					var options = w.WriteArrayStart(DBusType.Struct);
					w.WriteArrayEnd(options);
					w.WriteString("false");
					w.WriteArrayEnd(array);
				}));

			Assert.AreEqual(0u, reply.Response);
			var filter = reply.Results["current_filter"];
			Assert.AreEqual("B", filter.GetItem(0).GetString());
			Assert.AreEqual(1u, filter.GetItem(1).GetItem(0).GetItem(0).GetUInt32());
			Assert.AreEqual("text/plain", filter.GetItem(1).GetItem(0).GetItem(1).GetString());
			var choices = reply.Results["choices"];
			Assert.AreEqual("re", choices.GetItem(0).GetItem(0).GetString());
			Assert.AreEqual("true", choices.GetItem(0).GetItem(1).GetString());
		}

		[TestMethod]
		public async Task SaveFileReturnsTheChosenFileAndSaveFilesAppendsNames()
		{
			await using var save = await Harness.StartAsync(Shell("cat >/dev/null; " + Chosen("file:///tmp/new.txt")));
			var reply = await save.CallAsync("SaveFile", "/org/freedesktop/portal/desktop/request/t/s", new Options().Text("current_name", "../new.txt").Path("current_folder", "/tmp"));
			Assert.AreEqual(0u, reply.Response);
			CollectionAssert.AreEqual(new[] { "file:///tmp/new.txt" }, Uris(reply));

			var folder = Path.Combine(Path.GetTempPath(), "fcs-folder-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(folder);
			try
			{
				File.WriteAllText(Path.Combine(folder, "a.txt"), "x");
				await using var many = await Harness.StartAsync(Shell("cat >/dev/null; " + Chosen("file://" + folder)));
				var multi = await many.CallAsync("SaveFiles", "/org/freedesktop/portal/desktop/request/t/m", new Options().FileNames("a.txt", "../b.txt"));
				Assert.AreEqual(0u, multi.Response);
				CollectionAssert.AreEqual(new[] { "file://" + folder + "/a%20%282%29.txt", "file://" + folder + "/b.txt" }, Uris(multi));
			}
			finally
			{
				Directory.Delete(folder, true);
			}
		}

		[TestMethod]
		public async Task UserCancelIsResponseOne()
		{
			await using var harness = await Harness.StartAsync(Shell("cat >/dev/null; printf '%s\\n' '" + ResultLine("{\"response\":1}") + "'"));
			var reply = await harness.CallAsync("OpenFile", "/org/freedesktop/portal/desktop/request/t/c");
			Assert.AreEqual(1u, reply.Response);
			Assert.AreEqual(0, reply.Results.Count);
		}

		[TestMethod]
		public async Task NoiseOnStandardOutputIsIgnored()
		{
			await using var harness = await Harness.StartAsync(Shell("cat >/dev/null; echo 'Gtk-Message: noise'; " + Chosen("file:///tmp/ok") + "; echo 'more noise'"));
			var reply = await harness.CallAsync("OpenFile", "/org/freedesktop/portal/desktop/request/t/n");
			Assert.AreEqual(0u, reply.Response);
		}

		[TestMethod]
		[DataRow("cat >/dev/null; exit 0", DisplayName = "no output")]
		[DataRow("cat >/dev/null; kill -9 $$", DisplayName = "crash")]
		[DataRow("cat >/dev/null; exit 3", DisplayName = "failure exit")]
		[DataRow("cat >/dev/null; echo 'LINUXFILES-PICKER-RESULT {broken'", DisplayName = "malformed json")]
		[DataRow("cat >/dev/null; echo 'LINUXFILES-PICKER-RESULT null'", DisplayName = "json null")]
		[DataRow("cat >/dev/null; echo 'not an answer'", DisplayName = "plain garbage")]
		[DataRow("cat >/dev/null; echo 'LINUXFILES-PICKER-RESULT {\"response\":0,\"uris\":[\"https://evil.example/x\"]}'", DisplayName = "non-file uri")]
		[DataRow("cat >/dev/null; echo 'LINUXFILES-PICKER-RESULT {\"response\":0,\"uris\":[]}'", DisplayName = "chosen nothing")]
		[DataRow("cat >/dev/null; echo 'LINUXFILES-PICKER-RESULT {\"response\":9}'", DisplayName = "unknown response")]
		[DataRow("cat >/dev/null; echo 'LINUXFILES-PICKER-RESULT {\"response\":1}'; echo 'LINUXFILES-PICKER-RESULT {\"response\":1}'", DisplayName = "two answers")]
		[DataRow("cat >/dev/null; yes 'LINUXFILES-PICKER-RESULT x' | head -c 9000000", DisplayName = "huge output")]
		public async Task BrokenPickersAreResponseTwo(string script)
		{
			await using var harness = await Harness.StartAsync(Shell(script));
			var reply = await harness.CallAsync("OpenFile", "/org/freedesktop/portal/desktop/request/t/b");
			Assert.AreEqual(2u, reply.Response);
			Assert.AreEqual(0, reply.Results.Count);
			await harness.WaitUntilAsync(() => harness.Service.OpenRequestCount == 0, "request cleanup");
		}

		[TestMethod]
		public async Task PickerThatCannotStartIsResponseTwo()
		{
			await using var harness = await Harness.StartAsync(new ProcessPortalPickerRunner("/nonexistent/linuxfiles-picker", []));
			var reply = await harness.CallAsync("OpenFile", "/org/freedesktop/portal/desktop/request/t/x");
			Assert.AreEqual(2u, reply.Response);
		}

		[TestMethod]
		public async Task AnswerArrivesAlthoughAnotherProcessKeepsTheOutputOpen()
		{
			var watch = System.Diagnostics.Stopwatch.StartNew();
			var runner = Shell("cat >/dev/null; sleep 30 & " + Chosen("file:///tmp/ok"));
			var outcome = await runner.RunAsync(new PortalChooserRequest(), CancellationToken.None);

			Assert.AreEqual("file:///tmp/ok", outcome.Report?.Uris.Single());
			Assert.IsLessThan(20, watch.Elapsed.TotalSeconds);
		}

		[TestMethod]
		public async Task PickerThatNeverReadsItsRequestIsEnded()
		{
			// Larger than any pipe buffer, so writing it can only finish when the child reads.
			var request = new PortalChooserRequest { Title = new string('x', 3 * 1024 * 1024) };
			var watch = System.Diagnostics.Stopwatch.StartNew();
			var runner = new ProcessPortalPickerRunner("/bin/sh", ["-c", "exec sleep 30"]) { StartTimeout = TimeSpan.FromSeconds(1) };
			var outcome = await runner.RunAsync(request, CancellationToken.None);

			Assert.IsNull(outcome.Report);
			Assert.IsNotNull(outcome.Failure);
			Assert.IsLessThan(20, watch.Elapsed.TotalSeconds);
		}

		[TestMethod]
		public async Task PickerThatShowedItsWindowIsNotHurried()
		{
			var runner = new ProcessPortalPickerRunner("/bin/sh", ["-c", "cat >/dev/null; echo " + PortalPickerProtocol.ReadyLine + "; sleep 4; " + Chosen("file:///tmp/ok")])
			{
				StartTimeout = TimeSpan.FromSeconds(2),
			};
			var outcome = await runner.RunAsync(new PortalChooserRequest(), CancellationToken.None);
			Assert.AreEqual("file:///tmp/ok", outcome.Report?.Uris.Single());
		}

		[TestMethod]
		public async Task BadArgumentsAreResponseTwo()
		{
			await using var harness = await Harness.StartAsync(Shell("cat >/dev/null; " + Chosen("file:///tmp/ok")));

			// SaveFiles without any usable name.
			Assert.AreEqual(2u, (await harness.CallAsync("SaveFiles", "/org/freedesktop/portal/desktop/request/t/1", new Options().FileNames("..", "a/"))).Response);

			// A call whose arguments have the wrong shape.
			var writer = harness.Client.GetMessageWriter();
			MessageBuffer wrong;
			try
			{
				writer.WriteMethodCallHeader(FileChooserService.DefaultBusName, FileChooserService.ObjectPath, ChooserInterface, "OpenFile", "s");
				writer.WriteString("nothing useful");
				wrong = writer.CreateMessage();
			}
			finally
			{
				writer.Dispose();
			}

			var reply = await harness.Client.CallMethodAsync(wrong, static (Message m, object? _) =>
			{
				var reader = m.GetBodyReader();
				return reader.ReadUInt32();
			}, null).WaitAsync(Wait);
			Assert.AreEqual(2u, reply);
		}

		[TestMethod]
		public async Task HostileOptionsNeverBreakTheService()
		{
			await using var harness = await Harness.StartAsync(Shell("cat >/dev/null; " + Chosen("file:///tmp/ok")));
			var hostile = new Options()
				.Text("multiple", "yes").Text("filters", "x").Bool("current_name", true).Text("current_folder", "/x")
				.Add("choices", (ref MessageWriter w) => { w.WriteSignature("as"); var a = w.WriteArrayStart(DBusType.String); w.WriteString("junk"); w.WriteArrayEnd(a); })
				.Add("current_filter", (ref MessageWriter w) => w.WriteVariantUInt32(5));
			var reply = await harness.CallAsync("OpenFile", "/org/freedesktop/portal/desktop/request/t/h", hostile, new string('T', 100_000), new string('A', 100_000));
			Assert.AreEqual(0u, reply.Response);

			// The service still answers afterwards.
			Assert.AreEqual(0u, (await harness.CallAsync("OpenFile", "/org/freedesktop/portal/desktop/request/t/h2")).Response);
		}

		[TestMethod]
		public async Task CloseEndsTheRequestWithTwoAndKillsThePicker()
		{
			var pidFile = Path.Combine(Path.GetTempPath(), "fcs-pid-" + Guid.NewGuid().ToString("N"));
			await using var harness = await Harness.StartAsync(Shell($"echo $$ > '{pidFile}'; exec sleep 300"));
			const string Handle = "/org/freedesktop/portal/desktop/request/t/close";
			var pending = harness.CallAsync("OpenFile", Handle);
			await harness.WaitUntilAsync(() => File.Exists(pidFile) && new FileInfo(pidFile).Length > 0, "picker start");
			var pid = int.Parse((await File.ReadAllTextAsync(pidFile)).Trim());

			await harness.CloseAsync(Handle);
			var reply = await pending;
			Assert.AreEqual(2u, reply.Response);
			await harness.WaitUntilAsync(() => !Directory.Exists("/proc/" + pid), "picker process to end");
			await harness.WaitUntilAsync(() => harness.Service.OpenRequestCount == 0, "request cleanup");
			Assert.AreEqual(1, harness.Service.RepliesSent);
			File.Delete(pidFile);
		}

		[TestMethod]
		public async Task CloseFromAnotherClientIsIgnored()
		{
			await using var harness = await Harness.StartAsync(Shell("cat >/dev/null; sleep 1; " + Chosen("file:///tmp/ok")));
			const string Handle = "/org/freedesktop/portal/desktop/request/t/other";
			var pending = harness.CallAsync("OpenFile", Handle);
			await harness.WaitUntilAsync(() => harness.Service.OpenRequestCount == 1, "request start");

			using var stranger = await DBusSession.TryConnectAsync(harness.BusAddress, Wait) ?? throw new AssertFailedException("no bus");
			var writer = stranger.GetMessageWriter();
			MessageBuffer message;
			try
			{
				writer.WriteMethodCallHeader(FileChooserService.DefaultBusName, Handle, "org.freedesktop.impl.portal.Request", "Close");
				message = writer.CreateMessage();
			}
			finally
			{
				writer.Dispose();
			}

			await stranger.CallMethodAsync(message).WaitAsync(Wait);
			Assert.AreEqual(0u, (await pending).Response);
		}

		[TestMethod]
		public async Task CloseRacingWithTheResultStillGivesExactlyOneReply()
		{
			await using var harness = await Harness.StartAsync(new ImmediateRunner());
			const int Rounds = 60;
			for (var i = 0; i < Rounds; i++)
			{
				var handle = "/org/freedesktop/portal/desktop/request/t/race" + i;
				var pending = harness.CallAsync("OpenFile", handle);
				if (i % 2 == 0)
					await Task.Yield();
				try
				{
					await harness.CloseAsync(handle);
				}
				catch (DBusErrorReplyException)
				{
					// The request may already be gone, which is fine.
				}

				var reply = await pending;
				Assert.IsTrue(reply.Response is 0 or 2, "response was " + reply.Response);
			}

			await harness.WaitUntilAsync(() => harness.Service.OpenRequestCount == 0, "request cleanup");
			Assert.AreEqual(Rounds, harness.Service.RepliesSent, "each request must be answered exactly once");
		}

		[TestMethod]
		public async Task CallerThatDisappearsEndsThePicker()
		{
			var pidFile = Path.Combine(Path.GetTempPath(), "fcs-gone-" + Guid.NewGuid().ToString("N"));
			await using var harness = await Harness.StartAsync(Shell($"echo $$ > '{pidFile}'; exec sleep 300"));
			var caller = await DBusSession.TryConnectAsync(harness.BusAddress, Wait) ?? throw new AssertFailedException("no bus");
			var pending = harness.CallAsync("OpenFile", "/org/freedesktop/portal/desktop/request/t/gone", from: caller);
			await harness.WaitUntilAsync(() => File.Exists(pidFile) && new FileInfo(pidFile).Length > 0, "picker start");
			var pid = int.Parse((await File.ReadAllTextAsync(pidFile)).Trim());

			caller.Dispose();
			await harness.WaitUntilAsync(() => !Directory.Exists("/proc/" + pid), "picker process to end");
			await harness.WaitUntilAsync(() => harness.Service.OpenRequestCount == 0, "request cleanup");
			Assert.AreEqual(1, harness.Service.RepliesSent);
			try
			{
				await pending;
			}
			catch (Exception ex) when (ex is DBusExceptionBase or ObjectDisposedException or DBusConnectionClosedException)
			{
			}

			File.Delete(pidFile);
		}

		[TestMethod]
		public async Task DuplicateHandlesAndTooManyRequestsAreRefused()
		{
			await using var harness = await Harness.StartAsync(Shell("cat >/dev/null; sleep 2; " + Chosen("file:///tmp/ok")), maxOpen: 2);
			var first = harness.CallAsync("OpenFile", "/org/freedesktop/portal/desktop/request/t/d1");
			var second = harness.CallAsync("OpenFile", "/org/freedesktop/portal/desktop/request/t/d2");
			await harness.WaitUntilAsync(() => harness.Service.OpenRequestCount == 2, "two open requests");

			Assert.AreEqual(2u, (await harness.CallAsync("OpenFile", "/org/freedesktop/portal/desktop/request/t/d1")).Response, "duplicate handle");
			Assert.AreEqual(2u, (await harness.CallAsync("OpenFile", "/org/freedesktop/portal/desktop/request/t/d3")).Response, "over the limit");
			Assert.AreEqual(0u, (await first).Response);
			Assert.AreEqual(0u, (await second).Response);
		}

		[TestMethod]
		public async Task ServiceEndsAfterTheIdleTimeoutButNotWhileARequestIsOpen()
		{
			await using var harness = await Harness.StartAsync(Shell("cat >/dev/null; sleep 1.5; " + Chosen("file:///tmp/ok")), idle: TimeSpan.FromMilliseconds(500));
			Assert.IsFalse(harness.Service.Ended.IsCompleted);
			var pending = harness.CallAsync("OpenFile", "/org/freedesktop/portal/desktop/request/t/idle");
			await Task.Delay(1000);
			Assert.IsFalse(harness.Service.Ended.IsCompleted, "an open request keeps the service alive");
			Assert.AreEqual(0u, (await pending).Response);
			await harness.Service.Ended.WaitAsync(Wait);
		}

		[TestMethod]
		public async Task ShutdownAnswersOpenRequestsAndEndsPickers()
		{
			var pidFile = Path.Combine(Path.GetTempPath(), "fcs-down-" + Guid.NewGuid().ToString("N"));
			var harness = await Harness.StartAsync(Shell($"echo $$ > '{pidFile}'; exec sleep 300"));
			var pending = harness.CallAsync("OpenFile", "/org/freedesktop/portal/desktop/request/t/down");
			await harness.WaitUntilAsync(() => File.Exists(pidFile) && new FileInfo(pidFile).Length > 0, "picker start");
			var pid = int.Parse((await File.ReadAllTextAsync(pidFile)).Trim());

			await harness.Service.DisposeAsync();
			Assert.AreEqual(2u, (await pending).Response);
			await harness.WaitUntilAsync(() => !Directory.Exists("/proc/" + pid), "picker process to end");
			await harness.DisposeAsync();
			File.Delete(pidFile);
		}

		[TestMethod]
		public async Task SecondServiceCannotTakeTheName()
		{
			await using var harness = await Harness.StartAsync(new ImmediateRunner());
			await using var other = new FileChooserService(new FileChooserServiceOptions { BusAddress = harness.BusAddress, Runner = new ImmediateRunner() });
			Assert.IsFalse(await other.StartAsync());
		}

		[TestMethod]
		public void HelperOnlyHandlesItsOwnSwitchAndRefusesExtraArguments()
		{
			Assert.IsFalse(FileChooserServiceHost.TryRunHelper([], out _));
			Assert.IsFalse(FileChooserServiceHost.TryRunHelper(["--other"], out _));
			Assert.IsFalse(FileChooserServiceHost.TryRunHelper(["/home", PortalPickerProtocol.ServiceSwitch], out _));
			Assert.IsTrue(FileChooserServiceHost.TryRunHelper([PortalPickerProtocol.ServiceSwitch, "extra"], out var code));
			Assert.AreEqual(2, code);
		}

		private sealed class ImmediateRunner : IPortalPickerRunner
		{
			public async Task<PortalPickerOutcome> RunAsync(PortalChooserRequest request, CancellationToken cancellationToken)
			{
				await Task.Yield();
				return new PortalPickerOutcome(new PortalPickerReport { Response = 0, Uris = ["file:///tmp/raced"] }, null);
			}
		}
	}
}
