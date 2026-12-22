using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AgentSessionMonitor;

internal sealed class ProtectedStateFile
{
    private readonly string path;
    private readonly string legacyPath;
    private readonly byte[] scope;
    internal bool NeedsMigration { get; private set; }

    internal ProtectedStateFile(string name, string? scout, string? code, string? copilot)
    {
        static string Normalize(string? root) => root is null ? "" :
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToUpperInvariant();
        scope = SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{Normalize(scout)}\0{Normalize(code)}\0{Normalize(copilot)}"));
        var file = scout is null && code is null && copilot is null
            ? name + ".dat" : $"{name}-{Convert.ToHexString(scope)}.dat";
        path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgentSessionMonitor", file);
        legacyPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgentMonitor", file);
    }

    internal T Read<T>()
    {
        using var file = OpenForRead();
        if (file.Length > 8 * 1024 * 1024)
            throw new InvalidDataException("Saved monitor state exceeds the supported size.");
        var encrypted = new byte[(int)file.Length];
        file.ReadExactly(encrypted);
        var raw = ProtectedData.Unprotect(encrypted, scope, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<T>(raw) ?? throw new InvalidDataException("Empty monitor state."); }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    private FileStream OpenForRead()
    {
        try { return File.OpenRead(path); }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            // Read old state only when the new path is absent, never when it is corrupt
            // or denied. The validated state is saved to the new path without deleting it.
            var file = File.OpenRead(legacyPath);
            NeedsMigration = true;
            return file;
        }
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
            NeedsMigration = false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(raw);
            File.Delete(temp);
        }
    }
}
