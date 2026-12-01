using System;
using System.Collections.Generic;
using System.Linq;

namespace OneMinusBuds.Protocol;

public sealed record AncModeOption(string Key, string Label, int Bit, string Category);
public sealed record EqPresetOption(int Id, string Name);
public sealed record FeatureMeta(byte Id, string Key, string Title, string Description, bool Experimental = false);
public sealed record GestureActionMeta(byte Func, string Label);
public sealed record GestureRowMeta(byte Act, string Key, string Label, IReadOnlyList<GestureActionMeta> Options);

/// <summary>
/// Device capability profile metadata for OneMinus + Buds (compatible with 064414 and OPOv1 RFCOMM models).
/// </summary>
public static class DeviceProfile
{
    public const string DefaultProductId = "064414";

    public static readonly byte[] StatusQueryIds = { 0x05, 0x04, 0x0B, 0x0C, 0x11, 0x18, 0x06, 0x1B, 0x1D };

    public static readonly IReadOnlyList<int> DefaultCustomEqFreqs = new[] { 62, 250, 1000, 4000, 8000, 16000 };

    public static readonly IReadOnlyList<AncModeOption> AncOptions = new[]
    {
        new AncModeOption("off", "Off", 0, "top"),
        new AncModeOption("transparency", "Transparency", 2, "top"),
        new AncModeOption("anc_smart", "Auto / Smart", 7, "anc"),
        new AncModeOption("anc_deep", "Deep (High)", 4, "anc"),
        new AncModeOption("anc_medium", "Moderate", 5, "anc"),
        new AncModeOption("anc_light", "Mild (Low)", 6, "anc")
    };

    // Report mask bits -> mode key (parents + depth variants for 064414-class OPOv1 buds)
    public static readonly IReadOnlyDictionary<int, string> AncBitToMode = new Dictionary<int, string>
    {
        [0] = "off",
        [3] = "off",
        [2] = "transparency",
        [8] = "transparency",
        [1] = "anc_deep", // generic ANC resolves to deep/current
        [4] = "anc_deep",
        [5] = "anc_medium",
        [6] = "anc_light",
        [7] = "anc_smart"
    };

    public static readonly IReadOnlyList<AncModeOption> HoldCycleOptions = new[]
    {
        new AncModeOption("off", "Off", 0, "hold"),
        new AncModeOption("anc", "Noise Cancellation", 1, "hold"),
        new AncModeOption("transparency", "Transparency", 2, "hold")
    };

    public static readonly IReadOnlyList<EqPresetOption> BuiltInEqPresets = new[]
    {
        new EqPresetOption(3, "Balanced"),
        new EqPresetOption(4, "Clear Vocals"),
        new EqPresetOption(5, "Bass")
    };

    public static readonly IReadOnlyList<FeatureMeta> Features = new[]
    {
        new FeatureMeta(0x04, "wearDetection", "In-Ear Wear Detection", "Automatically pause/resume audio when earbuds are removed or inserted."),
        new FeatureMeta(0x06, "gameMode", "Game Mode (Low Latency)", "Reduces Bluetooth audio latency during gaming or video editing."),
        new FeatureMeta(0x11, "dualConnection", "Dual Connection", "Stay connected to two Bluetooth devices simultaneously (e.g., laptop + phone)."),
        new FeatureMeta(0x1D, "bassWave", "BassWave Enhancement", "Dynamic low-frequency enhancement (-10 to +10 intensity)."),
        new FeatureMeta(0x0C, "personalAnc", "Personalized Noise Cancellation", "Apply your saved ear-canal acoustic ANC calibration."),
        new FeatureMeta(0x0B, "goldenSound", "Golden Sound", "Enable personalized hearing compensation profile."),
        new FeatureMeta(0x18, "hiRes", "Hi-Res Audio Mode", "Switches higher bitrate flag (standard Windows hosts typically use AAC/SBC).", true),
        new FeatureMeta(0x1B, "spatial", "3D Spatial Audio", "Hardware spatial flag (some models restrict spatial rendering to proprietary companion phones).", true)
    };

    public static readonly IReadOnlyDictionary<byte, string> GestureFuncNames = new Dictionary<byte, string>
    {
        [0x00] = "None",
        [0x01] = "Play / Pause",
        [0x03] = "Voice Assistant",
        [0x05] = "Previous Track",
        [0x06] = "Next Track",
        [0x08] = "Noise Control Cycle",
        [0x0B] = "Volume Up",
        [0x0C] = "Volume Down",
        [0x0D] = "Switch Device",
        [0x11] = "Game Mode",
        [0x1C] = "Decline Call",
        [0x1D] = "Answer / End Call"
    };

    public static readonly IReadOnlyList<GestureRowMeta> PrimaryGestures = new[]
    {
        new GestureRowMeta(1, "single", "Single Tap", new GestureActionMeta[]
        {
            new(0x00, "None"),
            new(0x01, "Play / Pause")
        }),
        new GestureRowMeta(2, "double", "Double Tap", new GestureActionMeta[]
        {
            new(0x00, "None"),
            new(0x01, "Play / Pause"),
            new(0x05, "Previous Track"),
            new(0x06, "Next Track"),
            new(0x03, "Voice Assistant"),
            new(0x11, "Game Mode")
        }),
        new GestureRowMeta(3, "triple", "Triple Tap", new GestureActionMeta[]
        {
            new(0x00, "None"),
            new(0x05, "Previous Track"),
            new(0x06, "Next Track"),
            new(0x03, "Voice Assistant"),
            new(0x11, "Game Mode")
        }),
        new GestureRowMeta(4, "hold", "Touch & Hold", new GestureActionMeta[]
        {
            new(0x08, "Noise Control Cycle")
        }),
        new GestureRowMeta(6, "extra_long", "Long Hold (3s)", new GestureActionMeta[]
        {
            new(0x00, "None"),
            new(0x0B, "Volume Up"),
            new(0x0C, "Volume Down")
        })
    };

    public static string? ResolveAncModeKey(uint mask)
    {
        if (mask == 0) return null;
        int bit = System.Numerics.BitOperations.TrailingZeroCount(mask);
        return AncBitToMode.TryGetValue(bit, out string? key) ? key : $"unknown_0x{mask:X}";
    }

    public static string DescribeWearState(int? st) => st switch
    {
        null => "Unknown",
        0 => "In Case (Closed)",
        1 or 5 => "Out of Case",
        3 or 7 => "In Ear",
        4 => "In Case",
        _ => $"State {st}"
    };
}

public sealed record PacketLogEntry(long Id, string Timestamp, string Dir, string Command, int Length, string Hex, string Summary);

public sealed class BudsSnapshot
{
    public bool Connected { get; set; }
    public bool Connecting { get; set; }
    public string StatusText { get; set; } = "Waiting for earbuds";
    public string? ErrorText { get; set; }
    public string DeviceName { get; set; } = "OneMinus + Buds";
    public string DeviceMac { get; set; } = "";
    public string? ProductId { get; set; }
    public string? Firmware { get; set; }
    public string? BitmapHex { get; set; }
    public List<string> SupportedCommands { get; set; } = new();

    public BatteryState? Battery { get; set; }
    public int? LastKnownCasePercent { get; set; }
    public WearState? Wear { get; set; }
    public string LeftWearLabel { get; set; } = "Unknown";
    public string RightWearLabel { get; set; } = "Unknown";
    public string CaseWearLabel { get; set; } = "Unknown";

    public string? AncMode { get; set; }
    public uint? AncHoldMask { get; set; }
    public List<string> AncHoldModes { get; set; } = new();
    public string? AncSmartLevel { get; set; }

    public int? ActiveEqId { get; set; }
    public List<CustomEqPreset> CustomEqs { get; set; } = new();
    public BassWaveState BassWave { get; set; } = new(-10, 10, 0);

    public Dictionary<string, bool> Features { get; set; } = new();
    public List<GestureBinding> Gestures { get; set; } = new();
    public List<PairedDeviceInfo> PairedDevices { get; set; } = new();
    public string? FitTestSummary { get; set; }
    public bool FindRingActive { get; set; }

    public List<PacketLogEntry> RecentPackets { get; set; } = new();
    public object ProfileMeta { get; set; } = BuildProfileMeta();

    private static object BuildProfileMeta() => new
    {
        modelName = "OneMinus + Buds",
        productId = DeviceProfile.DefaultProductId,
        ancOptions = DeviceProfile.AncOptions,
        holdCycleOptions = DeviceProfile.HoldCycleOptions,
        builtInEqPresets = DeviceProfile.BuiltInEqPresets,
        eqFreqs = DeviceProfile.DefaultCustomEqFreqs,
        customEqMin = -6,
        customEqMax = 6,
        customEqLimit = 3,
        features = DeviceProfile.Features.Select(f => new
        {
            id = $"0x{f.Id:X2}",
            idNum = f.Id,
            key = f.Key,
            title = f.Title,
            description = f.Description,
            experimental = f.Experimental
        }),
        primaryGestures = DeviceProfile.PrimaryGestures,
        gestureFuncNames = DeviceProfile.GestureFuncNames.ToDictionary(k => k.Key.ToString(), v => v.Value)
    };
}
