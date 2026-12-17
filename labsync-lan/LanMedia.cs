using System;
using System.Security.Cryptography;

namespace labsync_lan
{
    public static class LanMedia
    {
        public const int ChunkBytes = 32 * 1024;
        public const int ScreenFps = 2;
        public const int ScreenMaxWidth = 1024;
        public const int ScreenJpegQuality = 50;
        public const long MaxFileBytes = 1024L * 1024 * 1024;
        public const long MaxScreenFrameBytes = 4L * 1024 * 1024;
        public const int MaxChunksPerTransfer = 100000;

        public static int ChunkCount(long totalBytes)
        {
            if (totalBytes <= 0)
            {
                return 0;
            }
            var chunks = (totalBytes + ChunkBytes - 1) / ChunkBytes;
            if (chunks > MaxChunksPerTransfer)
            {
                return -1;
            }
            return (int)chunks;
        }

        public static string ToHex(byte[] hash)
        {
            if (hash == null || hash.Length == 0)
            {
                return string.Empty;
            }
            var chars = new char[hash.Length * 2];
            for (var i = 0; i < hash.Length; i++)
            {
                var value = hash[i];
                chars[i * 2] = "0123456789abcdef"[value >> 4];
                chars[i * 2 + 1] = "0123456789abcdef"[value & 0xF];
            }
            return new string(chars);
        }

        public static string Sha256Hex(byte[] data)
        {
            using (var sha = SHA256.Create())
            {
                return ToHex(sha.ComputeHash(data ?? new byte[0]));
            }
        }
    }
}
