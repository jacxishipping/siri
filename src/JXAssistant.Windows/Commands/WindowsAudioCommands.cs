using JXAssistant.Core.Commands;
using NAudio.CoreAudioApi;
using System.Runtime.Versioning;

namespace JXAssistant.Windows.Commands;

[SupportedOSPlatform("windows10.0.22000")]
internal static class WindowsAudioCommands
{
    internal sealed record State(string Id, string Name, float Volume, bool Muted) : CommandState;

    public static IReadOnlyList<AudioChoice> Inventory(CancellationToken token)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
        var choices = new List<AudioChoice>();
        foreach (var device in devices)
        {
            using (device)
            {
                token.ThrowIfCancellationRequested();
                if (choices.Count >= 128) break;
                choices.Add(new(device.ID, device.FriendlyName, (int)Math.Round(device.AudioEndpointVolume.MasterVolumeLevelScalar * 100), device.AudioEndpointVolume.Mute));
            }
        }
        return choices;
    }

    public static State Snapshot(string id)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDevice(id);
        if (device.State != DeviceState.Active || device.DataFlow != DataFlow.Render) throw new CommandException(CommandFailure.Unavailable);
        return new(device.ID, device.FriendlyName, device.AudioEndpointVolume.MasterVolumeLevelScalar, device.AudioEndpointVolume.Mute);
    }

    public static CommandResult Execute(CommandRequest request, State state, CancellationToken token)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDevice(state.Id);
        if (device.State != DeviceState.Active || device.DataFlow != DataFlow.Render) throw new CommandException(CommandFailure.StateChanged);
        var volume = device.AudioEndpointVolume;
        if (Math.Abs(volume.MasterVolumeLevelScalar - state.Volume) > 0.0001f || volume.Mute != state.Muted)
            throw new CommandException(CommandFailure.StateChanged);
        token.ThrowIfCancellationRequested();
        try
        {
            if (request is SetVolumeCommand command)
            {
                volume.MasterVolumeLevelScalar = command.Percent / 100f;
                return Math.Abs(volume.MasterVolumeLevelScalar - command.Percent / 100f) <= 0.01f
                    ? new(CommandStatus.Verified, $"Windows reports volume {command.Percent}% for the selected output. Audible playback was not tested.")
                    : new(CommandStatus.Unverified, "Volume was sent to Windows, but readback did not match. Check the selected output before retrying.");
            }
            if (request is SetMuteCommand mute)
            {
                volume.Mute = mute.Muted;
                return volume.Mute == mute.Muted
                    ? new(CommandStatus.Verified, mute.Muted ? "Windows reports the selected output is muted." : "Windows reports the selected output is unmuted.")
                    : new(CommandStatus.Unverified, "Mute was sent to Windows, but readback did not match. Check the selected output.");
            }
            throw new CommandException(CommandFailure.Unsupported);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new(CommandStatus.Unverified, "Windows may have changed the output setting, but readback failed. Check the selected output before retrying.");
        }
    }
}
