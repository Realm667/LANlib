using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LANlib;

internal static class StartupUpdate
{
    const string Apply = "--lanlib-apply";
    static string Self => Environment.ProcessPath!;
    static string Key(string name) => "." + name + ".update";

    // Called before acquiring a desktop mutex. The signed replacement can thus
    // wait for the previous process to shut down before touching its file.
    internal static bool IsHelper(string[] args, string name)
    {
        if (args.FirstOrDefault() != Apply) return false;
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            if (dir.Name != Key(name) || dir.Parent == null || !int.TryParse(args.ElementAtOrDefault(1), out var pid))
                throw new InvalidDataException("Ungültiger Update-Aufruf.");
            var target = Path.Combine(dir.Parent.FullName, Path.GetFileName(Self));
            using var manifest = File.OpenRead(Path.Combine(dir.FullName, "update.json"));
            var info = Updates.Read(manifest, name);
            if (!info.Matches(Self) || info.Version != Updates.Current.ToString())
                throw new InvalidDataException("Ersatzdatei stimmt nicht mit dem Release überein.");
            try
            {
                using var previous = Process.GetProcessById(pid);
                if (!previous.WaitForExit(60000)) throw new IOException("Die bisherige Version ist noch geöffnet.");
            }
            catch (ArgumentException) { } // Already closed
            string next = Path.Combine(dir.FullName, Guid.NewGuid().ToString("N") + ".tmp");
            string backup = Path.Combine(dir.FullName, "previous.exe");
            try
            {
                File.Copy(Self, next);
                if (!info.Matches(next)) throw new InvalidDataException("Fehler beim Kopieren.");
                File.Replace(next, target, backup);
                try
                {
                    if (!info.Matches(target)) throw new InvalidDataException("Update konnte nicht geprüft werden.");
                    Start(target, args.Skip(2));
                }
                catch
                {
                    File.Replace(backup, target, null);
                    throw;
                }
            }
            finally { File.Delete(next); }
        }
        catch (Exception e) { MessageBox.Show("Bitte LANlib erneut starten.\n" + e.Message, "Update fehlgeschlagen"); }
        return true;
    }

    static void Start(string path, IEnumerable<string> args)
    {
        var start = new ProcessStartInfo(path) { UseShellExecute = false };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Neustart fehlgeschlagen.");
    }

    internal static void Monitor(Window window, TextBlock notice, UpdateCheck check, Button button, TextBlock feedback, Func<Updates> source,
        Func<bool> busy, Func<string[]> args, Action? mandatory = null)
    {
        var stop = new CancellationTokenSource();
        bool staging = false;
        void Display()
        {
            var status = check.Status;
            button.IsEnabled = !status.Busy;
            button.Content = !status.Busy ? "Nach Updates suchen" :
                status.Message == UpdateCheck.Searching ? "Suche läuft …" : "Update läuft …";
            if (status.Message == UpdateCheck.Searching) notice.Visibility = Visibility.Collapsed;
            feedback.Text = status.Message;
            feedback.Visibility = status.Message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        button.Click += (_, _) => check.Request();
        check.Changed += () => window.Dispatcher.InvokeAsync(Display);
        Display();
        window.Closing += (_, e) => { if (staging) e.Cancel = true; };
        window.Closed += (_, _) => stop.Cancel();
        // ServerWindow is constructed before Application.Run installs the dispatcher context.
        window.Loaded += async (_, _) => await Updates.Watch(source, () => !window.IsEnabled || window.OwnedWindows.Count != 0 || busy(),
            async (updates, info) =>
            {
                var arguments = args();
                staging = true;
                var panel = (UIElement)window.Content;
                panel.IsEnabled = false;
                try { await Task.Run(() => Stage(updates, info, arguments)); }
                finally { staging = false; panel.IsEnabled = true; }
                window.Close();
            }, (message, required) =>
            {
                if (stop.IsCancellationRequested) return;
                if (required) mandatory?.Invoke();
                notice.Text = message;
                notice.ToolTip = message;
                notice.Visibility = Visibility.Visible;
            }, stop.Token, check: check);
    }

    internal static void Stage(Updates updates, UpdateInfo info, string[] args)
    {
        var dir = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, Key(info.Name)));
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Verknüpfter Updateordner.");
        string file = Path.Combine(dir.FullName, Path.GetFileName(Self));
        string temp = file + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.Copy(updates.Download, temp);
            if (!info.Matches(temp)) throw new InvalidDataException("Ersatzdatei konnte nicht geprüft werden.");
            File.Move(temp, file, true);
            Package.Write(Path.Combine(dir.FullName, "update.json"), info);
            Start(file, [Apply, Environment.ProcessId.ToString(), ..args]);
        }
        finally { File.Delete(temp); }
    }

    internal static bool Allow(string name, string[] args, Connection? server = null)
    {
        var updates = new Updates(name, server);
        var config = name == Updates.Client ? PortableSettings.ClientFile : Path.Combine(AppContext.BaseDirectory, "LANlib.Server.json");
        var initialized = Path.Combine(Updates.Storage(), name + ".initialized");
        var label = new TextBlock { Text = "Updates werden geprüft …", FontSize = 15, Foreground = Brushes.White };
        var dialog = new Window
        {
            Title = "LANlib · " + updates.Component, Width = 480, Height = 146,
            ShowInTaskbar = name != Updates.Server,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush(Color.FromRgb(16, 16, 38)),
            Content = new StackPanel { Margin = new Thickness(22,16,22,12), Children = {
                new TextBlock { Text = $"LANlib {updates.Component}   ·   {Updates.Current}", FontSize = 20,
                    Foreground = Brushes.Turquoise, FontWeight = FontWeights.Bold, Margin = new Thickness(0,0,0,8) }, label } }
        };
        bool done = false;
        dialog.Closing += (_, e) => e.Cancel = !done;
        dialog.Loaded += async (_, _) =>
        {
            var progress = new Progress<string>(s => label.Text = s);
            while (true)
            {
                try
                {
                    var next = await Task.Run(() =>
                    {
                        if (!File.Exists(initialized))
                        {
                            if (File.Exists(config)) updates.ImportLegacy(Path.Combine(PortableData.Legacy, "Updates"));
                            Directory.CreateDirectory(Updates.Storage());
                            File.WriteAllText(initialized, Updates.Current.ToString());
                        }
                        return updates.Prepare(progress);
                    });
                    if (next != null)
                    {
                        label.Text = "Update wird installiert. LANlib startet neu …";
                        await Task.Run(() => Stage(updates, next, args));
                    }
                    done = true;
                    dialog.DialogResult = next == null;
                    return;
                }
                catch (Exception e)
                {
                    if (MessageBox.Show(dialog, e.Message + "\n\nErneut versuchen?", "LANlib · Pflichtupdate",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes) continue;
                    done = true;
                    dialog.DialogResult = false;
                    return;
                }
            }
        };
        return dialog.ShowDialog() == true;
    }
}
