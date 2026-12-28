namespace Dalamud.Configuration;

// Compile the production migration without loading the Dalamud runtime.
public interface IPluginConfiguration
{
    int Version { get; set; }
}
