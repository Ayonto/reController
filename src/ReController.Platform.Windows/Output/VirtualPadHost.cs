using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Exceptions;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;
using ReController.Core.Input;
using ReController.Platform.Windows.Native;
using Serilog;

namespace ReController.Platform.Windows.Output;

public enum VirtualBusStatus
{
    Unknown,
    Ready,
    NotInstalled,
    VersionMismatch,
    Error,
}

/// <summary>Owns the ViGEmBus connection and every virtual controller reController plugs in.</summary>
internal sealed class VirtualPadHost : IDisposable
{
    private readonly ILogger _log = Log.ForContext<VirtualPadHost>();
    private readonly VirtualSlotTracker _slots = new(slot =>
        XInputNative.GetState(slot, out var state) == XInputNative.ErrorSuccess ? state.Gamepad : null);
    private ViGEmClient? _client;

    public VirtualBusStatus Status { get; private set; } = VirtualBusStatus.Unknown;
    public string? StatusDetail { get; private set; }

    public bool Identifying => _slots.Identifying;
    public bool IsExcludedSlot(int index) => _slots.IsExcluded(index);

    public bool EnsureClient()
    {
        if (_client is not null) return true;
        try
        {
            _client = new ViGEmClient();
            Status = VirtualBusStatus.Ready;
            StatusDetail = null;
            _log.Information("Connected to ViGEmBus");
            return true;
        }
        catch (VigemBusNotFoundException ex)
        {
            var installed = Services.DriverInfo.ViGEmBus();
            Set(VirtualBusStatus.NotInstalled, installed.Installed
                ? $"ViGEmBus is registered (v{installed.Version ?? "?"}) but its bus device is missing or outdated. Reinstall the latest ViGEmBus."
                : "ViGEmBus driver is not installed.", ex);
        }
        catch (VigemBusVersionMismatchException ex)
        {
            Set(VirtualBusStatus.VersionMismatch, "Installed ViGEmBus driver version is not supported. Please update it.", ex);
        }
        catch (Exception ex)
        {
            Set(VirtualBusStatus.Error, ex.Message, ex);
        }
        return false;
    }

    private void Set(VirtualBusStatus s, string detail, Exception ex)
    {
        if (Status != s) _log.Error(ex, "ViGEmBus unavailable: {Detail}", detail);
        Status = s;
        StatusDetail = detail;
    }

    public VirtualXbox360? CreateXbox360(int knownInputs, Action<byte, byte> onRumble)
    {
        if (!EnsureClient()) return null;
        var probe = _slots.Begin(knownInputs);
        IXbox360Controller? pad = null;
        try
        {
            pad = _client!.CreateXbox360Controller();
            pad.AutoSubmitReport = false;
            pad.Connect();
            pad.SetAxisValue(Xbox360Axis.LeftThumbX, probe.ThumbLX);
            pad.SetAxisValue(Xbox360Axis.LeftThumbY, probe.ThumbLY);
            pad.SetAxisValue(Xbox360Axis.RightThumbX, probe.ThumbRX);
            pad.SetAxisValue(Xbox360Axis.RightThumbY, probe.ThumbRY);
            pad.SubmitReport();
            return new VirtualXbox360(pad, onRumble, _slots);
        }
        catch
        {
            _slots.Release(-1);
            try { pad?.Disconnect(); }
            catch (Exception ex) { _log.Warning(ex, "Could not disconnect the failed virtual controller"); }
            throw;
        }
    }

    public void Dispose()
    {
        _client?.Dispose();
        _client = null;
    }
}

internal sealed class VirtualXbox360 : IDisposable
{
    private readonly IXbox360Controller _pad;
    private readonly VirtualSlotTracker _slots;
    private readonly long _deadline = Environment.TickCount64 + 1500;
    private long _nextCheck;
    private long _nextProbe = Environment.TickCount64 + 50;
    private readonly Xbox360FeedbackReceivedEventHandler _feedback;
    private GamepadState _last;
    private bool _hasLast;
    private bool _disposed;

    public VirtualXbox360(IXbox360Controller pad, Action<byte, byte> onRumble, VirtualSlotTracker slots)
    {
        _pad = pad;
        _slots = slots;
        _feedback = (_, e) => onRumble(e.LargeMotor, e.SmallMotor);
        _pad.FeedbackReceived += _feedback;
    }

    public int UserIndex { get; private set; } = -1;
    public bool SlotDisconnected => UserIndex >= 0 &&
        XInputNative.GetState(UserIndex, out _) == XInputNative.ErrorDeviceNotConnected;

    /// <summary>Poll without blocking other controllers while Windows exposes the new XInput device.</summary>
    public bool TryFinishConnection()
    {
        if (UserIndex >= 0) return true;
        long now = Environment.TickCount64;
        if (now < _nextCheck) return false;
        _nextCheck = now + 10;
        UserIndex = _slots.TryClaim();
        if (UserIndex >= 0)
        {
            Submit(default);
            Log.ForContext<VirtualXbox360>().Information("Verified virtual Xbox 360 controller in XInput slot {Slot}", UserIndex + 1);
            return true;
        }
        if (now >= _deadline)
            throw new TimeoutException("Could not verify a new XInput slot for the virtual controller. Check that it is visible to reController.");
        // The XUSB stack can drop the first report while a recently vacated slot reconnects.
        if (now >= _nextProbe)
        {
            _pad.SubmitReport();
            _nextProbe = now + 50;
        }
        return false;
    }

    public void Submit(in GamepadState s)
    {
        if (_disposed || UserIndex < 0 || (_hasLast && s == _last)) return;
        ushort w = 0;
        var b = s.Buttons;
        if ((b & GamepadButtons.DPadUp) != 0) w |= 0x0001;
        if ((b & GamepadButtons.DPadDown) != 0) w |= 0x0002;
        if ((b & GamepadButtons.DPadLeft) != 0) w |= 0x0004;
        if ((b & GamepadButtons.DPadRight) != 0) w |= 0x0008;
        if ((b & GamepadButtons.Start) != 0) w |= 0x0010;
        if ((b & GamepadButtons.Back) != 0) w |= 0x0020;
        if ((b & GamepadButtons.LeftStick) != 0) w |= 0x0040;
        if ((b & GamepadButtons.RightStick) != 0) w |= 0x0080;
        if ((b & GamepadButtons.LeftBumper) != 0) w |= 0x0100;
        if ((b & GamepadButtons.RightBumper) != 0) w |= 0x0200;
        if ((b & GamepadButtons.Guide) != 0) w |= 0x0400;
        if ((b & GamepadButtons.A) != 0) w |= 0x1000;
        if ((b & GamepadButtons.B) != 0) w |= 0x2000;
        if ((b & GamepadButtons.X) != 0) w |= 0x4000;
        if ((b & GamepadButtons.Y) != 0) w |= 0x8000;

        _pad.SetButtonsFull(w);
        _pad.SetAxisValue(Xbox360Axis.LeftThumbX, Axis(s.LeftX));
        _pad.SetAxisValue(Xbox360Axis.LeftThumbY, Axis(s.LeftY));
        _pad.SetAxisValue(Xbox360Axis.RightThumbX, Axis(s.RightX));
        _pad.SetAxisValue(Xbox360Axis.RightThumbY, Axis(s.RightY));
        _pad.SetSliderValue(Xbox360Slider.LeftTrigger, (byte)Math.Round(Math.Clamp(s.LeftTrigger, 0, 1) * 255));
        _pad.SetSliderValue(Xbox360Slider.RightTrigger, (byte)Math.Round(Math.Clamp(s.RightTrigger, 0, 1) * 255));
        _pad.SubmitReport();
        _last = s;
        _hasLast = true;
    }

    private static short Axis(float v) => (short)Math.Round(Math.Clamp(v, -1f, 1f) * 32767f);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pad.FeedbackReceived -= _feedback;
        try
        {
            _pad.ResetReport();
            _pad.SubmitReport();
        }
        catch (Exception ex)
        {
            Log.ForContext<VirtualXbox360>().Warning(ex, "Error while resetting virtual controller");
        }
        try { _pad.Disconnect(); }
        catch (Exception ex) { Log.ForContext<VirtualXbox360>().Warning(ex, "Error while unplugging virtual controller"); }
        _slots.Release(UserIndex);
    }
}
