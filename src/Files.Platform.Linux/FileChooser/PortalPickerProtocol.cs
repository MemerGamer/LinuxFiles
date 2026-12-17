// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Files.Platform.Linux.FileChooser
{
	/// <summary>
	/// The contract between the chooser service and the picker window process: the request is one JSON document on the
	/// child's standard input, the answer is exactly one line <c>LINUXFILES-PICKER-RESULT {json}</c> on its standard output.
	/// Before that, the line <c>LINUXFILES-PICKER-READY</c> says that the window is there.
	/// The prefix keeps stray output of native libraries from being read as an answer; other lines are ignored.
	/// </summary>
	public static class PortalPickerProtocol
	{
		/// <summary>The command line switch that makes the app run as a picker window.</summary>
		public const string PickerSwitch = "--file-chooser-picker";

		/// <summary>The command line switch that makes the app run as the portal backend service.</summary>
		public const string ServiceSwitch = "--file-chooser-service";

		/// <summary>The prefix of the answer line.</summary>
		public const string ResultPrefix = "LINUXFILES-PICKER-RESULT ";

		/// <summary>The line that says the picker has read its request and shows its window.</summary>
		public const string ReadyLine = "LINUXFILES-PICKER-READY";

		/// <summary>The most bytes read from the picker's output or the service's request.</summary>
		public const int MaxMessageBytes = 4 * 1024 * 1024;

		/// <summary>Serializes a request for the picker's standard input.</summary>
		public static string SerializeRequest(PortalChooserRequest request)
			=> JsonSerializer.Serialize(request, PortalChooserJsonContext.Default.PortalChooserRequest);

		/// <summary>Reads a request from the picker's standard input. Returns false for anything unusable.</summary>
		public static bool TryReadRequest(TextReader input, out PortalChooserRequest request)
		{
			request = new PortalChooserRequest();
			try
			{
				var buffer = new char[8192];
				var builder = new StringBuilder();
				int read;
				while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
				{
					builder.Append(buffer, 0, read);
					if (builder.Length > MaxMessageBytes)
						return false;
				}

				return TryDeserializeRequest(builder.ToString(), out request);
			}
			catch (Exception ex) when (ex is IOException or ObjectDisposedException)
			{
				return false;
			}
		}

		internal static bool TryDeserializeRequest(string json, out PortalChooserRequest request)
		{
			request = new PortalChooserRequest();
			try
			{
				var parsed = JsonSerializer.Deserialize(json, PortalChooserJsonContext.Default.PortalChooserRequest);
				if (parsed is null)
					return false;

				request = parsed;
				return true;
			}
			catch (JsonException)
			{
				return false;
			}
		}

		/// <summary>Formats the answer line a picker writes to its standard output.</summary>
		public static string FormatReportLine(PortalPickerReport report)
			=> ResultPrefix + JsonSerializer.Serialize(report, PortalChooserJsonContext.Default.PortalPickerReport);

		/// <summary>Reads an answer line. Returns false when the line is not an answer or is malformed.</summary>
		public static bool TryParseReportLine(string line, out PortalPickerReport report)
		{
			report = new PortalPickerReport();
			if (!line.StartsWith(ResultPrefix, StringComparison.Ordinal))
				return false;

			try
			{
				var parsed = JsonSerializer.Deserialize(line.AsSpan(ResultPrefix.Length), PortalChooserJsonContext.Default.PortalPickerReport);
				if (parsed is null)
					return false;

				report = parsed;
				return true;
			}
			catch (JsonException)
			{
				return false;
			}
		}
	}
}
