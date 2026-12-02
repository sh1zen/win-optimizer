using System.Runtime.CompilerServices;

namespace WinOptimizer.IntegrationTests.Helpers;

public static class TestContext
{
    /// <summary>
    /// Resolves the solution root directory by walking up from this source file's
    /// compile-time path. [CallerFilePath] keeps this lookup independent of the
    /// test output directory, which can be outside the repository.
    /// </summary>
    public static string SolutionDir => FindSolutionDir();

    private static string FindSolutionDir([CallerFilePath] string callerPath = "")
    {
        var dir = Path.GetDirectoryName(callerPath);
        while (dir != null && !File.Exists(Path.Combine(dir, "win-optimizer.sln")))
        {
            dir = Directory.GetParent(dir)?.FullName;
        }

        return dir ?? throw new InvalidOperationException(
            "Could not find win-optimizer.sln walking up from " + callerPath);
    }
}
