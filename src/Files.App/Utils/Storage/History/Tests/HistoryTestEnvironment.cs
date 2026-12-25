// Copyright (c) Files Community
// Licensed under the MIT License.

#if STORAGE_HISTORY_TESTS
global using Files.App.Data.Enums;
global using Files.App.Helpers;
global using Files.App.Utils.Storage;
global using Files.App.Utils.StatusCenter;
global using CommunityToolkit.Mvvm.DependencyInjection;
global using Microsoft.Extensions.DependencyInjection;
global using OwlCore.Storage;
global using System.ComponentModel;
global using System.Diagnostics;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Files.App.Utils.FileTags
{
	internal static class FileTagsHelper
	{
		public static void UpdatePath(string source, string? destination, bool recursive, bool xattrStale) { }
	}
}

namespace Files.App.Utils.Storage
{
	// UI-only dependencies; the operations, history, progress and platform services are linked unchanged.
	public interface IShellPage
	{
		IFilesystemHelpers FilesystemHelpers { get; }
		ShellViewModel GetRequiredShellViewModel();
	}

	public sealed class ShellViewModel
	{
		public List<string> RemovedFromView { get; } = [];

		public Task RemoveFilesOrFoldersAsync(IReadOnlyCollection<string> paths)
		{
			RemovedFromView.AddRange(paths);
			return Task.CompletedTask;
		}
	}

	internal static class App
	{
		public static ILogger Logger { get; } = NullLogger.Instance;
		public static StorageHistoryWrapper HistoryWrapper { get; } = new();
	}

	internal static class DialogDisplayHelper
	{
		public static bool DeletePermanently { get; set; }
		public static List<string> LossQuestions { get; } = [];

		public static List<string> Messages { get; } = [];

		public static Task ShowDialogAsync(string title, string message)
		{
			Messages.Add(message);
			return Task.CompletedTask;
		}

		public static Task<bool> ConfirmLossAsync(string title, string message, string keepText, string loseText)
		{
			LossQuestions.Add(message);
			return Task.FromResult(DeletePermanently);
		}
	}

	internal static class DynamicDialogFactory
	{
		public static List<string> IncompleteFolders { get; } = [];

		public static Task ShowFor_IncompleteFolders(IReadOnlyList<string> folders)
		{
			IncompleteFolders.AddRange(folders);
			return Task.CompletedTask;
		}
	}

	public sealed class StatusCenterViewModel
	{
		public PendingOperations PendingOperations { get; } = new();
	}

	internal static class LogPathHelper
	{
		public static string RedactPath(string path) => path;
	}

	internal static class StatusCenterHelper
	{
		public static void AddCard_RestoreWarning(IEnumerable<string> paths) { }
	}

	internal static class TestExtensions
	{
		public static List<T> CreateList<T>(this T item) => [item];
		public static Task<List<T>> ToListAsync<T>(this IEnumerable<T> items) => Task.FromResult(items.ToList());
		public static string GetLocalizedResource(this string key) => key;
		public static string GetLocalizedFormatResource(this string key, params object[] values) => key;
	}

	internal static class Strings
	{
		public const string AccessDenied = "AccessDenied";
		public const string AndMoreItems = "AndMoreItems";
		public const string CopiesLeftText = "CopiesLeftText";
		public const string FoldersLeftIncompleteText = "FoldersLeftIncompleteText";
		public const string IncompleteFoldersTitle = "IncompleteFoldersTitle";
		public const string DeletePermanently = "DeletePermanently";
		public const string KeepItems = "KeepItems";
		public const string TrashUnavailableText = "TrashUnavailableText";
		public const string TrashUnavailableTitle = "TrashUnavailableTitle";
		public const string AccessDeniedCreateDialogText = "AccessDeniedCreateDialogText";
		public const string ErrorDialogDriveUnavailable = "ErrorDialogDriveUnavailable";
		public const string ErrorDialogFileTooLarge = "ErrorDialogFileTooLarge";
		public const string ErrorDialogNoSpace = "ErrorDialogNoSpace";
		public const string ErrorDialogNotStored = "ErrorDialogNotStored";
		public const string ErrorDialogOldFileRenamed = "ErrorDialogOldFileRenamed";
		public const string ErrorDialogNameNotAllowed = "ErrorDialogNameNotAllowed";
		public const string ErrorDialogThisActionCannotBeDone = "ErrorDialogThisActionCannotBeDone";
		public const string ErrorDialogMountInside = "ErrorDialogMountInside";
		public const string ErrorDialogLinksNotSupported = "ErrorDialogLinksNotSupported";
		public const string ErrorDialogReadOnlyDrive = "ErrorDialogReadOnlyDrive";
		public const string AccessDeniedDeleteDialogText = "AccessDeniedDeleteDialogText";
		public const string CannotUndoText = "CannotUndoText";
		public const string CannotUndoTitle = "CannotUndoTitle";
		public const string FailedToRestore = "FailedToRestore";
		public const string FailedToRestoreText = "FailedToRestoreText";
		public const string FileNotFoundDialogText = "FileNotFoundDialogText";
		public const string FileNotFoundDialogTitle = "FileNotFoundDialogTitle";
		public const string ItemAlreadyExistsDialogContent = "ItemAlreadyExistsDialogContent";
		public const string ItemAlreadyExistsDialogTitle = "ItemAlreadyExistsDialogTitle";
		public const string RenameErrorItemDeletedText = "RenameErrorItemDeletedText";
		public const string RenameErrorItemDeletedTitle = "RenameErrorItemDeletedTitle";
	}
}
#endif
