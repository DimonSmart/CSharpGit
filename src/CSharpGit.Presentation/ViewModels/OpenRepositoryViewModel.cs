using System.ComponentModel;
using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using CSharpGit.Application.Abstractions;
using CSharpGit.Application.Exceptions;
using CSharpGit.Domain;
using CSharpGit.Presentation.Threading;
using Microsoft.Extensions.Logging;

namespace CSharpGit.Presentation.ViewModels;

public sealed partial class OpenRepositoryViewModel : INotifyPropertyChanged, IDisposable, IUserGitOperationAdmission
{
    private readonly IFolderPicker _folderPicker;
    private readonly IRepositoryService _repositoryService;
    private readonly ILogger<OpenRepositoryViewModel> _logger;
    private readonly IRepositoryStateService _stateService;
    private readonly IAppearanceSettings _settings;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly AsyncCommand _openRepositoryCommand;
    private Repository? _repository;
    private RepositorySessionLifetime? _repositoryLifetime;
    private RepositoryRefreshFlight? _repositoryRefreshFlight;
    private long _repositoryGeneration;
    private string? _errorMessage;
    private bool _publishedBusy;
    private int _busyOperations;
    private bool _isMutating;
    private int _repositoryChangeInProgress;
    private readonly SemaphoreSlim _mutationGate = new(1, 1);
    private int _disposed;
    private int _scopeOwnsChildren;
    private string _headDisplay = string.Empty;
    private string? _currentBranchName;
    private string? _currentHeadCommit;
    private bool _isDetachedHead;
    private bool? _headExists;
    private readonly DisplayedWorkingTreeBaseline _displayedWorkingTreeBaseline = new();
    internal event Action<Repository>? RepositoryStateRefreshStarting;
    internal event Action<Repository>? RepositoryStateRefreshCompleted;
    internal event Action<Repository>? RepositoryMutationCompleted;
    internal Func<Repository, bool>? ConsumeRacedRefreshRetry { get; set; }

    public OpenRepositoryViewModel(
        IFolderPicker folderPicker,
        IRepositoryService repositoryService,
        IRepositoryStateService stateService,
        WorkingTreeViewModel workingTreeViewModel,
        BranchesViewModel branchesViewModel,
        TagsViewModel tagsViewModel,
        HistoryViewModel historyViewModel,
        StashesViewModel stashesViewModel,
        CommitDetailsViewModel commitDetailsViewModel,
        CommitActionsViewModel commitActionsViewModel,
        CommitCreationViewModel commitCreationViewModel,
        RepositoryHistoryRewriteViewModel repositoryHistoryRewriteViewModel,
        RepositorySyncViewModel repositorySyncViewModel,
        RepositoryOperationsViewModel repositoryOperationsViewModel,
        InteractiveRebaseViewModel interactiveRebaseViewModel,
        IAppearanceSettings settings,
        IUiDispatcher uiDispatcher,
        ILogger<OpenRepositoryViewModel> logger)
    {
        _folderPicker = folderPicker;
        _repositoryService = repositoryService;
        _stateService = stateService;
        WorkingTree = workingTreeViewModel ?? throw new ArgumentNullException(nameof(workingTreeViewModel));
        WorkingTree.Attach(this);
        Branches = branchesViewModel ?? throw new ArgumentNullException(nameof(branchesViewModel));
        Branches.Attach(this);
        Tags = tagsViewModel ?? throw new ArgumentNullException(nameof(tagsViewModel));
        Tags.Attach(this);
        RepositorySync = repositorySyncViewModel ?? throw new ArgumentNullException(nameof(repositorySyncViewModel));
        RepositorySync.Attach(this);
        History = historyViewModel ?? throw new ArgumentNullException(nameof(historyViewModel));
        History.Attach(this);
        History.SelectedRowChanged += History_SelectedRowChanged;
        Stashes = stashesViewModel ?? throw new ArgumentNullException(nameof(stashesViewModel));
        Stashes.Attach(this);
        Stashes.SelectedStashChanged += Stashes_SelectedStashChanged;
        CommitDetails = commitDetailsViewModel ?? throw new ArgumentNullException(nameof(commitDetailsViewModel));
        CommitDetails.Attach(this);
        CommitActions = commitActionsViewModel ?? throw new ArgumentNullException(nameof(commitActionsViewModel));
        CommitActions.Attach(this);
        RepositoryHistoryRewrite = repositoryHistoryRewriteViewModel ?? throw new ArgumentNullException(nameof(repositoryHistoryRewriteViewModel));
        RepositoryHistoryRewrite.Attach(this);
        RepositoryOperations = repositoryOperationsViewModel ?? throw new ArgumentNullException(nameof(repositoryOperationsViewModel));
        RepositoryOperations.Attach(this);
        RepositoryOperations.PropertyChanged += RepositoryOperations_PropertyChanged;
        InteractiveRebase = interactiveRebaseViewModel ?? throw new ArgumentNullException(nameof(interactiveRebaseViewModel));
        InteractiveRebase.Attach(this);
        CommitCreation = commitCreationViewModel ?? throw new ArgumentNullException(nameof(commitCreationViewModel));
        CommitCreation.Attach(this);
        WorkingTree.Changes.CollectionChanged += CommitCreationSourceCollectionChanged;
        RepositoryOperations.Conflicts.CollectionChanged += CommitCreationSourceCollectionChanged;
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
        _settings.Changed += AppSettings_Changed;
        _logger = logger;
        _openRepositoryCommand = new AsyncCommand(OpenRepositoryAsync, () => !IsBusy && Repository is null,
            _logger, HandleUnhandledCommandError);
        RefreshAllCommand = new AsyncCommand(RefreshAllAsync, () => Repository is not null && CanStartUserGitOperation,
            _logger, HandleUnhandledCommandError);
        DismissErrorCommand = new AsyncCommand(() =>
        {
            ErrorMessage = null;
            return Task.CompletedTask;
        }, () => true);
    }

    private void HandleUnhandledCommandError(Exception exception)
    {
        if (Volatile.Read(ref _disposed) != 0 || HasError) return;
        ErrorMessage = $"Git: {exception.Message}";
    }

    // Only the window factory opts in. Manually constructed models preserve cascade disposal.
    internal void UseScopeOwnedChildren() => Volatile.Write(ref _scopeOwnsChildren, 1);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        _repositoryLifetime?.End();
        _repositoryLifetime = null;
        Stashes.SelectedStashChanged -= Stashes_SelectedStashChanged;
        if (Volatile.Read(ref _scopeOwnsChildren) == 0) Stashes.Dispose();
        if (Volatile.Read(ref _scopeOwnsChildren) == 0) CommitDetails.Dispose();
        WorkingTree.Changes.CollectionChanged -= CommitCreationSourceCollectionChanged;
        RepositoryOperations.Conflicts.CollectionChanged -= CommitCreationSourceCollectionChanged;
        RepositoryOperations.PropertyChanged -= RepositoryOperations_PropertyChanged;
        if (Volatile.Read(ref _scopeOwnsChildren) == 0) RepositoryOperations.Dispose();
        if (Volatile.Read(ref _scopeOwnsChildren) == 0) InteractiveRebase.Dispose();
        _settings.Changed -= AppSettings_Changed;
        History.SelectedRowChanged -= History_SelectedRowChanged;
        if (Volatile.Read(ref _scopeOwnsChildren) == 0) History.Dispose();
        if (Volatile.Read(ref _scopeOwnsChildren) == 0) RepositorySync.Dispose();
        if (Volatile.Read(ref _scopeOwnsChildren) == 0) Tags.Dispose();
        if (Volatile.Read(ref _scopeOwnsChildren) == 0) Branches.Dispose();
        if (Volatile.Read(ref _scopeOwnsChildren) == 0) WorkingTree.Dispose();
    }

    private void AppSettings_Changed(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        if (_uiDispatcher.HasThreadAccess)
        {
            ApplySettingsChangeOnUiThread();
            return;
        }

        _uiDispatcher.TryEnqueue(() =>
        {
            if (Volatile.Read(ref _disposed) == 0)
                ApplySettingsChangeOnUiThread();
        });
    }

    private void ApplySettingsChangeOnUiThread()
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        Notify(nameof(CommitTimeDisplayMode));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public CommitTimeDisplayMode CommitTimeDisplayMode => _settings.CommitTimeDisplayMode;

    public ICommand OpenRepositoryCommand => _openRepositoryCommand;
    public ICommand RefreshAllCommand { get; }
    public ICommand DismissErrorCommand { get; }
    public HistoryViewModel History { get; }
    public StashesViewModel Stashes { get; }
    public CommitDetailsViewModel CommitDetails { get; }
    public CommitActionsViewModel CommitActions { get; }
    public RepositoryHistoryRewriteViewModel RepositoryHistoryRewrite { get; }
    public CommitCreationViewModel CommitCreation { get; }
    public RepositoryOperationsViewModel RepositoryOperations { get; }
    public InteractiveRebaseViewModel InteractiveRebase { get; }
    public WorkingTreeViewModel WorkingTree { get; }
    public BranchesViewModel Branches { get; }
    public RepositorySyncViewModel RepositorySync { get; }
    public TagsViewModel Tags { get; }
    internal ISubmoduleService? SubmoduleService { get; set; }
    public IReadOnlyList<SubmoduleInfo> Submodules { get; private set; } = [];
    public Repository? Repository
    {
        get => _repository;
        private set
        {
            if (ReferenceEquals(_repository, value)) return;

            _repositoryLifetime?.End();
            _repositoryLifetime = value is null || Volatile.Read(ref _disposed) != 0
                ? null
                : new RepositorySessionLifetime(Interlocked.Increment(ref _repositoryGeneration));
            _repositoryRefreshFlight = _repositoryLifetime is null ? null : new RepositoryRefreshFlight();
            SetHeadPresentationState(null, null, false, string.Empty);
            Submodules = [];
            _repository = value;
            History.OnRepositoryChanged(value);
            WorkingTree.OnRepositoryChanged(value);
            Stashes.OnRepositoryChanged(value);
            CommitDetails.OnRepositoryChanged(value);
            _headExists = null;
            _displayedWorkingTreeBaseline.Clear();
            Notify();
            Notify(nameof(DisplayedWorkingTreeStatusSnapshot));
            Notify(nameof(HasRepository));
            Notify(nameof(RepositoryKind));
        }
    }
    public WorkingTreeStatusSnapshot? DisplayedWorkingTreeStatusSnapshot => _displayedWorkingTreeBaseline.Snapshot;
    public long DisplayedRefreshBaselineRevision => _displayedWorkingTreeBaseline.Revision;
    public string? ErrorMessage { get => _errorMessage; private set { _errorMessage = value; Notify(); Notify(nameof(HasError)); } }
    public bool IsBusy => Volatile.Read(ref _busyOperations) != 0;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasRepository => Repository is not null;
    public bool CanChangeRepository => !IsBusy && !_isMutating && Volatile.Read(ref _repositoryChangeInProgress) == 0;
    public bool CanStartUserGitOperation => Volatile.Read(ref _disposed) == 0
        && !IsBusy && !_isMutating && Volatile.Read(ref _repositoryChangeInProgress) == 0
        && _mutationGate.CurrentCount != 0;
    public bool IsMutating => _isMutating;
    public bool IsChangingRepository => Volatile.Read(ref _repositoryChangeInProgress) != 0;
    public string RepositoryKind => Repository?.IsWorktree == true ? "Git worktree" : "Git repository";
    public bool HasSelectedCommit => History.SelectedRow is not null;
    public string HeadDisplay => _headDisplay;
    public string? CurrentBranchName => _currentBranchName;
    public string? CurrentHeadCommit => _currentHeadCommit;
    public bool IsDetachedHead => _isDetachedHead;
    public Task RefreshWhenActivatedAsync() => Repository is null ? Task.CompletedTask : RefreshAllAsync();

    internal Task OpenRepositoryAsyncForDesktopCheck() => _openRepositoryCommand.ExecuteAsync();

    internal Task<bool> RefreshAsyncForDesktopCheck() => TryRefreshAllAsync();

    internal Task<bool> RunMutationAsync(
        Func<Task> mutation,
        string? errorContext = null,
        bool includeHistory = true,
        Action? beforeMutation = null,
        Action? afterSuccessfulMutation = null) =>
        MutateAsync(mutation, errorContext, beforeMutation: beforeMutation,
            includeHistory: includeHistory, afterSuccessfulMutation: afterSuccessfulMutation);

    private async Task OpenRepositoryAsync()
    {
        if (!CanChangeRepository) return;
        var expectedRepository = Repository;
        ErrorMessage = null;
        string? path;
        try
        {
            path = await _folderPicker.PickFolderAsync();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ErrorMessage = $"The system folder picker could not be opened: {exception.Message}";
            _logger.LogError(exception, "Native folder picker failed");
            return;
        }

        // A picker is not Git work. Admission occurs after the user chooses a path.
        if (path is not null && ReferenceEquals(expectedRepository, Repository))
            _ = await OpenRepositoryPathAsync(path);
    }

    internal Task<bool> OpenRepositoryPathAsync(
        string path,
        CancellationToken cancellationToken = default) =>
        OpenRepositoryPathCoreAsync(path, continuation: null, cancellationToken);

    internal Task<bool> OpenRepositoryPathFromLifecycleAsync(
        string path,
        UserGitOperationLease continuation) =>
        OpenRepositoryPathCoreAsync(path, continuation, CancellationToken.None);

    private async Task<bool> OpenRepositoryPathCoreAsync(
        string path,
        UserGitOperationLease? continuation,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (Volatile.Read(ref _disposed) != 0
            || (continuation is null ? IsBusy : !continuation.IsOwnedBy(this))) return false;
        if (Interlocked.CompareExchange(ref _repositoryChangeInProgress, 1, 0) != 0)
            return false;

        Notify(nameof(CanChangeRepository));
        RaiseCommands();
        if (continuation is null && !_mutationGate.Wait(0))
        {
            Interlocked.Exchange(ref _repositoryChangeInProgress, 0);
            Notify(nameof(CanChangeRepository));
            RaiseCommands();
            return false;
        }

        // Another read may be working even when the mutation semaphore is available.
        if (Volatile.Read(ref _disposed) != 0
            || (continuation is null ? IsBusy : !continuation.IsOwnedBy(this))
            || _isMutating)
        {
            if (continuation is null) _mutationGate.Release();
            Interlocked.Exchange(ref _repositoryChangeInProgress, 0);
            Notify(nameof(CanChangeRepository));
            RaiseCommands();
            return false;
        }

        var previousRepository = Repository;
        Exception? rollbackFailure = null;
        ErrorMessage = null;
        EnterBusy();
        try
        {
            var openedRepository = await _repositoryService.OpenAsync(
                path,
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (Volatile.Read(ref _disposed) != 0) return false;

            History.Invalidate();
            try
            {
                Repository = openedRepository;
                await RefreshStateCoreAsync(includeHistory: true, localOnly: false, cancellationToken);
            }
            catch (Exception openingFailure)
            {
                History.Invalidate();
                Repository = previousRepository;
                if (previousRepository is null)
                    ClearRepositoryPresentation();
                else
                {
                    try
                    {
                        await RefreshStateAsync(includeHistory: true);
                    }
                    catch (Exception restoreException)
                    {
                        rollbackFailure = restoreException;
                        ClearRepositoryPresentation();
                        _logger.LogError(
                            restoreException,
                            "Could not refresh the previous repository after a failed workspace switch; opening failed: {OpeningFailure}",
                            openingFailure);
                    }
                }

                throw;
            }

            _logger.LogInformation(
                "Opened repository at {RepositoryRoot}",
                Repository.RepositoryRoot);
            return true;
        }
        catch (RepositoryOpenException exception)
        {
            ErrorMessage = exception.Message + RollbackErrorSuffix(rollbackFailure);
            _logger.LogWarning(exception, "Repository selection failed");
            return false;
        }
        catch (OperationCanceledException)
        {
            if (rollbackFailure is not null)
                ErrorMessage = "Repository opening was canceled." + RollbackErrorSuffix(rollbackFailure);
            throw;
        }
        catch (Exception exception)
        {
            ErrorMessage = $"The repository could not be opened: {exception.Message}" + RollbackErrorSuffix(rollbackFailure);
            _logger.LogError(exception, "Repository opening failed");
            return false;
        }
        finally
        {
            if (continuation is null) _mutationGate.Release();
            Interlocked.Exchange(ref _repositoryChangeInProgress, 0);
            ExitBusy();
            if (Volatile.Read(ref _disposed) == 0)
            {
                Notify(nameof(CanChangeRepository));
                RaiseCommands();
                _openRepositoryCommand.RaiseCanExecuteChanged();
            }
        }
    }

    private static string RollbackErrorSuffix(Exception? exception) =>
        exception is null ? string.Empty :
            $" The previous repository remains selected, but its state could not be refreshed: {exception.Message}. Please refresh it manually.";

    internal bool CloseRepository()
    {
        if (Volatile.Read(ref _disposed) != 0) return false;
        if (Repository is null) return true;
        if (IsBusy) return false;
        if (Interlocked.CompareExchange(ref _repositoryChangeInProgress, 1, 0) != 0)
            return false;

        Notify(nameof(CanChangeRepository));
        RaiseCommands();
        if (!_mutationGate.Wait(0))
        {
            Interlocked.Exchange(ref _repositoryChangeInProgress, 0);
            Notify(nameof(CanChangeRepository));
            RaiseCommands();
            return false;
        }

        if (IsBusy || _isMutating || Volatile.Read(ref _disposed) != 0)
        {
            _mutationGate.Release();
            Interlocked.Exchange(ref _repositoryChangeInProgress, 0);
            Notify(nameof(CanChangeRepository));
            RaiseCommands();
            return false;
        }

        try
        {
            History.Invalidate();
            Repository = null;
            ClearRepositoryPresentation();
            ErrorMessage = null;
            _openRepositoryCommand.RaiseCanExecuteChanged();
            return true;
        }
        finally
        {
            _mutationGate.Release();
            Interlocked.Exchange(ref _repositoryChangeInProgress, 0);
            Notify(nameof(CanChangeRepository));
            RaiseCommands();
        }
    }

    private void ClearRepositoryPresentation()
    {
        WorkingTree.ClearRepositoryState();
        Branches.ClearRepositoryState();
        Stashes.ClearRepositoryState();
        CommitDetails.ClearRepositoryState();
        RepositorySync.ClearRepositoryState();
        Tags.ClearRepositoryState();
        RepositoryOperations.ClearRepositoryState();
        InteractiveRebase.ClearRepositoryState();
        SetHeadPresentationState(null, null, false, string.Empty);
        ClearDisplayedWorkingTreeBaseline();
        RaiseCommands();
    }

    private void SetHeadPresentationState(
        string? branchName,
        string? headCommit,
        bool isDetachedHead,
        string headDisplay)
    {
        var headDisplayChanged = !string.Equals(_headDisplay, headDisplay, StringComparison.Ordinal);
        var branchChanged = !string.Equals(_currentBranchName, branchName, StringComparison.Ordinal);
        var commitChanged = !string.Equals(_currentHeadCommit, headCommit, StringComparison.Ordinal);
        var detachedChanged = _isDetachedHead != isDetachedHead;

        _headDisplay = headDisplay;
        _currentBranchName = branchName;
        _currentHeadCommit = headCommit;
        _isDetachedHead = isDetachedHead;

        if (headDisplayChanged) Notify(nameof(HeadDisplay));
        if (branchChanged) Notify(nameof(CurrentBranchName));
        if (commitChanged) Notify(nameof(CurrentHeadCommit));
        if (detachedChanged) Notify(nameof(IsDetachedHead));
    }

    private void ClearDisplayedWorkingTreeBaseline()
    {
        if (_displayedWorkingTreeBaseline.Clear())
            Notify(nameof(DisplayedWorkingTreeStatusSnapshot));
    }

    private void PublishDisplayedWorkingTreeBaseline(WorkingTreeStatusSnapshot snapshot)
    {
        if (_displayedWorkingTreeBaseline.Publish(snapshot))
            Notify(nameof(DisplayedWorkingTreeStatusSnapshot));
        Notify(nameof(DisplayedRefreshBaselineRevision));
    }

    private bool CanMutate() => Repository is not null && CanStartUserGitOperation;

    private bool CanBulkMutate() =>
        CanMutate()
        && !RepositoryOperations.Conflicts.Any(conflict => !conflict.IsResolved);

    // Admission is synchronous: the busy state is reserved before the first await.
    public IDisposable? TryBeginUserGitOperation(Repository expectedRepository)
    {
        ArgumentNullException.ThrowIfNull(expectedRepository);
        if (!CanStartUserGitOperation || !_mutationGate.Wait(0)) return null;

        if (!ReferenceEquals(expectedRepository, Repository)
            || _repositoryLifetime?.IsActive != true
            || Volatile.Read(ref _disposed) != 0 || IsBusy || _isMutating
            || Volatile.Read(ref _repositoryChangeInProgress) != 0)
        {
            _mutationGate.Release();
            return null;
        }

        EnterBusy();
        return new UserGitOperationLease(this);
    }

    internal sealed class UserGitOperationLease(OpenRepositoryViewModel owner) : IDisposable
    {
        private OpenRepositoryViewModel? _owner = owner;

        internal bool IsOwnedBy(OpenRepositoryViewModel candidate) =>
            ReferenceEquals(Volatile.Read(ref _owner), candidate);

        public void Dispose()
        {
            var current = Interlocked.Exchange(ref _owner, null);
            if (current is null) return;
            try { current._mutationGate.Release(); }
            finally { current.ExitBusy(); }
        }
    }

    internal IDisposable? TryBeginGitSettingsOperation(Repository? expectedRepository)
    {
        if (!CanStartUserGitOperation || !_mutationGate.Wait(0)) return null;

        if (Volatile.Read(ref _disposed) != 0 || IsBusy || _isMutating
            || Volatile.Read(ref _repositoryChangeInProgress) != 0
            || !ReferenceEquals(Repository, expectedRepository)
            || (expectedRepository is not null && _repositoryLifetime?.IsActive != true))
        {
            _mutationGate.Release();
            return null;
        }

        EnterBusy();
        return new UserGitOperationLease(this);
    }

    internal UserGitOperationLease? TryBeginRepositoryLifecycle()
    {
        var repository = Repository;
        if (!CanChangeRepository || Volatile.Read(ref _disposed) != 0
            || !_mutationGate.Wait(0)) return null;

        if (!ReferenceEquals(repository, Repository) || IsBusy || _isMutating
            || Volatile.Read(ref _disposed) != 0
            || Volatile.Read(ref _repositoryChangeInProgress) != 0)
        {
            _mutationGate.Release();
            return null;
        }

        EnterBusy();
        return new UserGitOperationLease(this);
    }

    private void EnterBusy()
    {
        if (Interlocked.Increment(ref _busyOperations) == 1)
            PublishBusyAvailability();
    }

    private void ExitBusy()
    {
        var remaining = Interlocked.Decrement(ref _busyOperations);
        if (remaining < 0)
        {
            Interlocked.Increment(ref _busyOperations);
            throw new InvalidOperationException("Unbalanced repository busy lease.");
        }

        if (remaining == 0)
            PublishBusyAvailability();
    }

    private void PublishBusyAvailability()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (!_uiDispatcher.HasThreadAccess)
        {
            _uiDispatcher.TryEnqueue(PublishBusyAvailability);
            return;
        }

        var busy = IsBusy;
        if (_publishedBusy == busy) return;
        _publishedBusy = busy;
        Notify(nameof(IsBusy));
        Notify(nameof(CanChangeRepository));
        _openRepositoryCommand.RaiseCanExecuteChanged();
        RaiseCommands();
    }

    private async Task RefreshAllAsync()
    {
        _ = await TryRefreshAllAsync();
    }

    private async Task<bool> TryRefreshAllAsync()
    {
        var repository = Repository;
        if (repository is null) return false;
        using var admission = TryBeginUserGitOperation(repository);
        if (admission is null) return false;
        await RefreshStateAsync(includeHistory: true);
        return true;
    }

    private Task RefreshStateAsync(bool includeHistory) =>
        RefreshWithRaceRetryAsync(includeHistory, localOnly: false);

    private Task RefreshStateLocalOnlyAsync(bool includeHistory) =>
        RefreshWithRaceRetryAsync(includeHistory, localOnly: true);

    private async Task RefreshWithRaceRetryAsync(bool includeHistory, bool localOnly)
    {
        var repository = Repository;
        await RefreshStateCoreAsync(includeHistory, localOnly);
        if (repository is not null && ReferenceEquals(repository, Repository)
            && ConsumeRacedRefreshRetry?.Invoke(repository) == true)
        {
            // A concurrent metadata event may have been the final delayed
            // notification of our own Git command. Read again, rather than
            // forcing Refresh green and losing a real external modification.
            await RefreshStateCoreAsync(includeHistory, localOnly);
        }
    }

    private bool IsCurrentSession(RepositorySessionLifetime lifetime, Repository repository) =>
        Volatile.Read(ref _disposed) == 0
        && ReferenceEquals(lifetime, _repositoryLifetime)
        && ReferenceEquals(repository, Repository)
        && lifetime.IsActive;

    private async Task RefreshStateCoreAsync(
        bool includeHistory,
        bool localOnly,
        CancellationToken cancellationToken = default)
    {
        var repository = Repository;
        var lifetime = _repositoryLifetime;
        var flight = _repositoryRefreshFlight;
        if (repository is null || lifetime is null || flight is null
            || !lifetime.TryAcquire(out var sessionToken))
            return;

        // Each caller retains its session lease until the shared flight finishes,
        // even if that individual caller stops waiting.
        Task? task = null;
        try
        {
            task = flight.RunAsync(
                includeHistory,
                localOnly,
                async (historyRequested, passLocalOnly, publishIfCurrent) =>
                {
                    var read = await _stateService.ReadWithWorkingTreeStatusAsync(
                        repository, passLocalOnly, sessionToken);
                    IReadOnlyList<SubmoduleInfo> submodules = [];
                    if (SubmoduleService is { } service)
                    {
                        try { submodules = await service.ReadAsync(repository, read.State.Changes, sessionToken); }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                            _logger.LogWarning(exception, "Could not read submodule state");
                            // Keep repository refresh usable even for damaged submodule metadata.
                        }
                    }
                    sessionToken.ThrowIfCancellationRequested();

                    // One dispatcher continuation, no await between related fields
                    // and the baseline. A pending refresh suppresses this whole pass.
                    var published = await PublishRefreshOnUiAsync(() =>
                    {
                        if (!IsCurrentSession(lifetime, repository)) return;
                        var state = read.State;
                        _headExists = state.HeadCommit is not null;
                        var shortHead = state.HeadCommit is { } commit
                            ? commit[..Math.Min(10, commit.Length)]
                            : "no commit";
                        SetHeadPresentationState(
                            state.IsDetached ? null : state.HeadReference,
                            state.HeadCommit,
                            state.IsDetached,
                            state.IsDetached
                                ? $"Detached HEAD: {shortHead}"
                                : $"Current branch: {state.HeadReference}");
                        var submodulesChanged = !Submodules.SequenceEqual(submodules);
                        Submodules = submodules;
                        if (submodulesChanged) Notify(nameof(Submodules));
                        WorkingTree.ApplyRepositoryState(repository, state.Changes);
                        Branches.ApplyRepositoryState(state.Refs.LocalBranches, state.Refs.RemoteBranches);
                        RepositorySync.ApplyRepositoryState(state.Refs.Remotes);
                        Tags.ApplyRepositoryState(state.Refs.Tags);
                        Stashes.ApplyRepositoryState(state.Stashes);
                        RepositoryOperations.ApplyRepositoryState(
                            state.Operation, state.CurrentOperation, Branches.LocalBranches);
                        RepositorySync.RefreshAvailability();
                        PublishDisplayedWorkingTreeBaseline(read.WorkingTreeStatus);
                    }, publishIfCurrent, sessionToken);

                    if (published && historyRequested && IsCurrentSession(lifetime, repository))
                        await History.RefreshWithinAcceptedOperationAsync();
                },
                () =>
                {
                    EnterBusy();
                    if (IsCurrentSession(lifetime, repository))
                        RepositoryStateRefreshStarting?.Invoke(repository);
                },
                () =>
                {
                    try
                    {
                        if (IsCurrentSession(lifetime, repository))
                            RepositoryStateRefreshCompleted?.Invoke(repository);
                    }
                    finally
                    {
                        // An observer error must never leak an active Busy lease.
                        ExitBusy();
                    }
                });

            _ = task.ContinueWith(
                static (_, state) => ((RepositorySessionLifetime)state!).Release(),
                lifetime,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            await task.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (
            sessionToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // Stale repository sessions are intentionally discarded.
        }
        finally
        {
            // RunAsync can only fail before creating a task on invalid callbacks.
            if (task is null) lifetime.Release();
        }
    }

    private Task<bool> PublishRefreshOnUiAsync(
        Action apply,
        Func<Action, bool> publishIfCurrent,
        CancellationToken sessionToken)
    {
        sessionToken.ThrowIfCancellationRequested();
        if (_uiDispatcher.HasThreadAccess)
            return Task.FromResult(publishIfCurrent(apply));

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_uiDispatcher.TryEnqueue(() =>
            {
                if (sessionToken.IsCancellationRequested)
                {
                    completion.TrySetCanceled(sessionToken);
                    return;
                }

                try { completion.TrySetResult(publishIfCurrent(apply)); }
                catch (Exception exception) { completion.TrySetException(exception); }
            }))
            throw new InvalidOperationException("Repository state could not be published to the UI dispatcher.");

        return completion.Task.WaitAsync(sessionToken);
    }

    private async Task<bool> MutateAsync(
        Func<Task> mutation,
        string? errorContext = null,
        Action? beforeMutation = null,
        bool includeHistory = true,
        bool localOnlyRefresh = false,
        Action? afterSuccessfulMutation = null,
        Repository? expectedRepository = null)
    {
        var succeeded = false;
        if (Volatile.Read(ref _disposed) != 0
            || Volatile.Read(ref _repositoryChangeInProgress) != 0
            || !_mutationGate.Wait(0))
            return false;

        if (Volatile.Read(ref _disposed) != 0
            || Volatile.Read(ref _repositoryChangeInProgress) != 0
            || IsBusy || _isMutating || Repository is null)
        {
            _mutationGate.Release();
            return false;
        }

        if (expectedRepository is not null && !ReferenceEquals(expectedRepository, Repository))
        {
            _mutationGate.Release();
            return false;
        }

        var mutationRepository = Repository;
        _isMutating = true;
        Notify(nameof(CanChangeRepository));
        EnterBusy();
        RaiseCommands();
        ErrorMessage = null;
        try
        {
            Exception? failure = null;
            OperationCanceledException? cancellation = null;
            var gitMutationCompleted = false;
            try
            {
                beforeMutation?.Invoke();
                await mutation();
                gitMutationCompleted = true;
                if (Volatile.Read(ref _disposed) == 0)
                    afterSuccessfulMutation?.Invoke();
            }
            catch (OperationCanceledException exception) { cancellation = exception; }
            catch (Exception exception) { failure = exception; }
            try
            {
                if (localOnlyRefresh)
                    await RefreshStateLocalOnlyAsync(includeHistory);
                else
                    await RefreshStateAsync(includeHistory);
            }
            catch (Exception exception) when (exception is not OperationCanceledException) { failure ??= exception; }
            if (cancellation is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cancellation).Throw();
            if (failure is not null && Volatile.Read(ref _disposed) == 0)
            {
                var description = gitMutationCompleted
                    ? $"The Git operation completed, but its follow-up update failed: {failure.Message}. Refresh the view before retrying."
                    : $"Git: {failure.Message}";
                ErrorMessage = errorContext is null ? description : $"{errorContext}\n{description}";
            }
            succeeded = failure is null && Volatile.Read(ref _disposed) == 0;
        }
        finally
        {
            _isMutating = false;
            _mutationGate.Release();
            ExitBusy();
            if (Volatile.Read(ref _disposed) == 0)
            {
                Notify(nameof(CanChangeRepository));
                RaiseCommands();
                if (succeeded && mutationRepository is not null
                    && ReferenceEquals(mutationRepository, Repository))
                {
                    try { RepositoryMutationCompleted?.Invoke(mutationRepository); }
                    catch (Exception exception)
                    {
                        _logger.LogWarning(exception, "Repository mutation completion observer failed");
                    }
                }
            }
        }
        return succeeded;
    }

    private void RaiseCommands()
    {
        MaintenanceAvailabilityChanged?.Invoke(this, EventArgs.Empty);
        foreach (var command in new[] { RefreshAllCommand }.OfType<AsyncCommand>())
            command.RaiseCanExecuteChanged();
        Tags.RefreshAvailability();
        RepositorySync.RefreshAvailability();
        CommitCreation.RefreshAvailability();
        RepositoryOperations.RefreshAvailability();
        Branches.RefreshAvailability();
        WorkingTree.RefreshAvailability();
        History.RefreshAvailability();
        Stashes.RefreshAvailability();
    }

    private void CommitCreationSourceCollectionChanged(
        object? sender,
        NotifyCollectionChangedEventArgs args) =>
        CommitCreation.RefreshAvailability();

    private void RepositoryOperations_PropertyChanged(
        object? sender,
        PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(RepositoryOperationsViewModel.CurrentOperation))
            return;

        Notify(nameof(IBranchesRepositoryContext.CurrentOperation));
        RepositorySync.RefreshAvailability();
        RaiseCommands();
    }

    private void Notify([CallerMemberName] string? propertyName = null)
    {
        if (Volatile.Read(ref _disposed) == 0)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
