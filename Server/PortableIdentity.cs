using LANlib;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

static partial class Identity
{
    const X509KeyStorageFlags Flags = X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable;
    internal static string FileName(string data) => Path.Combine(data, "identity.bin");

    internal static string InitializeDesktop()
    {
        Initialize(PortableData.Server, Path.Combine(AppContext.BaseDirectory, ServerSettings.Name),
            Path.Combine(PortableData.Legacy, "Server"));
        return PortableData.Server;
    }

    internal static void Initialize(string target, string config, string legacy)
    {
        PortableData.Initialize(target, config, legacy, (source, stage) =>
        {
            PortableData.Copy(source, stage, "catalog.json", "ratings.json", "events.json", "versions.json");
            var old = new FileInfo(Path.Combine(source, "server.pfx"));
            if (old.Exists)
            {
                if (old.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Verknüpfte Identitätsdatei.");
                using var cert = X509CertificateLoader.LoadPkcs12FromFile(old.FullName, null, Flags);
                Store(stage, cert);
            }
            var backups = new DirectoryInfo(Path.Combine(source, "backups"));
            if (!backups.Exists || backups.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            foreach (var zip in backups.EnumerateFiles("LANlib-????-??-??.zip"))
                PortableData.Copy(backups.FullName, Directory.CreateDirectory(Path.Combine(stage, "backups")).FullName, zip.Name);
        });
    }

    internal static X509Certificate2 Load(string data, bool forHosting = false)
    {
        var path = FileName(data);
        if (!File.Exists(path))
        {
            using var created = Generate();
            Store(data, created);
        }
        byte[] raw = SessionStore.Read<byte[]>(path) ?? throw new IOException(
            "Die Serveridentität kann mit diesem Windows-Konto nicht geöffnet werden. Bitte die gesicherte PFX-Datei importieren.");
        // Schannel needs a key container for HTTPS. Only use it during the host lifetime.
        try { return X509CertificateLoader.LoadPkcs12(raw, null, forHosting ? X509KeyStorageFlags.UserKeySet : Flags); }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    internal static void Store(string data, X509Certificate2 cert)
    {
        if (!cert.HasPrivateKey) throw new InvalidDataException("Der private Schlüssel fehlt.");
        byte[] raw = cert.Export(X509ContentType.Pfx);
        try { SessionStore.Write(FileName(data), raw); }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    internal static byte[] Export(string data, string password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 12)
            throw new ArgumentException("Bitte ein Passwort mit mindestens 12 Zeichen verwenden.");
        if (!File.Exists(FileName(data))) throw new IOException("Bitte den Server vor dem Export einmal starten.");
        using var cert = Load(data);
        return cert.ExportPkcs12(Pkcs12ExportPbeParameters.Pbes2Aes256Sha256, password);
    }

    internal static X509Certificate2 ReadExport(byte[] bytes, string password)
    {
        if (string.IsNullOrWhiteSpace(password)) throw new ArgumentException("Bitte das Exportpasswort eingeben.");
        try
        {
            using var unprotected = X509CertificateLoader.LoadPkcs12(bytes, null, Flags);
            throw new InvalidDataException("Nur passwortgeschützte PFX-Dateien sind zulässig.");
        }
        catch (CryptographicException) { }
        var cert = X509CertificateLoader.LoadPkcs12(bytes, password, Flags);
        using var key = cert.GetRSAPrivateKey();
        if (key == null || key.KeySize < 2048 || cert.NotAfter <= DateTime.Now || cert.NotBefore > DateTime.Now ||
            !cert.MatchesHostname("localhost") || !cert.MatchesHostname("127.0.0.1"))
        {
            cert.Dispose();
            throw new InvalidDataException("Keine gültige LANlib-Serveridentität mit privatem Schlüssel.");
        }
        return cert;
    }
}
