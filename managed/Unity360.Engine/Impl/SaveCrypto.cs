using System;
using System.IO;
using System.Security.Cryptography;

namespace Unity360.Engine
{
    /// <summary>
    /// AES (FIPS-197, 128/192/256-bit keys) in CBC mode with PKCS7 padding, in managed code: the cipher the game's save
    /// writer gets from Aes.Create() (MMJsonDataReadWriter: a 16-byte key and the IV stored at the file's start), which
    /// is a PlatformNotSupported stub on wasi. The same bytes as the BCL's, so saves move between the Steam game and
    /// the port; the JIT player checks that against the BCL once (SelfCheck).
    /// </summary>
    public static class SaveCrypto
    {
        static readonly byte[] S = new byte[256], Si = new byte[256];
        static readonly uint[] Te0 = new uint[256], Te1 = new uint[256], Te2 = new uint[256], Te3 = new uint[256];
        static readonly uint[] Td0 = new uint[256], Td1 = new uint[256], Td2 = new uint[256], Td3 = new uint[256];

        static int Mul(int a, int b)
        {
            int r = 0;
            while (b != 0)
            {
                if ((b & 1) != 0) r ^= a;
                a = (a << 1) ^ ((a & 0x80) != 0 ? 0x11B : 0);
                b >>= 1;
            }
            return r & 0xFF;
        }

        static uint Ror8(uint x) => (x >> 8) | (x << 24);

        static SaveCrypto()
        {
            // the S-box: the multiplicative inverse in GF(2^8) (walked as powers of 3), then the affine map
            int p = 1, q = 1;
            do
            {
                p = (p ^ (p << 1) ^ ((p & 0x80) != 0 ? 0x1B : 0)) & 0xFF;
                q ^= q << 1; q ^= q << 2; q ^= q << 4; q &= 0xFF;
                if ((q & 0x80) != 0) q ^= 0x09;
                int x = q ^ Rol8(q, 1) ^ Rol8(q, 2) ^ Rol8(q, 3) ^ Rol8(q, 4);
                S[p] = (byte)(x ^ 0x63);
            } while (p != 1);
            S[0] = 0x63;
            for (int i = 0; i < 256; i++) Si[S[i]] = (byte)i;
            for (int i = 0; i < 256; i++)
            {
                int s = S[i], si = Si[i];
                uint te = (uint)(Mul(s, 2) << 24 | s << 16 | s << 8 | Mul(s, 3));
                Te0[i] = te; Te1[i] = Ror8(te); Te2[i] = Ror8(Te1[i]); Te3[i] = Ror8(Te2[i]);
                uint td = (uint)(Mul(si, 14) << 24 | Mul(si, 9) << 16 | Mul(si, 13) << 8 | Mul(si, 11));
                Td0[i] = td; Td1[i] = Ror8(td); Td2[i] = Ror8(Td1[i]); Td3[i] = Ror8(Td2[i]);
            }
        }

        static int Rol8(int x, int n) => ((x << n) | (x >> (8 - n))) & 0xFF;

        static uint SubWord(uint w) => (uint)(S[w >> 24] << 24 | S[(w >> 16) & 255] << 16 | S[(w >> 8) & 255] << 8 | S[w & 255]);

        /// <summary>The cipher's round keys for one key: encryption's, and the equivalent inverse cipher's.</summary>
        public sealed class Key
        {
            public readonly int Rounds;
            public readonly uint[] Enc, Dec;

            public Key(byte[] key)
            {
                if (key == null || (key.Length != 16 && key.Length != 24 && key.Length != 32))
                    throw new ArgumentException("AES key of " + (key == null ? "null" : key.Length + " bytes"));
                int nk = key.Length / 4;
                Rounds = nk + 6;
                int words = 4 * (Rounds + 1);
                Enc = new uint[words];
                for (int i = 0; i < nk; i++)
                    Enc[i] = (uint)(key[4 * i] << 24 | key[4 * i + 1] << 16 | key[4 * i + 2] << 8 | key[4 * i + 3]);
                uint rcon = 0x01;
                for (int i = nk; i < words; i++)
                {
                    uint t = Enc[i - 1];
                    if (i % nk == 0)
                    {
                        t = SubWord((t << 8) | (t >> 24)) ^ (rcon << 24);
                        rcon = (uint)Mul((int)rcon, 2);
                    }
                    else if (nk > 6 && i % nk == 4) t = SubWord(t);
                    Enc[i] = Enc[i - nk] ^ t;
                }
                Dec = new uint[words];
                for (int j = 0; j < 4; j++)
                {
                    Dec[j] = Enc[4 * Rounds + j];
                    Dec[4 * Rounds + j] = Enc[j];
                }
                for (int r = 1; r < Rounds; r++)
                    for (int j = 0; j < 4; j++)
                    {
                        uint w = Enc[4 * (Rounds - r) + j];
                        Dec[4 * r + j] = Td0[S[w >> 24]] ^ Td1[S[(w >> 16) & 255]] ^ Td2[S[(w >> 8) & 255]] ^ Td3[S[w & 255]];
                    }
            }
        }

        static uint Load(byte[] b, int at) => (uint)(b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3]);

        static void Store(byte[] b, int at, uint w)
        {
            b[at] = (byte)(w >> 24); b[at + 1] = (byte)(w >> 16); b[at + 2] = (byte)(w >> 8); b[at + 3] = (byte)w;
        }

        /// <summary>One block, in place (16 bytes at at).</summary>
        public static void EncryptBlock(Key k, byte[] b, int at)
        {
            uint[] rk = k.Enc;
            uint s0 = Load(b, at) ^ rk[0], s1 = Load(b, at + 4) ^ rk[1], s2 = Load(b, at + 8) ^ rk[2], s3 = Load(b, at + 12) ^ rk[3];
            int r = 4;
            for (int round = 1; round < k.Rounds; round++, r += 4)
            {
                uint t0 = Te0[s0 >> 24] ^ Te1[(s1 >> 16) & 255] ^ Te2[(s2 >> 8) & 255] ^ Te3[s3 & 255] ^ rk[r];
                uint t1 = Te0[s1 >> 24] ^ Te1[(s2 >> 16) & 255] ^ Te2[(s3 >> 8) & 255] ^ Te3[s0 & 255] ^ rk[r + 1];
                uint t2 = Te0[s2 >> 24] ^ Te1[(s3 >> 16) & 255] ^ Te2[(s0 >> 8) & 255] ^ Te3[s1 & 255] ^ rk[r + 2];
                uint t3 = Te0[s3 >> 24] ^ Te1[(s0 >> 16) & 255] ^ Te2[(s1 >> 8) & 255] ^ Te3[s2 & 255] ^ rk[r + 3];
                s0 = t0; s1 = t1; s2 = t2; s3 = t3;
            }
            Store(b, at, (uint)(S[s0 >> 24] << 24 | S[(s1 >> 16) & 255] << 16 | S[(s2 >> 8) & 255] << 8 | S[s3 & 255]) ^ rk[r]);
            Store(b, at + 4, (uint)(S[s1 >> 24] << 24 | S[(s2 >> 16) & 255] << 16 | S[(s3 >> 8) & 255] << 8 | S[s0 & 255]) ^ rk[r + 1]);
            Store(b, at + 8, (uint)(S[s2 >> 24] << 24 | S[(s3 >> 16) & 255] << 16 | S[(s0 >> 8) & 255] << 8 | S[s1 & 255]) ^ rk[r + 2]);
            Store(b, at + 12, (uint)(S[s3 >> 24] << 24 | S[(s0 >> 16) & 255] << 16 | S[(s1 >> 8) & 255] << 8 | S[s2 & 255]) ^ rk[r + 3]);
        }

        /// <summary>One block, in place (16 bytes at at).</summary>
        public static void DecryptBlock(Key k, byte[] b, int at)
        {
            uint[] rk = k.Dec;
            uint s0 = Load(b, at) ^ rk[0], s1 = Load(b, at + 4) ^ rk[1], s2 = Load(b, at + 8) ^ rk[2], s3 = Load(b, at + 12) ^ rk[3];
            int r = 4;
            for (int round = 1; round < k.Rounds; round++, r += 4)
            {
                uint t0 = Td0[s0 >> 24] ^ Td1[(s3 >> 16) & 255] ^ Td2[(s2 >> 8) & 255] ^ Td3[s1 & 255] ^ rk[r];
                uint t1 = Td0[s1 >> 24] ^ Td1[(s0 >> 16) & 255] ^ Td2[(s3 >> 8) & 255] ^ Td3[s2 & 255] ^ rk[r + 1];
                uint t2 = Td0[s2 >> 24] ^ Td1[(s1 >> 16) & 255] ^ Td2[(s0 >> 8) & 255] ^ Td3[s3 & 255] ^ rk[r + 2];
                uint t3 = Td0[s3 >> 24] ^ Td1[(s2 >> 16) & 255] ^ Td2[(s1 >> 8) & 255] ^ Td3[s0 & 255] ^ rk[r + 3];
                s0 = t0; s1 = t1; s2 = t2; s3 = t3;
            }
            Store(b, at, (uint)(Si[s0 >> 24] << 24 | Si[(s3 >> 16) & 255] << 16 | Si[(s2 >> 8) & 255] << 8 | Si[s1 & 255]) ^ rk[r]);
            Store(b, at + 4, (uint)(Si[s1 >> 24] << 24 | Si[(s0 >> 16) & 255] << 16 | Si[(s3 >> 8) & 255] << 8 | Si[s2 & 255]) ^ rk[r + 1]);
            Store(b, at + 8, (uint)(Si[s2 >> 24] << 24 | Si[(s1 >> 16) & 255] << 16 | Si[(s0 >> 8) & 255] << 8 | Si[s3 & 255]) ^ rk[r + 2]);
            Store(b, at + 12, (uint)(Si[s3 >> 24] << 24 | Si[(s2 >> 16) & 255] << 16 | Si[(s1 >> 8) & 255] << 8 | Si[s0 & 255]) ^ rk[r + 3]);
        }

        /// <summary>Plain text to CBC cipher text with PKCS7 padding (always 1-16 bytes of it).</summary>
        public static byte[] EncryptCbc(Key k, byte[] iv, byte[] data, int offset, int count)
        {
            int pad = 16 - count % 16;
            var o = new byte[count + pad];
            Buffer.BlockCopy(data, offset, o, 0, count);
            for (int i = count; i < o.Length; i++) o[i] = (byte)pad;
            var prev = (byte[])iv.Clone();
            for (int at = 0; at < o.Length; at += 16)
            {
                for (int i = 0; i < 16; i++) o[at + i] ^= prev[i];
                EncryptBlock(k, o, at);
                Buffer.BlockCopy(o, at, prev, 0, 16);
            }
            return o;
        }

        /// <summary>CBC cipher text to plain text, its PKCS7 padding checked and taken off (InvalidDataException if bad,
        /// where the BCL throws its CryptographicException: the game catches either as an Exception).</summary>
        public static byte[] DecryptCbc(Key k, byte[] iv, byte[] data, int offset, int count)
        {
            if (count == 0 || count % 16 != 0) throw new InvalidDataException("AES-CBC: cipher text of " + count + " bytes is not whole blocks");
            var o = new byte[count];
            Buffer.BlockCopy(data, offset, o, 0, count);
            var prev = (byte[])iv.Clone();
            var cur = new byte[16];
            for (int at = 0; at < count; at += 16)
            {
                Buffer.BlockCopy(o, at, cur, 0, 16);
                DecryptBlock(k, o, at);
                for (int i = 0; i < 16; i++) o[at + i] ^= prev[i];
                Buffer.BlockCopy(cur, 0, prev, 0, 16);
            }
            int pad = o[count - 1];
            if (pad < 1 || pad > 16) throw new InvalidDataException("AES-CBC: padding is invalid");
            for (int i = count - pad; i < count; i++)
                if (o[i] != pad) throw new InvalidDataException("AES-CBC: padding is invalid");
            Array.Resize(ref o, count - pad);
            return o;
        }

        /// <summary>The ICryptoTransform the game's CreateEncryptor/CreateDecryptor get (CBC, PKCS7).</summary>
        public sealed class CbcTransform : ICryptoTransform
        {
            public readonly Key Key;
            public readonly byte[] IV;
            public readonly bool Encrypting;
            byte[] chain;
            byte[]? held;   // decrypting: the last block, kept until the final block (it carries the padding)

            public CbcTransform(byte[] key, byte[] iv, bool encrypting)
            {
                if (iv == null || iv.Length != 16) throw new ArgumentException("AES IV of " + (iv == null ? "null" : iv.Length + " bytes"));
                Key = new Key(key);
                IV = (byte[])iv.Clone();
                chain = (byte[])iv.Clone();
                Encrypting = encrypting;
            }

            public int InputBlockSize => 16;
            public int OutputBlockSize => 16;
            public bool CanTransformMultipleBlocks => true;
            public bool CanReuseTransform => false;

            public int TransformBlock(byte[] input, int offset, int count, byte[] output, int outOffset)
            {
                if (count % 16 != 0) throw new ArgumentException("whole blocks only");
                int written = 0;
                if (Encrypting)
                {
                    for (int at = 0; at < count; at += 16)
                    {
                        for (int i = 0; i < 16; i++) output[outOffset + at + i] = (byte)(input[offset + at + i] ^ chain[i]);
                        EncryptBlock(Key, output, outOffset + at);
                        Buffer.BlockCopy(output, outOffset + at, chain, 0, 16);
                    }
                    return count;
                }
                for (int at = 0; at < count; at += 16)
                {
                    if (held != null) { DecryptHeld(output, outOffset + written); written += 16; }
                    held = new byte[16];
                    Buffer.BlockCopy(input, offset + at, held, 0, 16);
                }
                return written;
            }

            void DecryptHeld(byte[] output, int at)
            {
                var block = (byte[])held!.Clone();
                DecryptBlock(Key, block, 0);
                for (int i = 0; i < 16; i++) output[at + i] = (byte)(block[i] ^ chain[i]);
                chain = held;
                held = null;
            }

            public byte[] TransformFinalBlock(byte[] input, int offset, int count)
            {
                if (Encrypting)
                {
                    var o = EncryptCbc(Key, chain, input, offset, count);
                    chain = (byte[])IV.Clone();
                    return o;
                }
                var all = new byte[(held != null ? 16 : 0) + count];
                if (held != null) Buffer.BlockCopy(held, 0, all, 0, 16);
                Buffer.BlockCopy(input, offset, all, held != null ? 16 : 0, count);
                held = null;
                var plain = all.Length == 0 ? Array.Empty<byte>() : DecryptCbc(Key, chain, all, 0, all.Length);
                chain = (byte[])IV.Clone();
                return plain;
            }

            public void Dispose() { }
        }

        /// <summary>
        /// The CryptoStream the game's save writer makes (the patcher retypes its CryptoStream locals to this): writing,
        /// the plain text is kept and encrypted whole when the stream closes; reading, the rest of the inner stream is
        /// decrypted at the first read. Saves are a few hundred KB. Closing it closes the inner stream, as CryptoStream's
        /// default (leaveOpen false) does.
        /// </summary>
        public sealed class CbcStream : Stream
        {
            readonly Stream inner;
            readonly CbcTransform transform;
            readonly bool writing;
            MemoryStream? plain;
            bool done;

            public CbcStream(Stream inner, CbcTransform transform, bool writing)
            {
                this.inner = inner;
                this.transform = transform;
                this.writing = writing;
                if (writing) plain = new MemoryStream();
            }

            public override bool CanRead => !writing && !done;
            public override bool CanWrite => writing && !done;
            public override bool CanSeek => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Flush() { }

            public override void Write(byte[] buffer, int offset, int count)
            {
                if (!writing || done) throw new NotSupportedException("stream not writable");
                plain!.Write(buffer, offset, count);
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (writing) throw new NotSupportedException("stream not readable");
                if (plain == null)
                {
                    var cipher = new MemoryStream();
                    inner.CopyTo(cipher);
                    var bytes = cipher.ToArray();
                    plain = new MemoryStream(bytes.Length == 0 ? Array.Empty<byte>() : DecryptCbc(transform.Key, transform.IV, bytes, 0, bytes.Length), false);
                }
                return plain.Read(buffer, offset, count);
            }

            /// <summary>CryptoStream.FlushFinalBlock: the cipher text written (once).</summary>
            public void FlushFinalBlock()
            {
                if (!writing || done) return;
                done = true;
                var data = plain!.ToArray();
                var cipher = EncryptCbc(transform.Key, transform.IV, data, 0, data.Length);
                inner.Write(cipher, 0, cipher.Length);
                inner.Flush();
            }

            protected override void Dispose(bool disposing)
            {
                try
                {
                    if (disposing)
                    {
                        FlushFinalBlock();
                        done = true;
                        inner.Dispose();
                    }
                }
                finally { base.Dispose(disposing); }
            }
        }

        static bool checkedOnce;

        /// <summary>On Windows (the JIT player), once: these against the BCL's AES-CBC, both ways, so a slip shows in the log.</summary>
        public static void SelfCheck()
        {
            if (checkedOnce || !OperatingSystem.IsWindows()) return;
            checkedOnce = true;
            bool ok = true;
            var rnd = new Random(1234);
            foreach (int keyLen in new[] { 16, 24, 32 })
                foreach (int len in new[] { 0, 1, 15, 16, 17, 31, 32, 33, 100, 1000, 4099 })
                {
                    var key = new byte[keyLen]; var iv = new byte[16]; var data = new byte[len];
                    rnd.NextBytes(key); rnd.NextBytes(iv); rnd.NextBytes(data);
                    using var aes = System.Security.Cryptography.Aes.Create();
                    aes.Key = key;
                    var want = aes.EncryptCbc(data, iv, PaddingMode.PKCS7);
                    var got = EncryptCbc(new Key(key), iv, data, 0, data.Length);
                    ok &= want.AsSpan().SequenceEqual(got);
                    ok &= DecryptCbc(new Key(key), iv, want, 0, want.Length).AsSpan().SequenceEqual(data);
                    // the streams, as the save writer uses them
                    var file = new MemoryStream();
                    using (var cs = new CbcStream(file, new CbcTransform(key, iv, true), true)) cs.Write(data, 0, data.Length);
                    ok &= file.ToArray().AsSpan().SequenceEqual(want);
                    var back = new MemoryStream();
                    using (var cs = new CbcStream(new MemoryStream(want), new CbcTransform(key, iv, false), false)) cs.CopyTo(back);
                    ok &= back.ToArray().AsSpan().SequenceEqual(data);
                    // the transform's block interface against the BCL's decryptor
                    using var dec = aes.CreateDecryptor(key, iv);
                    var t = new CbcTransform(key, iv, false);
                    var buf = new byte[want.Length];
                    int n = t.TransformBlock(want, 0, want.Length, buf, 0);
                    var tail = t.TransformFinalBlock(want, 0, 0);
                    var joined = new byte[n + tail.Length];
                    Buffer.BlockCopy(buf, 0, joined, 0, n);
                    Buffer.BlockCopy(tail, 0, joined, n, tail.Length);
                    ok &= joined.AsSpan().SequenceEqual(dec.TransformFinalBlock(want, 0, want.Length));
                }
            Log.Line(ok ? "SAVECRYPTO self-check ok (AES-128/192/256 CBC PKCS7 match the BCL)" : "SAVECRYPTO self-check FAILED: managed AES differs from the BCL");
        }
    }
}
