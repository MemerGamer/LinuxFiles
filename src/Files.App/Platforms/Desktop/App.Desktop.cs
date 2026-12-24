// Copyright (c) Files Community
// Licensed under the MIT License.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;

namespace Files.App
{
	/// <summary>
	/// Desktop (Uno Skia) startup path. Replaces the WinAppSDK AppInstance/activation, system tray and
	/// "keep running in background" logic in <c>App.xaml.cs</c>, which is compiled for Windows only.
	/// </summary>
	public partial class App
	{
		// How long stopped operations may take to clean up: before the user is offered to close anyway, and when the session ends
		private static readonly TimeSpan OperationCleanupTime = TimeSpan.FromSeconds(10);

		/// <summary>Asks before the app closes while file operations are running.</summary>
		public static CloseGuard CloseGuard { get; private set; } = null!;

		private static readonly List<PosixSignalRegistration> _terminationSignals = [];

		private static int _isTerminating;

		/// <summary>
		/// Gets invoked when the application is launched. Single instance handling and activation redirection are TODO
		/// (planned behind <c>ISingleInstanceService</c>).
		/// </summary>
#if DESKTOP_MACOS
		protected override async void OnLaunched(LaunchActivatedEventArgs e)
#else
		protected override void OnLaunched(LaunchActivatedEventArgs e)
#endif
		{
			UiDispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();

#if DESKTOP_MACOS
			// Uno loads ms-appx fonts asynchronously; in Release the first layout can win the race and
			// leave early FontIcons (nav bar, tab strip) as tofu boxes. Load them before any content.
			await PreloadFontsAsync();
#endif

			// Constructed on the UI thread: the ctor subscribes the UI-thread-only Clipboard.ContentChanged
			AppModel = new AppModel();

			StartupMilestone.Log("onlaunched-enter");

			ActivateAsync().ContinueWith(
				t => Console.Error.WriteLine($"[Files] Startup failed: {t.Exception?.GetBaseException()}"),
				TaskContinuationOptions.OnlyOnFaulted);

			async Task ActivateAsync()
			{
				using var startupTrace = Files.Platform.Abstractions.Diagnostics.PerformanceTrace.Begin("startup.activation", true);
				var serviceProvider = AppLifecycleHelper.ConfigureHost(AppModel);
				Ioc.Default.ConfigureServices(serviceProvider);

				// Warm the once-per-process privacy preference off the UI thread: the first recorded file
				// must not pay the bounded gsettings spawn on the UI thread when the Recent Files widget
				// (the usual reader) is hidden. Not registered on macOS, so this is a no-op there.
				_ = Task.Run(() =>
				{
					try
					{
						Ioc.Default.GetService<Files.Platform.Abstractions.Recent.IRecentFilesPrivacy>()?.ShouldRecordRecentFiles();
					}
					catch
					{
						// Fail-open: the first use retries the read lazily.
					}
				});

				// TODO: Replace with DI
				using (var trace = Files.Platform.Abstractions.Diagnostics.PerformanceTrace.Begin("startup.ioc-singletons", true))
				{
					QuickAccessManager = Ioc.Default.GetRequiredService<QuickAccessManager>();
					HistoryWrapper = Ioc.Default.GetRequiredService<StorageHistoryWrapper>();
					FileTagsManager = Ioc.Default.GetRequiredService<FileTagsManager>();
					LibraryManager = Ioc.Default.GetRequiredService<LibraryManager>();
					Logger = Ioc.Default.GetRequiredService<ILogger<App>>();
					AppModel = Ioc.Default.GetRequiredService<AppModel>();
				}

				var pendingOperations = Ioc.Default.GetRequiredService<StatusCenterViewModel>().PendingOperations;
				CloseGuard = new CloseGuard(pendingOperations, DynamicDialogFactory.ShowFor_CloseQuestion, OperationCleanupTime, tellIncomplete: DynamicDialogFactory.ShowFor_IncompleteFoldersOnClose);
				foreach (var signal in new[] { PosixSignal.SIGTERM, PosixSignal.SIGINT })
					_terminationSignals.Add(PosixSignalRegistration.Create(signal, context => OnTerminationSignal(context, pendingOperations)));

				var mainWindow = MainWindow.Instance;
				var isPicker = Files.App.Utils.FileChooser.PickerSession.IsActive;

				// A file chooser window is a throwaway window: it keeps no placement, session tabs or activity of its own.
				if (!isPicker)
				{
					using (var trace = Files.Platform.Abstractions.Diagnostics.PerformanceTrace.Begin("startup.restore-placement", true))
						mainWindow.RestorePlacement(Ioc.Default.GetRequiredService<Files.Platform.Abstractions.ILocalSettingsStore>());
					mainWindow.Closed += Window_Closed;
					mainWindow.Activated += Window_Activated;
				}

				using (var trace = Files.Platform.Abstractions.Diagnostics.PerformanceTrace.Begin("startup.prepare-window", true))
				{
					if (!mainWindow.PrepareForActivation())
						return;
				}

				if (isPicker)
				{
					await ActivatePickerAsync(mainWindow);
					return;
				}

				UiResponsivenessProbe.Start(UiDispatcher!);

				Logger.LogInformation("App launched (desktop).");

				using var navigationTrace = Files.Platform.Abstractions.Diagnostics.PerformanceTrace.Begin("startup.navigation-and-components", true);
#if FILES_DEVFLOW
				DevFlowHost.Start();
#endif

				// Command line (paths, --select, -t, -n) of this process; later launches arrive through ISingleInstanceService
				Files.App.Utils.CommandLine.DesktopLaunchOptions launchOptions;
				using (var trace = Files.Platform.Abstractions.Diagnostics.PerformanceTrace.Begin("startup.cmdline-parse", true))
					launchOptions = Files.App.Utils.CommandLine.DesktopCommandLine.Parse(Program.LaunchArguments, Environment.CurrentDirectory);
				if (launchOptions.IsEmpty)
					await mainWindow.InitializeApplicationAsync(null);
				else
					await DesktopActivation.ApplyAsync(launchOptions, isFirstLaunch: true);

				using (var trace = Files.Platform.Abstractions.Diagnostics.PerformanceTrace.Begin("startup.window-activate", true))
				{
					mainWindow.Activate();
					StartupMilestone.Log("window-activated");
				}

				using (var trace = Files.Platform.Abstractions.Diagnostics.PerformanceTrace.Begin("startup.instance-listener", true))
					StartInstanceRequestListener();

				// Non-critical startup services run after the window has been activated with MainPage ready.
				UiDispatcher!.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
				{
					using (var trace = Files.Platform.Abstractions.Diagnostics.PerformanceTrace.Begin("startup.terminal-availability", true))
						RootActionsHelper.InitializeTerminalAvailability();
					if (AppLifecycleHelper.AppEnvironment is not AppEnvironment.Dev)
					{
						using (var trace = Files.Platform.Abstractions.Diagnostics.PerformanceTrace.Begin("startup.sentry-config", true))
							AppLifecycleHelper.ConfigureSentry();
					}
					using (var trace = Files.Platform.Abstractions.Diagnostics.PerformanceTrace.Begin("startup.app-components-sync", true))
						_ = AppLifecycleHelper.InitializeAppComponentsAsync();
				});

				StartupMilestone.Log("activation-done");
			}
		}

		/// <summary>
		/// Shows the file chooser window: one tab in the folder the caller asked for. It does not claim the single instance name,
		/// FileManager1, update checks or crash reporting; those belong to the normal app.
		/// </summary>
		private async Task ActivatePickerAsync(MainWindow mainWindow)
		{
			Files.App.Utils.FileChooser.PickerSession.PrepareWindow(mainWindow);
			await Files.App.Utils.FileChooser.PickerSession.NavigateInitialAsync(mainWindow);
			mainWindow.Activate();
			Files.App.Utils.FileChooser.PickerSession.ReportReady();
			StartupMilestone.Log("picker-activated");

			UiDispatcher!.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
				() => _ = AppLifecycleHelper.InitializePickerComponentsAsync());
		}

#if !DESKTOP_MACOS
		private void StartInstanceRequestListener()
		{
			var singleInstance = Program.SingleInstance;
			if (singleInstance is null)
				return;

			singleInstance.RequestReceived += (_, request) =>
			{
				UiDispatcher?.TryEnqueue(async () =>
				{
					try
					{
						var options = DesktopActivation.ToOptions(request);
						Logger?.LogInformation("Request from another instance: {Kind}, {Paths} path(s), {Selects} selection(s).", request.Kind, options.Paths.Count, options.Selects.Count);
						await DesktopActivation.ApplyAsync(options, isFirstLaunch: false);
					}
					catch (Exception ex)
					{
						Logger?.LogWarning(ex, "Failed to handle a request from another instance.");
					}
				});
			};

			// FileManager1 shares the single-instance guard above: root-mode and uid-0 processes never claim it.
#if !DESKTOP_MACOS
			_ = Task.Run(async () =>
			{
				try
				{
					var settings = Ioc.Default.GetRequiredService<IUserSettingsService>().GeneralSettingsService;
					async Task Apply() => await DesktopPlatform.SetDefaultFileManagerAsync(settings.UseAsDefaultFileManager);

					await Apply();
					settings.PropertyChanged += async (_, e) =>
					{
						if (e.PropertyName == nameof(IGeneralSettingsService.UseAsDefaultFileManager))
							await Apply();
					};
				}
				catch (Exception ex)
				{
					Logger?.LogWarning(ex, "Could not set up the FileManager1 service.");
				}
			});
#endif
		}
#else
		// macOS single instance is handled by Launch Services; nothing to listen for.
		private void StartInstanceRequestListener()
		{
		}
#endif

		private void Window_Activated(object sender, WindowActivatedEventArgs args)
		{
			var isActive = args.WindowActivationState != WindowActivationState.Deactivated;

			ActiveSessionTracker.OnActivationChanged(isActive);
#if DESKTOP_MACOS
			// Finder greys its sidebar icons while its window is not the active one
			_ = QuickAccessManager?.Model.SetWindowActiveAsync(isActive);
#endif

			if (isActive)
				AppModel.IsMainWindowClosed = false;
		}

		/// <summary>
		/// The session ends, or the app is told to quit: nobody can answer a question now. Running operations are stopped and
		/// get a moment to clean up. A second signal ends the app at once.
		/// </summary>
		private static void OnTerminationSignal(PosixSignalContext context, PendingOperations operations)
		{
			if (!operations.Any || Interlocked.Exchange(ref _isTerminating, 1) != 0)
				return;

			context.Cancel = true;
			UiDispatcher?.TryEnqueue(operations.StopAll);
			_ = Task.WhenAny(operations.WaitAsync(), Task.Delay(OperationCleanupTime))
				.ContinueWith(_ => Environment.Exit(128 + (context.Signal is PosixSignal.SIGINT ? 2 : 15)), TaskScheduler.Default);
		}

		private async void Window_Closed(object sender, WindowEventArgs args)
		{
			if (!CloseGuard.CanClose(MainWindow.Instance.Close))
			{
				// Cancels closing; has to be set before this method yields
				args.Handled = true;
				MainWindow.Instance.Activate();
				return;
			}

			// Stop dispatcher timers before the close handler yields and window teardown begins
			AppModel.IsMainWindowClosed = true;

			var userSettingsService = Ioc.Default.GetRequiredService<IUserSettingsService>();
			var commandManager = Ioc.Default.GetRequiredService<ICommandManager>();

			ActiveSessionTracker.OnActivationChanged(false);

			MainWindow.Instance.SavePlacement(Ioc.Default.GetRequiredService<Files.Platform.Abstractions.ILocalSettingsStore>());

			if (userSettingsService.GeneralSettingsService.ContinueLastSessionOnStartUp || userSettingsService.AppSettingsService.RestoreTabsOnStartup)
				AppLifecycleHelper.SaveSessionTabs();
			else if (MainPageViewModel.StartupTabsLoadedTask.IsCompletedSuccessfully)
				await commandManager.CloseAllTabs.ExecuteAsync();

			// TODO: "leave app running" (background parking) is not supported on desktop yet

			FilePropertiesHelpers.DestroyCachedWindows();
			FileOperationsHelpers.WaitForCompletion();
		}

#if DESKTOP_MACOS
		/// <summary>
		/// Preloads the bundled fonts Uno resolves from <c>ms-appx:///</c> so the Fluent icon glyphs and
		/// Selawik are ready before the first layout (avoids the Release font-loading race).
		/// </summary>
		private static async Task PreloadFontsAsync()
		{
			string[] fontUris =
			[
				"ms-appx:///Uno.Fonts.Fluent/Fonts/uno-fluentui-assets.ttf#Symbols",
				"ms-appx:///Assets/Fonts/Linux/selawk.ttf#Selawik",
			];

			foreach (var uri in fontUris)
			{
				try
				{
					var family = new Microsoft.UI.Xaml.Media.FontFamily(uri);
					await Uno.UI.Xaml.Media.FontFamilyHelper.PreloadAsync(
						family,
						Microsoft.UI.Text.FontWeights.Normal,
						Windows.UI.Text.FontStretch.Normal,
						Windows.UI.Text.FontStyle.Normal);
				}
				catch (Exception ex)
				{
					Console.Error.WriteLine($"[Files] Font preload failed for {uri}: {ex.Message}");
				}
			}
		}
#endif
	}
}
