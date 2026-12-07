using System.ComponentModel;
using System.Runtime.CompilerServices;
using CSharpGit.Application.Abstractions;
using CSharpGit.Presentation.Threading;

namespace CSharpGit.Presentation.ViewModels;

public sealed record ApplicationThemeOption(
    ApplicationThemeMode Mode,
    string Label);

public sealed record CommitTimeModeOption(
    CommitTimeDisplayMode Mode,
    string Label,
    string Description,
    string Example);

public sealed record ApplicationLogLevelOption(
    ApplicationLogLevel Level,
    string Label,
    string Description);

public sealed record GitConsoleAutoOpenOption(
    GitConsoleAutoOpenMode Mode,
    string Label,
    string Description);

public sealed record HistoryRenderingModeOption(
    HistoryRenderingMode Mode,
    string Label,
    string Description);

public sealed record PullStrategyOption(PullStrategy Strategy, string Label);
public sealed record SubmodulePushPolicyOption(SubmodulePushPolicy Policy, string Label);

public sealed class SettingsViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly IAppSettingsService _settings;
    private readonly IUiDispatcher _uiDispatcher;
    private ApplicationThemeOption _selectedThemeMode;
    private CommitTimeModeOption _selectedCommitTimeMode;
    private bool _loggingEnabled;
    private ApplicationLogLevelOption _selectedLogLevel;
    private GitConsoleAutoOpenOption _selectedGitConsoleAutoOpenMode;
    private bool _showGitCommandProgressDialog;
    private bool _autoCloseSuccessfulGitCommandFeedback;
    private double _successfulGitCommandFeedbackDurationSeconds;
    private bool _autoSetupRemoteOnPush;
    private PullStrategyOption _selectedPullStrategy;
    private bool _forcePullAutoStash;
    private bool _updateSubmodulesAfterPull;
    private SubmodulePushPolicyOption _selectedSubmodulePushPolicy;
    private bool _showAuthorAvatars;
    private bool _onlineAvatarLookupEnabled;
    private bool _historyPerformanceDiagnosticsEnabled;
    private HistoryRenderingModeOption _selectedHistoryRenderingMode;
    private string _defaultRepositoriesDirectory;
    private int _disposed;
    private int _synchronizingFromSettings;

    internal SettingsViewModel(
        IAppSettingsService settings,
        IUiDispatcher uiDispatcher)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));

        ThemeModes =
        [
            new(ApplicationThemeMode.System, "System"),
            new(ApplicationThemeMode.Light, "Light"),
            new(ApplicationThemeMode.Dark, "Dark")
        ];

        CommitTimeModes =
        [
            new(
                CommitTimeDisplayMode.Smart,
                "Smart (recommended)",
                "Recent commits use relative time. After 30 days, calendar dates are used.",
                "3 hours ago  →  Sep 1  →  Aug 17, 2025"),
            new(
                CommitTimeDisplayMode.Relative,
                "Relative",
                "Always show the age of the commit.",
                "3 hours ago  ·  12 days ago  ·  8 months ago"),
            new(
                CommitTimeDisplayMode.Absolute,
                "Absolute",
                "Always show local date and time.",
                "2026-09-09 12:08")
        ];

        LogLevels =
        [
            new(ApplicationLogLevel.Trace, "Trace", "Maximum detail for diagnosing difficult problems."),
            new(ApplicationLogLevel.Debug, "Debug", "Detailed diagnostic information."),
            new(ApplicationLogLevel.Information, "Information", "Normal application activity. Recommended default."),
            new(ApplicationLogLevel.Warning, "Warning", "Warnings and errors only."),
            new(ApplicationLogLevel.Error, "Error", "Errors and critical failures only."),
            new(ApplicationLogLevel.Critical, "Critical", "Only critical failures.")
        ];

        GitConsoleAutoOpenModes =
        [
            new(GitConsoleAutoOpenMode.OnErrors, "On errors", "Open when a user Git command fails."),
            new(GitConsoleAutoOpenMode.Always, "Always", "Open when a user Git command starts."),
            new(GitConsoleAutoOpenMode.Never, "Never", "Open only when requested manually.")
        ];

        HistoryRenderingModes =
        [
            new(HistoryRenderingMode.SubjectOnly, "1 — Subject only", "Commit subject only. Minimal History row baseline."),
            new(HistoryRenderingMode.TextColumns, "2 — Text columns", "Subject, author, authored time and hash as simple text. No graph, references or avatar."),
            new(HistoryRenderingMode.TextAndGraph, "3 — Text + graph", "Text columns plus Commit Graph. No references or avatar."),
            new(HistoryRenderingMode.TextGraphAndReferences, "4 — Text + graph + references", "Adds reflog and reference badges. No avatar; authored time remains a simple TextBlock."),
            new(HistoryRenderingMode.Full, "5 — Full production", "Current production History row, including references, author avatar and CommitTimeText.")
        ];

        PullStrategies =
        [
            new(PullStrategy.FastForwardOnly, "Fast-forward only"),
            new(PullStrategy.Merge, "Merge"),
            new(PullStrategy.Rebase, "Rebase")
        ];

        SubmodulePushPolicies =
        [
            new(SubmodulePushPolicy.Default, "Default (Git configuration)"),
            new(SubmodulePushPolicy.Check, "Check"),
            new(SubmodulePushPolicy.OnDemand, "On demand (may push multiple repositories)")
        ];
        _updateSubmodulesAfterPull = _settings.UpdateSubmodulesAfterPull;
        _selectedSubmodulePushPolicy = FindSubmodulePushPolicy(_settings.SubmodulePushPolicy);
        _selectedPullStrategy = FindPullStrategy(_settings.DefaultPullStrategy);
        _forcePullAutoStash = _settings.ForcePullAutoStash;
        _selectedThemeMode = FindThemeMode(_settings.ThemeMode);
        _selectedCommitTimeMode = FindCommitTimeMode(_settings.CommitTimeDisplayMode);
        _loggingEnabled = _settings.LoggingEnabled;
        _selectedLogLevel = FindLogLevel(_settings.LogLevel);
        _selectedGitConsoleAutoOpenMode = FindGitConsoleMode(_settings.GitConsoleAutoOpenMode);
        _showGitCommandProgressDialog = _settings.ShowGitCommandProgressDialog;
        _autoCloseSuccessfulGitCommandFeedback = _settings.AutoCloseSuccessfulGitCommandFeedback;
        _successfulGitCommandFeedbackDurationSeconds = _settings.SuccessfulGitCommandFeedbackDurationSeconds;
        _autoSetupRemoteOnPush = _settings.AutoSetupRemoteOnPush;
        _showAuthorAvatars = _settings.ShowAuthorAvatars;
        _onlineAvatarLookupEnabled = _settings.OnlineAvatarLookupEnabled;
        _historyPerformanceDiagnosticsEnabled = _settings.HistoryPerformanceDiagnosticsEnabled;
        _selectedHistoryRenderingMode = FindHistoryRenderingMode(_settings.HistoryRenderingMode);
        _defaultRepositoriesDirectory = _settings.DefaultRepositoriesDirectory;

        _settings.Changed += Settings_Changed;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<ApplicationThemeOption> ThemeModes { get; }

    public ApplicationThemeOption SelectedThemeMode
    {
        get => _selectedThemeMode;
        set
        {
            if (Equals(_selectedThemeMode, value)) return;
            _selectedThemeMode = value;
            Notify();
        }
    }

    public IReadOnlyList<CommitTimeModeOption> CommitTimeModes { get; }

    public CommitTimeModeOption SelectedCommitTimeMode
    {
        get => _selectedCommitTimeMode;
        set
        {
            if (Equals(_selectedCommitTimeMode, value)) return;
            _selectedCommitTimeMode = value;
            Notify();
        }
    }

    public IReadOnlyList<ApplicationLogLevelOption> LogLevels { get; }

    public bool LoggingEnabled
    {
        get => _loggingEnabled;
        set
        {
            if (_loggingEnabled == value) return;
            _loggingEnabled = value;
            Notify();
            Notify(nameof(CanConfigureLogLevel));
        }
    }

    public ApplicationLogLevelOption SelectedLogLevel
    {
        get => _selectedLogLevel;
        set
        {
            if (Equals(_selectedLogLevel, value)) return;
            _selectedLogLevel = value;
            Notify();
        }
    }

    public IReadOnlyList<GitConsoleAutoOpenOption> GitConsoleAutoOpenModes { get; }

    public GitConsoleAutoOpenOption SelectedGitConsoleAutoOpenMode
    {
        get => _selectedGitConsoleAutoOpenMode;
        set
        {
            if (Equals(_selectedGitConsoleAutoOpenMode, value)) return;
            _selectedGitConsoleAutoOpenMode = value;
            Notify();
        }
    }

    public bool ShowGitCommandProgressDialog
    {
        get => _showGitCommandProgressDialog;
        set
        {
            if (_showGitCommandProgressDialog == value) return;
            _showGitCommandProgressDialog = value;
            Notify();
            Notify(nameof(CanConfigureGitCommandFeedbackAutoClose));
            Notify(nameof(CanConfigureGitCommandFeedbackDuration));
        }
    }

    public bool AutoCloseSuccessfulGitCommandFeedback
    {
        get => _autoCloseSuccessfulGitCommandFeedback;
        set
        {
            if (_autoCloseSuccessfulGitCommandFeedback == value) return;
            _autoCloseSuccessfulGitCommandFeedback = value;
            Notify();
            Notify(nameof(CanConfigureGitCommandFeedbackDuration));
        }
    }

    public double SuccessfulGitCommandFeedbackDurationSeconds
    {
        get => _successfulGitCommandFeedbackDurationSeconds;
        set { if (_successfulGitCommandFeedbackDurationSeconds == value) return; _successfulGitCommandFeedbackDurationSeconds = value; Notify(); }
    }

    public IReadOnlyList<PullStrategyOption> PullStrategies { get; }

    public PullStrategyOption SelectedPullStrategy
    {
        get => _selectedPullStrategy;
        set
        {
            if (Equals(_selectedPullStrategy, value)) return;
            _selectedPullStrategy = value;
            Notify();
        }
    }

    public IReadOnlyList<SubmodulePushPolicyOption> SubmodulePushPolicies { get; }
    private SubmodulePushPolicyOption FindSubmodulePushPolicy(SubmodulePushPolicy policy) =>
        SubmodulePushPolicies.FirstOrDefault(option => option.Policy == policy) ?? SubmodulePushPolicies[0];

    public SubmodulePushPolicyOption SelectedSubmodulePushPolicy
    {
        get => _selectedSubmodulePushPolicy;
        set
        {
            if (Equals(_selectedSubmodulePushPolicy, value)) return;
            _selectedSubmodulePushPolicy = value;
            Notify();
        }
    }

    public bool UpdateSubmodulesAfterPull
    {
        get => _updateSubmodulesAfterPull;
        set
        {
            if (_updateSubmodulesAfterPull == value) return;
            _updateSubmodulesAfterPull = value;
            Notify();
        }
    }

    public async Task ApplyUpdateSubmodulesAfterPullAsync(bool value, CancellationToken cancellationToken = default)
    {
        UpdateSubmodulesAfterPull = value;
        try { await _settings.SetUpdateSubmodulesAfterPullAsync(value, cancellationToken); }
        catch { await SyncFromSettingsAfterFailureAsync(); throw; }
    }

    public async Task ApplySubmodulePushPolicyAsync(SubmodulePushPolicyOption option, CancellationToken cancellationToken = default)
    {
        SelectedSubmodulePushPolicy = option;
        try { await _settings.SetSubmodulePushPolicyAsync(option.Policy, cancellationToken); }
        catch { await SyncFromSettingsAfterFailureAsync(); throw; }
    }

    public bool ForcePullAutoStash
    {
        get => _forcePullAutoStash;
        set
        {
            if (_forcePullAutoStash == value) return;
            _forcePullAutoStash = value;
            Notify();
        }
    }

    public bool AutoSetupRemoteOnPush
    {
        get => _autoSetupRemoteOnPush;
        set
        {
            if (_autoSetupRemoteOnPush == value) return;
            _autoSetupRemoteOnPush = value;
            Notify();
        }
    }

    public bool ShowAuthorAvatars
    {
        get => _showAuthorAvatars;
        set
        {
            if (_showAuthorAvatars == value) return;
            _showAuthorAvatars = value;
            Notify();
            Notify(nameof(CanConfigureOnlineAvatars));
        }
    }

    public bool OnlineAvatarLookupEnabled
    {
        get => _onlineAvatarLookupEnabled;
        set
        {
            if (_onlineAvatarLookupEnabled == value) return;
            _onlineAvatarLookupEnabled = value;
            Notify();
        }
    }

    public bool HistoryPerformanceDiagnosticsEnabled
    {
        get => _historyPerformanceDiagnosticsEnabled;
        set
        {
            if (_historyPerformanceDiagnosticsEnabled == value) return;
            _historyPerformanceDiagnosticsEnabled = value;
            Notify();
        }
    }

    public IReadOnlyList<HistoryRenderingModeOption> HistoryRenderingModes { get; }

    public HistoryRenderingModeOption SelectedHistoryRenderingMode
    {
        get => _selectedHistoryRenderingMode;
        set
        {
            if (Equals(_selectedHistoryRenderingMode, value)) return;
            _selectedHistoryRenderingMode = value;
            Notify();
            Notify(nameof(IsNonProductionHistoryRenderingMode));
            Notify(nameof(HistoryRenderingModeNotice));
        }
    }

    public bool CanConfigureOnlineAvatars => ShowAuthorAvatars;

    public bool CanConfigureLogLevel => LoggingEnabled;

    public bool CanConfigureGitCommandFeedbackAutoClose => ShowGitCommandProgressDialog;

    public bool CanConfigureGitCommandFeedbackDuration =>
        ShowGitCommandProgressDialog && AutoCloseSuccessfulGitCommandFeedback;

    public bool IsNonProductionHistoryRenderingMode =>
        SelectedHistoryRenderingMode.Mode != HistoryRenderingMode.Full;

    public string HistoryRenderingModeNotice =>
        IsNonProductionHistoryRenderingMode
            ? $"Active: {SelectedHistoryRenderingMode.Label}. This changes the History display."
            : string.Empty;

    public string DefaultRepositoriesDirectory
    {
        get => _defaultRepositoriesDirectory;
        set
        {
            var next = value ?? string.Empty;
            if (string.Equals(_defaultRepositoriesDirectory, next, StringComparison.Ordinal))
                return;
            _defaultRepositoriesDirectory = next;
            Notify();
        }
    }

    internal bool IsSynchronizingFromSettings =>
        Volatile.Read(ref _synchronizingFromSettings) != 0;

    public async Task ApplyThemeModeAsync(
        ApplicationThemeOption option,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(option);
        SelectedThemeMode = option;
        try
        {
            await _settings.SetThemeModeAsync(option.Mode, cancellationToken);
        }
        catch
        {
            await SyncFromSettingsAfterFailureAsync();
            throw;
        }
    }

    public async Task ApplyCommitTimeModeAsync(
        CommitTimeModeOption option,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(option);
        SelectedCommitTimeMode = option;
        try
        {
            await _settings.SetCommitTimeDisplayModeAsync(option.Mode, cancellationToken);
        }
        catch
        {
            await SyncFromSettingsAfterFailureAsync();
            throw;
        }
    }

    public async Task ApplyLoggingSettingsAsync(
        bool enabled,
        ApplicationLogLevelOption option,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(option);
        LoggingEnabled = enabled;
        SelectedLogLevel = option;
        try
        {
            await _settings.SetLoggingSettingsAsync(enabled, option.Level, cancellationToken);
        }
        catch
        {
            await SyncFromSettingsAfterFailureAsync();
            throw;
        }
    }

    public async Task ApplyShowGitCommandProgressDialogAsync(bool value, CancellationToken cancellationToken = default)
    {
        ShowGitCommandProgressDialog = value;
        try { await _settings.SetShowGitCommandProgressDialogAsync(value, cancellationToken); }
        catch { await SyncFromSettingsAfterFailureAsync(); throw; }
    }

    public async Task ApplyAutoCloseSuccessfulGitCommandFeedbackAsync(bool value, CancellationToken cancellationToken = default)
    {
        AutoCloseSuccessfulGitCommandFeedback = value;
        try { await _settings.SetAutoCloseSuccessfulGitCommandFeedbackAsync(value, cancellationToken); }
        catch { await SyncFromSettingsAfterFailureAsync(); throw; }
    }

    public async Task ApplySuccessfulGitCommandFeedbackDurationSecondsAsync(int seconds, CancellationToken cancellationToken = default)
    {
        SuccessfulGitCommandFeedbackDurationSeconds = seconds;
        try { await _settings.SetSuccessfulGitCommandFeedbackDurationSecondsAsync(seconds, cancellationToken); }
        catch { await SyncFromSettingsAfterFailureAsync(); throw; }
    }

    public async Task ApplyGitConsoleAutoOpenModeAsync(
        GitConsoleAutoOpenOption option,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(option);
        SelectedGitConsoleAutoOpenMode = option;
        try
        {
            await _settings.SetGitConsoleAutoOpenModeAsync(option.Mode, cancellationToken);
        }
        catch
        {
            await SyncFromSettingsAfterFailureAsync();
            throw;
        }
    }

    public async Task ApplyAutoSetupRemoteOnPushAsync(
        bool value,
        CancellationToken cancellationToken = default)
    {
        AutoSetupRemoteOnPush = value;
        try
        {
            await _settings.SetAutoSetupRemoteOnPushAsync(value, cancellationToken);
        }
        catch
        {
            await SyncFromSettingsAfterFailureAsync();
            throw;
        }
    }

    public async Task ApplyPullStrategyAsync(
        PullStrategyOption option,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(option);
        SelectedPullStrategy = option;
        try
        {
            await _settings.SetDefaultPullStrategyAsync(option.Strategy, cancellationToken);
        }
        catch
        {
            await SyncFromSettingsAfterFailureAsync();
            throw;
        }
    }

    public async Task ApplyForcePullAutoStashAsync(
        bool value,
        CancellationToken cancellationToken = default)
    {
        ForcePullAutoStash = value;
        try
        {
            await _settings.SetForcePullAutoStashAsync(value, cancellationToken);
        }
        catch
        {
            await SyncFromSettingsAfterFailureAsync();
            throw;
        }
    }

    public async Task ApplyShowAuthorAvatarsAsync(
        bool value,
        CancellationToken cancellationToken = default)
    {
        ShowAuthorAvatars = value;
        try
        {
            await _settings.SetShowAuthorAvatarsAsync(value, cancellationToken);
        }
        catch
        {
            await SyncFromSettingsAfterFailureAsync();
            throw;
        }
    }

    public async Task ApplyOnlineAvatarLookupEnabledAsync(
        bool value,
        CancellationToken cancellationToken = default)
    {
        OnlineAvatarLookupEnabled = value;
        try
        {
            await _settings.SetOnlineAvatarLookupEnabledAsync(value, cancellationToken);
        }
        catch
        {
            await SyncFromSettingsAfterFailureAsync();
            throw;
        }
    }

    public async Task ApplyHistoryPerformanceDiagnosticsEnabledAsync(
        bool value,
        CancellationToken cancellationToken = default)
    {
        HistoryPerformanceDiagnosticsEnabled = value;
        try
        {
            await _settings.SetHistoryPerformanceDiagnosticsEnabledAsync(value, cancellationToken);
        }
        catch
        {
            await SyncFromSettingsAfterFailureAsync();
            throw;
        }
    }

    public async Task ApplyHistoryRenderingModeAsync(
        HistoryRenderingModeOption option,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(option);
        SelectedHistoryRenderingMode = option;
        try
        {
            await _settings.SetHistoryRenderingModeAsync(option.Mode, cancellationToken);
        }
        catch
        {
            await SyncFromSettingsAfterFailureAsync();
            throw;
        }
    }

    public Task RestoreFullHistoryRenderingModeAsync(CancellationToken cancellationToken = default) =>
        ApplyHistoryRenderingModeAsync(
            HistoryRenderingModes.First(option => option.Mode == HistoryRenderingMode.Full),
            cancellationToken);

    public async Task ApplyDefaultRepositoriesDirectoryAsync(
        string directory,
        CancellationToken cancellationToken = default)
    {
        DefaultRepositoriesDirectory = directory;
        try
        {
            await _settings.SetDefaultRepositoriesDirectoryAsync(
                directory,
                cancellationToken);
        }
        catch
        {
            await SyncFromSettingsAfterFailureAsync();
            throw;
        }
    }

    private void Settings_Changed(object? sender, EventArgs e)
    {
        if (IsDisposed) return;

        if (_uiDispatcher.HasThreadAccess)
        {
            SyncFromSettings();
            return;
        }

        _uiDispatcher.TryEnqueue(() =>
        {
            if (!IsDisposed)
                SyncFromSettings();
        });
    }

    private void SyncFromSettings()
    {
        if (IsDisposed) return;

        Interlocked.Increment(ref _synchronizingFromSettings);
        try
        {
            SelectedThemeMode = FindThemeMode(_settings.ThemeMode);
            SelectedCommitTimeMode = FindCommitTimeMode(_settings.CommitTimeDisplayMode);
            LoggingEnabled = _settings.LoggingEnabled;
            SelectedLogLevel = FindLogLevel(_settings.LogLevel);
            SelectedGitConsoleAutoOpenMode = FindGitConsoleMode(_settings.GitConsoleAutoOpenMode);
            ShowGitCommandProgressDialog = _settings.ShowGitCommandProgressDialog;
            AutoCloseSuccessfulGitCommandFeedback = _settings.AutoCloseSuccessfulGitCommandFeedback;
            SuccessfulGitCommandFeedbackDurationSeconds = _settings.SuccessfulGitCommandFeedbackDurationSeconds;
            AutoSetupRemoteOnPush = _settings.AutoSetupRemoteOnPush;
            SelectedPullStrategy = FindPullStrategy(_settings.DefaultPullStrategy);
            ForcePullAutoStash = _settings.ForcePullAutoStash;
            UpdateSubmodulesAfterPull = _settings.UpdateSubmodulesAfterPull;
            SelectedSubmodulePushPolicy = FindSubmodulePushPolicy(_settings.SubmodulePushPolicy);
            ShowAuthorAvatars = _settings.ShowAuthorAvatars;
            OnlineAvatarLookupEnabled = _settings.OnlineAvatarLookupEnabled;
            HistoryPerformanceDiagnosticsEnabled = _settings.HistoryPerformanceDiagnosticsEnabled;
            SelectedHistoryRenderingMode = FindHistoryRenderingMode(_settings.HistoryRenderingMode);
            DefaultRepositoriesDirectory = _settings.DefaultRepositoriesDirectory;
        }
        finally
        {
            Interlocked.Decrement(ref _synchronizingFromSettings);
        }
    }

    private async Task SyncFromSettingsAfterFailureAsync()
    {
        if (IsDisposed) return;

        if (_uiDispatcher.HasThreadAccess)
        {
            SyncFromSettings();
            return;
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_uiDispatcher.TryEnqueue(() =>
            {
                try
                {
                    if (!IsDisposed)
                        SyncFromSettings();
                    completion.SetResult();
                }
                catch (Exception exception)
                {
                    completion.SetException(exception);
                }
            }))
            return;

        await completion.Task;
    }

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    private PullStrategyOption FindPullStrategy(PullStrategy strategy) =>
        PullStrategies.First(option => option.Strategy == strategy);

    private ApplicationThemeOption FindThemeMode(ApplicationThemeMode mode) =>
        ThemeModes.First(option => option.Mode == mode);

    private CommitTimeModeOption FindCommitTimeMode(CommitTimeDisplayMode mode) =>
        CommitTimeModes.First(option => option.Mode == mode);

    private ApplicationLogLevelOption FindLogLevel(ApplicationLogLevel level) =>
        LogLevels.First(option => option.Level == level);

    private GitConsoleAutoOpenOption FindGitConsoleMode(GitConsoleAutoOpenMode mode) =>
        GitConsoleAutoOpenModes.First(option => option.Mode == mode);

    private HistoryRenderingModeOption FindHistoryRenderingMode(HistoryRenderingMode mode) =>
        HistoryRenderingModes.First(option => option.Mode == mode);

    private void Notify([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _settings.Changed -= Settings_Changed;
    }
}
