#nullable enable

using System;
using System.IO;

namespace Nullscent.Rulesets.Mania.Replays
{
    /// <summary>
    /// Minimal, bounded pure-C# LZMA1 decoder for reading legacy osu! .osr replay payloads
    /// without adding external NuGet dependencies.
    /// </summary>
    internal static class LzmaDecoder
    {
        private const int MaxOutputBytes = 32 * 1024 * 1024;
        private const int NumPosStatesMax = 16;
        private const int NumStates = 12;
        private const int NumLenToPosStates = 4;
        private const int StartPosModelIndex = 4;
        private const int EndPosModelIndex = 14;
        private const int NumFullDistances = 1 << (EndPosModelIndex / 2);
        private const int AlignBits = 4;
        private const int MatchMinLen = 2;

        public static byte[] Decompress(byte[] compressed)
        {
            if (compressed == null || compressed.Length < 13)
                throw new InvalidDataException("Bloque LZMA demasiado corto.");

            byte prop = compressed[0];
            if (prop >= 9 * 5 * 5)
                throw new InvalidDataException("Propiedades LZMA inválidas.");

            int lc = prop % 9;
            int rem = prop / 9;
            int lp = rem % 5;
            int pb = rem / 5;

            uint dictSize = BitConverter.ToUInt32(compressed, 1);
            if (dictSize < 4096) dictSize = 4096;
            if (dictSize > MaxOutputBytes) dictSize = MaxOutputBytes;

            long outSize = BitConverter.ToInt64(compressed, 5);
            if (outSize < 0 || outSize > MaxOutputBytes)
                throw new InvalidDataException($"Tamaño de replay LZMA fuera de rango ({outSize} bytes).");

            var output = new byte[outSize];
            if (outSize == 0) return output;

            var range = new RangeDecoder(compressed, 13);
            int posStateMask = (1 << pb) - 1;
            int literalPosMask = (1 << lp) - 1;

            ushort[] isMatch = InitProbs(NumStates * NumPosStatesMax);
            ushort[] isRep = InitProbs(NumStates);
            ushort[] isRepG0 = InitProbs(NumStates);
            ushort[] isRepG1 = InitProbs(NumStates);
            ushort[] isRepG2 = InitProbs(NumStates);
            ushort[] isRep0Long = InitProbs(NumStates * NumPosStatesMax);

            var posSlotDecoders = new BitTreeDecoder[NumLenToPosStates];
            for (int i = 0; i < NumLenToPosStates; i++) posSlotDecoders[i] = new BitTreeDecoder(6);
            ushort[] posDecoders = InitProbs(NumFullDistances - EndPosModelIndex);
            var alignDecoder = new BitTreeDecoder(AlignBits);

            var lenDecoder = new LenDecoder(1 << pb);
            var repLenDecoder = new LenDecoder(1 << pb);
            ushort[] literalProbs = InitProbs(0x300 << (lc + lp));

            int state = 0;
            uint rep0 = 0, rep1 = 0, rep2 = 0, rep3 = 0;
            int outPos = 0;

            while (outPos < outSize)
            {
                int posState = outPos & posStateMask;
                if (range.DecodeBit(ref isMatch[(state << 4) + posState]) == 0)
                {
                    byte prevByte = outPos > 0 ? output[outPos - 1] : (byte)0;
                    int litState = ((outPos & literalPosMask) << lc) + (prevByte >> (8 - lc));
                    int probOffset = litState * 0x300;
                    int symbol = 1;
                    if (state >= 7)
                    {
                        byte matchByte = GetDictByte(output, outPos, rep0);
                        do
                        {
                            int matchBit = (matchByte >> 7) & 1;
                            matchByte <<= 1;
                            int bit = range.DecodeBit(ref literalProbs[probOffset + ((1 + matchBit) << 8) + symbol]);
                            symbol = (symbol << 1) | bit;
                            if (matchBit != bit) break;
                        } while (symbol < 0x100);
                    }
                    while (symbol < 0x100)
                        symbol = (symbol << 1) | range.DecodeBit(ref literalProbs[probOffset + symbol]);

                    output[outPos++] = (byte)symbol;
                    state = state < 4 ? 0 : state < 10 ? state - 3 : state - 6;
                }
                else
                {
                    int len;
                    if (range.DecodeBit(ref isRep[state]) == 1)
                    {
                        if (range.DecodeBit(ref isRepG0[state]) == 0)
                        {
                            if (range.DecodeBit(ref isRep0Long[(state << 4) + posState]) == 0)
                            {
                                state = state < 7 ? 9 : 11;
                                output[outPos++] = GetDictByte(output, outPos - 1, rep0);
                                continue;
                            }
                        }
                        else
                        {
                            uint dist;
                            if (range.DecodeBit(ref isRepG1[state]) == 0)
                                dist = rep1;
                            else
                            {
                                if (range.DecodeBit(ref isRepG2[state]) == 0)
                                    dist = rep2;
                                else
                                {
                                    dist = rep3;
                                    rep3 = rep2;
                                }
                                rep2 = rep1;
                            }
                            rep1 = rep0;
                            rep0 = dist;
                        }
                        len = repLenDecoder.Decode(range, posState) + MatchMinLen;
                        state = state < 7 ? 8 : 11;
                    }
                    else
                    {
                        rep3 = rep2;
                        rep2 = rep1;
                        rep1 = rep0;
                        len = lenDecoder.Decode(range, posState) + MatchMinLen;
                        state = state < 7 ? 7 : 10;
                        int lenToPos = len - MatchMinLen < NumLenToPosStates ? len - MatchMinLen : NumLenToPosStates - 1;
                        uint posSlot = posSlotDecoders[lenToPos].Decode(range);
                        if (posSlot >= StartPosModelIndex)
                        {
                            int numDirectBits = (int)((posSlot >> 1) - 1);
                            rep0 = (2 | (posSlot & 1)) << numDirectBits;
                            if (posSlot < EndPosModelIndex)
                            {
                                rep0 += ReverseDecode(posDecoders, (int)(rep0 - posSlot - 1), range, numDirectBits);
                            }
                            else
                            {
                                rep0 += range.DecodeDirectBits(numDirectBits - AlignBits) << AlignBits;
                                rep0 += alignDecoder.ReverseDecode(range);
                                if (rep0 == uint.MaxValue) break;
                            }
                        }
                        else
                        {
                            rep0 = posSlot;
                        }
                    }

                    if (rep0 >= (uint)outPos)
                        throw new InvalidDataException("Referencia de diccionario LZMA fuera de rango.");

                    for (int i = 0; i < len && outPos < outSize; i++)
                    {
                        output[outPos] = output[outPos - (int)rep0 - 1];
                        outPos++;
                    }
                }
            }

            return output;
        }

        private static byte GetDictByte(byte[] output, int currentPos, uint distance)
        {
            int idx = currentPos - (int)distance - 1;
            return idx >= 0 && idx < output.Length ? output[idx] : (byte)0;
        }

        private static ushort[] InitProbs(int count)
        {
            var probs = new ushort[count];
            Array.Fill(probs, (ushort)1024);
            return probs;
        }

        private static uint ReverseDecode(ushort[] probs, int offset, RangeDecoder range, int numBits)
        {
            int m = 1;
            uint symbol = 0;
            for (int bitIndex = 0; bitIndex < numBits; bitIndex++)
            {
                int bit = range.DecodeBit(ref probs[offset + m]);
                m = (m << 1) | bit;
                symbol |= (uint)bit << bitIndex;
            }
            return symbol;
        }

        private sealed class RangeDecoder
        {
            private readonly byte[] _data;
            private int _pos;
            private uint _range = 0xFFFFFFFF;
            private uint _code;

            public RangeDecoder(byte[] data, int offset)
            {
                _data = data;
                _pos = offset;
                for (int i = 0; i < 5; i++)
                    _code = (_code << 8) | ReadByte();
            }

            private byte ReadByte() => _pos < _data.Length ? _data[_pos++] : (byte)0;

            public int DecodeBit(ref ushort prob)
            {
                uint bound = (_range >> 11) * prob;
                if (_code < bound)
                {
                    _range = bound;
                    prob = (ushort)(prob + ((2048 - prob) >> 5));
                    if (_range < 0x01000000) { _code = (_code << 8) | ReadByte(); _range <<= 8; }
                    return 0;
                }
                else
                {
                    _range -= bound;
                    _code -= bound;
                    prob = (ushort)(prob - (prob >> 5));
                    if (_range < 0x01000000) { _code = (_code << 8) | ReadByte(); _range <<= 8; }
                    return 1;
                }
            }

            public uint DecodeDirectBits(int numBits)
            {
                uint result = 0;
                for (int i = numBits; i > 0; i--)
                {
                    _range >>= 1;
                    uint t = (_code - _range) >> 31;
                    _code -= _range & (t - 1);
                    result = (result << 1) | (1 - t);
                    if (_range < 0x01000000) { _code = (_code << 8) | ReadByte(); _range <<= 8; }
                }
                return result;
            }
        }

        private sealed class BitTreeDecoder
        {
            private readonly ushort[] _probs;
            private readonly int _bits;

            public BitTreeDecoder(int bits)
            {
                _bits = bits;
                _probs = InitProbs(1 << bits);
            }

            public uint Decode(RangeDecoder range)
            {
                int m = 1;
                for (int i = 0; i < _bits; i++)
                    m = (m << 1) | range.DecodeBit(ref _probs[m]);
                return (uint)(m - (1 << _bits));
            }

            public uint ReverseDecode(RangeDecoder range) =>
                LzmaDecoder.ReverseDecode(_probs, 0, range, _bits);
        }

        private sealed class LenDecoder
        {
            private ushort _choice = 1024;
            private ushort _choice2 = 1024;
            private readonly BitTreeDecoder[] _low;
            private readonly BitTreeDecoder[] _mid;
            private readonly BitTreeDecoder _high = new(8);

            public LenDecoder(int numPosStates)
            {
                _low = new BitTreeDecoder[numPosStates];
                _mid = new BitTreeDecoder[numPosStates];
                for (int i = 0; i < numPosStates; i++)
                {
                    _low[i] = new BitTreeDecoder(3);
                    _mid[i] = new BitTreeDecoder(3);
                }
            }

            public int Decode(RangeDecoder range, int posState)
            {
                if (range.DecodeBit(ref _choice) == 0)
                    return (int)_low[posState].Decode(range);
                if (range.DecodeBit(ref _choice2) == 0)
                    return 8 + (int)_mid[posState].Decode(range);
                return 16 + (int)_high.Decode(range);
            }
        }
    }
}
