// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Files.Platform.Linux.FileChooser
{
	/// <summary>Which portal method a chooser request came from.</summary>
	public enum PortalChooserKind
	{
		/// <summary><c>OpenFile</c>: pick files or folders.</summary>
		OpenFile,

		/// <summary><c>SaveFile</c>: pick one destination file.</summary>
		SaveFile,

		/// <summary><c>SaveFiles</c>: pick a folder to save several named files in.</summary>
		SaveFiles,
	}

	/// <summary>One rule of a filter: a glob pattern or a MIME type (the <c>(us)</c> pair of the portal).</summary>
	public sealed record PortalFilterRule(bool IsMimeType, string Pattern);

	/// <summary>A file type filter (the <c>(sa(us))</c> structure of the portal).</summary>
	public sealed record PortalFilter(string Name, IReadOnlyList<PortalFilterRule> Rules);

	/// <summary>One selectable value of a combo box choice.</summary>
	public sealed record PortalChoiceOption(string Id, string Label);

	/// <summary>
	/// An extra choice of the caller. A choice without options is a boolean (a check box whose value is <c>true</c> or <c>false</c>).
	/// </summary>
	public sealed record PortalChoice(string Id, string Label, IReadOnlyList<PortalChoiceOption> Options, string Initial)
	{
		/// <summary>Gets whether this is a check box.</summary>
		[JsonIgnore]
		public bool IsBoolean => Options.Count == 0;
	}

	/// <summary>
	/// A sanitized, size-capped chooser request. This is also the JSON the service writes to the picker process.
	/// </summary>
	public sealed record PortalChooserRequest
	{
		/// <summary>Gets the portal method.</summary>
		public PortalChooserKind Kind { get; init; }

		/// <summary>Gets the calling app's id as plain text. Empty when the caller is not sandboxed.</summary>
		public string AppId { get; init; } = string.Empty;

		/// <summary>Gets the caller's window identifier (for example <c>x11:1234</c>), or empty.</summary>
		public string ParentWindow { get; init; } = string.Empty;

		/// <summary>Gets the dialog title as plain text.</summary>
		public string Title { get; init; } = string.Empty;

		/// <summary>Gets the accept button label with the mnemonic underscore removed, or empty for the default.</summary>
		public string AcceptLabel { get; init; } = string.Empty;

		/// <summary>Gets whether the dialog must be modal for its parent.</summary>
		public bool Modal { get; init; } = true;

		/// <summary>Gets whether several items may be chosen (open only).</summary>
		public bool Multiple { get; init; }

		/// <summary>Gets whether folders are chosen instead of files (open only).</summary>
		public bool Directory { get; init; }

		/// <summary>Gets whether the caller asked to open the chosen files with write access (open only).</summary>
		public bool Writable { get; init; }

		/// <summary>Gets the offered filters. When the caller only gave a current filter, it is the single entry.</summary>
		public IReadOnlyList<PortalFilter> Filters { get; init; } = [];

		/// <summary>Gets the index in <see cref="Filters"/> that is selected first, or -1.</summary>
		public int CurrentFilterIndex { get; init; } = -1;

		/// <summary>Gets the extra choices of the caller.</summary>
		public IReadOnlyList<PortalChoice> Choices { get; init; } = [];

		/// <summary>Gets the suggested file name (a single name, never a path).</summary>
		public string CurrentName { get; init; } = string.Empty;

		/// <summary>Gets the absolute folder to start in, or empty.</summary>
		public string CurrentFolder { get; init; } = string.Empty;

		/// <summary>Gets the file names to save (<see cref="PortalChooserKind.SaveFiles"/> only; each a single name).</summary>
		public IReadOnlyList<string> Files { get; init; } = [];
	}

	/// <summary>One answered choice of the result.</summary>
	public sealed record PortalChoiceAnswer(string Id, string Value);

	/// <summary>
	/// What the picker process reports (one JSON document). <see cref="Response"/> is 0 (chosen) or 1 (cancelled by the user);
	/// everything else is decided by the service.
	/// </summary>
	public sealed record PortalPickerReport
	{
		/// <summary>Gets 0 when the user chose, 1 when the user cancelled.</summary>
		public uint Response { get; init; }

		/// <summary>Gets the chosen items as <c>file://</c> URIs (the chosen folder for <see cref="PortalChooserKind.SaveFiles"/>).</summary>
		public IReadOnlyList<string> Uris { get; init; } = [];

		/// <summary>Gets the index of the selected filter in the request's filter list, or -1.</summary>
		public int FilterIndex { get; init; } = -1;

		/// <summary>Gets the answers to the request's choices.</summary>
		public IReadOnlyList<PortalChoiceAnswer> Choices { get; init; } = [];
	}

	/// <summary>The validated answer the service sends to the portal.</summary>
	public sealed record PortalChooserResult(uint Response, IReadOnlyList<string> Uris, PortalFilter? CurrentFilter, IReadOnlyList<PortalChoiceAnswer> Choices, bool Writable)
	{
		/// <summary>Gets an answer without results.</summary>
		public static PortalChooserResult WithoutResults(uint response) => new(response, [], null, [], false);
	}

	[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
	[JsonSerializable(typeof(PortalChooserRequest))]
	[JsonSerializable(typeof(PortalPickerReport))]
	internal sealed partial class PortalChooserJsonContext : JsonSerializerContext
	{
	}
}
