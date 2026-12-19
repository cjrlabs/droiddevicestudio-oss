using System.Collections.Frozen;

namespace DroidDeviceStudio.Core.Apps;

/// <summary>
/// Display names for well-known packages until the companion app delivers the real labels. Only brand names that
/// read the same in every language (no "Calculator"/"Rechner"): those are not UI texts and need no translation.
/// </summary>
public static class KnownApps
{
    private static readonly FrozenDictionary<string, string> Names = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // Google
        ["com.android.chrome"] = "Chrome",
        ["com.android.vending"] = "Google Play Store",
        ["com.google.android.gm"] = "Gmail",
        ["com.google.android.youtube"] = "YouTube",
        ["com.google.android.apps.youtube.music"] = "YouTube Music",
        ["com.google.android.apps.maps"] = "Google Maps",
        ["com.google.android.apps.docs"] = "Google Drive",
        ["com.google.android.apps.messaging"] = "Google Messages",
        ["com.google.android.googlequicksearchbox"] = "Google",
        ["com.google.android.gms"] = "Google Play Services",
        ["com.google.android.apps.walletnfcrel"] = "Google Wallet",
        ["com.google.android.keep"] = "Google Keep",
        ["com.google.android.apps.tachyon"] = "Google Meet",
        ["com.google.android.apps.authenticator2"] = "Google Authenticator",

        // Samsung
        ["com.sec.android.app.sbrowser"] = "Samsung Internet",
        ["com.samsung.android.app.notes"] = "Samsung Notes",
        ["com.samsung.android.spay"] = "Samsung Wallet",
        ["com.samsung.android.oneconnect"] = "SmartThings",
        ["com.samsung.android.bixby.agent"] = "Bixby",
        ["com.sec.android.app.samsungapps"] = "Galaxy Store",
        ["com.samsung.android.tvplus"] = "Samsung TV Plus",
        ["com.samsung.android.app.spage"] = "Samsung Free",

        // Messengers and social
        ["com.whatsapp"] = "WhatsApp",
        ["com.whatsapp.w4b"] = "WhatsApp Business",
        ["org.telegram.messenger"] = "Telegram",
        ["org.thoughtcrime.securesms"] = "Signal",
        ["com.facebook.katana"] = "Facebook",
        ["com.facebook.orca"] = "Messenger",
        ["com.instagram.android"] = "Instagram",
        ["com.zhiliaoapp.musically"] = "TikTok",
        ["com.snapchat.android"] = "Snapchat",
        ["com.twitter.android"] = "X",
        ["com.linkedin.android"] = "LinkedIn",
        ["com.discord"] = "Discord",
        ["com.pinterest"] = "Pinterest",
        ["com.reddit.frontpage"] = "Reddit",
        ["com.skype.raider"] = "Skype",

        // Media, shopping, tools
        ["com.spotify.music"] = "Spotify",
        ["com.netflix.mediaclient"] = "Netflix",
        ["com.amazon.avod.thirdpartyclient"] = "Prime Video",
        ["com.disney.disneyplus"] = "Disney+",
        ["com.amazon.mShop.android.shopping"] = "Amazon",
        ["com.ebay.mobile"] = "eBay",
        ["com.paypal.android.p2pmobile"] = "PayPal",
        ["org.mozilla.firefox"] = "Firefox",
        ["com.microsoft.emmx"] = "Microsoft Edge",
        ["com.microsoft.teams"] = "Microsoft Teams",
        ["com.microsoft.office.outlook"] = "Outlook",
        ["com.microsoft.office.officehubrow"] = "Microsoft 365",
        ["us.zoom.videomeetings"] = "Zoom",
        ["com.dropbox.android"] = "Dropbox",
        ["com.ubercab"] = "Uber",
        ["com.booking"] = "Booking.com",
        ["com.airbnb.android"] = "Airbnb",
        ["com.duolingo"] = "Duolingo",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The display name, or null when the package isn't in the list (the UI then shows the package name).</summary>
    public static string? NameOf(string packageName) => Names.GetValueOrDefault(packageName);
}
