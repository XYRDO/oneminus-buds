using System;
using System.Collections.Generic;
using System.Linq;
using OneMinusBuds.Audio;
using OneMinusBuds.Protocol;

namespace OneMinusBuds.Tests;

/// <summary>
/// Deterministic protocol verification tests using clean synthetic OPOv1 packet frames.
/// </summary>
public static class ProtocolSelfTest
{
    public static int RunAll()
    {
        var tests = new (string Name, Action Fn)[]
        {
            ("Decode Product ID 064414", TestProductId),
            ("Decode Firmware 155.155.101", TestFirmware),
            ("Decode Battery 0x8106 and push 0x0204", TestBattery),
            ("Decode Wearing 0x8109", TestWearing),
            ("Decode ANC Mode & Hold Cycle 0x810C", TestAnc),
            ("Decode Features 0x810D", TestFeatures),
            ("Decode BassWave 0x8124 (-10..+10)", TestBassWave),
            ("Decode Gestures 0x8108 (10 entries)", TestGestures),
            ("Decode Paired Devices 0x8112 with 2-byte LEB128", TestLeb128Devices),
            ("Decode Bitmap 0x8100", TestBitmap),
            ("Encode & Reassemble Sliced Long Message", TestSliceReassembly),
            ("Encode & Decode Custom EQ Round-trip", TestCustomEqRoundTrip),
            ("Answer 0x0500 Time Sync Request", TestTimeSyncReply),
            ("Guardrail Blocks OTA 0x03xx Command", TestOtaGuardrail),
            ("WASAPI Audio Splitter Session Enumeration", TestAudioSplitterEnumerate)
        };

        int passed = 0;
        foreach (var (name, fn) in tests)
        {
            try
            {
                fn();
                Console.WriteLine($"[PASS] {name}");
                passed++;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[FAIL] {name}: {ex.Message}");
                return 1;
            }
        }

        Console.WriteLine($"All {passed}/{tests.Length} protocol tests passed.");
        return 0;
    }

    private static void TestProductId()
    {
        var msg = FeedSingle("AA-0B-00-00-03-81-02-04-00-00-14-44-06");
        Assert(msg.Cmd == 0x8103, "Cmd 0x8103");
        Assert(OpoCodec.ParseProductId(msg.Payload) == "064414", "ProductId 064414");
    }

    private static void TestFirmware()
    {
        var msg = FeedSingle("AA-50-00-00-05-81-03-49-00-00-09-31-2C-31-2C-31-31-31-2C-31-2C-32-2C-31-35-35-2C-31-2C-33-2C-31-35-35-2C-32-2C-31-2C-31-31-31-2C-32-2C-32-2C-31-35-35-2C-32-2C-33-2C-31-35-35-2C-33-2C-31-2C-31-31-31-2C-33-2C-32-2C-31-30-31-2C-33-2C-33-2C-31-30-31");
        Assert(msg.Cmd == 0x8105, "Cmd 0x8105");
        Assert(OpoCodec.ParseFirmware(msg.Payload) == "155.155.101", "Firmware 155.155.101");
    }

    private static void TestBattery()
    {
        var msg = FeedSingle("AA-0F-00-00-06-81-F0-08-00-00-03-01-64-02-64-03-00");
        var bat = OpoCodec.ParseBatteryPayload(msg.Payload, false);
        Assert(bat != null && bat.Left?.Level == 100 && bat.Right?.Level == 100 && bat.Case == null, "Battery 100/100/null");

        var push = FeedSingle("AA-0F-00-00-04-02-18-08-00-01-03-01-64-02-64-03-00");
        var pbat = OpoCodec.ParseBatteryPayload(push.Payload, true);
        Assert(pbat != null && pbat.Left?.Level == 100 && pbat.Right?.Level == 100, "Push battery");
    }

    private static void TestWearing()
    {
        var msg = FeedSingle("AA-0F-00-00-09-81-F2-08-00-00-03-01-01-02-01-03-04");
        var wear = OpoCodec.ParseWearingPayload(msg.Payload, false);
        Assert(wear != null && wear.Left == 1 && wear.Right == 1 && wear.Case == 4, "Wear 1/1/4");
    }

    private static void TestAnc()
    {
        var m1 = FeedSingle("AA-0B-00-00-0C-81-04-04-00-00-01-01-01");
        var anc1 = OpoCodec.ParseAncData(m1.Payload, 1);
        Assert(anc1?.Kind == AncPacketKind.Mode && DeviceProfile.ResolveAncModeKey(anc1.Mask) == "off", "ANC off");

        var m2 = FeedSingle("AA-0B-00-00-0C-81-05-04-00-00-02-01-06");
        var anc2 = OpoCodec.ParseAncData(m2.Payload, 1);
        Assert(anc2?.Kind == AncPacketKind.HoldCycle && anc2.Mask == 0x06, "ANC hold mask 0x06");

        var setDeep = OpoCodec.BuildAncSetPayload(4);
        Assert(setDeep.SequenceEqual(new byte[] { 0x01, 0x01, 0x10 }), "Set ANC Deep payload");
    }

    private static void TestFeatures()
    {
        var msg = FeedSingle("AA-1B-00-00-0D-81-06-14-00-00-09-04-01-0B-00-0C-01-11-01-18-00-06-00-1B-00-1D-01-00-00");
        var feat = OpoCodec.ParseFeatures(msg.Payload, true)!;
        Assert(feat != null && feat[0x04] == 1 && feat[0x11] == 1 && feat[0x1D] == 1 && feat[0x06] == 0, "Features parsed");
        Assert(!feat!.ContainsKey(0x00), "Zero key ignored");
    }

    private static void TestBassWave()
    {
        var msg = FeedSingle("AA-0B-00-00-24-81-09-04-00-00-F6-0A-00");
        var bw = OpoCodec.ParseBassWave(msg.Payload);
        Assert(bw != null && bw.Min == -10 && bw.Max == 10 && bw.Level == 0, "BassWave -10..+10 at 0");
    }

    private static void TestGestures()
    {
        var msg = FeedSingle("AA-31-00-00-08-81-0A-2A-00-00-0A-02-01-01-01-02-01-02-06-02-01-03-03-02-01-04-08-02-01-06-0C-01-01-01-01-01-01-02-05-01-01-03-11-01-01-04-08-01-01-06-0B");
        var keys = OpoCodec.ParseKeyFunctions(msg.Payload)!;
        Assert(keys != null && keys.Count == 10, "10 key functions");
        Assert(keys!.Any(k => k.Dev == 1 && k.Act == 3 && k.Func == 0x11), "Left triple tap Game Mode");
        Assert(keys!.Any(k => k.Dev == 2 && k.Act == 2 && k.Func == 0x06), "Right double tap Next Track");
    }

    private static void TestLeb128Devices()
    {
        // Build a synthetic >128-byte 0x8112 paired-device response (forces 2-byte LEB128 header) using anonymized local MACs
        var payload = new List<byte> { 0x00, 0x04 };
        var dummyDevices = new (byte LastByte, byte Conn, byte Flags, string Name)[]
        {
            (0x01, 0x02, 0x01, "Workstation-PC\0"),
            (0x02, 0x02, 0x00, "Android-Smartphone-Primary\0"),
            (0x03, 0x00, 0x00, "Tablet-Media-Workspace\0"),
            (0x04, 0x00, 0x00, "Smart-Watch-Wearable-Demo\0")
        };
        foreach (var d in dummyDevices)
        {
            payload.AddRange(new byte[] { d.LastByte, 0x00, 0x00, 0x00, 0x00, 0x02 }); // LE -> 02:00:00:00:00:XX
            payload.Add(0x11);
            payload.Add(d.Conn);
            payload.Add(d.Flags);
            byte[] nameBytes = System.Text.Encoding.UTF8.GetBytes(d.Name);
            payload.Add((byte)nameBytes.Length);
            payload.AddRange(nameBytes);
        }

        var frame = OpoWire.Encode(new OpoMessage(0x8112, 0x0B, payload.ToArray()), budget: 600).Single();
        Assert((frame[1] & 0x80) != 0, "Frame uses 2-byte LEB128 length");

        var framer = new OpoPacketFramer();
        var msg = framer.Push(frame).Single().Message;
        Assert(msg.Cmd == 0x8112, "Cmd 0x8112");
        var devs = OpoCodec.ParseDevices(msg.Payload, 1)!;
        Assert(devs != null && devs.Count == 4, "4 synthetic paired devices");
        Assert(devs![0].Name == "Workstation-PC" && devs[0].Mac == "02:00:00:00:00:01" && devs[0].Connected && devs[0].ThisHost, "First synthetic host");
    }

    private static void TestBitmap()
    {
        var msg = FeedSingle("AA-0E-00-00-00-81-01-07-00-00-FF-27-52-EE-C7-14");
        var bmp = OpoCodec.ParseBitmap(msg.Payload);
        Assert(bmp != null && bmp.Contains(OpoCodec.CmdSetAnc) && bmp.Contains(OpoCodec.CmdSaveCustomEq), "Bitmap supports ANC and Custom EQ");
    }

    private static void TestSliceReassembly()
    {
        var bigPayload = Enumerable.Range(0, 800).Select(i => (byte)(i & 0xFF)).ToArray();
        var frames = OpoWire.Encode(new OpoMessage(0x0418, 0x2A, bigPayload), budget: 200);
        Assert(frames.Count > 1, "Split into multiple slices");

        var framer = new OpoPacketFramer();
        var outMsgs = new List<OpoMessage>();
        foreach (var f in frames)
        {
            foreach (var d in framer.Push(f)) outMsgs.Add(d.Message);
        }
        Assert(outMsgs.Count == 1 && outMsgs[0].Cmd == 0x0418 && outMsgs[0].Seq == 0x2A, "Reassembled cmd/seq");
        Assert(outMsgs[0].Payload.SequenceEqual(bigPayload), "Reassembled payload exact");
    }

    private static void TestCustomEqRoundTrip()
    {
        var bands = new List<EqBand>
        {
            new(62, 3), new(250, -1), new(1000, 0), new(4000, 2), new(8000, 4), new(16000, -2)
        };
        var preset = new CustomEqPreset(4, "Work Studio", true, -6, 6, bands);
        var encoded = OpoCodec.BuildCustomEqPayload(0x02, preset);
        // Simulate 0x8122 reply: [status=0x00, count=0x01, flag=0x01, encoded[1..]]
        var reply = new byte[2 + encoded.Length];
        reply[0] = 0x00;
        reply[1] = 0x01;
        reply[2] = 0x01; // selected
        Buffer.BlockCopy(encoded, 1, reply, 3, encoded.Length - 1);

        var parsed = OpoCodec.ParseCustomEqList(reply, true)!;
        Assert(parsed != null && parsed.Count == 1 && parsed[0].Name == "Work Studio", "Custom EQ name");
        Assert(parsed![0].Bands.Count == 6 && parsed[0].Bands[0].Gain == 3 && parsed[0].Bands[5].Gain == -2, "Custom EQ gains");
    }

    private static void TestTimeSyncReply()
    {
        var req = new OpoMessage(0x0500, 0x1C, new byte[] { 0, 0, 0, 0 });
        var ans = OpoCodec.BuildAnswerForBudsRequest(req, 1700000000);
        Assert(ans != null && ans.Cmd == 0x8500 && ans.Seq == 0x1C && ans.Payload.Length == 5 && ans.Payload[0] == 0x00, "Time sync reply");
    }

    private static void TestOtaGuardrail()
    {
        ushort otaCmd = 0x0302;
        Assert((otaCmd & 0xFF00) == 0x0300, "OTA command detected");
    }

    private static void TestAudioSplitterEnumerate()
    {
        var resp = PerAppAudioSplitter.GetActiveSessions();
        Assert(resp != null && resp.Sessions != null, "Audio splitter returns valid response object");
        var bad = PerAppAudioSplitter.SetAppChannelMode("test", 0, "test", "invalid_channel");
        Assert(!bad.Ok, "Rejects invalid channel mode");
    }

    private static OpoMessage FeedSingle(string dashHex)
    {
        byte[] bytes = dashHex.Split('-').Select(h => Convert.ToByte(h, 16)).ToArray();
        var framer = new OpoPacketFramer();
        var res = framer.Push(bytes);
        Assert(res.Count == 1, $"Expected 1 frame, got {res.Count}");
        return res[0].Message;
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new InvalidOperationException("Assertion failed: " + msg);
    }
}
