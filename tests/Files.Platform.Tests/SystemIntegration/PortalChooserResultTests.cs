// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Linux.FileChooser;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Collections.Generic;
using System.Linq;

namespace Files.Platform.Tests.SystemIntegration
{
	[TestClass]
	public sealed class PortalChooserResultTests
	{
		private static PortalChooserRequest Open(bool multiple = false) => new() { Kind = PortalChooserKind.OpenFile, Multiple = multiple };

		private static PortalPickerReport Chosen(params string[] uris) => new() { Response = 0, Uris = uris };

		[TestMethod]
		public void CancelAndOtherResponsesCarryNoResults()
		{
			var cancelled = PortalChooserResultBuilder.Build(Open(), new PortalPickerReport { Response = 1, Uris = ["file:///x"] });
			Assert.AreEqual(1u, cancelled.Response);
			Assert.AreEqual(0, cancelled.Uris.Count);

			Assert.AreEqual(2u, PortalChooserResultBuilder.Build(Open(), null).Response);
			Assert.AreEqual(2u, PortalChooserResultBuilder.Build(Open(), new PortalPickerReport { Response = 7 }).Response);
			Assert.AreEqual(2u, PortalChooserResultBuilder.Build(Open(), Chosen()).Response);
		}

		[TestMethod]
		public void UrisAreNormalizedToFileUris()
		{
			var result = PortalChooserResultBuilder.Build(Open(), Chosen("file:///home/u/a%20b/../c%25.txt"));
			Assert.AreEqual(0u, result.Response);
			CollectionAssert.AreEqual(new[] { "file:///home/u/c%25.txt" }, result.Uris.ToArray());
		}

		[TestMethod]
		[DataRow("https://example.org/x")]
		[DataRow("file://remote/etc/passwd")]
		[DataRow("file:///a%00b")]
		[DataRow("relative/path")]
		[DataRow("/plain/path")]
		[DataRow("")]
		public void NonFileUrisFailTheWholeAnswer(string uri)
			=> Assert.AreEqual(2u, PortalChooserResultBuilder.Build(Open(), Chosen("file:///ok", uri)).Response);

		[TestMethod]
		public void SeveralUrisNeedMultiple()
		{
			Assert.AreEqual(2u, PortalChooserResultBuilder.Build(Open(), Chosen("file:///a", "file:///b")).Response);
			Assert.AreEqual(2, PortalChooserResultBuilder.Build(Open(true), Chosen("file:///a", "file:///b")).Uris.Count);
			Assert.AreEqual(2u, PortalChooserResultBuilder.Build(new PortalChooserRequest { Kind = PortalChooserKind.SaveFile }, Chosen("file:///a", "file:///b")).Response);
		}

		[TestMethod]
		public void FilterIsReturnedByIndexAndOnlyWhenItExists()
		{
			var filters = new[] { new PortalFilter("A", [new PortalFilterRule(false, "*.a")]), new PortalFilter("B", []) };
			var request = Open() with { Filters = filters, CurrentFilterIndex = 0 };
			Assert.AreSame(filters[1], PortalChooserResultBuilder.Build(request, Chosen("file:///a") with { FilterIndex = 1 }).CurrentFilter);
			Assert.IsNull(PortalChooserResultBuilder.Build(request, Chosen("file:///a") with { FilterIndex = 9 }).CurrentFilter);
			Assert.IsNull(PortalChooserResultBuilder.Build(request, Chosen("file:///a") with { FilterIndex = -1 }).CurrentFilter);
		}

		[TestMethod]
		public void ChoicesOnlyReturnValuesTheCallerOffered()
		{
			var request = Open() with
			{
				Choices =
				[
					new PortalChoice("enc", "Encoding", [new PortalChoiceOption("u8", "UTF-8"), new PortalChoiceOption("l1", "Latin 1")], "u8"),
					new PortalChoice("re", "Reencode", [], "false"),
				],
			};
			var report = Chosen("file:///a") with { Choices = [new PortalChoiceAnswer("enc", "evil"), new PortalChoiceAnswer("re", "true"), new PortalChoiceAnswer("unknown", "x")] };
			var result = PortalChooserResultBuilder.Build(request, report);

			CollectionAssert.AreEqual(new[] { ("enc", "u8"), ("re", "true") }, result.Choices.Select(c => (c.Id, c.Value)).ToArray());

			var l1 = PortalChooserResultBuilder.Build(request, Chosen("file:///a") with { Choices = [new PortalChoiceAnswer("enc", "l1")] });
			Assert.AreEqual("l1", l1.Choices[0].Value);
			Assert.AreEqual("false", l1.Choices[1].Value);
		}

		[TestMethod]
		public void WritableIsOnlyEchoedForOpen()
		{
			Assert.IsTrue(PortalChooserResultBuilder.Build(Open() with { Writable = true }, Chosen("file:///a")).Writable);
			Assert.IsFalse(PortalChooserResultBuilder.Build(Open(), Chosen("file:///a")).Writable);
			Assert.IsFalse(PortalChooserResultBuilder.Build(new PortalChooserRequest { Kind = PortalChooserKind.SaveFile, Writable = true }, Chosen("file:///a")).Writable);
		}

		[TestMethod]
		public void SaveFilesAppendsCallerNamesAndMakesThemUnique()
		{
			var request = new PortalChooserRequest { Kind = PortalChooserKind.SaveFiles, Files = ["a.txt", "a.txt", "b", ".rc"] };
			var existing = new HashSet<string> { "/out dir/b", "/out dir/b (2)" };
			var result = PortalChooserResultBuilder.Build(request, Chosen("file:///out%20dir"), existing.Contains);

			CollectionAssert.AreEqual(
				new[] { "file:///out%20dir/a.txt", "file:///out%20dir/a%20%282%29.txt", "file:///out%20dir/b%20%283%29", "file:///out%20dir/.rc" },
				result.Uris.ToArray());
		}

		[TestMethod]
		public void ReportRoundTripsThroughTheProtocolLine()
		{
			var report = new PortalPickerReport { Response = 0, Uris = ["file:///a b"], FilterIndex = 2, Choices = [new PortalChoiceAnswer("x", "y")] };
			var line = PortalPickerProtocol.FormatReportLine(report);
			Assert.IsFalse(line.Contains('\n'));
			Assert.IsTrue(PortalPickerProtocol.TryParseReportLine(line, out var parsed));
			Assert.AreEqual(2, parsed.FilterIndex);
			Assert.AreEqual("file:///a b", parsed.Uris[0]);
			Assert.AreEqual("y", parsed.Choices[0].Value);

			Assert.IsFalse(PortalPickerProtocol.TryParseReportLine("noise", out _));
			Assert.IsFalse(PortalPickerProtocol.TryParseReportLine(PortalPickerProtocol.ResultPrefix + "{broken", out _));
			Assert.IsFalse(PortalPickerProtocol.TryParseReportLine(PortalPickerProtocol.ResultPrefix + "null", out _));
		}

		[TestMethod]
		public void RequestRoundTripsThroughJson()
		{
			var request = new PortalChooserRequest
			{
				Kind = PortalChooserKind.SaveFile,
				Title = "Täitel",
				Filters = [new PortalFilter("A", [new PortalFilterRule(true, "image/*")])],
				CurrentFilterIndex = 0,
				Choices = [new PortalChoice("c", "C", [new PortalChoiceOption("o", "O")], "o")],
			};
			Assert.IsTrue(PortalPickerProtocol.TryReadRequest(new System.IO.StringReader(PortalPickerProtocol.SerializeRequest(request)), out var parsed));
			Assert.AreEqual(PortalChooserKind.SaveFile, parsed.Kind);
			Assert.AreEqual("Täitel", parsed.Title);
			Assert.IsTrue(parsed.Filters[0].Rules[0].IsMimeType);
			Assert.AreEqual("o", parsed.Choices[0].Options[0].Id);
			Assert.IsFalse(PortalPickerProtocol.TryReadRequest(new System.IO.StringReader("{not json"), out _));
			Assert.IsFalse(PortalPickerProtocol.TryReadRequest(new System.IO.StringReader(""), out _));
		}

		[TestMethod]
		public void FilterMatchingUsesGlobsAndMimeTypes()
		{
			var filter = new PortalFilter("Images", [new PortalFilterRule(false, "*.png"), new PortalFilterRule(true, "image/jpeg"), new PortalFilterRule(true, "audio/*")]);
			string? Mime(string name) => name.EndsWith(".jpg") ? "image/jpeg" : name.EndsWith(".ogg") ? "audio/ogg" : null;

			Assert.IsTrue(PortalFilterMatcher.Matches(filter, "a.png", Mime));
			Assert.IsFalse(PortalFilterMatcher.Matches(filter, "a.PNG", Mime), "globs are case-sensitive");
			Assert.IsTrue(PortalFilterMatcher.Matches(filter, "a.jpg", Mime));
			Assert.IsTrue(PortalFilterMatcher.Matches(filter, "a.ogg", Mime));
			Assert.IsFalse(PortalFilterMatcher.Matches(filter, "a.txt", Mime));
			Assert.IsTrue(PortalFilterMatcher.Matches(null, "anything", Mime));
			Assert.IsTrue(PortalFilterMatcher.Matches(new PortalFilter("All", []), "anything", Mime));
			Assert.IsFalse(PortalFilterMatcher.Matches(filter, "a.jpg", null));
		}
	}
}
