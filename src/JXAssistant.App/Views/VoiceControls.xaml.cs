using JXAssistant.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace JXAssistant.App.Views;

public sealed partial class VoiceControls : UserControl
{
    private VoiceViewModel? model;
    private ConversationViewModel? conversation;
    private CancellationToken lifetime;
    private uint? pointerId;
    private VirtualKey? heldKey;
    public VoiceControls()
    {
        InitializeComponent();
        HoldButton.AddHandler(PointerPressedEvent, new PointerEventHandler(Hold_PointerPressed), true);
        HoldButton.AddHandler(PointerReleasedEvent, new PointerEventHandler(Hold_PointerReleased), true);
        HoldButton.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(Hold_CaptureLost), true);
        HoldButton.AddHandler(PointerCanceledEvent, new PointerEventHandler(Hold_Canceled), true);
        HoldButton.AddHandler(KeyDownEvent, new KeyEventHandler(Hold_KeyDown), true);
        HoldButton.AddHandler(KeyUpEvent, new KeyEventHandler(Hold_KeyUp), true);
        Unloaded += (_, _) => Suspend();
    }
    public void Attach(VoiceViewModel voice, ConversationViewModel chat, CancellationToken token)
    {
        if (model is not null) throw new InvalidOperationException("Voice controls are already attached.");
        model = voice; conversation = chat; lifetime = token; DataContext = voice;
        voice.PropertyChanged += (_, _) => UpdateReadAvailability();
        chat.PropertyChanged += (_, _) => UpdateReadAvailability();
        chat.Messages.CollectionChanged += (_, _) => UpdateReadAvailability();
        UpdateReadAvailability();
    }
    private void UpdateReadAvailability() => ReadReply.IsEnabled = model?.CanSpeak == true
        && conversation?.Messages.LastOrDefault() is { Sender: "JX", State: "Complete" };
    public void Suspend() { pointerId = null; heldKey = null; model?.Cancel(); }
    private void Voice_Collapsed(Expander sender, ExpanderCollapsedEventArgs args) => Suspend();
    private async void Refresh_Click(object sender, RoutedEventArgs args) { if (model is not null) await model.RefreshAsync(lifetime); }
    private async void InspectWake_Click(object sender, RoutedEventArgs args) { if (model is not null) await model.InspectWakeWordModelAsync(lifetime); }
    private async void WakeStart_Click(object sender, RoutedEventArgs args) { if (model is not null) await model.StartWakeListeningAsync(lifetime); }
    private async void Start_Click(object sender, RoutedEventArgs args) { if (model is not null) await model.StartRecordingAsync(lifetime); }
    private async void Utterance_Click(object sender, RoutedEventArgs args) { if (model is not null) await model.StartUtteranceAsync(lifetime); }
    private void Finish_Click(object sender, RoutedEventArgs args) => model?.FinishRecording();
    private void Stop_Click(object sender, RoutedEventArgs args) => Suspend();
    private void Add_Click(object sender, RoutedEventArgs args) { if (model is not null && conversation is not null) model.AddToConversation(conversation); }
    private async void Read_Click(object sender, RoutedEventArgs args)
    {
        var answer = conversation?.Messages.LastOrDefault();
        if (model is not null && answer is { Sender: "JX", State: "Complete" }) await model.SpeakCompletedReplyAsync(answer, model.InterruptionVersion, lifetime);
    }
    private async void Hold_PointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (model?.CanStart != true || pointerId is not null || heldKey is not null || !args.GetCurrentPoint(HoldButton).Properties.IsLeftButtonPressed) return;
        args.Handled = true;
        pointerId = args.Pointer.PointerId;
        if (!HoldButton.CapturePointer(args.Pointer)) { pointerId = null; return; }
        await model.StartRecordingAsync(lifetime);
    }
    private void Hold_PointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (pointerId != args.Pointer.PointerId) return;
        args.Handled = true;
        pointerId = null;
        model?.FinishRecording();
        HoldButton.ReleasePointerCapture(args.Pointer);
    }
    private void Hold_CaptureLost(object sender, PointerRoutedEventArgs args)
    {
        if (pointerId != args.Pointer.PointerId) return;
        pointerId = null;
        if (model?.CanFinish != true) return;
        if (args.GetCurrentPoint(HoldButton).Properties.IsLeftButtonPressed) model.Cancel();
        else model.FinishRecording();
    }
    private void Hold_Canceled(object sender, PointerRoutedEventArgs args)
    { if (pointerId == args.Pointer.PointerId) Suspend(); }
    private async void Hold_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape) { args.Handled = true; Suspend(); return; }
        if (args.Key is not (VirtualKey.Space or VirtualKey.Enter)) return;
        args.Handled = true;
        if (model?.CanStart != true || heldKey is not null || pointerId is not null) return;
        heldKey = args.Key;
        await model.StartRecordingAsync(lifetime);
    }
    private void Hold_KeyUp(object sender, KeyRoutedEventArgs args)
    {
        if (heldKey != args.Key) return;
        args.Handled = true;
        heldKey = null; model?.FinishRecording();
    }
    private void Hold_LostFocus(object sender, RoutedEventArgs args)
    {
        if (heldKey is null && pointerId is null) return;
        heldKey = null; pointerId = null;
        if (model?.CanFinish == true) model.Cancel();
    }
}
