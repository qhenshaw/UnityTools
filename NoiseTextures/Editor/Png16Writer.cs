using System.IO;
using System.IO.Compression;
using System.Text;
using Unity.Collections;

namespace UnityTools.NoiseTextures
{
    /// <summary>
    /// Writes 16-bit-per-channel PNGs. Unity's encoder only writes 16 bits for single-channel images and quietly
    /// drops RGB and RGBA to 8 bits, so colour 16-bit PNGs (RGBA noise, normal maps) are written here instead.
    /// Each row uses PNG's Sub filter, which suits smooth noise, and the image data is zlib-compressed.
    /// </summary>
    static class Png16Writer
    {
        /// <summary>
        /// Encodes w × h pixels of 1 (gray), 3 (RGB) or 4 (RGBA) interleaved channels.
        /// Rows run bottom to top, like a Texture2D; PNG rows run top to bottom, so they're flipped on the way out.
        /// </summary>
        public static byte[] Encode(NativeArray<ushort> values, int w, int h, int channels)
        {
            int bpp = channels * 2;
            int stride = w * bpp;
            var filtered = new byte[(stride + 1) * h];
            var raw = new byte[stride];
            for (int row = 0; row < h; row++)
            {
                int src = (h - 1 - row) * w * channels;
                for (int i = 0; i < w * channels; i++)
                {
                    ushort v = values[src + i];
                    raw[i * 2] = (byte)(v >> 8); // PNG is big-endian.
                    raw[i * 2 + 1] = (byte)v;
                }
                int dst = row * (stride + 1);
                filtered[dst] = 1; // Sub: each byte minus the same byte of the pixel to its left.
                for (int i = 0; i < stride; i++)
                    filtered[dst + 1 + i] = (byte)(raw[i] - (i >= bpp ? raw[i - bpp] : 0));
            }

            using var png = new MemoryStream();
            png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, 0, 8);

            var header = new byte[13];
            WriteBigEndian(header, 0, (uint)w);
            WriteBigEndian(header, 4, (uint)h);
            header[8] = 16;                                                  // bits per channel
            header[9] = (byte)(channels == 1 ? 0 : channels == 3 ? 2 : 6);   // gray, RGB, RGBA
            // Compression, filter method and interlace stay 0.
            WriteChunk(png, "IHDR", header);
            WriteChunk(png, "IDAT", Zlib(filtered));
            WriteChunk(png, "IEND", new byte[0]);
            return png.ToArray();
        }

        /// <summary>zlib framing around a raw deflate stream: a 2-byte header, the data, then its Adler-32.</summary>
        static byte[] Zlib(byte[] data)
        {
            using var output = new MemoryStream();
            output.WriteByte(0x78);
            output.WriteByte(0x9C);
            using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
                deflate.Write(data, 0, data.Length);

            uint a = 1, b = 0;
            foreach (byte d in data)
            {
                a = (a + d) % 65521;
                b = (b + a) % 65521;
            }
            var adler = new byte[4];
            WriteBigEndian(adler, 0, (b << 16) | a);
            output.Write(adler, 0, 4);
            return output.ToArray();
        }

        static void WriteChunk(Stream png, string type, byte[] data)
        {
            var length = new byte[4];
            WriteBigEndian(length, 0, (uint)data.Length);
            png.Write(length, 0, 4);
            byte[] typeBytes = Encoding.ASCII.GetBytes(type);
            png.Write(typeBytes, 0, 4);
            png.Write(data, 0, data.Length);
            uint crc = Crc(Crc(0xFFFFFFFFu, typeBytes), data) ^ 0xFFFFFFFFu;
            var crcBytes = new byte[4];
            WriteBigEndian(crcBytes, 0, crc);
            png.Write(crcBytes, 0, 4);
        }

        static uint[] crcTable;

        static uint Crc(uint crc, byte[] data)
        {
            if (crcTable == null)
            {
                crcTable = new uint[256];
                for (uint n = 0; n < 256; n++)
                {
                    uint c = n;
                    for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                    crcTable[n] = c;
                }
            }
            foreach (byte d in data) crc = crcTable[(crc ^ d) & 0xFF] ^ (crc >> 8);
            return crc;
        }

        static void WriteBigEndian(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }
    }
}
