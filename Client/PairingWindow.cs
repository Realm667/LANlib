using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Input;

namespace LANlib;

internal partial class PairingWindow : Window
{
    readonly CancellationTokenSource closed = new();
    public Account? Account { get; private set; }

    public PairingWindow(Connection? server, bool firstConnection)
    {
        InitializeComponent();
        if (server != null)
        {
            Target.Text = "Server · " + server.Address;
            Target.Visibility = Visibility.Visible;
            if (firstConnection)
            {
                Pin.Text = "Vor dem Verbinden SHA-256 vergleichen\n" +
                    server.Fingerprint[..32] + "\n" + server.Fingerprint[32..];
                Pin.Visibility = Visibility.Visible;
            }
        }
        Loaded += (_, _) => Username.Focus();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Closed += (_, _) => { Password.Clear(); closed.Cancel(); closed.Dispose(); };
    }

    async void LogIn(object sender, RoutedEventArgs args)
    {
        if (!Submit.IsEnabled) return;
        var cancel = closed.Token;
        Error.Visibility = Visibility.Collapsed;
        Username.IsEnabled = Password.IsEnabled = Submit.IsEnabled = false;
        Submit.Content = "Anmeldung läuft …";
        try
        {
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new() })
                { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 8 * 1024 * 1024 };
            var login = new DashboardApi(http).SignIn(Username.Text, Password.Password, cancel);
            Password.Clear();
            Account = await login;
            if (!cancel.IsCancellationRequested) DialogResult = true;
        }
        catch (Exception ex)
        {
            if (cancel.IsCancellationRequested) return;
            Error.Text = ex switch
            {
                ArgumentException => "Bitte Benutzername oder E-Mail und Passwort eingeben.",
                HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } => "Benutzername oder Passwort stimmt nicht.",
                HttpRequestException { StatusCode: HttpStatusCode.Forbidden } => "Anmeldung abgelehnt. Bitte die Kontofreigabe in LANdash prüfen.",
                HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "Zu viele Versuche. Bitte später erneut anmelden.",
                _ => "Anmeldung bei LANdash fehlgeschlagen. Bitte erneut versuchen."
            };
            Error.Visibility = Visibility.Visible;
            Username.IsEnabled = Password.IsEnabled = Submit.IsEnabled = true;
            Submit.Content = "LANlib verbinden";
            if (string.IsNullOrWhiteSpace(Username.Text)) Username.Focus();
            else Password.Focus();
        }
    }
}
