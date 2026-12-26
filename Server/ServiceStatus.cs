using System.ServiceProcess;
using System.ComponentModel;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Net.Sockets;
using LANlib;

internal record ServiceStatus(string Label, bool Running = false)
{
    internal static readonly string Data = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.CommonApplicationData), "LANlib", "Server");

    // Publish only the public pin. A fresh file avoids reusing a stale ACL from
    // an older installation and keeps readers from observing an empty file.
    internal static void PublishFingerprint(string data, string pin)
    {
        var target = Path.Combine(data, "Fingerprint.txt");
        var temp = Path.Combine(data, $"Fingerprint-{Guid.NewGuid():N}.tmp");
        try
        {
            var acl = new FileSecurity();
            using var identity = WindowsIdentity.GetCurrent();
            acl.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.Modify, AccessControlType.Allow));
            foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
                acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null),
                    FileSystemRights.FullControl, AccessControlType.Allow));
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                FileSystemRights.Read, AccessControlType.Allow));
            using (var output = new FileInfo(temp).Create(FileMode.CreateNew, FileSystemRights.Write,
                FileShare.None, 4096, FileOptions.None, acl))
                output.Write(System.Text.Encoding.ASCII.GetBytes(pin));
            File.Move(temp, target, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Console.Error.WriteLine(e.Message);
            File.WriteAllText(target, pin);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine(e.Message); }
        }
    }

    internal const string VersionHeader = "X-LANlib-Service-Version";
    internal record Probe(string? Fingerprint, string Message, bool AllowManual = false, Version? Runtime = null);

    internal static Version? ReadVersion(HttpResponseMessage response) =>
        response.Headers.TryGetValues(VersionHeader, out var values) &&
        Version.TryParse(values.FirstOrDefault(), out var version) && version.Build >= 0 && version.Revision < 0
            ? version : null;

    internal static string CompareVersion(Version runtime) => runtime.CompareTo(Updates.Current) switch
    {
        < 0 => "Windows-Dienst ist älter",
        > 0 => "Oberfläche ist älter",
        _ => "Versionen stimmen überein"
    };

    internal static async Task<Probe> CheckAsync(Uri origin, string data, string? manual = null,
        ServiceFingerprint? channel = null)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        string? fingerprint = null;
        var file = Path.Combine(data, "Fingerprint.txt");
        string? reason = null;
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length <= 256)
            {
                using var input = new StreamReader(stream);
                fingerprint = (await input.ReadToEndAsync(limit.Token)).Trim().ToUpperInvariant();
            }
        }
        catch (UnauthorizedAccessException) { reason = "Windows verweigert den Lesezugriff"; }
        catch (FileNotFoundException) { reason = "Der Dienst hat die Datei noch nicht erstellt"; }
        catch (IOException) { reason = "Die Datei ist nicht lesbar"; }
        catch (OperationCanceledException) { return new(null, $"Zeitüberschreitung beim Lesen von {file}."); }
        if (fingerprint == null || fingerprint.Length != 64 || !fingerprint.All(char.IsAsciiHexDigit))
        {
            reason ??= "Der Fingerabdruck ist ungültig";
            fingerprint = channel == null ? null : await channel.ReadAsync(limit.Token);
            if (fingerprint != null) reason = null;
            else fingerprint = manual?.Trim().ToUpperInvariant();
            if (fingerprint == null || fingerprint.Length != 64 || !fingerprint.All(char.IsAsciiHexDigit))
                return new(null, $"{reason}. Der Dienst hat noch keinen Fingerabdruck geliefert.\nBei älteren Installationen unten „Dienst aktualisieren“ wählen. Alternativ den SHA-256-Wert aus {file} als Administrator ablesen und hier eingeben.", true);
        }
        try
        {
            using var client = new Connection(origin.AbsoluteUri, fingerprint).Open();
            using var response = await client.GetAsync("login", HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!response.IsSuccessStatusCode)
                return new(null, $"Dienst erreichbar, aber die Anmeldeseite meldet HTTP {(int)response.StatusCode}.");
            return new(fingerprint, "Dienst verbunden", Runtime: ReadVersion(response));
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.SecureConnectionError)
        {
            return new(null, $"Das Zertifikat auf Port {origin.Port} passt nicht zum Fingerabdruck oder ist ungültig. Bitte Zertifikat und Windows-Uhrzeit prüfen.", reason != null);
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or OperationCanceledException)
        {
            return new(null, $"Der Dienst läuft, aber die Webverwaltung antwortet nicht auf Port {origin.Port}. " +
                $"Falls der Start länger dauert, prüfe das Dienstprotokoll unter {Path.Combine(data, "Updates", "Runtime", "Updatefehler.txt")}.");
        }
    }

    internal static ServiceStatus? From(ServiceControllerStatus state) => state switch
    {
        ServiceControllerStatus.Stopped => null,
        ServiceControllerStatus.Running => new("Dienst läuft", true),
        ServiceControllerStatus.StartPending => new("Dienst startet …"),
        ServiceControllerStatus.StopPending => new("Dienst wird beendet …"),
        _ => new("Dienst pausiert oder wechselt den Zustand")
    };

    internal static ServiceStatus? Read()
    {
        try
        {
            using var service = new ServiceController("LANlib");
            return From(service.Status);
        }
        catch (InvalidOperationException e) when (e.InnerException is Win32Exception { NativeErrorCode: 1060 })
        {
            return null; // No service installed. The standalone GUI is available.
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return new("Dienststatus nicht lesbar · Windows-Dienste prüfen");
        }
    }
}
