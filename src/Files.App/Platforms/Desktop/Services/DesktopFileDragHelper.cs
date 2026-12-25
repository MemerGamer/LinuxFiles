// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Controls.DragDrop;
using Files.Platform.Abstractions.Clipboard;
using Microsoft.Extensions.Logging;
using System.IO;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop;

namespace Files.App.Services.Desktop
{
	/// <summary>
	/// Desktop (Linux) glue between Files' copy, cut, paste and drag code and <see cref="IClipboardService"/> / <see cref="IFileDragSource"/>,
	/// which exchange file lists with other applications through X11 (<c>text/uri-list</c>, <c>x-special/gnome-copied-files</c>).
	/// </summary>
	/// <remarks>
	/// Uno's X11 clipboard can only offer text, URI and HTML, and its host cannot start a drag towards other windows, so both go through
	/// the Files.Platform.Linux X11 selection host. The Windows build keeps using <c>DataPackage</c> and OLE.
	/// </remarks>
	internal static class DesktopFileDragHelper
	{
		private static IClipboardService? Clipboard => Ioc.Default.GetService<IClipboardService>();

		private static IFileDragSource? DragSource => Ioc.Default.GetService<IFileDragSource>();

		/// <summary>
		/// Publishes the copied or cut items so other applications can paste them. Call after <c>Clipboard.SetContent</c>, because the
		/// last owner of the X11 clipboard wins.
		/// </summary>
		public static async Task PublishFilesAsync(IEnumerable<string?> paths, DataPackageOperation operation)
		{
			try
			{
				if (Clipboard is not { IsAvailable: true } clipboard)
					return;

				var existing = ExistingPaths(paths);
				if (existing.Count == 0)
					return;

				await clipboard.SetFilesAsync(existing, operation.HasFlag(DataPackageOperation.Move) ? ClipboardOperation.Cut : ClipboardOperation.Copy);
			}
			catch (Exception ex)
			{
				App.Logger?.LogWarning(ex, "Failed to publish the copied files on the clipboard.");
			}
		}

		/// <summary>
		/// Pastes a file list placed on the clipboard by Files or another file manager, honouring cut (move) as well as copy.
		/// Returns <see langword="false"/> when the clipboard holds no file list, so the caller can fall back to the generic paste.
		/// </summary>
		public static async Task<bool> TryPasteFilesAsync(string destinationPath, IShellPage associatedInstance)
		{
			try
			{
				if (Clipboard is not { IsAvailable: true } clipboard)
					return false;

				if (await clipboard.GetFilesAsync() is not { Paths.Count: > 0 } list)
					return false;

				var existing = ExistingPaths(list.Paths);
				if (existing.Count == 0)
					return false;

				var source = existing
					.Select(path => StorageHelpers.FromPathAndType(path, Directory.Exists(path) ? FilesystemItemType.Directory : FilesystemItemType.File))
					.ToList();
				var destinations = source.Select(item => PathNormalization.Combine(destinationPath, item.Name)).ToList();

				if (list.Operation == ClipboardOperation.Cut)
				{
					// A cut can be pasted once, also from the clipboard inside the app
					await CutPaste.MoveAsync(
						() => associatedInstance.FilesystemHelpers.MoveItemsAsync(source, destinations, false, true),
						() =>
						{
							// Something else may have been copied during the move
							FileClipboard.ClearCut(list.Paths);
							return clipboard.ClearAsync(list);
						});
				}
				else
				{
					await associatedInstance.FilesystemHelpers.CopyItemsAsync(source, destinations, false, true);
				}

				associatedInstance.SlimContentPage?.ItemManipulationModel?.RefreshItemsOpacity();
				await associatedInstance.RefreshIfNoWatcherExistsAsync();
				return true;
			}
			catch (Exception ex)
			{
				App.Logger?.LogWarning(ex, "Failed to paste the file list from the clipboard.");
				return false;
			}
		}

		/// <summary>
		/// Makes a drag of <paramref name="paths"/> available to other applications. When the Uno host drags to other clients
		/// itself (Wayland, and X11 with <c>UNO_X11_NATIVE_DRAG</c>) the dragged <paramref name="data"/> carries the file list
		/// (<c>text/uri-list</c>) and the host offers it; otherwise the Files X11 selection host follows the pointer.
		/// </summary>
		public static void StartDrag(DataPackage data, IEnumerable<string?> paths)
		{
			data.Properties[FileDragActions.InternalDragProperty] = true;
			if (!HostDragsToOtherApps)
			{
				StartExternalDrag(paths);
				return;
			}

			var existing = ExistingPaths(paths);
			if (existing.Count > 0)
				DesktopPlatform.SetDraggedFiles(data, existing);
		}

		/// <summary>
		/// Starts offering the dragged items to other applications while the pointer is outside this window. Returns immediately; the
		/// drag source follows the pointer until the primary button is released.
		/// </summary>
		public static void StartExternalDrag(IEnumerable<string?> paths)
		{
			if (DragSource is not { IsDragSupported: true } source)
				return;

			var existing = ExistingPaths(paths);
			if (existing.Count == 0)
				return;

			_ = DragAsync(source, existing);

			static async Task DragAsync(IFileDragSource source, List<string> existing)
			{
				try
				{
					await source.DragFilesAsync(existing);
				}
				catch (Exception ex)
				{
					App.Logger?.LogWarning(ex, "Dragging files to another application failed.");
				}
			}
		}

		private static readonly OwnFileDrag s_ownDrag = new();

		/// <summary>
		/// Gets the items of a drag that this process started with the X11 drag source, when <paramref name="dropSession"/> (the data view of
		/// a drop) is the drop of that drag, otherwise null.
		/// On X11 such a drag also arrives at Files' own window, as a drop from another application (the framework has no drag
		/// inside a window), so the drop is recognised and its items are taken from the drag.
		/// </summary>
		public static IReadOnlyList<string>? OwnDragItems(DataPackageView dropSession)
			=> s_ownDrag.ItemsForDrop(dropSession, DragSource?.RunningDragPaths);

		// The Linux platform library is not part of the other desktop heads
		private const string UriListFormat = "text/uri-list";

		private static readonly ExternalFileDrop s_externalDrop = new();

		/// <summary>
		/// Gets the files that another application offers in the drag that is over this window, read once per drop from the drag source
		/// with a time limit, or null when this host does not read them (the framework's own transport is used then).
		/// </summary>
		/// <remarks>
		/// On X11 the framework hands the data of such a drop over lazily, after it has told the source that the drop is finished, and the
		/// source gives the data up by then; it also waits for a silent source on its event thread. Reading from the source while the drag is
		/// over the window (the first drag-over event starts it) avoids both.
		/// </remarks>
		public static async Task<IReadOnlyList<string>?> ExternalDropItemsAsync(DataPackageView dropSession)
		{
			try
			{
				var isX11 = !MainWindow.Instance.IsWaylandWindow;
				var offersUriList = dropSession.Contains(UriListFormat);
				if (DragSource is not { IsDragSupported: true } source ||
					!ExternalFileDrop.ShouldReadFromSource(isX11, offersUriList, OwnDragItems(dropSession) is not null))
				{
					return null;
				}

				var started = Environment.TickCount64;
				var items = await s_externalDrop.ItemsForDrop(dropSession, async ct => await source.ReadDroppedFilesAsync(ct) ?? []);
				if (items.Count == 0)
					App.Logger?.LogWarning("The drag from another application gave no files (the source did not offer or answer in time, {Milliseconds} ms).", Environment.TickCount64 - started);

				return items;
			}
			catch (Exception ex)
			{
				App.Logger?.LogWarning(ex, "Could not read the files of a drag from another application.");
				return [];
			}
		}

		/// <summary>
		/// Gets the modifier keys held during a drag started in this window, which reaches its drop targets without them.
		/// </summary>
		public static DragDropModifiers HeldModifiers
		{
			get
			{
				var held = DragSource?.HeldModifiers ?? FileDragModifiers.None;
				return FileDragActions.ModifiersFromKeys(held.HasFlag(FileDragModifiers.Control), held.HasFlag(FileDragModifiers.Shift), held.HasFlag(FileDragModifiers.Alt));
			}
		}

		// FilesUnoX11NativeDrag (Directory.Packages.props) marks Uno packages whose X11 host has its own XDND source.
#if UNO_X11_NATIVE_DRAG
		private static bool HostDragsToOtherApps => true;
#else
		private static bool HostDragsToOtherApps => MainWindow.Instance.IsWaylandWindow;
#endif

		private static List<string> ExistingPaths(IEnumerable<string?> paths) =>
			paths
				.Where(path => !string.IsNullOrEmpty(path) && path[0] == '/' && (File.Exists(path) || Directory.Exists(path)))
				.Select(path => path!)
				.Distinct(StringComparer.Ordinal)
				.ToList();
	}
}
