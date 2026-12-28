using AutoCarrot.Core;
using Dalamud.Configuration;

namespace AutoCarrot;

[Serializable]
internal sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public HuntOptions Options { get; set; } = new();
    public HashSet<int> DisabledPoints { get; set; } = [];
    public bool ShowOverlay { get; set; } = true;
    public bool CheckTreasuresOnEntry { get; set; } = false;
    public void Normalize()
    {
        Options ??= new();
        DisabledPoints ??= [];
        // Retire the old default round delay while preserving custom waits.
        // ScanMilliseconds from old JSON is ignored: empty points never dwell.
        if (Version < 2)
        {
            if (Options.RespawnWaitSeconds == 30) Options.RespawnWaitSeconds = 0;
            Version = 2;
        }
        Options.Normalize();
        if (Version < 3) Version = 3;
    }
}
