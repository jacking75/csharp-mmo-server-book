using System.Security.Cryptography;

/// <summary>
/// 백업 파일 암호화. AES-256-CBC로 암호화하고 HMAC-SHA256을 붙인다(암호화 후 MAC).
///
/// 파일 형식: <c>"MMBK1"(5) | salt(16) | iv(16) | 암호문 | HMAC(32)</c>. HMAC은 앞의 모든 바이트에 대한 것이다.
/// 복호화는 HMAC을 <b>먼저</b> 검증한다 — 변조되었거나 키가 틀린 파일을 복호화하지 않고 거절한다.
/// 키는 암호구(환경변수)에서 PBKDF2로 만든다. 같은 암호구라도 파일마다 salt가 달라 키가 다르다.
/// 파일 전체를 메모리에 올리지 않고 스트림으로 처리한다 — 백업은 커질 수 있다.
/// </summary>
internal static class BackupCrypto
{
    private static readonly byte[] Magic = "MMBK1"u8.ToArray();
    private const int SaltBytes = 16;
    private const int IvBytes = 16;
    private const int MacBytes = 32;
    private const int Iterations = 600_000;

    public static void Encrypt(string sourcePath, string targetPath, string passphrase)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var iv = RandomNumberGenerator.GetBytes(IvBytes);
        var (encryptionKey, macKey) = DeriveKeys(passphrase, salt);

        using var mac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, macKey);
        using var output = File.Create(targetPath);

        var macOutput = new MacWritingStream(output, mac);
        macOutput.Write(Magic);
        macOutput.Write(salt);
        macOutput.Write(iv);

        using (var aes = Aes.Create())
        {
            aes.Key = encryptionKey;
            aes.IV = iv;
            using var input = File.OpenRead(sourcePath);

            // CryptoStream을 닫을 때 마지막 블록(패딩)이 쓰인다. 그 뒤에 MAC을 붙여야 하므로 안쪽 스트림은 열어 둔다.
            using var crypto = new CryptoStream(macOutput, aes.CreateEncryptor(), CryptoStreamMode.Write, leaveOpen: true);
            input.CopyTo(crypto);
            crypto.FlushFinalBlock();
        }

        output.Write(mac.GetHashAndReset());
    }

    public static void Decrypt(string sourcePath, string targetPath, string passphrase)
    {
        using var input = File.OpenRead(sourcePath);
        var headerBytes = Magic.Length + SaltBytes + IvBytes;
        if (input.Length < headerBytes + MacBytes)
        {
            throw new InvalidDataException("암호화된 백업 형식이 아니다.");
        }

        var header = new byte[headerBytes];
        input.ReadExactly(header);
        if (!header.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            throw new InvalidDataException("암호화된 백업 형식이 아니다.");
        }

        var salt = header.AsSpan(Magic.Length, SaltBytes).ToArray();
        var iv = header.AsSpan(Magic.Length + SaltBytes, IvBytes).ToArray();
        var (encryptionKey, macKey) = DeriveKeys(passphrase, salt);

        // 1) HMAC을 먼저 검증한다.
        var cipherLength = input.Length - headerBytes - MacBytes;
        VerifyMac(input, header, cipherLength, macKey);

        // 2) 검증된 암호문만 복호화한다.
        input.Position = headerBytes;
        using var aes = Aes.Create();
        aes.Key = encryptionKey;
        aes.IV = iv;
        using var decrypt = new CryptoStream(new LimitedStream(input, cipherLength), aes.CreateDecryptor(), CryptoStreamMode.Read);
        using var output = File.Create(targetPath);
        decrypt.CopyTo(output);
    }

    // 머리말 바로 뒤에 놓인 입력 스트림에서 암호문과 끝의 HMAC을 읽어 맞춰 본다.
    private static void VerifyMac(Stream input, byte[] header, long cipherLength, byte[] macKey)
    {
        using var mac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, macKey);
        mac.AppendData(header);

        var buffer = new byte[81920];
        for (var remaining = cipherLength; remaining > 0;)
        {
            var read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (read == 0)
            {
                throw new EndOfStreamException();
            }

            mac.AppendData(buffer.AsSpan(0, read));
            remaining -= read;
        }

        var expected = new byte[MacBytes];
        input.ReadExactly(expected);
        if (!CryptographicOperations.FixedTimeEquals(mac.GetHashAndReset(), expected))
        {
            throw new CryptographicException("백업의 HMAC이 맞지 않는다. 파일이 변조되었거나 키가 다르다.");
        }
    }

    private static (byte[] EncryptionKey, byte[] MacKey) DeriveKeys(string passphrase, byte[] salt)
    {
        var material = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, Iterations, HashAlgorithmName.SHA256, 64);
        return (material[..32], material[32..]);
    }

    // 쓰는 바이트를 파일에 쓰면서 MAC에도 먹인다.
    private sealed class MacWritingStream(Stream inner, IncrementalHash mac) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, count);
            mac.AppendData(buffer, offset, count);
        }
    }

    // 암호문 구간만 읽게 자르는 스트림(뒤의 HMAC 32바이트를 복호화기가 읽지 않게).
    private sealed class LimitedStream(Stream inner, long limit) : Stream
    {
        private readonly long _limit = limit;
        private long _remaining = limit;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _limit;
        public override long Position { get => _limit - _remaining; set => throw new NotSupportedException(); }
        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, (int)Math.Min(count, _remaining));
            _remaining -= read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
