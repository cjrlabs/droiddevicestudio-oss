using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace DroidDeviceStudio.Adb.Drivers;

/// <param name="IsTrusted">WinVerifyTrust accepted the signature (chain + revocation).</param>
/// <param name="Result">WinVerifyTrust HRESULT (0 = trusted).</param>
/// <param name="Organization">O= of the signer.</param>
/// <param name="CommonName">CN= of the signer.</param>
/// <param name="Country">C= of the signer.</param>
public sealed record SignatureCheck(bool IsTrusted, int Result, string? Organization, string? CommonName, string? Country)
{
    /// <summary>Trusted and signed by exactly this publisher.</summary>
    public bool IsSignedBy(string organization, string country) => IsTrusted
        && string.Equals(Organization, organization, StringComparison.Ordinal)
        && string.Equals(CommonName, organization, StringComparison.Ordinal)
        && string.Equals(Country, country, StringComparison.Ordinal);
}

/// <summary>Authenticode check for downloaded installers (WinVerifyTrust + signer identity). From iDeviceStudio.</summary>
public static unsafe partial class AuthenticodeVerifier
{
    private const string OidCommonName = "2.5.4.3";
    private const string OidOrganization = "2.5.4.10";
    private const string OidCountry = "2.5.4.6";

    private static readonly Guid WintrustActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
    private const uint WtdUiNone = 2;
    private const uint WtdRevokeWholeChain = 1;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;
    private const uint WtdRevocationCheckChainExcludeRoot = 0x80;

    public static SignatureCheck Verify(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var fullPath = Path.GetFullPath(path);

        int result;
        fixed (char* filePath = fullPath)
        {
            var file = new WintrustFileInfo
            {
                StructSize = (uint)sizeof(WintrustFileInfo),
                FilePath = filePath,
            };
            var data = new WintrustData
            {
                StructSize = (uint)sizeof(WintrustData),
                UiChoice = WtdUiNone,
                RevocationChecks = WtdRevokeWholeChain,
                UnionChoice = WtdChoiceFile,
                File = &file,
                StateAction = WtdStateActionVerify,
                ProvFlags = WtdRevocationCheckChainExcludeRoot,
            };
            var action = WintrustActionGenericVerifyV2;
            result = WinVerifyTrust(-1, &action, &data); // INVALID_HANDLE_VALUE = no UI

            data.StateAction = WtdStateActionClose;
            _ = WinVerifyTrust(-1, &action, &data);
        }

        string? organization = null, commonName = null, country = null;
        try
        {
#pragma warning disable SYSLIB0057 // Only way to read the Authenticode signer; the file was verified above.
            using var signer = X509Certificate.CreateFromSignedFile(fullPath);
#pragma warning restore SYSLIB0057
            using var cert = new X509Certificate2(signer);
            foreach (var rdn in cert.SubjectName.EnumerateRelativeDistinguishedNames())
            {
                var value = rdn.GetSingleElementValue();
                switch (rdn.GetSingleElementType().Value)
                {
                    case OidCommonName: commonName = value; break;
                    case OidOrganization: organization = value; break;
                    case OidCountry: country = value; break;
                }
            }
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // Unsigned file: IsTrusted is already false.
        }

        return new SignatureCheck(result == 0, result, organization, commonName, country);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustFileInfo
    {
        public uint StructSize;
        public char* FilePath;
        public nint File;
        public Guid* KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustData
    {
        public uint StructSize;
        public nint PolicyCallbackData;
        public nint SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public WintrustFileInfo* File;
        public uint StateAction;
        public nint StateData;
        public char* UrlReference;
        public uint ProvFlags;
        public uint UiContext;
        public nint SignatureSettings;
    }

    /// <returns>0 when the signature is valid and trusted, otherwise an HRESULT (e.g. TRUST_E_NOSIGNATURE).</returns>
    [LibraryImport("wintrust.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int WinVerifyTrust(nint hwnd, Guid* action, WintrustData* data);
}
