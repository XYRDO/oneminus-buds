using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace OneMinusBuds.Protocol;

/// <summary>
/// Pure protocol constants, packet builders, and payload parsers for OPOv1 RFCOMM earbuds.
/// </summary>
public static class OpoCodec
{
    public static readonly Guid SppUuidPrimary = Guid.Parse("00001107-D102-11E1-9B23-00025B00A5A5");
    public static readonly Guid SppUuidFallback = Guid.Parse("0000079A-D102-11E1-9B23-00025B00A5A5");
    public static readonly Guid SppUuidPlain = Guid.Parse("00001101-0000-1000-8000-00805F9B34FB");

    // Queries
    public const ushort CmdHandshake = 0x0100;
    public const ushort CmdQueryProductId = 0x0103;
    public const ushort CmdQueryFirmware = 0x0105;
    public const ushort CmdQueryBattery = 0x0106;
    public const ushort CmdQueryKeyFunction = 0x0108;
    public const ushort CmdQueryWearing = 0x0109;
    public const ushort CmdQueryAnc = 0x010C;
    public const ushort CmdQueryStatus = 0x010D;
    public const ushort CmdQueryEq = 0x010F;
    public const ushort CmdQueryDevices = 0x0112;
    public const ushort CmdQueryCodec = 0x0114;
    public const ushort CmdQueryPersonalNoise = 0x011A;
    public const ushort CmdQueryEqAll = 0x0122;
    public const ushort CmdQueryCodecList = 0x0123;
    public const ushort CmdQueryBassWave = 0x0124;
    public const ushort CmdQuerySpatialType = 0x012A;
    public const ushort CmdQueryGameSound = 0x012B;
    public const ushort CmdQueryAlertVolume = 0x0130;
    public const ushort CmdQueryPreferred = 0x0132;
    public const ushort CmdQueryTapLevel = 0x0133;

    // Events & registrations
    public const ushort CmdQueryBroadcast = 0x0200;
    public const ushort CmdRegisterOne = 0x0201;
    public const ushort CmdActiveReport = 0x0204;
    public const ushort CmdRegisterNotify = 0x0205;

    // Writes
    public const ushort CmdFindBuds = 0x0400;
    public const ushort CmdSetKeyFunction = 0x0401;
    public const ushort CmdSetFeature = 0x0403;
    public const ushort CmdSetAnc = 0x0404;
    public const ushort CmdFitTest = 0x0405;
    public const ushort CmdSetEq = 0x0406;
    public const ushort CmdPersonalNoise = 0x0412;
    public const ushort CmdDualFollowup = 0x0413;
    public const ushort CmdSaveCustomEq = 0x0418;
    public const ushort CmdSetBassWave = 0x041B;
    public const ushort CmdSetSpatialType = 0x0422;
    public const ushort CmdSetAlertVolume = 0x0427;
    public const ushort CmdMultiConnect = 0x0429;
    public const ushort CmdSetTapLevel = 0x042D;

    // Buds-originated requests / pushes
    public const ushort ReqTime = 0x0500;
    public const ushort PushFeature = 0x0503;
    public const ushort PushEq = 0x0504;
    public const ushort PushCustomEq = 0x0506;
    public const ushort ReqAppList = 0x050C;
    public const ushort PushSpatial = 0x0510;
    public const ushort ReqCapabilities = 0x051C;
    public const ushort ReqSpatialMode = 0x051D;

    // Fixed sequences for battery and wear
    public const byte SeqBattery = 0xF0;
    public const byte SeqWearing = 0xF2;

    // 0x0204 push subtypes
    public const byte EvtBattery = 0x01;
    public const byte EvtWearing = 0x02;
    public const byte EvtAnc = 0x03;
    public const byte EvtFitTest = 0x04;
    public const byte EvtGameMode = 0x05;
    public const byte EvtDevices = 0x06;
    public const byte EvtPersonalNoise = 0x0B;
    public const byte EvtPublic = 0x0F;
    public const byte EvtGesture = 0xF1;

    private static readonly ushort[][] BitmapBits =
    {
        new ushort[] { 0x0105 },
        new ushort[] { 0x0106 },
        new ushort[] { 0x0107 },
        new ushort[] { 0x0108, 0x0401, 0x0416 },
        new ushort[] { 0x0109 },
        new ushort[] { 0x0400 },
        new ushort[] { 0x0402 },
        new ushort[] { 0x0403 },
        new ushort[] { 0x010C, 0x0404 },
        new ushort[] { 0x0405 },
        new ushort[] { 0x0406, 0x010F },
        new ushort[] { 0x0407 },
        Array.Empty<ushort>(),
        new ushort[] { 0x0408 },
        new ushort[] { 0x0409 },
        Array.Empty<ushort>(),
        Array.Empty<ushort>(),
        new ushort[] { 0x0114 },
        Array.Empty<ushort>(),
        new ushort[] { 0x040E, 0x040D, 0x0115, 0x0116 },
        new ushort[] { 0x040F },
        new ushort[] { 0x0410, 0x0119 },
        new ushort[] { 0x0205 },
        new ushort[] { 0x0F00 },
        Array.Empty<ushort>(),
        new ushort[] { 0x0118, 0x0411 },
        new ushort[] { 0x011A, 0x0412 },
        new ushort[] { 0x011C, 0x0413 },
        Array.Empty<ushort>(),
        new ushort[] { 0x0112, 0x040B },
        new ushort[] { 0x011E, 0x011F, 0x0415 },
        new ushort[] { 0x040D },
        Array.Empty<ushort>(),
        new ushort[] { 0x0121, 0x0417 },
        new ushort[] { 0x0122, 0x0418 },
        new ushort[] { 0x0419 },
        new ushort[] { 0x011D, 0x0414 },
        new ushort[] { 0x0123, 0x041A },
        new ushort[] { 0x0124, 0x041B },
        new ushort[] { 0x0125, 0x041C, 0x0127, 0x041D, 0x041F },
        new ushort[] { 0x0421, 0x0023, 0x0024, 0x0022, 0x0126, 0x0129 },
        new ushort[] { 0xEF01 },
        new ushort[] { 0xEF02 },
        new ushort[] { 0xEF03, 0x041E },
        new ushort[] { 0x0420 },
        new ushort[] { 0x001C },
        Array.Empty<ushort>(),
        new ushort[] { 0x0422, 0x012A },
        new ushort[] { 0xEF04 },
        new ushort[] { 0x0423, 0x012B },
        Array.Empty<ushort>(),
        new ushort[] { 0x0424 },
        new ushort[] { 0xEF06 },
        Array.Empty<ushort>(),
        new ushort[] { 0x012C },
        new ushort[] { 0x0425, 0x012E, 0x0426 },
        new ushort[] { 0x012F },
        new ushort[] { 0x0427, 0x0130 },
        new ushort[] { 0x0131, 0x0428 },
        new ushort[] { 0x0429, 0x0132 },
        new ushort[] { 0x0014 },
        new ushort[] { 0x042D, 0x0133 },
        new ushort[] { 0x042E },
        new ushort[] { 0xEF07 },
        new ushort[] { 0xEF08, 0x0136, 0x0433 },
        new ushort[] { 0xEF09 },
        new ushort[] { 0x0431, 0x0134 },
        new ushort[] { 0x0432, 0x0135, 0x0435 },
        new ushort[] { 0x0117 }
    };

    private static readonly ushort[] AlwaysSupportedCommands =
    {
        0x0100, 0x0101, 0x0102, 0x0103, 0x0104, 0x0106, 0x010B, 0x010D, 0x0F00, 0x0F03, 0x0F04
    };

    public static HashSet<ushort>? ParseBitmap(byte[] payload)
    {
        if (payload.Length < 2 || payload[0] != 0x00) return null;
        var set = new HashSet<ushort>(AlwaysSupportedCommands);
        for (int bit = 0; bit < BitmapBits.Length; bit++)
        {
            int idx = 1 + bit / 8;
            if (idx < payload.Length && ((payload[idx] >> (bit % 8)) & 1) == 1)
            {
                foreach (ushort cmd in BitmapBits[bit]) set.Add(cmd);
            }
        }
        return set;
    }

    public static string? ParseProductId(byte[] payload)
    {
        if (payload.Length < 4 || payload[0] != 0x00) return null;
        int id = payload[1] | (payload[2] << 8) | (payload[3] << 16);
        int folded = id switch
        {
            >= 0x100100 and <= 0x100102 => 0x060414,
            >= 0x100200 and <= 0x100202 => 0x060814,
            >= 0x108100 and <= 0x108102 => 0x068414,
            >= 0x108200 and <= 0x108202 => 0x068814,
            _ => id
        };
        return folded.ToString("X6");
    }

    public static string? ParseFirmware(byte[] payload)
    {
        if (payload.Length < 2 || payload[0] != 0x00) return null;
        string raw = Encoding.UTF8.GetString(payload, 2, payload.Length - 2);
        var parts = raw.Split(',', StringSplitOptions.TrimEntries);
        var versions = new List<string>();
        for (int i = 0; i + 2 < parts.Length; i += 3)
        {
            if (int.TryParse(parts[i + 1], out int vType) && vType == 2)
                versions.Add(parts[i + 2]);
        }
        return versions.Count > 0 ? string.Join(".", versions) : raw;
    }

    public static BatteryState? ParseBatteryPayload(byte[] payload, bool isActivePush)
    {
        if (payload.Length < 2) return null;
        if (isActivePush)
        {
            if (payload[0] != EvtBattery) return null;
        }
        else if (payload[0] != 0x00)
        {
            return null;
        }

        int count = payload[1];
        if (count == 0 || payload.Length < 2 + count * 2) return null;

        BatteryCell? left = null, right = null, caseCell = null;
        for (int i = 0; i < count; i++)
        {
            int part = payload[2 + i * 2];
            byte raw = payload[3 + i * 2];
            int level = raw & 0x7F;
            bool charging = (raw & 0x80) != 0;
            var cell = level == 0 ? null : new BatteryCell(level, charging);
            switch (part)
            {
                case 1: left = cell; break;
                case 2: right = cell; break;
                case 3: caseCell = cell; break;
            }
        }
        return new BatteryState(left, right, caseCell);
    }

    public static WearState? ParseWearingPayload(byte[] payload, bool isActivePush)
    {
        if (isActivePush)
        {
            if (payload.Length < 2 || payload[0] != EvtWearing) return null;
            return TryParseWearPairs(payload, 1);
        }
        return TryParseWearPairs(payload, 0) ?? TryParseWearPairs(payload, 1);
    }

    private static WearState? TryParseWearPairs(byte[] payload, int offset)
    {
        if (payload.Length < offset + 3) return null;
        int count = payload[offset];
        if (count <= 0 || count > 8 || payload.Length < offset + 1 + count * 2) return null;

        int? left = null, right = null, box = null;
        for (int i = 0; i < count; i++)
        {
            int comp = payload[offset + 1 + i * 2];
            int raw = payload[offset + 2 + i * 2];
            if (comp is < 1 or > 3 || raw > 15) return null;
            int st = raw & 0x07;
            switch (comp)
            {
                case 1: left = st; break;
                case 2: right = st; break;
                case 3: box = st; break;
            }
        }
        if (left == null && right == null && box == null) return null;
        return new WearState(left, right, box);
    }

    public static AncPacketInfo? ParseAncData(byte[] payload, int offset)
    {
        int n = payload.Length - offset;
        if (n < 3) return null;
        byte b0 = payload[offset], b1 = payload[offset + 1];
        uint val = ReadLeN(payload, offset + 2);
        if (b0 == 0x01 && b1 == 0x01) return new AncPacketInfo(AncPacketKind.Mode, 0, val);
        if (b0 == 0x02) return new AncPacketInfo(AncPacketKind.HoldCycle, b1, val);
        if (b0 == 0x04 && b1 == 0x01) return new AncPacketInfo(AncPacketKind.SmartLevel, 0, val);
        return null;
    }

    public static Dictionary<byte, byte>? ParseFeatures(byte[] payload, bool hasStatusByte)
    {
        int start = hasStatusByte ? 1 : 0;
        if (hasStatusByte && (payload.Length == 0 || payload[0] != 0x00)) return null;
        if (payload.Length <= start) return null;
        int count = payload[start];
        var dict = new Dictionary<byte, byte>();
        for (int i = 0; i < count; i++)
        {
            int o = start + 1 + i * 2;
            if (o + 1 >= payload.Length) break;
            byte id = payload[o];
            byte val = payload[o + 1];
            if (id != 0x00) dict[id] = val;
        }
        return dict;
    }

    public static List<CustomEqPreset>? ParseCustomEqList(byte[] payload, bool hasStatusByte)
    {
        int o = 0;
        if (hasStatusByte)
        {
            if (payload.Length < 2 || payload[0] != 0x00) return null;
            o = 1;
        }
        if (o >= payload.Length) return null;
        int count = payload[o++];
        var list = new List<CustomEqPreset>(count);
        for (int i = 0; i < count; i++)
        {
            if (o + 5 > payload.Length) return null;
            bool selected = payload[o] == 0x01;
            sbyte minDb = unchecked((sbyte)payload[o + 1]);
            sbyte maxDb = unchecked((sbyte)payload[o + 2]);
            byte id = payload[o + 3];
            int nameLen = payload[o + 4];
            o += 5;
            if (o + nameLen + 1 > payload.Length) return null;
            string name = Encoding.UTF8.GetString(payload, o, nameLen);
            o += nameLen;
            int bandCount = payload[o++];
            if (o + bandCount * 3 > payload.Length) return null;
            var bands = new List<EqBand>(bandCount);
            for (int b = 0; b < bandCount; b++)
            {
                int freq = payload[o] | (payload[o + 1] << 8);
                int gain = unchecked((sbyte)payload[o + 2]);
                bands.Add(new EqBand(freq, gain));
                o += 3;
            }
            list.Add(new CustomEqPreset(id, name, selected, minDb, maxDb, bands));
        }
        return list;
    }

    public static BassWaveState? ParseBassWave(byte[] payload)
    {
        if (payload.Length < 4 || payload[0] != 0x00) return null;
        sbyte min = unchecked((sbyte)payload[1]);
        sbyte max = unchecked((sbyte)payload[2]);
        sbyte level = unchecked((sbyte)payload[3]);
        return new BassWaveState(min, max, level);
    }

    public static List<GestureBinding>? ParseKeyFunctions(byte[] payload)
    {
        if (payload.Length < 2 || payload[0] != 0x00) return null;
        int count = payload[1];
        var list = new List<GestureBinding>();
        int o = 2;
        for (int i = 0; i < count && o + 4 <= payload.Length; i++, o += 4)
        {
            list.Add(new GestureBinding(payload[o], payload[o + 1], payload[o + 2], payload[o + 3]));
        }
        return list;
    }

    public static List<PairedDeviceInfo>? ParseDevices(byte[] payload, int offset)
    {
        if (offset >= payload.Length) return null;
        int count = payload[offset];
        int i = offset + 1;
        var list = new List<PairedDeviceInfo>(count);
        for (int idx = 0; idx < count; idx++)
        {
            if (i + 10 > payload.Length) return null;
            var mac = new byte[6];
            for (int b = 0; b < 6; b++) mac[b] = payload[i + (5 - b)];
            string macStr = string.Join(":", mac.Select(x => x.ToString("X2")));
            bool connected = payload[i + 7] == 0x02;
            byte flags = payload[i + 8];
            int nameLen = payload[i + 9];
            if (i + 10 + nameLen > payload.Length) return null;
            string name = Encoding.UTF8.GetString(payload, i + 10, nameLen).TrimEnd('\0');
            list.Add(new PairedDeviceInfo(macStr, name, connected, (flags & 0x01) != 0, (flags & 0x02) != 0, (flags & 0x04) != 0, flags));
            i += 10 + nameLen;
        }
        return list;
    }

    // Builders
    public static byte[] BuildAncSetPayload(int bit)
    {
        var arr = new byte[2 + bit / 8 + 1];
        arr[0] = 0x01;
        arr[1] = 0x01;
        arr[2 + bit / 8] = (byte)(1 << (bit % 8));
        return arr;
    }

    public static byte[] BuildHoldCyclePayload(uint mask, byte kind = 0x01)
    {
        int len = 4;
        while (len > 1 && ((mask >> ((len - 1) * 8)) & 0xFF) == 0) len--;
        var arr = new byte[2 + len];
        arr[0] = 0x02;
        arr[1] = kind;
        for (int i = 0; i < len; i++) arr[2 + i] = (byte)((mask >> (i * 8)) & 0xFF);
        return arr;
    }

    public static byte[] BuildCustomEqPayload(byte action, CustomEqPreset preset)
    {
        byte[] nameBytes = Encoding.UTF8.GetBytes(preset.Name ?? "Custom");
        var list = new List<byte>
        {
            action,
            unchecked((byte)preset.MinDb),
            unchecked((byte)preset.MaxDb),
            preset.Id,
            (byte)Math.Min(nameBytes.Length, 32)
        };
        for (int i = 0; i < Math.Min(nameBytes.Length, 32); i++) list.Add(nameBytes[i]);
        list.Add((byte)preset.Bands.Count);
        foreach (var b in preset.Bands)
        {
            list.Add((byte)(b.Freq & 0xFF));
            list.Add((byte)((b.Freq >> 8) & 0xFF));
            int g = Math.Clamp(b.Gain, preset.MinDb, preset.MaxDb);
            list.Add(unchecked((byte)g));
        }
        return list.ToArray();
    }

    public static byte[] BuildKeyFunctionPayload(IReadOnlyList<GestureBinding> entries)
    {
        var arr = new byte[1 + entries.Count * 4];
        arr[0] = (byte)entries.Count;
        for (int i = 0; i < entries.Count; i++)
        {
            int o = 1 + i * 4;
            arr[o] = entries[i].Dev;
            arr[o + 1] = entries[i].Button;
            arr[o + 2] = entries[i].Act;
            arr[o + 3] = entries[i].Func;
        }
        return arr;
    }

    public static OpoMessage? BuildAnswerForBudsRequest(OpoMessage msg, long unixSeconds)
    {
        if ((msg.Cmd & 0x8000) != 0) return null;
        byte[]? body = msg.Cmd switch
        {
            ReqTime => new byte[]
            {
                0x00,
                (byte)(unixSeconds & 0xFF),
                (byte)((unixSeconds >> 8) & 0xFF),
                (byte)((unixSeconds >> 16) & 0xFF),
                (byte)((unixSeconds >> 24) & 0xFF)
            },
            ReqAppList => new byte[] { 0x00, 0x01, 0x00 },
            ReqCapabilities => new byte[] { 0x00, 0x00, 0x00 },
            ReqSpatialMode => new byte[] { 0x01 },
            CmdActiveReport when msg.Payload.Length > 0 && msg.Payload[0] == 0xF2 => new byte[] { 0x00, 0xF2 },
            _ => IsKnownGroup((ushort)(msg.Cmd >> 8)) ? null : new byte[] { 0x01 }
        };
        return body == null ? null : new OpoMessage((ushort)(msg.Cmd | 0x8000), msg.Seq, body);
    }

    private static bool IsKnownGroup(ushort hi) => hi is 0x01 or 0x02 or 0x03 or 0x04 or 0x05 or 0x0F;

    private static uint ReadLeN(byte[] data, int from)
    {
        uint val = 0;
        int end = Math.Min(data.Length, from + 4);
        for (int i = end - 1; i >= from; i--) val = (val << 8) | data[i];
        return val;
    }

    public static string DescribeCommand(ushort cmd) => cmd switch
    {
        0x0100 or 0x8100 => "Handshake / Bitmap",
        0x0103 or 0x8103 => "Product ID",
        0x0105 or 0x8105 => "Firmware Version",
        0x0106 or 0x8106 => "Battery Query",
        0x0108 or 0x8108 => "Key Functions Read",
        0x0109 or 0x8109 => "Wearing / Case Status",
        0x010C or 0x810C => "ANC Mode / Hold Cycle",
        0x010D or 0x810D => "Feature Switches",
        0x010F or 0x810F => "Active EQ Preset",
        0x0112 or 0x8112 => "Paired Devices",
        0x011A or 0x811A => "Personalized ANC Stored",
        0x0122 or 0x8122 => "Custom EQ List",
        0x0124 or 0x8124 => "BassWave Level",
        0x0200 or 0x8200 => "Broadcast Event Codes",
        0x0204 => "Buds Push Event",
        0x0205 or 0x8205 => "Subscribe Notifications",
        0x0400 or 0x8400 => "Find My Earbuds",
        0x0401 or 0x8401 => "Set Key Functions",
        0x0403 or 0x8403 => "Set Feature Switch",
        0x0404 or 0x8404 => "Set ANC / Hold Cycle",
        0x0405 or 0x8405 => "Earbud Fit Test",
        0x0406 or 0x8406 => "Select Built-in EQ",
        0x0412 or 0x8412 => "Personalized ANC Action",
        0x0413 or 0x8413 => "Dual Connection Follow-up",
        0x0418 or 0x8418 => "Save/Create/Delete Custom EQ",
        0x041B or 0x841B => "Set BassWave Level",
        0x0429 or 0x8429 => "Dual Device Action",
        0x0500 or 0x8500 => "Time Sync",
        0x0503 => "Feature Switch Push",
        0x0504 => "EQ Preset Push",
        0x0506 => "Custom EQ List Push",
        0x051C => "Capabilities Request",
        0x051D => "Spatial Mode Request",
        _ => $"0x{cmd:X4}"
    };
}

public enum AncPacketKind { Mode, HoldCycle, SmartLevel }

public sealed record AncPacketInfo(AncPacketKind Kind, byte Arg, uint Mask);
public sealed record BatteryCell(int Level, bool Charging);
public sealed record BatteryState(BatteryCell? Left, BatteryCell? Right, BatteryCell? Case);
public sealed record WearState(int? Left, int? Right, int? Case);
public sealed record EqBand(int Freq, int Gain);
public sealed record CustomEqPreset(byte Id, string Name, bool Selected, int MinDb, int MaxDb, List<EqBand> Bands);
public sealed record BassWaveState(int Min, int Max, int Level);
public sealed record GestureBinding(byte Dev, byte Button, byte Act, byte Func);
public sealed record PairedDeviceInfo(string Mac, string Name, bool Connected, bool ThisHost, bool PrimaryAudio, bool Playing, byte RawFlags);
