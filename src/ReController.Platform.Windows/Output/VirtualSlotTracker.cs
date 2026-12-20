using static ReController.Platform.Windows.Native.XInputNative;

namespace ReController.Platform.Windows.Output;

/// <summary>Tracks XInput slots on the engine thread. Only one new target is identified at a time.</summary>
internal sealed class VirtualSlotTracker(Func<int, XInputGamepad?> read)
{
    private int _owned;
    private int _candidates;

    // Use a different report for each connection so a concurrent self-test cannot claim our pad.
    // Both sticks stay below 0.2% of full travel. No button or trigger is pressed.
    private XInputGamepad _probe;

    public bool Identifying => _candidates != 0;

    // While Windows enumerates a target, keep new slots out of the physical input list.
    public bool IsExcluded(int slot) => ((_owned | _candidates) & (1 << slot)) != 0;

    public XInputGamepad Begin(int knownInputs)
    {
        if (Identifying) throw new InvalidOperationException("Another virtual controller is still connecting.");

        int occupied = knownInputs | _owned;
        for (int slot = 0; slot < MaxControllers; slot++)
        {
            if (read(slot).HasValue) occupied |= 1 << slot;
        }

        _candidates = ((1 << MaxControllers) - 1) & ~occupied;
        if (!Identifying) throw new InvalidOperationException("All four XInput slots are in use.");

        _probe = new XInputGamepad
        {
            ThumbLX = (short)Random.Shared.Next(1, 46),
            ThumbLY = (short)Random.Shared.Next(-45, 0),
            ThumbRX = (short)Random.Shared.Next(-45, 0),
            ThumbRY = (short)Random.Shared.Next(1, 46),
        };
        return _probe;
    }

    public int TryClaim()
    {
        // ViGEm's player number can point to a physical controller. Only a previously free
        // XInput slot that echoes our own report can belong to the new target.
        int match = -1;
        for (int slot = 0; slot < MaxControllers; slot++)
        {
            if ((_candidates & (1 << slot)) == 0) continue;
            if (read(slot) is not { Buttons: 0, LeftTrigger: 0, RightTrigger: 0 } state) continue;
            if (state.ThumbLX != _probe.ThumbLX || state.ThumbLY != _probe.ThumbLY ||
                state.ThumbRX != _probe.ThumbRX || state.ThumbRY != _probe.ThumbRY) continue;
            if (match >= 0) return -1;
            match = slot;
        }

        if (match >= 0)
        {
            _owned |= 1 << match;
            _candidates = 0;
        }
        return match;
    }

    public void Release(int slot)
    {
        if (slot < 0) _candidates = 0;
        else _owned &= ~(1 << slot);
    }
}
