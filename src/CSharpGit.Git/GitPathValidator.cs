using CSharpGit.Domain;

namespace CSharpGit.Git;

internal static class GitPathValidator
{
    internal static void ValidateRepositoryRelative(string path, string parameterName = "path")
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path))
            throw new ArgumentException("Invalid file path.", parameterName);
    }

    // "--" stops option parsing, not Git pathspec/glob interpretation.
    internal static string LiteralPathspec(string path)
    {
        ValidateRepositoryRelative(path);
        return $":(literal){path}";
    }

    internal static void ValidateChange(WorkingTreeChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        ValidateRepositoryRelative(change.Path);
        if (change.OriginalPath is not null)
            ValidateRepositoryRelative(change.OriginalPath);
    }

    internal static string ResolveSafeWorkingTreePath(
        Repository repository,
        string path)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ValidateRepositoryRelative(path);

        var root = Path.GetFullPath(repository.WorkingDirectory);
        var fullPath = Path.GetFullPath(Path.Combine(root, path));
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var rootedPrefix =
            Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;

        if (!fullPath.StartsWith(rootedPrefix, comparison))
            throw new ArgumentException(
                "The file path is outside the repository.",
                nameof(path));

        return fullPath;
    }

    internal static string ResolveWorkingTreeDeletionPath(Repository repository, string path)
    {
        var fullPath = ResolveSafeWorkingTreePath(repository, path);
        var root = Path.GetFullPath(repository.WorkingDirectory);
        var parent = Path.GetDirectoryName(fullPath);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        while (parent is not null &&
            !string.Equals(Path.TrimEndingDirectorySeparator(parent), Path.TrimEndingDirectorySeparator(root), comparison))
        {
            // Validate parent directories, not the final entry: deleting a
            // tracked/untracked file symlink itself must never delete its target.
            if (Directory.Exists(parent) &&
                File.GetAttributes(parent).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException("Discard cannot delete a file through a symbolic link or reparse point.");
            parent = Path.GetDirectoryName(parent);
        }
        return fullPath;
    }
}
