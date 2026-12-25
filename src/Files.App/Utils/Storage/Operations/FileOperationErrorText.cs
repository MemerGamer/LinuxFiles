// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Abstractions.FileOperations;
using Files.Platform.Abstractions.Trash;
using System.IO;

namespace Files.App.Utils.Storage
{
	/// <summary>Says in the words of the user why a file operation failed.</summary>
	internal static class FileOperationErrorText
	{
		// EROFS, which .NET and the platform services keep in the exception
		private const int ReadOnlyDriveError = 30;

		/// <summary>The reason, or null when there is nothing more to say than that it failed.</summary>
		public static string? Get(FileOperationErrorKind? kind) => kind switch
		{
			FileOperationErrorKind.NotFound => Strings.FileNotFoundDialogText.GetLocalizedResource(),
			FileOperationErrorKind.AlreadyExists => Strings.ItemAlreadyExistsDialogContent.GetLocalizedResource(),
			FileOperationErrorKind.AccessDenied => Strings.AccessDenied.GetLocalizedResource(),
			FileOperationErrorKind.ReadOnlyDrive => Strings.ErrorDialogReadOnlyDrive.GetLocalizedResource(),
			FileOperationErrorKind.LinksNotSupported => Strings.ErrorDialogLinksNotSupported.GetLocalizedResource(),
			FileOperationErrorKind.MountInside => Strings.ErrorDialogMountInside.GetLocalizedResource(),
			FileOperationErrorKind.InvalidName or FileOperationErrorKind.NameTooLong => Strings.ErrorDialogNameNotAllowed.GetLocalizedResource(),
			FileOperationErrorKind.NoSpace => Strings.ErrorDialogNoSpace.GetLocalizedResource(),
			FileOperationErrorKind.FileTooLarge => Strings.ErrorDialogFileTooLarge.GetLocalizedResource(),
			FileOperationErrorKind.NotStored => Strings.ErrorDialogNotStored.GetLocalizedResource(),
			FileOperationErrorKind.OldFileRenamed => Strings.ErrorDialogOldFileRenamed.GetLocalizedResource(),
			FileOperationErrorKind.DriveUnavailable => Strings.ErrorDialogDriveUnavailable.GetLocalizedResource(),
			_ => null,
		};

		public static bool IsReadOnlyDrive(Exception exception) => exception.HResult == ReadOnlyDriveError;

		/// <summary>The reason, if known, followed by what a failed copy or move left at the destination.</summary>
		public static string ForTransfer(string? reason, IReadOnlyList<string> copies, IReadOnlyList<string> incomplete)
		{
			return string.Join("\n\n", new[] { reason, List(Strings.CopiesLeftText, copies), List(Strings.FoldersLeftIncompleteText, incomplete) }.OfType<string>());

			static string? List(string text, IReadOnlyList<string> paths)
				=> paths.Count == 0 ? null : $"{text.GetLocalizedResource()}\n\n{ItemNameList.Format(paths, count => Strings.AndMoreItems.GetLocalizedFormatResource(count))}";
		}

		/// <summary>Names the items that could not be restored from the trash, and the reasons that are known.</summary>
		public static string ForRestore(IReadOnlyList<TrashOperationResult> failures, IEnumerable<TrashItem> items)
		{
			var names = items.DistinctBy(item => item.TrashedPath).ToDictionary(item => item.TrashedPath, item => item.Name, StringComparer.Ordinal);
			var listed = ItemNameList.Format([.. failures.Select(failure => names.GetValueOrDefault(failure.Source) ?? Path.GetFileName(failure.Source))],
				count => Strings.AndMoreItems.GetLocalizedFormatResource(count));

			return string.Join("\n\n", failures.Select(failure => Get(failure.ErrorKind)).OfType<string>().Distinct()
				.Prepend($"{Strings.FailedToRestoreText.GetLocalizedResource()}\n\n{listed}"));
		}
	}
}
