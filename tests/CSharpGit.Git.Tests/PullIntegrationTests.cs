using CSharpGit.Application.Abstractions;
using CSharpGit.Domain;

namespace CSharpGit.Git.Tests;

public sealed class PullIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), $"csharpgit-pull-{Guid.NewGuid():N}");
    private readonly string _origin;
    private readonly string _local;
    private readonly string _actor;

    public PullIntegrationTests()
    {
        _origin = Path.Combine(_root, "remote.git");
        _local = Path.Combine(_root, "local");
        _actor = Path.Combine(_root, "actor");
        Directory.CreateDirectory(_root);
        Git(_root, "init", "--bare", _origin);
        Directory.CreateDirectory(_local);
        Git(_local, "init", "-b", "main");
        ConfigureAuthor(_local);
        File.WriteAllText(Path.Combine(_local, "shared.txt"), "base\n");
        Git(_local, "add", ".");
        Git(_local, "commit", "-m", "Base");
        Git(_local, "remote", "add", "origin", _origin);
        Git(_local, "push", "-u", "origin", "main");
        Git(_root, "clone", "--branch", "main", _origin, _actor);
        ConfigureAuthor(_actor);
    }

    [Theory]
    [InlineData(PullStrategy.Merge)]
    [InlineData(PullStrategy.Rebase)]
    [InlineData(PullStrategy.FastForwardOnly)]
    public async Task AllModesSupportUpToDateAndFastForward(PullStrategy strategy)
    {
        Git(_local, "config", "pull.rebase", "false");
        var (repository, service) = await OpenAsync();
        var upToDate = await service.PullAsync(repository, new PullOptions(strategy));
        Assert.Equal(PullOutcome.Completed, upToDate.Outcome);
        Assert.Equal(PullCompletionKind.UpToDate, upToDate.Completion);

        Commit(_actor, "remote.txt", "remote\n", "Remote update");
        Git(_actor, "push", "origin", "main");
        var result = await service.PullAsync(repository, new PullOptions(strategy));
        Assert.Equal(PullOutcome.Completed, result.Outcome);
        Assert.Equal(PullCompletionKind.FastForward, result.Completion);
        Assert.Equal(GitOut(_actor, "rev-parse", "HEAD"), GitOut(_local, "rev-parse", "HEAD"));
    }

    [Fact]
    public async Task FastForwardToRemoteMergeCommitIsStillFastForward()
    {
        Git(_actor, "switch", "-c", "feature/remote-merge");
        Commit(_actor, "feature.txt", "feature\n", "Feature");
        Git(_actor, "switch", "main");
        Commit(_actor, "main.txt", "main\n", "Main");
        Git(_actor, "merge", "--no-ff", "--no-edit", "feature/remote-merge");
        Git(_actor, "push", "origin", "main");

        var (repository, service) = await OpenAsync();
        var result = await service.PullAsync(
            repository, new PullOptions(PullStrategy.FastForwardOnly));

        Assert.Equal(PullOutcome.Completed, result.Outcome);
        Assert.Equal(PullCompletionKind.FastForward, result.Completion);
        Assert.Equal(2, GitOut(_local, "show", "-s", "--format=%P", "HEAD")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public async Task MergeProducesMergeCommitWithoutOpeningEditor()
    {
        Commit(_local, "local.txt", "local\n", "Local update");
        Commit(_actor, "remote.txt", "remote\n", "Remote update");
        Git(_actor, "push", "origin", "main");
        Git(_local, "config", "pull.rebase", "true");
        var (repository, service) = await OpenAsync();

        var result = await service.PullAsync(repository, new PullOptions(PullStrategy.Merge));
        Assert.Equal(PullOutcome.Completed, result.Outcome);
        Assert.Equal(PullCompletionKind.MergeCommit, result.Completion);
        Assert.Equal(2, GitOut(_local, "show", "-s", "--format=%P", "HEAD")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public async Task RebaseOverridesMergeConfigurationAndReplaysLocalWork()
    {
        Commit(_local, "local.txt", "local\n", "Local update");
        Commit(_actor, "remote.txt", "remote\n", "Remote update");
        Git(_actor, "push", "origin", "main");
        Git(_local, "config", "pull.rebase", "false");
        var (repository, service) = await OpenAsync();

        var result = await service.PullAsync(repository, new PullOptions(PullStrategy.Rebase));
        Assert.Equal(PullOutcome.Completed, result.Outcome);
        Assert.Equal(PullCompletionKind.Rebased, result.Completion);
        Assert.Equal(RepositoryOperation.None, result.ActiveOperation);
        Assert.Equal("local\n", File.ReadAllText(Path.Combine(_local, "local.txt")));
        Assert.Equal("remote\n", File.ReadAllText(Path.Combine(_local, "remote.txt")));
        Assert.Equal(GitOut(_local, "rev-parse", "origin/main"),
            GitOut(_local, "rev-parse", "HEAD~"));
    }

    [Fact]
    public async Task FastForwardOnlyRefusesDivergenceWithoutMovingLocalHead()
    {
        Commit(_local, "local.txt", "local\n", "Local update");
        Commit(_actor, "remote.txt", "remote\n", "Remote update");
        Git(_actor, "push", "origin", "main");
        var originalHead = GitOut(_local, "rev-parse", "HEAD");
        var (repository, service) = await OpenAsync();

        var result = await service.PullAsync(repository, new PullOptions(PullStrategy.FastForwardOnly));
        Assert.Equal(PullOutcome.Refused, result.Outcome);
        Assert.Equal(originalHead, GitOut(_local, "rev-parse", "HEAD"));
        Assert.Equal(GitOut(_actor, "rev-parse", "HEAD"),
            GitOut(_local, "rev-parse", "origin/main"));
        Assert.Equal(RepositoryOperation.None, result.ActiveOperation);
    }

    [Theory]
    [InlineData(PullStrategy.Merge, RepositoryOperation.Merge)]
    [InlineData(PullStrategy.Rebase, RepositoryOperation.Rebase)]
    public async Task ConflictsLeaveNativeOperationActive(
        PullStrategy strategy, RepositoryOperation expected)
    {
        File.WriteAllText(Path.Combine(_local, "shared.txt"), "local\n");
        Git(_local, "add", "shared.txt");
        Git(_local, "commit", "-m", "Local conflict");
        File.WriteAllText(Path.Combine(_actor, "shared.txt"), "remote\n");
        Git(_actor, "add", "shared.txt");
        Git(_actor, "commit", "-m", "Remote conflict");
        Git(_actor, "push", "origin", "main");
        var (repository, service) = await OpenAsync();

        var result = await service.PullAsync(repository, new PullOptions(strategy));
        Assert.Equal(PullOutcome.NeedsAttention, result.Outcome);
        Assert.Equal(expected, result.ActiveOperation);
        Assert.True(result.HasUnmergedPaths);
    }

    [Theory]
    [InlineData("continue")]
    [InlineData("abort")]
    [InlineData("skip")]
    public async Task OwnedPullRebaseCanFinishWithoutInvokingTerminalEditor(string action)
    {
        Commit(_local, "shared.txt", "local\n", "Local conflict");
        Commit(_actor, "shared.txt", "remote\n", "Remote conflict");
        Git(_actor, "push", "origin", "main");
        Git(_local, "config", "core.editor", "false");
        var before = GitOut(_local, "rev-parse", "HEAD");
        var (repository, service) = await OpenAsync();

        var pull = await service.PullAsync(repository, new PullOptions(PullStrategy.Rebase));
        Assert.Equal(PullOutcome.NeedsAttention, pull.Outcome);
        Assert.Equal(GitRebaseSupport.OrdinaryMode, GitRebaseSupport.ReadMode(repository));

        // Use a new service instance just as after restarting the application.
        var operations = GitTestServices.CreateRepositoryOperationService();
        switch (action)
        {
            case "continue":
                File.WriteAllText(Path.Combine(_local, "shared.txt"), "resolved\n");
                Git(_local, "add", "shared.txt");
                await operations.ContinueOperationAsync(repository);
                Assert.Equal("Local conflict", GitOut(_local, "log", "-1", "--format=%s"));
                Assert.Equal("resolved", File.ReadAllText(Path.Combine(_local, "shared.txt")).Trim());
                break;
            case "abort":
                await operations.AbortOperationAsync(repository);
                Assert.Equal(before, GitOut(_local, "rev-parse", "HEAD"));
                break;
            case "skip":
                await operations.SkipOperationAsync(repository);
                Assert.Equal(GitOut(_local, "rev-parse", "origin/main"), GitOut(_local, "rev-parse", "HEAD"));
                break;
        }

        Assert.Equal(RepositoryOperation.None, GitOperationDetector.Detect(repository));
        Assert.Null(GitRebaseSupport.ReadMode(repository));
        Assert.False(Directory.Exists(GitRebaseSupport.DirectoryPath(repository)));
        Assert.Empty(GitOut(_local, "status", "--porcelain"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrdinaryRebaseOntoLocalBranchChecksSnapshotAndCanContinue(bool conflict)
    {
        Git(_local, "branch", "target");
        Commit(_local, conflict ? "shared.txt" : "local.txt", "local\n", "Local commit");
        var before = GitOut(_local, "rev-parse", "HEAD");
        Git(_local, "switch", "target");
        Commit(_local, conflict ? "shared.txt" : "target.txt", "target\n", "Target commit");
        var targetHead = GitOut(_local, "rev-parse", "HEAD");
        Git(_local, "switch", "main");
        Git(_local, "config", "core.editor", "false");
        var (repository, _) = await OpenAsync();
        var operations = GitTestServices.CreateRepositoryOperationService();
        var target = new GitBranch("target", targetHead);

        await Assert.ThrowsAsync<InvalidOperationException>(() => operations.RebaseOntoAsync(
            repository, "main", targetHead, target));
        Assert.Equal(before, GitOut(_local, "rev-parse", "HEAD"));

        var result = await operations.RebaseOntoAsync(repository, "main", before, target);
        if (conflict)
        {
            Assert.Equal(RebaseResultKind.Conflicts, result.Kind);
            Assert.Equal(GitRebaseSupport.OrdinaryMode, GitRebaseSupport.ReadMode(repository));
            var state = await GitTestServices.CreateRepositoryStateService().ReadAsync(repository);
            var file = Assert.Single(state.CurrentOperation.Conflicts);
            Assert.Contains("replayed commit", file.CurrentLocalLabel);
            Assert.Contains("rebased HEAD", file.IncomingRemoteLabel);
            File.WriteAllText(Path.Combine(_local, "shared.txt"), "resolved\n");
            Git(_local, "add", "shared.txt");
            await operations.ContinueOperationAsync(repository);
        }
        else Assert.Equal(RebaseResultKind.Completed, result.Kind);

        Assert.Equal("main", GitOut(_local, "branch", "--show-current"));
        Assert.Equal(targetHead, GitOut(_local, "rev-parse", "HEAD^"));
        Assert.Equal("Local commit", GitOut(_local, "log", "-1", "--format=%s"));
        Assert.Equal(targetHead, GitOut(_local, "rev-parse", "target"));
        Assert.Null(GitRebaseSupport.ReadMode(repository));
    }

    [Fact]
    public async Task ExternalRebaseAfterAbortingOwnedPullDoesNotInheritEditorMode()
    {
        Commit(_local, "shared.txt", "local\n", "Local conflict");
        Commit(_actor, "shared.txt", "remote\n", "Remote conflict");
        Git(_actor, "push", "origin", "main");
        Git(_local, "config", "core.editor", "false");
        var (repository, service) = await OpenAsync();
        Assert.Equal(PullOutcome.NeedsAttention, (await service.PullAsync(repository,
            new PullOptions(PullStrategy.Rebase))).Outcome);
        Assert.Equal(GitRebaseSupport.OrdinaryMode, GitRebaseSupport.ReadMode(repository));

        Git(_local, "rebase", "--abort");
        Assert.False(TryGit(_local, "rebase", "origin/main"));
        Assert.Null(GitRebaseSupport.ReadMode(repository));
        File.WriteAllText(Path.Combine(_local, "shared.txt"), "resolved\n");
        Git(_local, "add", "shared.txt");
        var operations = GitTestServices.CreateRepositoryOperationService();
        await Assert.ThrowsAsync<InvalidOperationException>(() => operations.ContinueOperationAsync(repository));
        Assert.Equal(RepositoryOperation.Rebase, GitOperationDetector.Detect(repository));
        await operations.AbortOperationAsync(repository);
    }

    [Fact]
    public async Task AutostashApplyConflictsDoNotInventMergeOrRebaseContinuation()
    {
        File.WriteAllText(Path.Combine(_local, "shared.txt"), "uncommitted local\n");
        File.WriteAllText(Path.Combine(_actor, "shared.txt"), "committed remote\n");
        Git(_actor, "add", "shared.txt");
        Git(_actor, "commit", "-m", "Remote conflict");
        Git(_actor, "push", "origin", "main");
        var (repository, service) = await OpenAsync();

        var result = await service.PullAsync(
            repository, new PullOptions(PullStrategy.Merge, ForceAutoStash: true));
        Assert.Equal(PullOutcome.NeedsAttention, result.Outcome);
        Assert.Equal(RepositoryOperation.None, result.ActiveOperation);
        Assert.True(result.HasUnmergedPaths);

        var actualState = await GitTestServices.CreateRepositoryStateService()
            .ReadAsync(repository);
        Assert.Equal(RepositoryOperation.None, actualState.Operation);
        Assert.NotEmpty(actualState.CurrentOperation.Conflicts);
        Assert.All(actualState.CurrentOperation.Conflicts, conflict =>
            Assert.False(conflict.IsResolved));
        Assert.False(actualState.CurrentOperation.CanContinue);
        Assert.False(actualState.CurrentOperation.CanAbort);
        Assert.False(actualState.CurrentOperation.CanSkip);

        var retry = await service.PullAsync(repository, new PullOptions(PullStrategy.Merge));
        Assert.Equal(PullOutcome.NeedsAttention, retry.Outcome);
        Assert.Equal(RepositoryOperation.None, retry.ActiveOperation);
    }

    [Theory]
    [InlineData(PullStrategy.Merge)]
    [InlineData(PullStrategy.Rebase)]
    public async Task ExplicitIntegrationOverridesPullFfOnlyAndBranchRebase(PullStrategy strategy)
    {
        Commit(_local, "local.txt", "local\n", "Local update");
        Commit(_actor, "remote.txt", "remote\n", "Remote update");
        Git(_actor, "push", "origin", "main");
        Git(_local, "config", "pull.ff", "only");
        Git(_local, "config", "branch.main.rebase", strategy == PullStrategy.Merge ? "true" : "false");
        var (repository, service) = await OpenAsync();

        var result = await service.PullAsync(repository, new PullOptions(strategy));
        Assert.Equal(PullOutcome.Completed, result.Outcome);
        Assert.Equal(RepositoryOperation.None, result.ActiveOperation);
        Assert.Equal("local\n", File.ReadAllText(Path.Combine(_local, "local.txt")));
        Assert.Equal("remote\n", File.ReadAllText(Path.Combine(_local, "remote.txt")));
    }

    [Theory]
    [InlineData("false")]
    [InlineData("only")]
    public async Task MergeOverridesPullFfConfigOnDivergence(string pullFf)
    {
        Commit(_local, "local.txt", "local\n", "Local update");
        Commit(_actor, "remote.txt", "remote\n", "Remote update");
        Git(_actor, "push", "origin", "main");
        Git(_local, "config", "pull.ff", pullFf);
        Git(_local, "config", "pull.rebase", "true");
        var (repository, service) = await OpenAsync();

        var result = await service.PullAsync(repository, new PullOptions(PullStrategy.Merge));
        Assert.Equal(PullOutcome.Completed, result.Outcome);
        Assert.Equal(PullCompletionKind.MergeCommit, result.Completion);
        Assert.Equal(2, GitOut(_local, "show", "-s", "--format=%P", "HEAD")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public async Task MergeFastForwardsDespitePullFfFalse()
    {
        Commit(_actor, "remote.txt", "remote\n", "Remote update");
        Git(_actor, "push", "origin", "main");
        Git(_local, "config", "pull.ff", "false");
        var (repository, service) = await OpenAsync();

        var result = await service.PullAsync(repository, new PullOptions(PullStrategy.Merge));
        Assert.Equal(PullOutcome.Completed, result.Outcome);
        Assert.Equal(PullCompletionKind.FastForward, result.Completion);
        Assert.Equal(GitOut(_actor, "rev-parse", "HEAD"), GitOut(_local, "rev-parse", "HEAD"));
    }

    [Fact]
    public async Task RebaseOverridesPullFfOnlyOnDivergence()
    {
        Commit(_local, "local.txt", "local\n", "Local update");
        Commit(_actor, "remote.txt", "remote\n", "Remote update");
        Git(_actor, "push", "origin", "main");
        Git(_local, "config", "pull.ff", "only");
        Git(_local, "config", "pull.rebase", "false");
        var (repository, service) = await OpenAsync();

        var result = await service.PullAsync(repository, new PullOptions(PullStrategy.Rebase));
        Assert.Equal(PullOutcome.Completed, result.Outcome);
        Assert.Equal(PullCompletionKind.Rebased, result.Completion);
    }

    [Fact]
    public async Task FastForwardOnlyIgnoresRebasePreferenceWhenDiverged()
    {
        Commit(_local, "local.txt", "local\n", "Local update");
        Commit(_actor, "remote.txt", "remote\n", "Remote update");
        Git(_actor, "push", "origin", "main");
        Git(_local, "config", "pull.rebase", "true");
        var initialHead = GitOut(_local, "rev-parse", "HEAD");
        var (repository, service) = await OpenAsync();

        var result = await service.PullAsync(repository, new PullOptions(PullStrategy.FastForwardOnly));
        Assert.Equal(PullOutcome.Refused, result.Outcome);
        Assert.Equal(initialHead, GitOut(_local, "rev-parse", "HEAD"));
    }

    [Fact]
    public async Task FetchFailureWithPreviouslyDivergedTrackingRefIsNotRefusal()
    {
        Commit(_local, "local.txt", "local\n", "Local update");
        Commit(_actor, "remote.txt", "remote\n", "Remote update");
        Git(_actor, "push", "origin", "main");
        Git(_local, "fetch", "origin"); // Cached origin/main is already diverged.
        Git(_local, "remote", "set-url", "origin", Path.Combine(_root, "missing-remote.git"));
        var (repository, service) = await OpenAsync();

        var result = await service.PullAsync(
            repository, new PullOptions(PullStrategy.FastForwardOnly));
        Assert.Equal(PullOutcome.Failed, result.Outcome);
        Assert.Equal(RepositoryOperation.None, result.ActiveOperation);
    }

    [Fact]
    public async Task UnrelatedFailureIsNotMisclassifiedAsFastForwardDivergence()
    {
        Commit(_local, "local.txt", "local\n", "Local update");
        Commit(_actor, "remote.txt", "remote\n", "Remote update");
        Git(_actor, "push", "origin", "main");
        Git(_local, "remote", "set-url", "origin", Path.Combine(_root, "missing-remote.git"));
        var (repository, service) = await OpenAsync();

        var result = await service.PullAsync(repository, new PullOptions(PullStrategy.FastForwardOnly));
        Assert.Equal(PullOutcome.Failed, result.Outcome);
        Assert.Equal(RepositoryOperation.None, result.ActiveOperation);
    }

    [Fact]
    public async Task PruneRemovesDeletedRemoteTrackingRefs()
    {
        Git(_actor, "switch", "-c", "to-remove");
        Commit(_actor, "ephemeral.txt", "ephemeral\n", "Ephemeral");
        Git(_actor, "push", "-u", "origin", "to-remove");
        Git(_local, "fetch", "origin");
        Assert.True(TryGit(_local, "show-ref", "--verify", "refs/remotes/origin/to-remove"));
        Git(_actor, "push", "origin", "--delete", "to-remove");
        var (repository, service) = await OpenAsync();

        var result = await service.PullAsync(repository, new PullOptions(PullStrategy.FastForwardOnly));
        Assert.Equal(PullOutcome.Completed, result.Outcome);
        Assert.False(TryGit(_local, "show-ref", "--verify", "refs/remotes/origin/to-remove"));
    }

    [Fact]
    public async Task PullRequiresLocalBranchWithUpstream()
    {
        var (repository, service) = await OpenAsync();
        Git(_local, "switch", "-c", "untracked");
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.PullAsync(repository, new PullOptions(PullStrategy.Merge)));
        Assert.Contains("no configured upstream", missing.Message, StringComparison.Ordinal);

        Git(_local, "checkout", "--detach", "HEAD");
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.PullAsync(repository, new PullOptions(PullStrategy.Rebase)));
    }

    [Fact]
    public async Task InvalidStrategyFailsBeforeLaunchingPull()
    {
        var (repository, service) = await OpenAsync();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => service.PullAsync(repository, new PullOptions((PullStrategy)734)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => service.PullAsync(repository, new PullOptions((PullStrategy)0)));
    }

    private async Task<(Repository Repository, GitRepositorySyncService Service)> OpenAsync()
    {
        var executor = GitTestServices.CreateExecutor();
        var repository = await new GitRepositoryService(executor).OpenAsync(_local);
        return (repository, new GitRepositorySyncService(executor));
    }

    private static void ConfigureAuthor(string directory)
    {
        Git(directory, "config", "user.email", "test@example.invalid");
        Git(directory, "config", "user.name", "Test");
        Git(directory, "config", "commit.gpgsign", "false");
    }

    private static void Commit(string directory, string path, string content, string message)
    {
        File.WriteAllText(Path.Combine(directory, path), content);
        Git(directory, "add", path);
        Git(directory, "commit", "-m", message);
    }

    private static void Git(string directory, params string[] arguments) =>
        TestGitRunner.Run(directory, arguments);
    private static string GitOut(string directory, params string[] arguments) =>
        TestGitRunner.Run(directory, arguments);
    private static bool TryGit(string directory, params string[] arguments) =>
        TestGitRunner.TryRun(directory, arguments).Success;

    public void Dispose() => TestDirectory.Delete(_root);
}
