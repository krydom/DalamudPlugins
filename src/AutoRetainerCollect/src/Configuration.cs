using AutoRetainerCollect.Core;
using Dalamud.Configuration;

namespace AutoRetainerCollect;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public CollectOptions Options { get; set; } = new();
    public bool ShowOverlay { get; set; } = true;
    public bool ChatNotifications { get; set; } = true;

    public void Normalize()
    {
        Options ??= new();
        if (Version < 2)
        {
            // Migrate the previous default once; preserve customized pacing.
            if (Options.ActionDelayMs == 350) Options.ActionDelayMs = 0;
            Version = 2;
        }
        Options.Normalize();
    }
}
