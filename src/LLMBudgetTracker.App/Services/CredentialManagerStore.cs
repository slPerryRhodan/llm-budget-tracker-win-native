using System.Runtime.InteropServices;
using System.Text;
using LLMBudgetTracker.Core.Services;

namespace LLMBudgetTracker.App.Services;

/// <summary>
/// Windows Credential Manager integration (CredWriteW / CredReadW / CredDeleteW)
/// scoped to the local machine & current user (CRED_PERSIST_LOCAL_MACHINE),
/// matching macOS kSecAttrAccessibleWhenUnlockedThisDeviceOnly.
/// </summary>
public sealed class CredentialManagerStore : ISecretStore
{
    public const string ApiKeyTarget = "LLMBudgetTracker/litellm-api-key";
    public const string EncryptedStoreKeyTarget = "LLMBudgetTracker/encrypted-store-key";

    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;

    private readonly string _targetName;

    public CredentialManagerStore(string targetName = ApiKeyTarget)
    {
        _targetName = targetName;
    }

    public bool IsConfigured
    {
        get
        {
            try
            {
                return !string.IsNullOrEmpty(Load());
            }
            catch
            {
                return false;
            }
        }
    }

    public void Save(string secret)
    {
        var bytes = Encoding.UTF8.GetBytes(secret);
        WriteBytes(_targetName, bytes);
    }

    public string Load()
    {
        var bytes = ReadBytes(_targetName) ?? throw SecretStoreException.NotFound();
        return Encoding.UTF8.GetString(bytes);
    }

    public void Delete() => DeleteTarget(_targetName);

    public static void WriteBytes(string targetName, byte[] secretBytes)
    {
        var blobPtr = IntPtr.Zero;
        try
        {
            if (secretBytes.Length > 0)
            {
                blobPtr = Marshal.AllocCoTaskMem(secretBytes.Length);
                Marshal.Copy(secretBytes, 0, blobPtr, secretBytes.Length);
            }

            var credential = new NativeCredential
            {
                Type = CredTypeGeneric,
                TargetName = targetName,
                CredentialBlobSize = (uint)secretBytes.Length,
                CredentialBlob = blobPtr,
                Persist = CredPersistLocalMachine,
                UserName = Environment.UserName
            };

            if (!CredWriteW(ref credential, 0))
            {
                var err = Marshal.GetLastWin32Error();
                throw SecretStoreException.SaveFailed(err);
            }
        }
        finally
        {
            if (blobPtr != IntPtr.Zero)
            {
                // Zero native buffer before freeing
                for (var i = 0; i < secretBytes.Length; i++)
                {
                    Marshal.WriteByte(blobPtr, i, 0);
                }

                Marshal.FreeCoTaskMem(blobPtr);
            }
        }
    }

    public static byte[]? ReadBytes(string targetName)
    {
        if (!CredReadW(targetName, CredTypeGeneric, 0, out var credPtr))
        {
            return null;
        }

        try
        {
            var cred = Marshal.PtrToStructure<NativeCredential>(credPtr);
            if (cred.CredentialBlob == IntPtr.Zero || cred.CredentialBlobSize == 0)
            {
                return [];
            }

            var result = new byte[cred.CredentialBlobSize];
            Marshal.Copy(cred.CredentialBlob, result, 0, result.Length);
            return result;
        }
        finally
        {
            CredFree(credPtr);
        }
    }

    public static void DeleteTarget(string targetName) =>
        _ = CredDeleteW(targetName, CredTypeGeneric, 0);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWriteW(ref NativeCredential userCredential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredReadW(string target, uint type, uint reservedFlag, out IntPtr credentialPtr);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDeleteW(string target, uint type, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredFree", SetLastError = true)]
    private static extern void CredFree(IntPtr cred);
}
