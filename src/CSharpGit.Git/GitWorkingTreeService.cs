using CSharpGit.Application.Abstractions;
using CSharpGit.Domain;

namespace CSharpGit.Git;

internal sealed partial class GitWorkingTreeService : IWorkingTreeService
{
private readonly GitRepositoryCommandRunner _runner;

    internal GitWorkingTreeService(GitCommandExecutor executor)
        : this(new GitRepositoryCommandRunner(executor))
    {
    }

    internal GitWorkingTreeService(GitRepositoryCommandRunner runner)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
    }

    public Task StageFileAsync(
        Repository repository,
        WorkingTreeChange change,
        CancellationToken cancellationToken = default)
    {
        GitPathValidator.ValidateChange(change);
        if (change.IsSubmodule && !change.CanStageGitlink)
            throw new InvalidOperationException("No changed submodule commit to stage. Commit internal changes in the submodule first.");
        return _runner.RunMutationAsync(
            repository,
            cancellationToken,
            PathArguments("add", change));
    }

    public Task StageAllAsync(
        Repository repository,
        CancellationToken cancellationToken = default) =>
        _runner.RunMutationAsync(
            repository,
            cancellationToken,
            "add",
            "--all");

    public async Task UnstageFileAsync(
        Repository repository,
        WorkingTreeChange change,
        CancellationToken cancellationToken = default)
    {
        GitPathValidator.ValidateChange(change);

        if (await _runner.RunOptionalAsync(
                repository.WorkingDirectory,
                cancellationToken,
                "rev-parse",
                "--verify",
                "HEAD") is { Length: > 0 })
        {
            await _runner.RunMutationAsync(
                repository,
                cancellationToken,
                PathArguments("restore", change, "--staged"));
        }
        else
        {
            await _runner.RunMutationAsync(
                repository,
                cancellationToken,
                PathArguments(
                    "rm",
                    change,
                    "--cached",
                    "--ignore-unmatch"));
        }
    }

    public Task DiscardTrackedFilesAsync(
        Repository repository,
        IReadOnlyCollection<WorkingTreeChange> changes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Count == 0)
            throw new ArgumentException(
                "At least one working-tree change is required.",
                nameof(changes));

        var paths = new List<string>(changes.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            GitPathValidator.ValidateChange(change);
            if (change.IsSubmodule)
                throw new InvalidOperationException("Discard cannot change submodules from the parent repository.");
            if (!change.IsUnstaged)
                throw new InvalidOperationException(
                    "Only unstaged working-tree changes can be discarded.");
            if (change.IndexStatus == '?')
                throw new InvalidOperationException(
                    "Untracked paths must use the single-item discard workflow.");
            if (change.IsConflicted)
                throw new InvalidOperationException(
                    "Conflict paths must be handled by the conflict workflow.");
            if (change.OriginalPath is not null || change.Kind == FileChangeKind.Renamed)
                throw new InvalidOperationException(
                    "Rename/path-pair changes must use the single-item discard workflow.");

            if (seen.Add(change.Path))
                paths.Add(GitPathValidator.LiteralPathspec(change.Path));
        }

        return _runner.RunMutationAsync(
            repository,
            cancellationToken,
            ["restore", "--worktree", "--", .. paths]);
    }

    public async Task DiscardFileAsync(
        Repository repository,
        WorkingTreeChange change,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(change);
        GitPathValidator.ValidateChange(change);
        if (change.IsSubmodule)
            throw new InvalidOperationException("Discard cannot change submodules from the parent repository.");

        if (!change.IsUnstaged)
            throw new InvalidOperationException(
                "Only unstaged working-tree changes can be discarded.");

        cancellationToken.ThrowIfCancellationRequested();

        if (change.IndexStatus == '?')
        {
            await DeleteUntrackedPathAsync(repository, change.Path, cancellationToken);
            return;
        }

        if (change.WorkingTreeStatus == 'R'
            && change.OriginalPath is not null)
        {
            // A case-only rename can refer to the same physical file on an
            // insensitive filesystem. Restoring then deleting that alias would
            // remove the restored file. Refuse ambiguous/stale snapshots.
            var originalPath = GitPathValidator.ResolveSafeWorkingTreePath(repository, change.OriginalPath);
            var destinationPath = GitPathValidator.ResolveSafeWorkingTreePath(repository, change.Path);
            if (string.Equals(originalPath, destinationPath, StringComparison.OrdinalIgnoreCase)
                && File.Exists(originalPath))
                throw new InvalidOperationException("The rename paths may refer to the same file. Refresh before discarding.");

            // Validate before restoring, then revalidate immediately before deleting.
            // If restore fails, leave the rename destination intact.
            await EnsureUntrackedDeletionPathAsync(repository, change.Path, cancellationToken);
            await _runner.RunMutationAsync(
                repository,
                cancellationToken,
                "restore",
                "--worktree",
                "--",
                GitPathValidator.LiteralPathspec(change.OriginalPath));
            await DeleteUntrackedPathAsync(repository, change.Path, cancellationToken);
            return;
        }

        await _runner.RunMutationAsync(
            repository,
            cancellationToken,
            "restore",
            "--worktree",
            "--",
            GitPathValidator.LiteralPathspec(change.Path));
    }

    private async Task DeleteUntrackedPathAsync(
        Repository repository, string path, CancellationToken cancellationToken)
    {
        var fullPath = await EnsureUntrackedDeletionPathAsync(repository, path, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (File.Exists(fullPath)) File.Delete(fullPath);
    }

    private async Task<string> EnsureUntrackedDeletionPathAsync(
        Repository repository, string path, CancellationToken cancellationToken)
    {
        var indexed = await _runner.RunAsync(
            repository.WorkingDirectory, cancellationToken, false,
            "ls-files", "-z", "--", GitPathValidator.LiteralPathspec(path));
        var fullPath = GitPathValidator.ResolveWorkingTreeDeletionPath(repository, path);
        if (Directory.Exists(fullPath))
            throw new InvalidOperationException("Untracked directories are not removed recursively by Discard.");
        if (indexed.Length != 0)
            throw new InvalidOperationException("The selected path is now tracked. Refresh and confirm Discard again.");
        return fullPath;
    }

    public async Task DiscardAllFileChangesAsync(
        Repository repository,
        WorkingTreeChange change,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(change);
        GitPathValidator.ValidateChange(change);
        if (change.IsSubmodule)
            throw new InvalidOperationException("Discard cannot change submodules from the parent repository. Unstage the gitlink instead.");

        if (!change.IsStaged)
            throw new InvalidOperationException(
                "Only staged changes can be discarded from the index.");

        if (change.IsConflicted)
            throw new InvalidOperationException(
                "Conflict paths must be handled by the conflict workflow.");

        cancellationToken.ThrowIfCancellationRequested();

        if (await _runner.RunOptionalAsync(
                repository.WorkingDirectory,
                cancellationToken,
                "rev-parse",
                "--verify",
                "HEAD") is { Length: > 0 })
        {
            await _runner.RunMutationAsync(
                repository,
                cancellationToken,
                PathArguments(
                    "restore",
                    change,
                    "--source=HEAD",
                    "--staged",
                    "--worktree"));
            return;
        }

        await _runner.RunMutationAsync(
            repository,
            cancellationToken,
            PathArguments(
                "rm",
                change,
                "--force",
                "--ignore-unmatch"));
    }

    public async Task CommitAsync(
        Repository repository,
        string message,
        bool amend = false,
        bool intentionalEmpty = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(message))
            throw new ArgumentException(
                "Enter a non-empty commit message.",
                nameof(message));

        var staged = await _runner.RunAsync(
            repository.WorkingDirectory,
            cancellationToken,
            false,
            "diff",
            "--cached",
            "--name-only",
            "-z");

        if (staged.Length == 0 && !intentionalEmpty && !amend)
            throw new InvalidOperationException(
                "The index is empty. Stage files or choose an intentional empty commit.");

        var arguments = new List<string> { "commit", "-m", message };
        if (amend) arguments.Add("--amend");
        if (intentionalEmpty) arguments.Add("--allow-empty");

        await _runner.RunMutationAsync(
            repository,
            cancellationToken,
            arguments.ToArray());
    }

    private static string[] PathArguments(
        string command,
        WorkingTreeChange change,
        params string[] options) =>
        [
            command,
            .. options,
            "--",
            GitPathValidator.LiteralPathspec(change.Path),
            .. (change.OriginalPath is null
                ? Array.Empty<string>()
                : [GitPathValidator.LiteralPathspec(change.OriginalPath)])
        ];
}
