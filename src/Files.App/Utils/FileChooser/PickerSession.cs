// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Data.EventArguments;
using Files.App.Views;
using Microsoft.UI.Xaml.Media.Animation;
using System.IO;

#if !DESKTOP_MACOS
using Files.Platform.Abstractions.Launching;
using Files.Platform.Abstractions.Mime;
using Files.Platform.Linux.FileChooser;
using Files.Platform.Linux.Mime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Text;
using System.Threading;
#endif

namespace Files.App.Utils.FileChooser
{
#if !DESKTOP_MACOS
	/// <summary>
	/// State of this process when it runs as a file chooser window (<c>creel --file-chooser-picker</c>): the request, the chosen filter and
	/// choices, and the single answer that is written to standard output before the process exits. Everything about the request is
	/// untrusted text; it is only ever shown as plain text and never launched.
	/// </summary>
	internal static class PickerSession
	{
		private static PortalChooserRequest? request;
		private static Stream? output;
		private static int finished;
		private static int filterIndex = -1;
		private static readonly Dictionary<string, string> choiceValues = new(StringComparer.Ordinal);
		private static readonly Lazy<LinuxMimeTypeService> mimeTypes = new(() => new LinuxMimeTypeService());

		/// <summary>Gets whether this process is a picker window.</summary>
		public static bool IsActive => request is not null;

		/// <summary>Gets the request being served.</summary>
		public static PortalChooserRequest Request => request ?? throw new InvalidOperationException("No file chooser request is active.");

		/// <summary>Gets or sets the text of the file name box (save requests).</summary>
		public static string FileName { get; set; } = string.Empty;

		/// <summary>Gets whether a confirmation dialog of the picker is open (so Escape belongs to the dialog).</summary>
		public static bool IsDialogOpen { get; private set; }

		/// <summary>Raised on the UI thread with a short hint for the user, or null to clear it.</summary>
		public static event Action<string?>? StatusChanged;

		/// <summary>Starts the session. <paramref name="answerStream"/> is the original standard output, kept for the one answer line.</summary>
		public static void Begin(PortalChooserRequest chooserRequest, Stream answerStream)
		{
			request = chooserRequest;
			output = answerStream;
			filterIndex = chooserRequest.CurrentFilterIndex;
			FileName = chooserRequest.CurrentName;
			foreach (var choice in chooserRequest.Choices)
				choiceValues[choice.Id] = choice.Initial;
		}

		/// <summary>Adds the services that make the picker unable to launch anything: opening, running and terminals are refused.</summary>
		public static void ConfigureServices(IServiceCollection services)
		{
			services.RemoveAll<ILauncherService>();
			services.AddSingleton<ILauncherService, NonLaunchingLauncherService>();
		}

		/// <summary>Gets the default window title for the request.</summary>
		public static string GetWindowTitle()
		{
			var r = Request;
			if (r.Title.Length > 0)
				return r.Title;

			return (r.Kind, r.Directory) switch
			{
				(PortalChooserKind.OpenFile, false) => Strings.FileChooserTitleOpen.GetLocalizedResource(),
				(PortalChooserKind.OpenFile, true) or (PortalChooserKind.SaveFiles, _) => Strings.FileChooserTitleFolder.GetLocalizedResource(),
				_ => Strings.FileChooserTitleSave.GetLocalizedResource(),
			};
		}

		/// <summary>Gets the label of the accept button.</summary>
		public static string GetAcceptLabel()
		{
			var r = Request;
			if (r.AcceptLabel.Length > 0)
				return r.AcceptLabel;

			return (r.Kind, r.Directory) switch
			{
				(PortalChooserKind.OpenFile, false) => Strings.FileChooserAcceptOpen.GetLocalizedResource(),
				(PortalChooserKind.OpenFile, true) or (PortalChooserKind.SaveFiles, _) => Strings.FileChooserAcceptSelect.GetLocalizedResource(),
				_ => Strings.FileChooserAcceptSave.GetLocalizedResource(),
			};
		}

		/// <summary>Sizes and titles the window, hands it to its parent window (when it is an X11 one) and cancels the request when it is closed.</summary>
		public static void PrepareWindow(MainWindow window)
		{
			window.Title = GetWindowTitle();
			window.UpdateWindowTitle(window.Title);
			window.AppWindow.Resize(new Windows.Graphics.SizeInt32(1100, 720));
			window.SetTransientParent(Request.ParentWindow);
			window.Closed += (_, args) =>
			{
				// Still here: files are being copied or moved in this window, and the user is asked first
				Cancel();
				args.Handled = true;
			};
		}

		/// <summary>Tells the service that the window is there; a picker that never says so is ended after a while.</summary>
		public static void ReportReady()
		{
			if (Volatile.Read(ref finished) == 0)
				WriteLine(PortalPickerProtocol.ReadyLine);
		}

		private static void WriteLine(string line)
		{
			try
			{
				// The leading line break keeps the line on its own whatever else was printed.
				var bytes = Encoding.UTF8.GetBytes("\n" + line + "\n");
				output?.Write(bytes, 0, bytes.Length);
				output?.Flush();
			}
			catch (IOException)
			{
				// The service is gone; nothing is waiting for the answer.
			}
		}

		/// <summary>Opens the one tab of the picker in the folder the caller suggested (or the home folder).</summary>
		public static Task NavigateInitialAsync(MainWindow window)
		{
			var folder = Request.CurrentFolder;
			if (folder.Length == 0 || !Directory.Exists(folder))
				folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

			var frame = window.EnsureRootFrame();
			frame?.Navigate(typeof(MainPage), new MainPageNavigationArguments
			{
				Parameter = new PaneNavigationArguments { LeftPaneNavPathParam = folder },
				IgnoreStartupSettings = true,
			}, new SuppressNavigationTransitionInfo());
			return Task.CompletedTask;
		}

		/// <summary>Returns true for an entry the chosen filter (or the kind of request) hides. Folders are always kept. Safe to call from any thread.</summary>
		public static bool IsHiddenByFilter(bool isDirectory, string name)
		{
			var r = request;
			if (r is null || isDirectory)
				return false;

			// Folder requests only choose folders.
			if (r.Directory || r.Kind == PortalChooserKind.SaveFiles)
				return true;

			var index = Volatile.Read(ref filterIndex);
			if (index < 0 || index >= r.Filters.Count)
				return false;

			return !PortalFilterMatcher.Matches(r.Filters[index], name, static fileName => mimeTypes.Value.GetMimeTypeFromName(fileName));
		}

		/// <summary>Selects a filter (an index into <see cref="PortalChooserRequest.Filters"/>) and reloads the listing.</summary>
		public static void SetFilter(int index)
		{
			Volatile.Write(ref filterIndex, index);
			Ioc.Default.GetRequiredService<IContentPageContext>().ShellPage?.ShellViewModel?.RefreshItems(null);
		}

		/// <summary>Records the value of one of the caller's choices.</summary>
		public static void SetChoice(string id, string value) => choiceValues[id] = value;

		/// <summary>Answers "cancelled by the user" and ends the process.</summary>
		public static void Cancel() => Finish(PortalRequestSafetyResponses.Cancelled, []);

		/// <summary>Handles the Escape key. Returns true when it ended the request.</summary>
		public static bool TryCancelFromKey()
		{
			if (!IsActive || IsDialogOpen)
				return false;

			Cancel();
			return true;
		}

		/// <summary>
		/// Opening items in the picker means choosing them: one folder is entered, files are chosen (or, when saving, named). Nothing is launched.
		/// </summary>
		public static async Task HandleOpenAsync(IShellPage shell, IReadOnlyList<ListedItem> items)
		{
			var files = items.Where(item => !item.IsFolder).Select(item => item.GetRequiredPath()).ToList();
			var folders = items.Where(item => item.IsFolder).Select(item => item.GetRequiredPath()).ToList();
			if (files.Count == 0)
			{
				if (folders.Count > 0)
					await NavigationHelpers.OpenPath(folders[0], shell, FilesystemItemType.Directory);
				return;
			}

			await ChooseFilesAsync(files);
		}

		/// <summary>A single path was activated (typed in the path bar, picked from a list): a file is chosen, never launched.</summary>
		public static Task HandleOpenPathAsync(string path) => ChooseFilesAsync([path]);

		private static async Task ChooseFilesAsync(IReadOnlyList<string> files)
		{
			var r = Request;
			if (r.Kind == PortalChooserKind.SaveFile)
			{
				FileName = PortalRequestSafety.SanitizeSuggestedName(Path.GetFileName(files[0]));
				FileNameChanged?.Invoke(FileName);
				await AcceptAsync();
				return;
			}

			if (r.Kind != PortalChooserKind.OpenFile || r.Directory)
				return;

			if (!r.Multiple && files.Count > 1)
			{
				SetStatus(Strings.FileChooserSingleItemOnly.GetLocalizedResource());
				return;
			}

			FinishWithPaths(files.Where(File.Exists).ToList());
		}

		/// <summary>Raised when the picker changes the file name box itself.</summary>
		public static event Action<string>? FileNameChanged;

		/// <summary>Chooses what the current selection and folder stand for and ends the request (the accept button, or Enter in the name box).</summary>
		public static async Task AcceptAsync()
		{
			var r = Request;
			var context = Ioc.Default.GetRequiredService<IContentPageContext>();
			var shell = context.ShellPage;
			var folder = shell?.ShellViewModel?.WorkingDirectory;
			var selected = context.SelectedItems.ToList();
			SetStatus(null);

			switch (r.Kind)
			{
				case PortalChooserKind.OpenFile when !r.Directory:
				{
					var files = selected.Where(item => !item.IsFolder).Select(item => item.GetRequiredPath()).ToList();
					if (files.Count == 0)
					{
						if (selected.Count == 1 && shell is not null)
							await NavigationHelpers.OpenPath(selected[0].GetRequiredPath(), shell, FilesystemItemType.Directory);
						else
							SetStatus(Strings.FileChooserChooseFile.GetLocalizedResource());
						return;
					}

					await ChooseFilesAsync(files);
					return;
				}

				case PortalChooserKind.OpenFile:
				case PortalChooserKind.SaveFiles:
				{
					var folders = selected.Where(item => item.IsFolder).Select(item => item.GetRequiredPath()).ToList();
					if (folders.Count == 0 && IsRealDirectory(folder))
						folders.Add(folder!);

					if (folders.Count == 0)
						SetStatus(Strings.FileChooserChooseFolder.GetLocalizedResource());
					else if ((!r.Multiple || r.Kind == PortalChooserKind.SaveFiles) && folders.Count > 1)
						SetStatus(Strings.FileChooserSingleItemOnly.GetLocalizedResource());
					else
						FinishWithPaths(folders);
					return;
				}

				default:
				{
					var name = PortalRequestSafety.SanitizeSuggestedName(FileName);
					if (name.Length == 0)
					{
						SetStatus(Strings.FileChooserEnterName.GetLocalizedResource());
						return;
					}

					if (!IsRealDirectory(folder))
					{
						SetStatus(Strings.FileChooserChooseFolder.GetLocalizedResource());
						return;
					}

					var target = Path.Combine(folder!, name);
					if (Directory.Exists(target))
					{
						if (shell is not null)
							await NavigationHelpers.OpenPath(target, shell, FilesystemItemType.Directory);
						return;
					}

					if (File.Exists(target) || new FileInfo(target).LinkTarget is not null)
					{
						IsDialogOpen = true;
						try
						{
							var replace = await DialogDisplayHelper.ShowDialogAsync(
								Strings.FileChooserReplaceTitle.GetLocalizedResource(),
								Strings.FileChooserReplaceText.GetLocalizedFormatResource(name),
								Strings.FileChooserReplaceButton.GetLocalizedResource(),
								Strings.Cancel.GetLocalizedResource());
							if (!replace)
								return;
						}
						finally
						{
							IsDialogOpen = false;
						}
					}

					FinishWithPaths([target]);
					return;
				}
			}
		}

		private static bool IsRealDirectory(string? path) => !string.IsNullOrEmpty(path) && path[0] == '/' && Directory.Exists(path);

		private static void SetStatus(string? text) => StatusChanged?.Invoke(text);

		private static void FinishWithPaths(IReadOnlyList<string> paths)
		{
			var uris = new List<string>(paths.Count);
			foreach (var path in paths)
			{
				if (PortalUri.TryFromPath(path, out var uri))
					uris.Add(uri);
			}

			if (uris.Count == 0)
				return;

			Finish(PortalRequestSafetyResponses.Chosen, uris);
		}

		private static void Finish(uint response, IReadOnlyList<string> uris)
		{
			if (Volatile.Read(ref finished) != 0 || !App.CloseGuard.CanClose(() => Finish(response, uris)))
				return;

			if (Interlocked.Exchange(ref finished, 1) != 0)
				return;

			var report = new PortalPickerReport
			{
				Response = response,
				Uris = uris,
				FilterIndex = Volatile.Read(ref filterIndex),
				Choices = choiceValues.Select(pair => new PortalChoiceAnswer(pair.Key, pair.Value)).ToList(),
			};

			WriteLine(PortalPickerProtocol.FormatReportLine(report));
			Environment.Exit(0);
		}
	}

	/// <summary>The two answers the picker process itself reports (the service decides everything else).</summary>
	internal static class PortalRequestSafetyResponses
	{
		public const uint Chosen = 0;
		public const uint Cancelled = 1;
	}

	/// <summary>Replaces the launcher in the picker: choosing a file must never open, run or start anything.</summary>
	internal sealed class NonLaunchingLauncherService : ILauncherService
	{
		public Task<bool> OpenAsync(IEnumerable<string> paths, CancellationToken cancellationToken = default) => Task.FromResult(false);

		public Task<bool> OpenWithAsync(DesktopApplication application, IEnumerable<string> paths, CancellationToken cancellationToken = default) => Task.FromResult(false);

		public Task<bool> RunCommandAsync(IReadOnlyList<string> argv, bool inTerminal, CancellationToken cancellationToken = default) => Task.FromResult(false);

		public Task<bool> LaunchUriAsync(Uri uri, CancellationToken cancellationToken = default) => Task.FromResult(false);

		public Task<bool> OpenTerminalAsync(string folderPath, CancellationToken cancellationToken = default) => Task.FromResult(false);

		public Task<bool> RunExecutableAsync(string path, IReadOnlyList<string>? arguments = null, string? workingDirectory = null, CancellationToken cancellationToken = default) => Task.FromResult(false);
	}
#else
	/// <summary>The picker is a Linux feature; on macOS no session ever exists.</summary>
	internal static class PickerSession
	{
		public static bool IsActive => false;

		public static bool IsHiddenByFilter(bool isDirectory, string name) => false;

		public static bool TryCancelFromKey() => false;

		public static Task HandleOpenAsync(IShellPage shell, IReadOnlyList<ListedItem> items) => Task.CompletedTask;

		public static Task HandleOpenPathAsync(string path) => Task.CompletedTask;

		public static void PrepareWindow(MainWindow window)
		{
		}

		public static Task NavigateInitialAsync(MainWindow window) => Task.CompletedTask;

		public static void ReportReady()
		{
		}

		public static void ConfigureServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
		{
		}
	}
#endif
}
