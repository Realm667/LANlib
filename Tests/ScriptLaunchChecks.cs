using System.Diagnostics;
using LANlib;

static class ScriptLaunchChecks
{
    public static async Task Run(string root)
    {
        const string argument = "Two words & %PATH% ! ^ < > |";
        var source = Path.Combine(root, "script-source");
        var bin = Directory.CreateDirectory(Path.Combine(source, "bin")).FullName;
        const string script = """
            @echo off
            set "LANLIB_PROBE_TYPE=%~x0"
            set "LANLIB_PROBE_NAME=%~1"
            set "LANLIB_PROBE_EMPTY=[%~2]"
            set "LANLIB_PROBE_PROFILE=[%~3]"
            (set LANLIB_PROBE_ & echo bang!) > result.tmp
            move /y result.tmp result.txt >nul
            :wait
            if exist finished.txt exit /b 17
            "%SystemRoot%\System32\ping.exe" 127.0.0.1 -n 2 >nul
            goto wait
            """;
        foreach (var name in new[] { "start %PATH% & !.cmd", "profile.BAT" })
            File.WriteAllText(Path.Combine(bin, name), script.ReplaceLineEndings("\r\n") + "\r\n");

        var manifest = new Game("script-launch-test", "Script launch test", "1.0.0", "bin/start %PATH% & !.cmd",
            WorkingDirectory: "bin", Arguments: [argument, ""], Launchers: new() { ["Profile"] = "bin/profile.BAT" },
            ProfileArguments: new() { ["Profile"] = ["profile argument"] });
        var manifestPath = Path.Combine(source, Package.Manifest);
        Package.Write(manifestPath, manifest);
        var packages = Path.Combine(root, "script-packages");
        Package.Pack(source, packages);
        var archive = Path.Combine(packages, manifest.Id + ".lanlib.zip");
        Release release;
        using (var input = File.OpenRead(archive)) release = Package.Inspect(input);
        var library = new Library(Path.Combine(root, "script library %PATH% & !"));
        var cached = library.Archive(release);
        Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
        File.Copy(archive, cached);
        await library.Install(release, null, false, _ => { }, default);

        await Play(library, manifest.Id, null, ".cmd", "", argument);
        await Play(library, manifest.Id, "Profile", ".BAT", "profile argument", argument);
        Console.WriteLine("OK  CMD- und BAT-Start aus dem installierten Paket mit Arbeitsordner, Argumenten und Prozessstatus");

        foreach (var invalid in new[]
        {
            manifest with { Exe = "bin/start.ps1" },
            manifest with { Arguments = ["unexpected\"quote"] },
            manifest with { Launchers = new() { ["Profile"] = "bin/absent.cmd" } }
        })
        {
            Package.Write(manifestPath, invalid);
            try { Package.Pack(source, packages); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Ungültiger Skriptstart wurde akzeptiert.");
        }
        Console.WriteLine("OK  Ungültige Skriptdateien, Argumente und fehlende Startdateien werden abgelehnt");
    }

    static async Task Play(Library library, string id, string? profile, string extension, string extra, string argument)
    {
        var app = library.List()[id];
        var folder = Path.Combine(library.Folder(app), "bin");
        var result = Path.Combine(folder, "result.txt");
        var finish = Path.Combine(folder, "finished.txt");
        File.Delete(result);
        File.Delete(finish);
        using var launch = library.Play(app, profile);
        using var process = Process.GetProcessById(launch.Id);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        launch.Dispose();
        try
        {
            for (int i = 0; i < 80 && !File.Exists(result) && !process.HasExited; i++) await Task.Delay(50);
            var lines = File.ReadAllLines(result);
            if (!lines.Contains("LANLIB_PROBE_TYPE=" + extension, StringComparer.OrdinalIgnoreCase) ||
                !lines.Contains("LANLIB_PROBE_NAME=" + argument) || !lines.Contains("LANLIB_PROBE_EMPTY=[]") ||
                !lines.Contains($"LANLIB_PROBE_PROFILE=[{extra}]") || !lines.Contains("bang!") || !library.Running(app))
                throw new Exception("Skriptargumente, Arbeitsordner oder Spielstatus stimmen nicht.");

            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var repair = library.Install(app.Release, null, false, status =>
            {
                if (status.Stage == "Wartet auf Spielende") waiting.TrySetResult();
            }, cancel.Token);
            await Task.WhenAny(waiting.Task, repair).WaitAsync(cancel.Token);
            if (repair.IsCompleted || library.List()[id].Slot != app.Slot)
                throw new Exception("Reparatur hat eine laufende Skriptinstallation ersetzt.");

            File.WriteAllText(finish, "");
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
            await repair;
            if (process.ExitCode != 17 || library.Running(app) || library.List()[id].Slot == app.Slot)
                throw new Exception("Reparatur wurde nach Skriptende nicht abgeschlossen.");
        }
        finally { if (!process.HasExited) process.Kill(); }
    }
}
