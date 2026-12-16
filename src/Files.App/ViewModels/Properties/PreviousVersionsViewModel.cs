// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Abstractions.Versions;
using Files.Shared.Helpers;
using Microsoft.Extensions.Logging;
using System.IO;

namespace Files.App.ViewModels.Properties
{
	/// <summary>One row of the "Previous versions" page. All text from the storage is sanitized for display.</summary>
	public sealed class PreviousVersionItem
	{
		public PreviousVersion Version { get; }

		public string Title { get; }

		public string Subtitle { get; }

		public string SnapshotName { get; }

		public PreviousVersionItem(PreviousVersion version, IDateTimeFormatter formatter)
		{
			Version = version;
			SnapshotName = DisplaySanitizer.Field(version.SnapshotName);
			Title = formatter.ToLongLabel(version.ModifiedUtc);

			var snapshot = string.Format(Strings.PreviousVersionsSnapshot.GetLocalizedResource(), SnapshotName);
			if (version.SnapshotTimeUtc is { } taken)
				snapshot = $"{snapshot} ({formatter.ToLongLabel(taken)})";

			Subtitle = version.IsDirectory ? snapshot : $"{snapshot} · {version.Size.ToSizeString()}";
		}
	}

	/// <summary>
	/// Backs the "Previous versions" page. Restoring is only done through <see cref="RestoreAsync"/> after the page asked the user.
	/// </summary>
	public sealed partial class PreviousVersionsViewModel : ObservableObject
	{
		private readonly IPreviousVersionsService _service = Ioc.Default.GetRequiredService<IPreviousVersionsService>();

		private readonly string _path;

		public ObservableCollection<PreviousVersionItem> Versions { get; } = [];

		[ObservableProperty]
		[NotifyPropertyChangedFor(nameof(HasSelection), nameof(CanOpen))]
		public partial PreviousVersionItem? SelectedVersion { get; set; }

		[ObservableProperty]
		public partial string StatusText { get; set; } = string.Empty;

		[ObservableProperty]
		[NotifyPropertyChangedFor(nameof(HasSelection), nameof(CanOpen))]
		public partial bool IsBusy { get; set; }

		public bool HasSelection => SelectedVersion is not null && !IsBusy;

		public bool CanOpen => HasSelection && SelectedVersion!.Version.CanOpen;

		partial void OnSelectedVersionChanged(PreviousVersionItem? value)
		{
			StatusText = value is { Version.CanOpen: false } ? Strings.PreviousVersionsWritableFolder.GetLocalizedResource() : string.Empty;
		}

		public PreviousVersionsViewModel(string path)
		{
			_path = path;
		}

		public async Task LoadAsync(CancellationToken cancellationToken)
		{
			IsBusy = true;
			StatusText = Strings.Loading.GetLocalizedResource();
			try
			{
				var formatter = Ioc.Default.GetRequiredService<IDateTimeFormatter>();
				var versions = await _service.FindAsync(_path, cancellationToken);
				Versions.Clear();
				foreach (var version in versions)
					Versions.Add(new PreviousVersionItem(version, formatter));

				StatusText = Versions.Count == 0 ? Strings.PreviousVersionsNone.GetLocalizedResource() : string.Empty;
				SelectedVersion = Versions.FirstOrDefault();
			}
			catch (OperationCanceledException)
			{
			}
			finally
			{
				IsBusy = false;
			}
		}

		public async Task<string?> GetPathForOpeningAsync(PreviousVersionItem item, CancellationToken cancellationToken)
			=> await RunAsync(() => _service.GetPathForOpeningAsync(item.Version, cancellationToken), Strings.PreviousVersionsOpenFailed.GetLocalizedResource());

		public async Task RestoreAsync(PreviousVersionItem item, VersionRestoreMode mode, CancellationToken cancellationToken)
		{
			var restored = await RunAsync(() => _service.RestoreAsync(item.Version, mode, cancellationToken), Strings.PreviousVersionsRestoreFailed.GetLocalizedResource());
			if (restored is null)
				return;

			var message = string.Format(Strings.PreviousVersionsRestored.GetLocalizedResource(), DisplaySanitizer.Field(Path.GetFileName(restored)));

			// A replaced file now matches its version, so the list changes
			if (mode == VersionRestoreMode.Replace)
				await LoadAsync(cancellationToken);

			StatusText = message;
		}

		private async Task<string?> RunAsync(Func<Task<string>> action, string failureFormat)
		{
			IsBusy = true;
			StatusText = Strings.Loading.GetLocalizedResource();
			try
			{
				var result = await action();
				StatusText = string.Empty;
				return result;
			}
			catch (OperationCanceledException)
			{
				StatusText = string.Empty;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
			{
				App.Logger.LogWarning(ex, "A previous version of {Path} could not be used", LogPathHelper.RedactPath(_path));
				StatusText = string.Format(failureFormat, DisplaySanitizer.Field(ex.Message));
			}
			finally
			{
				IsBusy = false;
			}

			return null;
		}
	}
}
