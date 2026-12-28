using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LANlib;

public partial class MainWindow
{
    bool configuringFirewall;

    async Task ShowPeerChecks(Release? item, int session, PeerFirewallStatus policy, string? message)
    {
        var rule = policy.Rule;
        var section = CheckSection("P2P und Firewall");
        var options = prefs.Network ?? new();
        var current = peers;
        var lan = CheckRow(section, "P2P im LAN", "Prüfe TCP 8744 …");
        var rtc = CheckRow(section, "WebRTC", "Prüfe Datenkanal …");
        var firewall = CheckRow(section, "Windows-Firewall", rule switch
        {
            PeerRule.Allowed => "Programmfreigabe vorhanden",
            PeerRule.Block => "Blockregel für TCP 8744",
            PeerRule.Missing => "Keine passende Programmregel",
            PeerRule.Inactive => "LANlib-Regel prüfen",
            _ => "Regeln nicht lesbar"
        }, rule == PeerRule.Allowed && policy.PrivateActive ? true : null, rule switch
        {
            PeerRule.Block => "Prüfe die Blockregel für LANlib.exe in der Windows-Firewall. Sie hat Vorrang.",
            PeerRule.Inactive => "Die vorhandene LANlib-Regel ist deaktiviert oder wurde geändert.",
            PeerRule.Unknown => "Die privaten Programmregeln konnten nicht geprüft werden.",
            _ when !policy.PrivateActive => "Kein privates Netzwerk aktiv. Die Regel für TCP 8744 gilt erst im privaten LAN.",
            _ => "Eingehend · TCP 8744 · Privates Netzwerk · Lokales Subnetz"
        });
        if (rule == PeerRule.Block) firewall.Foreground = policy.PrivateActive ? Brushes.LightCoral : CheckColor(false);
        if (rule is PeerRule.Missing or PeerRule.Inactive or PeerRule.Unknown) firewall.Foreground = CheckColor(false);
        var configure = new Button { Content = "Firewall automatisch konfigurieren" };
        configure.Click += (_, _) =>
        {
            configure.IsEnabled = false;
            ConfigurePeerFirewall(item, session);
        };
        configure.HorizontalAlignment = HorizontalAlignment.Right;
        configure.Margin = new Thickness(0, 6, 0, 0);
        configure.IsEnabled = false;
        configure.ToolTip = "Erlaubt eingehend TCP 8744 für diese LANlib.exe im privaten lokalen Subnetz. Windows fragt nach Administratorrechten.";
        ToolTipService.SetShowOnDisabled(configure, true);
        section.Children.Add(configure);
        if (message != null)
            section.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 13,
                Margin = new Thickness(0, 6, 0, 0), TextAlignment = TextAlignment.Right });

        var webTest = InternetPeers.CheckWebRtc((Grid)Content, data);
        var state = !options.Enabled ? LanPeerState.Disabled :
            prefs.Server?.InternetToken != null ? LanPeerState.InternetMode :
            !online || current == null ? LanPeerState.Offline : await current.CheckLan();
        if (session != overlayId) return;
        if (current != peers) state = LanPeerState.Unconfirmed;
        lan.Text = state switch
        {
            LanPeerState.Disabled => "Im Client deaktiviert",
            LanPeerState.InternetMode => "Internetmodus · Kein LAN-Upload",
            LanPeerState.ServerDisabled => "Am Server deaktiviert",
            LanPeerState.Paused => "Freigabe pausiert",
            LanPeerState.Offline => "Kein Kontakt zum LAN-Server",
            LanPeerState.ListenerFailed => "Lokaler Zugriff auf TCP 8744 fehlgeschlagen",
            LanPeerState.LocalOnly => "Lokal bereit · Server auf diesem PC",
            LanPeerState.ServerUnsupported => "Lokal bereit · Server unterstützt keinen Rücktest",
            LanPeerState.Reachable => "Vom LAN-Server erreichbar",
            LanPeerState.Unreachable => "Vom LAN-Server nicht erreichbar",
            _ => "Rücktest nicht möglich"
        };
        lan.Foreground = state switch
        {
            LanPeerState.Reachable => CheckColor(true),
            LanPeerState.Unreachable or LanPeerState.ListenerFailed => Brushes.LightCoral,
            _ => Foreground
        };
        if (options.ServerOnly && options.Enabled) lan.Text += " · Downloads nur vom Server";
        bool available = await webTest;
        if (session != overlayId) return;
        rtc.Text = available ? "Verfügbar · Lokaler Datenkanal geprüft" : "Datenkanal nicht verfügbar · WebView2 prüfen";
        rtc.Foreground = available ? CheckColor(true) : Brushes.LightCoral;
        configure.IsEnabled = rule == PeerRule.Missing && !configuringFirewall && state != LanPeerState.Reachable;
    }

    async void ConfigurePeerFirewall(Release? item, int session)
    {
        if (configuringFirewall || session != overlayId) return;
        configuringFirewall = true;
        string message;
        try
        {
            var result = await Task.Run(PeerFirewall.Configure);
            message = result == PeerRule.Allowed ? "Firewallregel bestätigt. Netzwerk erneut geprüft." :
                "Keine Freigabe bestätigt. Prüfe das private Netzwerkprofil und die Windows-Firewall.";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { message = "Administratorbestätigung abgebrochen."; }
        catch (Exception ex) { message = "Firewall konnte nicht konfiguriert werden. " + ex.GetBaseException().Message; }
        finally { configuringFirewall = false; }
        if (session == overlayId) ShowChecks(item, firewallMessage: message);
    }
}
