using System.ComponentModel;
using JXAssistant.App.ViewModels;
using JXAssistant.Core;
using JXAssistant.Windows;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;

namespace JXAssistant.App;

public sealed partial class MainWindow : Window
{
    private readonly AssistantViewModel model;
    private readonly CancellationToken lifetime;
    private NativeDesktopIntegration? desktop;
    private bool allowClose;
    public DesktopIntegrationStatus? IntegrationStatus { get; private set; }
    public event Action? ExitRequested;

    public MainWindow(AssistantViewModel model, ConversationViewModel conversation, VoiceViewModel voice, CommandsViewModel commands, ScreenViewModel screen, UiAutomationViewModel automation, PersonalViewModel personal, ReminderViewModel reminders, RoutineViewModel routines, SignInStartupViewModel signInStartup, CancellationToken lifetime)
    {
        this.model = model;
        this.lifetime = lifetime;
        InitializeComponent();
        Root.DataContext = model;
        ConversationPage.Attach(conversation, voice, lifetime);
        VoiceActivity.DataContext = voice;
        CommandActivity.DataContext = commands;
        ScreenActivity.DataContext = screen;
        DesktopActivity.DataContext = automation;
        DesktopPage.Attach(automation, lifetime);
        PersonalPage.Attach(personal, WinRT.Interop.WindowNative.GetWindowHandle(this), lifetime);
        ConversationPage.PersonalContextSettingsRequested += () => Navigation.SelectedItem = PersonalNav;
        ReminderPage.Attach(reminders, lifetime);
        RoutinePage.Attach(routines, lifetime);
        StartupPage.Attach(signInStartup, lifetime);
        RoutinePage.ComposeRequested += () => Navigation.SelectedItem = CommandsNav;
        CommandsPage.RoutineActionRequested += request => { if (routines.AddAction(request)) Navigation.SelectedItem = RoutinesNav; };
        ReminderAttention.DataContext = reminders;
        PersonalPage.ChatReferenceRequested += draft =>
        {
            if (!conversation.IsIdle || !string.IsNullOrEmpty(conversation.Draft)) { personal.ReportDraftUnavailable(); return; }
            conversation.Draft = draft;
            Navigation.SelectedItem = ConversationNav;
        };
        ScreenPage.Attach(screen, WinRT.Interop.WindowNative.GetWindowHandle(this), lifetime);
        CommandsPage.Attach(commands, WinRT.Interop.WindowNative.GetWindowHandle(this), lifetime);
        ConversationPage.CommandPermissionsRequested += () => Navigation.SelectedItem = CommandsNav;
        ConversationPage.CommandReviewRequested += async id =>
        {
            if (lifetime.IsCancellationRequested) return;
            var suggestion = conversation.TakeCommandSuggestion(id);
            if (suggestion is null) return;
            Navigation.SelectedItem = CommandsNav;
            await commands.ImportCommandSuggestionAsync(suggestion, lifetime);
        };
        ConversationPage.TaskPlanReviewRequested += async () =>
        {
            if (lifetime.IsCancellationRequested) return;
            var plan = conversation.TakeTaskPlanSuggestion();
            if (plan is null) return;
            Navigation.SelectedItem = CommandsNav;
            await commands.ImportTaskPlanAsync(plan, lifetime);
        };
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            { ConversationPage.SuspendVoice(); CommandsPage.HandleFocusLoss(); ScreenPage.HandleFocusLoss(); DesktopPage.HandleFocusLoss(); RoutinePage.HandleFocusLoss(); StartupPage.Suspend(); }
        };
        Title = "JX Assistant";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        Root.ActualThemeChanged += (_, _) => UpdateCaptionTheme();
        UpdateCaptionTheme();
        AppWindow.Resize(new SizeInt32(1180, 860));
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "JX.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
        Navigation.SelectedItem = AssistantNav;
        model.PreferencesApplied += ApplyPreferences;
        AppWindow.Closing += OnClosing;
        try
        {
            desktop = new NativeDesktopIntegration(icon);
            desktop.ActivateRequested += ShowAssistant;
            desktop.ExitRequested += () => ExitRequested?.Invoke();
            desktop.StatusChanged += () => ApplyPreferences(model.ActivePreferences);
        }
        catch (Win32Exception)
        { model.IntegrationStatus = "Native notification window could not be created. The main window remains usable; close-to-tray is unavailable."; }
    }

    private void StopVoice_Click(object sender, RoutedEventArgs args) => ConversationPage.SuspendVoice();
    private void StopAllAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    { args.Handled = true; ConversationPage.StopConversation(); CommandsPage.Stop(); ScreenPage.Stop(); DesktopPage.Stop(); RoutinePage.Stop(); StartupPage.Suspend(); }

    public void SuspendCommands() { ConversationPage.StopConversation(); CommandsPage.Suspend(); ScreenPage.Suspend(); DesktopPage.Suspend(); PersonalPage.Suspend(); ReminderPage.Suspend(); RoutinePage.Suspend(); StartupPage.Suspend(); }
    private void StopCommand_Click(object sender, RoutedEventArgs args) { ConversationPage.StopConversation(); CommandsPage.Stop(); }
    private void StopScreen_Click(object sender, RoutedEventArgs args) => ScreenPage.Stop();
    private void PauseDesktop_Click(object sender, RoutedEventArgs args) => DesktopPage.Pause();
    private void ResumeDesktop_Click(object sender, RoutedEventArgs args) => DesktopPage.Resume();
    private void StopDesktop_Click(object sender, RoutedEventArgs args) => DesktopPage.Stop();


    public void ShowAssistant()
    {
        if (ReferenceEquals(Navigation.SelectedItem, CommandsNav)) CommandsPage.ActivateWorkspace();
        if (ReferenceEquals(Navigation.SelectedItem, ScreenNav)) ScreenPage.ActivateWorkspace();
        if (ReferenceEquals(Navigation.SelectedItem, DesktopNav)) DesktopPage.ActivateWorkspace();
        if (ReferenceEquals(Navigation.SelectedItem, RoutinesNav)) RoutinePage.ActivateWorkspace();
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter presenter && presenter.State == OverlappedPresenterState.Minimized) presenter.Restore();
        Activate();
    }

    private void UpdateCaptionTheme()
    {
        var dark = Root.ActualTheme == ElementTheme.Dark;
        var caption = AppWindow.TitleBar;
        caption.ButtonBackgroundColor = Colors.Transparent;
        caption.ButtonInactiveBackgroundColor = Colors.Transparent;
        caption.ButtonForegroundColor = dark ? Colors.White : Colors.Black;
        caption.ButtonInactiveForegroundColor = dark ? ColorHelper.FromArgb(255, 160, 160, 160) : ColorHelper.FromArgb(255, 100, 100, 100);
        caption.ButtonHoverBackgroundColor = dark ? ColorHelper.FromArgb(255, 55, 55, 55) : ColorHelper.FromArgb(255, 225, 225, 225);
        caption.ButtonHoverForegroundColor = dark ? Colors.White : Colors.Black;
    }

    public void SetStartupTime(long milliseconds) => StartupTime.Text = $"Initialization: {milliseconds:N0} ms (this host only)";

    private void ApplyPreferences(AppPreferences preferences)
    {
        Root.RequestedTheme = preferences.Theme switch
        { AppTheme.Light => ElementTheme.Light, AppTheme.Dark => ElementTheme.Dark, _ => ElementTheme.Default };
        if (desktop is not null)
        {
            IntegrationStatus = desktop.Apply(preferences.TrayEnabled, preferences.ShortcutEnabled);
            model.IntegrationStatus = $"Tray: {(IntegrationStatus.TrayAvailable ? "registered" : "not registered")} · Ctrl+Alt+J: {(IntegrationStatus.ShortcutAvailable ? "registered" : "not registered")}. {IntegrationStatus.Notice}";
        }
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        ConversationPage.StopConversation();
        CommandsPage.Suspend();
        ScreenPage.Suspend();
        DesktopPage.Suspend();
        RoutinePage.Suspend();
        StartupPage.Suspend();
        if (allowClose) return;
        args.Cancel = true;
        if (model.ActivePreferences.CloseToTray && desktop?.IconPresent == true) AppWindow.Hide();
        else ExitRequested?.Invoke();
    }

    public void CloseForExit()
    {
        allowClose = true;
        model.PreferencesApplied -= ApplyPreferences;
        desktop?.Dispose();
        desktop = null;
        Close();
    }

    private void Navigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (AssistantPage is null) return;
        var tag = (args.SelectedItem as NavigationViewItem)?.Tag as string;
        if (tag == "settings") StartupPage.ActivateWorkspace(); else StartupPage.Suspend();
        if (tag != "conversation") ConversationPage.SuspendVoice();
        if (tag == "commands") CommandsPage.ActivateWorkspace(); else CommandsPage.Suspend();
        CommandsPage.Visibility = tag == "commands" ? Visibility.Visible : Visibility.Collapsed;
        CommandActivity.Visibility = tag == "commands" ? Visibility.Visible : Visibility.Collapsed;
        if (tag == "screen") ScreenPage.ActivateWorkspace(); else ScreenPage.Suspend();
        ScreenPage.Visibility = tag == "screen" ? Visibility.Visible : Visibility.Collapsed;
        ScreenActivity.Visibility = tag == "screen" ? Visibility.Visible : Visibility.Collapsed;
        if (tag == "desktop") DesktopPage.ActivateWorkspace(); else DesktopPage.Suspend();
        DesktopPage.Visibility = tag == "desktop" ? Visibility.Visible : Visibility.Collapsed;
        DesktopActivity.Visibility = tag == "desktop" ? Visibility.Visible : Visibility.Collapsed;
        if (tag != "personal") PersonalPage.Suspend();
        PersonalPage.Visibility = tag == "personal" ? Visibility.Visible : Visibility.Collapsed;
        if (tag == "reminders") ReminderPage.ActivateWorkspace(); else ReminderPage.Suspend();
        ReminderPage.Visibility = tag == "reminders" ? Visibility.Visible : Visibility.Collapsed;
        if (tag == "routines") RoutinePage.ActivateWorkspace(); else RoutinePage.Suspend();
        RoutinePage.Visibility = tag == "routines" ? Visibility.Visible : Visibility.Collapsed;
        VoiceActivity.Visibility = tag is "commands" or "screen" or "desktop" or "personal" or "reminders" or "routines" ? Visibility.Collapsed : Visibility.Visible;
        AssistantPage.Visibility = tag == "assistant" ? Visibility.Visible : Visibility.Collapsed;
        ConversationPage.Visibility = tag == "conversation" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;
        DiagnosticsPage.Visibility = tag == "diagnostics" ? Visibility.Visible : Visibility.Collapsed;
        AboutPage.Visibility = tag == "about" ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ShowReminders()
    {
        if (lifetime.IsCancellationRequested) return;
        ShowAssistant();
        if (ReferenceEquals(Navigation.SelectedItem, RemindersNav)) ReminderPage.ActivateWorkspace();
        else Navigation.SelectedItem = RemindersNav;
    }
    private void OpenReminders_Click(object sender, RoutedEventArgs args) => ShowReminders();
    private void OpenConversation_Click(object sender, RoutedEventArgs args) => Navigation.SelectedItem = ConversationNav;
    private void OpenSettings_Click(object sender, RoutedEventArgs args) => Navigation.SelectedItem = SettingsNav;
    private async void Save_Click(object sender, RoutedEventArgs args) => await RunOperationAsync(model.SaveAsync);
    private async void Refresh_Click(object sender, RoutedEventArgs args) => await RunOperationAsync(model.RefreshAsync);

    private async Task RunOperationAsync(Func<CancellationToken, Task> action)
    {
        if (lifetime.IsCancellationRequested) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        await action(timeout.Token);
    }

    private async void ClearHistory_Click(object sender, RoutedEventArgs args)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = "Clear diagnostic history?",
            Content = "This removes local lifecycle records from SQLite. Operational log files are separate. This cannot be undone.",
            PrimaryButtonText = "Clear history", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await RunOperationAsync(model.ClearHistoryAsync);
    }
}