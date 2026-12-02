using System.Buffers.Binary;
using System.IO.Compression;

namespace KenshiWorldMapTool;

/// <summary>
/// Clean-room non-premultiplied PNG reader/writer (8-bit and 16-bit) and banded
/// 16-bit grayscale TIFF reader/writer for Kenshi's new_overlay PNGs and fullmap.tif.
/// </summary>
public static class PngAndTiff
{
    static readonly uint[] CrcTable = BuildCrcTable();
    static readonly byte[] PngSig = [137, 80, 78, 71, 13, 10, 26, 10];

    static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            t[i] = c;
        }
        return t;
    }

    static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint c = 0xFFFFFFFFu;
        for (int i = 0; i < data.Length; i++) c = CrcTable[(c ^ data[i]) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    static byte Paeth(byte a, byte b, byte c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return (pa <= pb && pa <= pc) ? a : (pb <= pc ? b : c);
    }

    public sealed record DecodedPng(int Width, int Height, int BitDepth, int ColorType, byte[] Pixels);

    public static DecodedPng ReadPng(string path)
    {
        byte[] buf = File.ReadAllBytes(path);
        if (buf.Length < 33 || !buf.AsSpan(0, 8).SequenceEqual(PngSig))
            throw new InvalidDataException($"Not a valid PNG file: {path}");

        int pos = 8, width = 0, height = 0, bitDepth = 0, colorType = 0, interlace = 0;
        using var idat = new MemoryStream();
        while (pos + 12 <= buf.Length)
        {
            int len = BinaryPrimitives.ReadInt32BigEndian(buf.AsSpan(pos, 4));
            string type = System.Text.Encoding.ASCII.GetString(buf, pos + 4, 4);
            var data = buf.AsSpan(pos + 8, len);
            pos += 12 + len;
            if (type == "IHDR")
            {
                width = BinaryPrimitives.ReadInt32BigEndian(data[0..4]);
                height = BinaryPrimitives.ReadInt32BigEndian(data[4..8]);
                bitDepth = data[8];
                colorType = data[9];
                interlace = data[12];
            }
            else if (type == "IDAT")
            {
                idat.Write(data);
            }
            else if (type == "IEND") break;
        }

        int channels = colorType switch
        {
            0 => 1, // grayscale
            2 => 3, // RGB
            4 => 2, // gray+alpha
            6 => 4, // RGBA
            _ => throw new NotSupportedException($"Unsupported PNG color type {colorType} in {path}")
        };
        if (bitDepth != 8 && bitDepth != 16)
            throw new NotSupportedException($"Unsupported PNG bit depth {bitDepth} in {path}");
        if (interlace != 0)
            throw new NotSupportedException($"Interlaced PNGs are not supported ({path}). Save the image as non-interlaced.");

        int bpp = channels * (bitDepth / 8);
        long strideL = (long)width * bpp;
        long rawLenL = (long)height * (strideL + 1);
        if (rawLenL > int.MaxValue || strideL * height > int.MaxValue)
            throw new NotSupportedException($"PNG image {width}x{height} ({bitDepth}-bit, {channels} ch) is too large to decode in memory; save as 16-bit grayscale PNG or TIFF instead.");
        int stride = (int)strideL;
        byte[] raw = new byte[(int)rawLenL];
        idat.Position = 0;
        using (var zs = new ZLibStream(idat, CompressionMode.Decompress))
        {
            int readTotal = 0;
            while (readTotal < raw.Length)
            {
                int n = zs.Read(raw, readTotal, raw.Length - readTotal);
                if (n <= 0) break;
                readTotal += n;
            }
            if (readTotal < raw.Length)
                throw new InvalidDataException($"Truncated PNG image data in {path} (expected {raw.Length} bytes, got {readTotal}).");
        }

        byte[] recon = new byte[height * stride];
        for (int y = 0; y < height; y++)
        {
            byte filter = raw[y * (stride + 1)];
            int rowIn = y * (stride + 1) + 1;
            int rowOut = y * stride;
            for (int x = 0; x < stride; x++)
            {
                byte a = x >= bpp ? recon[rowOut + x - bpp] : (byte)0;
                byte b = y > 0 ? recon[rowOut - stride + x] : (byte)0;
                byte c = (x >= bpp && y > 0) ? recon[rowOut - stride + x - bpp] : (byte)0;
                byte v = raw[rowIn + x];
                recon[rowOut + x] = filter switch
                {
                    0 => v,
                    1 => (byte)(v + a),
                    2 => (byte)(v + b),
                    3 => (byte)(v + ((a + b) >> 1)),
                    4 => (byte)(v + Paeth(a, b, c)),
                    _ => throw new InvalidDataException($"Unknown PNG filter {filter}")
                };
            }
        }
        return new DecodedPng(width, height, bitDepth, colorType, recon);
    }

    public static void WritePngRgba8(string path, int width, int height, byte[] rgba)
    {
        int stride = width * 4;
        using var comp = new MemoryStream();
        using (var zs = new ZLibStream(comp, CompressionLevel.Optimal, leaveOpen: true))
        {
            byte[] rowBuf = new byte[stride + 1];
            rowBuf[0] = 1; // Sub filter compresses RGBA splatmaps cleanly and fast
            for (int y = 0; y < height; y++)
            {
                int rowOff = y * stride;
                for (int x = 0; x < stride; x++)
                {
                    byte a = x >= 4 ? rgba[rowOff + x - 4] : (byte)0;
                    rowBuf[x + 1] = (byte)(rgba[rowOff + x] - a);
                }
                zs.Write(rowBuf, 0, rowBuf.Length);
            }
        }

        using var fs = File.Create(path);
        fs.Write(PngSig);

        byte[] ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8; // 8-bit
        ihdr[9] = 6; // RGBA
        WriteChunk(fs, "IHDR", ihdr);
        WriteChunk(fs, "IDAT", comp.ToArray());
        WriteChunk(fs, "IEND", []);
    }

    static void WriteChunk(Stream s, string type, ReadOnlySpan<byte> data)
    {
        byte[] header = new byte[8];
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0, 4), data.Length);
        System.Text.Encoding.ASCII.GetBytes(type, header.AsSpan(4, 4));
        s.Write(header);
        s.Write(data);

        byte[] crcBuf = new byte[4 + data.Length];
        header.AsSpan(4, 4).CopyTo(crcBuf);
        data.CopyTo(crcBuf.AsSpan(4));
        byte[] crcBytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, Crc32(crcBuf));
        s.Write(crcBytes);
    }

    /// <summary>
    /// Reads an input heightmap (16-bit/8-bit PNG or 16-bit uncompressed little-endian grayscale TIFF)
    /// into a 16-bit unsigned grayscale array.
    /// </summary>
    public static (int Width, int Height, ushort[] Samples) ReadHeightmap16(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".png")
        {
            var png = ReadPng(path);
            int n = png.Width * png.Height;
            var samples = new ushort[n];
            int ch = png.ColorType switch { 0 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 1 };
            if (png.BitDepth == 16)
            {
                int bpp = ch * 2;
                for (int i = 0; i < n; i++)
                {
                    int o = i * bpp;
                    if (ch >= 3)
                    {
                        ushort r16 = BinaryPrimitives.ReadUInt16BigEndian(png.Pixels.AsSpan(o, 2));
                        ushort g16 = BinaryPrimitives.ReadUInt16BigEndian(png.Pixels.AsSpan(o + 2, 2));
                        ushort b16 = BinaryPrimitives.ReadUInt16BigEndian(png.Pixels.AsSpan(o + 4, 2));
                        samples[i] = (ushort)((r16 * 77 + g16 * 150 + b16 * 29) >> 8);
                    }
                    else
                    {
                        samples[i] = BinaryPrimitives.ReadUInt16BigEndian(png.Pixels.AsSpan(o, 2));
                    }
                }
            }
            else
            {
                for (int i = 0; i < n; i++)
                {
                    int o = i * ch;
                    byte g = ch >= 3
                        ? (byte)((png.Pixels[o] * 77 + png.Pixels[o + 1] * 150 + png.Pixels[o + 2] * 29) >> 8)
                        : png.Pixels[o];
                    samples[i] = (ushort)(g * 257);
                }
            }
            return (png.Width, png.Height, samples);
        }
        if (ext == ".tif" || ext == ".tiff")
        {
            return ReadUncompressedGrayscaleTiff16(path);
        }
        throw new NotSupportedException($"Unsupported heightmap format '{ext}'. Use 16-bit PNG, 8-bit PNG, or uncompressed 16-bit grayscale TIFF.");
    }

    static (int Width, int Height, ushort[] Samples) ReadUncompressedGrayscaleTiff16(string path)
    {
        using var fs = File.OpenRead(path);
        using var r = new BinaryReader(fs);
        ushort endian = r.ReadUInt16();
        if (endian != 0x4949) throw new NotSupportedException("Only little-endian TIFF files are supported.");
        ushort magic = r.ReadUInt16();
        if (magic != 42) throw new InvalidDataException("Not a standard TIFF file.");
        uint ifdOff = r.ReadUInt32();
        fs.Position = ifdOff;
        ushort entryCount = r.ReadUInt16();

        int width = 0, height = 0, bits = 0, compression = 1, rowsPerStrip = 0;
        int samplesPerPixel = 1, photometric = 1, sampleFormat = 1;
        uint[] stripOffsets = [];
        uint[] stripByteCounts = [];

        for (int i = 0; i < entryCount; i++)
        {
            ushort tag = r.ReadUInt16();
            ushort type = r.ReadUInt16();
            uint count = r.ReadUInt32();
            uint valOrOff = r.ReadUInt32();
            long next = fs.Position;

            uint ReadVal() => type == 3 ? (valOrOff & 0xFFFF) : valOrOff;
            uint[] ReadArray()
            {
                if (count == 1) return [ReadVal()];
                if (type == 3 && count == 2) return [valOrOff & 0xFFFF, (valOrOff >> 16) & 0xFFFF];
                var arr = new uint[count];
                fs.Position = valOrOff;
                for (int k = 0; k < count; k++) arr[k] = type == 3 ? r.ReadUInt16() : r.ReadUInt32();
                return arr;
            }

            switch (tag)
            {
                case 256: width = (int)ReadVal(); break;
                case 257: height = (int)ReadVal(); break;
                case 258: bits = (int)ReadVal(); break;
                case 259: compression = (int)ReadVal(); break;
                case 262: photometric = (int)ReadVal(); break;
                case 273: stripOffsets = ReadArray(); break;
                case 277: samplesPerPixel = (int)ReadVal(); break;
                case 278: rowsPerStrip = (int)ReadVal(); break;
                case 279: stripByteCounts = ReadArray(); break;
                case 339: sampleFormat = (int)ReadVal(); break;
            }
            fs.Position = next;
        }

        if (samplesPerPixel != 1)
            throw new NotSupportedException($"TIFF must be single-channel grayscale (found SamplesPerPixel={samplesPerPixel}).");
        if (bits != 16 || compression != 1 || sampleFormat != 1)
            throw new NotSupportedException($"TIFF must be uncompressed unsigned 16-bit grayscale (found bits={bits}, compression={compression}, sampleFormat={sampleFormat}).");
        if (photometric != 0 && photometric != 1)
            throw new NotSupportedException($"Unsupported TIFF PhotometricInterpretation={photometric}; expected BlackIsZero (1) or WhiteIsZero (0).");
        if (width <= 0 || height <= 0 || stripOffsets.Length == 0)
            throw new InvalidDataException("Incomplete TIFF metadata.");
        if (rowsPerStrip <= 0) rowsPerStrip = height;

        var samples = new ushort[(long)width * height];
        byte[] rowBuf = new byte[width * 2];
        int row = 0;
        for (int s = 0; s < stripOffsets.Length && row < height; s++)
        {
            fs.Position = stripOffsets[s];
            int stripRows = Math.Min(rowsPerStrip, height - row);
            for (int rIdx = 0; rIdx < stripRows; rIdx++, row++)
            {
                int got = fs.Read(rowBuf, 0, rowBuf.Length);
                if (got < rowBuf.Length) throw new EndOfStreamException("Unexpected end of TIFF strip.");
                int dstBase = row * width;
                for (int x = 0; x < width; x++)
                {
                    ushort v = BinaryPrimitives.ReadUInt16LittleEndian(rowBuf.AsSpan(x * 2, 2));
                    samples[dstBase + x] = photometric == 0 ? (ushort)(65535 - v) : v;
                }
            }
        }
        return (width, height, samples);
    }

    /// <summary>
    /// Streams a 16385 x 16385 uncompressed 16-bit little-endian grayscale TIFF to disk in 64-row bands,
    /// bilinearly upsampling from (srcW, srcH) so peak RAM stays tiny.
    /// </summary>
    public static void WriteFullmapTiff16Banded(
        string outPath, int srcW, int srcH, ushort[] src, Action<int, int>? onProgress = null)
    {
        const int dstSize = 16385;
        const int rowsPerStrip = 64;
        int stripCount = (dstSize + rowsPerStrip - 1) / rowsPerStrip;

        // Header (8) + IFD (2 + 11*12 + 4 = 138) + stripOffsets (stripCount*4) + stripByteCounts (stripCount*4)
        const int ifdOffset = 8;
        const int ifdEntryCount = 11;
        int offsetsTablePos = ifdOffset + 2 + ifdEntryCount * 12 + 4;
        int countsTablePos = offsetsTablePos + stripCount * 4;
        int dataStart = countsTablePos + stripCount * 4;

        var stripOffsets = new uint[stripCount];
        var stripCounts = new uint[stripCount];
        long cur = dataStart;
        for (int s = 0; s < stripCount; s++)
        {
            int rows = Math.Min(rowsPerStrip, dstSize - s * rowsPerStrip);
            uint bytes = (uint)(rows * dstSize * 2);
            stripOffsets[s] = checked((uint)cur);
            stripCounts[s] = bytes;
            cur += bytes;
        }

        using var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        using var w = new BinaryWriter(fs);

        // TIFF little-endian header
        w.Write((ushort)0x4949); // "II"
        w.Write((ushort)42);
        w.Write((uint)ifdOffset);

        void Tag(ushort id, ushort type, uint count, uint val)
        {
            w.Write(id); w.Write(type); w.Write(count); w.Write(val);
        }

        // 11 standard tags in ascending tag-ID order
        w.Write((ushort)ifdEntryCount);
        Tag(256, 4, 1, dstSize);                         // ImageWidth
        Tag(257, 4, 1, dstSize);                         // ImageLength
        Tag(258, 3, 1, 16);                              // BitsPerSample
        Tag(259, 3, 1, 1);                               // Compression = None
        Tag(262, 3, 1, 1);                               // PhotometricInterpretation = BlackIsZero
        Tag(273, 4, (uint)stripCount, (uint)offsetsTablePos); // StripOffsets
        Tag(277, 3, 1, 1);                               // SamplesPerPixel
        Tag(278, 4, 1, rowsPerStrip);                    // RowsPerStrip
        Tag(279, 4, (uint)stripCount, (uint)countsTablePos);  // StripByteCounts
        Tag(284, 3, 1, 1);                               // PlanarConfiguration = Chunky
        Tag(339, 3, 1, 1);                               // SampleFormat = Unsigned integer
        w.Write((uint)0);                                // Next IFD = 0

        foreach (uint off in stripOffsets) w.Write(off);
        foreach (uint cnt in stripCounts) w.Write(cnt);

        // Precompute X interpolation indices & weights
        var x0 = new int[dstSize];
        var x1 = new int[dstSize];
        var fx = new float[dstSize];
        double scaleX = srcW > 1 ? (double)(srcW - 1) / (dstSize - 1) : 0;
        double scaleY = srcH > 1 ? (double)(srcH - 1) / (dstSize - 1) : 0;
        for (int x = 0; x < dstSize; x++)
        {
            double sx = x * scaleX;
            int ix = (int)sx;
            x0[x] = Math.Min(ix, srcW - 1);
            x1[x] = Math.Min(ix + 1, srcW - 1);
            fx[x] = (float)(sx - ix);
        }

        byte[] stripBuf = new byte[rowsPerStrip * dstSize * 2];
        for (int s = 0; s < stripCount; s++)
        {
            int yStart = s * rowsPerStrip;
            int rows = Math.Min(rowsPerStrip, dstSize - yStart);
            Parallel.For(0, rows, rIdx =>
            {
                int y = yStart + rIdx;
                double sy = y * scaleY;
                int iy = (int)sy;
                int y0 = Math.Min(iy, srcH - 1);
                int y1 = Math.Min(iy + 1, srcH - 1);
                float fy = (float)(sy - iy);
                int row0 = y0 * srcW;
                int row1 = y1 * srcW;
                int dstOff = rIdx * dstSize * 2;
                var span = stripBuf.AsSpan(dstOff, dstSize * 2);

                for (int x = 0; x < dstSize; x++)
                {
                    float a = src[row0 + x0[x]];
                    float b = src[row0 + x1[x]];
                    float c = src[row1 + x0[x]];
                    float d = src[row1 + x1[x]];
                    float top = a + (b - a) * fx[x];
                    float bot = c + (d - c) * fx[x];
                    int val = (int)MathF.Round(top + (bot - top) * fy);
                    if (val < 0) val = 0; else if (val > 65535) val = 65535;
                    BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(x * 2, 2), (ushort)val);
                }
            });

            fs.Write(stripBuf, 0, rows * dstSize * 2);
            onProgress?.Invoke(s + 1, stripCount);
        }
    }
}
