using CSharpGit.Domain;

namespace CSharpGit.Application.Abstractions;

public enum PullStrategy
{
    Merge = 1,
    Rebase = 2,
    FastForwardOnly = 3
}

public sealed record PullOptions(PullStrategy Strategy, bool ForceAutoStash = false, bool UpdateSubmodules = false);

public enum PullOutcome
{
    Completed,
    NeedsAttention,
    Refused,
    Failed
}

public enum PullCompletionKind
{
    Unknown,
    UpToDate,
    FastForward,
    MergeCommit,
    Rebased
}

public sealed record PullResult(
    PullOutcome Outcome,
    PullCompletionKind Completion,
    RepositoryOperation ActiveOperation,
    bool HasUnmergedPaths,
    string Message,
    string? SubmoduleUpdateError = null);

public enum SubmodulePushPolicy { Default, Check, OnDemand }

public sealed record PushOptions(bool AutoSetupRemote = false, SubmodulePushPolicy Submodules = SubmodulePushPolicy.Default);

public sealed record PublishBranchRequest(
    string Remote,
    string RemoteBranch,
    bool SetUpstream,
    SubmodulePushPolicy Submodules = SubmodulePushPolicy.Default);

public sealed record PublishBranchPreparation(
    string LocalBranch,
    string? SuggestedRemote);

public interface IRepositorySyncService
{
    Task FetchAsync(Repository repository, string remote, CancellationToken cancellationToken = default);
    Task FetchAllAsync(Repository repository, CancellationToken cancellationToken = default);
    Task DeleteRemoteBranchAsync(Repository repository, string remote, string branch, CancellationToken cancellationToken = default);
    Task RemoveRemoteAsync(Repository repository, string remote, CancellationToken cancellationToken = default);
    Task<PullResult> PullAsync(Repository repository, PullOptions options, CancellationToken cancellationToken = default);
    Task PushAsync(Repository repository, PushOptions? options = null, CancellationToken cancellationToken = default);
    Task<PublishBranchPreparation> PreparePublishBranchAsync(Repository repository, CancellationToken cancellationToken = default);
    Task PublishBranchAsync(Repository repository, PublishBranchRequest request, CancellationToken cancellationToken = default);
    Task<ForcePushWithLeaseSnapshot> PrepareForcePushWithLeaseAsync(Repository repository, string? remote = null, string? remoteBranch = null, CancellationToken cancellationToken = default);
    Task ForcePushWithLeaseAsync(Repository repository, ForcePushWithLeaseSnapshot snapshot, CancellationToken cancellationToken = default);
}
