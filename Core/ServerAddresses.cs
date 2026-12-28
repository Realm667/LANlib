namespace LANlib;

public enum ConnectionMode { Automatic, Lan, Internet }

// These are two routes to the same pinned server. Never store authorization in either URI.
public record ServerAddresses(string? Lan, string? Internet, ConnectionMode Mode = ConnectionMode.Automatic)
{
    public static ServerAddresses FromLegacy(Connection? active) =>
        active != null && Connection.Endpoint(active.Address).Port == 8745
            ? new(null, active.Address) : new(active?.Address, null);

    public static ServerAddresses Parse(string local, string external, string port, ConnectionMode mode)
    {
        string? lan = null, internet = null;
        if (!string.IsNullOrWhiteSpace(local))
        {
            var uri = Connection.Endpoint(local);
            if (uri.Port == 8745) throw new ArgumentException("Den Internetzugang bitte im externen Feld eintragen.");
            lan = Connection.Canonical(uri);
        }
        if (!string.IsNullOrWhiteSpace(external))
        {
            var uri = Connection.Endpoint(external);
            if (!int.TryParse(port, out int number) || number is < 1 or > 65535)
                throw new ArgumentException("Der externe Port muss zwischen 1 und 65535 liegen.");
            internet = $"https://{uri.Host}:{number}/";
        }
        if (lan == null && (mode == ConnectionMode.Lan || internet == null))
            throw new ArgumentException("Bitte einen LAN-Server auswählen oder die Adresse eintragen.");
        if (internet == null && mode == ConnectionMode.Internet)
            throw new ArgumentException("Bitte die externe Serveradresse eintragen.");
        if (lan == internet) throw new ArgumentException("Für LAN und Internet bitte unterschiedliche Anschlüsse verwenden.");
        return new(lan, internet, mode);
    }

    public Connection? LocalAlternative(Connection current, FoundServer[] found)
    {
        if (Mode == ConnectionMode.Internet) return null;
        var address = found.FirstOrDefault(x => x.Server.Fingerprint == current.Fingerprint)?.Server.Address ?? Lan;
        return address == null || address == current.Address || address == Internet
            ? null : new Connection(address, current.Fingerprint);
    }

    public Connection? ExternalAlternative(Connection current, string? token) =>
        Mode == ConnectionMode.Automatic && Internet != null && current.InternetToken == null && !string.IsNullOrEmpty(token)
            ? new Connection(Internet, current.Fingerprint, token) : null;
}
