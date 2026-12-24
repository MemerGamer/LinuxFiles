// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.App.Actions
{
	[GeneratedRichCommand]
	internal sealed partial class RotateRightAction : BaseRotateAction
	{
		public override string Label
			=> Strings.RotateRight.GetLocalizedResource();

		public override string Description
			=> Strings.RotateRightDescription.GetLocalizedFormatResource(context.SelectedItems.Count);

		public override RichGlyph Glyph
			=> new(themedIconStyle: "App.ThemedIcons.ImageRotate.CW");

		protected override bool IsClockwise
			=> true;
	}
}
