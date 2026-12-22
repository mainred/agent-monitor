using System.Buffers;
using System.Buffers.Text;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace AgentSessionMonitor.Core;

internal sealed record ScoutChatTitle(string SessionId, string Name);

internal sealed class ScoutTitleIndex(string indexPath, Func<byte[]> loadKey)
{
    internal string? ActiveSessionId { get; private set; }
    internal IReadOnlyList<string> AllTitles { get; private set; } = [];
    internal static ScoutTitleIndex ForCurrentUser()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".scout");
        var localState = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft Scout", "Local State");
        return new(Path.Combine(root, "m-sessions", "sessions-index.json"),
            () => LoadWindowsKey(Path.Combine(root, "m-encryption-key.enc"), localState));
    }

    internal Dictionary<string, ScoutChatTitle> Read()
    {
        var bytes = ReadFile(indexPath, 8 * 1024 * 1024);
        byte[]? plaintext = null;
        try
        {
            if (!bytes.AsSpan().StartsWith("MSE"u8))
                return Parse(bytes);
            if (bytes.Length < 32 || bytes[3] != 1)
                throw new InvalidDataException("Unsupported or incomplete Scout title-index envelope.");
            var key = loadKey();
            try
            {
                if (key.Length != 32)
                    throw new CryptographicException("Invalid Scout title-index key length.");
                plaintext = new byte[bytes.Length - 32];
                using var aes = new AesGcm(key, 16);
                // Scout's MSE v1 envelope stores nonce, authentication tag, then ciphertext.
                aes.Decrypt(bytes.AsSpan(4, 12), bytes.AsSpan(32), bytes.AsSpan(16, 16), plaintext);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
            return Parse(plaintext);
        }
        finally
        {
            if (plaintext is not null)
                CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private Dictionary<string, ScoutChatTitle> Parse(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("sessions", out var sessions) ||
            sessions.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Scout's title index does not contain a sessions array.");
        var titles = new Dictionary<string, ScoutChatTitle>(StringComparer.OrdinalIgnoreCase);
        ActiveSessionId = OptionalString(document.RootElement, "activeSessionId");
        var allTitles = new List<string>();
        foreach (var session in sessions.EnumerateArray())
        {
            if (session.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Scout's title index contains an invalid session.");
            var name = OptionalString(session, "name");
            if (!string.IsNullOrWhiteSpace(name))
                allTitles.Add(name);
            var origin = OptionalString(session, "backendOrigin");
            if (origin is not null && origin != "copilot")
                continue;
            var backendId = OptionalString(session, "backendId");
            if (backendId is null || backendId.StartsWith("pending:", StringComparison.Ordinal))
                continue;
            if (!Guid.TryParse(backendId, out var runtimeId))
                throw new InvalidDataException("Scout's title index contains an invalid local runtime ID.");
            var id = OptionalString(session, "id");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
                throw new InvalidDataException("A mapped Scout chat is missing its ID or title.");
            if (!titles.TryAdd(runtimeId.ToString("D"), new(id, name)))
                throw new InvalidDataException("Multiple Scout chats map to the same runtime session.");
        }
        AllTitles = allTitles;
        return titles;
    }

    private static string? OptionalString(JsonElement value, string name)
    {
        if (!value.TryGetProperty(name, out var property) || property.ValueKind == JsonValueKind.Null)
            return null;
        if (property.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"Scout's title index contains an invalid {name} field.");
        return property.GetString();
    }

    private static byte[] ReadFile(string path, int limit)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > limit)
            throw new InvalidDataException("Scout title metadata exceeds the supported size.");
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static byte[] LoadWindowsKey(string keyPath, string localStatePath)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Scout title decryption requires the signed-in Windows account.");
        using var localState = JsonDocument.Parse(ReadFile(localStatePath, 8 * 1024 * 1024));
        if (localState.RootElement.ValueKind != JsonValueKind.Object ||
            !localState.RootElement.TryGetProperty("os_crypt", out var crypto) ||
            crypto.ValueKind != JsonValueKind.Object ||
            !crypto.TryGetProperty("encrypted_key", out var wrapped) ||
            wrapped.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("Scout's Windows key metadata is unavailable.");
        var protectedKey = Convert.FromBase64String(wrapped.GetString()!);
        if (!protectedKey.AsSpan().StartsWith("DPAPI"u8))
            throw new CryptographicException("Unsupported Scout Windows key protection.");
        var storageKey = UnprotectWindows(protectedKey.AsSpan(5).ToArray());
        byte[]? encodedKey = null;
        var key = new byte[32];
        var success = false;
        try
        {
            var envelope = ReadFile(keyPath, 4096);
            if (storageKey.Length != 32 || envelope.Length < 31 || !envelope.AsSpan().StartsWith("v10"u8))
                throw new CryptographicException("Unsupported Scout local key format.");
            encodedKey = new byte[envelope.Length - 31];
            using var aes = new AesGcm(storageKey, 16);
            aes.Decrypt(envelope.AsSpan(3, 12), envelope.AsSpan(15, envelope.Length - 31),
                envelope.AsSpan(envelope.Length - 16), encodedKey);
            var status = Base64.DecodeFromUtf8(encodedKey, key, out var consumed, out var written);
            if (status != OperationStatus.Done || consumed != encodedKey.Length || written != key.Length)
                throw new CryptographicException("Invalid Scout local key encoding.");
            success = true;
            return key;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(storageKey);
            if (encodedKey is not null)
                CryptographicOperations.ZeroMemory(encodedKey);
            if (!success)
                CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[] UnprotectWindows(byte[] encrypted)
    {
        var pinned = GCHandle.Alloc(encrypted, GCHandleType.Pinned);
        var output = new DataBlob();
        try
        {
            var input = new DataBlob { Length = encrypted.Length, Data = pinned.AddrOfPinnedObject() };
            if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not unlock Scout title metadata.");
            var result = new byte[output.Length];
            Marshal.Copy(output.Data, result, 0, result.Length);
            return result;
        }
        finally
        {
            if (output.Data != IntPtr.Zero)
            {
                for (var index = 0; index < output.Length; index++)
                    Marshal.WriteByte(output.Data, index, 0);
                LocalFree(output.Data);
            }
            pinned.Free();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        internal int Length;
        internal IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, uint flags, out DataBlob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
