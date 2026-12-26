using System.Diagnostics;
using System.Security.Principal;
using System.ServiceProcess;
using System.Windows;
using LANlib;
using Microsoft.Win32;

// The elevated process accepts no paths or service names. The installed SCM
// starter consumes the same signed cache it uses for its own offline updates.
internal static class ServiceMaintenance
{
    internal const string Command = "--update-installed-service";
    const string Required = Updates.Server + ".required.json";

    static async Task<UpdateInfo> Manifest()
    {
        foreach (var file in new[] {
            Path.Combine(AppContext.BaseDirectory, "." + Updates.Server + ".update", "update.json"),
            Path.Combine(Updates.Storage(), Required),
            Environment.ProcessPath! + ".json" })
        {
            if (!File.Exists(file) || new FileInfo(file).Length > 8192) continue;
            try
            {
                using var input = File.OpenRead(file);
                var info = Updates.Read(input, Updates.Server);
                if (info.Version == Updates.Current.ToString()) return info;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException
                or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException) { }
        }
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 8192 };
        var url = $"https://github.com/Realm667/LANlib/releases/download/v{Updates.Current}/{Updates.Server}.json";
        using var stream = new MemoryStream(await http.GetByteArrayAsync(url));
        return Updates.Read(stream, Updates.Server);
    }

    static void CheckRequirement(string path)
    {
        if (!File.Exists(path)) return;
        using var file = File.OpenRead(path);
        if (Version.Parse(Updates.Read(file, Updates.Server).Version) > Updates.Current)
            throw new InvalidDataException("Der Dienst benötigt eine neuere Version. Bitte zuerst die Oberfläche aktualisieren.");
    }

    internal static void Install(string folder, string source, UpdateInfo info, Action stop, Action start)
    {
        if (info.Check(Updates.Server) != Updates.Current || !info.Matches(source))
            throw new InvalidDataException("Das Serverprogramm entspricht nicht der signierten Version.");
        var required = Path.Combine(folder, Required);
        var download = Path.Combine(folder, Updates.Server + ".download");
        CheckRequirement(required);
        var stage = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".part");
        var manifest = stage + ".json";
        var backup = stage + ".previous";
        try
        {
            using (var input = File.OpenRead(source))
            using (var output = File.Open(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                input.CopyTo(output);
            if (!info.Matches(stage)) throw new InvalidDataException("Dienstupdate konnte nicht verifiziert werden.");
            using (var output = File.Open(manifest, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                System.Text.Json.JsonSerializer.Serialize(output, info, Package.Json);
            stop();
            try
            {
                CheckRequirement(required);
                bool replace = File.Exists(download);
                if (replace) File.Replace(stage, download, backup);
                else File.Move(stage, download);
                try { File.Move(manifest, required, true); }
                catch
                {
                    if (replace) File.Move(backup, download, true);
                    else File.Delete(download);
                    throw;
                }
                File.Delete(backup);
            }
            finally { start(); }
        }
        finally { File.Delete(stage); File.Delete(manifest); }
    }

    internal static async Task<int> Run()
    {
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
                throw new UnauthorizedAccessException("Windows-Administratorrechte erforderlich.");
            using var service = new ServiceController("LANlib");
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\LANlib");
            var starter = Path.Combine(ServiceStatus.Data, "LANlib.Service.exe");
            var image = key?.GetValue("ImagePath") as string;
            if (image == null || !image.StartsWith($"\"{starter}\" ", StringComparison.OrdinalIgnoreCase) ||
                !image.EndsWith(" --service", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(key?.GetValue("ObjectName") as string, @"NT AUTHORITY\LocalService", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Bitte die LANlib-Dienstinstallation mit Dienst.ps1 prüfen.");
            var folder = Updates.Storage(true);
            foreach (var path in new[] { Path.GetDirectoryName(ServiceStatus.Data)!, ServiceStatus.Data, folder,
                Path.Combine(folder, "Runtime"), starter })
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Verknüpfung im Dienstpfad. Update abgebrochen.");
            if (service.Status != ServiceControllerStatus.Running)
                throw new InvalidOperationException("Der Dienst läuft gerade nicht.");
            var runtime = Path.Combine(folder, "Runtime", Updates.Server);
            foreach (var exe in new[] { starter, runtime })
            {
                if (!File.Exists(exe)) continue;
                var version = FileVersionInfo.GetVersionInfo(exe).ProductVersion?.Split('+')[0];
                if (Version.TryParse(version, out var installed) && installed > Updates.Current)
                    throw new InvalidOperationException("Der Dienst ist neuer. Bitte zuerst die Oberfläche aktualisieren.");
            }
            var info = await Manifest();
            var timeout = TimeSpan.FromSeconds(35);
            Install(folder, Environment.ProcessPath!, info, () =>
            {
                service.Stop(false);
                service.WaitForStatus(ServiceControllerStatus.Stopped, timeout);
            }, () =>
            {
                service.Start();
                service.WaitForStatus(ServiceControllerStatus.Running, timeout);
            });
            var deadline = Environment.TickCount64 + 60000;
            while (Environment.TickCount64 < deadline)
            {
                await Task.Delay(1000);
                service.Refresh();
                if (service.Status == ServiceControllerStatus.Stopped) break;
                var probe = await ServiceStatus.CheckAsync(new Uri("https://127.0.0.1:8743/"), ServiceStatus.Data);
                if (probe.Runtime >= Updates.Current) return 0;
            }
            throw new IOException("Der aktualisierte Server hat sich noch nicht gemeldet. Bitte den Dienst und Updates\\Runtime\\Updatefehler.txt im Dienstordner prüfen.");
        }
        catch (Exception e)
        {
            MessageBox.Show(e.GetBaseException().Message, "LANlib · Dienstupdate", MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }
    }
}
