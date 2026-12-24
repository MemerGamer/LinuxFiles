// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Abstractions.Imaging;
using Microsoft.Extensions.Logging;
using System.IO;

namespace Files.App.Actions
{
	internal abstract class BaseRotateAction : ObservableObject, IAction
	{
		protected readonly IContentPageContext context;

		private const int MaxListedFailures = 10;

		private readonly IImageRotationService _imageRotationService;

		private readonly InfoPaneViewModel _infoPaneViewModel;

		public abstract string Label { get; }

		public abstract string Description { get; }

		public virtual ActionCategory Category
			=> ActionCategory.Image;

		public abstract RichGlyph Glyph { get; }

		protected abstract bool IsClockwise { get; }

		public bool IsExecutable =>
			context.ShellPage is not null &&
			context.ShellPage.SlimContentPage is not null &&
			context.PageType != ContentPageTypes.RecycleBin &&
			context.PageType != ContentPageTypes.ZipFolder &&
			context.PageType != ContentPageTypes.ReleaseNotes &&
			context.PageType != ContentPageTypes.Settings &&
			context.HasSelection &&
			context.SelectedItems.All(x => Path.IsPathRooted(x.ItemPath) && _imageRotationService.CanRotate(x.FileExtension));

		public BaseRotateAction()
		{
			context = Ioc.Default.GetRequiredService<IContentPageContext>();
			_imageRotationService = Ioc.Default.GetRequiredService<IImageRotationService>();
			_infoPaneViewModel = Ioc.Default.GetRequiredService<InfoPaneViewModel>();

			context.PropertyChanged += Context_PropertyChanged;
		}

		public async Task ExecuteAsync(object? parameter = null)
		{
			var failures = new List<string>();
			using var operation = Ioc.Default.GetRequiredService<StatusCenterViewModel>().PendingOperations.Begin();
			foreach (var image in context.SelectedItems.ToArray())
			{
				try
				{
					await _imageRotationService.RotateAsync(image.ItemPath!, IsClockwise, operation.Token);
				}
				catch (OperationCanceledException)
				{
					// The app is closing
					return;
				}
				catch (Exception ex) when (ex is ImageNotRotatableException or IOException or UnauthorizedAccessException)
				{
					App.Logger.LogWarning(ex, "Failed to rotate an image.");
					var reason = ex switch
					{
						ImageNotRotatableException => Strings.RotateImageUnsupported.GetLocalizedResource(),
						_ when FileOperationErrorText.IsReadOnlyDrive(ex) => Strings.ErrorDialogReadOnlyDrive.GetLocalizedResource(),
						UnauthorizedAccessException => Strings.AccessDenied.GetLocalizedResource(),
						_ => ex.Message,
					};
					failures.Add($"{image.Name}: {reason}");
				}
			}

			context.ShellPage?.SlimContentPage?.ItemManipulationModel?.RefreshItemsThumbnail();

			await _infoPaneViewModel.UpdateSelectedItemPreviewAsync();

			if (failures.Count > 0)
			{
				var listed = string.Join(Environment.NewLine, failures.Take(MaxListedFailures));
				await DialogDisplayHelper.ShowDialogAsync(
					Strings.FailedToRotateImage.GetLocalizedResource(),
					failures.Count > MaxListedFailures ? listed + Environment.NewLine + "…" : listed);
			}
		}

		private void Context_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName is nameof(IContentPageContext.SelectedItems))
				OnPropertyChanged(nameof(IsExecutable));
		}
	}
}
