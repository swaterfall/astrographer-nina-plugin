using System.ComponentModel;
using System.ComponentModel.Composition;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using Astrographer.Nina.Core;
using NINA.Core.Utility;

namespace Astrographer.Nina;

/// <summary>
/// This install's link to Astrographer, and the page that makes it: Link shows a code to type into the app,
/// Unlink forgets the token. Owns the queue of events and the sender. Settings live in
/// %LOCALAPPDATA%\NINA\AstrographerPlugin, the token encrypted for this Windows user (DPAPI).
/// </summary>
[Export(typeof(Connection))]
[PartCreationPolicy(CreationPolicy.Shared)]
public sealed class Connection : INotifyPropertyChanged, IDisposable {
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    readonly string folder = Path.Combine(CoreUtil.APPLICATIONTEMPPATH, "AstrographerPlugin");
    readonly Settings settings;
    /// <summary>The server this run of NINA talks to; a change in the settings takes effect at the next start.</summary>
    readonly string activeServer;
    CancellationTokenSource linking;
    string token;
    string state = "Not linked";
    string code;
    string detail;
    string lastSent;

    public Connection() {
        Directory.CreateDirectory(folder);
        settings = Settings.Load(SettingsPath);
        // a server saved before plain http was limited to the local network: back to astrographer.app
        if (ServerAddress.Check(settings.Server).Server != settings.Server) {
            settings.Server = null;
            settings.Save(SettingsPath);
        }
        activeServer = settings.Server;
        token = ReadToken();
        Api = new PluginApi(Http, activeServer);
        Queue = new EventQueue(Path.Combine(folder, "queue.jsonl"));
        Sender = new Sender(Queue, Api, () => token) { SendPreviews = settings.PreviewsOn };
        Sender.Unlinked += () => OnUi(() => Forget("Unlinked in the Astrographer app. Link again to carry on."));
        Sender.Status += text => OnUi(() => LastSent = text);
        Tracker = new SessionTracker(e => {
            if (token != null) {
                Queue.Add(e);
            }
        });
        LinkCommand = new Command(() => _ = Link(), () => !IsLinking);
        CancelCommand = new Command(CancelLinking, () => IsLinking);
        UnlinkCommand = new Command(Unlink, () => IsLinked);
        if (token != null) {
            State = $"Linked to {settings.Username}";
            Detail = "Your sessions go to the Astrographer app.";
        }
    }

    public PluginApi Api { get; }
    public EventQueue Queue { get; }
    public Sender Sender { get; }
    public SessionTracker Tracker { get; }

    public ICommand LinkCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand UnlinkCommand { get; }

    public bool IsLinked => token != null;
    public bool IsLinking => linking != null;

    public string State { get => state; private set => Set(ref state, value); }

    /// <summary>The code to type into the app, while linking (XXX-XXX).</summary>
    public string Code { get => code; private set => Set(ref code, value); }

    public string Detail { get => detail; private set => Set(ref detail, value); }

    public string LastSent { get => lastSent; private set => Set(ref lastSent, value); }

    public bool SendPreviews {
        get => settings.PreviewsOn;
        set {
            settings.PreviewsOn = value;
            Sender.SendPreviews = value;
            settings.Save(SettingsPath);
            Changed();
        }
    }

    /// <summary>The name the app shows for this computer.</summary>
    public string ComputerName {
        get => settings.ComputerName;
        set {
            settings.ComputerName = string.IsNullOrWhiteSpace(value) ? Environment.MachineName : value.Trim();
            settings.Save(SettingsPath);
            Changed();
        }
    }

    /// <summary>
    /// The Astrographer server, for testing against another one. Blank is astrographer.app. A link belongs to the
    /// server that made it, so changing this unlinks; NINA has to be restarted to use the new one.
    /// </summary>
    public string Server {
        get => settings.Server ?? "";
        set {
            var (server, problem) = ServerAddress.Check(value);
            if (problem != null) {
                Detail = problem;
                Changed();
                return;
            }
            if (server == settings.Server) {
                return;
            }
            settings.Server = server;
            settings.Save(SettingsPath);
            if (token != null) {
                Forget("The server changed, so this computer was unlinked. Restart NINA, then link again.");
            } else {
                Detail = "Restart NINA to use the new server.";
            }
            Changed();
        }
    }

    public void Start() {
        Sender.Start();
        if (token != null) {
            _ = CheckStillLinked();
        }
    }

    async Task Link() {
        if (IsLinking) {
            return;
        }
        if (settings.Server != activeServer) {
            // a token is good only at the server that made it: link once NINA talks to the new one
            Detail = "The server was changed. Restart NINA, then link.";
            return;
        }
        linking = new CancellationTokenSource();
        Refresh();
        State = "Linking";
        Detail = "Getting a code...";
        try {
            var linked = await new Linker(Api).Link(ComputerName, (shown, expires) => OnUi(() => {
                Code = shown;
                Detail = $"In the Astrographer app, open Account › NINA › Connect NINA and type this code. It works until {expires.ToLocalTime():HH:mm}.";
            }), linking.Token);
            if (linked == null) {
                State = "Not linked";
                Detail = "The code ran out before it was typed in. Press Link for a new one.";
            } else {
                token = linked.Token;
                SaveToken(linked.Token);
                settings.Username = linked.Username;
                settings.Save(SettingsPath);
                State = $"Linked to {linked.Username}";
                Detail = "Your sessions go to the Astrographer app.";
                Logger.Info($"Astrographer: linked to {linked.Username}");
                Sender.Wake();
            }
        } catch (OperationCanceledException) {
            State = "Not linked";
            Detail = null;
        } catch (ApiException e) {
            State = "Not linked";
            Detail = e.Message;
        } finally {
            Code = null;
            linking.Dispose();
            linking = null;
            Refresh();
        }
    }

    void CancelLinking() => linking?.Cancel();

    void Unlink() {
        Forget("Unlinked. Your sessions no longer go to Astrographer. Remove the computer in the app too, under Account › NINA.");
        Logger.Info("Astrographer: unlinked");
    }

    void Forget(string why) {
        token = null;
        File.Delete(TokenPath);
        Queue.Clear();
        Sender.ClearPreview();
        State = "Not linked";
        Detail = why;
        Refresh();
    }

    /// <summary>At start: the token may have been unlinked in the app while NINA was closed.</summary>
    async Task CheckStillLinked() {
        try {
            var me = await Api.Me(token, CancellationToken.None);
            if (me == null) {
                OnUi(() => Forget("Unlinked in the Astrographer app. Link again to carry on."));
            } else if (me.Username != settings.Username) {
                settings.Username = me.Username;
                settings.Save(SettingsPath);
                OnUi(() => State = $"Linked to {me.Username}");
            }
        } catch (ApiException) {
            // offline: the sender will find out when it can
        }
    }

    string SettingsPath => Path.Combine(folder, "settings.json");
    string TokenPath => Path.Combine(folder, "token.bin");

    string ReadToken() {
        try {
            if (!File.Exists(TokenPath)) {
                return null;
            }
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(TokenPath), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        } catch (CryptographicException e) {
            Logger.Error("Astrographer: the saved link can't be read; link again", e);
            return null;
        }
    }

    void SaveToken(string value) {
        var sealedToken = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(TokenPath, sealedToken);
    }

    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Astrographer NINA plugin");

    void Refresh() {
        Changed(nameof(IsLinked));
        Changed(nameof(IsLinking));
        CommandManager.InvalidateRequerySuggested();
    }

    static void OnUi(Action action) {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) {
            action();
        } else {
            dispatcher.BeginInvoke(action);
        }
    }

    public event PropertyChangedEventHandler PropertyChanged;

    void Set<T>(ref T field, T value, [CallerMemberName] string name = null) {
        if (!EqualityComparer<T>.Default.Equals(field, value)) {
            field = value;
            Changed(name);
        }
    }

    void Changed([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public void Dispose() {
        linking?.Cancel();
        Sender.Dispose();
    }

    sealed class Settings {
        public string Server { get; set; }
        public string Username { get; set; } = "";
        public string ComputerName { get; set; } = Environment.MachineName;
        /// <summary>
        /// Off until the user ticks it. Up to 1.0.0.2 this was SendPreviews, on by default and saved as on without
        /// anyone choosing it, so that old value is not read.
        /// </summary>
        public bool PreviewsOn { get; set; }

        public static Settings Load(string path) {
            try {
                if (File.Exists(path)) {
                    return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? new Settings();
                }
            } catch (JsonException) {
            }
            return new Settings();
        }

        public void Save(string path) {
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, true);
        }
    }
}

/// <summary>A button's action, enabled while canRun says so.</summary>
sealed class Command(Action run, Func<bool> canRun) : ICommand {
    public bool CanExecute(object parameter) => canRun();
    public void Execute(object parameter) => run();

    public event EventHandler CanExecuteChanged {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }
}
