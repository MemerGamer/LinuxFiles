// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Data.EventArguments;
using Files.App.Utils.CommandLine;
using Files.App.Utils.Storage;
using Files.App.ViewModels;
using Files.App.Views;
using Files.Platform.Abstractions.Instance;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Media.Animation;
using System.IO;
using Windows.Storage;

namespace Files.App
{
	/// <summary>
	/// Turns command lines (first launch, forwarded second launches) and FileManager1 requests into navigation on the desktop (Linux) build.
	/// Replaces the WinAppSDK activation switch in <c>MainWindow.InitializeApplicationAsync</c>.
	/// </summary>
	internal static class DesktopActivation
	{
		/// <summary>
		/// Converts a request into command line options.
		/// </summary>
		public static DesktopLaunchOptions ToOptions(InstanceRequest request)
		{
			switch (request.Kind)
			{
				case InstanceRequestKind.ShowFolders:
					return new DesktopLaunchOptions(request.Arguments, [], false, false);

				case InstanceRequestKind.ShowItems:
					return new DesktopLaunchOptions([], request.Arguments, false, false);

				case InstanceRequestKind.ShowItemProperties:
					// The items are also revealed, so the cap applies to the tabs as well as to the windows
					var items = PropertiesRequest.Select(request.Arguments, path => File.Exists(path) || Directory.Exists(path));
					return new DesktopLaunchOptions([], items, false, false) { Properties = items };

				default:
					return DesktopCommandLine.Parse(request.Arguments, request.WorkingDirectory);
			}
		}

		/// <summary>
		/// Opens what the options ask for. Must run on the UI thread. With nothing to open, only shows the window (or the default start page on the first call).
		/// </summary>
		public static async Task ApplyAsync(DesktopLaunchOptions options, bool isFirstLaunch)
		{
			var window = MainWindow.Instance;
			var rootFrame = window.EnsureRootFrame();
			if (rootFrame is null)
				return;

			var targets = BuildTargets(options);

			var hasMainPage = rootFrame.Content is MainPage && MainPageViewModel.AppInstances.Any();
			if (!hasMainPage)
			{
				// First start (or the main page is gone): the first target becomes the initial tab
				if (targets.Count == 0)
				{
					rootFrame.Navigate(typeof(MainPage), null, new SuppressNavigationTransitionInfo());
				}
				else
				{
					rootFrame.Navigate(typeof(MainPage), targets[0], new SuppressNavigationTransitionInfo());
					targets.RemoveAt(0);
				}
			}

			// LINUX-TODO(window): --new-window is treated as a new tab because the app has a single main window
			foreach (var target in targets)
				await OpenTargetAsync(target);

			window.Activate();

			if (options.Properties.Count > 0)
				await OpenPropertiesAsync(options.Properties);
		}

		private static async Task OpenPropertiesAsync(IReadOnlyList<string> paths)
		{
			try
			{
				var context = Ioc.Default.GetRequiredService<IContentPageContext>();

				// A tab opened just above has no shell page until it is loaded
				IShellPage? shellPage = null;
				for (var i = 0; i < 50 && shellPage?.ShellViewModel is null; i++)
				{
					await Task.Delay(100);
					shellPage = context.ShellPage;
				}

				if (shellPage?.ShellViewModel is null)
				{
					App.Logger.LogWarning("No page was ready to show the requested properties.");
					return;
				}

				foreach (var path in paths)
					FilePropertiesHelpers.OpenPropertiesWindow(CreateItem(path), shellPage);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "Failed to show the requested properties.");
			}
		}

		// The properties pages read the rest from the path; the listing of the tab may not be ready yet
		private static ListedItem CreateItem(string path)
		{
			var isFolder = Directory.Exists(path);
			FileSystemInfo info = isFolder ? new DirectoryInfo(path) : new FileInfo(path);
			var name = Path.GetFileName(path) is { Length: > 0 } fileName ? fileName : path;
			var extension = isFolder ? null : Path.GetExtension(path);
			var typeName = isFolder ? Strings.Folder.GetLocalizedResource() : FileTypesHelper.GetLocalizedTypeName(extension!);

			var item = new ListedItem(null)
			{
				PrimaryItemAttribute = isFolder ? StorageItemTypes.Folder : StorageItemTypes.File,
				ItemPath = path,
				ItemNameRaw = name,
				FileExtension = extension,
				ItemType = string.IsNullOrEmpty(typeName) ? Strings.File.GetLocalizedResource() : typeName,
				ItemDateModifiedReal = info.LastWriteTime,
				ItemDateCreatedReal = info.CreationTime,
				ItemDateAccessedReal = info.LastAccessTime,
			};

			// A broken link has no length of its own
			if (info is FileInfo { Exists: true } file)
			{
				item.FileSizeBytes = file.Length;
				item.FileSize = file.Length.ToSizeString();
			}

			return item;
		}

		private static List<PaneNavigationArguments> BuildTargets(DesktopLaunchOptions options)
		{
			var targets = new List<PaneNavigationArguments>();

			foreach (var path in options.Paths)
			{
				// A file path reveals the file in its folder instead of failing to open it as a folder
				if (File.Exists(path) && Path.GetDirectoryName(path) is { Length: > 0 } parent)
					targets.Add(new() { LeftPaneNavPathParam = parent, LeftPaneSelectItemParam = Path.GetFileName(path) });
				else
					targets.Add(new() { LeftPaneNavPathParam = path });
			}

			foreach (var path in options.Selects)
			{
				if (Path.GetDirectoryName(path) is { Length: > 0 } parent)
					targets.Add(new() { LeftPaneNavPathParam = parent, LeftPaneSelectItemParam = Path.GetFileName(path) });
			}

			return targets;
		}

		private static async Task OpenTargetAsync(PaneNavigationArguments target)
		{
			try
			{
				var existing = MainPageViewModel.AppInstances
					.Select((tab, index) => (tab, index))
					.FirstOrDefault(x => x.tab.NavigationParameter?.NavigationParameter is PaneNavigationArguments existingArgs
						&& existingArgs.LeftPaneNavPathParam == target.LeftPaneNavPathParam
						&& target.LeftPaneSelectItemParam is null);

				if (existing.tab is not null)
					App.AppModel.TabStripSelectedIndex = existing.index;
				else
					await NavigationHelpers.AddNewTabByParamAsync(typeof(ShellPanesPage), target);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "Failed to open a requested location.");
			}
		}
	}
}
