using System.ComponentModel.Composition;
using NINA.Plugin;
using NINA.Plugin.Interfaces;

namespace Astrographer.Nina;

/// <summary>
/// The plugin as NINA sees it. Its page under Options › Plugins (Options.xaml) is where an install is linked
/// to an Astrographer account; from then on <see cref="NinaWatcher"/> follows each sequence and sends it.
/// </summary>
[Export(typeof(IPluginManifest))]
public sealed class Plugin : PluginBase {
    [ImportingConstructor]
    public Plugin(Connection connection, NinaWatcher watcher) {
        Connection = connection;
        Watcher = watcher;
    }

    /// <summary>For the options page.</summary>
    public Connection Connection { get; }

    public NinaWatcher Watcher { get; }

    public override Task Initialize() {
        // Never fail NINA's loading of the plugin: what went wrong is in NINA's log.
        try {
            Connection.Start();
        } catch (Exception e) {
            NINA.Core.Utility.Logger.Error("Astrographer: starting the connection", e);
        }
        try {
            Watcher.Start();
        } catch (Exception e) {
            NINA.Core.Utility.Logger.Error("Astrographer: starting to follow NINA", e);
        }
        return Task.CompletedTask;
    }

    public override Task Teardown() {
        Watcher.Dispose();
        Connection.Dispose();
        return Task.CompletedTask;
    }
}
