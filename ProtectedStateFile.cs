using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ScoutChatMonitor;

internal sealed class ProtectedStateFile
{
    private readonly string path;
    private readonly byte[] scope;

    internal ProtectedStateFile(string name, string? scout, string? code, string? copilot)
    {
        static string Normalize(string? root) => root is null ? "" :
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToUpperInvariant();
        scope = SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{Normalize(scout)}\0{Normalize(code)}\0{Normalize(copilot)}"));
        var file = scout is null && code is null && copilot is null
            ? name + ".dat" : $"{name}-{Convert.ToHexString(scope)}.dat";
        path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgentMonitor", file);
    }

    internal T Read<T>()
    {
        using var file = File.OpenRead(path);
        if (file.Length > 8 * 1024 * 1024)
            throw new InvalidDataException("Saved monitor state exceeds the supported size.");
        var encrypted = new byte[(int)file.Length];
        file.ReadExactly(encrypted);
        var raw = ProtectedData.Unprotect(encrypted, scope, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<T>(raw) ?? throw new InvalidDataException("Empty monitor state."); }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    internal void Write<T>(T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var raw = JsonSerializer.SerializeToUtf8Bytes(value);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, ProtectedData.Protect(raw, scope, DataProtectionScope.CurrentUser));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(raw);
            File.Delete(temp);
        }
    }
}
