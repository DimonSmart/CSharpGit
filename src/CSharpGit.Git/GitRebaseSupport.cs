using CSharpGit.Application;
using CSharpGit.Domain;

namespace CSharpGit.Git;

// Rebase ownership follows the native Git operation directory, not the
// lifetime of CSharpGit support files. External finish/abort removes the marker.
internal static class GitRebaseSupport
{
    internal const string ManagedMode = "managed";
    internal const string RawMode = "raw";
    internal const string OrdinaryMode = "ordinary";
    internal const string ModeFileName = "csharpgit-mode";

    internal static string DirectoryPath(Repository repository) =>
        Path.Combine(repository.GitDirectory, "csharpgit-rebase");

    private static string? ActiveModePath(Repository repository)
    {
        foreach (var directory in new[] { "rebase-merge", "rebase-apply" })
        {
            var path = Path.Combine(repository.GitDirectory, directory);
            if (Directory.Exists(path))
                return Path.Combine(path, ModeFileName);
        }
        return null;
    }

    internal static string? ReadMode(Repository repository)
    {
        var active = ActiveModePath(repository);
        var mode = active is null ? null : ReadFile(active);
        return IsOwned(mode) ? mode : null;
    }

    private static string? ReadFile(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path).Trim() : null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    internal static bool IsOwned(string? mode) => mode is ManagedMode or RawMode or OrdinaryMode;
    internal static bool UseNoOpEditor(string? mode) => mode is ManagedMode or OrdinaryMode;

    internal static async Task<T> RunOrdinaryAsync<T>(Repository repository, Func<Task<T>> command)
    {
        if (GitOperationDetector.Detect(repository) != RepositoryOperation.None)
            throw new InvalidOperationException("Finish or abort the active repository operation first.");

        // Clean CSharpGit-owned leftovers only before starting a new operation.
        Cleanup(repository);
        try { return await command(); }
        finally
        {
            // Git creates this folder only when it actually pauses and removes it
            // on completion/abort. This marker cannot outlive this rebase.
            var active = ActiveModePath(repository);
            if (active is not null)
                await File.WriteAllTextAsync(active, OrdinaryMode + Environment.NewLine, CancellationToken.None);
        }
    }

    internal static void Cleanup(Repository repository)
    {
        var path = DirectoryPath(repository);
        if (!Directory.Exists(path)) return;
        try { Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static async Task<RebaseResult> ClassifyResultAsync(
        GitRepositoryStateService stateService,
        Repository repository,
        bool commandSucceeded,
        string? diagnostic,
        CancellationToken cancellationToken)
    {
        diagnostic = diagnostic is null ? null : GitCommandFormatter.SanitizeOutput(diagnostic);
        var state = await stateService.ReadAsync(
            repository,
            cancellationToken);

        if (state.Operation != RepositoryOperation.Rebase)
        {
            return new RebaseResult(
                commandSucceeded
                    ? RebaseResultKind.Completed
                    : RebaseResultKind.Failed,
                commandSucceeded
                    ? "Rebase completed successfully."
                    : diagnostic ?? "Rebase failed.");
        }

        var hasConflicts = state.Changes.Any(change => change.IsConflicted);
        if (hasConflicts)
        {
            var conflictMessage = !string.IsNullOrWhiteSpace(diagnostic)
                ? diagnostic.Trim()
                : "Rebase stopped because of conflicts.";
            return new RebaseResult(RebaseResultKind.Conflicts, conflictMessage);
        }

        if (!commandSucceeded)
        {
            var failureDiagnostic = !string.IsNullOrWhiteSpace(diagnostic)
                ? diagnostic.Trim()
                : "Git command failed.";
            return new RebaseResult(
                RebaseResultKind.Failed,
                "Rebase stopped because a command failed."
                + Environment.NewLine
                + Environment.NewLine
                + failureDiagnostic
                + Environment.NewLine
                + Environment.NewLine
                + "Fix the problem and Continue, or Abort the rebase.");
        }

        var pauseMessage = !string.IsNullOrWhiteSpace(diagnostic)
            ? diagnostic.Trim()
            : "Rebase is paused. Complete the requested Git step, then Continue or Abort.";
        return new RebaseResult(RebaseResultKind.Paused, pauseMessage);
    }

}
