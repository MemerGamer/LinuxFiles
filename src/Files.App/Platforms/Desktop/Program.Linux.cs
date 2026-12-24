// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.Platform.Abstractions.Instance;
using Files.Platform.Linux.Elevation;
using Files.Platform.Linux.Instance;
using Files.Platform.Linux.Windowing;
using Uno.UI.Hosting;

namespace Files.App
{
	/// <summary>
	/// The Linux (Wayland/X11) part of the entry point: startup environment, single instance and the Uno host.
	/// </summary>
	internal sealed partial class Program
	{
		/// <summary>
		/// Gets the single instance service this process owns. Null when single instance handling is disabled.
		/// </summary>
		internal static LinuxSingleInstanceService? SingleInstance { get; private set; }

		private static bool TryRunPlatformHelper(string[] args, out int exitCode)
			=> Files.Platform.Linux.Previews.HtmlSnapshotHelper.TryRunHelper(args, out exitCode)
				|| Files.Platform.Linux.FileChooser.FileChooserServiceHost.TryRunHelper(args, out exitCode);

		/// <summary>
		/// Takes over the data and the file associations of LinuxFiles, the earlier name of the app, and points Uno's <c>ApplicationData</c> to
		/// the folders of the app. Has to run before anything reads settings and, in root mode, after the environment of root is applied.
		/// </summary>
		private static void PrepareAppData()
		{
			using (var trace = Files.Platform.Abstractions.Diagnostics.PerformanceTrace.Begin("startup.legacy-data"))
			{
				var migrated = Files.Platform.Linux.LinuxAppDataPaths.MigrateLegacyFolders();
				if (!Environment.IsPrivilegedProcess)
					Files.Platform.Linux.Mime.LegacyDesktopEntryMigration.Run(migrated);
			}

			var paths = new Files.Platform.Linux.LinuxAppDataPaths();
			Uno.WinRTFeatureConfiguration.ApplicationData.ApplicationDataPathOverride = paths.PackageDataDirectory;
			Uno.WinRTFeatureConfiguration.ApplicationData.LocalCacheFolderPathOverride = paths.CacheDirectory;
		}

		/// <summary>
		/// Turns this process into a file chooser window when started as <c>--file-chooser-picker</c>. The request arrives as JSON on standard
		/// input and the one answer goes to the original standard output, so everything else printed in this process is redirected to standard
		/// error. Returns false (with an exit code) when the request cannot be read.
		/// </summary>
		private static bool TryPreparePickerMode(string[] args, out int exitCode)
		{
			exitCode = 0;
			if (args.Length != 1 || args[0] != Files.Platform.Linux.FileChooser.PortalPickerProtocol.PickerSwitch)
				return true;

			if (!Files.Platform.Linux.FileChooser.PortalPickerProtocol.TryReadRequest(Console.In, out var request))
			{
				Console.Error.WriteLine("[Files] The file chooser request could not be read.");
				exitCode = 3;
				return false;
			}

			var answer = Console.OpenStandardOutput();
			Console.SetOut(Console.Error);
			Utils.FileChooser.PickerSession.Begin(request, answer);
			return true;
		}

		/// <summary>
		/// Applies the root startup environment. Returns false when the process must not continue.
		/// </summary>
		private static bool TryApplyStartupEnvironment(string[] args)
		{
			try
			{
				using var trace = Files.Platform.Abstractions.Diagnostics.PerformanceTrace.Begin("startup.root-environment");
				RootStartupEnvironment.Apply();
			}
			catch (System.IO.IOException)
			{
				Console.Error.WriteLine("[Files] Refusing root startup: root's account and settings directories must be exclusively controlled by root.");
				return false;
			}
			RootActionsAvailability.Configure(args);
			return true;
		}

		private static void InitializePlatform()
		{
			// Selawik weights (Regular/Semibold/Bold/Light) are matched by family name + weight through fontconfig
			using (var fontconfigTrace = Files.Platform.Abstractions.Diagnostics.PerformanceTrace.Begin("startup.fontconfig"))
				Files.Platform.Linux.Native.FontConfigNative.RegisterFontDirectory(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", "Linux"));

			// Uno reads Xft.dpi itself; this covers sessions that only export GDK/Qt scale variables
			using (var scaleTrace = Files.Platform.Abstractions.Diagnostics.PerformanceTrace.Begin("startup.scale-apply"))
				Files.Platform.Linux.Windowing.DisplayScaleResolver.ApplyToProcess();
		}

		private static Task<bool>? _primaryElection;
		private static LinuxSingleInstanceService? _electionService;

		/// <summary>
		/// Starts the single instance election on a worker so the D-Bus connect (~50-65 ms cold) overlaps the
		/// Uno host start. <see cref="CompletePrimaryInstanceElection"/> waits for it before <c>App</c> is
		/// constructed, so a forwarding launch still exits before any XAML or window work. Always returns true.
		/// </summary>
		private static bool TryBecomePrimaryInstance(string[] args)
		{
			// Root-mode launches use a separate process so they never change or forward into an ordinary window.
			// Ordinary second launches forward through D-Bus (socket fallback).
			// FILES_NO_SINGLE_INSTANCE=1 skips this (for running several instances side by side while developing).
			// A file chooser window is its own process and never talks to the running app.
			var noSingleInstance = Utils.FileChooser.PickerSession.IsActive || !RootActionsAvailability.Mode.UseSingleInstance || Environment.GetEnvironmentVariable("FILES_NO_SINGLE_INSTANCE") == "1";

			// Keep the flag from leaking into apps and terminals launched from this instance
			Environment.SetEnvironmentVariable("FILES_NO_SINGLE_INSTANCE", null);

			if (noSingleInstance)
				return true;

			var singleInstance = new LinuxSingleInstanceService();
			var request = new InstanceRequest(InstanceRequestKind.CommandLine, Environment.CurrentDirectory, args);

			_electionService = singleInstance;
			_primaryElection = Task.Run(async () =>
			{
				using var trace = Files.Platform.Abstractions.Diagnostics.PerformanceTrace.Begin("startup.single-instance");
				return await singleInstance.TryBecomePrimaryAsync(request).ConfigureAwait(false);
			});
			return true;
		}

		/// <summary>
		/// Waits for the election started by <see cref="TryBecomePrimaryInstance"/>. Returns false when the command line
		/// was forwarded to the running instance and this process must exit.
		/// </summary>
		private static bool CompletePrimaryInstanceElection()
		{
			var election = _primaryElection;
			if (election is null)
				return true;

			_primaryElection = null;

			bool isPrimary;
			try
			{
				using var trace = Files.Platform.Abstractions.Diagnostics.PerformanceTrace.Begin("startup.single-instance-wait");
				isPrimary = election.GetAwaiter().GetResult();
			}
			catch (Exception ex) when (ex is System.IO.IOException or InvalidOperationException or System.Net.Sockets.SocketException or UnauthorizedAccessException)
			{
				Console.Error.WriteLine($"[Files] Single instance check failed, continuing: {ex.Message}");
				isPrimary = true;
			}

			if (!isPrimary)
			{
				Console.Error.WriteLine("[Files] Forwarded the command line to the running instance.");
				return false;
			}

			SingleInstance = _electionService;
			return true;
		}

		/// <summary>
		/// Builds the Uno host for the display server and runs it until the app exits.
		/// </summary>
		private static void RunHost()
		{
			// Software GL (llvmpipe) is slower than Uno's software renderer; FILES_RENDERER=software|opengl|gles|vulkan overrides
			RenderingBackendChoice renderingBackend;
			string? reason;
			using (var backendTrace = Files.Platform.Abstractions.Diagnostics.PerformanceTrace.Begin("startup.backend-resolve"))
				(renderingBackend, reason) = RenderingBackendSelector.Resolve(Environment.GetEnvironmentVariable, RenderingBackendSelector.HasGpuDevice);
			Console.Error.WriteLine($"[Files] Rendering backend: {renderingBackend} ({reason ?? "default"})");

			using (var trace = Files.Platform.Abstractions.Diagnostics.PerformanceTrace.Begin("startup.cursor"))
				CursorSettingsResolver.ApplyToProcess();

			var hostBuilder = UnoPlatformHostBuilder.Create()
				.App(() =>
				{
					// A forwarded launch exits here: no App, XAML resources or window were created yet.
					if (!CompletePrimaryInstanceElection())
						Environment.Exit(0);

					return new App();
				});
#if UNO_WAYLAND
			// Preferred when WAYLAND_DISPLAY is set; UNO_SKIA_HOST=x11|wayland|auto overrides the choice
			hostBuilder = hostBuilder.UseWayland();
#endif
			var host = hostBuilder
				// X11RenderingBackend.Default was removed in Uno 7: with no forced backend the host picks its own order.
				.UseX11(x11 =>
				{
					if (renderingBackend != RenderingBackendChoice.Default)
					{
						x11.ForceRenderingBackend(renderingBackend switch
						{
							RenderingBackendChoice.Software => X11RenderingBackend.Software,
							RenderingBackendChoice.OpenGL => X11RenderingBackend.OpenGL,
							RenderingBackendChoice.OpenGLES => X11RenderingBackend.OpenGLES,
							RenderingBackendChoice.Vulkan => X11RenderingBackend.Vulkan,
							_ => X11RenderingBackend.Software,
						});
					}
				})
				.Build();

			StartupMilestone.Log("host-run-start");

			using var scaleCancellation = new CancellationTokenSource();
			var scaleWatcher = DisplayScaleResolver.WatchCompositorScaleAsync(scaleCancellation.Token);
			try
			{
				host.Run();
			}
			finally
			{
				scaleCancellation.Cancel();
				scaleWatcher.GetAwaiter().GetResult();
			}
		}
	}
}
