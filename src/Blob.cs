// 单个文件内容的加密存储。
// 每 1 MB 为一块，各自带校验码；块的序号和“是不是最后一块”都参与校验，所以截断、调换、篡改都能发现。
// 每个文件用独立的随机密钥，密钥存在加密的清单里。
using System;
using System.Collections.Concurrent;
using System.IO;

namespace HideBox
{
    internal sealed class DamagedException : HbException
    {
        public DamagedException(string message) : base(message) { }
    }

    internal static class Blob
    {
        public const int Chunk = 1 << 20;

        static readonly ConcurrentBag<byte[]> pool = new ConcurrentBag<byte[]>();

        public static byte[] Take()
        {
            byte[] b;
            return pool.TryTake(out b) ? b : new byte[Chunk + AesGcm.TagSize];
        }

        public static void Give(byte[] b) { if (b != null) pool.Add(b); }

        public static long Chunks(long size) { return size == 0 ? 1 : (size + Chunk - 1) / Chunk; }

        public static long LengthFor(long size) { return size + Chunks(size) * AesGcm.TagSize; }

        public static void Nonce(byte[] n, long index, bool last)
        {
            for (int i = 0; i < 8; i++) n[i] = (byte)(index >> (8 * i));
            n[8] = (byte)(last ? 1 : 0);
        }

        public static void Write(string path, byte[] key, Stream src, long size, Op op)
        {
            byte[] plain = Take(), cipher = Take(), nonce = new byte[AesGcm.NonceSize];
            try
            {
                using (AesGcm gcm = new AesGcm(key))
                using (FileStream dst = Fs.CreateNew(path, false))
                {
                    dst.SetLength(LengthFor(size));     // 先占好空间，不够的话马上就知道
                    long count = Chunks(size), left = size;
                    for (long i = 0; i < count; i++)
                    {
                        op.Check();
                        Fault.At("chunk");
                        int want = (int)Math.Min(Chunk, left);
                        if (Fs.ReadFull(src, plain, want) != want) throw new HbException("文件在读取过程中发生了变化，请稍后再试。");
                        Nonce(nonce, i, i == count - 1);
                        gcm.Encrypt(nonce, plain, want, cipher, null);
                        dst.Write(cipher, 0, want + AesGcm.TagSize);
                        left -= want;
                        op.Add(want);
                    }
                    Fs.Flush(dst, path);
                }
            }
            catch (IOException e) { throw Fs.Translate(e, path); }
            finally
            {
                Array.Clear(plain, 0, plain.Length);
                Give(plain); Give(cipher);
            }
        }

        // src 的内容和已经存好的加密副本是否一样：用同样的密钥和序号在内存里再加密一遍，只比较每块的校验码。
        // 不能靠文件时间判断——用内存映射方式写文件的程序，改了内容不一定更新时间。
        public static bool Matches(string path, byte[] key, Stream src, long size, Op op)
        {
            byte[] plain = Take(), cipher = Take(), nonce = new byte[AesGcm.NonceSize], tag = new byte[AesGcm.TagSize];
            try
            {
                if (src.Length != size || !Fs.Exists(path)) return false;
                using (AesGcm gcm = new AesGcm(key))
                using (FileStream f = Fs.OpenRead(path))
                {
                    if (f.Length != LengthFor(size)) return false;
                    long count = Chunks(size), left = size;
                    for (long i = 0; i < count; i++)
                    {
                        op.Check();
                        int want = (int)Math.Min(Chunk, left);
                        if (Fs.ReadFull(src, plain, want) != want) return false;
                        Nonce(nonce, i, i == count - 1);
                        gcm.Encrypt(nonce, plain, want, cipher, null);
                        f.Position = i * (Chunk + AesGcm.TagSize) + want;
                        if (Fs.ReadFull(f, tag, tag.Length) != tag.Length) return false;
                        for (int k = 0; k < tag.Length; k++) if (tag[k] != cipher[want + k]) return false;
                        left -= want;
                        op.Add(want);
                    }
                    return true;
                }
            }
            catch (IOException) { return false; }       // 读不出来就当作不一样，重新加密一份
            finally
            {
                Array.Clear(plain, 0, plain.Length);
                Give(plain); Give(cipher);
            }
        }

        // 完整解密一遍但不保存，用来确认存下来的内容确实能还原。
        public static void Verify(string path, byte[] key, long size, Op op)
        {
            using (BlobReader r = new BlobReader(path, key, size))
            {
                byte[] data; int n;
                while (r.Next(out data, out n)) { op.Check(); op.Add(n); }
            }
        }
    }

    internal sealed class BlobReader : IDisposable
    {
        readonly string path;
        readonly long count;
        readonly byte[] cipher = Blob.Take(), plain = Blob.Take(), nonce = new byte[AesGcm.NonceSize];
        FileStream file;
        AesGcm gcm;
        long index, left;
        int have, used;

        public BlobReader(string path, byte[] key, long size)
        {
            this.path = path;
            count = Blob.Chunks(size);
            left = size;
            try
            {
                if (!Fs.Exists(path)) throw new DamagedException("保险箱里缺少一个数据文件。");
                file = Fs.OpenRead(path);
                if (file.Length != Blob.LengthFor(size)) throw new DamagedException("保险箱里有一个数据文件的大小不对。");
                gcm = new AesGcm(key);
            }
            catch { Dispose(); throw; }
        }

        // 解出下一块。某一块损坏时抛出异常，但位置已经前移，可以接着解后面的块。
        public bool Next(out byte[] data, out int n)
        {
            data = plain; n = 0;
            if (index >= count) return false;
            int want = (int)Math.Min(Blob.Chunk, left);
            long i = index++;
            left -= want;
            bool ok;
            try
            {
                file.Position = i * (Blob.Chunk + AesGcm.TagSize);
                Blob.Nonce(nonce, i, i == count - 1);
                ok = Fs.ReadFull(file, cipher, want + AesGcm.TagSize) == want + AesGcm.TagSize
                    && gcm.Decrypt(nonce, cipher, want, plain, null);
            }
            catch (IOException) { ok = false; }     // 坏道
            if (!ok) throw new DamagedException("保险箱里有一个数据文件已损坏。");
            n = want;
            return true;
        }

        // 连续读取 count 个字节。遇到损坏的块返回 false，对应内容填零。
        public bool Read(byte[] dst, int length)
        {
            bool ok = true;
            for (int at = 0; at < length;)
            {
                if (used == have)
                {
                    byte[] d; int n;
                    used = 0;
                    try { if (!Next(out d, out n)) return false; have = n; }
                    catch (DamagedException)
                    {
                        ok = false;
                        have = index < count ? Blob.Chunk : (int)(LastSize());
                        Array.Clear(plain, 0, plain.Length);
                    }
                }
                int c = Math.Min(length - at, have - used);
                Buffer.BlockCopy(plain, used, dst, at, c);
                used += c; at += c;
            }
            return ok;
        }

        long LastSize() { return file.Length - (count - 1) * (Blob.Chunk + AesGcm.TagSize) - AesGcm.TagSize; }

        public void Dispose()
        {
            if (gcm != null) gcm.Dispose();
            if (file != null) file.Dispose();
            Array.Clear(plain, 0, plain.Length);
            Blob.Give(cipher); Blob.Give(plain);
        }
    }
}
