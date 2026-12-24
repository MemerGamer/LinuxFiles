// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Files.Platform.Linux.FileChooser
{
	/// <summary>
	/// Runs <c>creel --file-chooser-service</c>: the portal backend process. It is handled at the very start of Main, before any
	/// UI, font or settings work, and ends after a few idle minutes without an open request.
	/// </summary>
	public static class FileChooserServiceHost
	{
		/// <summary>
		/// Runs the service when <paramref name="args"/> is exactly the service switch. Returns false for any other command line.
		/// </summary>
		public static bool TryRunHelper(string[] args, out int exitCode)
		{
			exitCode = 0;
			if (args.Length == 0 || args[0] != PortalPickerProtocol.ServiceSwitch)
				return false;

			if (args.Length != 1)
			{
				Console.Error.WriteLine($"[Files portal] {PortalPickerProtocol.ServiceSwitch} takes no arguments.");
				exitCode = 2;
				return true;
			}

			// This process can be the first one that starts after an update, and the picker reads the settings.
			LinuxAppDataPaths.MigrateLegacyFolders();

			exitCode = RunAsync(new FileChooserServiceOptions { Runner = ProcessPortalPickerRunner.ForCurrentProcess() }).GetAwaiter().GetResult();
			return true;
		}

		/// <summary>
		/// Serves until idle, until the bus goes away or until SIGTERM/SIGINT. Returns the process exit code
		/// (0 also when another instance already owns the name).
		/// </summary>
		public static async Task<int> RunAsync(FileChooserServiceOptions options, CancellationToken cancellationToken = default)
		{
			// A picker that was killed together with its service can leave its settings copy behind.
			PortalPickerSettingsSnapshot.DeleteStale(PortalPickerSettingsSnapshot.GetPrivateParent(), TimeSpan.FromHours(1));

			await using var service = new FileChooserService(options);
			if (!await service.StartAsync().ConfigureAwait(false))
			{
				// With a name owner already running, an activation race is not an error.
				Console.Error.WriteLine("[Files portal] The portal backend could not claim its name (no session bus, or it is already running).");
				return 1;
			}

			using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => { context.Cancel = true; stop.Cancel(); });
			using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, context => { context.Cancel = true; stop.Cancel(); });

			Console.Error.WriteLine($"[Files portal] Serving {options.BusName}.");
			try
			{
				await service.Ended.WaitAsync(stop.Token).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
			}

			return 0;
		}
	}
}
