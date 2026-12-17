// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Linux.FileChooser;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Files.Platform.Tests.SystemIntegration
{
	[TestClass]
	public sealed class PortalRequestSafetyTests
	{
		[TestMethod]
		[DataRow("report.txt", "report.txt")]
		[DataRow("../../report.txt", "report.txt")]
		[DataRow("/etc/passwd", "passwd")]
		[DataRow("folder\\report.txt", "report.txt")]
		[DataRow("a/b/", "")]
		[DataRow("..", "")]
		[DataRow(".", "")]
		[DataRow("", "")]
		[DataRow("   ", "")]
		[DataRow("x/..", "")]
		public void SuggestedNameIsReducedToAFileName(string input, string expected)
			=> Assert.AreEqual(expected, PortalRequestSafety.SanitizeSuggestedName(input));

		[TestMethod]
		[DataRow("safe\0name")]
		[DataRow("line\nbreak.txt")]
		[DataRow("tab\there")]
		[DataRow("esc\u001b[31m.txt")]
		[DataRow("rtl\u202Etxt.exe")]
		public void SuggestedNameWithControlCharactersIsRejected(string input)
			=> Assert.AreEqual(string.Empty, PortalRequestSafety.SanitizeSuggestedName(input));

		[TestMethod]
		public void SuggestedNameLongerThanTheFileSystemAllowsIsRejected()
		{
			Assert.AreEqual(new string('a', 255), PortalRequestSafety.SanitizeSuggestedName(new string('a', 255)));
			Assert.AreEqual(string.Empty, PortalRequestSafety.SanitizeSuggestedName(new string('a', 256)));
			Assert.AreEqual(string.Empty, PortalRequestSafety.SanitizeSuggestedName(new string('é', 128)));
		}

		[TestMethod]
		public void TextIsCleanedAndCapped()
		{
			Assert.AreEqual("Open a file", PortalRequestSafety.CleanText("Open\u0000 a\u001b file\u202E"));
			Assert.AreEqual(10, PortalRequestSafety.CleanText(new string('x', 5000), 10).Length);
			Assert.AreEqual(string.Empty, PortalRequestSafety.CleanText(null));
			// A cap never splits a surrogate pair.
			var emoji = string.Concat(Enumerable.Repeat("\U0001F600", 10));
			Assert.AreEqual(8, PortalRequestSafety.CleanText(emoji, 9).Length);
		}

		[TestMethod]
		[DataRow("_Open", "Open")]
		[DataRow("Save _As", "Save As")]
		[DataRow("A__B", "A_B")]
		[DataRow("Plain", "Plain")]
		[DataRow("", "")]
		public void MnemonicUnderscoresAreRemoved(string input, string expected)
			=> Assert.AreEqual(expected, PortalRequestSafety.StripMnemonic(input));

		[TestMethod]
		public void PathBytesMustBeAnAbsoluteCleanPath()
		{
			Assert.IsTrue(PortalRequestSafety.TryDecodePath(Encoding.UTF8.GetBytes("/home/u/../v/x\0"), out var path));
			Assert.AreEqual("/home/v/x", path);
			Assert.IsTrue(PortalRequestSafety.TryDecodePath(Encoding.UTF8.GetBytes("/"), out path));
			Assert.AreEqual("/", path);
			Assert.IsFalse(PortalRequestSafety.TryDecodePath(null, out _));
			Assert.IsFalse(PortalRequestSafety.TryDecodePath([], out _));
			Assert.IsFalse(PortalRequestSafety.TryDecodePath(Encoding.UTF8.GetBytes("relative/path\0"), out _));
			Assert.IsFalse(PortalRequestSafety.TryDecodePath(Encoding.UTF8.GetBytes("/a\0b\0"), out _));
			Assert.IsFalse(PortalRequestSafety.TryDecodePath([(byte)'/', 0xFF, 0xFE, 0], out _));
			Assert.IsFalse(PortalRequestSafety.TryDecodePath(Encoding.UTF8.GetBytes("/a\nb\0"), out _));
			Assert.IsFalse(PortalRequestSafety.TryDecodePath(new byte[PortalRequestSafety.MaxPathBytes + 10], out _));
		}

		[TestMethod]
		[DataRow("x11:1a2b", true, 0x1a2bUL)]
		[DataRow("x11:0", false, 0UL)]
		[DataRow("wayland:abc", false, 0UL)]
		[DataRow("x11:zz", false, 0UL)]
		[DataRow("x11:", false, 0UL)]
		[DataRow("x11:11111111111111111111", false, 0UL)]
		[DataRow("", false, 0UL)]
		public void ParentWindowIsOnlyUsedWhenItIsAnX11Id(string input, bool ok, ulong id)
		{
			Assert.AreEqual(ok, PortalRequestSafety.TryParseX11Window(input, out var parsed));
			Assert.AreEqual(id, parsed);
		}

		[TestMethod]
		public async Task ResponseGateAllowsExactlyOneConcurrentResponse()
		{
			var gate = new PortalResponseGate();
			var attempts = await Task.WhenAll(new Task<bool>[32].Select(_ => Task.Run(gate.TryRespond)));
			Assert.AreEqual(1, Array.FindAll(attempts, responded => responded).Length);
			Assert.IsTrue(gate.HasResponded);
		}
	}
}
