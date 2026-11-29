using System.Runtime.InteropServices;
using JXAssistant.Core;
using Microsoft.Win32;
using Windows.Devices.Enumeration;

namespace JXAssistant.Windows;

public sealed class SystemInventory : ISystemInventory
{
    public async Task<SystemSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<DeviceInfo> capture = [];
        IReadOnlyList<DeviceInfo> playback = [];
        var notice = "Inventory only; this refresh does not record. Voice controls require separate session consent.";
        try
        {
            var captureDevices = await DeviceInformation.FindAllAsync(DeviceClass.AudioCapture).AsTask(cancellationToken);
            var playbackDevices = await DeviceInformation.FindAllAsync(DeviceClass.AudioRender).AsTask(cancellationToken);
            capture = captureDevices.Select(device => new DeviceInfo(device.Name, device.Id)).ToArray();
            playback = playbackDevices.Select(device => new DeviceInfo(device.Name, device.Id)).ToArray();
            if (capture.Count == 0) notice = "No capture endpoint found. No microphone permission or physical hardware was verified.";
        }
        catch (Exception exception) when (exception is COMException or UnauthorizedAccessException)
        { notice = "Audio device enumeration is unavailable. No recording was attempted."; }
        var product = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName", null) as string;
        return new($"{product ?? RuntimeInformation.OSDescription} · build {Environment.OSVersion.Version.Build}",
            RuntimeInformation.OSArchitecture.ToString(), RuntimeInformation.FrameworkDescription, capture, playback, notice);
    }
}