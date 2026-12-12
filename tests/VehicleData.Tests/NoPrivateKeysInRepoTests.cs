using System.Text;

namespace VehicleData.Tests;

/// <summary>Repository guard: private signing keys must never be committed (docs/vehicle-data/KEY_MANAGEMENT.md).</summary>
public sealed class NoPrivateKeysInRepoTests
{
    private static readonly string[] SkippedDirectories = [".git", "bin", "obj", "node_modules", ".vs"];
    private static readonly string[] ForbiddenSuffixes = [".private.pem", ".pfx", ".p12", ".key", ".snk"];

    [Fact]
    public void Repository_has_no_private_key_files_and_no_PEM_private_keys()
    {
        var root = RepoFiles.Root();
        // Built from two parts so that this source file does not match itself.
        ReadOnlySpan<byte> marker = Encoding.ASCII.GetBytes("PRIVATE KEY" + "-----");
        var problems = new List<string>();

        foreach (var file in Walk(root))
        {
            var relative = Path.GetRelativePath(root, file);
            if (ForbiddenSuffixes.Any(s => file.EndsWith(s, StringComparison.OrdinalIgnoreCase)))
            {
                problems.Add(relative + " (private key file name)");
                continue;
            }

            if (new FileInfo(file).Length > 5 * 1024 * 1024)
                continue;
            if (File.ReadAllBytes(file).AsSpan().IndexOf(marker) >= 0)
                problems.Add(relative + " (PEM private key)");
        }

        Assert.True(problems.Count == 0, "Private key material in the repository: " + string.Join(", ", problems));
    }

    private static IEnumerable<string> Walk(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory))
            yield return file;

        foreach (var sub in Directory.EnumerateDirectories(directory))
        {
            if (SkippedDirectories.Contains(Path.GetFileName(sub), StringComparer.OrdinalIgnoreCase))
                continue;
            foreach (var file in Walk(sub))
                yield return file;
        }
    }
}
