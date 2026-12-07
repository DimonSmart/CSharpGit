using CSharpGit.Application.Abstractions;
using CSharpGit.Domain;

namespace CSharpGit.Git;

// Uses the index gitlinks and Git's own status, not directory-existence heuristics.
internal sealed class GitSubmoduleService(GitRepositoryCommandRunner runner) : ISubmoduleService
{
    private readonly GitRepositoryCommandRunner _runner = runner ?? throw new ArgumentNullException(nameof(runner));

    public Task<IReadOnlyList<SubmoduleInfo>> ReadAsync(
        Repository repository, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return ReadCoreAsync(repository.WorkingDirectory, cancellationToken);
    }

    public Task<IReadOnlyList<SubmoduleInfo>> ReadAsync(Repository repository, IReadOnlyList<WorkingTreeChange> changes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return ReadCoreAsync(repository.WorkingDirectory, cancellationToken, changes);
    }

    private async Task<IReadOnlyList<SubmoduleInfo>> ReadCoreAsync(
        string directory, CancellationToken cancellationToken, IReadOnlyList<WorkingTreeChange>? knownChanges = null)
    {
        var index = await _runner.RunAsync(directory, cancellationToken, false,
            "ls-files", "--stage", "-z");
        var gitlinks = ParseGitlinks(index);
        if (gitlinks.Count == 0) return [];

        Dictionary<string, ModuleSettings> settings;
        string? configurationError = null;
        try { settings = await ReadSettingsAsync(directory, cancellationToken); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            settings = new(StringComparer.Ordinal);
            configurationError = exception.Message;
        }
        var headResult = await _runner.RunForResultAsync(directory, "SubmoduleParentHead", GitCommandKind.Internal,
            cancellationToken, GitRepositoryStateService.ReadOnlyEnvironment, ["ls-tree", "-r", "-z", "HEAD"]);
        var headLinks = new Dictionary<string, string>(StringComparer.Ordinal);
        if (headResult.ExitCode == 0)
            foreach (var record in headResult.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                var tab = record.IndexOf('\t');
                if (tab < 0) continue;
                var fields = record[..tab].Split(' ');
                if (fields.Length == 3 && fields[0] == "160000")
                    headLinks[record[(tab + 1)..]] = fields[2];
            }
        if (knownChanges is null)
        {
            var porcelain = await _runner.RunAsync(directory, cancellationToken, false,
                GitRepositoryStateService.ReadOnlyEnvironment,
                "status", "--porcelain=v2", "-z", "--untracked-files=all", "--ignore-submodules=none");
            knownChanges = GitRepositoryStateService.ParseStatusV2(porcelain).Changes;
        }
        var changes = knownChanges.Where(change => change.IsSubmodule)
            .ToDictionary(change => change.Path, StringComparer.Ordinal);
        var statuses = await ReadBatchStatusesAsync(directory, gitlinks, cancellationToken);
        var infos = new List<SubmoduleInfo>(gitlinks.Count);
        foreach (var gitlink in gitlinks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            changes.TryGetValue(gitlink.Path, out var change);
            settings.TryGetValue(gitlink.Path, out var config);
            string? statusError = null;
            if (!statuses.TryGetValue(gitlink.Path, out var line))
            {
                var result = await _runner.RunForResultAsync(
                    directory, "SubmoduleStatus", GitCommandKind.Internal,
                    cancellationToken, GitRepositoryStateService.ReadOnlyEnvironment,
                    ["submodule", "status", "--", GitPathValidator.LiteralPathspec(gitlink.Path)]);
                line = result.StandardOutput.TrimEnd('\r', '\n');
                if (result.ExitCode != 0)
                    statusError = string.IsNullOrWhiteSpace(result.StandardError)
                        ? $"Git submodule status exited with code {result.ExitCode}."
                        : result.StandardError.Trim();
            }
            var hasStatus = statusError is null && IsStatusLine(line, gitlink.Commit.Length);
            var initialized = hasStatus && line[0] != '-';
            var conflicted = change?.IsConflicted == true || (hasStatus && line[0] == 'U');
            var currentCommit = initialized && !conflicted ? line[1..].Split(' ', 2)[0] : null;
            var error = configurationError ?? (hasStatus ? null : statusError ?? "Git did not return a valid submodule status.");
            string? branch = null;
            if (initialized && !conflicted && error is null)
            {
                var child = ResolvePath(directory, gitlink.Path);
                var branchResult = await _runner.RunForResultAsync(
                    child, "SubmoduleBranch", GitCommandKind.Internal,
                    cancellationToken, GitRepositoryStateService.ReadOnlyEnvironment,
                    ["symbolic-ref", "--quiet", "--short", "HEAD"]);
                if (branchResult.ExitCode == 0)
                    branch = branchResult.StandardOutput.TrimEnd('\r', '\n');
                else if (branchResult.ExitCode != 1)
                    error = string.IsNullOrWhiteSpace(branchResult.StandardError)
                        ? $"Could not read submodule branch (exit {branchResult.ExitCode})."
                        : branchResult.StandardError.Trim();
            }
            infos.Add(new SubmoduleInfo(
                gitlink.Path, gitlink.Commit, currentCommit, branch, config?.Url,
                initialized, conflicted,
                (change?.SubmoduleCommitChanged ?? false) || (hasStatus && line[0] == '+'),
                change?.SubmoduleModifiedContent ?? false,
                change?.SubmoduleUntrackedContent ?? false,
                error, config?.Branch, config?.LocalUrl, headLinks.GetValueOrDefault(gitlink.Path)));
        }
        return infos;
    }

    private static bool IsStatusLine(string line, int hashLength) =>
        line.Length > hashLength + 1 && (line[0] is '-' or '+' or 'U' or ' ') &&
        line[hashLength + 1] == ' ' && line.Substring(1, hashLength).All(Uri.IsHexDigit);

    // Git's submodule status output has no NUL mode. Match against the index's known
    // literal paths; use a targeted query when output is ambiguous or incomplete.
    private async Task<Dictionary<string, string>> ReadBatchStatusesAsync(string directory,
        IReadOnlyList<(string Path, string Commit)> gitlinks, CancellationToken token)
    {
        var statuses = new Dictionary<string, string>(StringComparer.Ordinal);
        if (gitlinks.Count <= 1 || gitlinks.Any(link => link.Path.Contains('\n') || link.Path.Contains('\r')))
            return statuses;
        var result = await _runner.RunForResultAsync(directory, "SubmoduleStatusBatch", GitCommandKind.Internal,
            token, GitRepositoryStateService.ReadOnlyEnvironment, ["submodule", "status"]);
        if (result.ExitCode != 0) return statuses;
        var hashLength = gitlinks[0].Commit.Length;
        var paths = gitlinks.Select(link => link.Path).ToHashSet(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.TrimEnd('\r');
            if (!IsStatusLine(line, hashLength)) continue;
            var tail = line[(hashLength + 2)..];
            var matches = new List<string>();
            if (paths.Contains(tail)) matches.Add(tail);
            if (tail.EndsWith(')'))
            {
                var suffix = tail.LastIndexOf(" (", StringComparison.Ordinal);
                if (suffix >= 0 && paths.Contains(tail[..suffix])) matches.Add(tail[..suffix]);
            }
            if (matches.Count == 1 && statuses.TryAdd(matches[0], line)) continue;
            foreach (var match in matches) ambiguous.Add(match);
        }
        foreach (var path in ambiguous) statuses.Remove(path);
        return statuses;
    }

    public async Task InitializeAsync(
        Repository repository, string path, CancellationToken cancellationToken = default)
    {
        var info = await RequiredAsync(repository, path, cancellationToken);
        if (info.IsInitialized)
            throw new InvalidOperationException("The submodule is already initialized.");
        var directory = ResolvePath(repository.WorkingDirectory, path);
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new InvalidOperationException("The uninitialized submodule directory is not empty.");
        if (info.ErrorMessage is not null || info.IsConflicted)
            throw new InvalidOperationException(info.ErrorMessage ?? "Resolve the gitlink conflict first.");
        await _runner.RunMutationAsync(repository, cancellationToken,
            "submodule", "update", "--init", "--checkout", "--", GitPathValidator.LiteralPathspec(path));
    }

    public async Task UpdateAsync(
        Repository repository, string path, CancellationToken cancellationToken = default)
    {
        var info = await RequiredAsync(repository, path, cancellationToken);
        if (!info.IsInitialized)
            throw new InvalidOperationException("Initialize the submodule first.");
        EnsureSafe(info);
        if (info.HasCommitChange)
        {
            await EnsureRetainedAsync(repository.WorkingDirectory, info, cancellationToken);
            await EnsureNoIgnoredFilesAsync(ResolvePath(repository.WorkingDirectory, path), cancellationToken);
        }
        await EnsureSafeNestedAsync(
            ResolvePath(repository.WorkingDirectory, path), new HashSet<string>(PathComparer()), cancellationToken);
        await _runner.RunMutationAsync(repository, cancellationToken,
            "submodule", "update", "--checkout", "--", GitPathValidator.LiteralPathspec(path));
    }

    public async Task UpdateAllAsync(
        Repository repository, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        await EnsureSafeNestedAsync(repository.WorkingDirectory,
            new HashSet<string>(PathComparer()), cancellationToken);
        await _runner.RunMutationAsync(repository, cancellationToken,
            "submodule", "update", "--init", "--recursive", "--checkout");
    }

    public async Task AddAsync(Repository repository, string url, string path, string? branch = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        ValidateNewPath(repository, path);
        var arguments = new List<string> { "submodule", "add" };
        if (!string.IsNullOrWhiteSpace(branch))
        {
            arguments.Add("-b");
            arguments.Add(branch);
        }
        arguments.AddRange(["--", url, path]);
        await _runner.RunMutationAsync(repository, cancellationToken, arguments.ToArray());
    }

    private static void ValidateNewPath(Repository repository, string path)
    {
        GitPathValidator.ValidateRepositoryRelative(path);
        if (path.Contains('\\') || path.Contains(':') ||
            path.Split('/').Any(part => string.IsNullOrWhiteSpace(part) || part is "." or ".." ||
                string.Equals(part, ".git", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Use a repository-relative Git path.", nameof(path));
        var target = GitPathValidator.ResolveSafeWorkingTreePath(repository, path);
        if (File.Exists(target) || Directory.Exists(target))
            throw new InvalidOperationException("The submodule path already exists.");
        var root = Path.GetFullPath(repository.WorkingDirectory);
        var current = root;
        foreach (var part in path.Split('/'))
        {
            current = Path.Combine(current, part);
            // FileInfo.LinkTarget also detects dangling symbolic links.
            if (new FileInfo(current).LinkTarget is not null || new DirectoryInfo(current).LinkTarget is not null)
                throw new InvalidOperationException("The submodule path crosses a symbolic link.");
            if (Directory.Exists(current) && File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException("The submodule path crosses a reparse point.");
        }
    }

    public async Task ConfigureAsync(Repository repository, string path, string url, string? branch,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        var info = await RequiredAsync(repository, path, cancellationToken);
        if (info.IsConflicted || info.ErrorMessage is not null)
            throw new InvalidOperationException(info.ErrorMessage ?? "Resolve the gitlink conflict first.");
        if (!string.IsNullOrWhiteSpace(branch) && branch != ".")
            await _runner.RunAsync(repository.WorkingDirectory, cancellationToken, false,
                "check-ref-format", "refs/heads/" + branch);
        if (!string.Equals(info.Url, url, StringComparison.Ordinal))
            await _runner.RunMutationAsync(repository, cancellationToken, "submodule", "set-url", "--", path, url);
        if (!string.Equals(info.TrackingBranch, branch, StringComparison.Ordinal))
            await _runner.RunMutationAsync(repository, cancellationToken, "submodule", "set-branch",
                string.IsNullOrWhiteSpace(branch) ? "--default" : "--branch=" + branch, "--", path);
    }

    public async Task DeinitializeAsync(Repository repository, string path, CancellationToken cancellationToken = default)
    {
        var info = await RequiredAsync(repository, path, cancellationToken);
        if (!info.IsInitialized) return;
        await EnsureSafeRemovalAsync(repository, info, cancellationToken);
        await _runner.RunMutationAsync(repository, cancellationToken, "submodule", "deinit", "--", GitPathValidator.LiteralPathspec(path));
    }

    public async Task RemoveAsync(Repository repository, string path, CancellationToken cancellationToken = default)
    {
        var info = await RequiredAsync(repository, path, cancellationToken);
        await EnsureSafeRemovalAsync(repository, info, cancellationToken);
        await _runner.RunMutationAsync(repository, cancellationToken, "rm", "--", GitPathValidator.LiteralPathspec(path));
    }

    private async Task EnsureSafeRemovalAsync(Repository repository, SubmoduleInfo info, CancellationToken token)
    {
        EnsureSafe(info);
        if (!info.IsInitialized)
        {
            var directory = ResolvePath(repository.WorkingDirectory, info.Path);
            if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
                throw new InvalidOperationException("The uninitialized submodule directory is not empty.");
            return;
        }
        if (info.HasCommitChange)
            throw new InvalidOperationException("Stage the current submodule commit or restore the recorded checkout before removal.");
        await EnsureRetainedAsync(repository.WorkingDirectory, info, token, requireRemote: true);
        var child = ResolvePath(repository.WorkingDirectory, info.Path);
        // Deinit/rm can delete ignored files too. Do not silently remove them.
        var status = await _runner.RunAsync(child, token, false, "status", "--porcelain=v1", "--ignored", "--untracked-files=all", "--ignore-submodules=none");
        if (!string.IsNullOrWhiteSpace(status))
            throw new InvalidOperationException("The submodule contains local or ignored files.");
        await EnsureSafeNestedAsync(child, new HashSet<string>(PathComparer()), token, removing: true);
    }

    public async Task InitializeAllAsync(Repository repository, CancellationToken cancellationToken = default)
    {
        foreach (var info in await ReadAsync(repository, cancellationToken))
            if (!info.IsInitialized)
                await InitializeAsync(repository, info.Path, cancellationToken);
    }

    public async Task UpdateFromRemoteAsync(Repository repository, string path, CancellationToken cancellationToken = default)
    {
        var info = await RequiredAsync(repository, path, cancellationToken);
        if (!info.IsInitialized) throw new InvalidOperationException("Initialize the submodule first.");
        EnsureSafe(info);
        await EnsureRetainedAsync(repository.WorkingDirectory, info, cancellationToken);
        var child = ResolvePath(repository.WorkingDirectory, path);
        await EnsureSafeNestedAsync(child, new HashSet<string>(PathComparer()), cancellationToken);
        await EnsureNoIgnoredFilesAsync(child, cancellationToken);
        // Fetch before the final reachability check. A force-updated remote-tracking
        // ref must not be the only reference to a detached commit being left behind.
        var remote = info.Branch is null ? "origin" : (await _runner.RunOptionalAsync(child,
            cancellationToken, "config", "--get", $"branch.{info.Branch}.remote")).Trim();
        if (string.IsNullOrWhiteSpace(remote)) remote = "origin";
        _ = await _runner.RunAsync(child, cancellationToken, false, null, GitCommandKind.User,
            "fetch", "--no-recurse-submodules", "--", remote);
        await EnsureRetainedAsync(repository.WorkingDirectory, info, cancellationToken);
        await _runner.RunMutationAsync(repository, cancellationToken, "-c", "submodule.recurse=false",
            "submodule", "update", "--remote", "--no-fetch", "--checkout", "--", GitPathValidator.LiteralPathspec(path));
        await EnsureSafeNestedAsync(child, new HashSet<string>(PathComparer()), cancellationToken);
        _ = await _runner.RunAsync(child, cancellationToken, false, null, GitCommandKind.User,
            "submodule", "update", "--init", "--recursive", "--checkout");
    }

    public async Task<IReadOnlyList<SubmoduleUpdateResult>> UpdateFromRemoteAsync(Repository repository,
        IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
    {
        var results = new List<SubmoduleUpdateResult>();
        foreach (var path in paths.Distinct(StringComparer.Ordinal))
        {
            if (cancellationToken.IsCancellationRequested)
            {
                results.Add(new(path, SubmoduleUpdateOutcome.Cancelled));
                continue;
            }
            try
            {
                var before = await RequiredAsync(repository, path, cancellationToken);
                if (!before.IsInitialized)
                {
                    results.Add(new(path, SubmoduleUpdateOutcome.Skipped, "Initialize the submodule first."));
                    continue;
                }
                await UpdateFromRemoteAsync(repository, path, cancellationToken);
                var after = await RequiredAsync(repository, path, cancellationToken);
                results.Add(new(path, before.CurrentCommit == after.CurrentCommit
                    ? SubmoduleUpdateOutcome.AlreadyUpToDate : SubmoduleUpdateOutcome.Updated));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                results.Add(new(path, SubmoduleUpdateOutcome.Cancelled));
            }
            catch (Exception exception)
            {
                results.Add(new(path, SubmoduleUpdateOutcome.Failed, exception.Message));
            }
        }
        return results;
    }

    private async Task EnsureNoIgnoredFilesAsync(string directory, CancellationToken token)
    {
        var ignored = await _runner.RunAsync(directory, token, false,
            "ls-files", "--others", "--ignored", "--exclude-standard", "-z");
        if (!string.IsNullOrEmpty(ignored))
            throw new InvalidOperationException($"Cannot safely switch submodule '{directory}': it contains ignored files.");
    }

    private async Task EnsureRetainedAsync(string directory, SubmoduleInfo info, CancellationToken token,
        bool requireRemote = false)
    {
        if (!info.IsInitialized) return;
        if (!requireRemote && info.Branch is not null) return;
        var child = ResolvePath(directory, info.Path);
        var refs = requireRemote
            ? new[] { "for-each-ref", "--contains", "HEAD", "--format=%(refname)", "refs/remotes" }
            : new[] { "for-each-ref", "--contains", "HEAD", "--format=%(refname)", "refs/heads", "refs/remotes", "refs/tags" };
        var retained = await _runner.RunAsync(child, token, false, refs);
        if (string.IsNullOrWhiteSpace(retained))
            throw new InvalidOperationException($"Cannot change submodule '{info.Path}': its current commit is not retained by {(requireRemote ? "a remote-tracking ref" : "a branch, tag or remote-tracking ref")}. Preserve the commit first.");
    }

    private async Task EnsureSafeNestedAsync(
        string directory, HashSet<string> visited, CancellationToken cancellationToken, bool removing = false)
    {
        if (!visited.Add(Path.GetFullPath(directory))) return;
        foreach (var info in await ReadCoreAsync(directory, cancellationToken))
        {
            if (!info.IsInitialized)
            {
                EnsureSafe(info);
                var uninitialized = ResolvePath(directory, info.Path);
                if (Directory.Exists(uninitialized) && Directory.EnumerateFileSystemEntries(uninitialized).Any())
                    throw new InvalidOperationException($"Uninitialized submodule '{info.Path}' contains local files.");
                continue;
            }
            EnsureSafe(info);
            await EnsureRetainedAsync(directory, info, cancellationToken, requireRemote: removing);
            var child = ResolvePath(directory, info.Path);
            await EnsureNoIgnoredFilesAsync(child, cancellationToken);
            if (removing)
            {
                var status = await _runner.RunAsync(child, cancellationToken, false, "status", "--porcelain=v1", "--ignored", "--untracked-files=all", "--ignore-submodules=none");
                if (!string.IsNullOrWhiteSpace(status))
                    throw new InvalidOperationException($"Nested submodule '{info.Path}' contains local or ignored files.");
            }
            await EnsureSafeNestedAsync(child, visited, cancellationToken, removing);
        }
    }

    private static void EnsureSafe(SubmoduleInfo info)
    {
        if (info.IsConflicted || info.ErrorMessage is not null || info.HasLocalChanges)
            throw new InvalidOperationException(
                $"Cannot update submodule '{info.Path}': " +
                (info.ErrorMessage ?? (info.IsConflicted
                    ? "resolve the gitlink conflict first."
                    : "commit or stash its local changes first.")));
    }

    private async Task<SubmoduleInfo> RequiredAsync(
        Repository repository, string path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        GitPathValidator.ValidateRepositoryRelative(path);
        var infos = await ReadAsync(repository, cancellationToken);
        return infos.SingleOrDefault(info => string.Equals(info.Path, path, StringComparison.Ordinal))
            ?? throw new InvalidOperationException("The path is not a gitlink in the parent index.");
    }

    private static string ResolvePath(string root, string relativePath)
    {
        GitPathValidator.ValidateRepositoryRelative(relativePath);
        return Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
    }

    private static StringComparer PathComparer() =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static List<(string Path, string Commit)> ParseGitlinks(string output)
    {
        // An unresolved gitlink has several index stages and no stage 0.
        // Keep it visible; porcelain v2 supplies the conflict flag.
        var selected = new Dictionary<string, (string Commit, int Priority)>(StringComparer.Ordinal);
        foreach (var record in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = record.IndexOf('\t');
            if (tab < 0) continue;
            var metadata = record[..tab].Split(' ');
            if (metadata.Length != 3 || metadata[0] != "160000") continue;
            if (!int.TryParse(metadata[2], out var stage) || stage is < 0 or > 3) continue;
            var path = record[(tab + 1)..];
            var priority = stage switch { 0 => 4, 2 => 3, 3 => 2, _ => 1 };
            if (!selected.TryGetValue(path, out var previous) || priority > previous.Priority)
                selected[path] = (metadata[1], priority);
        }
        return selected.Select(entry => (entry.Key, entry.Value.Commit)).ToList();
    }

    private sealed record ModuleSettings(string? Url, string? Branch, string? LocalUrl);

    private async Task<Dictionary<string, ModuleSettings>> ReadSettingsAsync(
        string directory, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, ModuleSettings>(StringComparer.Ordinal);
        if (!File.Exists(Path.Combine(directory, ".gitmodules"))) return result;

        var output = await _runner.RunAsync(directory, cancellationToken, false,
            "config", "--null", "--file", ".gitmodules", "--list");
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        var urls = new Dictionary<string, string>(StringComparer.Ordinal);
        var branches = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var record in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = record.IndexOf('\n');
            if (split < 0) continue;
            var key = record[..split];
            var value = record[(split + 1)..];
            if (!key.StartsWith("submodule.", StringComparison.Ordinal)) continue;
            if (key.EndsWith(".path", StringComparison.Ordinal))
                paths[key[10..^5]] = value;
            else if (key.EndsWith(".url", StringComparison.Ordinal))
                urls[key[10..^4]] = value;
            else if (key.EndsWith(".branch", StringComparison.Ordinal))
                branches[key[10..^7]] = value;
        }
        var local = await _runner.RunAsync(directory, cancellationToken, false, "config", "--local", "--null", "--list");
        var localUrls = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var record in local.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = record.IndexOf('\n');
            if (split < 0) continue;
            var key = record[..split];
            if (key.StartsWith("submodule.", StringComparison.Ordinal) && key.EndsWith(".url", StringComparison.Ordinal))
                localUrls[key[10..^4]] = record[(split + 1)..];
        }
        foreach (var (name, path) in paths)
            result[path] = new(urls.GetValueOrDefault(name), branches.GetValueOrDefault(name), localUrls.GetValueOrDefault(name));
        return result;
    }
}
