using Avalonia;
using Avalonia.Platform.Storage;
using Avalonia.Controls;
using Avalonia.Layout;
using KnA.Core.Localization;
using KnA.Core.Music;
using KnA.Core.Queue;
using KnA.Core.Remote;

namespace KnA.App.Views;

/// <summary>
/// Settings → Subsonic libraries: accounts of Subsonic / OpenSubsonic servers (Navidrome, gonic, Airsonic-Advanced,
/// Ampache, LMS…), the password or API key in the system's keychain; a test button that says what the server is and
/// supports. Saved at once, as the web UI does.
/// </summary>
public sealed class SubsonicPage : StackPanel
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly QueueService _queue;
    private readonly Window _owner;
    private readonly ISecretStore _secrets = SecretStores.ForThisSystem();
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly StackPanel _form = new() { Spacing = 10, IsVisible = false };
    private SubsonicAccount _editing = new();
    private readonly TextBox _name, _url, _user, _secret, _folder, _rHost, _rPort, _rUser, _rSecret, _rShare, _rFolder, _rKey;
    private readonly ComboBox _rKind;
    private SubsonicRemoteKind? _rKindValue;
    private string? _hostKey;
    private readonly Control _folderField, _remoteFields, _shareField, _portField, _keyField;
    private readonly TextBlock _hostKeyNote = Ui.Muted("");
    private Button? _forgetKey;
    private readonly ComboBox _auth;
    private SubsonicAuth _authValue;
    private readonly Control _userField;
    private readonly TextBlock _secretLabel = Ui.Label("Password"), _rSecretLabel = Ui.Label("Password"), _secretNote = Ui.Muted(""), _result = Ui.Muted("", 13);

    public SubsonicPage(QueueService queue, Window owner, SubsonicRuleService? rules = null, RemoteQueue? remote = null)
    {
        _queue = queue;
        _owner = owner;
        Spacing = 14;
        _name = Ui.Text("", _ => { }, L.T("Optional"));
        _url = Ui.Text("", _ => { }, "192.168.1.10:4533 · https://music.example.com");
        _user = Ui.Text("", _ => { }, L.T("User name"));
        _secret = new TextBox { PasswordChar = '•' };
        _auth = Ui.Combo(new[] { (SubsonicAuth.Password, L.T("User and password")), (SubsonicAuth.ApiKey, L.T("API key (OpenSubsonic)")) },
            SubsonicAuth.Password, a => { _authValue = a; ShowAuth(); });
        _userField = Ui.Field("User name", _user);
        var secretField = new StackPanel { Spacing = 4, Children = { _secretLabel, _secret, _secretNote } };
        _folder = Ui.Text("", _ => { }, L.T("Optional: the library's folder as KnA sees it (share, volume…)"), mono: true);
        var pick = Ui.Button(L.T("Change…"), async () =>
        {
            var r = await _owner.StorageProvider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions { Title = L.T("Music folder, to write results back") });
            if (r.FirstOrDefault()?.TryGetLocalPath() is { } p) _folder.Text = p;
        });
        var writeTest = Ui.Button(L.T("Test writing"), WriteTestAsync);
        _rHost = Ui.Text("", _ => { }, "nas.local");
        _rPort = Ui.Text("", _ => { }, L.T("Default"));
        _rUser = Ui.Text("", _ => { });
        _rSecret = new TextBox { PasswordChar = '•' };
        _rShare = Ui.Text("", _ => { }, "music");
        _rFolder = Ui.Text("", _ => { }, "/srv/music", mono: true);
        _shareField = Ui.Field("Share", _rShare);
        _portField = Ui.Field("Port", _rPort);
        _rKey = Ui.Text("", _ => ShowRemote(), L.T("Optional: signs in with the key instead of a password"), mono: true);
        var pickKey = Ui.Button(L.T("Change…"), async () =>
        {
            var r = await _owner.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions { Title = L.T("Private SSH key") });
            if (r.Count > 0 && r[0].TryGetLocalPath() is { } p) _rKey.Text = p;
        });
        DockPanel.SetDock(pickKey, Dock.Right);
        pickKey.Margin = new Avalonia.Thickness(8, 0, 0, 0);
        _keyField = Ui.Field("Private SSH key", new DockPanel { Children = { pickKey, _rKey } }, L.T("Its file stays where it is: KnA reads it when it connects (OpenSSH, PEM or PuTTY)."));
        _rKind = Ui.Combo(new (SubsonicRemoteKind?, string)[]
        {
            (null, L.T("A folder of this computer (or none)")), (SubsonicRemoteKind.Sftp, "SFTP"), (SubsonicRemoteKind.Smb, "SMB (Windows / Samba share)"),
        }, null, k => { _rKindValue = k; ShowRemote(); });
        _remoteFields = new StackPanel
        {
            Spacing = 10, IsVisible = false,
            Children =
            {
                Ui.Columns(Ui.Field("Host", _rHost), _portField), _keyField, Ui.Columns(Ui.Field("User name", _rUser), new StackPanel { Spacing = 4, Children = { _rSecretLabel, _rSecret } }),
                Ui.Columns(_shareField, Ui.Field("Folder of the library", _rFolder)),
                Ui.Row(8, _hostKeyNote, _forgetKey = Ui.Button(L.T("Forget the key"), () => { _hostKey = null; ShowRemote(); })),
            },
        };
        var folderRow = new DockPanel();
        var folderButtons = Ui.Row(6, pick);
        folderButtons.Margin = new Avalonia.Thickness(8, 0, 0, 0);
        DockPanel.SetDock(folderButtons, Dock.Right);
        folderRow.Children.Add(folderButtons);
        folderRow.Children.Add(_folder);

        Children.Add(Ui.Muted(L.T("Music libraries of a Subsonic / OpenSubsonic server (Navidrome, gonic, Airsonic-Advanced, Ampache, LMS…): KnA reads them through the server's API.")
            + " " + (_secrets.Unavailable is { } why ? "⚠ " + why : L.T("The password is kept by {0}, never in a file of KnA.", _secrets.Name))));
        if (remote is not null)
            Children.Add(Ui.Muted("🌐 " + L.T("Connected to a KnA server: conversions and automatic rules use the libraries of your account there (added on the server's web page). The libraries below are this computer's, used when the app is not connected.")));
        Children.Add(Ui.Card(new StackPanel { Spacing = 10, Children = { Ui.H2(L.T("Subsonic libraries")), _list, Ui.Row(8, Ui.Button(L.T("Add a library"), () => Edit(null))) } }));
        var cancel = Ui.Button(L.T("Cancel"), () => { _form.IsVisible = false; });
        var buttons = Ui.Row(8, Ui.Button(L.T("Test the connection"), TestFormAsync), cancel, Ui.Button(L.T("Save"), Save, primary: true));
        _form.Children.Add(Ui.Columns(Ui.Field("Name", _name), Ui.Field("Address", _url)));
        _form.Children.Add(Ui.Field("Sign in with", _auth));
        _form.Children.Add(Ui.Columns(_userField, secretField));
        _form.Children.Add(Ui.Field("Write results back through", _rKind,
            L.T("The Subsonic API cannot upload files: to put results next to the originals KnA needs the library's folder (a mounted share, a Docker volume…). Empty = results are only downloaded.")));
        _folderField = folderRow;
        _form.Children.Add(folderRow);
        _form.Children.Add(_remoteFields);
        _form.Children.Add(Ui.Row(8, writeTest));
        _form.Children.Add(buttons);
        _form.Children.Add(_result);
        var formCard = Ui.Card(_form);
        formCard.Bind(IsVisibleProperty, _form.GetObservable(IsVisibleProperty));   // no empty card while nothing is edited
        Children.Add(formCard);
        // client mode: the libraries above rest with this computer's queue, the rules are those the server runs
        Children.Add(Ui.Card(new SubsonicRulesPanel(owner, remote is not null ? new ServerSubsonicRules(remote.Client) : new LocalSubsonicRules(queue, rules))));
        RenderList();
    }

    private List<SubsonicAccount> Accounts => _queue.Settings.Subsonic;

    private string? Saved(SubsonicAccount a)
    {
        if (_secrets.Unavailable is not null) return null;
        try { return _secrets.Read(a.KeychainKey); }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or RemoteException) { return null; }
    }

    private void RenderList()
    {
        _list.Children.Clear();
        if (Accounts.Count == 0) _list.Children.Add(Ui.Muted(L.T("No library yet.")));
        foreach (var a in Accounts.ToList())
        {
            var result = Ui.Muted("");
            var head = Ui.Row(8,
                new TextBlock { Text = a.Display, FontWeight = Avalonia.Media.FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                Ui.Muted(a.Auth == SubsonicAuth.ApiKey ? L.T("API key") : a.User),
                Saved(a) is null ? Ui.Muted("⚠ " + L.T("no password saved")) : new Control());
            var actions = Ui.Row(6,
                Ui.Button(L.T("Test"), async () => { result.Text = L.T("Connecting…"); result.Text = Describe(await SubsonicCheck.TestAsync(Http, a, Saved(a))); }),
                Ui.Button(L.T("Edit"), () => Edit(a)),
                Ui.Button(L.T("Remove"), async () =>
                {
                    if (!await Ui.ConfirmAsync(_owner, L.T("Remove"), L.T("Remove the library {0} from KnA? Nothing changes on the server.", a.Display))) return;
                    Forget(a);
                    Accounts.RemoveAll(x => x.Id == a.Id);
                    _queue.SaveSettings();
                    RenderList();
                }));
            _list.Children.Add(Ui.Card(new StackPanel { Spacing = 6, Children = { head, Ui.Muted(a.Name.Length > 0 ? a.Url : ""), actions, result } }, 10));
        }
    }

    private void ShowAuth()
    {
        var key = _authValue == SubsonicAuth.ApiKey;
        _userField.IsVisible = !key;
        _secretLabel.Text = L.T(key ? "API key" : "Password").ToUpper(System.Globalization.CultureInfo.CurrentCulture);
        _secretNote.Text = Saved(_editing with { Auth = _authValue }) is not null && Same(_editing) ? L.T("Saved in {0}: leave empty to keep it.", _secrets.Name) : "";
    }

    private bool Same(SubsonicAccount old) => Accounts.Any(a => a.Id == old.Id) && old.Auth == _authValue
        && old.Url == (_url.Text ?? "").Trim() && (old.Auth == SubsonicAuth.ApiKey || old.User == (_user.Text ?? "").Trim());

    private void Edit(SubsonicAccount? a)
    {
        _editing = a ?? new SubsonicAccount();
        _name.Text = _editing.Name;
        _url.Text = _editing.Url;
        _user.Text = _editing.User;
        _folder.Text = _editing.WriteFolder ?? "";
        var r = _editing.Remote;
        _rKindValue = r?.Kind;
        _rKind.SelectedIndex = r is null ? 0 : r.Kind == SubsonicRemoteKind.Sftp ? 1 : 2;
        _rHost.Text = r?.Host ?? ""; _rPort.Text = r is { Port: > 0 } ? r.Port.ToString() : ""; _rUser.Text = r?.User ?? "";
        _rSecret.Text = ""; _rShare.Text = r?.Share ?? ""; _rFolder.Text = r?.Folder ?? ""; _rKey.Text = r?.KeyFile ?? "";
        _hostKey = r?.HostKey;
        ShowRemote();
        _secret.Text = "";
        _authValue = _editing.Auth;
        _auth.SelectedIndex = _authValue == SubsonicAuth.ApiKey ? 1 : 0;
        _result.Text = "";
        _form.IsVisible = true;
        ShowAuth();
    }

    private SubsonicAccount FromForm() => _editing with
    {
        Name = (_name.Text ?? "").Trim(), Url = (_url.Text ?? "").Trim(), Auth = _authValue,
        User = _authValue == SubsonicAuth.ApiKey ? "" : (_user.Text ?? "").Trim(), Secret = null,
        WriteFolder = _rKindValue is not null || string.IsNullOrWhiteSpace(_folder.Text) ? null : _folder.Text.Trim(),
        Remote = _rKindValue is { } k ? new SubsonicRemote
        {
            Kind = k, Host = (_rHost.Text ?? "").Trim(), Port = int.TryParse(_rPort.Text, out var port) ? port : 0, User = (_rUser.Text ?? "").Trim(),
            Share = k == SubsonicRemoteKind.Smb ? (_rShare.Text ?? "").Trim() : null, Folder = (_rFolder.Text ?? "").Trim(),
            HostKey = k == SubsonicRemoteKind.Sftp ? _hostKey : null,
            KeyFile = k == SubsonicRemoteKind.Sftp && !string.IsNullOrWhiteSpace(_rKey.Text) ? _rKey.Text.Trim() : null,
        } : null,
    };

    private void ShowRemote()
    {
        _folderField.IsVisible = _rKindValue is null;
        _remoteFields.IsVisible = _rKindValue is not null;
        _shareField.IsVisible = _rKindValue == SubsonicRemoteKind.Smb;
        _portField.IsVisible = _rKindValue != SubsonicRemoteKind.Smb;   // SMB is reached on port 445
        _keyField.IsVisible = _rKindValue == SubsonicRemoteKind.Sftp;
        _rSecretLabel.Text = L.T(_rKindValue == SubsonicRemoteKind.Sftp && !string.IsNullOrWhiteSpace(_rKey.Text) ? "Passphrase of the key (if it has one)" : "Password").ToUpper(System.Globalization.CultureInfo.CurrentCulture);
        if (_forgetKey is not null) _forgetKey.IsVisible = _rKindValue == SubsonicRemoteKind.Sftp && _hostKey is not null;
        _hostKeyNote.Text = _rKindValue == SubsonicRemoteKind.Sftp
            ? _hostKey is { } key ? L.T("Host key pinned: {0}", key) : L.T("The host key is pinned at the first test.") : "";
    }

    /// <summary>The SFTP / SMB password typed, else the keychain's one of the same folder.</summary>
    private string? RemoteSecretOf(SubsonicAccount a) =>
        !string.IsNullOrEmpty(_rSecret.Text) ? _rSecret.Text
        : a.Remote is { } r && _editing.Remote is { } old && old.KeychainKey == r.KeychainKey ? SubsonicKeychain.Read(r.KeychainKey) : null;

    private async Task WriteTestAsync()
    {
        var a = FromForm();
        _result.Text = L.T("Connecting…");
        if (a.Remote is { UsesKey: false } && RemoteSecretOf(a) is not { Length: > 0 }) { _result.Text = "✕ " + L.T("Enter the password of the SFTP / SMB account."); return; }
        await using var folder = SubsonicFolders.Of(a.WriteFolder, a.Remote, RemoteSecretOf(a));
        if (folder is null) { _result.Text = "✕ " + L.T("No music folder is set for this library."); return; }
        var why = await folder.TestAsync(CancellationToken.None);
        if (why is null && folder is SftpSubsonicFolder sftp && _hostKey is null) _hostKey = sftp.SeenHostKey;   // trust on first use
        ShowRemote();
        _result.Text = why is null ? "✓ " + L.T("KnA can write into this folder.") : "✕ " + why;
    }

    /// <summary>The typed password, else the saved one while address, user and kind of sign-in are the same.</summary>
    private string? SecretOf(SubsonicAccount a) => !string.IsNullOrEmpty(_secret.Text) ? _secret.Text : Same(_editing) ? Saved(_editing) : null;

    private async Task TestFormAsync()
    {
        var a = FromForm();
        _result.Text = L.T("Connecting…");
        _result.Text = Describe(await SubsonicCheck.TestAsync(Http, a, SecretOf(a)));
    }

    private void Save()
    {
        var a = FromForm();
        if (a.Url.Length == 0) { _result.Text = "✕ " + L.T("Enter the address of the Subsonic server."); return; }
        var secret = SecretOf(a);
        var warning = "";
        if (_secrets.Unavailable is null)
        {
            try
            {
                if (Accounts.FirstOrDefault(x => x.Id == a.Id) is { } old && old.KeychainKey != a.KeychainKey) Forget(old);
                if (!string.IsNullOrEmpty(secret)) _secrets.Write(a.KeychainKey, secret);
                if (a.Remote is { } r && !string.IsNullOrEmpty(_rSecret.Text)) _secrets.Write(r.KeychainKey, _rSecret.Text);
            }
            catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or RemoteException) { warning = ex.Message; }
        }
        var i = Accounts.FindIndex(x => x.Id == a.Id);
        if (i < 0) Accounts.Add(a); else Accounts[i] = a;
        _queue.SaveSettings();
        _form.IsVisible = false;
        RenderList();
        if (warning.Length > 0) { _result.Text = "⚠ " + warning; _form.IsVisible = true; }
    }

    private void Forget(SubsonicAccount a)
    {
        if (_secrets.Unavailable is not null) return;
        try { _secrets.Delete(a.KeychainKey); }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or RemoteException) { }
    }

    /// <summary>The test result said plainly (same text as the web UI).</summary>
    public static string Describe(SubsonicCheckResult r)
    {
        var lines = new List<string> { (r.Ok ? "✓ " : "✕ ") + r.Message };
        if (r.AuthUsed is { } au)
            lines.Add(L.T("Signed in with") + ": " + au switch
            {
                "token" => L.T("token + salt (the password is never sent)"),
                "hex" => L.T("hex-encoded password"),
                _ => L.T("API key"),
            });
        lines.AddRange(r.Notes.Select(n => "⚠ " + n));
        if (r.Extensions is { Count: > 0 } ext)
            lines.Add(L.T("Extensions") + ": " + string.Join(", ", ext.Select(e => $"{e.Name} v{string.Join(",", e.Versions)}")));
        return string.Join("\n", lines);
    }
}
