using System.Globalization;
using Avalonia;
using DroidDeviceStudio.Adb;
using DroidDeviceStudio.Adb.Commands;
using DroidDeviceStudio.Adb.Drivers;
using DroidDeviceStudio.Adb.Management;
using DroidDeviceStudio.Adb.PlatformTools;
using DroidDeviceStudio.Adb.Scrcpy;
using DroidDeviceStudio.App.Settings;
using DroidDeviceStudio.App.ViewModels;
using DroidDeviceStudio.App.Views;
using DroidDeviceStudio.Core.Commands;
using DroidDeviceStudio.Core.Mirroring;
using DroidDeviceStudio.Core.Devices;
using DroidDeviceStudio.Core.Drivers;
using DroidDeviceStudio.Device;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Velopack;

namespace DroidDeviceStudio.App;

internal static class Program
{
    /// <summary>The Windows display language, before a language from the settings replaces it.</summary>
    internal static CultureInfo SystemUICulture { get; private set; } = CultureInfo.InvariantCulture;

    [STAThread]
    public static int Main(string[] args)
    {
        // Started as administrator for one job (driver install, ADB interface repair): no UI, just the exit code.
        if (ElevatedHelper.TryRun(args) is { } elevatedExit)
        {
            return elevatedExit;
        }

        // Velopack's install/update/uninstall hooks run (and exit) here, before anything else.
        VelopackApp.Build().SetArgs(args).Run();

        SystemUICulture = CultureInfo.CurrentUICulture;
        ApplyLanguage(AppSettings.ReadLanguage(Path.Combine(AppPaths.DataDirectory, "settings.json")));

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            // The host logs its content root at start; that path contains the Windows user name and
            // the log files go into support bundles.
            .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
            .MinimumLevel.Override("System.Net.Http", Serilog.Events.LogEventLevel.Warning)
            .WriteTo.Console(formatProvider: CultureInfo.InvariantCulture)
            .WriteTo.File(
                Path.Combine(AppPaths.LogDirectory, "droiddevicestudio-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                formatProvider: CultureInfo.InvariantCulture)
            .CreateLogger();

        // A crash on any thread leaves a report for the next start (sent only if the user chooses to).
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Fatal(e.ExceptionObject as Exception, "Unhandled exception on a background thread");
            CrashReportStore.Write(e.ExceptionObject as Exception);
            Log.CloseAndFlush();
        };

        try
        {
            Log.Information("Starting DroidDevice Studio {Version}", typeof(Program).Assembly.GetName().Version);

            using var host = CreateHost(args);
            host.Start();

            // For testing the crash report on a PC (also in release builds): set DDS_TEST_CRASH=1 and start once.
            if (Environment.GetEnvironmentVariable("DDS_TEST_CRASH") == "1")
            {
                throw new InvalidOperationException("Test crash (DDS_TEST_CRASH=1) in " + AppPaths.DataDirectory);
            }

            var exitCode = BuildAvaloniaApp(host.Services).StartWithClassicDesktopLifetime(args);

            host.StopAsync().GetAwaiter().GetResult();
            return exitCode;
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Unhandled exception, terminating");
            CrashReportStore.Write(ex);
            return 1;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    /// <summary>
    /// Only the UI language changes; dates and numbers keep following the Windows region settings.
    /// Runs before any string is read, so cached formats are in the right language.
    /// </summary>
    private static void ApplyLanguage(string? language)
    {
        if (language is null)
        {
            return;
        }

        var culture = CultureInfo.GetCultureInfo(language);
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    private static IHost CreateHost(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddSerilog();
        var services = builder.Services;

        // One HttpClient for the pinned downloads (platform-tools from Google, scrcpy from GitHub) and the device list.
        services.AddSingleton(_ => new HttpClient { Timeout = TimeSpan.FromMinutes(5) });

        // Device layer: one adb host for the app, services address devices by serial.
        services.AddSingleton<ICommandLog, CommandLog>();
        services.AddSingleton<ICommandRunner, ProcessCommandRunner>();
        services.AddSingleton<IPlatformToolsProvider>(sp => new PlatformToolsProvider(
            AppPaths.DataDirectory, sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<ILogger<PlatformToolsProvider>>()));
        services.AddSingleton<IScrcpyProvider>(sp => new ScrcpyProvider(
            AppPaths.DataDirectory, sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<ILogger<ScrcpyProvider>>()));
        services.AddSingleton<IWindowTracker, Win32WindowTracker>();
        services.AddSingleton<IMirrorService, MirrorService>();
        services.AddSingleton<IAdbHost, AdbHost>();
        services.AddSingleton<IAdbShell, AdbShell>();
        services.AddSingleton<IDeviceManager, DeviceManager>();
        services.AddSingleton<IUsbDeviceScanner, UsbDeviceScanner>();
        services.AddSingleton(sp => new ElevatedLauncher(sp.GetRequiredService<ICommandLog>()));
        // Order matters: the first installer that can handle an issue gets it (Samsung's own driver first).
        services.AddSingleton<IDriverInstaller>(sp => new SamsungUsbDriverInstaller(
            sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<ElevatedLauncher>(), Path.Combine(AppPaths.DataDirectory, "drivers")));
        services.AddSingleton<IDriverInstaller>(sp => new AdbInterfaceFixer(sp.GetRequiredService<ElevatedLauncher>()));
        services.AddSingleton<IMarketingNameCatalog>(sp => new MarketingNameCatalog(
            AppPaths.DataDirectory, sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<ILogger<MarketingNameCatalog>>()));
        services.AddSingleton<IVendorDetailsProvider, SamsungDetailsProvider>();
        services.AddSingleton<IDeviceInfoService, DeviceInfoService>();
        services.AddSingleton<IDevicePowerService, DevicePowerService>();
        services.AddSingleton<IWirelessService, WirelessService>();
        services.AddSingleton<IAppService, AppService>();
        services.AddSingleton<IAppTransfer, AppTransfer>();
        services.AddSingleton<IScreenshotService, ScreenshotService>();
        services.AddSingleton<IFileService, FileService>();
        services.AddSingleton<IMediaService, MediaService>();
        services.AddSingleton<IMtpDevices, DroidDeviceStudio.Mtp.MtpDevices>();
        services.AddSingleton<ICompanionPackage>(new EmbeddedCompanionPackage(typeof(Program).Assembly));
        services.AddSingleton<ICompanionService, CompanionService>();
        services.AddSingleton<IMessagesService, MessagesService>();
        services.AddSingleton<IDeviceSettingsService, DeviceSettingsService>();
        services.AddSingleton<IBackupService, BackupService>();
        services.AddSingleton<IDeviceTransferService, DeviceTransferService>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IDiagnosticsService, DiagnosticsService>();
        services.AddSingleton<IDeviceKeyResolver, DeviceKeyResolver>();
        services.AddSingleton<IWipeHelperPackage>(new EmbeddedWipeHelperPackage(typeof(Program).Assembly));
        services.AddSingleton<IDeviceWipeService, DeviceWipeService>();
        services.AddSingleton<ICrashHistoryService>(sp => new CrashHistoryService(
            sp.GetRequiredService<IDiagnosticsService>(), sp.GetRequiredService<IDeviceKeyResolver>(), sp.GetRequiredService<TimeProvider>(),
            Path.Combine(AppPaths.DataDirectory, "crash-history"), sp.GetRequiredService<ILogger<CrashHistoryService>>()));
        services.AddSingleton<CrashHistoryCollector>();
        services.AddSingleton<IBatteryReportService, BatteryReportService>();
        services.AddSingleton<IHardwareService, HardwareService>();
        services.AddSingleton<IStorageBreakdownService, StorageBreakdownService>();
        services.AddSingleton<IDeviceDumpService, DeviceDumpService>();
        services.AddSingleton<IStorageCleanupService, StorageCleanupService>();
        services.AddSingleton<IDebloatService, DebloatService>();

        // UI
        services.AddSingleton<AppSettings>();
        services.AddSingleton<SetupViewModel>();
        services.AddSingleton<DevicesViewModel>();
        services.AddSingleton<LiveLogViewModel>();
        services.AddSingleton<CrashReportsViewModel>();
        services.AddSingleton<BatteryReportViewModel>();
        services.AddSingleton<HardwareDiagnosticsViewModel>();
        services.AddSingleton<StorageBreakdownViewModel>();
        services.AddSingleton<DeviceDumpViewModel>();
        services.AddSingleton<AppsPageViewModel>();
        services.AddSingleton<DebloatPageViewModel>();
        services.AddSingleton<FilesPageViewModel>();
        services.AddSingleton<MediaPageViewModel>();
        services.AddSingleton<ContactsPageViewModel>();
        services.AddSingleton<MessagesPageViewModel>();
        services.AddSingleton<BackupPageViewModel>();
        services.AddSingleton<TransferPageViewModel>();
        services.AddSingleton<CrashNoticeViewModel>();
        services.AddSingleton<DiagnosticsPageViewModel>();
        services.AddSingleton<LocationPageViewModel>();
        services.AddSingleton<WipeViewModel>();
        services.AddSingleton<UpdatesViewModel>();
        services.AddSingleton<SettingsPageViewModel>();
        services.AddSingleton<WirelessViewModel>();
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<MainWindow>();

        return builder.Build();
    }

    private static AppBuilder BuildAvaloniaApp(IServiceProvider services)
        => AppBuilder.Configure(() => new App(services))
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    // Used by the Avalonia previewer only.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
