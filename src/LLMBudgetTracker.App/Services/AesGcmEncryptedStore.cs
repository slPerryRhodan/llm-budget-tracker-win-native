using System.IO;
using System.Security.Cryptography;
using System.Text;
using LLMBudgetTracker.Core.Services;

namespace LLMBudgetTracker.App.Services;

/// <summary>
/// AES-256-GCM encrypted local blob store backed by %LOCALAPPDATA%\LLMBudgetTracker\store\
/// with the symmetric key persisted in Windows Credential Manager.
/// </summary>
public sealed class AesGcmEncryptedStore : IEncryptedStore
{
    private const int KeyLength = 32;
    private const int NonceLength = 12;
    private const int TagLength = 16;

    private readonly string _storeDirectory;
    private readonly string _keyTargetName;
    private readonly object _gate = new();

    public AesGcmEncryptedStore(
        string? appDataRoot = null,
        string keyTargetName = CredentialManagerStore.EncryptedStoreKeyTarget)
    {
        var root = appDataRoot ?? AppDataPaths.RootDirectory;
        _storeDirectory = Path.Combine(root, "store");
        _keyTargetName = keyTargetName;
    }

    public void Set(byte[] data, string key)
    {
        lock (_gate)
        {
            var symKey = GetOrCreateKey();
            try
            {
                EncryptAndWriteLocked(data, key, symKey);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(symKey);
            }
        }
    }

    public byte[]? GetData(string key)
    {
        lock (_gate)
        {
            var path = FilePathForKey(key);
            if (!File.Exists(path))
            {
                return null;
            }

            var symKey = TryLoadExistingKey()
                ?? throw new EncryptedStoreException(
                    EncryptedStoreErrorCode.KeyUnavailable,
                    "Secure local storage is unavailable on this Windows device.");

            try
            {
                var combined = File.ReadAllBytes(path);
                if (combined.Length < NonceLength + TagLength)
                {
                    throw new EncryptedStoreException(
                        EncryptedStoreErrorCode.DecryptionFailed,
                        "Failed to read local encrypted app data.");
                }

                var nonce = combined.AsSpan(0, NonceLength);
                var tag = combined.AsSpan(NonceLength, TagLength);
                var ciphertext = combined.AsSpan(NonceLength + TagLength);
                var plaintext = new byte[ciphertext.Length];
                var aad = Encoding.UTF8.GetBytes(key);

                using var aes = new AesGcm(symKey, TagLength);
                try
                {
                    aes.Decrypt(nonce, ciphertext, tag, plaintext, associatedData: aad);
                    return plaintext;
                }
                catch (AuthenticationTagMismatchException)
                {
                    // Transparently migrate legacy blobs written before key-bound AAD was introduced.
                    try
                    {
                        aes.Decrypt(nonce, ciphertext, tag, plaintext);
                    }
                    catch (Exception ex)
                    {
                        throw new EncryptedStoreException(
                            EncryptedStoreErrorCode.DecryptionFailed,
                            "Failed to read local encrypted app data.",
                            ex);
                    }

                    try
                    {
                        EncryptAndWriteLocked(plaintext, key, symKey);
                    }
                    catch
                    {
                        // Non-fatal migration write failure; plaintext was already decrypted cleanly.
                    }

                    return plaintext;
                }
                catch (Exception ex)
                {
                    throw new EncryptedStoreException(
                        EncryptedStoreErrorCode.DecryptionFailed,
                        "Failed to read local encrypted app data.",
                        ex);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(symKey);
            }
        }
    }

    private void EncryptAndWriteLocked(byte[] data, string key, byte[] symKey)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceLength);
        var ciphertext = new byte[data.Length];
        var tag = new byte[TagLength];
        var aad = Encoding.UTF8.GetBytes(key);

        try
        {
            using var aes = new AesGcm(symKey, TagLength);
            aes.Encrypt(nonce, data, ciphertext, tag, associatedData: aad);
        }
        catch (Exception ex)
        {
            throw new EncryptedStoreException(
                EncryptedStoreErrorCode.EncryptionFailed,
                "Failed to encrypt local app data.",
                ex);
        }

        var combined = new byte[NonceLength + TagLength + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, combined, 0, NonceLength);
        Buffer.BlockCopy(tag, 0, combined, NonceLength, TagLength);
        Buffer.BlockCopy(ciphertext, 0, combined, NonceLength + TagLength, ciphertext.Length);

        Directory.CreateDirectory(_storeDirectory);
        var path = FilePathForKey(key);
        var tmpPath = path + ".tmp";
        File.WriteAllBytes(tmpPath, combined);
        File.Move(tmpPath, path, overwrite: true);
    }

    public void Remove(string key)
    {
        lock (_gate)
        {
            var path = FilePathForKey(key);
            if (File.Exists(path))
            {
                try
                {
                    File.Delete(path);
                }
                catch
                {
                    // Ignore best-effort cleanup errors
                }
            }
        }
    }

    public void ClearAllAndDeleteKey()
    {
        lock (_gate)
        {
            if (Directory.Exists(_storeDirectory))
            {
                try
                {
                    Directory.Delete(_storeDirectory, recursive: true);
                }
                catch
                {
                }
            }

            CredentialManagerStore.DeleteTarget(_keyTargetName);
        }
    }

    private byte[] GetOrCreateKey()
    {
        var existing = TryLoadExistingKey();
        if (existing is not null)
        {
            return existing;
        }

        var fresh = RandomNumberGenerator.GetBytes(KeyLength);
        try
        {
            CredentialManagerStore.WriteBytes(_keyTargetName, fresh);
            return fresh;
        }
        catch (Exception ex)
        {
            throw new EncryptedStoreException(
                EncryptedStoreErrorCode.KeyUnavailable,
                "Secure local storage is unavailable on this Windows device.",
                ex);
        }
    }

    private byte[]? TryLoadExistingKey()
    {
        var key = CredentialManagerStore.ReadBytes(_keyTargetName);
        return key is { Length: KeyLength } ? key : null;
    }

    private string FilePathForKey(string key)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
        return Path.Combine(_storeDirectory, $"{hash}.enc");
    }
}

public static class AppDataPaths
{
    public static string RootDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LLMBudgetTracker");
}
