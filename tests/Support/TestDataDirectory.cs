using Microsoft.Data.Sqlite;

// Each runner owns only this newly generated directory, never application data.
sealed class TestDataDirectory : IDisposable
{
    public string Root { get; } = Path.Combine(AppContext.BaseDirectory, "test-data", Guid.NewGuid().ToString("N"));

    public TestDataDirectory() => Directory.CreateDirectory(Root);

    public void Dispose()
    {
        if (Environment.GetEnvironmentVariable("HSH_KEEP_TEST_DATA") == "1") return;
        string parent = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "test-data")) + Path.DirectorySeparatorChar;
        string target = Path.GetFullPath(Root);
        if (!target.StartsWith(parent, StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParseExact(Path.GetFileName(target), "N", out _))
            throw new InvalidOperationException("Invalid synthetic test data directory.");

        SqliteConnection.ClearAllPools();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt < 2) Thread.Sleep(50);
            }
        }
        Console.Error.WriteLine("Synthetic test data cleanup failed; run Clean-Workspace.ps1 after closing test processes.");
    }
}
