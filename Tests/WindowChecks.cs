using LANlib;
using System.Net.Http.Json;
using System.IO.Compression;
using System.Text.Json;
using System.Security.Cryptography;
using System.Windows;
using Microsoft.Web.WebView2.Core;

static class WindowChecks
{
    static async Task Wait(Func<Task<bool>> condition, string name)
    {
        for (int i = 0; i < 120; i++)
        {
            if (await condition()) { Console.WriteLine("OK  " + name); return; }
            await Task.Delay(100);
        }
        throw new Exception(name);
    }

    public static async Task Run(string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "games")).FullName;
        var path = Path.Combine(folder, "demo.lanlib.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using (var manifest = zip.CreateEntry(Package.Manifest).Open())
                JsonSerializer.Serialize(manifest, new Game("probe", "Testspiel", "1.0.0", "test.exe"), Package.Json);
            zip.CreateEntry("test.exe");
        }
        using var stop = new CancellationTokenSource();
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var started = new TaskCompletionSource<(Catalog, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var updates = new UpdateCheck();
        var host = Hosting.Run([folder, "--local", root], (catalog, _, pin) => started.SetResult((catalog, pin)),
            stop.Token, () => new TestAdminHandler(), key, updates);
        try
        {
            var (catalog, pin) = await started.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var origin = new Uri(Package.Read<string>(Path.Combine(root, "endpoint.json")));
            var connection = await Connection.Discover(origin.AbsoluteUri.TrimEnd('/'));
            using var guest = connection.Open();
            guest.DefaultRequestHeaders.Add(WebAdmin.WindowHeader, "wrong");
            await Wait(() => Task.FromResult(catalog.Ready && catalog.Current().Any()), "Testpaket");
            var hash = catalog.Current().Single().Hash;
            var url = "manage/" + hash;
            if ((await guest.GetAsync(url)).IsSuccessStatusCode) throw new Exception("Fremde Fensterkennung akzeptiert");
            Console.WriteLine("OK  Zugriff mit falscher Fensterkennung abgewiesen");
            using var local = connection.Open();
            local.DefaultRequestHeaders.Add(WebAdmin.WindowHeader, key);
            guest.DefaultRequestHeaders.Add("X-LANlib", "1");
            if ((await guest.PostAsJsonAsync("server-update", new {})).StatusCode != System.Net.HttpStatusCode.Unauthorized ||
                (await local.PostAsJsonAsync("server-update", new {})).StatusCode != System.Net.HttpStatusCode.Forbidden ||
                updates.Status.Busy) throw new Exception("Unberechtigte Serveraktualisierung");
            Console.WriteLine("OK  Updateprüfung erfordert Admin-Zugriff und Aktionsheader");
            local.DefaultRequestHeaders.Add("X-LANlib", "1");
            foreach (var body in new[] { new Catalog.Confirmation(catalog.Revision, [hash], false),
                        new Catalog.Confirmation("stale", [hash], true), new Catalog.Confirmation(catalog.Revision, [], true) })
            {
                using var response = await local.PostAsJsonAsync(url + "/delete", body);
                if (response.StatusCode != System.Net.HttpStatusCode.Conflict || !File.Exists(path))
                    throw new Exception("Unbestätigte oder veraltete Löschung");
            }
            Console.WriteLine("OK  Bestätigung, Katalogstand und Versionsliste serverseitig geprüft");
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                var app = new Application();
                var window = new Window { Width = 1200, Height = 750, ShowInTaskbar = false, Left = -16000, Top = -16000,
                    WindowStartupLocation = WindowStartupLocation.Manual };
                window.Loaded += async (_, _) =>
                {
                    try
                    {
                        using var browser = new ServerView();
                        window.Content = browser;
                        browser.Failed += message => Console.Error.WriteLine(message);
                        await browser.Connect(origin, pin, key, Path.Combine(root, "app"));
                        var page = browser.CoreWebView2;
                        page.DOMContentLoaded += (_, _) => Console.WriteLine(page.Source);
                        Task<string> Js(string js) => page.ExecuteScriptAsync(js);
                        Task Until(string js, string name) => Wait(async () => await Js(js) == "true", name);
                        await Until("document.querySelectorAll('#games tr').length===1", "Lokale Verwaltung ohne Internet");
                        await Js("$('checkUpdate').click()");
                        await Until("$('checkUpdate').disabled && $('updateStatus').textContent.includes('Suche')", "Serverprüfung im Programm");
                        await Wait(() => Task.FromResult(updates.Status.Busy), "Prüfung beim Server angekommen");
                        await Until("!requestingUpdate", "Prüfung vom Server bestätigt");
                        updates.Set("Testversion ist aktuell.", false);
                        await Js("refresh()");
                        await Until("!$('checkUpdate').disabled && $('updateStatus').textContent.includes('aktuell')", "Ergebnis der Serverprüfung");
                        await Until("document.fonts.check('800 28px Display') && document.fonts.check('500 16px Chakra')", "Lokale Schriften");
                        await Task.Delay(400);
                        using (var image = File.Create(".test/server-window.png"))
                            await page.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, image);
                        await Js("document.querySelector('#games b').click()");
                        await Until("document.querySelector('#editor').open", "Gemeinsamer Editor");
                        await Js("""
                          form.elements.namedItem('Title').value='Neuer Titel';
                          form.elements.namedItem('Status').value='Funktioniert';
                          const canvas=document.createElement('canvas');canvas.width=12;canvas.height=12;
                          canvas.toBlob(blob=>{
                            for(const id of ['artFile','logoFile','shotFile']){
                             const dt=new DataTransfer();dt.items.add(new File([blob],'test.png',{type:'image/png'}));
                             $(id).files=dt.files;$(id).onchange()
                            }
                            $('commit').click()
                          });
                          """);
                        await Until("!document.querySelector('#editor').open && document.querySelector('#games').textContent.includes('Neuer Titel')",
                            "Speichern und Aktualisieren im Programm");
                        if (catalog.Current().Single().Details is not { Status: GameStatus.Funktioniert, Logo: not null, Screenshots.Length: 1 })
                            throw new Exception("Grafiken fehlen");
                        window.Content = null;
                        browser.Dispose();
                        using var remote = new ServerView();
                        window.Content = remote;
                        await remote.Connect(origin, pin, null, Path.Combine(root, "web"));
                        page = remote.CoreWebView2;
                        await Until("!!document.querySelector('#login')", "Browser ohne lokalen Schlüssel fordert Login");
                        await Js("document.querySelector('#login').value='intern';document.querySelector('#password').value='test';document.querySelector('button').click()");
                        await Until("document.querySelectorAll('#games tr').length===1", "Angemeldeter Admin sieht dieselbe Verwaltung");
                        await Js("$('checkUpdate').click()");
                        await Wait(() => Task.FromResult(updates.Status.Busy), "Serverprüfung als angemeldeter Admin");
                        updates.Set("", false);
                        await Js("document.querySelector('#games button').click();document.querySelector('[data-action=delete]').click()");
                        await Until("document.querySelector('#deletion').open", "Löschbestätigung im Browser");
                        await Js("document.querySelector('#deletion [data-close]').click()");
                        await Until("editing===null && !document.querySelector('#deletion').open", "Löschen abgebrochen");
                        if (!File.Exists(path)) throw new Exception("Abbruch ignoriert");
                        await Js("document.querySelector('#games button').click();document.querySelector('[data-action=delete]').click()");
                        await Until("document.querySelector('#deletion').open", "Erneute Bestätigung");
                        await Js("document.querySelector('#confirm').click()");
                        await Wait(() => Task.FromResult(!File.Exists(path) && !Directory.Exists(Sidecar.Folder(path))),
                            "Bestätigte Löschung des isolierten Testpakets und Side-Ordners");
                        done.SetResult();
                    }
                    catch (Exception ex) { done.TrySetException(ex); }
                    finally { window.Close(); }
                };
                app.Run(window);
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            await done.Task.WaitAsync(TimeSpan.FromSeconds(90));
            thread.Join(5000);
        }
        finally { stop.Cancel(); await host; }
    }
}
