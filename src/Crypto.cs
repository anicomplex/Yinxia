// 加密原语：
//   AesGcm  —— AES-256-GCM，直接调用 Windows 自带的 CNG，不自己实现算法
//   Scrypt  —— RFC 7914，把密码变成密钥；每次尝试要占 128 MB 内存，专门用来拖慢暴力破解
using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace HideBox
{
    internal static class Rand
    {
        public static byte[] Bytes(int n)
        {
            byte[] b = new byte[n];
            using (RandomNumberGenerator g = RandomNumberGenerator.Create()) g.GetBytes(b);
            return b;
        }

        public static string Hex(int bytes)
        {
            return BitConverter.ToString(Bytes(bytes)).Replace("-", "").ToLowerInvariant();
        }
    }

    internal sealed unsafe class AesGcm : IDisposable
    {
        public const int TagSize = 16, NonceSize = 12, KeySize = 32;

        static readonly IntPtr algorithm = OpenAlgorithm();
        IntPtr key;

        static IntPtr OpenAlgorithm()
        {
            IntPtr a;
            Check(Native.BCryptOpenAlgorithmProvider(out a, "AES", null, 0));
            byte[] mode = Encoding.Unicode.GetBytes("ChainingModeGCM\0");
            Check(Native.BCryptSetProperty(a, "ChainingMode", mode, mode.Length, 0));
            return a;
        }

        static void Check(int status)
        {
            if (status < 0) throw new CryptographicException("CNG 0x" + status.ToString("X8"));
        }

        public AesGcm(byte[] secret)
        {
            if (secret == null || secret.Length != KeySize) throw new ArgumentException("key");
            Check(Native.BCryptGenerateSymmetricKey(algorithm, out key, IntPtr.Zero, 0, secret, secret.Length, 0));
        }

        public void Dispose()
        {
            if (key != IntPtr.Zero) { Native.BCryptDestroyKey(key); key = IntPtr.Zero; }
        }

        // 密文写到 dst[0..len)，紧跟 16 字节校验码。
        public void Encrypt(byte[] nonce, byte[] src, int len, byte[] dst, byte[] aad)
        {
            if (nonce.Length != NonceSize || src.Length < len || dst.Length < len + TagSize) throw new ArgumentException();
            int done;
            fixed (byte* n = nonce, s = Pin(src), d = dst, a = Pin(aad))
            {
                Native.AuthInfo info = Info(n, a, aad, d + len);
                Check(Native.BCryptEncrypt(key, (IntPtr)s, len, ref info, IntPtr.Zero, 0, (IntPtr)d, len, out done, 0));
            }
            if (done != len) throw new CryptographicException("short encrypt");
        }

        // src 是密文加 16 字节校验码。校验不通过返回 false，此时 dst 内容不可用。
        public bool Decrypt(byte[] nonce, byte[] src, int len, byte[] dst, byte[] aad)
        {
            if (nonce.Length != NonceSize || src.Length < len + TagSize || dst.Length < len) throw new ArgumentException();
            int done, status;
            fixed (byte* n = nonce, s = src, d = Pin(dst), a = Pin(aad))
            {
                Native.AuthInfo info = Info(n, a, aad, s + len);
                status = Native.BCryptDecrypt(key, (IntPtr)s, len, ref info, IntPtr.Zero, 0, (IntPtr)d, len, out done, 0);
            }
            if (status == Native.STATUS_AUTH_TAG_MISMATCH) return false;
            Check(status);
            return done == len;
        }

        static readonly byte[] one = new byte[1];

        // fixed 对空数组得到空指针，CNG 不接受，所以给它一个占位数组。
        static byte[] Pin(byte[] b) { return b == null || b.Length == 0 ? one : b; }

        static Native.AuthInfo Info(byte* nonce, byte* aadPtr, byte[] aad, byte* tag)
        {
            Native.AuthInfo i = new Native.AuthInfo();
            i.cbSize = Marshal.SizeOf(typeof(Native.AuthInfo));
            i.dwInfoVersion = 1;
            i.pbNonce = (IntPtr)nonce; i.cbNonce = NonceSize;
            if (aad != null && aad.Length > 0) { i.pbAuthData = (IntPtr)aadPtr; i.cbAuthData = aad.Length; }
            i.pbTag = (IntPtr)tag; i.cbTag = TagSize;
            return i;
        }
    }

    // 小块数据（索引、清单、密钥）的加密封装：随机 nonce(12) + 密文 + 校验码(16)。
    internal static class Seal
    {
        public static byte[] Wrap(byte[] key, byte[] data, byte[] aad)
        {
            byte[] nonce = Rand.Bytes(AesGcm.NonceSize);
            byte[] ct = new byte[data.Length + AesGcm.TagSize];
            using (AesGcm g = new AesGcm(key)) g.Encrypt(nonce, data, data.Length, ct, aad);
            byte[] all = new byte[nonce.Length + ct.Length];
            Buffer.BlockCopy(nonce, 0, all, 0, nonce.Length);
            Buffer.BlockCopy(ct, 0, all, nonce.Length, ct.Length);
            return all;
        }

        public static byte[] Unwrap(byte[] key, byte[] sealedData, byte[] aad)
        {
            int n = sealedData.Length - AesGcm.NonceSize - AesGcm.TagSize;
            if (n < 0) return null;
            byte[] nonce = new byte[AesGcm.NonceSize];
            Buffer.BlockCopy(sealedData, 0, nonce, 0, nonce.Length);
            byte[] ct = new byte[n + AesGcm.TagSize];
            Buffer.BlockCopy(sealedData, nonce.Length, ct, 0, ct.Length);
            byte[] data = new byte[n];
            using (AesGcm g = new AesGcm(key))
                return g.Decrypt(nonce, ct, n, data, aad) ? data : null;
        }

        // 从主密钥派生出各用途的子密钥，避免同一把密钥用在不同地方。
        public static byte[] SubKey(byte[] master, string purpose)
        {
            using (HMACSHA256 h = new HMACSHA256(master)) return h.ComputeHash(Encoding.UTF8.GetBytes(purpose));
        }
    }

    internal static unsafe class Scrypt
    {
        public static byte[] Derive(byte[] password, byte[] salt, int logN, int r, int p, int length)
        {
            if (logN < 1 || logN > 24 || r < 1 || r > 64 || p < 1 || p > 64) throw new ArgumentException("scrypt");
            int n = 1 << logN, block = 128 * r;
            byte[] b = Pbkdf2Once(password, salt, p * block);
            IntPtr v = Marshal.AllocHGlobal(new IntPtr((long)n * block));
            IntPtr xy = Marshal.AllocHGlobal(2 * block);
            try
            {
                fixed (byte* bp = b)
                    for (int i = 0; i < p; i++) Mix((uint*)(bp + i * block), r, n, (uint*)v, (uint*)xy);
                return Pbkdf2Once(password, b, length);
            }
            finally
            {
                Marshal.FreeHGlobal(v);
                Marshal.FreeHGlobal(xy);
                Array.Clear(b, 0, b.Length);
            }
        }

        // PBKDF2-HMAC-SHA256，迭代 1 次（scrypt 规定如此，强度来自中间的 Mix）。
        static byte[] Pbkdf2Once(byte[] password, byte[] salt, int length)
        {
            byte[] result = new byte[length];
            byte[] input = new byte[salt.Length + 4];
            Buffer.BlockCopy(salt, 0, input, 0, salt.Length);
            using (HMACSHA256 h = new HMACSHA256(password))
                for (int i = 1, at = 0; at < length; i++, at += 32)
                {
                    input[salt.Length] = (byte)(i >> 24); input[salt.Length + 1] = (byte)(i >> 16);
                    input[salt.Length + 2] = (byte)(i >> 8); input[salt.Length + 3] = (byte)i;
                    Buffer.BlockCopy(h.ComputeHash(input), 0, result, at, Math.Min(32, length - at));
                }
            return result;
        }

        static void Mix(uint* b, int r, int n, uint* v, uint* xy)
        {
            int words = 32 * r;
            uint* x = xy, y = xy + words;
            Copy(x, b, words);
            for (int i = 0; i < n; i++)
            {
                Copy(v + (long)i * words, x, words);
                BlockMix(x, y, r);
                uint* t = x; x = y; y = t;
            }
            for (int i = 0; i < n; i++)
            {
                uint j = x[words - 16] & (uint)(n - 1);
                Xor(x, v + (long)j * words, words);
                BlockMix(x, y, r);
                uint* t = x; x = y; y = t;
            }
            Copy(b, x, words);
        }

        static void BlockMix(uint* input, uint* output, int r)
        {
            uint* t = stackalloc uint[16];
            Copy(t, input + (2 * r - 1) * 16, 16);
            for (int i = 0; i < 2 * r; i++)
            {
                Xor(t, input + i * 16, 16);
                Salsa8(t);
                Copy(output + ((i & 1) == 0 ? i / 2 : r + i / 2) * 16, t, 16);
            }
        }

        static void Copy(uint* d, uint* s, int words)
        {
            ulong* a = (ulong*)d, b = (ulong*)s;
            for (int i = 0; i < words / 2; i++) a[i] = b[i];
        }

        static void Xor(uint* d, uint* s, int words)
        {
            ulong* a = (ulong*)d, b = (ulong*)s;
            for (int i = 0; i < words / 2; i++) a[i] ^= b[i];
        }

        static void Salsa8(uint* b)
        {
            uint x0 = b[0], x1 = b[1], x2 = b[2], x3 = b[3], x4 = b[4], x5 = b[5], x6 = b[6], x7 = b[7],
                 x8 = b[8], x9 = b[9], x10 = b[10], x11 = b[11], x12 = b[12], x13 = b[13], x14 = b[14], x15 = b[15], t;
            for (int i = 0; i < 4; i++)
            {
                t = x0 + x12; x4 ^= t << 7 | t >> 25; t = x4 + x0; x8 ^= t << 9 | t >> 23;
                t = x8 + x4; x12 ^= t << 13 | t >> 19; t = x12 + x8; x0 ^= t << 18 | t >> 14;
                t = x5 + x1; x9 ^= t << 7 | t >> 25; t = x9 + x5; x13 ^= t << 9 | t >> 23;
                t = x13 + x9; x1 ^= t << 13 | t >> 19; t = x1 + x13; x5 ^= t << 18 | t >> 14;
                t = x10 + x6; x14 ^= t << 7 | t >> 25; t = x14 + x10; x2 ^= t << 9 | t >> 23;
                t = x2 + x14; x6 ^= t << 13 | t >> 19; t = x6 + x2; x10 ^= t << 18 | t >> 14;
                t = x15 + x11; x3 ^= t << 7 | t >> 25; t = x3 + x15; x7 ^= t << 9 | t >> 23;
                t = x7 + x3; x11 ^= t << 13 | t >> 19; t = x11 + x7; x15 ^= t << 18 | t >> 14;

                t = x0 + x3; x1 ^= t << 7 | t >> 25; t = x1 + x0; x2 ^= t << 9 | t >> 23;
                t = x2 + x1; x3 ^= t << 13 | t >> 19; t = x3 + x2; x0 ^= t << 18 | t >> 14;
                t = x5 + x4; x6 ^= t << 7 | t >> 25; t = x6 + x5; x7 ^= t << 9 | t >> 23;
                t = x7 + x6; x4 ^= t << 13 | t >> 19; t = x4 + x7; x5 ^= t << 18 | t >> 14;
                t = x10 + x9; x11 ^= t << 7 | t >> 25; t = x11 + x10; x8 ^= t << 9 | t >> 23;
                t = x8 + x11; x9 ^= t << 13 | t >> 19; t = x9 + x8; x10 ^= t << 18 | t >> 14;
                t = x15 + x14; x12 ^= t << 7 | t >> 25; t = x12 + x15; x13 ^= t << 9 | t >> 23;
                t = x13 + x12; x14 ^= t << 13 | t >> 19; t = x14 + x13; x15 ^= t << 18 | t >> 14;
            }
            b[0] += x0; b[1] += x1; b[2] += x2; b[3] += x3; b[4] += x4; b[5] += x5; b[6] += x6; b[7] += x7;
            b[8] += x8; b[9] += x9; b[10] += x10; b[11] += x11; b[12] += x12; b[13] += x13; b[14] += x14; b[15] += x15;
        }
    }
}
