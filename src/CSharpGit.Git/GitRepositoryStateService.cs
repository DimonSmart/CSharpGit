using CSharpGit.Application.Abstractions;
using CSharpGit.Domain;

namespace CSharpGit.Git;

internal sealed record GitRepositoryStateReadResult(
    RepositoryState State,
    WorkingTreeStatusSnapshot WorkingTreeStatus,
    string? EffectiveTagSort,
    string? LocalDefaultRemoteBranch);

internal sealed class GitRepositoryStateService : IRepositoryStateService
{
    internal static readonly IReadOnlyDictionary<string, string?> ReadOnlyEnvironment =
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["GIT_OPTIONAL_LOCKS"] = "0"
        };

    private readonly GitRepositoryCommandRunner _runner;
    private readonly GitTagService _tagService;
    internal GitRepositoryCommandRunner Runner => _runner;

    internal GitRepositoryStateService(GitCommandExecutor executor)
        : this(
            new GitRepositoryCommandRunner(executor),
            new GitTagService(executor))
    {
    }

    internal GitRepositoryStateService(
        GitRepositoryCommandRunner runner,
        GitTagService tagService)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _tagService = tagService ?? throw new ArgumentNullException(nameof(tagService));
    }

    public async Task<RepositoryState> ReadLocalOnlyAsync(
        Repository repository,
        CancellationToken cancellationToken = default) =>
        (await ReadDetailedAsync(repository, cancellationToken)).State;

    public async Task<RepositoryState> ReadAsync(
        Repository repository,
        CancellationToken cancellationToken = default) =>
        (await ReadDetailedAsync(repository, cancellationToken)).State;

    public async Task<RepositoryStateReadResult> ReadWithWorkingTreeStatusAsync(
        Repository repository,
        bool localOnly = false,
        CancellationToken cancellationToken = default)
    {
        var read = await ReadDetailedAsync(repository, cancellationToken);
        return new RepositoryStateReadResult(read.State, read.WorkingTreeStatus);
    }

    internal async Task<GitRepositoryStateReadResult> ReadDetailedAsync(
        Repository repository,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        await _runner.EnsureGitAvailableAsync(cancellationToken);

        var statusOutput = await RunReadAsync(
            repository,
            cancellationToken,
            "status",
            "--porcelain=v2",
            "-z",
            "--branch",
            "--untracked-files=all",
            "--ignore-submodules=none");
        var status = ParseStatusV2(statusOutput);

        var configurationOutput = await RunReadAsync(
            repository,
            cancellationToken,
            "config",
            "--null",
            "--list",
            "--show-scope");
        var configuration = ParseConfiguration(configurationOutput);

        var referenceOutput = await RunReadAsync(
            repository,
            cancellationToken,
            "for-each-ref",
            "--format=%(refname)%00%(objectname)%00%(upstream:short)%00%(upstream:track)%00%(symref:short)%00%(upstream)%00%(upstream:remotename)%1e",
            "refs/heads",
            "refs/remotes");
        var referenceRead = ParseReferences(referenceOutput, status.HeadReference);

        var remoteOutput = await RunReadAsync(
            repository,
            cancellationToken,
            "remote",
            "-v");
        var remotes = ParseRemotes(remoteOutput);
        var references = referenceRead.References with { Remotes = remotes };

        var stashOutput = await RunReadAsync(
            repository,
            cancellationToken,
            "stash",
            "list",
            "--format=%gd%x00%H%x00%gs%x1e");
        var stashes = ParseStashes(stashOutput);

        var operation = GitOperationDetector.Detect(repository);
        var operationState = await ReadOperationStateAsync(
            repository,
            operation,
            status.Changes,
            references,
            status.HeadCommit,
            cancellationToken);

        var localDefaultRemoteBranch = ResolveLocalDefaultRemoteBranch(
            referenceRead.RemoteHeads,
            remotes,
            references.RemoteBranches);
        var tags = await _tagService.ReadTagsAsync(
            repository,
            configuration.EffectiveTagSort,
            ReadOnlyEnvironment,
            cancellationToken);
        var localBranches = references.LocalBranches
            .Select(branch => branch with
            {
                IsDefault = localDefaultRemoteBranch is not null
                            && string.Equals(branch.Upstream, localDefaultRemoteBranch, StringComparison.Ordinal)
            })
            .ToArray();
        var remoteBranches = references.RemoteBranches
            .Select(branch => branch with
            {
                IsDefault = localDefaultRemoteBranch is not null
                            && string.Equals(branch.Name, localDefaultRemoteBranch, StringComparison.Ordinal)
            })
            .ToArray();
        var enrichedReferences = references with
        {
            LocalBranches = localBranches,
            RemoteBranches = remoteBranches,
            Tags = tags
        };

        var state = new RepositoryState(
            repository,
            status.HeadReference,
            status.HeadCommit,
            status.IsDetached,
            operation,
            status.Changes,
            configuration.Global,
            configuration.Local,
            DateTimeOffset.UtcNow,
            enrichedReferences,
            stashes,
            operationState);

        return new GitRepositoryStateReadResult(
            state,
            status.WorkingTreeStatus,
            configuration.EffectiveTagSort,
            localDefaultRemoteBranch);
    }

    private async Task<RepositoryOperationState> ReadOperationStateAsync(
        Repository repository,
        RepositoryOperation operation,
        IReadOnlyList<WorkingTreeChange> changes,
        GitReferences references,
        string? headCommit,
        CancellationToken cancellationToken)
    {
        // Autostash conflicts may leave unmerged paths without a merge/rebase.
        // The ordinary operation-free refresh must not add a Git process.
        if (operation == RepositoryOperation.None && !changes.Any(change => change.IsConflicted))
            return RepositoryOperationState.None;

        var unmerged = await RunReadAsync(
            repository,
            cancellationToken,
            "ls-files",
            "--unmerged",
            "-z");
        var stages = ParseUnmergedStages(unmerged);
        var knownPaths = new HashSet<string>(stages.Keys, StringComparer.Ordinal);

        AddConflictPathsFromMessage(Path.Combine(repository.GitDirectory, "MERGE_MSG"), knownPaths);
        AddConflictPathsFromMessage(Path.Combine(repository.GitDirectory, "rebase-merge", "message"), knownPaths);
        AddConflictPathsFromMessage(Path.Combine(repository.GitDirectory, "rebase-apply", "final-commit"), knownPaths);

        var changesByPath = changes.ToDictionary(change => change.Path, StringComparer.Ordinal);
        var conflicts = new List<ConflictFile>();
        var labels = DescribeConflictSides(repository, operation, references, headCommit);

        foreach (var path in knownPaths.Order(StringComparer.Ordinal))
        {
            stages.TryGetValue(path, out var presentStages);
            presentStages ??= [];
            changesByPath.TryGetValue(path, out var change);

            var unresolved = presentStages.Count > 0;
            var currentExists = presentStages.Contains(operation == RepositoryOperation.Rebase ? 3 : 2);
            var incomingExists = presentStages.Contains(operation == RepositoryOperation.Rebase ? 2 : 3);
            var isBinary = unresolved && await IsBinaryConflictAsync(repository, path, cancellationToken);
            var kind = isBinary
                ? ConflictKind.Binary
                : change is { IndexStatus: 'A', WorkingTreeStatus: 'A' }
                    ? ConflictKind.AddAdd
                    : currentExists && !incomingExists
                        ? ConflictKind.ModifyDelete
                        : !currentExists && incomingExists
                            ? ConflictKind.DeleteModify
                            : ConflictKind.Textual;

            conflicts.Add(new ConflictFile(
                path,
                kind,
                !unresolved,
                unresolved && !isBinary && File.Exists(Path.Combine(repository.WorkingDirectory, path)),
                unresolved && currentExists,
                unresolved && incomingExists,
                unresolved && (!currentExists || !incomingExists),
                unresolved && File.Exists(Path.Combine(repository.WorkingDirectory, path)),
                unresolved,
                labels.Item1,
                labels.Item2));
        }

        return new RepositoryOperationState(
            operation,
            conflicts,
            operation is RepositoryOperation.Merge or RepositoryOperation.Rebase or RepositoryOperation.CherryPick or RepositoryOperation.Revert,
            operation is RepositoryOperation.Merge or RepositoryOperation.Rebase or RepositoryOperation.CherryPick or RepositoryOperation.Revert,
            operation is RepositoryOperation.Rebase or RepositoryOperation.CherryPick or RepositoryOperation.Revert);
    }

    private static (string Current, string Incoming) DescribeConflictSides(
        Repository repository, RepositoryOperation operation, GitReferences references, string? headCommit)
    {
        static string? ReadCommit(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                var hash = File.ReadAllText(path).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                return hash is { Length: 40 or 64 } && hash.All(Uri.IsHexDigit) ? hash : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        string Short(string? hash, string fallback)
        {
            if (string.IsNullOrEmpty(hash)) return fallback;
            var names = references.LocalBranches.Concat(references.RemoteBranches)
                .Where(branch => string.Equals(branch.Commit, hash, StringComparison.Ordinal))
                .Select(branch => branch.Name).Distinct(StringComparer.Ordinal).ToArray();
            return names.Length == 1 ? names[0] : hash[..Math.Min(10, hash.Length)];
        }

        if (operation == RepositoryOperation.Rebase)
        {
            // Ours is the rebased-so-far HEAD; theirs is the commit being replayed.
            // The conflict service already maps these to CurrentLocal and IncomingRemote.
            var replayed = ReadCommit(Path.Combine(repository.GitDirectory, "REBASE_HEAD"));
            return ($"Use replayed commit ({Short(replayed, "local")})",
                $"Use rebased HEAD ({Short(headCommit, "base")})");
        }
        if (operation == RepositoryOperation.Merge)
        {
            var current = references.LocalBranches.FirstOrDefault(branch => branch.IsCurrent)?.Name
                ?? Short(headCommit, "current");
            var incoming = ReadCommit(Path.Combine(repository.GitDirectory, "MERGE_HEAD"));
            return ($"Use {current}", $"Use {Short(incoming, "incoming version")}");
        }
        return ("Use current version", "Use incoming version");
    }

    private async Task<bool> IsBinaryConflictAsync(
        Repository repository,
        string path,
        CancellationToken cancellationToken)
    {
        var output = await RunReadAsync(
            repository,
            cancellationToken,
            "diff",
            "--cached",
            "--numstat",
            "--",
            GitPathValidator.LiteralPathspec(path));

        if (output.Split('\n').Any(line => line.StartsWith("-\t-\t", StringComparison.Ordinal)))
            return true;

        foreach (var stage in new[] { 2, 3 })
        {
            var blob = await RunOptionalReadAsync(
                repository,
                cancellationToken,
                "show",
                $":{stage}:{path}");
            if (blob.IndexOf('\0') >= 0) return true;
        }

        return false;
    }

    private Task<string> RunReadAsync(
        Repository repository,
        CancellationToken cancellationToken,
        params string[] arguments) =>
        _runner.RunAsync(
            repository.WorkingDirectory,
            cancellationToken,
            false,
            ReadOnlyEnvironment,
            arguments);

    private async Task<string> RunOptionalReadAsync(
        Repository repository,
        CancellationToken cancellationToken,
        params string[] arguments)
    {
        var result = await _runner.RunForResultAsync(
            repository.WorkingDirectory,
            "RepositoryOptional",
            GitCommandKind.Internal,
            cancellationToken,
            ReadOnlyEnvironment,
            arguments);
        if (result.ExitCode == 0) return result.StandardOutput;
        if (arguments.Length > 0 && string.Equals(arguments[0], "show", StringComparison.Ordinal) && result.ExitCode == 128)
            return string.Empty;
        throw GitRepositoryCommandRunner.CreateCommandFailure(result);
    }

    internal static StatusReadResult ParseStatusV2(string output)
    {
        string? headReference = null;
        string? headCommit = null;
        var detached = false;
        var changes = new List<WorkingTreeChange>();
        var statusEntries = new List<WorkingTreeStatusEntry>();
        using var records = EnumerateSeparatedRecords(output, '\0').GetEnumerator();

        while (records.MoveNext())
        {
            var record = records.Current;
            if (record.StartsWith("# branch.oid ", StringComparison.Ordinal))
            {
                var value = record[13..];
                headCommit = value is "(initial)" ? null : EmptyToNull(value);
                continue;
            }

            if (record.StartsWith("# branch.head ", StringComparison.Ordinal))
            {
                var value = record[14..];
                detached = string.Equals(value, "(detached)", StringComparison.Ordinal);
                headReference = detached ? null : EmptyToNull(value);
                continue;
            }

            if (record.StartsWith("1 ", StringComparison.Ordinal))
            {
                var fields = record.Split(' ', 9, StringSplitOptions.None);
                if (fields.Length == 9)
                {
                    changes.Add(CreateChange(fields[8], fields[1], null, fields[2]));
                    statusEntries.Add(new WorkingTreeStatusEntry(
                        fields[8],
                        record,
                        IsSubmodule: IsSubmodule(fields[2])));
                }
                continue;
            }

            if (record.StartsWith("2 ", StringComparison.Ordinal))
            {
                var fields = record.Split(' ', 10, StringSplitOptions.None);
                var originalPath = records.MoveNext() ? records.Current : null;
                if (fields.Length == 10)
                {
                    changes.Add(CreateChange(fields[9], fields[1], originalPath, fields[2]));
                    statusEntries.Add(new WorkingTreeStatusEntry(
                        fields[9],
                        record + '\0' + (originalPath ?? string.Empty),
                        originalPath,
                        IsSubmodule(fields[2])));
                }
                continue;
            }

            if (record.StartsWith("u ", StringComparison.Ordinal))
            {
                var fields = record.Split(' ', 11, StringSplitOptions.None);
                if (fields.Length == 11)
                {
                    changes.Add(CreateChange(fields[10], fields[1], null, fields[2]));
                    statusEntries.Add(new WorkingTreeStatusEntry(
                        fields[10],
                        record,
                        IsSubmodule: IsSubmodule(fields[2])));
                }
                continue;
            }

            if (record.StartsWith("? ", StringComparison.Ordinal))
            {
                changes.Add(new WorkingTreeChange(record[2..], '?', '?'));
                statusEntries.Add(new WorkingTreeStatusEntry(record[2..], record));
            }
        }

        return new StatusReadResult(
            headReference,
            headCommit,
            detached,
            changes,
            new WorkingTreeStatusSnapshot(statusEntries));
    }

    // Avoid allocating an array containing every NUL/RS record of a large
    // repository before processing the first entry. Parsing remains ordered.
    private static IEnumerable<string> EnumerateSeparatedRecords(string source, char separator)
    {
        var start = 0;
        for (var index = 0; index < source.Length; index++)
        {
            if (source[index] != separator) continue;
            if (index > start)
                yield return source[start..index];
            start = index + 1;
        }

        if (start < source.Length)
            yield return source[start..];
    }

    private static bool IsSubmodule(string value) =>
        value.Length > 0 && value[0] == 'S';

    private static WorkingTreeChange CreateChange(string path, string xy, string? originalPath, string submodule)
    {
        var indexStatus = xy.Length > 0 ? NormalizeStatus(xy[0]) : ' ';
        var workingTreeStatus = xy.Length > 1 ? NormalizeStatus(xy[1]) : ' ';
        return new WorkingTreeChange(path, indexStatus, workingTreeStatus, originalPath)
        {
            IsSubmodule = IsSubmodule(submodule),
            SubmoduleCommitChanged = submodule.Length > 1 && submodule[1] == 'C',
            SubmoduleModifiedContent = submodule.Length > 2 && submodule[2] == 'M',
            SubmoduleUntrackedContent = submodule.Length > 3 && submodule[3] == 'U'
        };
    }

    private static char NormalizeStatus(char value) => value == '.' ? ' ' : value;

    private static ReferenceReadResult ParseReferences(string output, string? currentBranch)
    {
        var local = new List<GitBranch>();
        var remote = new List<GitBranch>();
        var remoteHeads = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var record in EnumerateSeparatedRecords(output, '\x1e'))
        {
            var fields = record.TrimStart('\r', '\n').Split('\0');
            if (fields.Length < 5) continue;

            var fullName = fields[0];
            if (fullName.StartsWith("refs/heads/", StringComparison.Ordinal))
            {
                var name = fullName[11..];
                var (ahead, behind) = ParseTracking(fields[3]);
                local.Add(new GitBranch(
                    name,
                    fields[1],
                    string.Equals(name, currentBranch, StringComparison.Ordinal),
                    EmptyToNull(fields[2]),
                    ahead,
                    behind)
                {
                    UpstreamReference = fields.Length > 5 ? EmptyToNull(fields[5]) : null,
                    UpstreamRemoteName = fields.Length > 6 ? EmptyToNull(fields[6]) : null
                });
                continue;
            }

            if (!fullName.StartsWith("refs/remotes/", StringComparison.Ordinal))
                continue;

            var shortName = fullName[13..];
            if (shortName.EndsWith("/HEAD", StringComparison.Ordinal))
            {
                var remoteName = shortName[..^5];
                if (!string.IsNullOrWhiteSpace(fields[4]))
                    remoteHeads[remoteName] = fields[4];
                continue;
            }

            remote.Add(new GitBranch(shortName, fields[1]));
        }

        return new ReferenceReadResult(
            new GitReferences(local, remote, [], []),
            remoteHeads);
    }

    private static IReadOnlyList<GitRemote> ParseRemotes(string output)
    {
        var values = new Dictionary<string, (string? Fetch, string? Push)>(StringComparer.Ordinal);
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = line.IndexOf('\t');
            if (tab <= 0) continue;

            var name = line[..tab];
            var value = line[(tab + 1)..];
            var isFetch = value.EndsWith(" (fetch)", StringComparison.Ordinal);
            var isPush = value.EndsWith(" (push)", StringComparison.Ordinal);
            if (!isFetch && !isPush) continue;

            var suffixLength = isFetch ? " (fetch)".Length : " (push)".Length;
            var url = value[..^suffixLength];
            values.TryGetValue(name, out var current);
            if (isFetch && current.Fetch is null) current.Fetch = url;
            if (isPush && current.Push is null) current.Push = url;
            values[name] = current;
        }

        return values
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair =>
            {
                var fetch = pair.Value.Fetch ?? pair.Value.Push ?? string.Empty;
                var push = pair.Value.Push ?? fetch;
                return new GitRemote(pair.Key, fetch, push);
            })
            .ToArray();
    }

    private static IReadOnlyList<GitStash> ParseStashes(string output)
    {
        var result = new List<GitStash>();
        foreach (var record in output.Split('\x1e', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = record.TrimStart('\r', '\n').Split('\0', 3);
            if (fields.Length == 3)
                result.Add(new GitStash(fields[0], fields[1], fields[2].TrimEnd('\r', '\n')));
        }

        return result;
    }

    private static ConfigurationReadResult ParseConfiguration(string output)
    {
        var global = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var local = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? effectiveTagSort = null;
        using var tokens = EnumerateSeparatedRecords(output, '\0').GetEnumerator();

        while (tokens.MoveNext())
        {
            var scope = tokens.Current;
            if (!tokens.MoveNext()) break;
            var entry = tokens.Current;
            var separator = entry.IndexOf('\n');
            if (separator < 0) separator = entry.IndexOf('=');

            var key = separator > 0 ? entry[..separator] : entry;
            var value = separator > 0 ? entry[(separator + 1)..] : string.Empty;

            if (string.Equals(scope, "global", StringComparison.OrdinalIgnoreCase))
                global[key] = value;
            else if (string.Equals(scope, "local", StringComparison.OrdinalIgnoreCase))
                local[key] = value;

            if (string.Equals(key, "tag.sort", StringComparison.OrdinalIgnoreCase))
                effectiveTagSort = value;

        }

        return new ConfigurationReadResult(global, local, effectiveTagSort);
    }

    private static string? ResolveLocalDefaultRemoteBranch(
        IReadOnlyDictionary<string, string> remoteHeads,
        IReadOnlyList<GitRemote> remotes,
        IReadOnlyList<GitBranch> remoteBranches)
    {
        var remote = remotes.FirstOrDefault(candidate => string.Equals(candidate.Name, "origin", StringComparison.Ordinal))
                     ?? (remotes.Count == 1 ? remotes[0] : null);
        if (remote is null || !remoteHeads.TryGetValue(remote.Name, out var candidate))
            return null;

        if (!candidate.StartsWith(remote.Name + "/", StringComparison.Ordinal))
            return null;

        return remoteBranches.Any(branch => string.Equals(branch.Name, candidate, StringComparison.Ordinal))
            ? candidate
            : null;
    }

    private static Dictionary<string, HashSet<int>> ParseUnmergedStages(string output)
    {
        var result = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        foreach (var entry in EnumerateSeparatedRecords(output, '\0'))
        {
            var tab = entry.IndexOf('\t');
            if (tab < 0) continue;

            var metadata = entry[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (metadata.Length != 3 || !int.TryParse(metadata[2], out var stage))
                continue;

            var path = entry[(tab + 1)..];
            if (!result.TryGetValue(path, out var values))
                result[path] = values = [];
            values.Add(stage);
        }

        return result;
    }

    private static void AddConflictPathsFromMessage(string messagePath, HashSet<string> paths)
    {
        if (!File.Exists(messagePath)) return;
        foreach (var line in File.ReadLines(messagePath))
        {
            if (!line.StartsWith("#\t", StringComparison.Ordinal)) continue;
            var path = line[2..].TrimEnd();
            if (!string.IsNullOrWhiteSpace(path)) paths.Add(path);
        }
    }

    private static (int Ahead, int Behind) ParseTracking(string value)
    {
        static int ReadCount(string text, string marker)
        {
            var start = text.IndexOf(marker, StringComparison.Ordinal);
            if (start < 0) return 0;
            start += marker.Length;
            var end = text.IndexOfAny([',', ']'], start);
            return int.TryParse(text[start..(end < 0 ? text.Length : end)].Trim(), out var count)
                ? count
                : 0;
        }

        return (ReadCount(value, "ahead "), ReadCount(value, "behind "));
    }

    private static string? EmptyToNull(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    internal sealed record StatusReadResult(
        string? HeadReference,
        string? HeadCommit,
        bool IsDetached,
        IReadOnlyList<WorkingTreeChange> Changes,
        WorkingTreeStatusSnapshot WorkingTreeStatus);

    private sealed record ReferenceReadResult(
        GitReferences References,
        IReadOnlyDictionary<string, string> RemoteHeads);

    private sealed record ConfigurationReadResult(
        IReadOnlyDictionary<string, string> Global,
        IReadOnlyDictionary<string, string> Local,
        string? EffectiveTagSort);
}
