using System.Security.Cryptography;
using System.Text;

namespace DroidDeviceStudio.Backup.Tests;

public class PersonalDataVaultTests
{
    // Few iterations keep the tests fast; the format stores the count.
    private const int FastIterations = 100_000;

    private static Dictionary<string, byte[]> Files(int bigSize = 0) => new()
    {
        ["contacts.vcf"] = Encoding.UTF8.GetBytes("BEGIN:VCARD\r\nFN:Jörg Müller\r\nEND:VCARD\r\n"),
        ["messages.xml"] = RandomNumberGenerator.GetBytes(bigSize), // incompressible: several chunks
        ["empty.txt"] = [],
    };

    private static byte[] Write(Dictionary<string, byte[]> files, string password = "Sommer 2026!")
    {
        using var stream = new MemoryStream();
        PersonalDataVault.Write(stream, files, password, FastIterations);
        return stream.ToArray();
    }

    private static IReadOnlyDictionary<string, byte[]> Read(byte[] vault, string password = "Sommer 2026!")
        => PersonalDataVault.Read(new MemoryStream(vault), password);

    [Theory]
    [InlineData(0)]
    [InlineData(3 * 1024 * 1024)]
    public void Round_trip(int bigSize)
    {
        var files = Files(bigSize);

        var back = Read(Write(files));

        Assert.Equal(files.Keys.Order(), back.Keys.Order());
        Assert.All(files, f => Assert.Equal(f.Value, back[f.Key]));
    }

    [Fact]
    public void Contents_are_not_readable()
    {
        var vault = Write(Files());

        Assert.DoesNotContain("Müller", Encoding.UTF8.GetString(vault), StringComparison.Ordinal);
        Assert.DoesNotContain("contacts.vcf", Encoding.UTF8.GetString(vault), StringComparison.Ordinal);
    }

    [Fact]
    public void Same_content_encrypts_differently() => Assert.NotEqual(Write(Files()), Write(Files()));

    [Fact]
    public void Wrong_password_is_refused() => Assert.Throws<VaultPasswordException>(() => Read(Write(Files()), "sommer 2026!"));

    [Fact]
    public void Password_is_unicode_normalized()
    {
        // "ü" as one character and as u + combining diaeresis: what the user typed is the same.
        var vault = Write(Files(), "Grün");

        Assert.NotEmpty(Read(vault, "Grün"));
    }

    [Fact]
    public void Changed_byte_is_refused()
    {
        var vault = Write(Files());
        vault[^20] ^= 1;

        Assert.Throws<VaultPasswordException>(() => Read(vault));
    }

    [Fact]
    public void Cut_off_vault_is_refused()
    {
        // Three chunks; dropping the last whole chunk must not pass as a shorter, valid file.
        var vault = Write(Files(2 * 1024 * 1024));
        var lastChunk = 4 + BitConverter.ToInt32(vault, LastChunkOffset(vault)) + 16;

        Assert.Throws<VaultPasswordException>(() => Read(vault[..^lastChunk]));
        Assert.Throws<VaultPasswordException>(() => Read(vault[..^1]));
    }

    [Fact]
    public void Not_a_vault()
    {
        Assert.Throws<VaultFormatException>(() => Read(Encoding.UTF8.GetBytes("PK\u0003\u0004 something else")));
        Assert.Throws<VaultFormatException>(() => Read([]));
    }

    private static int LastChunkOffset(byte[] vault)
    {
        var offset = 8 + 1 + 1 + 4 + 16 + 8;
        var last = offset;
        while (offset < vault.Length)
        {
            last = offset;
            offset += 4 + BitConverter.ToInt32(vault, offset) + 16;
        }

        return last;
    }
}
