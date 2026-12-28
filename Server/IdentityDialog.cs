using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

public partial class ServerWindow
{
    void TransferIdentity(object sender, RoutedEventArgs args)
    {
        if (managed || run != null || maintaining || updates.Status.Busy) return;
        bool export = sender == ExportKey;
        string title = export ? "Serveridentität exportieren" : "Serveridentität importieren";
        FileDialog picker = export ? new SaveFileDialog { FileName = "LANlib-Identität.pfx" } : new OpenFileDialog();
        picker.Title = title;
        picker.Filter = "Passwortgeschützte Serveridentität (*.pfx)|*.pfx";
        picker.DefaultExt = ".pfx";
        maintaining = true;
        try
        {
            if (picker.ShowDialog(this) != true) return;
            string path = picker.FileName;
            if (!path.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase)) throw new IOException("Bitte eine PFX-Datei wählen.");
            var input = new PasswordBox { Padding = new Thickness(10, 7, 10, 7) };
            var repeat = new PasswordBox { Padding = input.Padding };
            var body = new StackPanel { Margin = new Thickness(22) };
            var dialog = new Window
            {
                Owner = this, Title = title, Width = 475, SizeToContent = SizeToContent.Height, Content = body,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
                Background = Background, Foreground = Foreground, FontFamily = FontFamily, FontSize = FontSize
            };
            body.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = export
                ? "Die Datei enthält den privaten Schlüssel. Wähle ein Passwort mit mindestens 12 Zeichen und bewahre es getrennt von der Datei auf."
                : "Gib das Passwort ein, das du beim Export auf dem bisherigen Server festgelegt hast." });
            void Field(string name, PasswordBox box)
            {
                body.Children.Add(new TextBlock { Text = name, Margin = new Thickness(0, 12, 0, 5) });
                System.Windows.Automation.AutomationProperties.SetName(box, name);
                box.Background = Folder.Background;
                box.Foreground = box.CaretBrush = Foreground;
                box.BorderBrush = Folder.BorderBrush;
                body.Children.Add(box);
            }
            Field("Passwort", input);
            if (export) Field("Passwort wiederholen", repeat);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 0, 0) };
            var ok = new Button { Content = export ? "Exportieren" : "Prüfen", IsDefault = true, Style = ExportKey.Style };
            actions.Children.Add(new Button { IsCancel = true, Content = "Abbrechen", Style = ExportKey.Style, Margin = ExportKey.Margin });
            actions.Children.Add(ok);
            body.Children.Add(actions);
            void Validate(object? _, RoutedEventArgs e) => ok.IsEnabled = input.Password.Length > 0 &&
                (!export || input.Password.Length >= 12 && input.Password == repeat.Password);
            input.PasswordChanged += Validate;
            repeat.PasswordChanged += Validate;
            ok.IsEnabled = false;
            ok.Click += (_, _) => dialog.DialogResult = true;
            dialog.Loaded += (_, _) => input.Focus();
            if (dialog.ShowDialog() != true || ServiceStatus.Read() != null || run != null) return;
            Identity.InitializeDesktop();
            if (export)
            {
                var backup = Identity.Export(data, input.Password);
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try { File.WriteAllBytes(temp, backup); File.Move(temp, path, true); }
                finally { File.Delete(temp); }
                MessageBox.Show(this, "Die Serveridentität wurde passwortgeschützt gespeichert.", title);
                return;
            }
            if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("Die PFX-Datei ist zu groß.");
            using var cert = Identity.ReadExport(File.ReadAllBytes(path), input.Password);
            string fingerprint = cert.GetCertHashString(HashAlgorithmName.SHA256);
            if (MessageBox.Show(this, "Vergleiche den SHA-256-Fingerabdruck mit dem bisherigen Server.\n\n" + fingerprint +
                "\n\nDiese Identität übernehmen? Eine vorhandene lokale Identität wird ersetzt.",
                title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            Identity.Store(data, cert);
            MessageBox.Show(this, "Identität übernommen. Du kannst den Server jetzt starten.", title);
        }
        catch (CryptographicException) { MessageBox.Show(this, "Passwort oder PFX-Datei ungültig.", title); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, title); }
        finally { maintaining = false; Controls(); }
    }
}
