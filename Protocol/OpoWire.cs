using System;
using System.Collections.Generic;

namespace OneMinusBuds.Protocol;

/// <summary>
/// Represents a single decoded or outbound OPOv1 protocol message.
/// </summary>
public sealed record OpoMessage(ushort Cmd, byte Seq, byte[] Payload);

/// <summary>
/// Handles 0xAA wire framing, LEB128 length encoding/decoding, and multi-slice reassembly
/// for the OPOv1 RFCOMM wire protocol.
/// </summary>
public static class OpoWire
{
    public const byte StartByte = 0xAA;
    public const int DefaultBudget = 660;
    public const int MaxFrameBytes = 4096;

    /// <summary>
    /// Builds a single un-sliced 0xAA frame with LEB128 TotalLen.
    /// </summary>
    public static byte[] BuildPacket(ushort cmd, byte seq, ReadOnlySpan<byte> payload = default)
    {
        int payLen = payload.Length;
        int totalLen = 7 + payLen;
        var buf = new List<byte>(1 + 3 + totalLen) { StartByte };
        WriteLeb128(buf, totalLen);
        buf.Add(0x00); // slice: whole message
        buf.Add(0x00);
        buf.Add((byte)(cmd & 0xFF));
        buf.Add((byte)((cmd >> 8) & 0xFF));
        buf.Add(seq);
        buf.Add((byte)(payLen & 0xFF));
        buf.Add((byte)((payLen >> 8) & 0xFF));
        for (int i = 0; i < payLen; i++) buf.Add(payload[i]);
        return buf.ToArray();
    }

    /// <summary>
    /// Encodes a message into one whole frame or multiple slices if it exceeds <paramref name="budget"/>.
    /// </summary>
    public static List<byte[]> Encode(OpoMessage message, int budget = DefaultBudget)
    {
        int payLen = message.Payload.Length;
        var msg = new byte[5 + payLen];
        msg[0] = (byte)(message.Cmd & 0xFF);
        msg[1] = (byte)((message.Cmd >> 8) & 0xFF);
        msg[2] = message.Seq;
        msg[3] = (byte)(payLen & 0xFF);
        msg[4] = (byte)((payLen >> 8) & 0xFF);
        Buffer.BlockCopy(message.Payload, 0, msg, 5, payLen);

        if (WholeFrameSize(msg.Length) <= budget)
            return new List<byte[]> { BuildSliceFrame(0, null, msg, 0, msg.Length) };

        int perSlice = 1;
        for (int s = budget; s >= 1; s--)
        {
            if (SliceFrameSize(s) <= budget)
            {
                perSlice = s;
                break;
            }
        }

        int count = (msg.Length + perSlice - 1) / perSlice;
        var frames = new List<byte[]>(count);
        for (int i = 0; i < count; i++)
        {
            int from = i * perSlice;
            int to = Math.Min(msg.Length, from + perSlice);
            byte sliceType = (byte)(i == 0 ? 1 : (i == count - 1 ? 3 : 2));
            frames.Add(BuildSliceFrame(sliceType, (byte)i, msg, from, to));
        }
        return frames;
    }

    private static int Leb128Size(int len) => len < (1 << 7) ? 1 : (len < (1 << 14) ? 2 : 3);
    private static int WholeFrameSize(int msgLen) => 1 + Leb128Size(2 + msgLen) + 2 + msgLen;
    private static int SliceFrameSize(int sliceLen) => 1 + Leb128Size(3 + sliceLen) + 3 + sliceLen;

    private static void WriteLeb128(List<byte> dst, int value)
    {
        int v = value;
        do
        {
            byte b = (byte)(v & 0x7F);
            v >>= 7;
            dst.Add(v != 0 ? (byte)(b | 0x80) : b);
        } while (v != 0);
    }

    private static byte[] BuildSliceFrame(byte slice, byte? fsn, byte[] data, int from, int to)
    {
        int len = 2 + (fsn.HasValue ? 1 : 0) + (to - from);
        var buf = new List<byte>(1 + Leb128Size(len) + len) { StartByte };
        WriteLeb128(buf, len);
        buf.Add(slice);
        buf.Add(0x00);
        if (fsn.HasValue) buf.Add(fsn.Value);
        for (int i = from; i < to; i++) buf.Add(data[i]);
        return buf.ToArray();
    }
}

/// <summary>
/// Stream reassembler that accumulates raw RFCOMM byte chunks into complete <see cref="OpoMessage"/> objects
/// and preserves exact raw normalized frame bytes for live inspection.
/// </summary>
public sealed class OpoPacketFramer
{
    private readonly List<byte> _pending = new();
    private List<byte>? _sliceAccum;

    public sealed record DecodedFrame(OpoMessage Message, byte[] RawFrame);

    public List<DecodedFrame> Push(ReadOnlySpan<byte> chunk)
    {
        for (int i = 0; i < chunk.Length; i++) _pending.Add(chunk[i]);
        var output = new List<DecodedFrame>();

        while (_pending.Count > 0)
        {
            int start = _pending.IndexOf(OpoWire.StartByte);
            if (start < 0)
            {
                _pending.Clear();
                break;
            }
            if (start > 0) _pending.RemoveRange(0, start);

            if (!TryReadLeb128(_pending, out int totalLen, out int lenBytes))
            {
                if (_pending.Count >= 4)
                {
                    _pending.RemoveAt(0);
                    continue;
                }
                break;
            }

            int frameLen = 1 + lenBytes + totalLen;
            if (totalLen < 4 || frameLen > OpoWire.MaxFrameBytes)
            {
                _pending.RemoveAt(0);
                continue;
            }

            if (_pending.Count < frameLen) break;

            var rawFrame = _pending.GetRange(0, frameLen).ToArray();
            _pending.RemoveRange(0, frameLen);

            int bodyOffset = 1 + lenBytes;
            byte sliceFlag = rawFrame[bodyOffset];
            int sliceKind = sliceFlag & 0x03;

            if (sliceKind == 0)
            {
                if (totalLen < 7) continue;
                var msg = ParseBody(rawFrame.AsSpan(bodyOffset + 2));
                if (msg != null) output.Add(new DecodedFrame(msg, rawFrame));
            }
            else
            {
                // Sliced message: bodyOffset+0=slice, +1=0, +2=fsn, +3..=chunk
                if (totalLen < 3) continue;
                var part = rawFrame.AsSpan(bodyOffset + 3);
                if (sliceKind == 1)
                {
                    _sliceAccum = new List<byte>(part.Length);
                    for (int i = 0; i < part.Length; i++) _sliceAccum.Add(part[i]);
                }
                else if (_sliceAccum != null)
                {
                    for (int i = 0; i < part.Length; i++) _sliceAccum.Add(part[i]);
                    if (sliceKind == 3)
                    {
                        var joined = _sliceAccum.ToArray();
                        _sliceAccum = null;
                        var msg = ParseBody(joined);
                        if (msg != null) output.Add(new DecodedFrame(msg, rawFrame));
                    }
                }
            }
        }

        return output;
    }

    public static bool TryReadLeb128(IReadOnlyList<byte> buf, out int value, out int lenBytes)
    {
        value = 0;
        lenBytes = 0;
        int max = Math.Min(buf.Count, 4);
        for (int i = 1; i < max; i++)
        {
            byte b = buf[i];
            value |= (b & 0x7F) << (7 * (i - 1));
            if ((b & 0x80) == 0)
            {
                lenBytes = i;
                return true;
            }
        }
        return false;
    }

    private static OpoMessage? ParseBody(ReadOnlySpan<byte> body)
    {
        // body: [cmdLo, cmdHi, seq, payLenLo, payLenHi, payload...]
        if (body.Length < 5) return null;
        ushort cmd = (ushort)(body[0] | (body[1] << 8));
        byte seq = body[2];
        int declaredLen = body[3] | (body[4] << 8);
        int available = body.Length - 5;
        int take = Math.Min(declaredLen, available);
        var payload = body.Slice(5, take).ToArray();
        return new OpoMessage(cmd, seq, payload);
    }
}
