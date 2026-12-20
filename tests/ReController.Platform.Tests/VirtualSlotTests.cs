using ReController.Platform.Windows.Output;
using ReController.Platform.Windows.Services;
using static ReController.Platform.Windows.Native.XInputNative;

namespace ReController.Platform.Tests;

public class VirtualSlotTests
{
    private readonly XInputGamepad?[] _pads = new XInputGamepad?[MaxControllers];

    [Fact]
    public void Occupied_first_slot_stays_visible_while_virtual_pad_appears_late()
    {
        var slots = new VirtualSlotTracker(i => _pads[i]);
        _pads[0] = new XInputGamepad { ThumbLX = 36 }; // Idle physical controller from the report.
        var probe = slots.Begin(knownInputs: 1);

        for (int scan = 0; scan < 3; scan++)
        {
            Assert.False(slots.IsExcluded(0));
            Assert.True(slots.IsExcluded(1));
            Assert.Equal(-1, slots.TryClaim());
        }

        _pads[1] = probe;
        Assert.Equal(1, slots.TryClaim());
        Assert.False(slots.Identifying);
        Assert.False(slots.IsExcluded(0));
        Assert.True(slots.IsExcluded(1));
        Assert.False(slots.IsExcluded(2));
        slots.Release(1);
        Assert.False(slots.IsExcluded(1));
    }

    [Fact]
    public void Every_arrangement_of_occupied_and_free_slots_protects_existing_devices()
    {
        for (int mask = 0; mask < (1 << MaxControllers) - 1; mask++)
        {
            for (int target = 0; target < MaxControllers; target++)
            {
                if ((mask & (1 << target)) != 0) continue;
                for (int i = 0; i < MaxControllers; i++)
                    _pads[i] = (mask & (1 << i)) != 0 ? new XInputGamepad() : null;

                var slots = new VirtualSlotTracker(i => _pads[i]);
                var probe = slots.Begin(knownInputs: 0);
                for (int i = 0; i < MaxControllers; i++)
                    if (_pads[i].HasValue || i == target) _pads[i] = probe;
                Assert.Equal(target, slots.TryClaim());
                for (int i = 0; i < MaxControllers; i++)
                    Assert.Equal(i == target, slots.IsExcluded(i));
            }
        }
    }

    [Fact]
    public void Known_source_is_protected_even_if_a_pre_connect_read_fails()
    {
        var slots = new VirtualSlotTracker(i => _pads[i]);
        var probe = slots.Begin(knownInputs: 1 << 2);
        _pads[2] = probe;
        Assert.Equal(-1, slots.TryClaim());
        Assert.False(slots.IsExcluded(2));
        _pads[0] = probe;
        Assert.Equal(0, slots.TryClaim());
    }

    [Fact]
    public void Concurrent_hotplug_and_ambiguous_reports_never_claim_an_unverified_slot()
    {
        var slots = new VirtualSlotTracker(i => _pads[i]);
        var probe = slots.Begin(knownInputs: 0);
        _pads[0] = new XInputGamepad();
        _pads[1] = probe with { Buttons = A };
        Assert.Equal(-1, slots.TryClaim());
        _pads[2] = _pads[3] = probe;
        Assert.Equal(-1, slots.TryClaim());
        Assert.Throws<InvalidOperationException>(() => slots.Begin(knownInputs: 0));
        slots.Release(-1);
        Assert.False(slots.Identifying);
        Assert.DoesNotContain(Enumerable.Range(0, MaxControllers), slots.IsExcluded);
    }

    [Fact]
    public void Multiple_targets_keep_separate_slots_and_released_slots_can_be_reused()
    {
        var slots = new VirtualSlotTracker(i => _pads[i]);
        _pads[1] = slots.Begin(knownInputs: 0);
        Assert.Equal(1, slots.TryClaim());
        _pads[1] = null;
        _pads[1] = _pads[3] = slots.Begin(knownInputs: 0);
        Assert.Equal(3, slots.TryClaim());
        slots.Release(1);
        Assert.True(slots.IsExcluded(3));
        _pads[1] = null;
        _pads[1] = slots.Begin(knownInputs: 0);
        Assert.Equal(1, slots.TryClaim());
    }

    [Fact]
    public void A_new_physical_controller_is_visible_after_the_output_is_verified()
    {
        var slots = new VirtualSlotTracker(i => _pads[i]);
        var probe = slots.Begin(knownInputs: 0);
        _pads[2] = probe with { ThumbLX = 0 };
        Assert.Equal(-1, slots.TryClaim());
        _pads[3] = probe;
        Assert.Equal(3, slots.TryClaim());
        Assert.False(slots.IsExcluded(2));
        Assert.True(slots.IsExcluded(3));
    }

    [Fact]
    public void Full_xinput_table_cannot_displace_an_existing_controller()
    {
        var slots = new VirtualSlotTracker(_ => new XInputGamepad());
        Assert.Throws<InvalidOperationException>(() => slots.Begin(knownInputs: 0));
        Assert.False(slots.Identifying);
        Assert.DoesNotContain(Enumerable.Range(0, MaxControllers), slots.IsExcluded);
    }

    [Fact]
    public void Self_test_rejects_the_reported_idle_pad_and_partial_releases()
    {
        var state = new XInputState { Gamepad = new XInputGamepad { ThumbLX = 36 } };
        Assert.False(Diagnostics.IsRemapped(state));
        Assert.False(Diagnostics.IsNeutral(state));
        state.Gamepad = new XInputGamepad { Buttons = A, RightTrigger = 255, ThumbLX = 14959 };
        Assert.True(Diagnostics.IsRemapped(state));
        Assert.False(Diagnostics.IsNeutral(state));
        state.Gamepad.Buttons |= RightShoulder;
        Assert.False(Diagnostics.IsRemapped(state));
        state.Gamepad = new XInputGamepad { LeftTrigger = 1 };
        Assert.False(Diagnostics.IsNeutral(state));
        state.Gamepad = new XInputGamepad { ThumbRY = -1 };
        Assert.False(Diagnostics.IsNeutral(state));
        Assert.True(Diagnostics.IsNeutral(default));
    }
}
