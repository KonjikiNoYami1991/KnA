using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using KnA.App.ViewModels;
using KnA.Core.Localization;
using KnA.Core.Remote;

namespace KnA.App.Views;

/// <summary>
/// Settings → KnA server: encode on a KnA server (a powerful PC or a homelab server) instead of this computer. Servers
/// on the local network are found by themselves; the password stays in the system's keychain. Back to this computer is
/// one click.
/// </summary>
public sealed class ServerPage : StackPanel
{
    private readonly MainViewModel _vm;
    private readonly Window _owner;
    private readonly ISecretStore _secrets = SecretStores.ForThisSystem();
    private readonly TextBlock _now = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
    private readonly Button _local;
    private readonly TextBox _url, _user, _password;
    private readonly CheckBox _remember;
    private readonly TextBlock _result = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _warning = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkOrange };
    private readonly StackPanel _found = new() { Spacing = 6 };
    private readonly Button _connect;
    private readonly StackPanel _outbox = new() { Spacing = 8 };
    private readonly Border _outboxCard;

    public ServerPage(MainViewModel vm, Window owner)
    {
        _vm = vm;
        _owner = owner;
        Spacing = 14;
        var rs = vm.Queue.Settings.Remote;

        _local = Ui.Button(L.T("Encode on this computer"), async () => { await _vm.DisconnectAsync(); Refresh(); });
        _url = Ui.Text(rs.Url, _ => ShowWarning(), "192.168.1.10:8585 · https://kna.example.com");
        _user = Ui.Text(rs.User, _ => { }, L.T("User name"));
        _password = new TextBox { PasswordChar = '•', PlaceholderText = L.T("Password") };
        if (SavedPassword(rs) is not null) _password.PlaceholderText = L.T("Saved in {0}", _secrets.Name);
        _remember = new CheckBox { Content = L.T("Remember the password in {0}", _secrets.Name), IsChecked = rs.Remember && _secrets.Unavailable is null, IsEnabled = _secrets.Unavailable is null };
        _connect = Ui.Button(L.T("Connect and encode on this server"), ConnectAsync, primary: true);

        Children.Add(Ui.Muted(L.T("A powerful PC or a homelab server runs kna-server; this computer keeps the same program, and the work (encodes, GPU, components) happens there. Files of this computer are uploaded by themselves, and the results come back by themselves into the output folder — also after this computer was switched off.")));
        Children.Add(Ui.Card(new StackPanel { Spacing = 10, Children = { _now, _local } }));
        _outboxCard = Ui.Card(_outbox);
        Children.Add(_outboxCard);

        var search = Ui.Button(L.T("Search the local network"), SearchAsync);
        var form = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Ui.H2(L.T("A KnA server")),
                Ui.Row(8, search),
                _found,
                Ui.Field("Address", _url, L.T("Found by itself on the local network, or typed: an address, a name, an https:// address behind a reverse proxy.")),
                Ui.Columns(Ui.Field("User name", _user), Ui.Field("Password", _password)),
                _remember,
                _secrets.Unavailable is { } why ? Ui.Muted("⚠ " + why) : Ui.Muted(L.T("The password is kept by {0}, never in a file of KnA.", _secrets.Name)),
                _warning,
                Ui.Row(8, _connect),
                _result,
            },
        };
        Children.Add(Ui.Card(form));
        Children.Add(Ui.Card(TransferCard()));
        Children.Add(Ui.Muted(L.T("On a server everything works as here: queue, editor, previews, OCR, AI assistant, the server's presets and wizard, its own files (\"Server files\"); what runs, runs there. Files of this computer are uploaded by themselves (subtitles, audio and fonts too) and the results come back.")));
        Refresh();
        ShowWarning();
    }

    /// <summary>Whole upload or streaming: KnA chooses by the server's free space; the person may force one.</summary>
    private StackPanel TransferCard()
    {
        var help = Ui.Muted("");
        void Explain(TransferMode m) => help.Text = m switch
        {
            TransferMode.Upload => L.T("Always the whole file: the server needs room for it and its result; once it is sent, this computer may be switched off (a server without that room refuses it)."),
            TransferMode.Stream => L.T("Always streamed: the server reads the file from this computer while it encodes and keeps only the result — this computer must stay on and connected (KnA keeps it awake) until the encode is done."),
            _ => L.T("KnA asks the server for its free space: the whole file when it fits with its result (this computer may then be switched off), streaming otherwise (the server reads it from here while it encodes, keeping only the result; this computer stays on and KnA keeps it awake). The connection is measured and the expected time said. Without room even for the result, the video comes back while it is encoded and the file is made here; KnA says so when even that can't be done."),
        };
        var combo = Ui.Combo(new[]
        {
            (TransferMode.Automatic, L.T("Automatic (by the server's free space)")),
            (TransferMode.Upload, L.T("Whole upload")),
            (TransferMode.Stream, L.T("Streaming (the file stays here)")),
        }, _vm.Queue.Settings.Remote.Transfer, m =>
        {
            _vm.Queue.Settings.Remote = _vm.Queue.Settings.Remote with { Transfer = m };
            _vm.Queue.SaveSettings();
            if (_vm.Remote is { } r) r.Transfer = m;
            Explain(m);
        });
        Explain(_vm.Queue.Settings.Remote.Transfer);
        return new StackPanel { Spacing = 8, Children = { Ui.H2(L.T("How files of this computer reach the server")), combo, help } };
    }

    private string? SavedPassword(RemoteServerSettings rs)
    {
        if (string.IsNullOrWhiteSpace(rs.Url) || string.IsNullOrWhiteSpace(rs.User) || _secrets.Unavailable is not null) return null;
        try { return _secrets.Read(SecretStores.Key(KnaClient.NormalizeUrl(rs.Url).ToString(), rs.User)); }
        catch (Exception ex) when (ex is RemoteException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    private void Refresh()
    {
        _now.Text = _vm.Remote is { } r
            ? L.T("Now: on the KnA server {0} ({1}), as {2}.", r.Server?.Name ?? r.Client.BaseUri.Host, r.Client.BaseUri, r.Client.User)
              + (r.Connected ? "" : " " + L.T("Not reachable at the moment: retrying by itself."))
            : L.T("Now: on this computer.");
        _local.IsVisible = _vm.Remote is not null;
        _ = ShowOutboxAsync();
    }

    /// <summary>The account's outbox on the server: how long and how much it keeps, what waits; administrators change it.</summary>
    private async Task ShowOutboxAsync()
    {
        _outboxCard.IsVisible = _vm.Remote is not null;
        if (_vm.Remote is not { } r) return;
        _outbox.Children.Clear();
        _outbox.Children.Add(Ui.H2(L.T("Results waiting on the server")));
        var notify = Ui.Check(L.T("System notification when results are home"), _vm.Queue.Settings.Remote.Notifications, v =>
        {
            _vm.Queue.Settings.Remote = _vm.Queue.Settings.Remote with { Notifications = v };
            _vm.Queue.SaveSettings();
        });
        var box = r.Connected ? await r.RefreshOutboxAsync() : r.Outbox;
        if (_vm.Remote != r) return;
        if (box is null)
        {
            _outbox.Children.Add(Ui.Muted(r.Connected ? L.T("This server keeps results until this computer takes them (an older KnA: no outbox settings).") : L.T("Not reachable at the moment: retrying by itself.")));
            _outbox.Children.Add(notify);
            return;
        }
        _outbox.Children.Add(Ui.Muted(box.Describe() + " " + L.T("They come back by themselves at the next connection; after that the server deletes them.")));
        foreach (var i in box.Items)
            _outbox.Children.Add(Ui.Muted("• " + i.Name + (i.Uploaded ? $" · {i.Bytes / (double)(1L << 30):0.##} GB" : " · " + L.T("in a shared folder"))
                + (i.Until is { } u ? " · " + L.T("kept until {0}", u.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture)) : "")
                + (i.OwnerName is { } o && o != r.Client.User ? $" · {o}" : "")));
        if (r.IsAdmin)
        {
            int days = box.Days, quota = box.QuotaGb;
            var status = Ui.Muted("");
            _outbox.Children.Add(Ui.Columns(
                Ui.Field("Keep results for (days)", Ui.Number(days, 0, 3650, 1, v => days = (int)v, "0"), L.T("0 = until they are collected.")),
                Ui.Field("Outbox per account (GB)", Ui.Number(quota, 0, 1_000_000, 10, v => quota = (int)v, "0"), L.T("0 = no limit. Beyond it the oldest results are deleted first; the newest always stays."))));
            _outbox.Children.Add(Ui.Row(8, Ui.Button(L.T("Save on the server"), async () =>
            {
                try
                {
                    await r.Client.SetOutboxPolicyAsync(days, quota);
                    await ShowOutboxAsync();
                }
                catch (Exception ex) when (ex is RemoteException or HttpRequestException or IOException) { status.Text = "✕ " + ex.Message; }
            }), status));
        }
        _outbox.Children.Add(notify);
    }

    private void ShowWarning()
    {
        try
        {
            var uri = KnaClient.NormalizeUrl(_url.Text ?? "");
            _warning.Text = KnaClient.IsInsecure(uri)
                ? "⚠ " + L.T("Plain HTTP outside the local network: the password and the files travel readable. Use the server's HTTPS address (reverse proxy).")
                : "";
        }
        catch (RemoteException) { _warning.Text = ""; }
    }

    private async Task SearchAsync()
    {
        _found.Children.Clear();
        _found.Children.Add(Ui.Muted(L.T("Searching…")));
        var list = await ServerDiscovery.FindAsync(TimeSpan.FromSeconds(2));
        _found.Children.Clear();
        if (list.Count == 0)
        {
            _found.Children.Add(Ui.Muted(L.T("No KnA server answered on this network (another subnet, a VPN or Docker without host network): type its address.")));
            return;
        }
        foreach (var s in list)
            _found.Children.Add(new Button
            {
                Content = $"{s.Name} · KnA {s.Version} · {s.Platform}\n{s.Url}", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            }.Also(b => b.Click += (_, _) => { _url.Text = s.Url; ShowWarning(); _user.Focus(); }));
    }

    private async Task ConnectAsync()
    {
        _connect.IsEnabled = false;
        _result.Text = L.T("Connecting…");
        try
        {
            var current = _vm.Queue.Settings.Remote;
            var url = KnaClient.NormalizeUrl(_url.Text ?? "").ToString();
            var user = (_user.Text ?? "").Trim();
            if (user.Length == 0) throw new RemoteException(L.T("Enter the user name and the password."));
            var server = current with { Url = url, User = user, Remember = _remember.IsChecked == true, Enabled = true,
                PinnedCertificate = current.Url == url ? current.PinnedCertificate : null };
            var password = string.IsNullOrEmpty(_password.Text) ? SavedPassword(server) : _password.Text;
            if (string.IsNullOrEmpty(password)) throw new RemoteException(L.T("Enter the user name and the password."));
            try { await _vm.ConnectAsync(server, password); }
            catch (RemoteException ex) when (ex.UntrustedCertificate is { } fp)
            {
                // A self-signed certificate: accepted once, then pinned (any other certificate is refused).
                if (!await Ui.ConfirmAsync(_owner, L.T("Certificate"), L.T("The server's HTTPS certificate is not signed by an authority this computer knows (self-signed?).\n\nFingerprint (SHA-256):\n{0}\n\nCompare it with the one of the server and trust it?", KnaClient.Pretty(fp))))
                    throw;
                server = server with { PinnedCertificate = fp };
                await _vm.ConnectAsync(server, password);
            }
            var key = SecretStores.Key(url, user);
            string? kept = null;
            try
            {
                if (server.Remember && _secrets.Unavailable is null) _secrets.Write(key, password);
                else if (_secrets.Unavailable is null) _secrets.Delete(key);
            }
            catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
            {
                kept = ex.Message;
                server = server with { Remember = false };
            }
            _vm.Queue.Settings.Remote = server;
            _vm.Queue.SaveSettings();
            _password.Text = "";
            _result.Text = "✓ " + L.T("Connected: the queue is the server's now.") + (kept is null ? "" : "\n⚠ " + kept);
        }
        catch (RemoteException ex)
        {
            _result.Text = "✕ " + ex.Message + "\n" + L.T("Encoding stays on this computer.");
        }
        finally
        {
            _connect.IsEnabled = true;
            Refresh();
        }
    }
}
