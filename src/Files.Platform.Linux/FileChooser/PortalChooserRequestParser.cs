// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Linq;
using Tmds.DBus.Protocol;

namespace Files.Platform.Linux.FileChooser
{
	/// <summary>
	/// Turns the arguments of a portal FileChooser call into a <see cref="PortalChooserRequest"/>.
	/// Every value is untrusted: values of the wrong type are ignored, lists and strings are capped, names are reduced to one file name.
	/// </summary>
	public static class PortalChooserRequestParser
	{
		/// <summary>The most entries accepted in the options dictionary; more is treated as a hostile call.</summary>
		public const int MaxOptions = 128;

		/// <summary>The most filters kept.</summary>
		public const int MaxFilters = 64;

		/// <summary>The most rules kept per filter.</summary>
		public const int MaxRulesPerFilter = 256;

		/// <summary>The longest filter pattern kept, in characters.</summary>
		public const int MaxPatternLength = 256;

		/// <summary>The most choices kept.</summary>
		public const int MaxChoices = 32;

		/// <summary>The most options kept per choice.</summary>
		public const int MaxChoiceOptions = 128;

		/// <summary>The most file names kept for a SaveFiles call.</summary>
		public const int MaxFiles = 1024;

		/// <summary>The longest object path accepted for a request handle.</summary>
		public const int MaxHandleLength = 512;

		/// <summary>
		/// Parses a call. Returns false (which the service answers with response 2) when the call cannot be served at all:
		/// an absurd number of options, or nothing to show for a SaveFiles call.
		/// </summary>
		public static bool TryParse(
			PortalChooserKind kind,
			string? appId,
			string? parentWindow,
			string? title,
			IReadOnlyDictionary<string, VariantValue>? options,
			out PortalChooserRequest request)
		{
			request = new PortalChooserRequest();
			options ??= new Dictionary<string, VariantValue>();
			if (options.Count > MaxOptions)
				return false;

			var filters = new List<PortalFilter>();
			if (TryGet(options, "filters", out var filtersValue))
				filters.AddRange(ReadFilters(filtersValue));

			var currentFilterIndex = -1;
			if (TryGet(options, "current_filter", out var currentValue) && TryReadFilter(currentValue, out var current))
			{
				currentFilterIndex = filters.FindIndex(f => FilterEquals(f, current));
				if (currentFilterIndex < 0 && filters.Count == 0)
				{
					// An empty list asks for the filter to be applied unconditionally.
					filters.Add(current);
					currentFilterIndex = 0;
				}
			}

			if (currentFilterIndex < 0 && filters.Count > 0)
				currentFilterIndex = 0;

			var choices = TryGet(options, "choices", out var choicesValue) ? ReadChoices(choicesValue) : [];

			var folder = string.Empty;
			if (TryGet(options, "current_folder", out var folderValue) && TryReadPath(folderValue, out var folderPath))
				folder = folderPath;

			var name = string.Empty;
			if (kind == PortalChooserKind.SaveFile)
			{
				if (TryGet(options, "current_name", out var nameValue) && IsString(nameValue))
					name = PortalRequestSafety.SanitizeSuggestedName(nameValue.GetString());

				// The file being saved again wins over the separate folder and name.
				if (TryGet(options, "current_file", out var fileValue) && TryReadPath(fileValue, out var filePath) && filePath.Length > 1)
				{
					var fileName = PortalRequestSafety.SanitizeSuggestedName(System.IO.Path.GetFileName(filePath));
					var fileFolder = System.IO.Path.GetDirectoryName(filePath);
					if (fileName.Length > 0 && !string.IsNullOrEmpty(fileFolder))
					{
						name = fileName;
						folder = fileFolder;
					}
				}
			}

			var files = new List<string>();
			if (kind == PortalChooserKind.SaveFiles)
			{
				if (TryGet(options, "files", out var filesValue))
					files.AddRange(ReadFileNames(filesValue));
				if (files.Count == 0)
					return false;
			}

			var isOpen = kind == PortalChooserKind.OpenFile;
			request = new PortalChooserRequest
			{
				Kind = kind,
				AppId = PortalRequestSafety.CleanText(appId, 128),
				ParentWindow = PortalRequestSafety.TryParseX11Window(parentWindow, out _) ? parentWindow! : string.Empty,
				Title = PortalRequestSafety.CleanText(title),
				AcceptLabel = TryGet(options, "accept_label", out var label) && IsString(label) ? PortalRequestSafety.StripMnemonic(label.GetString()) : string.Empty,
				Modal = !TryGet(options, "modal", out var modal) || !IsBool(modal) || modal.GetBool(),
				Multiple = isOpen && TryGet(options, "multiple", out var multiple) && IsBool(multiple) && multiple.GetBool(),
				Directory = isOpen && TryGet(options, "directory", out var directory) && IsBool(directory) && directory.GetBool(),
				Writable = isOpen && TryGet(options, "writable", out var writable) && IsBool(writable) && writable.GetBool(),
				Filters = kind == PortalChooserKind.SaveFiles ? [] : filters,
				CurrentFilterIndex = kind == PortalChooserKind.SaveFiles ? -1 : currentFilterIndex,
				Choices = choices,
				CurrentName = name,
				CurrentFolder = folder,
				Files = files,
			};

			return true;
		}

		private static bool TryGet(IReadOnlyDictionary<string, VariantValue> options, string key, out VariantValue value)
		{
			if (options.TryGetValue(key, out var raw))
			{
				value = Unwrap(raw);
				return true;
			}

			value = default;
			return false;
		}

		private static VariantValue Unwrap(VariantValue value)
		{
			for (var depth = 0; depth < 4 && value.Type == VariantValueType.Variant; depth++)
				value = value.GetVariantValue();
			return value;
		}

		private static bool IsString(VariantValue value) => value.Type == VariantValueType.String;

		private static bool IsBool(VariantValue value) => value.Type == VariantValueType.Bool;

		private static bool IsArray(VariantValue value) => value.Type == VariantValueType.Array;

		private static bool IsStruct(VariantValue value, int fields) => value.Type == VariantValueType.Struct && value.Count == fields;

		private static string ReadText(VariantValue value, int maxLength = PortalRequestSafety.MaxTextLength)
			=> IsString(Unwrap(value)) ? PortalRequestSafety.CleanText(Unwrap(value).GetString(), maxLength) : string.Empty;

		private static bool TryReadPath(VariantValue value, out string path)
		{
			path = string.Empty;
			if (!IsArray(value) || value.ItemType != VariantValueType.Byte)
				return false;

			try
			{
				return PortalRequestSafety.TryDecodePath(value.GetArray<byte>(), out path);
			}
			catch (InvalidOperationException)
			{
				return false;
			}
		}

		private static List<PortalFilter> ReadFilters(VariantValue value)
		{
			var filters = new List<PortalFilter>();
			if (!IsArray(value))
				return filters;

			for (var i = 0; i < Math.Min(value.Count, MaxFilters); i++)
			{
				if (TryReadFilter(Unwrap(value.GetItem(i)), out var filter))
					filters.Add(filter);
			}

			return filters;
		}

		private static bool TryReadFilter(VariantValue value, out PortalFilter filter)
		{
			filter = new PortalFilter(string.Empty, []);
			value = Unwrap(value);
			if (!IsStruct(value, 2))
				return false;

			var name = ReadText(value.GetItem(0));
			var rulesValue = Unwrap(value.GetItem(1));
			if (name.Length == 0 || !IsArray(rulesValue))
				return false;

			var rules = new List<PortalFilterRule>();
			for (var i = 0; i < Math.Min(rulesValue.Count, MaxRulesPerFilter); i++)
			{
				var rule = Unwrap(rulesValue.GetItem(i));
				if (!IsStruct(rule, 2))
					continue;

				var kindValue = Unwrap(rule.GetItem(0));
				if (kindValue.Type != VariantValueType.UInt32 || kindValue.GetUInt32() > 1)
					continue;

				var pattern = ReadText(rule.GetItem(1), MaxPatternLength);
				if (pattern.Length > 0)
					rules.Add(new PortalFilterRule(kindValue.GetUInt32() == 1, pattern));
			}

			filter = new PortalFilter(name, rules);
			return true;
		}

		private static List<PortalChoice> ReadChoices(VariantValue value)
		{
			var choices = new List<PortalChoice>();
			if (!IsArray(value))
				return choices;

			var seen = new HashSet<string>(StringComparer.Ordinal);
			for (var i = 0; i < Math.Min(value.Count, MaxChoices); i++)
			{
				var item = Unwrap(value.GetItem(i));
				if (!IsStruct(item, 4))
					continue;

				var id = ReadText(item.GetItem(0));
				var label = ReadText(item.GetItem(1));
				var optionsValue = Unwrap(item.GetItem(2));
				if (id.Length == 0 || label.Length == 0 || !IsArray(optionsValue) || !seen.Add(id))
					continue;

				var options = new List<PortalChoiceOption>();
				for (var j = 0; j < Math.Min(optionsValue.Count, MaxChoiceOptions); j++)
				{
					var option = Unwrap(optionsValue.GetItem(j));
					if (!IsStruct(option, 2))
						continue;

					var optionId = ReadText(option.GetItem(0));
					var optionLabel = ReadText(option.GetItem(1));
					if (optionId.Length > 0 && optionLabel.Length > 0 && options.TrueForAll(o => o.Id != optionId))
						options.Add(new PortalChoiceOption(optionId, optionLabel));
				}

				var initial = ReadText(item.GetItem(3));
				if (options.Count == 0)
					initial = initial == "true" ? "true" : "false";
				else if (!options.Any(o => o.Id == initial))
					initial = options[0].Id;

				choices.Add(new PortalChoice(id, label, options, initial));
			}

			return choices;
		}

		private static List<string> ReadFileNames(VariantValue value)
		{
			var names = new List<string>();
			if (!IsArray(value))
				return names;

			for (var i = 0; i < Math.Min(value.Count, MaxFiles); i++)
			{
				var item = Unwrap(value.GetItem(i));
				if (!IsArray(item) || item.ItemType != VariantValueType.Byte)
					continue;

				string? text = null;
				try
				{
					var bytes = item.GetArray<byte>();
					var length = bytes.Length > 0 && bytes[^1] == 0 ? bytes.Length - 1 : bytes.Length;
					if (length > 0 && length <= PortalRequestSafety.MaxFileNameBytes && Array.IndexOf(bytes, (byte)0, 0, length) < 0)
						text = new System.Text.UTF8Encoding(false, true).GetString(bytes, 0, length);
				}
				catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
				{
				}

				var name = PortalRequestSafety.SanitizeSuggestedName(text);
				if (name.Length > 0)
					names.Add(name);
			}

			return names;
		}

		/// <summary>Compares two filters by value (name and rules, in order).</summary>
		public static bool FilterEquals(PortalFilter left, PortalFilter right)
			=> left.Name == right.Name && left.Rules.SequenceEqual(right.Rules);
	}
}
