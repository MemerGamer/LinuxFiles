// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Storage;
using Files.App.Utils.FileTags;
using Files.App.Utils.Serialization;
using Files.App.Utils.Serialization.Implementation;
using Files.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Files.Platform.Tests.Storables
{
	[TestClass]
	[SupportedOSPlatform("linux")]
	public sealed partial class FtpCredentialScrubbingTests
	{
		private string _root = null!;

		[TestInitialize]
		public void Setup()
		{
			_root = Path.Combine(Path.GetTempPath(), "files-ftp-scrub-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(_root);
		}

		[TestCleanup]
		public void Cleanup()
		{
			if (Directory.Exists(_root))
				Directory.Delete(_root, recursive: true);
		}

		[TestMethod]
		public void ScrubUrlCredential_StripsUserInfoWithoutCachingCredential()
		{
			const string raw = "ftpes://alice:s3cr3t@scrub-nocache.example:2121/docs/a@b";

			var scrubbed = FtpManager.ScrubUrlCredential(raw);

			Assert.AreEqual("ftpes://scrub-nocache.example:2121/docs/a@b", scrubbed);
			Assert.IsFalse(FtpManager.Credentials.TryGetValue("ftpes://scrub-nocache.example:2121", out _));
			Assert.AreEqual(scrubbed, FtpManager.ScrubUrlCredential(scrubbed));
		}

		[TestMethod]
		public void ScrubUserSettings_CleansAllPersistedFtpPathsAndSessionsAndIsIdempotent()
		{
			var settingsPath = Path.Combine(_root, "user_settings.json");
			var initial = new Dictionary<string, object?>
			{
				["OpenSpecificPageOnStartupPath"] = "ftp://alice:pw1@startup.example/dir",
				["AppThemeBackgroundImageSource"] = "ftps://bob:pw2@bg.example/pic.png",
				["PathHistoryList"] = new[]
				{
					"/home/user/Docs",
					"ftp://alice:pw3@history.example:2121/work",
					"ftp://bad:p@ss@unsafe.example/drop",
					"ftp://clean.example/ok",
				},
				["TabsOnStartupList"] = new[]
				{
					"ftpes://alice:pw4@tabs.example/a",
					"ftp://user:pa/ss@unsafe2.example/drop",
					"/tmp",
				},
				["PreviousSearchQueriesList"] = new[]
				{
					"report.pdf",
					"ftp://alice:pw5@search.example/files",
					"ftp://user:p#ss@unsafe3.example/",
				},
				["PreviousArchiveExtractionLocations"] = new[]
				{
					"/home/user/Extracted",
					"ftp://alice:pw6@extract.example/out",
				},
				["LastSessionTabList"] = new[]
				{
					"{\"InitialPageType\":\"Files.App.Views.ShellPanesPage\",\"NavigationParameter\":\"ftp://alice:pw7@tab.example/folder\"}",
					"{\"InitialPageType\":\"Files.App.Views.ShellPanesPage\",\"NavigationParameter\":{\"LeftPaneNavPathParam\":\"ftp://alice:pw8@left.example/a\",\"LeftPaneSelectItemParam\":\"item\",\"RightPaneNavPathParam\":\"ftps://bob:pw9@right.example/b\",\"RightPaneSelectItemParam\":null,\"ShellPaneArrangement\":0}}",
					"{\"InitialPageType\":\"Files.App.Views.ShellPanesPage\",\"NavigationParameter\":\"ftp://bad:p@ss@drop-tab.example/\"}",
					"{\"InitialPageType\":\"Files.App.Views.ShellPanesPage\",\"NavigationParameter\":{\"LeftPaneNavPathParam\":\"/home/user\",\"RightPaneNavPathParam\":\"ftp://bad:p@ss@drop-pane.example/\"}}",
					"{\"InitialPageType\":\"Files.App.Views.ShellPanesPage\",\"NavigationParameter\":\"/home/user/keep\"}",
				},
				["LastCrashedTabList"] = new[]
				{
					"{\"InitialPageType\":\"Files.App.Views.ShellPanesPage\",\"NavigationParameter\":\"ftp://alice:pw10@crashed.example/dir\"}",
					"{\"InitialPageType\":\"Files.App.Views.ShellPanesPage\",\"NavigationParameter\":\"ftp://bad:p@ss@drop-crashed.example/\"}",
				},
			};
			File.WriteAllText(settingsPath, JsonSerializer.Serialize(initial));

			var serializer = new CountingSettingsSerializer(settingsPath);
			var database = new CachingJsonSettingsDatabase(serializer, new DefaultJsonSettingsSerializer(), FtpScrubbingJsonContext.Default);

			Assert.IsTrue(FtpSettingsScrubber.ScrubUserSettings(database));
			Assert.IsTrue(serializer.WriteCount > 0);

			var scrubbedJson = File.ReadAllText(settingsPath);
			Assert.IsFalse(scrubbedJson.Contains("pw1", StringComparison.Ordinal));
			Assert.IsFalse(scrubbedJson.Contains("pw2", StringComparison.Ordinal));
			Assert.IsFalse(scrubbedJson.Contains("pw3", StringComparison.Ordinal));
			Assert.IsFalse(scrubbedJson.Contains("pw4", StringComparison.Ordinal));
			Assert.IsFalse(scrubbedJson.Contains("pw5", StringComparison.Ordinal));
			Assert.IsFalse(scrubbedJson.Contains("pw6", StringComparison.Ordinal));
			Assert.IsFalse(scrubbedJson.Contains("pw7", StringComparison.Ordinal));
			Assert.IsFalse(scrubbedJson.Contains("pw8", StringComparison.Ordinal));
			Assert.IsFalse(scrubbedJson.Contains("pw9", StringComparison.Ordinal));
			Assert.IsFalse(scrubbedJson.Contains("pw10", StringComparison.Ordinal));
			Assert.IsFalse(scrubbedJson.Contains("alice", StringComparison.Ordinal));
			Assert.IsFalse(scrubbedJson.Contains("bob", StringComparison.Ordinal));
			Assert.IsFalse(scrubbedJson.Contains("unsafe", StringComparison.Ordinal));
			Assert.IsFalse(scrubbedJson.Contains("drop-tab", StringComparison.Ordinal));
			Assert.IsFalse(scrubbedJson.Contains("drop-pane", StringComparison.Ordinal));
			Assert.IsFalse(scrubbedJson.Contains("drop-crashed", StringComparison.Ordinal));

			Assert.AreEqual("ftp://startup.example/dir", database.GetValue<string>("OpenSpecificPageOnStartupPath"));
			Assert.AreEqual("ftps://bg.example/pic.png", database.GetValue<string>("AppThemeBackgroundImageSource"));
			CollectionAssert.AreEqual(
				new[] { "/home/user/Docs", "ftp://history.example:2121/work", "ftp://clean.example/ok" },
				database.GetValue<List<string>>("PathHistoryList"));
			CollectionAssert.AreEqual(
				new[] { "ftpes://tabs.example/a", "/tmp" },
				database.GetValue<List<string>>("TabsOnStartupList"));
			CollectionAssert.AreEqual(
				new[] { "report.pdf", "ftp://search.example/files" },
				database.GetValue<List<string>>("PreviousSearchQueriesList"));
			CollectionAssert.AreEqual(
				new[] { "/home/user/Extracted", "ftp://extract.example/out" },
				database.GetValue<List<string>>("PreviousArchiveExtractionLocations"));

			var sessionTabs = database.GetValue<List<string>>("LastSessionTabList")!;
			Assert.AreEqual(3, sessionTabs.Count);
			Assert.IsTrue(sessionTabs[0].Contains("ftp://tab.example/folder", StringComparison.Ordinal));
			Assert.IsTrue(sessionTabs[1].Contains("ftp://left.example/a", StringComparison.Ordinal));
			Assert.IsTrue(sessionTabs[1].Contains("ftps://right.example/b", StringComparison.Ordinal));
			Assert.IsTrue(sessionTabs[2].Contains("/home/user/keep", StringComparison.Ordinal));

			var crashedTabs = database.GetValue<List<string>>("LastCrashedTabList")!;
			Assert.AreEqual(1, crashedTabs.Count);
			Assert.IsTrue(crashedTabs[0].Contains("ftp://crashed.example/dir", StringComparison.Ordinal));

			// Second pass is a strict no-op (no writes).
			var writesBeforeSecondPass = serializer.WriteCount;
			var reloaded = new CachingJsonSettingsDatabase(serializer, new DefaultJsonSettingsSerializer(), FtpScrubbingJsonContext.Default);
			Assert.IsFalse(FtpSettingsScrubber.ScrubUserSettings(reloaded));
			Assert.AreEqual(writesBeforeSecondPass, serializer.WriteCount);
		}

		[TestMethod]
		public void ScrubUserSettings_DoesNotCorruptOrResetMalformedSettings()
		{
			var settingsPath = Path.Combine(_root, "corrupt_settings.json");
			const string corrupt = "{ not valid json";
			File.WriteAllText(settingsPath, corrupt);

			var serializer = new CountingSettingsSerializer(settingsPath);
			var database = new CachingJsonSettingsDatabase(serializer, new DefaultJsonSettingsSerializer(), FtpScrubbingJsonContext.Default);
			Assert.IsFalse(FtpSettingsScrubber.ScrubUserSettings(database));
			Assert.AreEqual(0, serializer.WriteCount);
			Assert.AreEqual(corrupt, File.ReadAllText(settingsPath));

			var wrongTypesPath = Path.Combine(_root, "wrong_types.json");
			const string wrongTypes = "{\"PathHistoryList\":123,\"OpenSpecificPageOnStartupPath\":{\"nested\":true},\"LastSessionTabList\":[\"not-json\",123,\"ftp://alice:pw@valid.example/x\"],\"UnrelatedSetting\":true}";
			File.WriteAllText(wrongTypesPath, wrongTypes);

			var wrongSerializer = new CountingSettingsSerializer(wrongTypesPath);
			var wrongDb = new CachingJsonSettingsDatabase(wrongSerializer, new DefaultJsonSettingsSerializer(), FtpScrubbingJsonContext.Default);
			Assert.IsTrue(FtpSettingsScrubber.ScrubUserSettings(wrongDb));

			using var doc = JsonDocument.Parse(File.ReadAllText(wrongTypesPath));
			Assert.AreEqual(123, doc.RootElement.GetProperty("PathHistoryList").GetInt32());
			Assert.IsTrue(doc.RootElement.GetProperty("OpenSpecificPageOnStartupPath").GetProperty("nested").GetBoolean());
			Assert.IsTrue(doc.RootElement.GetProperty("UnrelatedSetting").GetBoolean());
			var list = doc.RootElement.GetProperty("LastSessionTabList");
			Assert.AreEqual(3, list.GetArrayLength());
			Assert.AreEqual("not-json", list[0].GetString());
			Assert.AreEqual(123, list[1].GetInt32());
			Assert.AreEqual("ftp://valid.example/x", list[2].GetString());
		}

		[TestMethod]
		public void FileTagsDatabase_ScrubsAndMergesFtpEntriesOnLoadAndImport()
		{
			var dbPath = Path.Combine(_root, "filetags.json");
			File.WriteAllText(dbPath, JsonSerializer.Serialize(new[]
			{
				new TaggedFile { FilePath = "ftp://alice:secret@tags.example/file.txt", Tags = ["tag-a"] },
				new TaggedFile { FilePath = "ftp://tags.example/file.txt", Tags = ["tag-b"], XattrStale = true },
				new TaggedFile { FilePath = "ftp://bad:p@ss@unsafe.example/file.txt", Tags = ["tag-c"] },
				new TaggedFile { FilePath = "/home/user/local.txt", Tags = ["tag-local"] },
			}));

			var db = new FileTagsDatabase(dbPath);
			CollectionAssert.AreEqual(new[] { "tag-a", "tag-b" }, db.GetTags("ftp://tags.example/file.txt", null));
			CollectionAssert.AreEqual(new[] { "tag-local" }, db.GetTags("/home/user/local.txt", null));
			Assert.AreEqual(0, db.GetTags("ftp://bad:p@ss@unsafe.example/file.txt", null).Length);

			var persisted = File.ReadAllText(dbPath);
			Assert.IsFalse(persisted.Contains("secret", StringComparison.Ordinal));
			Assert.IsFalse(persisted.Contains("alice", StringComparison.Ordinal));
			Assert.IsFalse(persisted.Contains("unsafe", StringComparison.Ordinal));

			// Import also scrubs.
			var importDb = new FileTagsDatabase(Path.Combine(_root, "imported-tags.json"));
			importDb.Import(JsonSerializer.Serialize(new[]
			{
				new TaggedFile { FilePath = "ftps://bob:pw@import.example/doc", Tags = ["tag-x"] },
				new TaggedFile { FilePath = "ftp://bad:p@ss@drop.example/doc", Tags = ["tag-y"] },
			}));
			CollectionAssert.AreEqual(new[] { "tag-x" }, importDb.GetTags("ftps://import.example/doc", null));
			Assert.AreEqual(1, importDb.GetAll().Count());

			// Malformed JSON does not overwrite the file on disk.
			var corruptPath = Path.Combine(_root, "corrupt-tags.json");
			File.WriteAllText(corruptPath, "{broken");
			var corruptDb = new FileTagsDatabase(corruptPath);
			Assert.AreEqual(0, corruptDb.GetAll().Count());
			Assert.AreEqual("{broken", File.ReadAllText(corruptPath));
		}

		[TestMethod]
		[DataRow("Failed to open ftp://alice:secret@host.example/dir/file.txt")]
		[DataRow("Invalid ftp://alice:p?w#d@localhost/dir")]
		[DataRow("Ambiguous ftp://alice:p@ss@localhost/dir")]
		[DataRow("Connection to ftpes://bob:s%40cret@10.0.0.1:2121/p failed")]
		public void LogPathHelper_SanitizeMessage_NeverLeaksFtpCredentials(string input)
		{
			var sanitized = Files.Shared.LogPathHelper.SanitizeMessage(input);

			Assert.IsFalse(sanitized.Contains("alice", StringComparison.OrdinalIgnoreCase), sanitized);
			Assert.IsFalse(sanitized.Contains("bob", StringComparison.OrdinalIgnoreCase), sanitized);
			Assert.IsFalse(sanitized.Contains("secret", StringComparison.OrdinalIgnoreCase), sanitized);
			Assert.IsFalse(sanitized.Contains("p?w#d", StringComparison.OrdinalIgnoreCase), sanitized);
			Assert.IsFalse(sanitized.Contains("p@ss", StringComparison.OrdinalIgnoreCase), sanitized);
			Assert.IsFalse(sanitized.Contains("s%40cret", StringComparison.OrdinalIgnoreCase), sanitized);
			Assert.IsFalse(sanitized.Contains('@'), sanitized);
		}

		private sealed class CountingSettingsSerializer : ISettingsSerializer
		{
			private readonly DefaultSettingsSerializer _inner = new();

			public CountingSettingsSerializer(string path)
			{
				Assert.IsTrue(_inner.CreateFile(path));
			}

			public int WriteCount { get; private set; }

			public bool CreateFile(string path) => _inner.CreateFile(path);

			public string ReadFromFile() => _inner.ReadFromFile();

			public void KeepDamagedCopy() { }

			public bool WithWriteLock(Func<bool> writeSettings) => _inner.WithWriteLock(writeSettings);

			public bool WriteToFile(string text)
			{
				WriteCount++;
				return _inner.WriteToFile(text);
			}
		}

		[JsonSerializable(typeof(ConcurrentDictionary<string, JsonElement>))]
		[JsonSerializable(typeof(List<string>))]
		[JsonSerializable(typeof(string))]
		[JsonSerializable(typeof(bool))]
		[JsonSerializable(typeof(int))]
		[JsonSerializable(typeof(JsonElement))]
		[JsonSerializable(typeof(object))]
		private sealed partial class FtpScrubbingJsonContext : JsonSerializerContext
		{
		}
	}
}
