namespace DroidDeviceStudio.Core.Devices;

/// <summary>API level → the Android version people know ("Android 5.0"), for texts like "needs Android 5.0 or later".</summary>
public static class AndroidVersions
{
    /// <summary>The release for an API level, or null when unknown (the UI then shows the API level).</summary>
    public static string? ForSdk(int sdk) => sdk switch
    {
        21 => "5.0",
        22 => "5.1",
        23 => "6",
        24 => "7.0",
        25 => "7.1",
        26 => "8.0",
        27 => "8.1",
        28 => "9",
        29 => "10",
        30 => "11",
        31 => "12",
        32 => "12L",
        33 => "13",
        34 => "14",
        35 => "15",
        36 => "16",
        37 => "17",
        _ => null,
    };
}
