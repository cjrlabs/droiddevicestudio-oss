using System.IO.Compression;
using DroidDeviceStudio.Core.Apps;

namespace DroidDeviceStudio.Core.Tests;

public class ApkFilesTests
{
    private static MemoryStream Zip(params string[] entries)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write("x");
            }
        }

        stream.Position = 0;
        return stream;
    }

    [Theory]
    [InlineData("C:/Downloads/app.apk", ApkFileKind.Apk)]
    [InlineData("C:/Downloads/App.APK", ApkFileKind.Apk)]
    [InlineData("C:/Downloads/game.xapk", ApkFileKind.Bundle)]
    [InlineData("C:/Downloads/Größe ä.apks", ApkFileKind.Bundle)]
    [InlineData("C:/Downloads/app.apkm", ApkFileKind.Unsupported)]
    [InlineData("C:/Downloads/readme.txt", ApkFileKind.Unsupported)]
    public void Classifies_by_extension(string path, ApkFileKind expected)
    {
        Assert.Equal(expected, ApkFiles.Classify(path));
    }

    [Fact]
    public void Bundletool_apks_lists_splits_base_first()
    {
        using var zip = Zip("toc.pb", "splits/base-xxhdpi.apk", "splits/base-arm64_v8a.apk", "splits/base-master.apk");

        var content = ApkFiles.Inspect(zip);

        Assert.Equal(["splits/base-master.apk", "splits/base-xxhdpi.apk", "splits/base-arm64_v8a.apk"], content.ApkEntries);
        Assert.Empty(content.ObbEntries);
    }

    [Fact]
    public void Xapk_with_obb_data()
    {
        using var zip = Zip("manifest.json", "icon.png", "config.arm64_v8a.apk", "com.example.game.apk",
            "Android/obb/com.example.game/main.12.com.example.game.obb");

        var content = ApkFiles.Inspect(zip);

        Assert.Equal(2, content.ApkEntries.Count);
        var obb = Assert.Single(content.ObbEntries);
        Assert.Equal("Android/obb/com.example.game/main.12.com.example.game.obb", obb.DevicePath);
    }

    [Fact]
    public void Entries_that_climb_out_are_ignored()
    {
        using var zip = Zip("../evil.apk", "Android/obb/../../evil/x.obb", "Android/obb/com.x/../y.obb", "base.apk");

        var content = ApkFiles.Inspect(zip);

        Assert.Equal(["base.apk"], content.ApkEntries);
        Assert.Empty(content.ObbEntries);
    }

    [Fact]
    public void Session_id_from_install_create()
    {
        Assert.Equal(1234567, ApkFiles.ParseSessionId("Success: created install session [1234567]\n"));
        Assert.Null(ApkFiles.ParseSessionId("Failure [INSTALL_FAILED_INTERNAL_ERROR]"));
    }

    [Theory]
    [InlineData("INSTALL_FAILED_VERSION_DOWNGRADE", null, InstallProblem.Downgrade)]
    [InlineData("INSTALL_FAILED_UPDATE_INCOMPATIBLE", "Package x signatures do not match", InstallProblem.SignatureMismatch)]
    [InlineData("INSTALL_FAILED_INSUFFICIENT_STORAGE", null, InstallProblem.InsufficientStorage)]
    [InlineData("INSTALL_FAILED_OLDER_SDK", null, InstallProblem.AndroidTooOld)]
    [InlineData("INSTALL_FAILED_DEPRECATED_SDK_VERSION", null, InstallProblem.AppTooOld)]
    [InlineData("INSTALL_FAILED_NO_MATCHING_ABIS", "Failed to extract native libraries", InstallProblem.WrongProcessor)]
    [InlineData("INSTALL_FAILED_USER_RESTRICTED", "Install canceled by user", InstallProblem.Blocked)]
    [InlineData("INSTALL_FAILED_VERIFICATION_FAILURE", null, InstallProblem.Blocked)]
    [InlineData("INSTALL_FAILED_MISSING_SPLIT", null, InstallProblem.MissingSplit)]
    [InlineData("INSTALL_FAILED_INVALID_APK", "Missing split for com.x", InstallProblem.MissingSplit)]
    [InlineData("INSTALL_FAILED_INVALID_APK", "Failed to parse", InstallProblem.InvalidFile)]
    [InlineData("INSTALL_PARSE_FAILED_NOT_APK", null, InstallProblem.InvalidFile)]
    [InlineData("INSTALL_FAILED_INTERNAL_ERROR", null, InstallProblem.Unknown)]
    [InlineData(null, "Unknown package", InstallProblem.Unknown)]
    public void Install_failures_get_a_category(string? code, string? message, InstallProblem expected)
    {
        Assert.Equal(expected, ApkFiles.Classify(new PmResult(false, code, message)));
    }
}
