// Copyright (c) Files Community
// Licensed under the MIT License.

using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation.Metadata;

namespace Files.App.Actions
{
	[GeneratedRichCommand]
	internal sealed partial class EmptyRecycleBinAction : BaseUIAction, IAction
	{
		private readonly IStorageTrashBinService StorageTrashBinService = Ioc.Default.GetRequiredService<IStorageTrashBinService>();
		private readonly StatusCenterViewModel StatusCenterViewModel = Ioc.Default.GetRequiredService<StatusCenterViewModel>();
		private readonly IUserSettingsService UserSettingsService = Ioc.Default.GetRequiredService<IUserSettingsService>();
		private readonly IContentPageContext context;

		public string Label
			=> Strings.EmptyRecycleBin.GetLocalizedResource();

		public string Description
			=> Strings.EmptyRecycleBinDescription.GetLocalizedResource();

		public ActionCategory Category
			=> ActionCategory.FileSystem;

		public RichGlyph Glyph
			=> new(themedIconStyle: "App.ThemedIcons.Delete");

		public override bool IsExecutable =>
			UIHelpers.CanShowDialog &&
			((context.PageType == ContentPageTypes.RecycleBin && context.HasItem) ||
			StorageTrashBinService.HasItems());

		public EmptyRecycleBinAction()
		{
			context = Ioc.Default.GetRequiredService<IContentPageContext>();

			context.PropertyChanged += Context_PropertyChanged;
		}

		public async Task ExecuteAsync(object? parameter = null)
		{
			// TODO: Use AppDialogService
			var confirmationDialog = new ContentDialog()
			{
				Title = Strings.ConfirmEmptyBinDialogTitle.GetLocalizedResource(),
				Content = Strings.ConfirmEmptyBinDialogContent.GetLocalizedResource(),
				PrimaryButtonText = Strings.Yes.GetLocalizedResource(),
				SecondaryButtonText = Strings.Cancel.GetLocalizedResource(),
				DefaultButton = ContentDialogButton.Primary
			};

			if (ApiInformation.IsApiContractPresent("Windows.Foundation.UniversalApiContract", 8))
				confirmationDialog.XamlRoot = MainWindow.Instance.Content.XamlRoot;

			if (UserSettingsService.FoldersSettingsService.DeleteConfirmationPolicy is DeleteConfirmationPolicies.Never ||
				await confirmationDialog.TryShowAsync() is ContentDialogResult.Primary)
			{
				var banner = StatusCenterHelper.AddCard_EmptyRecycleBin(ReturnResult.InProgress);
				var result = ReturnResult.Failed;
				IReadOnlyList<string> notDeleted = [];

				try
				{
					notDeleted = await StorageTrashBinService.EmptyTrashBinAsync(banner.CancellationToken);
					if (notDeleted.Count == 0)
						result = ReturnResult.Success;
				}
				catch (OperationCanceledException)
				{
					result = ReturnResult.Cancelled;
				}
				catch (Exception ex)
				{
					App.Logger.LogWarning(ex, "Could not empty the trash.");
				}

				// Whatever happened, the card in progress ends
				StatusCenterViewModel.RemoveItem(banner);

				// Post a status based on the result
				StatusCenterHelper.AddCard_EmptyRecycleBin(result);

				if (notDeleted.Count > 0)
				{
					await DialogDisplayHelper.ShowDialogAsync(
						Strings.StatusCenter_EmptyRecycleBinFailed_Header.GetLocalizedResource(),
						Strings.EmptyTrashItemsLeft.GetLocalizedResource() + "\n\n" +
							ItemNameList.Format(notDeleted, count => Strings.AndMoreItems.GetLocalizedFormatResource(count)));
				}
			}
		}

		private void Context_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			switch (e.PropertyName)
			{
				case nameof(IContentPageContext.PageType):
				case nameof(IContentPageContext.HasItem):
					OnPropertyChanged(nameof(IsExecutable));
					break;
			}
		}
	}
}
