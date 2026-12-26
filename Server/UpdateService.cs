using LANlib;
using System.Diagnostics;
using System.ServiceProcess;

// The SCM host remains running while its private, replaceable worker is updated.
// LocalService needs no write permission for the installation directory.
sealed class UpdateService(string games) : ServiceBase
{
    internal const int Restart = 42;
    readonly CancellationTokenSource stop = new();
    readonly string runtime = Path.Combine(Updates.Storage(true), "Runtime");
    Process? worker;
    Task? running;

    internal static void RunHost(string games)
    {
        using var host = new UpdateService(games) { ServiceName = "LANlib" };
        Run(host);
    }

    protected override void OnStart(string[] args) => running = Task.Run(RunWorker);

    async Task RunWorker()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                Directory.CreateDirectory(runtime);
                var updates = new Updates(Updates.Server, service: true);
                var info = await updates.Prepare();
                var exe = Path.Combine(runtime, Updates.Server);
                if (info == null || !info.Matches(exe))
                {
                    var stage = exe + ".tmp";
                    File.Copy(info == null ? Environment.ProcessPath! : updates.Download, stage, true);
                    if (info != null && !info.Matches(stage)) throw new InvalidDataException("Dienstupdate ungültig.");
                    File.Move(stage, exe, true);
                }
                if (stop.IsCancellationRequested) return;
                worker = Process.Start(new ProcessStartInfo(exe)
                {
                    UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true,
                    WorkingDirectory = runtime, ArgumentList = { games, "--service", "--service-child", "--restartable" }
                }) ?? throw new IOException("Dienststart fehlgeschlagen.");
                using var registration = stop.Token.Register(() => worker.StandardInput.Close());
                await worker.WaitForExitAsync();
                if (stop.IsCancellationRequested) return;
                if (worker.ExitCode != Restart) throw new IOException($"Server beendet ({worker.ExitCode}).");
                registration.Dispose();
                worker.Dispose();
                worker = null;
            }
        }
        catch (Exception ex) when (!stop.IsCancellationRequested)
        {
            ExitCode = 1;
            try { File.WriteAllText(Path.Combine(runtime, "Updatefehler.txt"), ex.Message); }
            finally { _ = Task.Run(Stop); }
        }
    }

    protected override void OnStop()
    {
        stop.Cancel();
        if (worker == null) return;
        if (running?.Wait(TimeSpan.FromSeconds(15)) == false && !worker.HasExited) worker.Kill();
        worker.Dispose();
    }
}
