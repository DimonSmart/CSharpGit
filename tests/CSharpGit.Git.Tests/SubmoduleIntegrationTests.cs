using System.Diagnostics;
using CSharpGit.Application;
using CSharpGit.Application.Abstractions;
using CSharpGit.Domain;

namespace CSharpGit.Git.Tests;

[CollectionDefinition("SubmoduleIntegration", DisableParallelization = true)]
public sealed class SubmoduleIntegrationCollection;

[Collection("SubmoduleIntegration")]
public sealed class SubmoduleIntegrationTests : IDisposable
{
    private const string ModulePath = "Shared Library α";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"csharpgit-submodule-{Guid.NewGuid():N}");
    private readonly string? _previousProtocol;

    public SubmoduleIntegrationTests()
    {
        // Test-process-only permission for local remotes. Production Git settings are untouched.
        _previousProtocol = Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL");
        Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL", "file");
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public async Task RepositoryWithoutSubmodulesReturnsEmptyList()
    {
        var repository = Init("ordinary");
        Assert.Empty(await Service().ReadAsync(await OpenAsync(repository)));
    }

    [Fact]
    public async Task DiscoveryIncludesCleanAndUninitializedGitlinksWithUrlAndRecordedCommit()
    {
        var (parent, child) = CreatePair();
        var clone = Clone(parent, "not-initialized");
        var information = Assert.Single(await Service().ReadAsync(await OpenAsync(clone)));

        Assert.Equal(ModulePath, information.Path);
        Assert.False(information.IsInitialized);
        Assert.Null(information.CurrentCommit);
        Assert.Equal(Head(child), information.RecordedCommit);
        Assert.Equal(child, information.Url);
        Assert.False(information.HasLocalChanges);
    }

    [Fact]
    public async Task InitializeRetrievesRecordedCommitAndAllowsDetachedHead()
    {
        var (parent, child) = CreatePair();
        var clone = Clone(parent, "initializing");
        var repository = await OpenAsync(clone);
        await Service().InitializeAsync(repository, ModulePath);

        var info = Assert.Single(await Service().ReadAsync(repository));
        Assert.True(info.IsInitialized);
        Assert.Equal(Head(child), info.CurrentCommit);
        Assert.Null(info.Branch);
        Assert.True(info.CanOpen);
        Assert.True(File.Exists(Path.Combine(clone, ModulePath, "lib.txt")));
        Assert.EndsWith(ModulePath, (await OpenAsync(Path.Combine(clone, ModulePath))).RepositoryRoot, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DifferentSubmoduleCommitCanBeStagedAndUnstagedWithoutTouchingChild()
    {
        var (parent, _) = CreatePair();
        var clone = Clone(parent, "stage");
        var repository = await OpenAsync(clone);
        var service = Service();
        await service.InitializeAsync(repository, ModulePath);
        var childPath = Path.Combine(clone, ModulePath);
        var extra = AppendChildCommit(childPath, "new commit");
        var status = await GitTestServices.CreateRepositoryStateService().ReadAsync(repository);
        var change = Assert.Single(status.Changes, candidate => candidate.Path == ModulePath);

        Assert.True(change.IsSubmodule);
        Assert.True(change.SubmoduleCommitChanged);
        Assert.True(change.CanStageGitlink);
        var workingTree = GitTestServices.CreateWorkingTreeService();
        await workingTree.StageFileAsync(repository, change);
        Assert.Equal(extra, RunGit(clone, "rev-parse", ":" + ModulePath).Trim());
        Assert.Equal(extra, RunGit(clone, "rev-parse", ":" + ModulePath).Trim());

        var staged = await GitTestServices.CreateRepositoryStateService().ReadAsync(repository);
        await workingTree.UnstageFileAsync(repository, Assert.Single(staged.Changes, item => item.Path == ModulePath));
        Assert.Equal(Head(parent), Head(clone));
        Assert.Equal(extra, Head(childPath));
        Assert.Equal(Head(Path.Combine(parent, ModulePath)), RunGit(clone, "rev-parse", ":" + ModulePath).Trim());
    }

    [Fact]
    public async Task DirtyOnlySubmoduleCannotBeStagedOrDiscardedFromParent()
    {
        var (parent, _) = CreatePair();
        var clone = Clone(parent, "dirty");
        var repository = await OpenAsync(clone);
        await Service().InitializeAsync(repository, ModulePath);
        var child = Path.Combine(clone, ModulePath);
        var tracked = Path.Combine(child, "lib.txt");
        await File.AppendAllTextAsync(tracked, "uncommitted\n");
        var untracked = Path.Combine(child, "untracked.tmp");
        await File.WriteAllTextAsync(untracked, "private\n");
        var status = await GitTestServices.CreateRepositoryStateService().ReadAsync(repository);
        var change = Assert.Single(status.Changes, candidate => candidate.Path == ModulePath);

        Assert.True(change.IsSubmodule);
        Assert.False(change.SubmoduleCommitChanged);
        Assert.True(change.SubmoduleModifiedContent);
        Assert.True(change.SubmoduleUntrackedContent);
        Assert.False(change.CanStageGitlink);
        Assert.False(WorkingTreeDiscard.IsEligible(change));
        Assert.Null(WorkingTreeDiscard.CreateSelected([change]));
        Assert.Null(WorkingTreeDiscard.CreateAll([change]));
        var worktree = GitTestServices.CreateWorkingTreeService();
        await Assert.ThrowsAsync<InvalidOperationException>(() => worktree.StageFileAsync(repository, change));
        await Assert.ThrowsAsync<InvalidOperationException>(() => worktree.DiscardFileAsync(repository, change));
        await Assert.ThrowsAsync<InvalidOperationException>(() => worktree.DiscardTrackedFilesAsync(repository, [change]));
        Assert.Equal("private\n", await File.ReadAllTextAsync(untracked));
        Assert.Contains("uncommitted", await File.ReadAllTextAsync(tracked));
    }

    [Fact]
    public async Task UpdateRefusesDirtyContentAndKeepsItIntact()
    {
        var (parent, _) = CreatePair();
        var clone = Clone(parent, "refuse-dirty");
        var repository = await OpenAsync(clone);
        var service = Service();
        await service.InitializeAsync(repository, ModulePath);
        var child = Path.Combine(clone, ModulePath);
        var extra = AppendChildCommit(child, "later");
        var file = Path.Combine(child, "lib.txt");
        await File.AppendAllTextAsync(file, "keep-me\n");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UpdateAsync(repository, ModulePath));
        Assert.Contains("commit or stash", error.Message);
        Assert.Equal(extra, Head(child));
        Assert.Contains("keep-me", await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task UpdateReturnsCleanCheckoutToRecordedParentCommit()
    {
        var (parent, source) = CreatePair();
        var clone = Clone(parent, "update");
        var repository = await OpenAsync(clone);
        var service = Service();
        await service.InitializeAsync(repository, ModulePath);
        var child = Path.Combine(clone, ModulePath);
        AppendChildCommit(child, "later");
        RunGit(child, "branch", "preserve-local");

        await service.UpdateAsync(repository, ModulePath);

        var info = Assert.Single(await service.ReadAsync(repository));
        Assert.Equal(Head(source), info.CurrentCommit);
        Assert.False(info.HasCommitChange);
        Assert.Equal("original\n", await File.ReadAllTextAsync(Path.Combine(child, "lib.txt")));
    }

    [Fact]
    public async Task DetachedLocalCommitIsProtected()
    {
        var (parent, _) = CreatePair();
        var clone = Clone(parent, "detached-protection");
        var repository = await OpenAsync(clone);
        var service = Service();
        await service.InitializeAsync(repository, ModulePath);
        var child = Path.Combine(clone, ModulePath);
        var commit = AppendChildCommit(child, "local");
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateAsync(repository, ModulePath));
        Assert.Equal(commit, Head(child));
    }

    [Fact]
    public async Task BatchDiscoveryPreservesDistinctPathsAndCombinedStates()
    {
        var (parent, source) = CreatePair();
        var repository = await OpenAsync(parent);
        var service = Service();
        await service.AddAsync(repository, source, "deps/second module", "main");
        var second = Path.Combine(parent, "deps", "second module");
        AppendChildCommit(second, "local");
        await File.AppendAllTextAsync(Path.Combine(second, "lib.txt"), "modified");
        await File.WriteAllTextAsync(Path.Combine(second, "untracked.txt"), "keep");
        var modules = await service.ReadAsync(repository);
        Assert.Equal(2, modules.Count);
        var info = Assert.Single(modules, item => item.Path == "deps/second module");
        Assert.True(info.HasCommitChange);
        Assert.True(info.ModifiedContent);
        Assert.True(info.UntrackedContent);
        Assert.Null(info.ParentHeadCommit);
        Assert.Equal("main", info.Branch);
        Assert.Contains("Different commit", info.StatusText);
        Assert.Contains("Modified", info.StatusText);
        Assert.Contains("Untracked", info.StatusText);
        Assert.Equal("Up to date", Assert.Single(modules, item => item.Path == ModulePath).StatusText);
    }

    [Fact]
    public async Task RemoteBatchRetainsPartialResultsAndDoesNotAdvanceDirtyModule()
    {
        var (parent, source) = CreatePair();
        var repository = await OpenAsync(parent);
        var service = Service();
        await service.AddAsync(repository, source, "second", "main");
        await File.WriteAllTextAsync(Path.Combine(parent, ModulePath, "private.txt"), "keep");
        var next = AppendChildCommit(source, "remote advance");
        var results = await service.UpdateFromRemoteAsync(repository, new[] { ModulePath, "second" });
        Assert.Equal(SubmoduleUpdateOutcome.Failed, results[0].Outcome);
        Assert.Equal(SubmoduleUpdateOutcome.Updated, results[1].Outcome);
        Assert.Equal(next, Head(Path.Combine(parent, "second")));
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(parent, ModulePath, "private.txt")));
    }

    [Fact]
    public async Task LifecycleRefusesUnsafePathsAndDirtyRemoval()
    {
        var (parent, source) = CreatePair();
        var repository = await OpenAsync(parent);
        var service = Service();
        await Assert.ThrowsAsync<ArgumentException>(() => service.AddAsync(repository, source, "../outside"));
        await File.WriteAllTextAsync(Path.Combine(parent, ModulePath, "private.txt"), "keep");
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RemoveAsync(repository, ModulePath));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeinitializeAsync(repository, ModulePath));
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(parent, ModulePath, "private.txt")));
    }

    [Fact]
    public async Task PullUpdatesRecordedCommitAndReportsSeparateFailureForDirtySubmodule()
    {
        var (parent, source) = CreatePair();
        var clone = Clone(parent, "pull-submodules");
        var repository = await OpenAsync(clone);
        var modules = Service();
        await modules.InitializeAsync(repository, ModulePath);
        var sync = GitTestServices.CreateRepositorySyncService();

        var next = AppendChildCommit(source, "remote advance");
        RunGit(parent, "submodule", "update", "--remote", "--checkout", "--", ModulePath);
        RunGit(parent, "commit", "-am", "Advance recorded commit");
        var pulled = await sync.PullAsync(repository, new PullOptions(PullStrategy.FastForwardOnly, UpdateSubmodules: true));
        Assert.Equal(PullOutcome.Completed, pulled.Outcome);
        Assert.Null(pulled.SubmoduleUpdateError);
        Assert.Equal(next, Head(Path.Combine(clone, ModulePath)));

        await File.WriteAllTextAsync(Path.Combine(clone, ModulePath, "private.txt"), "keep");
        AppendChildCommit(source, "second advance");
        RunGit(parent, "submodule", "update", "--remote", "--checkout", "--", ModulePath);
        RunGit(parent, "commit", "-am", "Advance again");
        var partial = await sync.PullAsync(repository, new PullOptions(PullStrategy.FastForwardOnly, UpdateSubmodules: true));
        Assert.Equal(PullOutcome.Completed, partial.Outcome);
        Assert.NotNull(partial.SubmoduleUpdateError);
        Assert.Equal(Head(parent), Head(clone));
        Assert.Equal(next, Head(Path.Combine(clone, ModulePath)));
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(clone, ModulePath, "private.txt")));
    }

    [Fact]
    public async Task PushCheckRejectsUnpublishedGitlinkAndOnDemandPublishesIt()
    {
        var source = Init("push-child-source");
        var childRemote = Path.Combine(_root, "push-child-remote");
        RunGit(_root, "clone", "--bare", source, childRemote);
        var parent = Init("push-parent");
        var repository = await OpenAsync(parent);
        await Service().AddAsync(repository, childRemote, ModulePath, "main");
        RunGit(parent, "commit", "-am", "Add module");
        var parentRemote = Path.Combine(_root, "push-parent-remote");
        RunGit(_root, "clone", "--bare", parent, parentRemote);
        RunGit(parent, "remote", "add", "origin", parentRemote);
        RunGit(parent, "push", "-u", "origin", "main");

        var previousParent = Head(parentRemote);
        var previousChild = Head(childRemote);
        var commit = AppendChildCommit(Path.Combine(parent, ModulePath), "unpublished commit");
        RunGit(parent, "commit", "-am", "Record unpublished commit");
        var sync = GitTestServices.CreateRepositorySyncService();
        await Assert.ThrowsAsync<CSharpGit.Application.Exceptions.PushRejectedException>(() =>
            sync.PushAsync(repository, new PushOptions(Submodules: SubmodulePushPolicy.Check)));
        Assert.Equal(previousParent, Head(parentRemote));
        Assert.Equal(previousChild, Head(childRemote));

        await sync.PushAsync(repository, new PushOptions(Submodules: SubmodulePushPolicy.OnDemand));
        Assert.Equal(Head(parent), Head(parentRemote));
        Assert.Equal(commit, Head(childRemote));
    }

    [Fact]
    public async Task RemoteUpdateKeepsNestedDependencyAtRecordedCommit()
    {
        var nestedSource = Init("nested-source");
        var childSource = Init("nested-child");
        RunGit(childSource, "submodule", "add", "--", nestedSource, "nested");
        RunGit(childSource, "commit", "-am", "Add nested");
        var parent = Init("nested-parent");
        var repository = await OpenAsync(parent);
        var service = Service();
        await service.AddAsync(repository, childSource, ModulePath);
        RunGit(parent, "commit", "-am", "Add child");
        await service.UpdateAllAsync(repository);

        var recordedNested = AppendChildCommit(nestedSource, "recorded");
        RunGit(childSource, "submodule", "update", "--remote", "--checkout", "--", "nested");
        RunGit(childSource, "commit", "-am", "Record nested update");
        var latestNested = AppendChildCommit(nestedSource, "not recorded");
        await service.UpdateFromRemoteAsync(repository, ModulePath);

        var child = Path.Combine(parent, ModulePath);
        Assert.Equal(Head(childSource), Head(child));
        Assert.Equal(recordedNested, Head(Path.Combine(child, "nested")));
        Assert.NotEqual(latestNested, Head(Path.Combine(child, "nested")));
    }

    [Fact]
    public async Task AddConfigureRemoteUpdateAndRemove()
    {
        var source = Init("lifecycle-source");
        var parent = Init("lifecycle-parent");
        var repository = await OpenAsync(parent);
        var service = Service();
        await service.AddAsync(repository, source, ModulePath, "main");
        var info = Assert.Single(await service.ReadAsync(repository));
        Assert.Equal("main", info.TrackingBranch);
        Assert.Equal(source, info.Url);
        Assert.Null(info.ParentHeadCommit);
        RunGit(parent, "commit", "-am", "Register");
        await service.ConfigureAsync(repository, ModulePath, source, null);
        Assert.Null(Assert.Single(await service.ReadAsync(repository)).TrackingBranch);
        var next = AppendChildCommit(source, "remote advance");
        await service.UpdateFromRemoteAsync(repository, ModulePath);
        Assert.Equal(next, Head(Path.Combine(parent, ModulePath)));
        Assert.NotEqual(next, RunGit(parent, "rev-parse", ":" + ModulePath).Trim());
        RunGit(parent, "add", "--", ModulePath, ".gitmodules");
        RunGit(parent, "commit", "-m", "Record update");
        await service.DeinitializeAsync(repository, ModulePath);
        Assert.False(Assert.Single(await service.ReadAsync(repository)).IsInitialized);
        await service.InitializeAllAsync(repository);
        Assert.True(Assert.Single(await service.ReadAsync(repository)).IsInitialized);
        await service.RemoveAsync(repository, ModulePath);
        Assert.Empty(await service.ReadAsync(repository));
    }

    [Fact]
    public async Task ParentDiscardAllLeavesSubmoduleDirtyFilesUntouched()
    {
        var (parent, _) = CreatePair();
        var clone = Clone(parent, "discard-all");
        var repository = await OpenAsync(clone);
        await Service().InitializeAsync(repository, ModulePath);
        var child = Path.Combine(clone, ModulePath);
        var privateFile = Path.Combine(child, "private.txt");
        await File.WriteAllTextAsync(privateFile, "retained");
        await File.WriteAllTextAsync(Path.Combine(clone, "ordinary.tmp"), "delete-me");
        var status = await GitTestServices.CreateRepositoryStateService().ReadAsync(repository);
        var request = WorkingTreeDiscard.CreateAll(status.Changes);
        Assert.NotNull(request);
        Assert.DoesNotContain(request.Changes, c => c.Path == ModulePath);

        await WorkingTreeDiscard.ExecuteAsync(repository, request,
            (batch, token) => GitTestServices.CreateWorkingTreeService().DiscardTrackedFilesAsync(repository, batch, token),
            (change, token) => GitTestServices.CreateWorkingTreeService().DiscardFileAsync(repository, change, token));
        Assert.True(File.Exists(privateFile));
        Assert.Equal("retained", await File.ReadAllTextAsync(privateFile));
    }

    [Fact]
    public async Task RefreshReadsExternalSubmoduleCommitAndInternalEdits()
    {
        var (parent, _) = CreatePair();
        var clone = Clone(parent, "external");
        var repository = await OpenAsync(clone);
        var modules = Service();
        await modules.InitializeAsync(repository, ModulePath);
        var before = Assert.Single(await modules.ReadAsync(repository));
        Assert.False(before.HasCommitChange);
        var child = Path.Combine(clone, ModulePath);
        AppendChildCommit(child, "changed externally");
        await File.AppendAllTextAsync(Path.Combine(child, "lib.txt"), "external edit\n");

        var after = Assert.Single(await modules.ReadAsync(repository));
        Assert.True(after.HasCommitChange);
        Assert.True(after.ModifiedContent);
        var state = await GitTestServices.CreateRepositoryStateService().ReadAsync(repository);
        Assert.Contains(state.Changes, c => c.IsSubmodule && c.SubmoduleCommitChanged && c.SubmoduleModifiedContent);
    }

    [Fact]
    public async Task RecursiveCloneInitializesSubmoduleOnlyWhenOptedIn()
    {
        var (parent, child) = CreatePair();
        var service = GitTestServices.CreateRepositoryCloneService();
        var ordinary = Path.Combine(_root, "ordinary-clone");
        var recursive = Path.Combine(_root, "recursive-clone");

        await service.CloneAsync(parent, ordinary);
        await service.CloneWithSubmodulesAsync(parent, recursive, true);

        Assert.False(Assert.Single(await Service().ReadAsync(await OpenAsync(ordinary))).IsInitialized);
        var initialized = Assert.Single(await Service().ReadAsync(await OpenAsync(recursive)));
        Assert.True(initialized.IsInitialized);
        Assert.Equal(Head(child), initialized.CurrentCommit);
    }

    [Fact]
    public async Task InvalidRemoteProducesGitDiagnosticWithoutDeletingClone()
    {
        var (parent, _) = CreatePair();
        var clone = Clone(parent, "missing-remote");
        var missing = Path.Combine(_root, "remote-that-does-not-exist");
        RunGit(clone, "config", "-f", ".gitmodules", $"submodule.{ModulePath}.url", missing);
        var repository = await OpenAsync(clone);
        var service = Service();
        await Assert.ThrowsAnyAsync<Exception>(() => service.InitializeAsync(repository, ModulePath));
        Assert.True(Directory.Exists(clone));
        Assert.False(Assert.Single(await service.ReadAsync(repository)).IsInitialized);
    }

    [Fact]
    public async Task HistoricalSnapshotKeepsRecordedGitlinkHashAfterExternalCheckoutChange()
    {
        var (parent, source) = CreatePair();
        var clone = Clone(parent, "historical");
        var repository = await OpenAsync(clone);
        await Service().InitializeAsync(repository, ModulePath);
        var initial = Head(source);
        var changed = AppendChildCommit(Path.Combine(clone, ModulePath), "new");

        var snapshot = await GitTestServices.CreateRepositorySnapshotService().ReadTreeAsync(repository, Head(clone));
        var gitlink = Assert.Single(snapshot, entry => entry.Kind == RepositorySnapshotEntryKind.Submodule);

        Assert.Equal(initial, gitlink.ObjectId);
        Assert.NotEqual(changed, gitlink.ObjectId);
        Assert.Equal(changed, Assert.Single(await Service().ReadAsync(repository)).CurrentCommit);
    }

    [Fact]
    public async Task ParentHistoryRendersGitlinkChangeAsOldAndNewCommitHashes()
    {
        var (parent, source) = CreatePair();
        var clone = Clone(parent, "historical-diff");
        var repository = await OpenAsync(clone);
        await Service().InitializeAsync(repository, ModulePath);
        var oldHash = Head(source);
        var child = Path.Combine(clone, ModulePath);
        var newHash = AppendChildCommit(child, "parent-gitlink");
        RunGit(clone, "config", "user.email", "submodule-tests@example.invalid");
        RunGit(clone, "config", "user.name", "Submodule Integration Tests");
        RunGit(clone, "add", "--", ModulePath);
        RunGit(clone, "commit", "-m", "Advance gitlink");

        var commit = Head(clone);
        var previous = RunGit(clone, "rev-parse", "HEAD^").Trim();
        var history = GitTestServices.CreateHistoryService();
        var details = await history.ReadCommitAsync(repository, commit);
        var entry = Assert.Single(details.Files, file => file.Path == ModulePath);
        Assert.True(entry.IsSubmodule);
        Assert.Equal(oldHash, entry.PreviousSubmoduleCommit);
        Assert.Equal(newHash, entry.NewSubmoduleCommit);

        var diff = await history.ReadDiffAsync(repository, commit, previous, entry);
        Assert.False(diff.IsBinary);
        Assert.Contains(diff.Lines, line =>
            line.Text.Contains(oldHash[..12], StringComparison.Ordinal)
            && line.Text.Contains(newHash[..12], StringComparison.Ordinal));
    }

    [Fact]
    public async Task RecursiveUpdateInitializesNestedSubmodules()
    {
        var nested = Init("nested");
        var source = Init("container");
        RunGit(source, "-c", "protocol.file.allow=always", "submodule", "add", "--", nested, "nested component");
        RunGit(source, "commit", "-am", "Add nested");
        var parent = Init("nested-parent");
        RunGit(parent, "-c", "protocol.file.allow=always", "submodule", "add", "--", source, ModulePath);
        RunGit(parent, "commit", "-am", "Add outer");
        var clone = Clone(parent, "nested-clone");
        var repository = await OpenAsync(clone);

        await Service().UpdateAllAsync(repository);

        Assert.True(File.Exists(Path.Combine(clone, ModulePath, "nested component", "lib.txt")));
        Assert.True(Assert.Single(await Service().ReadAsync(repository)).IsInitialized);
    }

    private GitSubmoduleService Service() =>
        new(new GitRepositoryCommandRunner(GitTestServices.CreateExecutor()));

    private Task<Repository> OpenAsync(string path) => GitTestServices.CreateRepositoryService().OpenAsync(path);

    private (string Parent, string Source) CreatePair()
    {
        var source = Init("source");
        var parent = Init("parent");
        RunGit(parent, "-c", "protocol.file.allow=always", "submodule", "add", "--", source, ModulePath);
        RunGit(parent, "commit", "-am", "Add submodule");
        return (parent, source);
    }

    private string Init(string name)
    {
        var directory = Path.Combine(_root, name);
        Directory.CreateDirectory(directory);
        RunGit(directory, "init", "-b", "main");
        RunGit(directory, "config", "user.email", "submodule-tests@example.invalid");
        RunGit(directory, "config", "user.name", "Submodule Integration Tests");
        File.WriteAllText(Path.Combine(directory, "lib.txt"), "original\n");
        RunGit(directory, "add", "lib.txt");
        RunGit(directory, "commit", "-m", "Initial");
        return directory;
    }

    private string Clone(string parent, string name)
    {
        var directory = Path.Combine(_root, name);
        RunGit(_root, "clone", "--", parent, directory);
        return directory;
    }

    private static string AppendChildCommit(string child, string description)
    {
        RunGit(child, "config", "user.email", "submodule-tests@example.invalid");
        RunGit(child, "config", "user.name", "Submodule Integration Tests");
        File.AppendAllText(Path.Combine(child, "lib.txt"), description + "\n");
        RunGit(child, "add", "lib.txt");
        RunGit(child, "commit", "-m", description);
        return Head(child);
    }

    private static string Head(string path) => RunGit(path, "rev-parse", "HEAD").Trim();

    private static string RunGit(string directory, params string[] args)
    {
        using var process = new Process();
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        info.Environment["GIT_ALLOW_PROTOCOL"] = "file";
        foreach (var arg in args) info.ArgumentList.Add(arg);
        process.StartInfo = info;
        if (!process.Start()) throw new InvalidOperationException("Git did not start.");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Git {string.Join(" ", args)} failed: {stderr}");
        return stdout;
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL", _previousProtocol);
        TestDirectory.Delete(_root);
    }
}
