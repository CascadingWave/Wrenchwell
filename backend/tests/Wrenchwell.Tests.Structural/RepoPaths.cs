namespace Wrenchwell.Tests.Structural;

/// <summary>Locates the repository's backend folder from the test output directory (walks up to Wrenchwell.sln).</summary>
public static class RepoPaths
{
    public static string Backend { get; } = Find();

    private static string Find()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Wrenchwell.sln"))) return dir.FullName;
        }

        throw new InvalidOperationException("Could not find backend/Wrenchwell.sln above the test output directory.");
    }
}
