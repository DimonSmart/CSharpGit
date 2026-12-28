using System.Text;
using System.Text.RegularExpressions;
using CSharpGit.Application.Abstractions;
using CSharpGit.Application.Exceptions;
using CSharpGit.Domain;

namespace CSharpGit.Git;

internal sealed class GitInteractiveRebaseService : IInteractiveRebaseService
{

    private readonly GitRepositoryCommandRunner _runner;
    private readonly GitRepositoryStateService _stateService;

    internal GitInteractiveRebaseService(
        GitRepositoryCommandRunner runner,
        GitRepositoryStateService stateService)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _stateService = stateService ?? throw new ArgumentNullException(nameof(stateService));
    }

    public async Task<InteractiveRebasePlan> ReadInteractiveRebasePlanAsync(
        Repository repository,
        string onto,
        CancellationToken cancellationToken = default)
    {
        GitRefValidator.Validate(onto, nameof(onto));

        var sourceSnapshot = await ReadRebaseSourceSnapshotAsync(
            repository,
            requireAttachedLocalBranch: false,
            cancellationToken);
        var resolvedOnto = await ResolveCommitAsync(
            repository,
            onto,
            cancellationToken);
        var plan = await BuildInteractiveRebasePlanAsync(
            repository,
            resolvedOnto,
            sourceSnapshot,
            cancellationToken);

        await EnsureRebaseSourceUnchangedAsync(
            repository,
            sourceSnapshot,
            cancellationToken);
        return plan;
    }

    public async Task<InteractiveRebasePlan> ReadInteractiveRebasePlanFromCommitAsync(
        Repository repository,
        string firstCommit,
        CancellationToken cancellationToken = default)
    {
        GitRefValidator.ValidateObjectId(firstCommit, nameof(firstCommit));

        var resolvedFirstCommit = await ResolveCommitAsync(
            repository,
            firstCommit,
            cancellationToken);
        var sourceSnapshot = await ReadRebaseSourceSnapshotAsync(
            repository,
            requireAttachedLocalBranch: true,
            cancellationToken);

        await EnsureCommitIsInCurrentHeadHistoryAsync(
            repository,
            resolvedFirstCommit,
            sourceSnapshot.ExpectedHeadCommit,
            cancellationToken);

        var parentOutput = await _runner.RunAsync(
            repository.WorkingDirectory,
            cancellationToken,
            false,
            "show",
            "-s",
            "--format=%P",
            resolvedFirstCommit);
        var parents = parentOutput.Split(
            ' ',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (parents.Length == 0)
            throw new InvalidOperationException(
                "Interactive rebase including the root commit is not supported yet.");

        if (parents.Length != 1)
            throw new InvalidOperationException(
                "Interactive rebase currently supports linear history only.\n\nThe selected range contains merge commits.");

        var plan = await BuildInteractiveRebasePlanAsync(
            repository,
            parents[0],
            sourceSnapshot,
            cancellationToken);

        if (plan.Items.Count == 0
            || !string.Equals(
                plan.Items[0].Commit,
                resolvedFirstCommit,
                StringComparison.Ordinal))
            throw CreateStaleRebasePlanException();

        await EnsureRebaseSourceUnchangedAsync(
            repository,
            sourceSnapshot,
            cancellationToken);
        return plan;
    }


    public async Task<InteractiveRebaseTodo> ReadInteractiveRebaseTodoAsync(
        Repository repository,
        string onto,
        CancellationToken cancellationToken = default)
    {
        var plan = await ReadInteractiveRebasePlanAsync(
            repository,
            onto,
            cancellationToken);
        return ToInteractiveRebaseTodo(plan);
    }

    public async Task<InteractiveRebaseTodo> ReadInteractiveRebaseTodoFromCommitAsync(
        Repository repository,
        string ontoCommit,
        CancellationToken cancellationToken = default)
    {
        GitRefValidator.ValidateObjectId(ontoCommit, nameof(ontoCommit));

        var resolvedOnto = await ResolveCommitAsync(
            repository,
            ontoCommit,
            cancellationToken);
        var sourceSnapshot = await ReadRebaseSourceSnapshotAsync(
            repository,
            requireAttachedLocalBranch: true,
            cancellationToken);

        await EnsureCommitIsInCurrentHeadHistoryAsync(
            repository,
            resolvedOnto,
            sourceSnapshot.ExpectedHeadCommit,
            cancellationToken);

        var plan = await BuildInteractiveRebasePlanAsync(
            repository,
            resolvedOnto,
            sourceSnapshot,
            cancellationToken);

        await EnsureRebaseSourceUnchangedAsync(
            repository,
            sourceSnapshot,
            cancellationToken);
        return ToInteractiveRebaseTodo(plan);
    }

    public async Task<RebaseResult> StartInteractiveRebaseTodoAsync(
        Repository repository,
        InteractiveRebaseTodo todo,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(todo);

        EnsureNoActiveOperation(repository);
        GitRefValidator.ValidateObjectId(todo.Onto, nameof(todo.Onto));

        await EnsureRebaseSourceUnchangedAsync(
            repository,
            todo.SourceSnapshot,
            cancellationToken);

        var resolvedOnto = await ResolveCommitAsync(
            repository,
            todo.Onto,
            cancellationToken);
        await EnsureLinearRebaseRangeAsync(
            repository,
            resolvedOnto,
            todo.SourceSnapshot.ExpectedHeadCommit,
            cancellationToken);
        await EnsureRebaseSourceUnchangedAsync(
            repository,
            todo.SourceSnapshot,
            cancellationToken);

        var supportDirectory = GitRebaseSupport.DirectoryPath(repository);

        GitRebaseSupport.Cleanup(repository);
        try
        {
            Directory.CreateDirectory(supportDirectory);

            var todoPath = Path.Combine(
                supportDirectory,
                "todo");
            var sequenceEditor = Path.Combine(
                supportDirectory,
                OperatingSystem.IsWindows()
                    ? "sequence-editor.cmd"
                    : "sequence-editor.sh");

            await WriteRawRebaseTodoAsync(
                todoPath,
                todo.TodoText,
                cancellationToken);
            await WriteSequenceEditorAsync(
                sequenceEditor,
                todoPath,
                cancellationToken);
            await GitRebaseSupport.WriteInteractiveModeAsync(
                supportDirectory,
                GitRebaseSupport.RawMode,
                cancellationToken);

            var result = await RunRebaseCommandAsync(
                repository,
                new Dictionary<string, string?>
                {
                    ["GIT_SEQUENCE_EDITOR"] = QuoteCommand(sequenceEditor)
                },
                cancellationToken,
                preserveGitEditor: true,
                "rebase",
                "--interactive",
                resolvedOnto);

            if (GitOperationDetector.Detect(repository)
                != RepositoryOperation.Rebase)
                GitRebaseSupport.Cleanup(repository);

            return result;
        }
        catch
        {
            if (GitOperationDetector.Detect(repository)
                != RepositoryOperation.Rebase)
                GitRebaseSupport.Cleanup(repository);
            throw;
        }
    }

    public async Task<RebaseResult> StartInteractiveRebaseAsync(
        Repository repository,
        InteractiveRebasePlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        EnsureNoActiveOperation(repository);
        ValidateRebasePlan(plan);

        if (plan.SourceSnapshot is null)
            throw new InvalidOperationException(
                "The rebase plan does not contain repository source information.\n\nRebuild the plan before starting interactive rebase.");

        await EnsureRebaseSourceUnchangedAsync(
            repository,
            plan.SourceSnapshot,
            cancellationToken);

        var resolvedOnto = await ResolveCommitAsync(
            repository,
            plan.Onto,
            cancellationToken);
        var expected = await BuildInteractiveRebasePlanAsync(
            repository,
            resolvedOnto,
            plan.SourceSnapshot,
            cancellationToken);

        if (!expected.Items
                .Select(item => item.Commit)
                .OrderBy(commit => commit, StringComparer.Ordinal)
                .SequenceEqual(
                    plan.Items
                        .Select(item => item.Commit)
                        .OrderBy(commit => commit, StringComparer.Ordinal),
                    StringComparer.Ordinal))
            throw new InvalidOperationException(
                "The plan must contain every commit in the range exactly once. Use drop to exclude a commit.");

        await EnsureRebaseSourceUnchangedAsync(
            repository,
            plan.SourceSnapshot,
            cancellationToken);

        var supportDirectory = GitRebaseSupport.DirectoryPath(repository);

        GitRebaseSupport.Cleanup(repository);
        try
        {
            Directory.CreateDirectory(supportDirectory);

            var todoPath = Path.Combine(
                supportDirectory,
                "todo");
            var sequenceEditor = Path.Combine(
                supportDirectory,
                OperatingSystem.IsWindows()
                    ? "sequence-editor.cmd"
                    : "sequence-editor.sh");
            var messageEditor = Path.Combine(
                supportDirectory,
                OperatingSystem.IsWindows()
                    ? "message-editor.cmd"
                    : "message-editor.sh");

            await File.WriteAllLinesAsync(
                todoPath,
                BuildRebaseTodo(plan, supportDirectory),
                cancellationToken);
            await WriteSequenceEditorAsync(
                sequenceEditor,
                todoPath,
                cancellationToken);
            await WriteNoOpEditorAsync(
                messageEditor,
                cancellationToken);
            await GitRebaseSupport.WriteInteractiveModeAsync(
                supportDirectory,
                GitRebaseSupport.ManagedMode,
                cancellationToken);

            var environment = new Dictionary<string, string?>
            {
                ["GIT_SEQUENCE_EDITOR"] = QuoteCommand(sequenceEditor),
                ["GIT_EDITOR"] = QuoteCommand(messageEditor)
            };

            var result = await RunRebaseCommandAsync(
                repository,
                environment,
                cancellationToken,
                preserveGitEditor: false,
                "rebase",
                "--interactive",
                resolvedOnto);

            if (GitOperationDetector.Detect(repository)
                != RepositoryOperation.Rebase)
                GitRebaseSupport.Cleanup(repository);

            return result;
        }
        catch
        {
            if (GitOperationDetector.Detect(repository)
                != RepositoryOperation.Rebase)
                GitRebaseSupport.Cleanup(repository);
            throw;
        }
    }
    public Task<RebaseResult> ContinueRebaseAsync(
        Repository repository,
        CancellationToken cancellationToken = default)
    {
        if (GitOperationDetector.Detect(repository)
            != RepositoryOperation.Rebase)
            throw new InvalidOperationException(
                "No rebase is in progress.");

        return ContinueRebaseCoreAsync(
            repository,
            cancellationToken);
    }

    public async Task AbortRebaseAsync(
        Repository repository,
        CancellationToken cancellationToken = default)
    {
        var mode = GitRebaseSupport.ReadMode(repository);
        await _runner.RunMutationAsync(
            repository,
            cancellationToken,
            "rebase",
            "--abort");

        if (GitRebaseSupport.IsOwned(mode))
            GitRebaseSupport.Cleanup(repository);
    }

    private async Task<RebaseResult> ContinueRebaseCoreAsync(
        Repository repository,
        CancellationToken cancellationToken)
    {
        var mode = GitRebaseSupport.ReadMode(repository);
        var environment = new Dictionary<string, string?>();

        if (GitRebaseSupport.UseNoOpEditor(mode))
        {
            var supportDirectory = GitRebaseSupport.DirectoryPath(repository);
            Directory.CreateDirectory(supportDirectory);

            var messageEditor = Path.Combine(
                supportDirectory,
                OperatingSystem.IsWindows()
                    ? "message-editor.cmd"
                    : "message-editor.sh");
            await WriteNoOpEditorAsync(
                messageEditor,
                cancellationToken);
            environment["GIT_EDITOR"] = QuoteCommand(messageEditor);
        }

        var result = await RunRebaseCommandAsync(
            repository,
            environment,
            cancellationToken,
            preserveGitEditor: !GitRebaseSupport.UseNoOpEditor(mode),
            "rebase",
            "--continue");

        if (GitOperationDetector.Detect(repository)
                != RepositoryOperation.Rebase
            && GitRebaseSupport.IsOwned(mode))
            GitRebaseSupport.Cleanup(repository);

        return result;
    }

    private async Task<RebaseResult> RunRebaseCommandAsync(
        Repository repository,
        IReadOnlyDictionary<string, string?> environment,
        CancellationToken cancellationToken,
        bool preserveGitEditor,
        params string[] arguments)
    {
        try
        {
            var output = preserveGitEditor
                ? await _runner.RunAsyncPreservingGitEditor(
                    repository.WorkingDirectory,
                    cancellationToken,
                    false,
                    environment,
                    GitCommandKind.User,
                    arguments)
                : await _runner.RunAsync(
                    repository.WorkingDirectory,
                    cancellationToken,
                    false,
                    environment,
                    GitCommandKind.User,
                    arguments);

            return await GitRebaseSupport.ClassifyResultAsync(
                _stateService, repository,
                commandSucceeded: true,
                output,
                cancellationToken);
        }
        catch (RepositoryOpenException exception)
        {
            return await GitRebaseSupport.ClassifyResultAsync(
                _stateService, repository,
                commandSucceeded: false,
                exception.Message,
                cancellationToken);
        }
    }

    private async Task<InteractiveRebasePlan> BuildInteractiveRebasePlanAsync(
        Repository repository,
        string resolvedOnto,
        InteractiveRebaseSourceSnapshot sourceSnapshot,
        CancellationToken cancellationToken)
    {
        await EnsureLinearRebaseRangeAsync(
            repository,
            resolvedOnto,
            sourceSnapshot.ExpectedHeadCommit,
            cancellationToken);

        var output = await _runner.RunAsync(
            repository.WorkingDirectory,
            cancellationToken,
            false,
            "log",
            "--reverse",
            "--format=%H%x00%s%x1e",
            $"{resolvedOnto}..{sourceSnapshot.ExpectedHeadCommit}");

        var items = output.Split(
                '\x1e',
                StringSplitOptions.RemoveEmptyEntries)
            .Select(record =>
                record.TrimStart('\r', '\n').Split('\0', 2))
            .Where(fields => fields.Length == 2)
            .Select(fields =>
                new RebasePlanItem(
                    fields[0],
                    fields[1].TrimEnd('\r', '\n'),
                    RebaseAction.Pick))
            .ToList();

        return new InteractiveRebasePlan(
            resolvedOnto,
            items,
            sourceSnapshot);
    }

    private async Task<InteractiveRebaseSourceSnapshot> ReadRebaseSourceSnapshotAsync(
        Repository repository,
        bool requireAttachedLocalBranch,
        CancellationToken cancellationToken)
    {
        EnsureNoActiveOperation(repository);

        var headCommit = await ResolveCommitAsync(
            repository,
            "HEAD",
            cancellationToken);
        var symbolicHead = NormalizeSymbolicHead(
            await _runner.RunOptionalAsync(
                repository.WorkingDirectory,
                cancellationToken,
                "symbolic-ref",
                "-q",
                "HEAD"));

        if (requireAttachedLocalBranch
            && (symbolicHead is null
                || !symbolicHead.StartsWith(
                    "refs/heads/",
                    StringComparison.Ordinal)))
            throw new InvalidOperationException(
                "Interactive rebase from History requires a local branch to be checked out.");

        return new InteractiveRebaseSourceSnapshot(
            headCommit,
            symbolicHead);
    }

    private async Task EnsureRebaseSourceUnchangedAsync(
        Repository repository,
        InteractiveRebaseSourceSnapshot expected,
        CancellationToken cancellationToken)
    {
        EnsureNoActiveOperation(repository);

        var actualHeadCommit = await ResolveCommitAsync(
            repository,
            "HEAD",
            cancellationToken);
        var actualHeadReference = NormalizeSymbolicHead(
            await _runner.RunOptionalAsync(
                repository.WorkingDirectory,
                cancellationToken,
                "symbolic-ref",
                "-q",
                "HEAD"));

        if (!string.Equals(
                expected.ExpectedHeadCommit,
                actualHeadCommit,
                StringComparison.Ordinal)
            || !string.Equals(
                expected.ExpectedHeadReference,
                actualHeadReference,
                StringComparison.Ordinal))
            throw CreateStaleRebasePlanException();
    }

    private async Task EnsureCommitIsInCurrentHeadHistoryAsync(
        Repository repository,
        string commit,
        string headCommit,
        CancellationToken cancellationToken)
    {
        var result = await _runner.RunForResultAsync(
            repository.WorkingDirectory,
            "Repository",
            GitCommandKind.Internal,
            cancellationToken,
            null,
            ["merge-base", "--is-ancestor", commit, headCommit]);

        if (result.ExitCode == 0) return;

        if (result.ExitCode == 1)
            throw new InvalidOperationException(
                "This commit is not part of the current branch history.\n\nSwitch to a branch containing this commit before starting interactive rebase.");

        throw GitRepositoryCommandRunner.CreateCommandFailure(result);
    }

    private async Task EnsureLinearRebaseRangeAsync(
        Repository repository,
        string resolvedOnto,
        string headCommit,
        CancellationToken cancellationToken)
    {
        var merges = await _runner.RunAsync(
            repository.WorkingDirectory,
            cancellationToken,
            false,
            "rev-list",
            "--merges",
            $"{resolvedOnto}..{headCommit}");

        if (!string.IsNullOrWhiteSpace(merges))
            throw new InvalidOperationException(
                "Interactive rebase currently supports linear history only.\n\nThe selected range contains merge commits.");
    }

    private async Task<string> ResolveCommitAsync(
        Repository repository,
        string value,
        CancellationToken cancellationToken) =>
        (await _runner.RunAsync(
            repository.WorkingDirectory,
            cancellationToken,
            true,
            "rev-parse",
            "--verify",
            $"{value}^{{commit}}")).Trim();

    private static string? NormalizeSymbolicHead(string value)
    {
        var normalized = value.Trim();
        return normalized.Length == 0
            ? null
            : normalized;
    }

    private static void EnsureNoActiveOperation(Repository repository)
    {
        if (GitOperationDetector.Detect(repository) != RepositoryOperation.None)
            throw new InvalidOperationException(
                "Complete or abort the current Git operation first.");
    }

    private static InvalidOperationException CreateStaleRebasePlanException() =>
        new(
            "Repository history changed after the rebase plan was built.\n\nRebuild the plan before starting interactive rebase.");
    private static void ValidateRebasePlan(
        InteractiveRebasePlan plan)
    {
        if (string.IsNullOrWhiteSpace(plan.Onto)
            || plan.Items.Count == 0)
            throw new ArgumentException(
                "The rebase plan is empty.",
                nameof(plan));

        if (plan.Items[0].Action
            is RebaseAction.Squash or RebaseAction.Fixup)
            throw new ArgumentException(
                "The first commit cannot use squash or fixup.",
                nameof(plan));

        if (plan.Items
                .Select(item => item.Commit)
                .Distinct(StringComparer.Ordinal)
                .Count()
            != plan.Items.Count)
            throw new ArgumentException(
                "Commits in the plan must not be duplicated.",
                nameof(plan));

        foreach (var item in plan.Items)
        {
            GitRefValidator.ValidateObjectId(
                item.Commit,
                nameof(item.Commit));

            if (item.Action == RebaseAction.Reword
                && string.IsNullOrWhiteSpace(item.NewMessage))
                throw new ArgumentException(
                    "Reword requires a non-empty new message.",
                    nameof(plan));
        }
    }

    private static IEnumerable<string> BuildRebaseTodo(
        InteractiveRebasePlan plan,
        string supportDirectory)
    {
        var index = 0;

        foreach (var item in plan.Items)
        {
            if (item.Action == RebaseAction.Reword)
            {
                var rewordIndex = index++;
                var messagePath = Path.Combine(
                    supportDirectory,
                    $"message-{rewordIndex}.txt");
                var markerPath = Path.Combine(
                    supportDirectory,
                    $"reword-{rewordIndex}.sha");

                File.WriteAllText(
                    messagePath,
                    item.NewMessage!);

                yield return
                    $"pick {item.Commit} {item.Subject}";
                yield return
                    $"exec git commit --amend --no-verify --no-gpg-sign -F {QuoteTodoPath(messagePath)}";
                yield return
                    $"exec git rev-parse HEAD > {QuoteTodoPath(markerPath)}";
            }
            else
            {
                yield return
                    $"{item.Action.ToString().ToLowerInvariant()} {item.Commit} {item.Subject}";
            }
        }
    }

    private static InteractiveRebaseTodo ToInteractiveRebaseTodo(
        InteractiveRebasePlan plan)
    {
        if (plan.SourceSnapshot is null)
            throw new InvalidOperationException(
                "The rebase plan does not contain repository source information.");

        var commitCommands = string.Join(
            Environment.NewLine,
            plan.Items.Select(item =>
                $"pick {item.Commit} {item.Subject}"));

        var todoText = commitCommands.Length == 0
            ? InteractiveRebaseTodoHelp.Text + Environment.NewLine
            : commitCommands
              + Environment.NewLine
              + Environment.NewLine
              + InteractiveRebaseTodoHelp.Text
              + Environment.NewLine;

        return new InteractiveRebaseTodo(
            plan.Onto,
            todoText,
            plan.SourceSnapshot);
    }

    private static async Task WriteRawRebaseTodoAsync(
        string todoPath,
        string todoText,
        CancellationToken cancellationToken)
    {
        // WinUI/Uno multiline TextBox can represent logical line breaks as CR.
        // Git's todo parser requires LF; otherwise the next commands become
        // part of the first command's subject and commits can be silently lost.
        // Preserve valid LF and CRLF byte-for-byte, changing only isolated CR.
        var content = Regex.Replace(todoText, "\r(?!\n)", "\n");
        if (content.Length > 0 && !content.EndsWith('\n'))
            content += Environment.NewLine;

        await File.WriteAllTextAsync(
            todoPath,
            content,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            cancellationToken);
    }

    private static async Task WriteSequenceEditorAsync(
        string scriptPath,
        string todoPath,
        CancellationToken cancellationToken)
    {
        var content = OperatingSystem.IsWindows()
            ? $"@echo off{Environment.NewLine}copy /Y \"{todoPath}\" \"%~1\" >nul{Environment.NewLine}"
            : $"#!/bin/sh{Environment.NewLine}cp -- {ShellQuote(todoPath)} \"$1\"{Environment.NewLine}";

        await File.WriteAllTextAsync(
            scriptPath,
            content,
            cancellationToken);

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                scriptPath,
                UnixFileMode.UserRead
                | UnixFileMode.UserWrite
                | UnixFileMode.UserExecute);
        }
    }

    private static async Task WriteNoOpEditorAsync(
        string scriptPath,
        CancellationToken cancellationToken)
    {
        var content = OperatingSystem.IsWindows()
            ? $"@echo off{Environment.NewLine}exit /b 0{Environment.NewLine}"
            : $"#!/bin/sh{Environment.NewLine}exit 0{Environment.NewLine}";

        await File.WriteAllTextAsync(
            scriptPath,
            content,
            cancellationToken);

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                scriptPath,
                UnixFileMode.UserRead
                | UnixFileMode.UserWrite
                | UnixFileMode.UserExecute);
        }
    }

    private static string QuoteCommand(string path) =>
        $"\"{path.Replace("\"", "\\\"")}\"";

    private static string QuoteTodoPath(string path) =>
        $"\"{path.Replace("\\", "/").Replace("\"", "\\\"")}\"";

    private static string ShellQuote(string value) =>
        "'" + value.Replace("'", "'\\''") + "'";
}
