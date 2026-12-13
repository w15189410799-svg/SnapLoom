using System.Runtime.CompilerServices;

namespace ScreenshotApp.Core.Recording.Gif;

/// <summary>
/// GIF89a 标准 8192 槽代际清空零分配哈希 LZW 编码器：
/// - 固定 8-bit 调色板（minCodeSize = 8, Clear = 256, EOI = 257, 12-bit 满表清零）；
/// - 预分配哈希表与 255 字节子块输出缓冲，在多帧编码期间反复复用零 GC 分配；
/// - 使用代际戳（_generation++）O(1) 清空字典，严格对齐 GIF89a 延迟增位规范。
/// </summary>
public sealed class GifLzwEncoder
{
    public const byte MinimumCodeSize = 8;
    private const int ClearCode = 1 << MinimumCodeSize;
    private const int EndOfInfoCode = ClearCode + 1;
    private const int FirstFreeCode = ClearCode + 2;
    private const int MaxDictionarySize = 4096;
    private const int MaxCodeSize = 12;
    private const int TableSize = 8192;
    private const int TableMask = TableSize - 1;
    private const int MaxSubBlockBytes = 255;

    private readonly int[] _keys = new int[TableSize];
    private readonly ushort[] _codes = new ushort[TableSize];
    private readonly int[] _stamps = new int[TableSize];
    private readonly byte[] _subBlock = new byte[MaxSubBlockBytes + 1];
    private int _generation;

    /// <summary>
    /// 将单帧调色板索引流编码为完整的 GIF89a LZW 数据块序列（含 LZW Minimum Code Size 与 0x00 子块终结符）。
    /// </summary>
    public void Encode(ReadOnlySpan<byte> indexedPixels, Stream output)
    {
        ArgumentNullException.ThrowIfNull(output);

        output.WriteByte(MinimumCodeSize);

        uint bitBuffer = 0;
        int bitCount = 0;
        int subBlockLength = 0;

        int codeSize = MinimumCodeSize + 1;
        int nextCode = FirstFreeCode;

        ResetTable();
        WriteCode(ClearCode, codeSize, ref bitBuffer, ref bitCount, ref subBlockLength, output);

        if (indexedPixels.IsEmpty)
        {
            WriteCode(EndOfInfoCode, codeSize, ref bitBuffer, ref bitCount, ref subBlockLength, output);
            FlushRemainingBitsAndBlock(bitBuffer, bitCount, ref subBlockLength, output);
            output.WriteByte(0x00);
            return;
        }

        int prefix = indexedPixels[0];

        for (int i = 1; i < indexedPixels.Length; i++)
        {
            byte suffix = indexedPixels[i];
            int key = (prefix << 8) | suffix;
            int slot = (int)(((uint)key * 2654435761u) >> 19) & TableMask;

            bool found = false;
            while (_stamps[slot] == _generation)
            {
                if (_keys[slot] == key)
                {
                    prefix = _codes[slot];
                    found = true;
                    break;
                }

                slot = (slot + 1) & TableMask;
            }

            if (found)
            {
                continue;
            }

            WriteCode(prefix, codeSize, ref bitBuffer, ref bitCount, ref subBlockLength, output);

            if (nextCode < MaxDictionarySize)
            {
                _stamps[slot] = _generation;
                _keys[slot] = key;
                _codes[slot] = (ushort)nextCode;

                if (nextCode == (1 << codeSize) && codeSize < MaxCodeSize)
                {
                    codeSize++;
                }

                nextCode++;
            }
            else
            {
                WriteCode(ClearCode, codeSize, ref bitBuffer, ref bitCount, ref subBlockLength, output);
                ResetTable();
                codeSize = MinimumCodeSize + 1;
                nextCode = FirstFreeCode;
            }

            prefix = suffix;
        }

        WriteCode(prefix, codeSize, ref bitBuffer, ref bitCount, ref subBlockLength, output);

        // 若上一步插入恰好触发解码器在消费末码后升位，则 EOI 必须使用升位后的位宽输出
        if (nextCode == (1 << codeSize) && codeSize < MaxCodeSize)
        {
            codeSize++;
        }

        WriteCode(EndOfInfoCode, codeSize, ref bitBuffer, ref bitCount, ref subBlockLength, output);
        FlushRemainingBitsAndBlock(bitBuffer, bitCount, ref subBlockLength, output);
        output.WriteByte(0x00);
    }

    private void ResetTable()
    {
        if (_generation == int.MaxValue)
        {
            Array.Clear(_stamps);
            _generation = 1;
        }
        else
        {
            _generation++;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteCode(
        int code,
        int codeSize,
        ref uint bitBuffer,
        ref int bitCount,
        ref int subBlockLength,
        Stream output)
    {
        bitBuffer |= (uint)code << bitCount;
        bitCount += codeSize;

        while (bitCount >= 8)
        {
            _subBlock[++subBlockLength] = (byte)(bitBuffer & 0xFF);
            bitBuffer >>= 8;
            bitCount -= 8;

            if (subBlockLength == MaxSubBlockBytes)
            {
                _subBlock[0] = MaxSubBlockBytes;
                output.Write(_subBlock, 0, MaxSubBlockBytes + 1);
                subBlockLength = 0;
            }
        }
    }

    private void FlushRemainingBitsAndBlock(
        uint bitBuffer,
        int bitCount,
        ref int subBlockLength,
        Stream output)
    {
        if (bitCount > 0)
        {
            _subBlock[++subBlockLength] = (byte)(bitBuffer & 0xFF);
            if (subBlockLength == MaxSubBlockBytes)
            {
                _subBlock[0] = MaxSubBlockBytes;
                output.Write(_subBlock, 0, MaxSubBlockBytes + 1);
                subBlockLength = 0;
            }
        }

        if (subBlockLength > 0)
        {
            _subBlock[0] = (byte)subBlockLength;
            output.Write(_subBlock, 0, subBlockLength + 1);
            subBlockLength = 0;
        }
    }
}
