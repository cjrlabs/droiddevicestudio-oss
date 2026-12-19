using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace DroidDeviceStudio.Backup;

/// <summary>The password is wrong, or the file was changed or damaged (the two can't be told apart, by design).</summary>
public sealed class VaultPasswordException() : Exception("Wrong password or damaged file.");

/// <summary>Not a vault of this app, or a newer format.</summary>
public sealed class VaultFormatException(string message) : Exception(message);

/// <summary>
/// Contacts, messages and calls behind a password: a ZIP of the files, encrypted with AES-256-GCM in 1 MiB chunks.
/// <para>
/// Layout: "DDSVAULT" · version (1) · KDF (1 = PBKDF2-HMAC-SHA256) · iterations (int32 LE) · salt (16) · nonce prefix
/// (8), then chunks of length (int32 LE) · ciphertext · tag (16). Nonce = prefix · chunk index (uint32 BE). Each chunk
/// authenticates the header, its index and whether it is the last one, so chunks can't be reordered, swapped between
/// files or cut off at the end.
/// </para>
/// <para>
/// PBKDF2 with 600 000 iterations (OWASP 2023) instead of Argon2id: it is built into .NET (no third-party crypto,
/// Native AOT safe). The iteration count is stored, so it can be raised later without breaking old backups.
/// </para>
/// </summary>
public static class PersonalDataVault
{
    public const int DefaultIterations = 600_000;
    private const int ChunkSize = 1 << 20;
    private const int TagSize = 16;
    private const byte Version = 1;
    private const byte KdfPbkdf2Sha256 = 1;
    private static readonly byte[] Magic = "DDSVAULT"u8.ToArray();
    private static readonly int HeaderSize = Magic.Length + 1 + 1 + 4 + 16 + 8;

    /// <summary>Writes <paramref name="files"/> (name → content) encrypted to <paramref name="target"/>.</summary>
    public static void Write(Stream target, IReadOnlyDictionary<string, byte[]> files, string password, int iterations = DefaultIterations)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentException.ThrowIfNullOrEmpty(password);

        var plain = Zip(files);
        var header = new byte[HeaderSize];
        Magic.CopyTo(header, 0);
        header[Magic.Length] = Version;
        header[Magic.Length + 1] = KdfPbkdf2Sha256;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(Magic.Length + 2), iterations);
        RandomNumberGenerator.Fill(header.AsSpan(Magic.Length + 6, 16 + 8));
        var salt = header.AsSpan(Magic.Length + 6, 16).ToArray();
        var prefix = header.AsSpan(Magic.Length + 22, 8).ToArray();

        var key = DeriveKey(password, salt, iterations);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            target.Write(header);
            var count = Math.Max(1, (plain.Length + ChunkSize - 1) / ChunkSize);
            var tag = new byte[TagSize];
            var length = new byte[4];
            for (var i = 0; i < count; i++)
            {
                var chunk = plain.AsSpan(i * ChunkSize, Math.Min(ChunkSize, plain.Length - (i * ChunkSize)));
                var cipher = new byte[chunk.Length];
                aes.Encrypt(Nonce(prefix, i), chunk, cipher, tag, Aad(header, i, i == count - 1));
                BinaryPrimitives.WriteInt32LittleEndian(length, cipher.Length);
                target.Write(length);
                target.Write(cipher);
                target.Write(tag);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <exception cref="VaultPasswordException">Wrong password, or the file was changed.</exception>
    /// <exception cref="VaultFormatException">Not a vault, or a newer version.</exception>
    public static IReadOnlyDictionary<string, byte[]> Read(Stream source, string password)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(password);

        var header = new byte[HeaderSize];
        if (source.ReadAtLeast(header, HeaderSize, throwOnEndOfStream: false) < HeaderSize || !header.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            throw new VaultFormatException("Not a DroidDevice Studio vault.");
        }

        if (header[Magic.Length] != Version || header[Magic.Length + 1] != KdfPbkdf2Sha256)
        {
            throw new VaultFormatException("This vault was written by a newer version.");
        }

        var iterations = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(Magic.Length + 2));
        if (iterations is < 100_000 or > 100_000_000)
        {
            throw new VaultFormatException("Invalid key settings.");
        }

        var salt = header.AsSpan(Magic.Length + 6, 16).ToArray();
        var prefix = header.AsSpan(Magic.Length + 22, 8).ToArray();
        var key = DeriveKey(password, salt, iterations);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            using var plain = new MemoryStream();
            var length = new byte[4];
            var tag = new byte[TagSize];
            for (var i = 0; ; i++)
            {
                if (source.ReadAtLeast(length, 4, throwOnEndOfStream: false) < 4)
                {
                    throw new VaultPasswordException(); // cut off: the last chunk never came
                }

                var size = BinaryPrimitives.ReadInt32LittleEndian(length);
                if (size is < 0 or > ChunkSize)
                {
                    throw new VaultPasswordException();
                }

                var cipher = new byte[size];
                if (source.ReadAtLeast(cipher, size, throwOnEndOfStream: false) < size || source.ReadAtLeast(tag, TagSize, throwOnEndOfStream: false) < TagSize)
                {
                    throw new VaultPasswordException();
                }

                // The last chunk is the one after which the file ends.
                var last = source.Position >= source.Length;
                var chunk = new byte[size];
                try
                {
                    aes.Decrypt(Nonce(prefix, i), cipher, tag, chunk, Aad(header, i, last));
                }
                catch (AuthenticationTagMismatchException)
                {
                    throw new VaultPasswordException();
                }

                plain.Write(chunk);
                if (last)
                {
                    break;
                }
            }

            return Unzip(plain.ToArray());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[] DeriveKey(string password, byte[] salt, int iterations)
        => Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormC)), salt, iterations, HashAlgorithmName.SHA256, 32);

    private static byte[] Nonce(byte[] prefix, int index)
    {
        var nonce = new byte[12];
        prefix.CopyTo(nonce, 0);
        BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(8), (uint)index);
        return nonce;
    }

    private static byte[] Aad(byte[] header, int index, bool last)
    {
        var aad = new byte[header.Length + 5];
        header.CopyTo(aad, 0);
        BinaryPrimitives.WriteUInt32BigEndian(aad.AsSpan(header.Length), (uint)index);
        aad[^1] = last ? (byte)1 : (byte)0;
        return aad;
    }

    private static byte[] Zip(IReadOnlyDictionary<string, byte[]> files)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                using var entry = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                entry.Write(content);
            }
        }

        return buffer.ToArray();
    }

    private static Dictionary<string, byte[]> Unzip(byte[] data)
    {
        using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            using var stream = entry.Open();
            using var content = new MemoryStream();
            stream.CopyTo(content);
            files[entry.FullName] = content.ToArray();
        }

        return files;
    }
}
