namespace DeckPilot.Core;

// Two macropads holding the same F-key share a single Windows key state.
public sealed class SerialFreeKeys(Func<int, bool, bool> send)
{
    private readonly Dictionary<int, HashSet<string>> held = [];

    public void Press(string deviceId, int bit)
    {
        int key = Calibration.FirstKey + bit;
        if (!held.TryGetValue(key, out var devices))
        {
            if (!send(key, true)) return;
            held[key] = devices = new(StringComparer.OrdinalIgnoreCase);
        }
        devices.Add(deviceId);
    }

    public void Release(string deviceId, int bit)
    {
        int key = Calibration.FirstKey + bit;
        if (!held.TryGetValue(key, out var devices) || !devices.Remove(deviceId) || devices.Count != 0) return;
        held.Remove(key);
        send(key, false);
    }

    public void ReleaseDevice(string deviceId)
    {
        for (int bit = 0; bit < 12; bit++) Release(deviceId, bit);
    }
}
