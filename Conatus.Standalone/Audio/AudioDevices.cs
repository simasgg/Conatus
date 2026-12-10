using System.Runtime.InteropServices;
using NAudio;
using NAudio.CoreAudioApi;
using NAudio.Midi;
using NAudio.Wave;

namespace Conatus.Standalone.Audio;

internal sealed record DeviceEntry(string Id, string Name);

/// <summary>
/// Lists what the standalone can open - WASAPI output endpoints by their lasting IDs, ASIO
/// drivers by name, MIDI inputs by product name - and finds a saved choice again, falling back
/// to the system's default output where there is one. Listing talks to COM and to winmm, so it
/// belongs on the UI thread and never in a callback. A machine with no devices gives empty
/// lists, not exceptions.
/// </summary>
internal static class AudioDevices
{
    private const string AsioExceptionName = "NAudio.Wave.Asio.AsioException";

    public static IReadOnlyList<DeviceEntry> WasapiOutputs()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            return enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).Select(device => new DeviceEntry(device.ID, device.FriendlyName)).ToArray();
        }
        catch (Exception ex) when (IsDeviceFailure(ex))
        {
            return [];
        }
    }

    public static IReadOnlyList<DeviceEntry> AsioDrivers()
    {
        try
        {
            return AsioOut.GetDriverNames().Select(name => new DeviceEntry(name, name)).ToArray();
        }
        catch (Exception ex) when (IsDeviceFailure(ex))
        {
            return [];
        }
    }

    public static IReadOnlyList<DeviceEntry> MidiInputs()
    {
        var list = new List<DeviceEntry>();
        try
        {
            for (var i = 0; i < MidiIn.NumberOfDevices; i++)
            {
                var name = MidiIn.DeviceInfo(i).ProductName;
                list.Add(new DeviceEntry(name, name));
            }
        }
        catch (Exception ex) when (IsDeviceFailure(ex))
        {
        }

        return list;
    }

    public static int MidiIndex(string? productName)
    {
        if (productName is null)
            return -1;

        try
        {
            for (var i = 0; i < MidiIn.NumberOfDevices; i++)
            {
                if (string.Equals(MidiIn.DeviceInfo(i).ProductName, productName, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
        }
        catch (Exception ex) when (IsDeviceFailure(ex))
        {
        }

        return -1;
    }

    /// <summary>The output endpoint with this ID if it is there and active, otherwise the system's default output; null when there is neither.</summary>
    public static MMDevice? FindOutput(string? id)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            if (id is not null)
            {
                try
                {
                    var device = enumerator.GetDevice(id);
                    if (device.State == DeviceState.Active && device.DataFlow == DataFlow.Render)
                        return device;
                }
                catch (COMException)
                {
                }
            }

            if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                return null;

            return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        }
        catch (Exception ex) when (IsDeviceFailure(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// What opening, starting or stopping a device throws when the device is the trouble. A
    /// driver's own ASIO error is one too, but the library keeps that exception type to itself,
    /// so it is known by its name.
    /// </summary>
    public static bool IsDeviceFailure(Exception ex) =>
        ex is COMException or MmException or InvalidOperationException or NotSupportedException or ArgumentException or DllNotFoundException or EntryPointNotFoundException or NotImplementedException
        || ex.GetType().FullName == AsioExceptionName;
}
