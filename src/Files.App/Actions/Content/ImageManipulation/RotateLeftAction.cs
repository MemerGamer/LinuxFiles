// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.App.Actions
{
	[GeneratedRichCommand]
	internal sealed partial class RotateLeftAction : BaseRotateAction
	{
		public override string Label
			=> Strings.RotateLeft.GetLocalizedResource();

		public override string Description
			=> Strings.RotateLeftDescription.GetLocalizedFormatResource(context.SelectedItems.Count);

		public override RichGlyph Glyph
			=> new(themedIconStyle: "App.ThemedIcons.ImageRotate.ACW");

		protected override bool IsClockwise
			=> false;
	}
}
