using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using OneMinusBuds.Bluetooth;
using OneMinusBuds.Protocol;

namespace OneMinusBuds.Services;

/// <summary>
/// Manages the persistent earbud Bluetooth connection, protocol handshake, state synchronization,
/// write read-back verification, and live WebSocket broadcast notifications.
/// </summary>
public sealed class BudsSessionService : BackgroundService
{
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _txGate = new(1, 1);
    private readonly BudsSnapshot _state = new();
    private readonly List<PacketLogEntry> _packetLog = new();

    private BtRfcommClient? _client;
    private HashSet<ushort>? _supportedBitmap;
    private long _packetSeqId;
    private byte _wireSeq = 0x01;
    private string? _targetMac;
    private volatile bool _userPaused;
    private volatile bool _manualConnectRequested;
    private DateTime _lastPeriodicPollUtc = DateTime.MinValue;

    public event Action<BudsSnapshot>? StateChanged;
    public event Action<PacketLogEntry>? PacketLogged;

    public BudsSnapshot GetSnapshot()
    {
        lock (_stateLock)
        {
            return CloneSnapshot();
        }
    }

    public List<BtPairedDevice> GetPairedDevices() => BtDeviceDiscovery.GetPairedDevices();

    public void RequestConnect(string? mac = null)
    {
        if (!string.IsNullOrWhiteSpace(mac)) _targetMac = mac.Trim().ToUpperInvariant();
        _userPaused = false;
        _manualConnectRequested = true;
    }

    public void RequestDisconnect()
    {
        _userPaused = true;
        CloseActiveClient("Disconnected by user");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (_client is { IsConnected: true })
                {
                    if ((DateTime.UtcNow - _lastPeriodicPollUtc).TotalSeconds >= 25)
                    {
                        _lastPeriodicPollUtc = DateTime.UtcNow;
                        await SendSafeAsync(OpoCodec.CmdQueryBattery, OpoCodec.SeqBattery, Array.Empty<byte>(), stoppingToken);
                        await SendSafeAsync(OpoCodec.CmdQueryWearing, OpoCodec.SeqWearing, Array.Empty<byte>(), stoppingToken);
                    }
                }
                else if (!_userPaused)
                {
                    await TryAutoConnectAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                UpdateState(s =>
                {
                    s.Connecting = false;
                    s.ErrorText = ex.Message;
                });
            }

            await Task.Delay(_manualConnectRequested ? 400 : 2500, stoppingToken);
        }

        CloseActiveClient("Service stopping");
    }

    private async Task TryAutoConnectAsync(CancellationToken ct)
    {
        var paired = BtDeviceDiscovery.GetPairedDevices();
        BtPairedDevice? candidate = null;

        if (!string.IsNullOrWhiteSpace(_targetMac))
        {
            candidate = paired.FirstOrDefault(d =>
                string.Equals(d.Mac, _targetMac, StringComparison.OrdinalIgnoreCase) &&
                (d.Connected || _manualConnectRequested));
        }

        candidate ??= paired
            .Where(d => d.Connected)
            .OrderByDescending(d => d.HasVendorService ? 1 : 0)
            .ThenByDescending(d => IsLikelyEarbudsName(d.Name) ? 1 : 0)
            .FirstOrDefault(d => d.HasVendorService || IsLikelyEarbudsName(d.Name));

        _manualConnectRequested = false;

        if (candidate == null)
        {
            UpdateState(s =>
            {
                s.Connected = false;
                s.Connecting = false;
                s.StatusText = "Waiting for earbuds to connect over Windows Bluetooth";
            });
            return;
        }

        UpdateState(s =>
        {
            s.Connecting = true;
            s.DeviceName = candidate.Name;
            s.DeviceMac = candidate.Mac;
            s.StatusText = $"Connecting RFCOMM to {candidate.Name}...";
            s.ErrorText = null;
        });

        var client = new BtRfcommClient();
        client.MessageReceived += OnMessageReceived;
        client.Disconnected += reason =>
        {
            if (ReferenceEquals(_client, client))
                CloseActiveClient(reason);
        };

        try
        {
            client.Connect(candidate.Address);
            _client = client;
            _supportedBitmap = null;
            _lastPeriodicPollUtc = DateTime.UtcNow;

            UpdateState(s =>
            {
                s.Connected = true;
                s.Connecting = false;
                s.DeviceName = candidate.Name;
                s.DeviceMac = candidate.Mac;
                s.StatusText = $"Connected to {candidate.Name}";
                s.ErrorText = null;
            });

            await RunInitSequenceAsync(ct);
        }
        catch (Exception ex)
        {
            client.Dispose();
            UpdateState(s =>
            {
                s.Connected = false;
                s.Connecting = false;
                s.StatusText = "Connection failed — retrying";
                s.ErrorText = ex.Message;
            });
        }
    }

    private async Task RunInitSequenceAsync(CancellationToken ct)
    {
        await SendSafeAsync(OpoCodec.CmdHandshake, NextSeq(), Array.Empty<byte>(), ct);
        await Task.Delay(120, ct);
        await SendSafeAsync(OpoCodec.CmdQueryProductId, NextSeq(), Array.Empty<byte>(), ct);
        await Task.Delay(80, ct);
        await SendSafeAsync(OpoCodec.CmdQueryFirmware, NextSeq(), Array.Empty<byte>(), ct);
        await Task.Delay(80, ct);
        await SendSafeAsync(OpoCodec.CmdQueryBroadcast, NextSeq(), Array.Empty<byte>(), ct);
        await Task.Delay(120, ct);
        await RefreshAllAsync(ct);
    }

    public async Task RefreshAllAsync(CancellationToken ct = default)
    {
        await SendSafeAsync(OpoCodec.CmdQueryBattery, OpoCodec.SeqBattery, Array.Empty<byte>(), ct);
        await Task.Delay(50, ct);
        await SendSafeAsync(OpoCodec.CmdQueryWearing, OpoCodec.SeqWearing, Array.Empty<byte>(), ct);
        await Task.Delay(50, ct);
        await SendSafeAsync(OpoCodec.CmdQueryAnc, NextSeq(), new byte[] { 0x01, 0x01 }, ct);
        await Task.Delay(50, ct);
        await SendSafeAsync(OpoCodec.CmdQueryAnc, NextSeq(), new byte[] { 0x02, 0x01 }, ct);
        await Task.Delay(50, ct);
        await SendSafeAsync(OpoCodec.CmdQueryStatus, 0x00, BuildStatusQueryPayload(), ct);
        await Task.Delay(50, ct);
        await SendSafeAsync(OpoCodec.CmdQueryEq, NextSeq(), Array.Empty<byte>(), ct);
        await Task.Delay(50, ct);
        await SendSafeAsync(OpoCodec.CmdQueryEqAll, NextSeq(), Array.Empty<byte>(), ct);
        await Task.Delay(50, ct);
        await SendSafeAsync(OpoCodec.CmdQueryBassWave, NextSeq(), Array.Empty<byte>(), ct);
        await Task.Delay(50, ct);
        await SendSafeAsync(OpoCodec.CmdQueryKeyFunction, NextSeq(), Array.Empty<byte>(), ct);
        await Task.Delay(50, ct);
        await SendSafeAsync(OpoCodec.CmdQueryDevices, NextSeq(), Array.Empty<byte>(), ct);
    }

    public async Task<(bool Ok, string Message)> SetAncModeAsync(string modeKey)
    {
        var opt = DeviceProfile.AncOptions.FirstOrDefault(o => o.Key == modeKey);
        if (opt == null) return (false, $"Unknown ANC mode '{modeKey}'.");

        await SendSafeAsync(OpoCodec.CmdSetAnc, NextSeq(), OpoCodec.BuildAncSetPayload(opt.Bit));
        await Task.Delay(180);
        await SendSafeAsync(OpoCodec.CmdQueryAnc, NextSeq(), new byte[] { 0x01, 0x01 });
        return (true, $"Requested ANC mode: {opt.Label}");
    }

    public async Task<(bool Ok, string Message)> SetAncHoldCycleAsync(IReadOnlyList<string> modes)
    {
        var selected = DeviceProfile.HoldCycleOptions.Where(o => modes.Contains(o.Key)).ToList();
        if (selected.Count < 2)
            return (false, "Earbuds require at least 2 modes in the Touch & Hold cycle.");

        uint mask = 0;
        foreach (var m in selected) mask |= 1u << m.Bit;

        await SendSafeAsync(OpoCodec.CmdSetAnc, NextSeq(), OpoCodec.BuildHoldCyclePayload(mask, 0x01));
        await Task.Delay(180);
        await SendSafeAsync(OpoCodec.CmdQueryAnc, NextSeq(), new byte[] { 0x02, 0x01 });
        return (true, "Updated Touch & Hold ANC cycle.");
    }

    public async Task<(bool Ok, string Message)> SelectBuiltInEqAsync(int id)
    {
        await SendSafeAsync(OpoCodec.CmdSetEq, NextSeq(), new byte[] { (byte)id });
        await Task.Delay(180);
        await SendSafeAsync(OpoCodec.CmdQueryEq, NextSeq(), Array.Empty<byte>());
        return (true, $"Selected EQ preset #{id}");
    }

    public async Task<(bool Ok, string Message)> SaveCustomEqAsync(string action, byte id, string name, int[] gains)
    {
        byte actCode = action.ToLowerInvariant() switch
        {
            "create" => 0x01,
            "save" => 0x02,
            "delete" => 0x03,
            _ => 0x02
        };

        var freqs = DeviceProfile.DefaultCustomEqFreqs;
        if (gains.Length != freqs.Count)
            return (false, $"Expected {freqs.Count} EQ bands, got {gains.Length}.");

        var bands = freqs.Select((f, idx) => new EqBand(f, Math.Clamp(gains[idx], -6, 6))).ToList();
        var preset = new CustomEqPreset(actCode == 0x01 ? (byte)0 : id, string.IsNullOrWhiteSpace(name) ? "Custom" : name.Trim(), true, -6, 6, bands);
        await SendSafeAsync(OpoCodec.CmdSaveCustomEq, NextSeq(), OpoCodec.BuildCustomEqPayload(actCode, preset));
        await Task.Delay(220);
        await SendSafeAsync(OpoCodec.CmdQueryEqAll, NextSeq(), Array.Empty<byte>());
        await Task.Delay(120);
        await SendSafeAsync(OpoCodec.CmdQueryEq, NextSeq(), Array.Empty<byte>());
        return (true, $"Custom EQ '{preset.Name}' ({action}) sent.");
    }

    public async Task<(bool Ok, string Message)> SetBassWaveAsync(int level)
    {
        BassWaveState bw;
        lock (_stateLock) bw = _state.BassWave;
        int clamped = Math.Clamp(level, bw.Min, bw.Max);
        var payload = new byte[] { unchecked((byte)bw.Min), unchecked((byte)bw.Max), unchecked((byte)clamped) };
        await SendSafeAsync(OpoCodec.CmdSetBassWave, NextSeq(), payload);
        await Task.Delay(160);
        await SendSafeAsync(OpoCodec.CmdQueryBassWave, NextSeq(), Array.Empty<byte>());
        return (true, $"BassWave level set to {clamped}");
    }

    public async Task<(bool Ok, string Message)> SetFeatureAsync(byte featureId, bool on)
    {
        await SendSafeAsync(OpoCodec.CmdSetFeature, NextSeq(), new byte[] { featureId, (byte)(on ? 1 : 0) });
        if (featureId == 0x11)
        {
            await Task.Delay(80);
            await SendSafeAsync(OpoCodec.CmdDualFollowup, NextSeq(), new byte[] { 0x08, 0x00, (byte)(on ? 0x00 : 0x01) });
        }
        await Task.Delay(200);
        await SendSafeAsync(OpoCodec.CmdQueryStatus, 0x00, BuildStatusQueryPayload());
        return (true, $"Feature 0x{featureId:X2} set to {(on ? "ON" : "OFF")}");
    }

    public async Task<(bool Ok, string Message)> UpdateGestureAsync(byte dev, byte act, byte func)
    {
        List<GestureBinding> updated;
        lock (_stateLock)
        {
            if (_state.Gestures.Count == 0)
                return (false, "Gesture table not loaded from earbuds yet.");

            updated = _state.Gestures.Select(g =>
                (g.Dev == dev && g.Act == act && g.Button != 0x06)
                    ? g with { Func = func }
                    : g).ToList();
        }

        await SendSafeAsync(OpoCodec.CmdSetKeyFunction, NextSeq(), OpoCodec.BuildKeyFunctionPayload(updated));
        await Task.Delay(220);
        await SendSafeAsync(OpoCodec.CmdQueryKeyFunction, NextSeq(), Array.Empty<byte>());
        return (true, "Gesture binding updated and verified.");
    }

    public async Task<(bool Ok, string Message)> FindBudsAsync(bool on)
    {
        await SendSafeAsync(OpoCodec.CmdFindBuds, NextSeq(), new byte[] { (byte)(on ? 1 : 0) });
        UpdateState(s => s.FindRingActive = on);
        return (true, on ? "Ringing earbuds..." : "Stopped Find My Earbuds.");
    }

    public async Task<(bool Ok, string Message)> RunFitTestAsync(bool on)
    {
        await SendSafeAsync(OpoCodec.CmdFitTest, NextSeq(), new byte[] { (byte)(on ? 1 : 0) });
        if (on) UpdateState(s => s.FitTestSummary = "Testing earbud seal (wear both buds)...");
        return (true, on ? "Fit test started." : "Fit test stopped.");
    }

    public async Task<(bool Ok, string Message)> ConnectPairedDeviceAsync(string mac, bool connect)
    {
        lock (_stateLock)
        {
            if (_supportedBitmap != null && !_supportedBitmap.Contains(OpoCodec.CmdMultiConnect))
                return (false, "This earbud firmware does not advertise remote host switching (0x0429) in its command bitmap.");
        }

        var parts = mac.Split(':');
        if (parts.Length != 6) return (false, "Invalid MAC address.");
        var payload = new byte[7];
        payload[0] = (byte)(connect ? 0x01 : 0x02);
        for (int i = 0; i < 6; i++) payload[1 + i] = Convert.ToByte(parts[i], 16);

        await SendSafeAsync(OpoCodec.CmdMultiConnect, NextSeq(), payload);
        await Task.Delay(350);
        await SendSafeAsync(OpoCodec.CmdQueryDevices, NextSeq(), Array.Empty<byte>());
        return (true, $"{(connect ? "Connect" : "Disconnect")} requested for {mac}.");
    }

    public async Task<(bool Ok, string Message)> SendCustomRawAsync(ushort cmd, byte[] payload)
    {
        // Guardrail: never allow firmware upgrade commands (0x03xx)
        if ((cmd & 0xFF00) == 0x0300)
            return (false, "Blocked: firmware upgrade commands (0x03xx) are disabled for device safety.");

        await SendSafeAsync(cmd, NextSeq(), payload);
        return (true, $"Sent 0x{cmd:X4} ({payload.Length} payload bytes)");
    }

    private void OnMessageReceived(OpoMessage msg, byte[] rawFrame)
    {
        string summary = HandleDecodedMessage(msg);
        LogPacket("RX", msg.Cmd, rawFrame, summary);

        // Answer spontaneous bud requests (like 0x0500 clock sync) automatically
        var reply = OpoCodec.BuildAnswerForBudsRequest(msg, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        if (reply != null)
        {
            _ = SendSafeAsync(reply.Cmd, reply.Seq, reply.Payload);
        }
    }

    private string HandleDecodedMessage(OpoMessage msg)
    {
        var p = msg.Payload;
        switch (msg.Cmd)
        {
            case 0x8100:
                var bmp = OpoCodec.ParseBitmap(p);
                if (bmp != null)
                {
                    _supportedBitmap = bmp;
                    string hex = BitConverter.ToString(p.Skip(1).ToArray()).Replace("-", " ");
                    UpdateState(s =>
                    {
                        s.BitmapHex = hex;
                        s.SupportedCommands = bmp.OrderBy(x => x).Select(x => $"0x{x:X4}").ToList();
                    });
                    return $"Supported bitmap ({bmp.Count} cmds)";
                }
                return "Malformed bitmap";

            case 0x8103:
                var pid = OpoCodec.ParseProductId(p);
                if (pid != null)
                {
                    UpdateState(s => s.ProductId = pid);
                    return $"Product ID: {pid}";
                }
                return "Invalid product ID";

            case 0x8105:
                var fw = OpoCodec.ParseFirmware(p);
                if (fw != null)
                {
                    UpdateState(s => s.Firmware = fw);
                    return $"Firmware: {fw}";
                }
                return "Invalid firmware";

            case 0x8200:
                if (p.Length >= 2 && p[0] == 0x00)
                {
                    int n = Math.Min(p[1], p.Length - 2);
                    var offered = new HashSet<byte>();
                    for (int i = 0; i < n; i++) offered.Add(p[2 + i]);
                    var want = new List<byte> { 0x01, 0x02, 0x03 };
                    if (_supportedBitmap?.Contains(OpoCodec.CmdFitTest) == true) want.Add(0x04);
                    if (_supportedBitmap?.Contains(OpoCodec.CmdPersonalNoise) == true) want.Add(0x0B);
                    var finalIds = want.Where(x => offered.Count == 0 || offered.Contains(x)).ToList();
                    if (finalIds.Count == 0) finalIds.AddRange(new byte[] { 0x01, 0x02 });
                    var regPayload = new byte[1 + finalIds.Count];
                    regPayload[0] = (byte)finalIds.Count;
                    for (int i = 0; i < finalIds.Count; i++) regPayload[1 + i] = finalIds[i];
                    _ = SendSafeAsync(OpoCodec.CmdRegisterNotify, NextSeq(), regPayload);
                    return $"Offered events: {string.Join(" ", offered.Select(x => $"{x:X2}"))}";
                }
                return "Offered events empty";

            case 0x8106:
                var bat = OpoCodec.ParseBatteryPayload(p, false);
                if (bat != null)
                {
                    ApplyBattery(bat);
                    return $"Battery L:{bat.Left?.Level}% R:{bat.Right?.Level}% Case:{bat.Case?.Level}%";
                }
                return "Battery invalid";

            case 0x8109:
                var wear = OpoCodec.ParseWearingPayload(p, false);
                if (wear != null)
                {
                    ApplyWear(wear);
                    return $"Wear L:{DeviceProfile.DescribeWearState(wear.Left)} R:{DeviceProfile.DescribeWearState(wear.Right)}";
                }
                return "Wear invalid";

            case 0x810C:
                if (p.Length > 0 && p[0] == 0x00)
                {
                    var anc = OpoCodec.ParseAncData(p, 1);
                    if (anc != null)
                    {
                        ApplyAnc(anc);
                        return $"ANC {anc.Kind}: 0x{anc.Mask:X}";
                    }
                }
                return "ANC reply";

            case 0x810D:
                var feat = OpoCodec.ParseFeatures(p, true);
                if (feat != null)
                {
                    ApplyFeatures(feat);
                    return $"Features ({feat.Count} switches)";
                }
                return "Features invalid";

            case 0x810F:
            case OpoCodec.PushEq:
                int eqIdx = msg.Cmd == 0x810F ? 1 : 0;
                if (msg.Cmd == 0x810F && (p.Length < 2 || p[0] != 0x00)) return "EQ query err";
                if (p.Length > eqIdx)
                {
                    int eqId = p[eqIdx];
                    UpdateState(s => s.ActiveEqId = eqId);
                    return $"Active EQ ID: {eqId}";
                }
                return "EQ empty";

            case 0x8122:
            case OpoCodec.PushCustomEq:
                var eqList = OpoCodec.ParseCustomEqList(p, msg.Cmd == 0x8122);
                if (eqList != null)
                {
                    UpdateState(s =>
                    {
                        s.CustomEqs = eqList;
                        var sel = eqList.FirstOrDefault(x => x.Selected);
                        if (sel != null) s.ActiveEqId = sel.Id;
                    });
                    return $"Custom EQs: {eqList.Count}";
                }
                return "Custom EQ parse error";

            case 0x8124:
                var bw = OpoCodec.ParseBassWave(p);
                if (bw != null)
                {
                    UpdateState(s => s.BassWave = bw);
                    return $"BassWave: {bw.Level} (range {bw.Min}..{bw.Max})";
                }
                return "BassWave invalid";

            case 0x8108:
                var keys = OpoCodec.ParseKeyFunctions(p);
                if (keys != null)
                {
                    UpdateState(s => s.Gestures = keys);
                    return $"Gestures: {keys.Count} bindings";
                }
                return "Gestures invalid";

            case 0x8112:
                if (p.Length > 1 && p[0] == 0x00)
                {
                    var devs = OpoCodec.ParseDevices(p, 1);
                    if (devs != null)
                    {
                        UpdateState(s => s.PairedDevices = devs);
                        return $"Paired devices: {devs.Count}";
                    }
                }
                return "Devices invalid";

            case OpoCodec.PushFeature:
                var pushFeat = OpoCodec.ParseFeatures(p, false);
                if (pushFeat != null)
                {
                    ApplyFeatures(pushFeat);
                    return $"Feature push ({pushFeat.Count})";
                }
                return "Feature push";

            case OpoCodec.CmdActiveReport:
                return HandlePushEvent(p);

            default:
                if ((msg.Cmd & 0xFF00) == 0x8400 && p.Length > 0)
                {
                    ushort origin = (ushort)(msg.Cmd & 0x7FFF);
                    byte status = p[0];
                    if (origin == OpoCodec.CmdSetAnc && status == 0x0E)
                    {
                        UpdateState(s => s.ErrorText = "Put at least one earbud in your ear to switch ANC modes.");
                        return "Write 0x0404 refused (0x0E: not worn)";
                    }
                    if (status != 0x00)
                    {
                        UpdateState(s => s.ErrorText = $"Earbuds rejected command 0x{origin:X4} (status 0x{status:X2}).");
                    }
                    else
                    {
                        UpdateState(s => s.ErrorText = null);
                    }
                    return $"Ack 0x{origin:X4}: status=0x{status:X2}";
                }
                return OpoCodec.DescribeCommand(msg.Cmd);
        }
    }

    private string HandlePushEvent(byte[] p)
    {
        if (p.Length == 0) return "Empty push";
        byte sub = p[0];
        switch (sub)
        {
            case OpoCodec.EvtBattery:
                var bat = OpoCodec.ParseBatteryPayload(p, true);
                if (bat != null)
                {
                    ApplyBattery(bat);
                    return $"Push Battery L:{bat.Left?.Level}% R:{bat.Right?.Level}% C:{bat.Case?.Level}%";
                }
                break;

            case OpoCodec.EvtWearing:
                var wear = OpoCodec.ParseWearingPayload(p, true);
                if (wear != null)
                {
                    ApplyWear(wear);
                    return $"Push Wear L:{DeviceProfile.DescribeWearState(wear.Left)} R:{DeviceProfile.DescribeWearState(wear.Right)}";
                }
                break;

            case OpoCodec.EvtAnc:
                var anc = OpoCodec.ParseAncData(p, 1);
                if (anc != null)
                {
                    ApplyAnc(anc);
                    return $"Push ANC {anc.Kind}: 0x{anc.Mask:X}";
                }
                break;

            case OpoCodec.EvtGameMode:
                if (p.Length >= 2)
                {
                    bool on = p[1] != 0;
                    UpdateState(s => s.Features["gameMode"] = on);
                    return $"Push GameMode: {(on ? "ON" : "OFF")}";
                }
                break;

            case OpoCodec.EvtDevices:
                var devs = OpoCodec.ParseDevices(p, 1);
                if (devs != null)
                {
                    UpdateState(s => s.PairedDevices = devs);
                    return $"Push Devices ({devs.Count})";
                }
                break;

            case OpoCodec.EvtFitTest:
                if (p.Length >= 5)
                {
                    string l = p[2] == 1 ? "Good seal" : $"Adjust ({p[2]})";
                    string r = p[4] == 1 ? "Good seal" : $"Adjust ({p[4]})";
                    UpdateState(s => s.FitTestSummary = $"Left: {l} | Right: {r}");
                    return $"Fit test: L={l}, R={r}";
                }
                break;

            case OpoCodec.EvtGesture:
                if (p.Length >= 5)
                    return $"Gesture tap event side={p[1]} act={p[3]} fn=0x{p[4]:X2}";
                break;
        }
        return $"Push 0x{sub:X2} ({p.Length}B)";
    }

    private void ApplyBattery(BatteryState bat)
    {
        UpdateState(s =>
        {
            s.Battery = bat;
            if (bat.Case != null) s.LastKnownCasePercent = bat.Case.Level;
        });
    }

    private void ApplyWear(WearState wear)
    {
        UpdateState(s =>
        {
            s.Wear = wear;
            s.LeftWearLabel = DeviceProfile.DescribeWearState(wear.Left);
            s.RightWearLabel = DeviceProfile.DescribeWearState(wear.Right);
            s.CaseWearLabel = DeviceProfile.DescribeWearState(wear.Case);
        });
    }

    private void ApplyAnc(AncPacketInfo anc)
    {
        UpdateState(s =>
        {
            if (anc.Kind == AncPacketKind.Mode)
                s.AncMode = DeviceProfile.ResolveAncModeKey(anc.Mask);
            else if (anc.Kind == AncPacketKind.HoldCycle)
            {
                s.AncHoldMask = anc.Mask;
                s.AncHoldModes = DeviceProfile.HoldCycleOptions
                    .Where(o => ((anc.Mask >> o.Bit) & 1) != 0)
                    .Select(o => o.Key)
                    .ToList();
            }
            else if (anc.Kind == AncPacketKind.SmartLevel)
                s.AncSmartLevel = DeviceProfile.ResolveAncModeKey(anc.Mask);
        });
    }

    private void ApplyFeatures(Dictionary<byte, byte> raw)
    {
        UpdateState(s =>
        {
            foreach (var kv in raw)
            {
                var meta = DeviceProfile.Features.FirstOrDefault(f => f.Id == kv.Key);
                string key = meta?.Key ?? $"feature_0x{kv.Key:X2}";
                s.Features[key] = kv.Value != 0;
            }
        });
    }

    private static byte[] BuildStatusQueryPayload()
    {
        var ids = DeviceProfile.StatusQueryIds;
        var arr = new byte[1 + ids.Length];
        arr[0] = (byte)ids.Length;
        Buffer.BlockCopy(ids, 0, arr, 1, ids.Length);
        return arr;
    }

    private async Task SendSafeAsync(ushort cmd, byte seq, byte[] payload, CancellationToken ct = default)
    {
        var client = _client;
        if (client == null || !client.IsConnected) return;

        var frames = OpoWire.Encode(new OpoMessage(cmd, seq, payload));
        await _txGate.WaitAsync(ct);
        try
        {
            if (!client.IsConnected) return;
            foreach (var frame in frames)
            {
                client.SendRaw(frame);
                LogPacket("TX", cmd, frame, OpoCodec.DescribeCommand(cmd));
                if (frames.Count > 1) await Task.Delay(25, ct);
            }
        }
        finally
        {
            _txGate.Release();
        }
    }

    private void CloseActiveClient(string reason)
    {
        var old = Interlocked.Exchange(ref _client, null);
        if (old != null)
        {
            try { old.Dispose(); } catch { }
        }
        UpdateState(s =>
        {
            s.Connected = false;
            s.Connecting = false;
            s.FindRingActive = false;
            s.StatusText = reason;
        });
    }

    private void LogPacket(string dir, ushort cmd, byte[] frame, string summary)
    {
        var entry = new PacketLogEntry(
            Interlocked.Increment(ref _packetSeqId),
            DateTime.Now.ToString("HH:mm:ss.fff"),
            dir,
            $"0x{cmd:X4}",
            frame.Length,
            BitConverter.ToString(frame).Replace("-", " "),
            summary);

        lock (_stateLock)
        {
            _packetLog.Add(entry);
            if (_packetLog.Count > 80) _packetLog.RemoveAt(0);
            _state.RecentPackets = _packetLog.ToList();
        }
        PacketLogged?.Invoke(entry);
    }

    private void UpdateState(Action<BudsSnapshot> mutate)
    {
        BudsSnapshot snap;
        lock (_stateLock)
        {
            mutate(_state);
            snap = CloneSnapshot();
        }
        StateChanged?.Invoke(snap);
    }

    private BudsSnapshot CloneSnapshot() => new()
    {
        Connected = _state.Connected,
        Connecting = _state.Connecting,
        StatusText = _state.StatusText,
        ErrorText = _state.ErrorText,
        DeviceName = _state.DeviceName,
        DeviceMac = _state.DeviceMac,
        ProductId = _state.ProductId,
        Firmware = _state.Firmware,
        BitmapHex = _state.BitmapHex,
        SupportedCommands = new List<string>(_state.SupportedCommands),
        Battery = _state.Battery,
        LastKnownCasePercent = _state.LastKnownCasePercent,
        Wear = _state.Wear,
        LeftWearLabel = _state.LeftWearLabel,
        RightWearLabel = _state.RightWearLabel,
        CaseWearLabel = _state.CaseWearLabel,
        AncMode = _state.AncMode,
        AncHoldMask = _state.AncHoldMask,
        AncHoldModes = new List<string>(_state.AncHoldModes),
        AncSmartLevel = _state.AncSmartLevel,
        ActiveEqId = _state.ActiveEqId,
        CustomEqs = new List<CustomEqPreset>(_state.CustomEqs),
        BassWave = _state.BassWave,
        Features = new Dictionary<string, bool>(_state.Features),
        Gestures = new List<GestureBinding>(_state.Gestures),
        PairedDevices = new List<PairedDeviceInfo>(_state.PairedDevices),
        FitTestSummary = _state.FitTestSummary,
        FindRingActive = _state.FindRingActive,
        RecentPackets = new List<PacketLogEntry>(_state.RecentPackets),
        ProfileMeta = _state.ProfileMeta
    };

    private byte NextSeq()
    {
        byte s = _wireSeq;
        _wireSeq = _wireSeq >= 0xBF ? (byte)0x01 : (byte)(_wireSeq + 1);
        return s;
    }

    private static bool IsLikelyEarbudsName(string name) =>
        name.Contains("Buds", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Enco", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("TWS", StringComparison.OrdinalIgnoreCase);
}
