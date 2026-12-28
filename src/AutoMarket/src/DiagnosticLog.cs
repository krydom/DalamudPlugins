namespace AutoMarket;

internal sealed class DiagnosticLog(string path)
{
    private bool unavailable;
    public static string Version => typeof(Plugin).Assembly.GetName().Version?.ToString(3) ?? "unknown";

    public void Write(string message)
    {
        if (unavailable) return;
        try
        {
            File.AppendAllText(path, $"{DateTimeOffset.Now:O} [{Version}] {message}{Environment.NewLine}");
        }
        catch (Exception e)
        {
            unavailable = true;
            Services.Log.Warning(e, "AutoMarket diagnostic file unavailable");
        }
    }
}
