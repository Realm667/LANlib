using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LANlib;

internal static class SessionStore
{
    static byte[] Purpose(string path) => Encoding.UTF8.GetBytes("LANlib/" + Path.GetFileName(path));

    public static T? Read<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        try
        {
            byte[] data = ProtectedData.Unprotect(File.ReadAllBytes(path), Purpose(path), DataProtectionScope.CurrentUser);
            try { return JsonSerializer.Deserialize<T>(data, Package.Json); }
            finally { CryptographicOperations.ZeroMemory(data); }
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FileNotFoundException)
        {
            // A copied, damaged or concurrently removed session is signed out.
            return null;
        }
    }

    public static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(value, Package.Json);
        byte[] encrypted;
        try { encrypted = ProtectedData.Protect(data, Purpose(path), DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(data); }
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, encrypted);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
