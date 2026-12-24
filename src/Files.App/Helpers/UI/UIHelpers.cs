// Copyright (c) Files Community
// Licensed under the MIT License.

using CommunityToolkit.WinUI;
using Files.App.Controls;
using Files.App.Helpers.Application;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using WinRT;

namespace Files.App.Helpers
{
	public static class UIHelpers
	{
		public static event PropertyChangedEventHandler? PropertyChanged;

		public static void RunAfterNextRender(this FrameworkElement element, Action action)
		{
			if (!element.IsLoaded)
				return;

			var canceled = false;
			element.Unloaded += OnUnloaded;
			CompositionTarget.Rendered += OnRendered;

			void OnUnloaded(object sender, RoutedEventArgs e)
			{
				canceled = true;
				element.Unloaded -= OnUnloaded;
				CompositionTarget.Rendered -= OnRendered;
			}

			void OnRendered(object? sender, RenderedEventArgs e)
			{
				CompositionTarget.Rendered -= OnRendered;
				// Keep the deferred work outside the rendering callback itself.
				if (!element.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
				{
					element.Unloaded -= OnUnloaded;
					if (!canceled && element.IsLoaded)
						action();
				}))
				{
					element.Unloaded -= OnUnloaded;
				}
			}
		}

		/// <summary>
		/// True if a user-editable text input currently owns keyboard focus within the given XamlRoot.
		/// Used to gate code that programmatically reassigns focus on a background-completion
		/// callback (e.g. folder-load done), so the user's typing isn't yanked away.
		/// </summary>
		[DynamicWindowsRuntimeCast(typeof(TextBox))]
		[DynamicWindowsRuntimeCast(typeof(RichEditBox))]
		[DynamicWindowsRuntimeCast(typeof(PasswordBox))]
		[DynamicWindowsRuntimeCast(typeof(AutoSuggestBox))]
		[DynamicWindowsRuntimeCast(typeof(Frame))]
		public static bool IsTextInputFocused(XamlRoot? xamlRoot)
		{
			if (xamlRoot is null)
				return false;

			if (FocusManager.GetFocusedElement(xamlRoot) is TextBox or RichEditBox or PasswordBox or AutoSuggestBox)
				return true;

			// The Omnibar holds an internal focus DP that stays true while its suggestion popup is
			// open (the popup root sits outside the omnibar's visual ancestry, so GetFocusedElement
			// alone misses it). Consult that DP as a fallback.
			try
			{
				var omnibar = (MainWindow.Instance.Content as Frame)?.FindDescendant<Omnibar>();
				return omnibar?.IsFocused == true;
			}
			// Window.Content throws RO_E_CLOSED when the window was closed while a queued
			// focus callback (e.g. tab CurrentInstanceChanged) was still in flight
			catch (COMException)
			{
				return false;
			}
		}

		private static bool canShowDialog = true;
		public static bool CanShowDialog
		{
			get => canShowDialog;
			private set
			{
				if (value == canShowDialog)
					return;
				canShowDialog = value;
				PropertyChanged?.Invoke(null, new PropertyChangedEventArgs(nameof(CanShowDialog)));
			}
		}

		/// <summary>
		/// Displays a toast or dialog to indicate the result of
		/// a device ejection operation.
		/// </summary>
		/// <param name="type">Type of drive to eject</param>
		/// <param name="result">Only true implies a successful device ejection</param>
		/// <returns></returns>
		public static async Task ShowDeviceEjectResultAsync(Data.Items.DriveType type, bool result)
		{
			if (type != Data.Items.DriveType.CDRom && result)
			{
				Debug.WriteLine("Device successfully ejected");

				SafetyExtensions.IgnoreExceptions(() =>
				{
					AppToastNotificationHelper.ShowDriveEjectToast();
				});
			}
			else if (!result)
			{
				Debug.WriteLine("Can't eject device");

				await DialogDisplayHelper.ShowDialogAsync(
					Strings.EjectNotificationErrorDialogHeader.GetLocalizedResource(),
					Strings.EjectNotificationErrorDialogBody.GetLocalizedResource());
			}
		}

		/// <summary>Completes when the question asked before closing is answered; null when it is not shown.</summary>
		private static Task? closeQuestion;

		public static async Task<ContentDialogResult> TryShowAsync(this ContentDialog dialog)
		{
			// The dialogs of running operations wait until the user has chosen whether to stop them
			while (closeQuestion is { } question)
				await question;

			if (!canShowDialog || Ioc.Default.GetRequiredService<StatusCenterViewModel>().PendingOperations.IsStopping)
				return ContentDialogResult.None;

			return await ShowCoreAsync(dialog);
		}

		/// <summary>
		/// Shows the question asked before closing while operations are running. An open dialog is answered first.
		/// <paramref name="pointless"/> takes the question away again.
		/// </summary>
		public static async Task ShowCloseQuestionAsync(ContentDialog dialog, CancellationToken pointless)
		{
			while (!canShowDialog && !pointless.IsCancellationRequested)
				await WaitForDialogAsync(pointless);

			if (pointless.IsCancellationRequested)
				return;

			var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			closeQuestion = answered.Task;
			try
			{
				using var registration = pointless.Register(dialog.Hide);
				await ShowCoreAsync(dialog);
			}
			finally
			{
				closeQuestion = null;
				answered.SetResult();
			}
		}

		private static async Task WaitForDialogAsync(CancellationToken cancellationToken)
		{
			var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			using var registration = cancellationToken.Register(() => closed.TrySetResult());
			PropertyChanged += OnChanged;
			try
			{
				await closed.Task;
			}
			finally
			{
				PropertyChanged -= OnChanged;
			}

			void OnChanged(object? sender, PropertyChangedEventArgs e) => closed.TrySetResult();
		}

		private static async Task<ContentDialogResult> ShowCoreAsync(ContentDialog dialog)
		{
			try
			{
				CanShowDialog = false;
				return await SetContentDialogRoot(dialog).ShowAsync();
			}
			catch // A content dialog is already open
			{
				return ContentDialogResult.None;
			}
			finally
			{
				CanShowDialog = true;
			}
		}

		[DynamicWindowsRuntimeCast(typeof(ContentDialog))]
		public static async Task<DialogResult> TryShowAsync<TViewModel>(this IDialog<TViewModel> dialog)
			where TViewModel : class, INotifyPropertyChanged
		{
			return (DialogResult)await ((ContentDialog)dialog).TryShowAsync();
		}

		// WINUI3
		private static ContentDialog SetContentDialogRoot(ContentDialog contentDialog)
		{
			if (Windows.Foundation.Metadata.ApiInformation.IsApiContractPresent("Windows.Foundation.UniversalApiContract", 8))
			{
				contentDialog.XamlRoot = MainWindow.Instance.Content.XamlRoot;
			}
			return contentDialog;
		}

		[DynamicWindowsRuntimeCast(typeof(ContentDialog))]
		public static void CloseAllDialogs()
		{
			if (MainWindow.Instance?.Content?.XamlRoot == null)
				return;

			var openedDialogs = VisualTreeHelper.GetOpenPopupsForXamlRoot(MainWindow.Instance.Content.XamlRoot);

			foreach (var item in openedDialogs)
				if (item.Child is ContentDialog dialog)
					dialog.Hide();
		}

		private static IEnumerable<IconFileInfo> SidebarIconResources = LoadSidebarIconResources();

		private static IconFileInfo? ShieldIconResource = LoadShieldIconResource();

		private static IconFileInfo? SearchIconResource = LoadSearchIconResource();

		public static IconFileInfo? GetSidebarIconResourceInfo(int index)
		{
			var icons = UIHelpers.SidebarIconResources;
			return icons?.FirstOrDefault(x => x.Index == index);
		}

		public static async Task<BitmapImage?> GetSidebarIconResource(int index)
		{
			var iconInfo = GetSidebarIconResourceInfo(index);

			return iconInfo is not null
				? await iconInfo.IconData.ToBitmapAsync()
				: null;
		}

		public static async Task<BitmapImage?> GetShieldIconResource()
		{
			return ShieldIconResource is not null
				? await ShieldIconResource.IconData.ToBitmapAsync()
				: null;
		}

		public static async Task<BitmapImage?> GetSearchIconResource()
		{
			return SearchIconResource is not null
				? await SearchIconResource.IconData.ToBitmapAsync()
				: null;
		}

		private static IEnumerable<IconFileInfo> LoadSidebarIconResources()
		{
			// LINUX-TODO(icons): imageres.dll icons do not exist on Linux
			return [];
		}

		private static IconFileInfo? LoadShieldIconResource()
		{
			return null;
		}

		private static IconFileInfo? LoadSearchIconResource()
		{
			return null;
		}

		/// <summary>
		/// Gets the global cursor position in physical screen pixels. Always false off Windows.
		/// </summary>
		public static bool TryGetCursorPosition(out System.Drawing.Point point)
		{
			// LINUX-TODO(cursor): Uno has no global cursor position
			point = default;
			return false;
		}

		/// <summary>
		/// Gets the screen position of the main window's client-area origin. Always false off Windows.
		/// </summary>
		public static bool TryGetMainWindowClientOrigin(out System.Drawing.Point origin)
		{
			origin = new System.Drawing.Point(0, 0);
			return false;
		}
	}
}
