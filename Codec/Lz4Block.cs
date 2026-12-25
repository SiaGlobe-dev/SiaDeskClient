/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System;
using System.Buffers.Binary;
using System.IO;

namespace SiaDeskClient.Codec;

/// <summary>
/// Минимальный LZ4 block codec. Формат полностью совпадает с
/// lz4_flex::compress_prepend_size: 4 байта LE размера открытых данных + LZ4 block.
/// </summary>
public static class Lz4Block
{
    private const int HashBits = 16;
    private const int HashSize = 1 << HashBits;
    private const int HashMask = HashSize - 1;
    private const uint Prime = 2654435761u;

    public static byte[] Compress(ReadOnlySpan<byte> input)
    {
        int capacity = checked(4 + input.Length + input.Length / 4 + input.Length / 128 + 64);
        var output = new byte[capacity];
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(0, 4), input.Length);

        int op = 4;
        if (input.Length == 0)
        {
            return output.AsSpan(0, op).ToArray();
        }

        var table = new int[HashSize];
        int ip = 0;
        int anchor = 0;

        while (ip <= input.Length - 4)
        {
            uint sequence = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(ip, 4));
            int hash = (int)((sequence * Prime) >> (32 - HashBits)) & HashMask;
            int candidate = table[hash] - 1;
            table[hash] = ip + 1;

            if (candidate >= 0 &&
                ip - candidate <= 65535 &&
                input.Slice(candidate, 4).SequenceEqual(input.Slice(ip, 4)))
            {
                int matchLength = 4;
                while (ip + matchLength < input.Length &&
                       candidate + matchLength < input.Length &&
                       input[candidate + matchLength] == input[ip + matchLength])
                {
                    matchLength++;
                }

                int literalLength = ip - anchor;
                int literalCode = Math.Min(literalLength, 15);
                int matchCode = matchLength - 4;
                output[op++] = (byte)((literalCode << 4) | Math.Min(matchCode, 15));

                if (literalLength >= 15)
                {
                    int rest = literalLength - 15;
                    while (rest >= 255)
                    {
                        output[op++] = 255;
                        rest -= 255;
                    }

                    output[op++] = (byte)rest;
                }

                input.Slice(anchor, literalLength).CopyTo(output.AsSpan(op));
                op += literalLength;

                int distance = ip - candidate;
                output[op++] = (byte)distance;
                output[op++] = (byte)(distance >> 8);

                if (matchCode >= 15)
                {
                    int rest = matchCode - 15;
                    while (rest >= 255)
                    {
                        output[op++] = 255;
                        rest -= 255;
                    }

                    output[op++] = (byte)rest;
                }

                ip += matchLength;
                anchor = ip;
            }
            else
            {
                ip++;
            }
        }

        int lastLength = input.Length - anchor;
        output[op++] = (byte)(Math.Min(lastLength, 15) << 4);

        if (lastLength >= 15)
        {
            int rest = lastLength - 15;
            while (rest >= 255)
            {
                output[op++] = 255;
                rest -= 255;
            }

            output[op++] = (byte)rest;
        }

        input.Slice(anchor, lastLength).CopyTo(output.AsSpan(op));
        op += lastLength;

        return output.AsSpan(0, op).ToArray();
    }

    public static byte[] Decompress(byte[] source, int offset)
    {
        if (offset < 0 || offset + 4 > source.Length)
        {
            throw new InvalidDataException("LZ4: нет заголовка с размером.");
        }

        int size = BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(offset, 4));
        if (size < 0)
        {
            throw new InvalidDataException("LZ4: отрицательный размер opened data.");
        }

        if (size == 0)
        {
            return Array.Empty<byte>();
        }

        var output = new byte[size];
        int ip = offset + 4;
        int op = 0;

        while (op < size)
        {
            if (ip >= source.Length)
            {
                throw new InvalidDataException("LZ4: неожиданный конец потока.");
            }

            byte token = source[ip++];
            int literalLength = token >> 4;
            if (literalLength == 15)
            {
                int add;
                do
                {
                    if (ip >= source.Length)
                    {
                        throw new InvalidDataException("LZ4: обрезана длина literals.");
                    }

                    add = source[ip++];
                    literalLength += add;
                }
                while (add == 255);
            }

            if (literalLength > size - op || ip + literalLength > source.Length)
            {
                throw new InvalidDataException("LZ4: literals выходят за границы кадра.");
            }

            source.AsSpan(ip, literalLength).CopyTo(output.AsSpan(op));
            ip += literalLength;
            op += literalLength;

            if (op == size)
            {
                break;
            }

            if (ip + 2 > source.Length)
            {
                throw new InvalidDataException("LZ4: нет смещения совпадения.");
            }

            int distance = source[ip] | (source[ip + 1] << 8);
            ip += 2;
            if (distance <= 0 || distance > op)
            {
                throw new InvalidDataException("LZ4: недопустимое смещение совпадения.");
            }

            int matchLength = (token & 0x0F) + 4;
            if ((token & 0x0F) == 15)
            {
                int add;
                do
                {
                    if (ip >= source.Length)
                    {
                        throw new InvalidDataException("LZ4: обрезана длина совпадения.");
                    }

                    add = source[ip++];
                    matchLength += add;
                }
                while (add == 255);
            }

            if (matchLength > size - op)
            {
                throw new InvalidDataException("LZ4: совпадение выходит за границы кадра.");
            }

            int from = op - distance;
            for (int i = 0; i < matchLength; i++)
            {
                output[op++] = output[from++];
            }
        }

        return output;
    }
}
