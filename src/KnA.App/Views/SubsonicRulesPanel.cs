using Avalonia.Controls;
using Avalonia.Layout;
using KnA.Core.Localization;
using KnA.Core.Music;

namespace KnA.App.Views;

/// <summary>
/// Settings → Subsonic libraries → Automatic rules (same features as the web page): new albums of a library that match
/// the conditions are converted by themselves. A rule is off until the user turns it on; "Try it" shows what it would
/// convert now without queuing anything; each rule keeps a log.
/// </summary>
public sealed class SubsonicRulesPanel : StackPanel
{
    private readonly Window _owner;
    private readonly ISubsonicRuleHost _host;
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly StackPanel _form = new() { Spacing = 10, IsVisible = false };
    private readonly TextBlock _result = Ui.Muted("", 13);
    private SubsonicRule _editing = new();
    private readonly TextBox _name, _formats, _genre, _artist;
    private readonly ContentControl _accountBox = new(), _playlistBox = new(), _destinationBox = new(), _deliveryBox = new();
    private readonly NumericUpDown _interval;
    private readonly CheckBox _existing, _enabled, _autoTag;
    private int _bits, _rate;
    private readonly Button _add;
    private readonly ComboBox _bitsCombo, _rateCombo;
    private string _accountId = "";
    private string? _playlistId, _destinationId;
    private SubsonicDelivery _delivery;

    private static readonly (int, string)[] Bits = [(0, L.T("Any")), (16, "16-bit"), (24, "24-bit")];
    private static readonly (int, string)[] Rates = [(0, L.T("Any")), (48000, "48 kHz"), (88200, "88.2 kHz"), (96000, "96 kHz"), (176400, "176.4 kHz"), (192000, "192 kHz")];

    public SubsonicRulesPanel(Window owner, ISubsonicRuleHost host)
    {
        _owner = owner;
        _host = host;
        Spacing = 10;
        _name = Ui.Text("", _ => { }, L.T("Optional"));
        _formats = Ui.Text("", _ => { }, "flac, wav, dsf");
        _genre = Ui.Text("", _ => { }, L.T("Any"));
        _artist = Ui.Text("", _ => { }, L.T("Any"));
        _bitsCombo = Ui.Combo(Bits, 0, b => _bits = b);
        _rateCombo = Ui.Combo(Rates, 0, r => _rate = r);
        _interval = Ui.Number(60, 15, 10080, 15, _ => { }, "0");
        _existing = new CheckBox { Content = L.T("Also the albums already in the library") };
        _enabled = new CheckBox { Content = L.T("Turned on") };
        _autoTag = new CheckBox { Content = L.T("Fix the tags from MusicBrainz when the match is sure") };

        Children.Add(Ui.H2(L.T("Automatic rules")));
        Children.Add(Ui.Muted(L.T("New albums of a library that match a rule are converted by themselves (KnA looks at the library now and then: the Subsonic API cannot tell it). A rule stays off until you turn it on; “Try it” shows what it would convert, without converting anything.")));
        if (host.OnServer) Children.Add(Ui.Muted("🌐 " + L.T("These are the rules of your account on the KnA server: it runs them even when this computer is off, and what they convert stays on the server.")));
        Children.Add(_list);
        Children.Add(Ui.Row(8, _add = Ui.Button(L.T("Add a rule"), () => Edit(null))));
        _form.Children.Add(Ui.Columns(Ui.Field("Name", _name), Ui.Field("Library", _accountBox)));
        _form.Children.Add(Ui.Columns(Ui.Field("File types", _formats, L.T("Empty = any.")), Ui.Field("At least", Ui.Columns(_bitsCombo, _rateCombo))));
        _form.Children.Add(Ui.Columns(Ui.Field("Genre contains", _genre), Ui.Field("Artist contains", _artist)));
        _form.Children.Add(Ui.Field("Only albums of the playlist", _playlistBox));
        _form.Children.Add(Ui.Columns(Ui.Field("Convert for", _destinationBox), Ui.Field("Results", _deliveryBox)));
        _form.Children.Add(Ui.Columns(Ui.Field("Look every (minutes)", _interval), new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Bottom, Children = { _autoTag, _existing, _enabled } }));
        _form.Children.Add(Ui.Row(8, Ui.Button(L.T("Try it"), TryAsync), Ui.Button(L.T("Cancel"), () => { _form.IsVisible = false; }), Ui.Button(L.T("Save"), SaveAsync, primary: true)));
        _form.Children.Add(_result);
        Children.Add(_form);
        if (host.OnServer) _ = LoadAsync(); else Render();
    }

    private IReadOnlyList<SubsonicRule> Rules => _host.Rules;
    private IReadOnlyList<SubsonicAccount> Accounts => _host.Accounts;

    /// <summary>The server's rules: nothing can be changed before they are here.</summary>
    private async Task LoadAsync()
    {
        _add.IsEnabled = false;
        _list.Children.Add(Ui.Muted(L.T("Loading…")));
        if (await Guard(_host.RefreshAsync) is { } why)
        {
            _list.Children.Clear();
            _list.Children.Add(Ui.Muted("✕ " + why, 13));
            return;
        }
        _add.IsEnabled = Accounts.Count > 0;
        Render();
    }

    /// <summary>Runs <paramref name="work"/>; what the library or the server refused, or null when it went well.</summary>
    private static async Task<string?> Guard(Func<Task> work)
    {
        try { await work(); return null; }
        catch (Exception ex) when (ISubsonicSource.Explain(ex) is not null) { return ISubsonicSource.Explain(ex); }
    }

    private void Render()
    {
        _list.Children.Clear();
        if (Rules.Count == 0) _list.Children.Add(Ui.Muted(L.T("No rule yet.")));
        foreach (var r in Rules.ToList())
        {
            var st = _host.StateOf(r.Id);
            var library = Accounts.FirstOrDefault(a => a.Id == r.AccountId)?.Display ?? "?";
            var log = Ui.Muted(string.Join("\n", st?.Log.Take(20) ?? []));
            log.IsVisible = false;
            var outcome = Ui.Muted(st?.LastMessage is { } m ? (st.LastFailed ? "✕ " : "") + m + (st.LastRun is { } at ? $" · {at.LocalDateTime:g}" : "") : L.T("Not run yet."));
            var head = Ui.Row(8,
                new TextBlock { Text = r.Name.Length > 0 ? r.Name : library, FontWeight = Avalonia.Media.FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                Ui.Muted(library), Ui.Muted(r.Enabled ? "● " + L.T("on") : "○ " + L.T("off")));
            var actions = Ui.Row(6,
                Ui.Button(L.T("Run now"), async () =>
                {
                    outcome.Text = L.T("Connecting…");
                    if (await Guard(() => _host.RunAsync(r)) is { } why) outcome.Text = "✕ " + why;
                    else Render();
                }),
                Ui.Button(L.T("Log"), () => log.IsVisible = !log.IsVisible),
                Ui.Button(L.T("Edit"), () => Edit(r)),
                Ui.Button(L.T("Remove"), async () =>
                {
                    if (!await Ui.ConfirmAsync(_owner, L.T("Remove"), L.T("Remove the rule {0}? Files already converted stay.", r.Name.Length > 0 ? r.Name : library))) return;
                    if (await Guard(() => _host.SaveAsync(Rules.Where(x => x.Id != r.Id).ToList())) is { } why) outcome.Text = "✕ " + why;
                    else Render();
                }));
            _list.Children.Add(Ui.Card(new StackPanel { Spacing = 6, Children = { head, outcome, actions, log } }, 10));
        }
    }

    private void Edit(SubsonicRule? r)
    {
        _editing = r ?? new SubsonicRule { AccountId = Accounts.FirstOrDefault()?.Id ?? "" };
        _name.Text = _editing.Name;
        _formats.Text = string.Join(", ", _editing.Formats);
        _genre.Text = _editing.Genre ?? "";
        _artist.Text = _editing.Artist ?? "";
        _bits = _editing.MinBitDepth;
        _bitsCombo.SelectedIndex = Math.Max(0, Array.FindIndex(Bits, b => b.Item1 == _bits));
        _rate = _editing.MinSampleRate;
        _rateCombo.SelectedIndex = Math.Max(0, Array.FindIndex(Rates, b => b.Item1 == _rate));
        _interval.Value = Math.Max(15, _editing.IntervalMinutes);
        _existing.IsChecked = _editing.IncludeExisting;
        _enabled.IsChecked = _editing.Enabled;
        _autoTag.IsChecked = _editing.AutoTag;
        _accountId = _editing.AccountId;
        _accountBox.Content = Ui.Combo(Accounts.Select(a => (a.Id, a.Display)), _accountId, id => { _accountId = id; FillDelivery(); _ = FillPlaylistsAsync(); });
        _destinationId = _editing.DestinationId;
        _destinationBox.Content = Ui.Combo(new (string?, string)[] { (null, L.T("The music settings of the moment")) }
            .Concat(KnA.Core.Settings.QuickMode.MusicDestinations.Select(d => ((string?)d.Id, d.DisplayName))), _destinationId, d => _destinationId = d);
        _delivery = _editing.Delivery;
        FillDelivery();
        _playlistId = _editing.PlaylistId;
        _ = FillPlaylistsAsync();
        _result.Text = "";
        _form.IsVisible = true;
    }

    private void FillDelivery()
    {
        var canWrite = Accounts.FirstOrDefault(a => a.Id == _accountId)?.CanWriteBack == true;
        if (!canWrite) _delivery = SubsonicDelivery.Download;
        _deliveryBox.Content = Ui.Combo(new (SubsonicDelivery, string, bool)[]
        {
            (SubsonicDelivery.Download, _host.OnServer ? L.T("Keep them on the server") : L.T("Keep them on this computer"), true),
            (SubsonicDelivery.WriteBack, L.T("Write them next to the originals"), canWrite),
            (SubsonicDelivery.Both, L.T("Both"), canWrite),
        }, _delivery, d => _delivery = d);
    }

    private async Task FillPlaylistsAsync()
    {
        var items = new List<(string?, string)> { (null, L.T("Any album")) };
        if (_playlistId is { Length: > 0 } keep) items.Add((keep, L.T("The playlist chosen before")));
        _playlistBox.Content = Ui.Combo(items, _playlistId, p => _playlistId = p);
        if (Accounts.FirstOrDefault(a => a.Id == _accountId) is not { } account) return;
        try
        {
            var lists = await _host.PlaylistsAsync(account);
            if (_accountId != account.Id) return;   // another library was chosen meanwhile
            items = [(null, L.T("Any album")), .. lists.Select(p => ((string?)p.Id, $"{p.Name} ({p.SongCount})"))];
            if (_playlistId is { Length: > 0 } id && lists.All(p => p.Id != id)) _playlistId = null;
            _playlistBox.Content = Ui.Combo(items, _playlistId, p => _playlistId = p);
        }
        catch (Exception ex) when (ISubsonicSource.Explain(ex) is not null) { }
    }

    private SubsonicRule FromForm() => _editing with
    {
        Name = (_name.Text ?? "").Trim(),
        AccountId = _accountId,
        Formats = (_formats.Text ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries).Select(f => f.TrimStart('.').ToLowerInvariant()).Distinct().ToList(),
        MinBitDepth = _bits,
        MinSampleRate = _rate,
        Genre = string.IsNullOrWhiteSpace(_genre.Text) ? null : _genre.Text.Trim(),
        Artist = string.IsNullOrWhiteSpace(_artist.Text) ? null : _artist.Text.Trim(),
        PlaylistId = _playlistId,
        DestinationId = _destinationId,
        Delivery = _delivery,
        IntervalMinutes = (int)(_interval.Value ?? 60),
        IncludeExisting = _existing.IsChecked == true,
        Enabled = _enabled.IsChecked == true,
        AutoTag = _autoTag.IsChecked == true,
    };

    private async Task TryAsync()
    {
        var r = FromForm();
        if (_host.Problem(r) is { } why) { _result.Text = "✕ " + why; return; }
        _result.Text = L.T("Connecting…");
        try
        {
            var run = await _host.TryAsync(r);
            _result.Text = string.Join("\n", run.Albums.Select(m => $"• {(m.Artist is { Length: > 0 } a ? a + " - " : "")}{m.Name} ({m.Why})").Prepend(run.Message));
        }
        catch (Exception ex) when (ISubsonicSource.Explain(ex) is not null) { _result.Text = "✕ " + ISubsonicSource.Explain(ex); }
    }

    private async Task SaveAsync()
    {
        var r = FromForm();
        if (_host.Problem(r) is { } why) { _result.Text = "✕ " + why; return; }
        var rules = Rules.ToList();
        var i = rules.FindIndex(x => x.Id == r.Id);
        if (i < 0) rules.Add(r); else rules[i] = r;
        if (await Guard(() => _host.SaveAsync(rules)) is { } refused) { _result.Text = "✕ " + refused; return; }
        _form.IsVisible = false;
        Render();
    }
}
