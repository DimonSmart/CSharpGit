using CSharpGit.Application.Abstractions;
using CSharpGit.Domain;

namespace CSharpGit.Git;

internal sealed class GitRepositoryOperationService : IRepositoryOperationService
{
    private readonly GitRepositoryCommandRunner _runner;
    private readonly GitRepositoryStateService _stateService;
    private readonly IInteractiveRebaseService _interactiveRebaseService;

    internal GitRepositoryOperationService(
        GitRepositoryCommandRunner runner,
        GitRepositoryStateService stateService,
        IInteractiveRebaseService interactiveRebaseService)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _stateService = stateService ?? throw new ArgumentNullException(nameof(stateService));
        _interactiveRebaseService = interactiveRebaseService
            ?? throw new ArgumentNullException(nameof(interactiveRebaseService));
    }

    public async Task<RebaseResult> RebaseOntoAsync(
        Repository repository, string expectedBranch, string expectedHead,
        GitBranch target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        GitRefValidator.Validate(expectedBranch, nameof(expectedBranch));
        GitRefValidator.ValidateObjectId(expectedHead, nameof(expectedHead));
        GitRefValidator.Validate(target.Name, nameof(target));
        GitRefValidator.ValidateObjectId(target.Commit, nameof(target));

        var state = await _stateService.ReadAsync(repository, cancellationToken);
        var current = state.Refs.LocalBranches.FirstOrDefault(branch => branch.IsCurrent);
        var onto = state.Refs.LocalBranches.FirstOrDefault(branch => branch.Name == target.Name);
        if (state.IsDetached || current?.Name != expectedBranch || state.HeadCommit != expectedHead
            || onto is null || onto.IsCurrent || onto.Commit != target.Commit)
            throw new InvalidOperationException("The selected branches changed. Refresh and confirm the rebase again.");
        if (state.Operation != RepositoryOperation.None || state.Changes.Any(change => change.IsConflicted))
            throw new InvalidOperationException("Finish or abort the active operation before rebasing.");

        var execution = await GitRebaseSupport.RunOrdinaryAsync(repository,
            () => _runner.RunForResultAsync(repository.WorkingDirectory, "Rebase", GitCommandKind.User,
                cancellationToken, null, ["rebase", onto.Commit]));
        var diagnostic = execution.DiagnosticForDisplay;
        return await GitRebaseSupport.ClassifyResultAsync(_stateService, repository,
            execution.ExitCode == 0, diagnostic, cancellationToken);
    }

    public Task ContinueOperationAsync(
        Repository repository,
        CancellationToken cancellationToken = default) =>
        RunOperationCommandAsync(repository, "continue", cancellationToken);

    public Task AbortOperationAsync(
        Repository repository,
        CancellationToken cancellationToken = default) =>
        RunOperationCommandAsync(repository, "abort", cancellationToken);

    public Task SkipOperationAsync(
        Repository repository,
        CancellationToken cancellationToken = default) =>
        RunOperationCommandAsync(repository, "skip", cancellationToken);

    private async Task RunOperationCommandAsync(
        Repository repository,
        string action,
        CancellationToken cancellationToken)
    {
        var state = await _stateService.ReadAsync(
            repository,
            cancellationToken);

        var allowed = action switch
        {
            "continue" => state.CurrentOperation.CanContinue,
            "abort" => state.CurrentOperation.CanAbort,
            "skip" => state.CurrentOperation.CanSkip,
            _ => false
        };

        if (!allowed)
            throw new InvalidOperationException(
                $"The current Git operation does not support {action}.");

        var command = state.Operation switch
        {
            RepositoryOperation.Merge => "merge",
            RepositoryOperation.Rebase => "rebase",
            RepositoryOperation.CherryPick => "cherry-pick",
            RepositoryOperation.Revert => "revert",
            _ => throw new InvalidOperationException(
                "No supported Git operation is in progress.")
        };

        if (state.Operation == RepositoryOperation.Rebase
            && action == "continue")
        {
            var result = await _interactiveRebaseService.ContinueRebaseAsync(
                repository,
                cancellationToken);
            if (result.Kind == RebaseResultKind.Failed)
                throw new InvalidOperationException(result.Message);
            return;
        }

        if (state.Operation == RepositoryOperation.Rebase
            && action == "abort")
        {
            await _interactiveRebaseService.AbortRebaseAsync(
                repository,
                cancellationToken);
            return;
        }

        var ownedRebase = state.Operation == RepositoryOperation.Rebase
            && GitRebaseSupport.IsOwned(GitRebaseSupport.ReadMode(repository));
        try
        {
            await _runner.RunMutationAsync(
                repository,
                cancellationToken,
                command,
                $"--{action}");
        }
        finally
        {
            if (ownedRebase && GitOperationDetector.Detect(repository) != RepositoryOperation.Rebase)
                GitRebaseSupport.Cleanup(repository);
        }
    }
}
