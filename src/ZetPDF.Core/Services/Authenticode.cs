using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ZetPDF.Core.Services;

public enum CodeSignatureStatus { None, Valid, Invalid }

/// <summary>Podpis cyfrowy pliku programu. <paramref name="Publisher"/> = pełna nazwa podmiotu certyfikatu (tylko dla ważnego podpisu).</summary>
public readonly record struct CodeSignature(CodeSignatureStatus Status, string? Publisher);

/// <summary>Sprawdza podpis Authenticode przez Windows (WinVerifyTrust): treść pliku, łańcuch zaufania i ważność certyfikatu.</summary>
public static class Authenticode
{
    private const int NoSignature = unchecked((int)0x800B0100), UnknownProvider = unchecked((int)0x800B0001), UnknownSubject = unchecked((int)0x800B0003);

    /// <param name="checkRevocation">Pyta wystawcę, czy certyfikat nie został unieważniony (sieć). Brak odpowiedzi = podpis niepotwierdzony.</param>
    public static CodeSignature Read(string path, bool checkRevocation = false)
    {
        int result = Verify(path, checkRevocation);
        if (result is NoSignature or UnknownProvider or UnknownSubject) return new(CodeSignatureStatus.None, null);
        if (result != 0) return new(CodeSignatureStatus.Invalid, null);
        try
        {
#pragma warning disable SYSLIB0057 // jedyny odczyt certyfikatu Authenticode w .NET 8
            using var certificate = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            return new(CodeSignatureStatus.Valid, certificate.Subject);
        }
        catch (CryptographicException) { return new(CodeSignatureStatus.Invalid, null); }
    }

    private static int Verify(string path, bool checkRevocation)
    {
        var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
        var file = new FileInfoData { Size = (uint)Marshal.SizeOf<FileInfoData>(), Path = path };
        var filePointer = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfoData>());
        try
        {
            Marshal.StructureToPtr(file, filePointer, false);
            var data = new TrustData
            {
                Size = (uint)Marshal.SizeOf<TrustData>(), UiChoice = 2, UnionChoice = 1, File = filePointer, StateAction = 1, // bez okien, plik
                RevocationChecks = checkRevocation ? 1u : 0u,           // WTD_REVOKE_WHOLECHAIN
                ProviderFlags = checkRevocation ? 0x80u : 0x1000u,      // łańcuch bez certyfikatu głównego albo wyłącznie dane z pamięci podręcznej
            };
            int result = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            data.StateAction = 2;
            _ = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            return result;
        }
        finally
        {
            Marshal.DestroyStructure<FileInfoData>(filePointer);
            Marshal.FreeHGlobal(filePointer);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfoData
    {
        public uint Size;
        [MarshalAs(UnmanagedType.LPWStr)] public string Path;
        public IntPtr File, KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public IntPtr PolicyCallback, SipClient;
        public uint UiChoice, RevocationChecks, UnionChoice;
        public IntPtr File;
        public uint StateAction;
        public IntPtr StateData, UrlReference;
        public uint ProviderFlags, UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
}
