// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.ViewModels.Properties;
using Files.Platform.Abstractions.Clipboard;
using Files.Platform.Abstractions.Versions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Files.App.Views.Properties
{
	public sealed partial class PreviousVersionsPage : BasePropertiesPage
	{
		public PreviousVersionsViewModel VersionsViewModel { get; private set; } = null!;

		private CancellationToken _cancellationToken;

		public PreviousVersionsPage()
		{
			InitializeComponent();
		}

		protected override async void OnNavigatedTo(NavigationEventArgs e)
		{
			var parameter = (PropertiesPageNavigationParameter)e.Parameter;
			_cancellationToken = parameter.CancellationTokenSource?.Token ?? default;
			VersionsViewModel = new PreviousVersionsViewModel((parameter.Parameter as ListedItem)?.ItemPath ?? string.Empty);
			Bindings.Update();

			base.OnNavigatedTo(e);

			await VersionsViewModel.LoadAsync(_cancellationToken);
		}

		private async void OpenButton_Click(object sender, RoutedEventArgs e)
		{
			if (VersionsViewModel.SelectedVersion is not { } item)
				return;

			if (await VersionsViewModel.GetPathForOpeningAsync(item, _cancellationToken) is { } path)
				await NavigationHelpers.OpenPath(path, AppInstance, forceOpenInNewTab: true);
		}

		private async void CopyButton_Click(object sender, RoutedEventArgs e)
		{
			if (VersionsViewModel.SelectedVersion is not { } item)
				return;

			// Copy only: a cut would move the item out of the snapshot
			var copied = Ioc.Default.GetService<IClipboardService>() is { IsAvailable: true } clipboard &&
				await clipboard.SetFilesAsync([item.Version.Path], ClipboardOperation.Copy);
			VersionsViewModel.StatusText = copied
				? Strings.PreviousVersionsCopied.GetLocalizedResource()
				: Strings.PreviousVersionsCopyFailed.GetLocalizedResource();
		}

		private async void RestoreButton_Click(object sender, RoutedEventArgs e)
		{
			if (VersionsViewModel.SelectedVersion is not { } item)
				return;

			var version = item.Version;
			if (!version.CanRestoreCopy && !version.CanReplace)
			{
				VersionsViewModel.StatusText = Strings.PreviousVersionsRootFolder.GetLocalizedResource();
				return;
			}

			var text = version.IsDirectory
				? Strings.PreviousVersionsRestoreFolderText.GetLocalizedResource()
				: Strings.PreviousVersionsRestoreText.GetLocalizedResource();

			var dialog = new ContentDialog
			{
				Title = Strings.PreviousVersionsRestoreTitle.GetLocalizedResource(),
				Content = new TextBlock
				{
					Text = string.Join(Environment.NewLine + Environment.NewLine,
						string.Format(Strings.PreviousVersionsRestoreSource.GetLocalizedResource(), item.SnapshotName) + Environment.NewLine +
						string.Format(Strings.PreviousVersionsRestoreFrom.GetLocalizedResource(), DisplaySanitizer.Field(version.Path)),
						text),
					TextWrapping = TextWrapping.WrapWholeWords,
				},
				PrimaryButtonText = Strings.PreviousVersionsKeepBoth.GetLocalizedResource(),
				SecondaryButtonText = version.CanReplace ? Strings.ReplaceExisting.GetLocalizedResource() : string.Empty,
				CloseButtonText = Strings.Cancel.GetLocalizedResource(),
				DefaultButton = ContentDialogButton.Primary,
				XamlRoot = XamlRoot,
			};

			var mode = await dialog.ShowAsync() switch
			{
				ContentDialogResult.Primary => VersionRestoreMode.KeepBoth,
				ContentDialogResult.Secondary => VersionRestoreMode.Replace,
				_ => (VersionRestoreMode?)null,
			};

			if (mode is { } chosen)
				await VersionsViewModel.RestoreAsync(item, chosen, _cancellationToken);
		}

		public override Task<bool> SaveChangesAsync()
			=> Task.FromResult(true);

		public override void Dispose()
		{
		}
	}
}
