using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace CpuSpikeWatcher.App.Windows;

/// <summary>
/// Checks a file's digital signature the way Windows does: first a signature inside the file, then Windows'
/// catalog files (most of Windows' own files are signed that way). Never goes online.
/// </summary>
internal static unsafe class Signatures
{
    private const int TrustENoSignature = unchecked((int)0x800B0100);
    private const int TrustESubjectFormUnknown = unchecked((int)0x800B0003);
    private const int TrustEProviderUnknown = unchecked((int)0x800B0001);
    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
    private static readonly ConcurrentDictionary<string, (string Status, string? Signer)> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static (string Status, string? Signer) Check(string path) => Cache.GetOrAdd(path, CheckUncached);

    private static (string Status, string? Signer) CheckUncached(string path)
    {
        try
        {
            var result = VerifyEmbedded(path);
            if (result == 0)
            {
                return ("valid signature", SignerOf(path));
            }

            if (result is TrustENoSignature or TrustESubjectFormUnknown or TrustEProviderUnknown)
            {
                // Newer catalogs list files by SHA-256, older ones (many third-party drivers) only by SHA-1.
                foreach (var algorithm in (string[])["SHA256", "SHA1"])
                {
                    var (catalogResult, catalog) = VerifyCatalog(path, algorithm);
                    if (catalogResult == 0 && catalog is not null)
                    {
                        return ("valid signature (Windows catalog)", SignerOf(catalog));
                    }
                }

                return ("not signed", null);
            }

            return ($"signature NOT valid (0x{result:X8})", SignerOf(path));
        }
        catch (Exception ex)
        {
            return ("couldn't check: " + ex.Message, null);
        }
    }

    private static int VerifyEmbedded(string path)
    {
        var filePath = Marshal.StringToHGlobalUni(path);
        try
        {
            var file = new Native.WinTrustFileInfo { Size = sizeof(Native.WinTrustFileInfo), FilePath = filePath };
            return Verify(1, (IntPtr)(&file));
        }
        finally
        {
            Marshal.FreeHGlobal(filePath);
        }
    }

    private static (int Result, string? Catalog) VerifyCatalog(string path, string hashAlgorithm)
    {
        if (!Native.CryptCATAdminAcquireContext2(out var admin, IntPtr.Zero, hashAlgorithm, IntPtr.Zero, 0))
        {
            return (-1, null);
        }

        var catInfo = IntPtr.Zero;
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var size = 0;
            Native.CryptCATAdminCalcHashFromFileHandle2(admin, handle.DangerousGetHandle(), ref size, null, 0);
            if (size <= 0)
            {
                return (-1, null);
            }

            var hash = new byte[size];
            if (!Native.CryptCATAdminCalcHashFromFileHandle2(admin, handle.DangerousGetHandle(), ref size, hash, 0))
            {
                return (-1, null);
            }

            var previous = IntPtr.Zero;
            catInfo = Native.CryptCATAdminEnumCatalogFromHash(admin, hash, size, 0, ref previous);
            if (catInfo == IntPtr.Zero)
            {
                return (-1, null);
            }

            var info = new Native.CatalogInfo { Size = Marshal.SizeOf<Native.CatalogInfo>(), CatalogFile = "" };
            if (!Native.CryptCATCatalogInfoFromContext(catInfo, ref info, 0))
            {
                return (-1, null);
            }

            var catalogPath = Marshal.StringToHGlobalUni(info.CatalogFile);
            var memberTag = Marshal.StringToHGlobalUni(Convert.ToHexString(hash));
            var memberPath = Marshal.StringToHGlobalUni(path);
            var hashPtr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.Copy(hash, 0, hashPtr, size);
                var catalog = new Native.WinTrustCatalogInfo
                {
                    Size = sizeof(Native.WinTrustCatalogInfo),
                    CatalogFilePath = catalogPath,
                    MemberTag = memberTag,
                    MemberFilePath = memberPath,
                    CalculatedFileHash = hashPtr,
                    CalculatedFileHashSize = size,
                    CatAdmin = admin,
                };
                return (Verify(2, (IntPtr)(&catalog)), info.CatalogFile);
            }
            finally
            {
                Marshal.FreeHGlobal(catalogPath);
                Marshal.FreeHGlobal(memberTag);
                Marshal.FreeHGlobal(memberPath);
                Marshal.FreeHGlobal(hashPtr);
            }
        }
        finally
        {
            if (catInfo != IntPtr.Zero)
            {
                Native.CryptCATAdminReleaseCatalogContext(admin, catInfo, 0);
            }

            Native.CryptCATAdminReleaseContext(admin, 0);
        }
    }

    private static int Verify(int unionChoice, IntPtr union)
    {
        var action = GenericVerifyV2;
        var data = new Native.WinTrustData
        {
            Size = sizeof(Native.WinTrustData),
            UiChoice = 2, // WTD_UI_NONE
            RevocationChecks = 0, // WTD_REVOKE_NONE
            UnionChoice = unionChoice, // 1 = file, 2 = catalog
            Union = union,
            StateAction = 1, // WTD_STATEACTION_VERIFY
            ProvFlags = 0x1000, // WTD_CACHE_ONLY_URL_RETRIEVAL: never go online
        };
        var result = Native.WinVerifyTrust(IntPtr.Zero, ref action, &data);
        data.StateAction = 2; // WTD_STATEACTION_CLOSE
        Native.WinVerifyTrust(IntPtr.Zero, ref action, &data);
        return result;
    }

    private static string? SignerOf(string signedFile)
    {
        try
        {
#pragma warning disable SYSLIB0057 // Reading the signer of a signed file has no replacement API yet.
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(signedFile));
#pragma warning restore SYSLIB0057
            return cert.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
