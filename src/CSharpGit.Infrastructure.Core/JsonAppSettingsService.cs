using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using CSharpGit.Application.Abstractions;

namespace CSharpGit.Infrastructure;

public sealed partial class JsonAppSettingsService : IAppSettingsService
{
    private const int MaxUnpinnedRecentRepositories = 1000;
    private const string FavoritesId = "favorites";
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Converters =
        {
            new TolerantApplicationThemeModeConverter(),
            new TolerantPullStrategyConverter(),
            new TolerantPushToolbarActionConverter(),
            new JsonStringEnumConverter()
        }
    };
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private readonly JsonSettingsFileStore _store;
    private readonly SemaphoreSlim _updateGate = new(1, 1);
    private SettingsState _state;

    public JsonAppSettingsService()
        : this(GetDefaultFilePath())
    {
    }

    internal JsonAppSettingsService(string filePath)
    {
        _store = new JsonSettingsFileStore(filePath);
        _state = LoadSettings();
    }

    public ApplicationThemeMode ThemeMode => Volatile.Read(ref _state).ThemeMode;

    public CommitTimeDisplayMode CommitTimeDisplayMode => Volatile.Read(ref _state).CommitTimeDisplayMode;

    public bool LoggingEnabled => Volatile.Read(ref _state).LoggingEnabled;

    public ApplicationLogLevel LogLevel => Volatile.Read(ref _state).LogLevel;

    public GitConsoleAutoOpenMode GitConsoleAutoOpenMode => Volatile.Read(ref _state).GitConsoleAutoOpenMode;
    public bool ShowGitCommandProgressDialog => Volatile.Read(ref _state).ShowGitCommandProgressDialog;
    public bool AutoCloseSuccessfulGitCommandFeedback => Volatile.Read(ref _state).AutoCloseSuccessfulGitCommandFeedback;
    public int SuccessfulGitCommandFeedbackDurationSeconds => Volatile.Read(ref _state).SuccessfulGitCommandFeedbackDurationSeconds;

    public bool ShowReflog => Volatile.Read(ref _state).ShowReflog;

    public bool AutoSetupRemoteOnPush => Volatile.Read(ref _state).AutoSetupRemoteOnPush;

    public PullStrategy DefaultPullStrategy => Volatile.Read(ref _state).DefaultPullStrategy;

    public PushToolbarAction DefaultPushAction => Volatile.Read(ref _state).DefaultPushAction;

    public bool UpdateSubmodulesAfterPull => Volatile.Read(ref _state).UpdateSubmodulesAfterPull;
    public SubmodulePushPolicy SubmodulePushPolicy => Volatile.Read(ref _state).SubmodulePushPolicy;

    public bool ForcePullAutoStash => Volatile.Read(ref _state).ForcePullAutoStash;

    public bool ShowAuthorAvatars => Volatile.Read(ref _state).ShowAuthorAvatars;

    public bool OnlineAvatarLookupEnabled => Volatile.Read(ref _state).OnlineAvatarLookupEnabled;

    public bool HistoryPerformanceDiagnosticsEnabled => Volatile.Read(ref _state).HistoryPerformanceDiagnosticsEnabled;

    public HistoryRenderingMode HistoryRenderingMode => Volatile.Read(ref _state).HistoryRenderingMode;

    public string DefaultRepositoriesDirectory => Volatile.Read(ref _state).DefaultRepositoriesDirectory;

    public IReadOnlyList<RecentRepositorySettings> RecentRepositories => Volatile.Read(ref _state).RecentRepositories;

    public IReadOnlyList<RepositoryGroupSettings> RepositoryGroups => Volatile.Read(ref _state).RepositoryGroups;
    public bool RecentRepositoriesExpanded => Volatile.Read(ref _state).RecentRepositoriesExpanded;

    public Task SetRecentRepositoriesExpandedAsync(bool expanded, CancellationToken cancellationToken = default) =>
        UpdateAsync(current => current.RecentRepositoriesExpanded == expanded
            ? current : current with { RecentRepositoriesExpanded = expanded }, cancellationToken);

    public RepositoryLauncherSettingsSnapshot RepositoryLauncherSnapshot
    {
        get
        {
            var state = Volatile.Read(ref _state);
            return new RepositoryLauncherSettingsSnapshot(state.RepositoryGroups, state.RecentRepositories);
        }
    }

    public event EventHandler? Changed;

    public Task SetThemeModeAsync(
        ApplicationThemeMode mode,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(typeof(ApplicationThemeMode), mode))
            throw new ArgumentOutOfRangeException(nameof(mode));

        return UpdateAsync(
            current => current.ThemeMode == mode ? current : current with { ThemeMode = mode },
            cancellationToken);
    }

    public Task SetCommitTimeDisplayModeAsync(
        CommitTimeDisplayMode mode,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(typeof(CommitTimeDisplayMode), mode))
            throw new ArgumentOutOfRangeException(nameof(mode));

        return UpdateAsync(
            current => current.CommitTimeDisplayMode == mode
                ? current
                : current with { CommitTimeDisplayMode = mode },
            cancellationToken);
    }

    public Task SetLoggingSettingsAsync(
        bool enabled,
        ApplicationLogLevel level,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(typeof(ApplicationLogLevel), level))
            throw new ArgumentOutOfRangeException(nameof(level));

        return UpdateAsync(
            current => current.LoggingEnabled == enabled && current.LogLevel == level
                ? current
                : current with { LoggingEnabled = enabled, LogLevel = level },
            cancellationToken);
    }

    public Task SetShowGitCommandProgressDialogAsync(bool value, CancellationToken cancellationToken = default) =>
        UpdateAsync(current => current.ShowGitCommandProgressDialog == value
            ? current : current with { ShowGitCommandProgressDialog = value }, cancellationToken);

    public Task SetAutoCloseSuccessfulGitCommandFeedbackAsync(bool value, CancellationToken cancellationToken = default) =>
        UpdateAsync(current => current.AutoCloseSuccessfulGitCommandFeedback == value
            ? current : current with { AutoCloseSuccessfulGitCommandFeedback = value }, cancellationToken);

    public Task SetSuccessfulGitCommandFeedbackDurationSecondsAsync(int seconds, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seconds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(seconds, 30);
        return UpdateAsync(current => current.SuccessfulGitCommandFeedbackDurationSeconds == seconds
            ? current : current with { SuccessfulGitCommandFeedbackDurationSeconds = seconds }, cancellationToken);
    }

    public Task SetGitConsoleAutoOpenModeAsync(
        GitConsoleAutoOpenMode mode,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(typeof(GitConsoleAutoOpenMode), mode))
            throw new ArgumentOutOfRangeException(nameof(mode));

        return UpdateAsync(
            current => current.GitConsoleAutoOpenMode == mode
                ? current
                : current with { GitConsoleAutoOpenMode = mode },
            cancellationToken);
    }

    public Task SetShowReflogAsync(
        bool value,
        CancellationToken cancellationToken = default) =>
        UpdateAsync(
            current => current.ShowReflog == value
                ? current
                : current with { ShowReflog = value },
            cancellationToken);

    public Task SetAutoSetupRemoteOnPushAsync(
        bool value,
        CancellationToken cancellationToken = default) =>
        UpdateAsync(
            current => current.AutoSetupRemoteOnPush == value
                ? current
                : current with { AutoSetupRemoteOnPush = value },
            cancellationToken);

    public Task SetDefaultPullStrategyAsync(
        PullStrategy strategy,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(strategy))
            throw new ArgumentOutOfRangeException(nameof(strategy));
        return UpdateAsync(
            current => current.DefaultPullStrategy == strategy
                ? current
                : current with { DefaultPullStrategy = strategy },
            cancellationToken);
    }

    public Task SetDefaultPushActionAsync(
        PushToolbarAction action,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(action))
            throw new ArgumentOutOfRangeException(nameof(action));
        return UpdateAsync(
            current => current.DefaultPushAction == action
                ? current
                : current with { DefaultPushAction = action },
            cancellationToken);
    }

    public Task SetUpdateSubmodulesAfterPullAsync(bool value, CancellationToken cancellationToken = default) =>
        UpdateAsync(current => current.UpdateSubmodulesAfterPull == value ? current : current with { UpdateSubmodulesAfterPull = value }, cancellationToken);

    public Task SetSubmodulePushPolicyAsync(SubmodulePushPolicy value, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
        return UpdateAsync(current => current.SubmodulePushPolicy == value ? current : current with { SubmodulePushPolicy = value }, cancellationToken);
    }

    public Task SetForcePullAutoStashAsync(
        bool value,
        CancellationToken cancellationToken = default) =>
        UpdateAsync(
            current => current.ForcePullAutoStash == value
                ? current
                : current with { ForcePullAutoStash = value },
            cancellationToken);

    public Task SetShowAuthorAvatarsAsync(
        bool value,
        CancellationToken cancellationToken = default) =>
        UpdateAsync(
            current => current.ShowAuthorAvatars == value
                ? current
                : current with { ShowAuthorAvatars = value },
            cancellationToken);

    public Task SetOnlineAvatarLookupEnabledAsync(
        bool value,
        CancellationToken cancellationToken = default) =>
        UpdateAsync(
            current => current.OnlineAvatarLookupEnabled == value
                ? current
                : current with { OnlineAvatarLookupEnabled = value },
            cancellationToken);

    public Task SetHistoryPerformanceDiagnosticsEnabledAsync(
        bool value,
        CancellationToken cancellationToken = default) =>
        UpdateAsync(
            current => current.HistoryPerformanceDiagnosticsEnabled == value
                ? current
                : current with { HistoryPerformanceDiagnosticsEnabled = value },
            cancellationToken);

    public Task SetHistoryRenderingModeAsync(
        HistoryRenderingMode mode,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(typeof(HistoryRenderingMode), mode))
            throw new ArgumentOutOfRangeException(nameof(mode));

        return UpdateAsync(
            current => current.HistoryRenderingMode == mode
                ? current
                : current with { HistoryRenderingMode = mode },
            cancellationToken);
    }

    public Task SetDefaultRepositoriesDirectoryAsync(
        string directory,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeConfiguredRepositoriesDirectory(directory);
        return UpdateAsync(
            current => string.Equals(
                current.DefaultRepositoriesDirectory,
                normalized,
                PathComparison)
                ? current
                : current with { DefaultRepositoriesDirectory = normalized },
            cancellationToken);
    }

    public Task RecordRecentRepositoryAsync(
        string path,
        string displayName,
        string? lastBranchName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);

        var normalizedPath = NormalizePath(path);
        var normalizedDisplayName = displayName.Trim();
        var normalizedBranchName = string.IsNullOrWhiteSpace(lastBranchName) ? null : lastBranchName.Trim();

        return UpdateAsync(
            current =>
            {
                var existing = current.RecentRepositories.FirstOrDefault(
                    candidate => PathComparer.Equals(candidate.Path, normalizedPath));
                var entry = new RecentRepositorySettings(
                    normalizedPath,
                    normalizedDisplayName,
                    DateTimeOffset.UtcNow,
                    normalizedBranchName,
                    existing?.IsPinned ?? false,
                    existing?.PinnedOrder,
                    existing?.GroupId);
                var updated = current.RecentRepositories
                    .Where(candidate => !PathComparer.Equals(candidate.Path, normalizedPath))
                    .Append(entry);
                return current with { RecentRepositories = NormalizeRecentRepositories(updated, current.RepositoryGroups) };
            },
            cancellationToken);
    }

    public Task UpdateRecentRepositoryBranchAsync(
        string path,
        string? lastBranchName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var normalizedPath = NormalizePath(path);
        var normalizedBranchName = string.IsNullOrWhiteSpace(lastBranchName)
            ? null
            : lastBranchName.Trim();

        return UpdateAsync(
            current =>
            {
                var existing = current.RecentRepositories.FirstOrDefault(
                    candidate => PathComparer.Equals(candidate.Path, normalizedPath));
                if (existing is null
                    || string.Equals(
                        existing.LastBranchName,
                        normalizedBranchName,
                        StringComparison.Ordinal))
                    return current;

                var updated = current.RecentRepositories
                    .Select(candidate => PathComparer.Equals(candidate.Path, normalizedPath)
                        ? candidate with { LastBranchName = normalizedBranchName }
                        : candidate)
                    .ToArray();
                return current with { RecentRepositories = updated };
            },
            cancellationToken);
    }


    public async Task<RepositoryGroupSettings> CreateRepositoryGroupAsync(
        string name, CancellationToken cancellationToken = default)
    {
        var normalizedName = ValidateGroupName(name);
        var created = new RepositoryGroupSettings(Guid.NewGuid().ToString("N"), normalizedName, 0, true);
        await UpdateAsync(current =>
        {
            EnsureUniqueGroupName(current.RepositoryGroups, normalizedName);
            created = created with { Order = current.RepositoryGroups.Count };
            return current with
            {
                RepositoryGroups = Array.AsReadOnly(current.RepositoryGroups.Append(created).ToArray())
            };
        }, cancellationToken).ConfigureAwait(false);
        return created;
    }

    public Task RenameRepositoryGroupAsync(
        string groupId, string name, CancellationToken cancellationToken = default)
    {
        var normalizedName = ValidateGroupName(name);
        return UpdateAsync(current =>
        {
            var group = FindGroup(current, groupId);
            if (group.Name == normalizedName) return current;
            EnsureUniqueGroupName(current.RepositoryGroups, normalizedName, group.Id);
            return current with
            {
                RepositoryGroups = Array.AsReadOnly(current.RepositoryGroups
                    .Select(candidate => candidate.Id == group.Id ? candidate with { Name = normalizedName } : candidate)
                    .ToArray())
            };
        }, cancellationToken);
    }

    public Task DeleteRepositoryGroupAsync(string groupId, CancellationToken cancellationToken = default) =>
        UpdateAsync(current =>
        {
            var group = FindGroup(current, groupId);
            if (group.Id == FavoritesId)
                throw new InvalidOperationException("Favorites cannot be deleted.");

            var groups = current.RepositoryGroups
                .Where(candidate => candidate.Id != group.Id)
                .Select((candidate, index) => candidate with { Order = index })
                .ToArray();
            var appendOffset = current.RecentRepositories.Count(candidate => candidate.IsPinned && candidate.GroupId == FavoritesId);
            var moved = current.RecentRepositories.Select(candidate =>
                candidate.IsPinned && candidate.GroupId == group.Id
                    ? candidate with { GroupId = FavoritesId, PinnedOrder = appendOffset + candidate.PinnedOrder.GetValueOrDefault() }
                    : candidate);
            return current with
            {
                RepositoryGroups = Array.AsReadOnly(groups),
                RecentRepositories = NormalizeRecentRepositories(moved, groups)
            };
        }, cancellationToken);

    public Task MoveRepositoryGroupAsync(string groupId, int newIndex, CancellationToken cancellationToken = default) =>
        UpdateAsync(current =>
        {
            var group = FindGroup(current, groupId);
            if (newIndex < 0 || newIndex >= current.RepositoryGroups.Count)
                throw new ArgumentOutOfRangeException(nameof(newIndex));
            if (group.Order == newIndex) return current;
            var groups = current.RepositoryGroups.ToList();
            groups.RemoveAt(group.Order);
            groups.Insert(newIndex, group);
            return current with
            {
                RepositoryGroups = Array.AsReadOnly(groups
                    .Select((candidate, index) => candidate with { Order = index }).ToArray())
            };
        }, cancellationToken);

    public Task SetRepositoryGroupExpandedAsync(
        string groupId, bool expanded, CancellationToken cancellationToken = default) =>
        UpdateAsync(current =>
        {
            var group = FindGroup(current, groupId);
            if (group.IsExpanded == expanded) return current;
            return current with
            {
                RepositoryGroups = Array.AsReadOnly(current.RepositoryGroups
                    .Select(candidate => candidate.Id == group.Id ? candidate with { IsExpanded = expanded } : candidate)
                    .ToArray())
            };
        }, cancellationToken);

    public Task MoveRecentRepositoryToGroupAsync(
        string path, string groupId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var normalizedPath = NormalizePath(path);
        return UpdateAsync(current =>
        {
            var group = FindGroup(current, groupId);
            var existing = current.RecentRepositories.FirstOrDefault(candidate => PathComparer.Equals(candidate.Path, normalizedPath));
            if (existing is null || existing.IsPinned && existing.GroupId == group.Id) return current;

            var appendIndex = current.RecentRepositories.Count(candidate => candidate.IsPinned && candidate.GroupId == group.Id);
            return current with
            {
                RecentRepositories = NormalizeRecentRepositories(current.RecentRepositories.Select(candidate =>
                    PathComparer.Equals(candidate.Path, normalizedPath)
                        ? candidate with { IsPinned = true, GroupId = group.Id, PinnedOrder = appendIndex }
                        : candidate), current.RepositoryGroups)
            };
        }, cancellationToken);
    }

    public Task SetRecentRepositoryPinnedAsync(
        string path, bool pinned, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var normalizedPath = NormalizePath(path);
        return UpdateAsync(current =>
        {
            var existing = current.RecentRepositories.FirstOrDefault(
                candidate => PathComparer.Equals(candidate.Path, normalizedPath));
            if (existing is null || existing.IsPinned == pinned) return current;
            var appendIndex = current.RecentRepositories.Count(
                candidate => candidate.IsPinned && candidate.GroupId == FavoritesId);
            var updated = current.RecentRepositories.Select(candidate =>
                PathComparer.Equals(candidate.Path, normalizedPath)
                    ? candidate with
                    {
                        IsPinned = pinned,
                        GroupId = pinned ? FavoritesId : null,
                        PinnedOrder = pinned ? appendIndex : null
                    }
                    : candidate);
            return current with { RecentRepositories = NormalizeRecentRepositories(updated, current.RepositoryGroups) };
        }, cancellationToken);
    }

    public Task RemoveRecentRepositoryAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var normalizedPath = NormalizePath(path);

        return UpdateAsync(
            current =>
            {
                var updated = current.RecentRepositories
                    .Where(candidate => !PathComparer.Equals(candidate.Path, normalizedPath))
                    .ToArray();
                return updated.Length == current.RecentRepositories.Count
                    ? current
                    : current with { RecentRepositories = NormalizeRecentRepositories(updated, current.RepositoryGroups) };
            },
            cancellationToken);
    }

    public Task MovePinnedRepositoryAsync(
        string path,
        int newIndex,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var normalizedPath = NormalizePath(path);
        return UpdateAsync(
            current =>
            {
                var existing = current.RecentRepositories.FirstOrDefault(
                    candidate => PathComparer.Equals(candidate.Path, normalizedPath));
                if (existing is not { IsPinned: true }) return current;
                var pinned = current.RecentRepositories
                    .Where(candidate => candidate.IsPinned && candidate.GroupId == existing.GroupId)
                    .OrderBy(candidate => candidate.PinnedOrder ?? int.MaxValue)
                    .ToList();
                var currentIndex = pinned.FindIndex(
                    candidate => PathComparer.Equals(candidate.Path, normalizedPath));
                if (currentIndex < 0) return current;
                if (newIndex < 0 || newIndex >= pinned.Count)
                    throw new ArgumentOutOfRangeException(nameof(newIndex));
                if (currentIndex == newIndex) return current;

                var moving = pinned[currentIndex];
                pinned.RemoveAt(currentIndex);
                pinned.Insert(newIndex, moving);

                var reordered = pinned
                    .Select((candidate, index) => candidate with { PinnedOrder = index })
                    .ToDictionary(candidate => candidate.Path, PathComparer);
                var updated = current.RecentRepositories.Select(
                    candidate => candidate.IsPinned && candidate.GroupId == existing.GroupId
                        ? reordered[candidate.Path] : candidate);
                return current with { RecentRepositories = NormalizeRecentRepositories(updated, current.RepositoryGroups) };
            },
            cancellationToken);
    }

    private async Task UpdateAsync(
        Func<SettingsState, SettingsState> createNext,
        CancellationToken cancellationToken)
    {
        var changed = false;
        await _updateGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Serialize read/modify/write across all processes using the same settings file.
            // Never build a new JSON document from this instance's potentially stale snapshot.
            await using var fileLock = await _store.AcquireWriteLockAsync(cancellationToken).ConfigureAwait(false);
            var previous = Volatile.Read(ref _state);
            var current = LoadSettings(throwOnFailure: true);
            var next = createNext(current);

            if (!ReferenceEquals(current, next))
            {
                await PersistAsync(next, cancellationToken).ConfigureAwait(false);
                Volatile.Write(ref _state, next);
                changed = true;
            }
            else if (!Equivalent(previous, current))
            {
                // Another process already applied this value. Publish the refreshed state
                // without rewriting the file, so existing subscribers observe that change.
                Volatile.Write(ref _state, current);
                changed = true;
            }
        }
        finally
        {
            _updateGate.Release();
        }

        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    private static bool Equivalent(SettingsState left, SettingsState right) =>
        string.Equals(
            JsonSerializer.Serialize(left, SerializerOptions),
            JsonSerializer.Serialize(right, SerializerOptions),
            StringComparison.Ordinal);

    private SettingsState LoadSettings(bool throwOnFailure = false)
    {
        try
        {
            var json = _store.ReadText();
            if (json is null) return SettingsState.Default;
            var document = JsonSerializer.Deserialize<SettingsDocument>(json, SerializerOptions);
            if (document is null)
            {
                if (throwOnFailure) throw new JsonException("Settings JSON document must be an object.");
                return SettingsState.Default;
            }

            var themeMode = Enum.IsDefined(typeof(ApplicationThemeMode), document.ThemeMode)
                ? document.ThemeMode
                : ApplicationThemeMode.System;
            var commitTimeDisplayMode = Enum.IsDefined(typeof(CommitTimeDisplayMode), document.CommitTimeDisplayMode)
                ? document.CommitTimeDisplayMode
                : CommitTimeDisplayMode.Smart;
            var logLevel = document.LogLevel is { } configuredLevel
                           && Enum.IsDefined(typeof(ApplicationLogLevel), configuredLevel)
                ? configuredLevel
                : ApplicationLogLevel.Information;
            var gitConsoleAutoOpenMode = document.GitConsoleAutoOpenMode is { } configuredGitConsoleMode
                                         && Enum.IsDefined(typeof(GitConsoleAutoOpenMode), configuredGitConsoleMode)
                ? configuredGitConsoleMode
                : GitConsoleAutoOpenMode.OnErrors;
            var historyRenderingMode = document.HistoryRenderingMode is { } configuredHistoryRenderingMode
                                       && Enum.IsDefined(typeof(HistoryRenderingMode), configuredHistoryRenderingMode)
                ? configuredHistoryRenderingMode
                : document.HistorySimplifiedRenderingEnabled == true
                    ? HistoryRenderingMode.SubjectOnly
                    : HistoryRenderingMode.Full;
            var defaultRepositoriesDirectory = NormalizePersistedRepositoriesDirectory(
                document.DefaultRepositoriesDirectory);
            var repositoryGroups = NormalizeRepositoryGroups(document.RepositoryGroups);
            var recentRepositories = NormalizeRecentRepositories(ReadRecentRepositories(document.RecentRepositories), repositoryGroups);

            return new SettingsState(
                themeMode,
                commitTimeDisplayMode,
                document.LoggingEnabled,
                logLevel,
                gitConsoleAutoOpenMode,
                document.ShowGitCommandProgressDialog,
                document.AutoCloseSuccessfulGitCommandFeedback,
                document.SuccessfulGitCommandFeedbackDurationSeconds is int seconds && seconds is >= 0 and <= 30 ? seconds : 5,
                document.ShowReflog,
                document.AutoSetupRemoteOnPush,
                document.DefaultPullStrategy,
                document.DefaultPushAction,
                document.ForcePullAutoStash,
                document.UpdateSubmodulesAfterPull,
                Enum.IsDefined(document.SubmodulePushPolicy) ? document.SubmodulePushPolicy : SubmodulePushPolicy.Default,
                document.ShowAuthorAvatars ?? true,
                document.OnlineAvatarLookupEnabled ?? true,
                document.HistoryPerformanceDiagnosticsEnabled,
                historyRenderingMode,
                defaultRepositoriesDirectory,
                recentRepositories,
                repositoryGroups,
                document.RecentRepositoriesExpanded);
        }
        catch (JsonException) when (!throwOnFailure)
        {
            return SettingsState.Default;
        }
        catch (IOException) when (!throwOnFailure)
        {
            return SettingsState.Default;
        }
        catch (UnauthorizedAccessException) when (!throwOnFailure)
        {
            return SettingsState.Default;
        }
    }

    private async Task PersistAsync(
        SettingsState state,
        CancellationToken cancellationToken)
    {
        var document = new SettingsDocument
        {
            ThemeMode = state.ThemeMode,
            CommitTimeDisplayMode = state.CommitTimeDisplayMode,
            LoggingEnabled = state.LoggingEnabled,
            LogLevel = state.LogLevel,
            GitConsoleAutoOpenMode = state.GitConsoleAutoOpenMode,
            ShowGitCommandProgressDialog = state.ShowGitCommandProgressDialog,
            AutoCloseSuccessfulGitCommandFeedback = state.AutoCloseSuccessfulGitCommandFeedback,
            SuccessfulGitCommandFeedbackDurationSeconds = state.SuccessfulGitCommandFeedbackDurationSeconds,
            ShowReflog = state.ShowReflog,
            AutoSetupRemoteOnPush = state.AutoSetupRemoteOnPush,
            DefaultPullStrategy = state.DefaultPullStrategy,
            DefaultPushAction = state.DefaultPushAction,
            ForcePullAutoStash = state.ForcePullAutoStash,
            UpdateSubmodulesAfterPull = state.UpdateSubmodulesAfterPull,
            SubmodulePushPolicy = state.SubmodulePushPolicy,
            ShowAuthorAvatars = state.ShowAuthorAvatars,
            OnlineAvatarLookupEnabled = state.OnlineAvatarLookupEnabled,
            HistoryPerformanceDiagnosticsEnabled = state.HistoryPerformanceDiagnosticsEnabled,
            HistoryRenderingMode = state.HistoryRenderingMode,
            DefaultRepositoriesDirectory = state.DefaultRepositoriesDirectory,
            RecentRepositories = JsonSerializer.SerializeToElement(state.RecentRepositories, SerializerOptions),
            RepositoryGroups = JsonSerializer.SerializeToElement(state.RepositoryGroups, SerializerOptions),
            RecentRepositoriesExpanded = state.RecentRepositoriesExpanded
        };
        var json = JsonSerializer.Serialize(document, SerializerOptions);
        await _store.WriteAtomicAsync(json, cancellationToken).ConfigureAwait(false);
    }


    private sealed record SettingsState(
        ApplicationThemeMode ThemeMode,
        CommitTimeDisplayMode CommitTimeDisplayMode,
        bool LoggingEnabled,
        ApplicationLogLevel LogLevel,
        GitConsoleAutoOpenMode GitConsoleAutoOpenMode,
        bool ShowGitCommandProgressDialog,
        bool AutoCloseSuccessfulGitCommandFeedback,
        int SuccessfulGitCommandFeedbackDurationSeconds,
        bool ShowReflog,
        bool AutoSetupRemoteOnPush,
        PullStrategy DefaultPullStrategy,
        PushToolbarAction DefaultPushAction,
        bool ForcePullAutoStash,
        bool UpdateSubmodulesAfterPull,
        SubmodulePushPolicy SubmodulePushPolicy,
        bool ShowAuthorAvatars,
        bool OnlineAvatarLookupEnabled,
        bool HistoryPerformanceDiagnosticsEnabled,
        HistoryRenderingMode HistoryRenderingMode,
        string DefaultRepositoriesDirectory,
        IReadOnlyList<RecentRepositorySettings> RecentRepositories,
        IReadOnlyList<RepositoryGroupSettings> RepositoryGroups,
        bool RecentRepositoriesExpanded)
    {
        public static SettingsState Default { get; } = new(
            ApplicationThemeMode.System,
            CommitTimeDisplayMode.Smart,
            false,
            ApplicationLogLevel.Information,
            GitConsoleAutoOpenMode.OnErrors,
            false,
            false,
            5,
            false,
            false,
            PullStrategy.FastForwardOnly,
            PushToolbarAction.Push,
            false,
            false,
            SubmodulePushPolicy.Default,
            true,
            true,
            false,
            HistoryRenderingMode.Full,
            GetDefaultRepositoriesDirectory(),
            Array.AsReadOnly(Array.Empty<RecentRepositorySettings>()),
            Array.AsReadOnly(new[] { new RepositoryGroupSettings(FavoritesId, "Favorites", 0, true) }),
            true);
    }

    private sealed class SettingsDocument
    {
        public ApplicationThemeMode ThemeMode { get; init; } = ApplicationThemeMode.System;
        public CommitTimeDisplayMode CommitTimeDisplayMode { get; init; } = CommitTimeDisplayMode.Smart;
        public bool LoggingEnabled { get; init; }
        public ApplicationLogLevel? LogLevel { get; init; }
        public GitConsoleAutoOpenMode? GitConsoleAutoOpenMode { get; init; }
        public bool ShowGitCommandProgressDialog { get; init; }
        public bool AutoCloseSuccessfulGitCommandFeedback { get; init; }
        public int? SuccessfulGitCommandFeedbackDurationSeconds { get; init; }
        public bool ShowReflog { get; init; }
        public bool AutoSetupRemoteOnPush { get; init; }
        public PullStrategy DefaultPullStrategy { get; init; } = PullStrategy.FastForwardOnly;
        public PushToolbarAction DefaultPushAction { get; init; } = PushToolbarAction.Push;
        public bool ForcePullAutoStash { get; init; }
        public bool UpdateSubmodulesAfterPull { get; init; }
        public SubmodulePushPolicy SubmodulePushPolicy { get; init; }
        public bool? ShowAuthorAvatars { get; init; }
        public bool? OnlineAvatarLookupEnabled { get; init; }
        public bool HistoryPerformanceDiagnosticsEnabled { get; init; }
        public HistoryRenderingMode? HistoryRenderingMode { get; init; }
        public string? DefaultRepositoriesDirectory { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? HistorySimplifiedRenderingEnabled { get; init; }
        public JsonElement RecentRepositories { get; init; }
        public JsonElement RepositoryGroups { get; init; }
        public bool RecentRepositoriesExpanded { get; init; } = true;
    }

    private sealed class TolerantPullStrategyConverter : JsonConverter<PullStrategy>
    {
        public override PullStrategy Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                var name = reader.GetString();
                if (string.Equals(name, "GitConfiguration", StringComparison.Ordinal))
                    return PullStrategy.FastForwardOnly;
                if (Enum.TryParse<PullStrategy>(name, false, out var strategy)
                    && Enum.IsDefined(strategy))
                    return strategy;
            }
            if (reader.TokenType == JsonTokenType.Number
                && reader.TryGetInt32(out var value)
                && Enum.IsDefined(typeof(PullStrategy), value))
                return (PullStrategy)value;
            if (reader.TokenType is not JsonTokenType.String and not JsonTokenType.Number and not JsonTokenType.Null)
            {
                using var _ = JsonDocument.ParseValue(ref reader);
            }
            return PullStrategy.FastForwardOnly;
        }

        public override void Write(
            Utf8JsonWriter writer,
            PullStrategy value,
            JsonSerializerOptions options) =>
            writer.WriteStringValue((Enum.IsDefined(value) ? value : PullStrategy.FastForwardOnly).ToString());
    }

    private sealed class TolerantPushToolbarActionConverter : JsonConverter<PushToolbarAction>
    {
        public override PushToolbarAction Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String
                && Enum.TryParse<PushToolbarAction>(reader.GetString(), false, out var action)
                && Enum.IsDefined(action))
                return action;
            if (reader.TokenType == JsonTokenType.Number
                && reader.TryGetInt32(out var value)
                && Enum.IsDefined(typeof(PushToolbarAction), value))
                return (PushToolbarAction)value;
            if (reader.TokenType is not JsonTokenType.String and not JsonTokenType.Number and not JsonTokenType.Null)
            {
                using var _ = JsonDocument.ParseValue(ref reader);
            }
            return PushToolbarAction.Push;
        }

        public override void Write(
            Utf8JsonWriter writer,
            PushToolbarAction value,
            JsonSerializerOptions options) =>
            writer.WriteStringValue((Enum.IsDefined(value) ? value : PushToolbarAction.Push).ToString());
    }

    private sealed class TolerantApplicationThemeModeConverter : JsonConverter<ApplicationThemeMode>
    {
        public override ApplicationThemeMode Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                var value = reader.GetString();
                if (Enum.TryParse<ApplicationThemeMode>(value, false, out var mode)
                    && Enum.IsDefined(typeof(ApplicationThemeMode), mode))
                    return mode;
                return ApplicationThemeMode.System;
            }

            if (reader.TokenType != JsonTokenType.Null)
            {
                using var _ = JsonDocument.ParseValue(ref reader);
            }
            return ApplicationThemeMode.System;
        }

        public override void Write(
            Utf8JsonWriter writer,
            ApplicationThemeMode value,
            JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
    }
}
