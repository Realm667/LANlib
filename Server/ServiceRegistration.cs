using System.ComponentModel;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using Microsoft.Win32;

internal sealed record ServiceRegistration(string CommandLine, string Executable, string Games, bool Legacy)
{
    internal static ServiceRegistration Read(string starter)
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\LANlib")
            ?? throw new InvalidOperationException("Windows-Dienst LANlib ist nicht registriert.");
        return Parse(key.GetValue("ImagePath") as string, key.GetValue("ObjectName") as string, starter);
    }

    internal static ServiceRegistration Parse(string? command, string? account, string starter)
    {
        if (!string.Equals(account, @"NT AUTHORITY\LocalService", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Dienstkonto „{account}“ wird nicht unterstützt. LANlib benötigt LocalService.");
        // Only the two configurations produced by Dienst.ps1 are supported.
        const string pattern = """^\s*(?:"(?<exe>[^"]+)"|(?<exe>[^\s"]+))\s+(?:"(?<games>[^"]+)"|(?<games>[^\s"]+))\s+--service\s*$""";
        var match = Regex.Match(command ?? "", pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        if (!match.Success)
            throw new InvalidOperationException("Ungültiger Dienstaufruf. Erwartet werden Programm, Paketordner und --service.");
        var exe = match.Groups["exe"].Value;
        var games = Path.TrimEndingDirectorySeparator(match.Groups["games"].Value);
        static bool LocalPath(string path) => Path.IsPathFullyQualified(path) && char.IsAsciiLetter(path[0])
            && path.Length > 3 && path[1] == ':' && path[2] == '\\'
            && path.IndexOfAny(Path.GetInvalidPathChars()) < 0 && Path.GetFullPath(path) == path;
        if (!LocalPath(games) || games.Contains('%'))
            throw new InvalidOperationException($"Der Paketordner muss ein lokaler Unterordner sein: {games}");
        bool legacy = !string.Equals(exe, starter, StringComparison.OrdinalIgnoreCase);
        if (!LocalPath(exe) || legacy && !string.Equals(Path.GetFileName(exe), LANlib.Updates.Server, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Unbekannter Dienststarter: {exe}\nErwartet wird LANlib.Server.exe oder {starter}.");
        return new(command!, exe, games, legacy);
    }

    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfigW", ExactSpelling = true,
        SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool ChangeServiceConfig(SafeHandle service, uint type, uint start, uint error,
        string binaryPath, IntPtr group, IntPtr tag, IntPtr dependencies, IntPtr account, IntPtr password, IntPtr display);

    internal static void SetCommand(ServiceController service, string command)
    {
        const uint noChange = 0xffffffff;
        using var handle = service.ServiceHandle;
        if (!ChangeServiceConfig(handle, noChange, noChange, noChange, command, IntPtr.Zero,
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
}
