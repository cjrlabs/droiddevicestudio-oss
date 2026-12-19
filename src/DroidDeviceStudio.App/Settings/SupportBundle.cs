using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace DroidDeviceStudio.App.Settings;

/// <summary>
/// A zip for support requests: our log files plus a short system description. The logs never
/// contain serial numbers, IMEIs or account names, so the bundle can be sent as it is.
/// </summary>
internal static class SupportBundle
{
    public static async Task CreateAsync(string zipPath, string systemInfo, CancellationToken cancellationToken = default)
    {
        var temp = zipPath + ".tmp";
        try
        {
            await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            await using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                var info = zip.CreateEntry("system-info.txt");
                await using (var writer = new StreamWriter(await info.OpenAsync(cancellationToken).ConfigureAwait(false), Encoding.UTF8))
                {
                    await writer.WriteAsync(systemInfo.AsMemory(), cancellationToken).ConfigureAwait(false);
                }

                if (Directory.Exists(AppPaths.LogDirectory))
                {
                    foreach (var log in Directory.EnumerateFiles(AppPaths.LogDirectory, "*.log").Order(StringComparer.OrdinalIgnoreCase))
                    {
                        // Serilog keeps today's file open for writing; share it instead of failing.
                        await using var source = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        var entry = zip.CreateEntry("logs/" + Path.GetFileName(log), CompressionLevel.Optimal);
                        await using var target = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
                        await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            File.Move(temp, zipPath, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    public static string DescribeSystem(string appVersion, string nativeVersions)
        => string.Create(CultureInfo.InvariantCulture, $"""
            DroidDevice Studio {appVersion}
            Created: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}
            OS: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})
            Runtime: {RuntimeInformation.FrameworkDescription}, AOT: {!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported}
            UI language: {CultureInfo.CurrentUICulture.Name}, format culture: {CultureInfo.CurrentCulture.Name}
            Tools: {nativeVersions}
            """);
}
