// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Linux.FileChooser;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Tmds.DBus.Protocol;

namespace Files.Platform.Tests.SystemIntegration
{
	/// <summary>Everything a caller sends is untrusted; these feed the parser hostile options directly.</summary>
	[TestClass]
	public sealed class PortalChooserRequestParserTests
	{
		private static VariantValue Items(params VariantValue[] values) => VariantValue.ArrayOfVariant(values);

		private static VariantValue Variant(VariantValue value) => VariantValue.Variant(value);

		private static VariantValue Bytes(string text) => VariantValue.Array(Encoding.UTF8.GetBytes(text + "\0"));

		private static VariantValue Filter(string name, params (uint Kind, string Pattern)[] rules)
			=> VariantValue.Struct(name, Items(rules.Select(r => VariantValue.Struct(r.Kind, r.Pattern)).ToArray()));

		private static bool Parse(PortalChooserKind kind, Dictionary<string, VariantValue> options, out PortalChooserRequest request, string title = "Title")
			=> PortalChooserRequestParser.TryParse(kind, "org.example.App", "x11:1a2b", title, options, out request);

		[TestMethod]
		public void EmptyOptionsGiveDefaults()
		{
			Assert.IsTrue(Parse(PortalChooserKind.OpenFile, [], out var request));
			Assert.IsFalse(request.Multiple);
			Assert.IsFalse(request.Directory);
			Assert.IsTrue(request.Modal);
			Assert.AreEqual(0, request.Filters.Count);
			Assert.AreEqual(-1, request.CurrentFilterIndex);
			Assert.AreEqual("x11:1a2b", request.ParentWindow);
		}

		[TestMethod]
		public void OpenOptionsAreRead()
		{
			Assert.IsTrue(Parse(PortalChooserKind.OpenFile, new()
			{
				["multiple"] = Variant(true),
				["directory"] = Variant(true),
				["modal"] = Variant(false),
				["writable"] = Variant(true),
				["accept_label"] = Variant("_Choose"),
				["current_folder"] = Variant(Bytes("/tmp/x/../y")),
			}, out var request));
			Assert.IsTrue(request.Multiple);
			Assert.IsTrue(request.Directory);
			Assert.IsFalse(request.Modal);
			Assert.IsTrue(request.Writable);
			Assert.AreEqual("Choose", request.AcceptLabel);
			Assert.AreEqual("/tmp/y", request.CurrentFolder);
		}

		[TestMethod]
		public void SaveOnlyOptionsAreIgnoredForOpen()
		{
			Assert.IsTrue(Parse(PortalChooserKind.OpenFile, new() { ["current_name"] = Variant("a.txt") }, out var request));
			Assert.AreEqual(string.Empty, request.CurrentName);

			Assert.IsTrue(Parse(PortalChooserKind.SaveFile, new() { ["multiple"] = Variant(true), ["directory"] = Variant(true) }, out request));
			Assert.IsFalse(request.Multiple);
			Assert.IsFalse(request.Directory);
		}

		[TestMethod]
		public void WrongTypesAreIgnored()
		{
			Assert.IsTrue(Parse(PortalChooserKind.OpenFile, new()
			{
				["multiple"] = Variant("yes"),
				["directory"] = Variant(7u),
				["modal"] = Variant("no"),
				["accept_label"] = Variant(5u),
				["filters"] = Variant("not a list"),
				["current_filter"] = Variant(1u),
				["choices"] = Variant(true),
				["current_folder"] = Variant("/not/bytes"),
			}, out var request));
			Assert.IsFalse(request.Multiple);
			Assert.IsFalse(request.Directory);
			Assert.IsTrue(request.Modal);
			Assert.AreEqual(string.Empty, request.AcceptLabel);
			Assert.AreEqual(0, request.Filters.Count);
			Assert.AreEqual(0, request.Choices.Count);
			Assert.AreEqual(string.Empty, request.CurrentFolder);
		}

		[TestMethod]
		public void SaveNameIsReducedAndFolderMustBeAbsolute()
		{
			Assert.IsTrue(Parse(PortalChooserKind.SaveFile, new()
			{
				["current_name"] = Variant("../../etc/passwd"),
				["current_folder"] = Variant(Bytes("relative")),
			}, out var request));
			Assert.AreEqual("passwd", request.CurrentName);
			Assert.AreEqual(string.Empty, request.CurrentFolder);

			Assert.IsTrue(Parse(PortalChooserKind.SaveFile, new() { ["current_name"] = Variant("a\0b") }, out request));
			Assert.AreEqual(string.Empty, request.CurrentName);
		}

		[TestMethod]
		public void CurrentFileWinsOverNameAndFolder()
		{
			Assert.IsTrue(Parse(PortalChooserKind.SaveFile, new()
			{
				["current_name"] = Variant("other.txt"),
				["current_folder"] = Variant(Bytes("/other")),
				["current_file"] = Variant(Bytes("/home/u/docs/report.odt")),
			}, out var request));
			Assert.AreEqual("report.odt", request.CurrentName);
			Assert.AreEqual("/home/u/docs", request.CurrentFolder);
		}

		[TestMethod]
		public void FiltersAndCurrentFilterAreRead()
		{
			var images = Filter("Images", (0, "*.png"), (1, "image/jpeg"));
			var text = Filter("Text", (0, "*.txt"));
			Assert.IsTrue(Parse(PortalChooserKind.OpenFile, new()
			{
				["filters"] = Variant(Items(images, text)),
				["current_filter"] = Variant(text),
			}, out var request));

			Assert.AreEqual(2, request.Filters.Count);
			Assert.AreEqual("Images", request.Filters[0].Name);
			Assert.IsFalse(request.Filters[0].Rules[0].IsMimeType);
			Assert.IsTrue(request.Filters[0].Rules[1].IsMimeType);
			Assert.AreEqual(1, request.CurrentFilterIndex);
		}

		[TestMethod]
		public void FirstFilterIsSelectedWithoutACurrentFilter()
		{
			Assert.IsTrue(Parse(PortalChooserKind.OpenFile, new() { ["filters"] = Variant(Items(Filter("A", (0, "*.a")), Filter("B", (0, "*.b")))) }, out var request));
			Assert.AreEqual(0, request.CurrentFilterIndex);
		}

		[TestMethod]
		public void CurrentFilterWithoutAListIsAppliedUnconditionally()
		{
			Assert.IsTrue(Parse(PortalChooserKind.OpenFile, new() { ["current_filter"] = Variant(Filter("Only", (0, "*.x"))) }, out var request));
			Assert.AreEqual(1, request.Filters.Count);
			Assert.AreEqual(0, request.CurrentFilterIndex);
		}

		[TestMethod]
		public void MalformedFilterEntriesAreSkipped()
		{
			var rules = Items(
				VariantValue.Struct(2u, "*.bad-kind"),
				VariantValue.Struct("not a number", "*.x"),
				VariantValue.Struct(0u, new string('p', 5000)),
				VariantValue.Struct(0u, "*.ok"));
			Assert.IsTrue(Parse(PortalChooserKind.OpenFile, new()
			{
				["filters"] = Variant(Items(
					VariantValue.Struct("Broken", "not an array"),
					VariantValue.Struct("", Items()),
					VariantValue.Struct("Mixed", rules),
					"junk")),
			}, out var request));

			Assert.AreEqual(1, request.Filters.Count);
			Assert.AreEqual("Mixed", request.Filters[0].Name);
			Assert.AreEqual(2, request.Filters[0].Rules.Count);
			Assert.AreEqual(PortalChooserRequestParser.MaxPatternLength, request.Filters[0].Rules[0].Pattern.Length);
			Assert.AreEqual("*.ok", request.Filters[0].Rules[1].Pattern);
		}

		[TestMethod]
		public void ListSizesAreCapped()
		{
			var filters = Enumerable.Range(0, 500).Select(i => Filter("F" + i, Enumerable.Range(0, 1000).Select(j => (0u, "*." + j)).ToArray())).ToArray();
			Assert.IsTrue(Parse(PortalChooserKind.OpenFile, new() { ["filters"] = Variant(Items(filters)) }, out var request));
			Assert.AreEqual(PortalChooserRequestParser.MaxFilters, request.Filters.Count);
			Assert.IsTrue(request.Filters.All(f => f.Rules.Count == PortalChooserRequestParser.MaxRulesPerFilter));

			var choices = Enumerable.Range(0, 200).Select(i => VariantValue.Struct("id" + i, "Label", Items(), "")).ToArray();
			Assert.IsTrue(Parse(PortalChooserKind.OpenFile, new() { ["choices"] = Variant(Items(choices)) }, out request));
			Assert.AreEqual(PortalChooserRequestParser.MaxChoices, request.Choices.Count);
		}

		[TestMethod]
		public void TooManyOptionsAreRejected()
		{
			var options = Enumerable.Range(0, PortalChooserRequestParser.MaxOptions + 1).ToDictionary(i => "k" + i, i => Variant(true));
			Assert.IsFalse(Parse(PortalChooserKind.OpenFile, options, out _));
		}

		[TestMethod]
		public void TextIsPlainAndCapped()
		{
			Assert.IsTrue(PortalChooserRequestParser.TryParse(PortalChooserKind.OpenFile, "app\nid\u202E", "x11:1", new string('t', 9999) + "\u0007", new Dictionary<string, VariantValue>(), out var request));
			Assert.AreEqual("appid", request.AppId);
			Assert.AreEqual(PortalRequestSafety.MaxTextLength, request.Title.Length);
		}

		[TestMethod]
		public void UnusableParentWindowIsDropped()
		{
			Assert.IsTrue(PortalChooserRequestParser.TryParse(PortalChooserKind.OpenFile, "", "wayland:abc", "", new Dictionary<string, VariantValue>(), out var request));
			Assert.AreEqual(string.Empty, request.ParentWindow);
		}

		[TestMethod]
		public void ChoicesAreValidated()
		{
			var combo = VariantValue.Struct("enc", "Encoding", Items(VariantValue.Struct("u8", "UTF-8"), VariantValue.Struct("l1", "Latin 1")), "missing");
			var check = VariantValue.Struct("re", "Reencode", Items(), "true");
			var duplicate = VariantValue.Struct("enc", "Again", Items(), "");
			var noLabel = VariantValue.Struct("x", "", Items(), "");
			Assert.IsTrue(Parse(PortalChooserKind.OpenFile, new() { ["choices"] = Variant(Items(combo, check, duplicate, noLabel, "junk")) }, out var request));

			Assert.AreEqual(2, request.Choices.Count);
			Assert.AreEqual("u8", request.Choices[0].Initial);
			Assert.IsFalse(request.Choices[0].IsBoolean);
			Assert.IsTrue(request.Choices[1].IsBoolean);
			Assert.AreEqual("true", request.Choices[1].Initial);
		}

		[TestMethod]
		public void SaveFilesNeedsAtLeastOneUsableName()
		{
			Assert.IsFalse(Parse(PortalChooserKind.SaveFiles, [], out _));
			Assert.IsFalse(Parse(PortalChooserKind.SaveFiles, new() { ["files"] = Variant(Items(Bytes(".."), Bytes("a/"), Bytes(""))) }, out _));

			Assert.IsTrue(Parse(PortalChooserKind.SaveFiles, new()
			{
				["files"] = Variant(Items(Bytes("one.txt"), Bytes("../two.txt"), Bytes("bad\nname"), VariantValue.Array(new byte[] { 0xFF, 0xFE, 0 }), Bytes("three.txt"))),
				["filters"] = Variant(Items(Filter("A", (0, "*.a")))),
			}, out var request));
			CollectionAssert.AreEqual(new[] { "one.txt", "two.txt", "three.txt" }, request.Files.ToArray());
			Assert.AreEqual(0, request.Filters.Count);
		}

		[TestMethod]
		public void SaveFilesNamesAreCapped()
		{
			var names = Enumerable.Range(0, 5000).Select(i => Bytes("f" + i)).ToArray();
			Assert.IsTrue(Parse(PortalChooserKind.SaveFiles, new() { ["files"] = Variant(Items(names)) }, out var request));
			Assert.AreEqual(PortalChooserRequestParser.MaxFiles, request.Files.Count);
		}
	}
}
