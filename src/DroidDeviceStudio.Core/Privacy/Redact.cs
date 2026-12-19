namespace DroidDeviceStudio.Core.Privacy;

/// <summary>Masks identifiers before they reach log files or support bundles.</summary>
public static class Redact
{
    /// <summary>"R58N12AB6Y" → "R5…6Y". Short or empty values become "****".</summary>
    public static string Serial(string? serial)
        => string.IsNullOrEmpty(serial) || serial.Length <= 6 ? "****" : $"{serial[..2]}…{serial[^2..]}";
}
