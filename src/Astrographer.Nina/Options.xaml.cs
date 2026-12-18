using System.ComponentModel.Composition;
using System.Windows;

namespace Astrographer.Nina;

/// <summary>The options page, under the key NINA looks for: the plugin's name, then "_Options".</summary>
[Export(typeof(ResourceDictionary))]
public partial class Options : ResourceDictionary {
    public Options() {
        InitializeComponent();
        this["Astrographer Mobile Notifications_Options"] = this["OptionsTemplate"];
        Remove("OptionsTemplate");
    }
}
