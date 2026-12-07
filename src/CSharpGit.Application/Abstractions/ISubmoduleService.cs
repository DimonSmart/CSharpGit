using CSharpGit.Domain;

namespace CSharpGit.Application.Abstractions;

public sealed record SubmoduleInfo(
    string Path,
    string RecordedCommit,
    string? CurrentCommit,
    string? Branch,
    string? Url,
    bool IsInitialized,
    bool IsConflicted,
    bool HasCommitChange,
    bool ModifiedContent,
    bool UntrackedContent,
    string? ErrorMessage = null,
    string? TrackingBranch = null,
    string? LocalUrl = null,
    string? ParentHeadCommit = null)
{
    public bool HasLocalChanges => ModifiedContent || UntrackedContent;
    public bool CanOpen => IsInitialized && !IsConflicted && ErrorMessage is null;

    public string StatusText => string.Join(" · ", new[]
    {
        IsConflicted ? "Conflict" : null,
        ErrorMessage is not null ? "Error: " + ErrorMessage : null,
        !IsInitialized ? "Not initialized" : null,
        HasCommitChange ? "Different commit" : null,
        ModifiedContent ? "Modified" : null,
        UntrackedContent ? "Untracked" : null,
        IsInitialized && !IsConflicted && ErrorMessage is null && !HasCommitChange && !HasLocalChanges
            ? "Up to date" : null
    }.Where(value => value is not null));
}

public enum SubmoduleUpdateOutcome { Updated, AlreadyUpToDate, Skipped, Failed, Cancelled }

public sealed record SubmoduleUpdateResult(string Path, SubmoduleUpdateOutcome Outcome, string? Message = null);

public interface ISubmoduleService
{
    Task<IReadOnlyList<SubmoduleInfo>> ReadAsync(Repository repository, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SubmoduleInfo>> ReadAsync(Repository repository, IReadOnlyList<WorkingTreeChange> changes,
        CancellationToken cancellationToken = default) => ReadAsync(repository, cancellationToken);
    Task InitializeAsync(Repository repository, string path, CancellationToken cancellationToken = default);
    Task UpdateAsync(Repository repository, string path, CancellationToken cancellationToken = default);
    Task AddAsync(Repository repository, string url, string path, string? branch = null, CancellationToken cancellationToken = default);
    Task ConfigureAsync(Repository repository, string path, string url, string? branch, CancellationToken cancellationToken = default);
    Task DeinitializeAsync(Repository repository, string path, CancellationToken cancellationToken = default);
    Task RemoveAsync(Repository repository, string path, CancellationToken cancellationToken = default);
    Task InitializeAllAsync(Repository repository, CancellationToken cancellationToken = default);
    Task UpdateFromRemoteAsync(Repository repository, string path, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SubmoduleUpdateResult>> UpdateFromRemoteAsync(Repository repository, IReadOnlyList<string> paths, CancellationToken cancellationToken = default);
    Task UpdateAllAsync(Repository repository, CancellationToken cancellationToken = default);
}
