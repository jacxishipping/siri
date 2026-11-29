using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using JXAssistant.App.ViewModels;
using JXAssistant.Core;
using JXAssistant.Core.AI;
using JXAssistant.Core.Voice;
using JXAssistant.Core.Commands;
using JXAssistant.Core.Screen;
using JXAssistant.Core.Automation;
using JXAssistant.Core.Memory;
using JXAssistant.Core.Reminders;
using JXAssistant.Core.Routines;
using JXAssistant.Core.Startup;
using JXAssistant.Windows.Startup;
using JXAssistant.Infrastructure.Routines;
using JXAssistant.Infrastructure.Reminders;
using JXAssistant.App.Notifications;
using JXAssistant.Infrastructure.Memory;
using JXAssistant.Windows.Automation;
using JXAssistant.Windows.Screen;
using JXAssistant.Windows.Commands;
using JXAssistant.Infrastructure;
using JXAssistant.Infrastructure.AI;
using JXAssistant.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;

namespace JXAssistant.App;

public partial class App : Application
{
    private ServiceProvider? services;
    private MainWindow? window;
    private SingleInstance? instance;
    private LocalLogProvider? localLog;
    private bool exiting;
    private readonly CancellationTokenSource lifetime = new();

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, args) =>
        {
            services?.GetService<ILogger<App>>()?.LogCritical(new EventId(202), args.Exception, "Unhandled UI failure.");
        };
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        LaunchOptions? options = null;
        var watch = Stopwatch.StartNew();
        try
        {
            options = LaunchOptions.Parse(Environment.GetCommandLineArgs().Skip(1).ToArray());
            var paths = new DataPaths(options.DataDirectory);
            instance = new SingleInstance(paths.Root);
            if (!instance.IsPrimary) { instance.Dispose(); instance = null; Exit(); return; }
            localLog = new LocalLogProvider(paths);
            var collection = new ServiceCollection();
            collection.AddSingleton(paths);
            collection.AddSingleton<ISettingsStore, JsonSettingsStore>();
            collection.AddSingleton<IDiagnosticsRepository, SqliteDiagnosticsRepository>();
            collection.AddSingleton<ISystemInventory, SystemInventory>();
            collection.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Information).AddProvider(localLog));
            collection.AddSingleton<IAiConfigurationStore, JsonAiConfigurationStore>();
            collection.AddSingleton<ISecretProtector, WindowsSecretProtector>();
            collection.AddSingleton<ICredentialVault, ProtectedFileCredentialVault>();
            collection.AddSingleton(_ => HttpChatProvider.CreateHttpClient());
            collection.AddSingleton<IChatProvider, HttpChatProvider>();
            collection.AddSingleton<IPersonalStore, SqlitePersonalStore>();
            collection.AddSingleton<IPersonalExporter, PersonalFileExporter>();
            collection.AddSingleton<IPersonalImportReader, PersonalImportReader>();
            collection.AddSingleton<PersonalViewModel>();
            collection.AddSingleton<IReminderRepository, SqliteReminderRepository>();
            collection.AddSingleton<IReminderNotifications, WindowsReminderNotifications>();
            collection.AddSingleton<ReminderService>();
            collection.AddSingleton<ReminderViewModel>();
            collection.AddSingleton<IRoutineStore, SqliteRoutineStore>();
            collection.AddSingleton<RoutineRunner>();
            collection.AddSingleton<RoutineViewModel>();
            collection.AddSingleton<ConversationViewModel>();
            collection.AddSingleton<IVoiceService, WindowsVoiceService>();
            collection.AddSingleton<VoiceViewModel>();
            collection.AddSingleton<CommandPermissions>();
            collection.AddSingleton<WindowsCommandBackend>();
            collection.AddSingleton<ICommandBackend>(provider => provider.GetRequiredService<WindowsCommandBackend>());
            collection.AddSingleton<ICommandInventory>(provider => provider.GetRequiredService<WindowsCommandBackend>());
            collection.AddSingleton<CommandBroker>();
            collection.AddSingleton<CommandsViewModel>();
            collection.AddSingleton(TimeProvider.System);
            collection.AddSingleton<IScreenService, WindowsScreenService>();
            collection.AddSingleton<ScreenViewModel>();
            collection.AddSingleton<UiPermissions>();
            collection.AddSingleton<IUiAutomationBackend, WindowsUiAutomation>();
            collection.AddSingleton<UiPlanRunner>();
            collection.AddSingleton<UiAutomationViewModel>();
            collection.AddSingleton<ISignInStartupRegistration, WindowsSignInStartupRegistration>();
            collection.AddSingleton<SignInStartupViewModel>();
            collection.AddSingleton<AssistantViewModel>();
            services = collection.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
            var model = services.GetRequiredService<AssistantViewModel>();
            var conversation = services.GetRequiredService<ConversationViewModel>();
            var voice = services.GetRequiredService<VoiceViewModel>();
            var commands = services.GetRequiredService<CommandsViewModel>();
            var screen = services.GetRequiredService<ScreenViewModel>();
            var automation = services.GetRequiredService<UiAutomationViewModel>();
            var personal = services.GetRequiredService<PersonalViewModel>();
            var reminders = services.GetRequiredService<ReminderViewModel>();
            var reminderService = services.GetRequiredService<ReminderService>();
            var routines = services.GetRequiredService<RoutineViewModel>();
            var signInStartup = services.GetRequiredService<SignInStartupViewModel>();
            var commandLog = services.GetRequiredService<ILogger<CommandBroker>>();
            services.GetRequiredService<CommandBroker>().Audit += audit => commandLog.LogInformation(new EventId(310),
                "Native command phase {Kind} {Phase}.", audit.Kind, audit.Phase);
            window = new MainWindow(model, conversation, voice, commands, screen, automation, personal, reminders, routines, signInStartup, lifetime.Token);
            services.GetRequiredService<WindowsCommandBackend>().OwnerWindow = WinRT.Interop.WindowNative.GetWindowHandle(window);
            window.ExitRequested += () => _ = ShutdownAsync();
            reminderService.Changed += () => window.DispatcherQueue.TryEnqueue(() => { if (!exiting) reminders.RefreshStatus(); });
            services.GetRequiredService<IReminderNotifications>().OpenRequested += () => window.DispatcherQueue.TryEnqueue(window.ShowReminders);
            instance.Listen(() => window.DispatcherQueue.TryEnqueue(window.ShowAssistant));
            window.Activate();
            using var startup = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            startup.CancelAfter(TimeSpan.FromSeconds(20));
            await model.InitializeAsync(startup.Token);
            await personal.InitializeAsync(startup.Token);
            await reminders.InitializeAsync(startup.Token);
            await routines.InitializeAsync(startup.Token);
            reminderService.Start(lifetime.Token);
            if (options.ReminderActivation) window.ShowReminders();
            await conversation.InitializeAsync(startup.Token);
            await voice.RefreshAsync(startup.Token);
            if (exiting) return;
            watch.Stop();
            window.SetStartupTime(watch.ElapsedMilliseconds);
            if (options.SmokeReport is not null)
            {
                await Task.Delay(options.SmokeDelayMilliseconds, lifetime.Token);
                var summary = model.StartupSucceeded
                    ? await services.GetRequiredService<IDiagnosticsRepository>().GetSummaryAsync(lifetime.Token) : null;
                var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
                var report = new
                {
                    Success = model.StartupSucceeded && handle != 0 && summary?.SchemaVersion == 1
                        && (!model.ActivePreferences.TrayEnabled || window.IntegrationStatus?.TrayAvailable == true)
                        && (!model.ActivePreferences.ShortcutEnabled || window.IntegrationStatus?.ShortcutAvailable == true),
                    Host = model.OperatingSystem, WindowHandle = handle.ToInt64(),
                    StartupMilliseconds = watch.ElapsedMilliseconds, Database = summary,
                    TrayIconAdded = window.IntegrationStatus?.TrayAvailable ?? false,
                    ShortcutRegistered = window.IntegrationStatus?.ShortcutAvailable ?? false,
                    Theme = model.ActivePreferences.Theme.ToString(), DataDirectory = paths.Root,
                    LogWriteFailures = localLog.WriteFailures,
                    Windows11Acceptance = "Not established by this automated smoke test"
                };
                await WriteReportAsync(options.SmokeReport, report);
                Environment.ExitCode = report.Success ? 0 : 1;
                await ShutdownAsync();
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Environment.ExitCode = 1;
            if (options?.SmokeReport is not null)
            {
                try { await WriteReportAsync(options.SmokeReport, new { Success = false, ErrorType = exception.GetType().Name }); }
                catch (Exception reportError) when (reportError is IOException or UnauthorizedAccessException) { }
            }
            MessageBoxW(0, "JX Assistant could not initialize. Check local storage permissions and the documented Windows requirements. No action was completed.", "JX Assistant — startup failure", 0x10);
            await ShutdownAsync();
        }
    }

    private static async Task WriteReportAsync(string path, object report)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    private async Task ShutdownAsync()
    {
        if (exiting) return;
        exiting = true;
        window?.SuspendCommands();
        lifetime.Cancel();
        try
        {
            if (services is not null)
            {
                var model = services.GetRequiredService<AssistantViewModel>();
                await model.WhenIdle;
                await services.GetRequiredService<ConversationViewModel>().WhenIdle;
                await services.GetRequiredService<VoiceViewModel>().WhenIdle;
                await services.GetRequiredService<CommandsViewModel>().WhenIdle;
                await services.GetRequiredService<ScreenViewModel>().WhenIdle;
                await services.GetRequiredService<UiAutomationViewModel>().WhenIdle;
                await services.GetRequiredService<PersonalViewModel>().WhenIdle;
                await services.GetRequiredService<ReminderViewModel>().WhenIdle;
                await services.GetRequiredService<RoutineViewModel>().WhenIdle;
                await services.GetRequiredService<SignInStartupViewModel>().WhenIdle;
                services.GetRequiredService<ReminderService>().Stop();
                await services.GetRequiredService<ReminderService>().WhenStopped;
                if (model.StartupSucceeded && model.ActivePreferences.DiagnosticHistoryEnabled)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    try { await services.GetRequiredService<IDiagnosticsRepository>().AppendAsync(LifecycleEvent.Stopped, timeout.Token); }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    { services.GetRequiredService<ILogger<App>>().LogError(new EventId(201), exception, "Shutdown history failed."); }
                }
                services.GetRequiredService<ILogger<App>>().LogInformation(new EventId(102), "Application stopped.");
            }
            if (localLog is not null) await localLog.DisposeAsync();
            if (services is not null) await services.DisposeAsync();
        }
        finally
        {
            instance?.Dispose();
            instance = null;
            lifetime.Dispose();
            if (window is not null) window.CloseForExit();
            else Exit();
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint window, string text, string caption, uint type);
}