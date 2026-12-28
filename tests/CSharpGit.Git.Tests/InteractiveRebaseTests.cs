using CSharpGit.Domain;

namespace CSharpGit.Git.Tests;

public sealed class InteractiveRebaseTests : IDisposable, IClassFixture<RebaseHistoryFixture>
{
    private string _root;

    private readonly string _a;
    private readonly string _b;
    private readonly string _c;
    private readonly string _d;
    private readonly string _e;
    private int _nextFile;

    public InteractiveRebaseTests(RebaseHistoryFixture fixture)
    {
        _root = fixture.CreateCopy();
        _a = fixture.Commits[0];
        _b = fixture.Commits[1];
        _c = fixture.Commits[2];
        _d = fixture.Commits[3];
        _e = fixture.Commits[4];
        _nextFile = 5;
    }

    [Fact]
    public async Task ReadFromCommitBuildsPlanStartingWithSelectedCommit()
    {
        var (repository, service) = await CreateServicesAsync();

        var plan = await service.ReadInteractiveRebasePlanFromCommitAsync(repository, _c);

        Assert.Equal(_b, plan.Onto);
        Assert.Equal([_c, _d, _e], plan.Items.Select(item => item.Commit).ToArray());
        Assert.NotNull(plan.SourceSnapshot);
        Assert.Equal(_e, plan.SourceSnapshot.ExpectedHeadCommit);
        Assert.Equal("refs/heads/main", plan.SourceSnapshot.ExpectedHeadReference);
    }

    [Fact]
    public async Task ReadFromHeadBuildsSingleItemPlan()
    {
        var (repository, service) = await CreateServicesAsync();

        var plan = await service.ReadInteractiveRebasePlanFromCommitAsync(repository, _e);

        Assert.Equal(_d, plan.Onto);
        Assert.Single(plan.Items);
        Assert.Equal(_e, plan.Items[0].Commit);
    }

    [Fact]
    public async Task CommitOutsideCurrentHeadAncestryIsRejected()
    {
        Git("switch", "-c", "other", _b);
        var outside = Commit("Outside");
        Git("switch", "main");

        var (repository, service) = await CreateServicesAsync();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ReadInteractiveRebasePlanFromCommitAsync(repository, outside));

        Assert.Contains("not part of the current branch history", exception.Message);
        Assert.Equal(_e, GitOut("rev-parse", "HEAD"));
    }

    [Fact]
    public async Task DetachedHeadIsRejectedForHistoryEntryPoint()
    {
        Git("checkout", "--detach", _e);
        var (repository, service) = await CreateServicesAsync();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ReadInteractiveRebasePlanFromCommitAsync(repository, _c));

        Assert.Contains("requires a local branch", exception.Message);
    }

    [Fact]
    public async Task RootCommitIsRejected()
    {
        var (repository, service) = await CreateServicesAsync();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ReadInteractiveRebasePlanFromCommitAsync(repository, _a));

        Assert.Contains("root commit", exception.Message);
    }

    [Fact]
    public async Task SelectedMergeCommitIsRejected()
    {
        var merge = CreateMergeCommit();
        var (repository, service) = await CreateServicesAsync();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ReadInteractiveRebasePlanFromCommitAsync(repository, merge));

        Assert.Contains("linear history only", exception.Message);
    }

    [Fact]
    public async Task MergeBetweenSelectedCommitAndHeadIsRejected()
    {
        CreateMergeCommit();
        var (repository, service) = await CreateServicesAsync();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ReadInteractiveRebasePlanFromCommitAsync(repository, _e));

        Assert.Contains("selected range contains merge commits", exception.Message);
    }

    [Fact]
    public async Task MergeParentBelowSelectedRangeDoesNotBlockLinearPlan()
    {
        var merge = CreateMergeCommit();
        var selected = Commit("After merge C");
        var head = Commit("After merge D");
        var (repository, service) = await CreateServicesAsync();

        var plan = await service.ReadInteractiveRebasePlanFromCommitAsync(repository, selected);

        Assert.Equal(merge, plan.Onto);
        Assert.Equal([selected, head], plan.Items.Select(item => item.Commit).ToArray());
    }

    [Fact]
    public async Task GenericBuildPlanRejectsMergeRange()
    {
        CreateMergeCommit();
        var (repository, service) = await CreateServicesAsync();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ReadInteractiveRebasePlanAsync(repository, _d));

        Assert.Contains("selected range contains merge commits", exception.Message);
    }

    [Fact]
    public async Task StartRejectsChangedHead()
    {
        var (repository, service) = await CreateServicesAsync();
        var plan = await service.ReadInteractiveRebasePlanAsync(repository, _b);
        var changedHead = Commit("F");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.StartInteractiveRebaseAsync(repository, plan));

        Assert.Contains("Repository history changed", exception.Message);
        Assert.Equal(changedHead, GitOut("rev-parse", "HEAD"));
    }

    [Fact]
    public async Task StartRejectsDifferentBranchAtSameHead()
    {
        var (repository, service) = await CreateServicesAsync();
        var plan = await service.ReadInteractiveRebasePlanAsync(repository, _b);

        Git("branch", "other");
        Git("switch", "other");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.StartInteractiveRebaseAsync(repository, plan));

        Assert.Contains("Repository history changed", exception.Message);
        Assert.Equal(_e, GitOut("rev-parse", "HEAD"));
        Assert.Equal("refs/heads/other", GitOut("symbolic-ref", "HEAD"));
    }

    [Fact]
    public async Task StartRejectsAttachedToDetachedAtSameHead()
    {
        var (repository, service) = await CreateServicesAsync();
        var plan = await service.ReadInteractiveRebasePlanAsync(repository, _b);

        Git("checkout", "--detach", _e);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.StartInteractiveRebaseAsync(repository, plan));

        Assert.Contains("Repository history changed", exception.Message);
        Assert.Equal(_e, GitOut("rev-parse", "HEAD"));
    }

    [Fact]
    public async Task ReorderUsesExistingInteractiveRebaseEngine()
    {
        var (repository, service) = await CreateServicesAsync();
        var plan = await service.ReadInteractiveRebasePlanFromCommitAsync(repository, _c);
        var edited = plan with { Items = [plan.Items[1], plan.Items[0], plan.Items[2]] };

        var result = await service.StartInteractiveRebaseAsync(repository, edited);

        Assert.Equal(RebaseResultKind.Completed, result.Kind);
        Assert.Equal(["D", "C", "E"], SubjectsAfter(_b));
    }

    [Fact]
    public async Task DropUsesExistingInteractiveRebaseEngine()
    {
        var (repository, service) = await CreateServicesAsync();
        var plan = await service.ReadInteractiveRebasePlanFromCommitAsync(repository, _c);
        var items = plan.Items
            .Select(item => item.Commit == _c ? item with { Action = RebaseAction.Drop } : item)
            .ToList();

        var result = await service.StartInteractiveRebaseAsync(repository, plan with { Items = items });

        Assert.Equal(RebaseResultKind.Completed, result.Kind);
        Assert.Equal(["D", "E"], SubjectsAfter(_b));
    }

    [Fact]
    public async Task RewordUsesExistingInteractiveRebaseEngine()
    {
        var (repository, service) = await CreateServicesAsync();
        var plan = await service.ReadInteractiveRebasePlanFromCommitAsync(repository, _c);
        var items = plan.Items.ToList();
        items[0] = items[0] with { Action = RebaseAction.Reword, NewMessage = "C rewritten" };

        var result = await service.StartInteractiveRebaseAsync(repository, plan with { Items = items });

        Assert.Equal(RebaseResultKind.Completed, result.Kind);
        Assert.Equal(["C rewritten", "D", "E"], SubjectsAfter(_b));
    }

    [Theory]
    [InlineData(RebaseAction.Squash)]
    [InlineData(RebaseAction.Fixup)]
    public async Task SquashAndFixupUseExistingInteractiveRebaseEngine(RebaseAction action)
    {
        var (repository, service) = await CreateServicesAsync();
        var plan = await service.ReadInteractiveRebasePlanFromCommitAsync(repository, _c);
        var items = plan.Items.ToList();
        items[1] = items[1] with { Action = action };

        var result = await service.StartInteractiveRebaseAsync(repository, plan with { Items = items });

        Assert.Equal(RebaseResultKind.Completed, result.Kind);
        Assert.Equal(2, SubjectsAfter(_b).Length);
    }

    [Fact]
    public async Task ConflictUsesExistingRebaseOperationLifecycle()
    {
        Git("reset", "--hard", _b);
        var selected = CommitFile("Add shared", "shared.txt", "one\n");
        CommitFile("Modify shared", "shared.txt", "two\n");
        var tail = Commit("Tail");

        var (repository, service) = await CreateServicesAsync();
        var plan = await service.ReadInteractiveRebasePlanFromCommitAsync(repository, selected);
        var edited = plan with { Items = [plan.Items[1], plan.Items[0], plan.Items[2]] };

        var result = await service.StartInteractiveRebaseAsync(repository, edited);

        Assert.Equal(RebaseResultKind.Conflicts, result.Kind);
        Assert.Equal(RepositoryOperation.Rebase, GitOperationDetector.Detect(repository));

        await service.AbortRebaseAsync(repository);
        Assert.Equal(RepositoryOperation.None, GitOperationDetector.Detect(repository));
        Assert.Equal(tail, GitOut("rev-parse", "HEAD"));
    }

    [Fact]
    public async Task ManagedRebaseContinuesAfterRestartWithoutInvokingConfiguredEditor()
    {
        Git("branch", "outside");
        CommitFile("Local conflict", "commit-1.txt", "local\n");
        Git("switch", "outside");
        var target = CommitFile("Outside conflict", "commit-1.txt", "outside\n");
        Git("switch", "main");
        Git("config", "core.editor", "false");
        var (repository, service) = await CreateServicesAsync();
        var plan = await service.ReadInteractiveRebasePlanAsync(repository, target);
        var started = await service.StartInteractiveRebaseAsync(repository, plan);
        Assert.Equal(RebaseResultKind.Conflicts, started.Kind);
        Assert.Equal(GitRebaseSupport.ManagedMode, GitRebaseSupport.ReadMode(repository));

        File.WriteAllText(Path.Combine(_root, "commit-1.txt"), "resolved\n");
        Git("add", "commit-1.txt");
        var newService = GitTestServices.CreateInteractiveRebaseService(GitTestServices.CreateExecutor());
        var continued = await newService.ContinueRebaseAsync(repository);

        Assert.Equal(RebaseResultKind.Completed, continued.Kind);
        Assert.Equal("Local conflict", GitOut("log", "-1", "--format=%s"));
        Assert.Null(GitRebaseSupport.ReadMode(repository));
        Assert.False(Directory.Exists(GitRebaseSupport.DirectoryPath(repository)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExternalRebaseAfterAbortingInteractiveDoesNotInheritEditorMode(bool raw)
    {
        Git("reset", "--hard", _b);
        var selected = CommitFile("Add shared", "shared.txt", "one\n");
        CommitFile("Modify shared", "shared.txt", "two\n");
        var tail = Commit("Tail");
        var (repository, service) = await CreateServicesAsync();
        var plan = await service.ReadInteractiveRebasePlanFromCommitAsync(repository, selected);
        var start = raw
            ? await service.StartInteractiveRebaseTodoAsync(repository, new InteractiveRebaseTodo(plan.Onto,
                $"break\npick {plan.Items[0].Commit}\npick {plan.Items[1].Commit}\npick {tail}\n",
                plan.SourceSnapshot!))
            : await service.StartInteractiveRebaseAsync(repository, plan with { Items = [plan.Items[1], plan.Items[0], plan.Items[2]] });

        Assert.Equal(raw ? RebaseResultKind.Paused : RebaseResultKind.Conflicts, start.Kind);
        Assert.Equal(raw ? GitRebaseSupport.RawMode : GitRebaseSupport.ManagedMode, GitRebaseSupport.ReadMode(repository));
        Git("rebase", "--abort");
        Git("switch", "-c", "outside", _b);
        CommitFile("Outside change", "shared.txt", "outside\n");
        Git("switch", "main");
        Git("config", "core.editor", "false");
        Assert.False(RunGit(["rebase", "outside"]).Success);

        Assert.Null(GitRebaseSupport.ReadMode(repository));
        File.WriteAllText(Path.Combine(_root, "shared.txt"), "resolved\n");
        Git("add", "shared.txt");
        var newService = GitTestServices.CreateInteractiveRebaseService(GitTestServices.CreateExecutor());
        var continued = await newService.ContinueRebaseAsync(repository);
        Assert.Equal(RebaseResultKind.Failed, continued.Kind);
        Assert.Equal(RepositoryOperation.Rebase, GitOperationDetector.Detect(repository));
        await newService.AbortRebaseAsync(repository);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InteractiveRebaseTreatsRepositoryPathAsLiteralData(bool raw)
    {
        var renamed = _root + " literal $HOME %TEMP% ' quote é";
        Directory.Move(_root, renamed);
        _root = renamed;
        var (repository, service) = await CreateServicesAsync();
        var plan = await service.ReadInteractiveRebasePlanFromCommitAsync(repository, _c);
        var result = raw
            ? await service.StartInteractiveRebaseTodoAsync(repository, new InteractiveRebaseTodo(plan.Onto,
                $"pick {_d} D\npick {_c} C\npick {_e} E\n", plan.SourceSnapshot!))
            : await service.StartInteractiveRebaseAsync(repository, plan with
            {
                Items = [plan.Items[0] with { Action = RebaseAction.Reword, NewMessage = "C rewritten" }, plan.Items[1], plan.Items[2]]
            });

        Assert.Equal(RebaseResultKind.Completed, result.Kind);
        Assert.Equal(raw ? ["D", "C", "E"] : new[] { "C rewritten", "D", "E" }, SubjectsAfter(_b));
    }

    [Fact]
    public async Task DirtyWorkingTreeIsNotAutomaticallyStashedOrDiscarded()
    {
        var (repository, service) = await CreateServicesAsync();
        var plan = await service.ReadInteractiveRebasePlanFromCommitAsync(repository, _c);
        var path = Path.Combine(_root, "commit-1.txt");
        File.AppendAllText(path, "local change\n");

        var result = await service.StartInteractiveRebaseAsync(repository, plan);

        Assert.Equal(RebaseResultKind.Failed, result.Kind);
        Assert.Contains("local change", File.ReadAllText(path));
        Assert.Equal(string.Empty, GitOut("stash", "list", "--format=%H"));
    }

    [Fact]
    public async Task ReadRawTodoFromCommitUsesSelectedCommitAsOnto()
    {
        var (repository, service) = await CreateServicesAsync();

        var todo = await service.ReadInteractiveRebaseTodoFromCommitAsync(repository, _b);

        Assert.Equal(_b, todo.Onto);
        Assert.StartsWith(
            $"pick {_c} C{Environment.NewLine}" +
            $"pick {_d} D{Environment.NewLine}" +
            $"pick {_e} E{Environment.NewLine}" +
            Environment.NewLine +
            "# Commands:" +
            Environment.NewLine,
            todo.TodoText);
        Assert.DoesNotContain($"pick {_b} B", todo.TodoText);
        foreach (var command in new[]
                 {
                     "# p, pick <commit>",
                     "# r, reword <commit>",
                     "# e, edit <commit>",
                     "# s, squash <commit>",
                     "# f, fixup <commit>",
                     "# x, exec <command>",
                     "# b, break",
                     "# d, drop <commit>"
                 })
        {
            Assert.Contains(command, todo.TodoText);
        }
        Assert.EndsWith(
            $"# Lines beginning with # and empty lines are ignored.{Environment.NewLine}",
            todo.TodoText);
        Assert.Equal(_e, todo.SourceSnapshot.ExpectedHeadCommit);
        Assert.Equal("refs/heads/main", todo.SourceSnapshot.ExpectedHeadReference);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public async Task RawMiddleFixupCombinesWithPreviousCommitAndKeepsBranchAtRewrittenHead(string lineEnding)
    {
        var (repository, service) = await CreateServicesAsync();
        var todo = await service.ReadInteractiveRebaseTodoFromCommitAsync(repository, _b);
        var edited = todo with
        {
            TodoText =
                $"pick {_c} C{lineEnding}" +
                $"f {_d} D{lineEnding}" +
                $"pick {_e} E{lineEnding}"
        };

        var result = await service.StartInteractiveRebaseTodoAsync(repository, edited);

        Assert.Equal(RebaseResultKind.Completed, result.Kind);
        Assert.Equal(RepositoryOperation.None, GitOperationDetector.Detect(repository));
        Assert.Equal("refs/heads/main", GitOut("symbolic-ref", "HEAD"));
        Assert.Equal(_b, GitOut("rev-parse", "HEAD~2"));
        Assert.Equal(["C", "E"], SubjectsAfter(_b));

        var combinedCommit = GitOut("rev-parse", "HEAD~1");
        var combinedFiles = GitOut(
                "diff-tree",
                "--no-commit-id",
                "--name-only",
                "-r",
                combinedCommit)
            .Split(
                '\n',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Contains("commit-3.txt", combinedFiles);
        Assert.Contains("commit-4.txt", combinedFiles);
    }

    [Fact]
    public async Task RawTodoReorderIsInterpretedByGit()
    {
        var (repository, service) = await CreateServicesAsync();
        var todo = await service.ReadInteractiveRebaseTodoFromCommitAsync(repository, _b);
        var edited = todo with
        {
            TodoText =
                $"pick {_d} D{Environment.NewLine}" +
                $"pick {_c} C{Environment.NewLine}" +
                $"pick {_e} E{Environment.NewLine}"
        };

        var result = await service.StartInteractiveRebaseTodoAsync(repository, edited);

        Assert.Equal(RebaseResultKind.Completed, result.Kind);
        Assert.Equal(["D", "C", "E"], SubjectsAfter(_b));
    }

    [Fact]
    public async Task RawTodoDropIsInterpretedByGit()
    {
        var (repository, service) = await CreateServicesAsync();
        var todo = await service.ReadInteractiveRebaseTodoFromCommitAsync(repository, _b);
        var edited = todo with
        {
            TodoText =
                $"drop {_c} C{Environment.NewLine}" +
                $"pick {_d} D{Environment.NewLine}" +
                $"pick {_e} E{Environment.NewLine}"
        };

        var result = await service.StartInteractiveRebaseTodoAsync(repository, edited);

        Assert.Equal(RebaseResultKind.Completed, result.Kind);
        Assert.Equal(["D", "E"], SubjectsAfter(_b));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public async Task RawBreakReturnsPausedAndPreservesTodoText(string lineEnding)
    {
        var (repository, service) = await CreateServicesAsync();
        var todo = await service.ReadInteractiveRebaseTodoFromCommitAsync(repository, _b);
        var text =
            $"# custom comment{lineEnding}" +
            lineEnding +
            $"break{lineEnding}" +
            $"pick {_c} C{lineEnding}" +
            $"pick {_d} D{lineEnding}" +
            $"pick {_e} E{lineEnding}";

        var result = await service.StartInteractiveRebaseTodoAsync(
            repository,
            todo with { TodoText = text });

        Assert.Equal(RebaseResultKind.Paused, result.Kind);
        Assert.Equal(RepositoryOperation.Rebase, GitOperationDetector.Detect(repository));

        var supportDirectory = Path.Combine(repository.GitDirectory, "csharpgit-rebase");
        Assert.Equal(lineEnding == "\r" ? text.Replace('\r', '\n') : text, File.ReadAllText(Path.Combine(supportDirectory, "todo")));
        Assert.Equal(GitRebaseSupport.RawMode, GitRebaseSupport.ReadMode(repository));
        Assert.False(File.Exists(Path.Combine(supportDirectory, "mode")));

        await service.AbortRebaseAsync(repository);
        Assert.False(Directory.Exists(supportDirectory));
    }

    [Fact]
    public async Task RawEditReturnsPaused()
    {
        var (repository, service) = await CreateServicesAsync();
        var todo = await service.ReadInteractiveRebaseTodoFromCommitAsync(repository, _b);

        var result = await service.StartInteractiveRebaseTodoAsync(
            repository,
            todo with
            {
                TodoText =
                    $"edit {_c} C{Environment.NewLine}" +
                    $"pick {_d} D{Environment.NewLine}" +
                    $"pick {_e} E{Environment.NewLine}"
            });

        Assert.Equal(RebaseResultKind.Paused, result.Kind);
        Assert.Equal(RepositoryOperation.Rebase, GitOperationDetector.Detect(repository));

        await service.AbortRebaseAsync(repository);
    }

    [Fact]
    public async Task RawFailedExecReturnsFailed()
    {
        var (repository, service) = await CreateServicesAsync();
        var todo = await service.ReadInteractiveRebaseTodoFromCommitAsync(repository, _b);

        var result = await service.StartInteractiveRebaseTodoAsync(
            repository,
            todo with
            {
                TodoText =
                    $"pick {_c} C{Environment.NewLine}" +
                    $"exec git rev-parse --verify refs/heads/definitely-missing-csharpgit-test{Environment.NewLine}" +
                    $"pick {_d} D{Environment.NewLine}" +
                    $"pick {_e} E{Environment.NewLine}"
            });

        Assert.Equal(RebaseResultKind.Failed, result.Kind);
        Assert.Contains("command failed", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("definitely-missing-csharpgit-test", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Continue, or Abort", result.Message, StringComparison.Ordinal);
        Assert.Equal(RepositoryOperation.Rebase, GitOperationDetector.Detect(repository));

        await service.AbortRebaseAsync(repository);
    }

    [Fact]
    public async Task RawInvalidCommandIsDelegatedToGit()
    {
        var (repository, service) = await CreateServicesAsync();
        var todo = await service.ReadInteractiveRebaseTodoFromCommitAsync(repository, _b);

        var result = await service.StartInteractiveRebaseTodoAsync(
            repository,
            todo with
            {
                TodoText =
                    $"foobar {_c} C{Environment.NewLine}" +
                    $"pick {_d} D{Environment.NewLine}" +
                    $"pick {_e} E{Environment.NewLine}"
            });

        Assert.Equal(RebaseResultKind.Failed, result.Kind);
        Assert.Contains("invalid", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(RepositoryOperation.Rebase, GitOperationDetector.Detect(repository));

        await service.AbortRebaseAsync(repository);
    }

    [Fact]
    public async Task RawContinueUsesConfiguredGitEditor()
    {
        ConfigureCommitMessageEditor();

        var (repository, service) = await CreateServicesAsync();
        var todo = await service.ReadInteractiveRebaseTodoFromCommitAsync(repository, _b);
        var start = await service.StartInteractiveRebaseTodoAsync(
            repository,
            todo with
            {
                TodoText =
                    $"break{Environment.NewLine}" +
                    $"reword {_c} C{Environment.NewLine}" +
                    $"pick {_d} D{Environment.NewLine}" +
                    $"pick {_e} E{Environment.NewLine}"
            });

        Assert.Equal(RebaseResultKind.Paused, start.Kind);

        var continued = await service.ContinueRebaseAsync(repository);

        Assert.Equal(RebaseResultKind.Completed, continued.Kind);
        Assert.Equal(["C raw edited", "D", "E"], SubjectsAfter(_b));
    }

    [Fact]
    public async Task RawStartRejectsDifferentBranchAtSameHead()
    {
        var (repository, service) = await CreateServicesAsync();
        var todo = await service.ReadInteractiveRebaseTodoAsync(repository, _b);

        Git("branch", "other");
        Git("switch", "other");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.StartInteractiveRebaseTodoAsync(repository, todo));

        Assert.Contains("Repository history changed", exception.Message);
        Assert.Equal(_e, GitOut("rev-parse", "HEAD"));
    }

    private string CreateMergeCommit()
    {
        Git("switch", "-c", "side", _e);
        Commit("Side");
        Git("switch", "main");
        Commit("Main after E");
        Git("merge", "--no-ff", "side", "-m", "Merge side");
        return GitOut("rev-parse", "HEAD");
    }

    private void ConfigureCommitMessageEditor()
    {
        var path = Path.Combine(
            _root,
            OperatingSystem.IsWindows()
                ? "test-editor.cmd"
                : "test-editor.sh");

        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(
                path,
                $"@echo off{Environment.NewLine}>\"%~1\" echo C raw edited{Environment.NewLine}exit /b 0{Environment.NewLine}");
        }
        else
        {
            File.WriteAllText(
                path,
                $"#!/bin/sh{Environment.NewLine}printf '%s\\n' 'C raw edited' > \"$1\"{Environment.NewLine}");
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead
                | UnixFileMode.UserWrite
                | UnixFileMode.UserExecute);
        }

        Git(
            "config",
            "core.editor",
            $"\"{path.Replace('\\', '/')}\"");
    }

    private string Commit(string subject) =>
        CommitFile(subject, $"commit-{++_nextFile}.txt", $"{subject}\n");

    private string CommitFile(string subject, string fileName, string content)
    {
        File.WriteAllText(Path.Combine(_root, fileName), content);
        Git("add", fileName);
        Git("commit", "-m", subject);
        return GitOut("rev-parse", "HEAD");
    }

    private string[] SubjectsAfter(string commit) =>
        GitOut("log", "--reverse", "--format=%s", $"{commit}..HEAD")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private async Task<(Repository Repository, GitInteractiveRebaseService Service)> CreateServicesAsync()
    {
        var executor = GitTestServices.CreateExecutor();
        var repository = await new GitRepositoryService(executor).OpenAsync(_root);
        return (repository, GitTestServices.CreateInteractiveRebaseService(executor));
    }

    private void Git(params string[] arguments)
    {
        var result = RunGit(arguments);
        Assert.True(result.Success, $"git {string.Join(' ', arguments)} failed: {result.Error}");
    }

    private string GitOut(params string[] arguments)
    {
        var result = RunGit(arguments);
        Assert.True(result.Success, $"git {string.Join(' ', arguments)} failed: {result.Error}");
        return result.Output.Trim();
    }

    private (bool Success, string Output, string Error) RunGit(IReadOnlyList<string> arguments) =>
        TestGitRunner.TryRun(_root, arguments.ToArray());

    public void Dispose() => TestDirectory.Delete(_root);
}
