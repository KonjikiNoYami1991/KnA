using System.Numerics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using KnA.Core.Localization;
using Microsoft.Win32.SafeHandles;
using Tmds.DBus.Protocol;

namespace KnA.Core.Platform;

/// <summary>
/// D-Bus on Linux spoken directly (Tmds.DBus.Protocol, the managed library Avalonia uses too): the package needs no
/// system tool (secret-tool, gdbus, notify-send, systemd-inhibit). Signatures checked against the interfaces'
/// sources: libsecret's org.freedesktop.Secrets.xml, systemd's org.freedesktop.login1.xml, libnotify's Notify call.
/// </summary>
[SupportedOSPlatform("linux")]
public static class LinuxDBus
{
    /// <summary>The session bus is there (a desktop session); without it nothing below can be used.</summary>
    /// <summary>A session bus is announced and the D-Bus library finds its address (both, or connecting fails).</summary>
    public static bool HasSessionBus =>
        (Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS") is { Length: > 0 }
         || Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } run && File.Exists(Path.Combine(run, "bus")))
        && DBusAddress.Session is not null;

    public static bool HasSystemBus =>
        Environment.GetEnvironmentVariable("DBUS_SYSTEM_BUS_ADDRESS") is { Length: > 0 } || File.Exists("/run/dbus/system_bus_socket") || File.Exists("/var/run/dbus/system_bus_socket");

    private static DBusConnection? _session, _system;
    private static readonly SemaphoreSlim Gate = new(1);

    internal static async Task<DBusConnection> SessionAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_session is not null) return _session;
            var c = new DBusConnection(DBusAddress.Session ?? throw new InvalidOperationException(L.T("No D-Bus session bus (not a desktop session).")));
            await c.ConnectAsync();
            return _session = c;
        }
        finally { Gate.Release(); }
    }

    internal static async Task<DBusConnection> SystemAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_system is not null) return _system;
            var c = new DBusConnection(DBusAddress.System ?? throw new InvalidOperationException(L.T("No D-Bus system bus.")));
            await c.ConnectAsync();
            return _system = c;
        }
        finally { Gate.Release(); }
    }

    /// <summary>A connection that failed is made again at the next call.</summary>
    internal static void Forget(DBusConnection c)
    {
        if (_session == c) _session = null;
        if (_system == c) _system = null;
        try { c.Dispose(); } catch (Exception) { }
    }

    /// <summary>Is <paramref name="name"/> on the bus, or started when called (D-Bus activation)?</summary>
    internal static async Task<bool> HasServiceAsync(DBusConnection c, string name) =>
        (await c.ListServicesAsync()).Contains(name) || (await c.ListActivatableServicesAsync()).Contains(name);

    /// <summary>Writes a message body. MessageWriter is a struct: it must be passed by reference, or the body is lost.</summary>
    internal delegate void Body(ref MessageWriter w);

    internal static MessageBuffer Call(DBusConnection c, string dest, string path, string iface, string member, string? signature, Body? body = null)
    {
        var w = c.GetMessageWriter();
        try
        {
            w.WriteMethodCallHeader(dest, path, iface, member, signature, MessageFlags.None);
            body?.Invoke(ref w);
            return w.CreateMessage();
        }
        finally { w.Dispose(); }
    }

    internal static void WriteStringDict(ref MessageWriter w, IEnumerable<KeyValuePair<string, string>> d)
    {
        var start = w.WriteDictionaryStart();
        foreach (var (k, v) in d)
        {
            w.WriteDictionaryEntryStart();
            w.WriteString(k);
            w.WriteString(v);
        }
        w.WriteDictionaryEnd(start);
    }

    // ------------------------------------------------------------------ notifications

    /// <summary>org.freedesktop.Notifications.Notify (susssasa{sv}i → u). False: no notification service.</summary>
    public static async Task<bool> NotifyAsync(string app, string icon, string title, string text, int timeoutMs = 8000)
    {
        if (!HasSessionBus) return false;
        DBusConnection? c = null;
        try
        {
            c = await SessionAsync();
            await c.CallMethodAsync(Call(c, "org.freedesktop.Notifications", "/org/freedesktop/Notifications", "org.freedesktop.Notifications", "Notify", "susssasa{sv}i", (ref MessageWriter w) =>
            {
                w.WriteString(app);
                w.WriteUInt32(0);
                w.WriteString(icon);
                w.WriteString(title);
                w.WriteString(text);
                w.WriteArray(System.Array.Empty<string>());
                w.WriteDictionary(new Dictionary<string, VariantValue>());
                w.WriteInt32(timeoutMs);
            }), (m, _) => m.GetBodyReader().ReadUInt32(), null);
            return true;
        }
        catch (DBusErrorReplyException) { return false; }
        catch (Exception ex) when (ex is DBusConnectFailedException or DBusConnectionClosedException or IOException or InvalidOperationException)
        {
            if (c is not null) Forget(c);
            return false;
        }
    }

    // ------------------------------------------------------------------ sleep inhibitor (logind)

    /// <summary>
    /// org.freedesktop.login1.Manager.Inhibit("sleep:idle", who, why, "block") → h: the lock lasts as long as the
    /// returned descriptor is open. Null: no logind (the caller says so).
    /// </summary>
    public static async Task<IDisposable?> InhibitSleepAsync(string who, string why)
    {
        if (!HasSystemBus) return null;
        DBusConnection? c = null;
        try
        {
            c = await SystemAsync();
            return await c.CallMethodAsync(Call(c, "org.freedesktop.login1", "/org/freedesktop/login1", "org.freedesktop.login1.Manager", "Inhibit", "ssss", (ref MessageWriter w) =>
            {
                w.WriteString("sleep:idle");
                w.WriteString(who);
                w.WriteString(why);
                w.WriteString("block");
            }), (m, _) => (IDisposable)m.GetBodyReader().ReadHandle<SafeFileHandle>(), null);
        }
        catch (DBusErrorReplyException) { return null; }
        catch (Exception ex) when (ex is DBusConnectFailedException or DBusConnectionClosedException or IOException or InvalidOperationException or NotSupportedException)
        {
            if (c is not null) Forget(c);
            return null;
        }
    }
}

/// <summary>
/// The Secret Service (GNOME Keyring, KWallet, KeePassXC…) spoken directly over D-Bus, with the same attributes as
/// libsecret's secret-tool (service = KnA, account = …), so passwords kept by older KnA versions are found. The secret
/// travels encrypted like libsecret does ("dh-ietf1024-sha256-aes128-cbc-pkcs7": IKE group 2, HKDF-SHA256 with no
/// salt or info → AES-128-CBC with PKCS#7 and a random IV); "plain" only for a service that offers nothing else.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class LinuxSecretService : Remote.ISecretStore
{
    private const string Dest = "org.freedesktop.secrets", ServicePath = "/org/freedesktop/secrets";
    private const string Svc = "org.freedesktop.Secret.Service", Item = "org.freedesktop.Secret.Item", Collection = "org.freedesktop.Secret.Collection";
    private const string DefaultCollection = "/org/freedesktop/secrets/aliases/default";
    internal const string Algorithm = "dh-ietf1024-sha256-aes128-cbc-pkcs7";

    private string? _unavailable;
    private bool _checked;

    public string Name => "Secret Service";

    public string? Unavailable
    {
        get
        {
            if (_checked) return _unavailable;
            _checked = true;
            const string noBus = "There is no desktop session bus, so the password can't be kept in the system's keyring: type it at each start.";
            try
            {
                _unavailable = !LinuxDBus.HasSessionBus ? L.T(noBus)
                    : Run(async c => await LinuxDBus.HasServiceAsync(c, Dest)) is true ? null
                    : L.T("No keyring answers on this desktop (GNOME Keyring, KWallet or KeePassXC with the Secret Service turned on): type the password at each start.");
            }
            // The bus could not be reached after all (a stale address, a session that ended): no keyring, not an error.
            catch (Exception ex) when (ex is InvalidOperationException or DBusConnectFailedException or DBusConnectionClosedException or IOException)
            {
                _unavailable = L.T(noBus);
            }
            return _unavailable;
        }
    }

    private static T? Run<T>(Func<DBusConnection, Task<T>> work)
    {
        // Synchronous callers (Settings) must not block a UI thread's context: the D-Bus work runs on the pool.
        return Task.Run(async () =>
        {
            DBusConnection? c = null;
            try
            {
                c = await LinuxDBus.SessionAsync();
                return await work(c).WaitAsync(TimeSpan.FromMinutes(3));
            }
            catch (Exception ex) when (ex is DBusConnectFailedException or DBusConnectionClosedException or IOException)
            {
                if (c is not null) LinuxDBus.Forget(c);
                throw new InvalidOperationException(L.T("The keyring stopped answering: {0}", ex.Message));
            }
            catch (TimeoutException) { throw new InvalidOperationException(L.T("no answer from the keyring")); }
        }).GetAwaiter().GetResult();
    }

    private static Dictionary<string, string> Attributes(string key) => new() { ["service"] = Remote.SecretStores.Service, ["account"] = key };

    public string? Read(string key)
    {
        if (Unavailable is not null) return null;
        try
        {
            return Run(async c =>
            {
                var (unlocked, locked) = await SearchAsync(c, key);
                if (unlocked.Length == 0 && locked.Length > 0) unlocked = await UnlockAsync(c, locked);
                if (unlocked.Length == 0) return null;
                using var session = await Session.OpenAsync(c);
                var secret = await c.CallMethodAsync(LinuxDBus.Call(c, Dest, unlocked[0], Item, "GetSecret", "o", (ref MessageWriter w) => w.WriteObjectPath(session.Path)),
                    (m, _) => ReadSecret(m.GetBodyReader()), null);
                return System.Text.Encoding.UTF8.GetString(session.Decrypt(secret.Parameters, secret.Value));
            });
        }
        catch (Exception ex) when (ex is DBusErrorReplyException or InvalidOperationException or CryptographicException) { return null; }
    }

    public void Write(string key, string secret)
    {
        if (Unavailable is { } why) throw new InvalidOperationException(why);
        try
        {
            Run(async c =>
            {
                await UnlockAsync(c, [DefaultCollection]);
                using var session = await Session.OpenAsync(c);
                var (iv, value) = session.Encrypt(System.Text.Encoding.UTF8.GetBytes(secret));
                var (_, prompt) = await c.CallMethodAsync(LinuxDBus.Call(c, Dest, DefaultCollection, Collection, "CreateItem", "a{sv}(oayays)b", (ref MessageWriter w) =>
                {
                    w.WriteDictionary(new Dictionary<string, VariantValue>
                    {
                        ["org.freedesktop.Secret.Item.Label"] = "KnA server password",
                        ["org.freedesktop.Secret.Item.Attributes"] = new Dict<string, string>(Attributes(key)).AsVariantValue(),
                    });
                    w.WriteStructureStart();
                    w.WriteObjectPath(session.Path);
                    w.WriteArray(iv);
                    w.WriteArray(value);
                    w.WriteString("text/plain");
                    w.WriteBool(true);   // replace an item with the same attributes
                }), (m, _) => { var r = m.GetBodyReader(); return (r.ReadObjectPathAsString(), r.ReadObjectPathAsString()); }, null);
                if (prompt != "/" && await PromptAsync(c, prompt) is false) throw new InvalidOperationException(L.T("The keyring's request was cancelled."));
                return true;
            });
        }
        catch (DBusErrorReplyException ex) { throw new InvalidOperationException(L.T("{0} refused to keep the password: {1}", Name, ex.ErrorMessage)); }
    }

    public void Delete(string key)
    {
        if (Unavailable is not null) return;
        try
        {
            Run(async c =>
            {
                var (unlocked, locked) = await SearchAsync(c, key);
                foreach (var item in unlocked.Concat(locked))
                {
                    var prompt = await c.CallMethodAsync(LinuxDBus.Call(c, Dest, item, Item, "Delete", null), (m, _) => m.GetBodyReader().ReadObjectPathAsString(), null);
                    if (prompt != "/") await PromptAsync(c, prompt);
                }
                return true;
            });
        }
        catch (Exception ex) when (ex is DBusErrorReplyException or InvalidOperationException) { }
    }

    private static Task<(string[] Unlocked, string[] Locked)> SearchAsync(DBusConnection c, string key) =>
        c.CallMethodAsync(LinuxDBus.Call(c, Dest, ServicePath, Svc, "SearchItems", "a{ss}", (ref MessageWriter w) => LinuxDBus.WriteStringDict(ref w, Attributes(key))),
            (m, _) =>
            {
                var r = m.GetBodyReader();
                return (Paths(r.ReadArrayOfObjectPath()), Paths(r.ReadArrayOfObjectPath()));
            }, null);

    private static string[] Paths(ObjectPath[] p) => [.. p.Select(x => x.ToString())];

    /// <summary>Unlocks (the keyring may ask for its password); returns what is unlocked.</summary>
    private static async Task<string[]> UnlockAsync(DBusConnection c, string[] objects)
    {
        var (unlocked, prompt) = await c.CallMethodAsync(LinuxDBus.Call(c, Dest, ServicePath, Svc, "Unlock", "ao", (ref MessageWriter w) => w.WriteArray(objects.Select(o => new ObjectPath(o)).ToArray())),
            (m, _) => { var r = m.GetBodyReader(); return (Paths(r.ReadArrayOfObjectPath()), r.ReadObjectPathAsString()); }, null);
        if (prompt == "/") return unlocked;
        return await PromptAsync(c, prompt) is true ? objects : [];
    }

    /// <summary>Org.freedesktop.Secret.Prompt: shows the keyring's own dialog; true when it was not dismissed.</summary>
    private static async Task<bool?> PromptAsync(DBusConnection c, string prompt)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var match = await c.AddMatchAsync(new MatchRule { Type = MessageType.Signal, Interface = "org.freedesktop.Secret.Prompt", Member = "Completed", Path = prompt },
            (m, _) => m.GetBodyReader().ReadBool(),
            (Notification<bool> n) => { if (n.HasValue) done.TrySetResult(!n.Value); },
            emitOnCapturedContext: false, ObserverFlags.None);
        await c.CallMethodAsync(LinuxDBus.Call(c, Dest, prompt, "org.freedesktop.Secret.Prompt", "Prompt", "s", (ref MessageWriter w) => w.WriteString("")));
        try { return await done.Task.WaitAsync(TimeSpan.FromMinutes(2)); }
        catch (TimeoutException) { return null; }
    }

    private static (byte[] Parameters, byte[] Value) ReadSecret(Reader r)
    {
        r.AlignStruct();
        r.ReadObjectPath();
        var parameters = r.ReadArrayOfByte();
        var value = r.ReadArrayOfByte();
        r.ReadString();
        return (parameters, value);
    }

    /// <summary>A transfer session: the shared AES key, or none for "plain".</summary>
    internal sealed class Session : IDisposable
    {
        private readonly DBusConnection? _c;
        private readonly byte[]? _key;
        public string Path { get; }

        internal Session(DBusConnection? c, string path, byte[]? key) { _c = c; Path = path; _key = key; }

        public static async Task<Session> OpenAsync(DBusConnection c)
        {
            var dh = new DiffieHellman();
            try
            {
                var (output, path) = await c.CallMethodAsync(LinuxDBus.Call(c, Dest, ServicePath, Svc, "OpenSession", "sv", (ref MessageWriter w) =>
                {
                    w.WriteString(Algorithm);
                    w.WriteVariant(VariantValue.Array(dh.PublicKey));
                }), (m, _) => { var r = m.GetBodyReader(); var v = r.ReadVariantValue(); return (v.GetArray<byte>(), r.ReadObjectPathAsString()); }, null);
                return new Session(c, path, dh.SharedKey(output));
            }
            catch (DBusErrorReplyException ex) when (ex.ErrorName == "org.freedesktop.DBus.Error.NotSupported")
            {
                var path = await c.CallMethodAsync(LinuxDBus.Call(c, Dest, ServicePath, Svc, "OpenSession", "sv", (ref MessageWriter w) =>
                {
                    w.WriteString("plain");
                    w.WriteVariantString("");
                }), (m, _) => { var r = m.GetBodyReader(); r.ReadVariantValue(); return r.ReadObjectPathAsString(); }, null);
                return new Session(c, path, null);
            }
        }

        public (byte[] Iv, byte[] Value) Encrypt(byte[] plain)
        {
            if (_key is null) return ([], plain);
            using var aes = Aes.Create();
            aes.Key = _key;
            var iv = RandomNumberGenerator.GetBytes(16);
            return (iv, aes.EncryptCbc(plain, iv, PaddingMode.PKCS7));
        }

        public byte[] Decrypt(byte[] parameters, byte[] value)
        {
            if (_key is null) return value;
            using var aes = Aes.Create();
            aes.Key = _key;
            return aes.DecryptCbc(value, parameters, PaddingMode.PKCS7);
        }

        public void Dispose()
        {
            if (_c is null) return;
            try { _c.CallMethodAsync(LinuxDBus.Call(_c, Dest, Path, "org.freedesktop.Secret.Session", "Close", null)); }
            catch (Exception) { }
        }
    }

    /// <summary>Diffie-Hellman on IKE group 2 (RFC 2409, 1024-bit MODP, generator 2), as libsecret's egg-dh.</summary>
    internal sealed class DiffieHellman
    {
        internal static readonly BigInteger Prime = new(Convert.FromHexString(
            "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74020BBEA63B139B22514A08798E3404DD" +
            "EF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7ED" +
            "EE386BFB5A899FA5AE9F24117C4B1FE649286651ECE65381FFFFFFFFFFFFFFFF"), isUnsigned: true, isBigEndian: true);
        private readonly BigInteger _private;
        public byte[] PublicKey { get; }

        public DiffieHellman(BigInteger? privateKey = null)
        {
            _private = privateKey ?? new BigInteger(RandomNumberGenerator.GetBytes(127), isUnsigned: true, isBigEndian: true) + 2;
            PublicKey = BigInteger.ModPow(2, _private, Prime).ToByteArray(isUnsigned: true, isBigEndian: true);
        }

        /// <summary>The AES key: HKDF-SHA256 of the shared secret padded to the prime's 128 bytes, no salt, no info.</summary>
        public byte[] SharedKey(byte[] peer)
        {
            var y = new BigInteger(peer, isUnsigned: true, isBigEndian: true);
            if (y <= 1 || y >= Prime - 1) throw new CryptographicException("Invalid Secret Service public key.");
            var s = BigInteger.ModPow(y, _private, Prime).ToByteArray(isUnsigned: true, isBigEndian: true);
            var ikm = new byte[128];
            s.CopyTo(ikm, 128 - s.Length);
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 16, salt: [], info: []);
        }
    }
}
