// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Linux.FileChooser;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace Files.Platform.Tests.SystemIntegration
{
	[TestClass]
	public sealed class PortalRequestSafetyTests
	{
		[TestMethod]
	[DataRow("report.txt", "report.txt")]
		[DataRow("../../report.txt", "report.txt")]
		[DataRow("folder\\report.txt", "report.txt")]
		[DataRow("..", "")]
		[DataRow(".", "")]
		[DataRow("", "")]
		public void SuggestedNameIsReducedToAFileName(string input, string expected)
			=> Assert.AreEqual(expected, PortalRequestSafety.SanitizeSuggestedName(input));

		[TestMethod]
		public void SuggestedNameWithNulIsRejected()
			=> Assert.AreEqual(string.Empty, PortalRequestSafety.SanitizeSuggestedName("safe\0name"));

		[TestMethod]
		public async Task ResponseGateAllowsExactlyOneConcurrentResponse()
		{
			var gate = new PortalResponseGate();
			var attempts = await Task.WhenAll(new Task<bool>[32].Select(_ => Task.Run(gate.TryRespond)));
			Assert.AreEqual(1, Array.FindAll(attempts, responded => responded).Length);
		}
	}
}
