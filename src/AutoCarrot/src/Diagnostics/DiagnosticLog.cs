namespace AutoCarrot.Diagnostics;

internal static class DiagnosticLog
{
    public static StreamWriter Open(string directory, int processId, out string path)
    {
        Directory.CreateDirectory(directory);
        path = Path.Combine(directory, "AutoCarrot.log");
        try { return OpenFile(path); }
        catch (IOException)
        {
            // Another game process may own the shared log. Sharing a single
            // append stream would also let independent file positions overwrite
            // records, so each additional process gets its own writer instead.
            path = Path.Combine(directory, $"AutoCarrot.{processId}.log");
            return OpenFile(path);
        }
    }

    private static StreamWriter OpenFile(string path)
    {
        if (File.Exists(path) && new FileInfo(path).Length > 2_000_000)
            File.Move(path, path + ".previous", true);
        return new(path, append: true) { AutoFlush = true };
    }
}
