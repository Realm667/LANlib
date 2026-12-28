using System.Diagnostics;
using System.Security.Principal;
using System.Windows;

internal static class InternetFirewall
{
    internal const string Command = "--internet-firewall";

    // Only the script shipped inside this server build can run elevated.
    // No browser input, script from the installation directory or network download.
    internal static ProcessStartInfo PowerShell()
    {
        using var resource = typeof(InternetFirewall).Assembly.GetManifestResourceStream("LANlib.Dienst.ps1")
            ?? throw new IOException("Die integrierte Dienst.ps1 fehlt.");
        using var reader = new StreamReader(resource);
        string script = reader.ReadToEnd();
        var directory = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0");
        var info = new ProcessStartInfo(Path.Combine(directory, "powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory,
            RedirectStandardError = true,
            ArgumentList = { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
                "& {\n" + script + "\n} -InternetFirewall An | Out-Null" }
        };
        info.Environment["PSModulePath"] = Path.Combine(directory, "Modules");
        info.Environment["ProgramData"] = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        return info;
    }

    internal static async Task<int> Run()
    {
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
                throw new UnauthorizedAccessException("Windows-Administratorrechte erforderlich.");
            ServiceRegistration.Read(Path.Combine(ServiceStatus.Data, "LANlib.Service.exe"));
            using var shell = Process.Start(PowerShell()) ?? throw new IOException("Windows PowerShell fehlt.");
            var error = await shell.StandardError.ReadToEndAsync();
            await shell.WaitForExitAsync();
            if (shell.ExitCode != 0 || !string.IsNullOrWhiteSpace(error))
                throw new IOException("Firewallregel konnte nicht bestätigt werden. Bitte TCP 8745 im privaten Netzwerkprofil prüfen.\n" +
                    error.Trim()[..Math.Min(error.Trim().Length, 600)]);
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "LANlib · Windows-Firewall", MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }
    }
}
