using System.Diagnostics;
using CSharpGit.Application.Abstractions;
using CSharpGit.Domain;
using CSharpGit.Presentation.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CSharpGit.Presentation.Workflows;

// Owns historical submodule menus, dialogs and operation lifetime.
internal sealed class SubmoduleWorkflowController(
    ISubmoduleService submoduleService,
    OpenRepositoryViewModel viewModel,
    RepositoryFilesViewModel repositoryFilesViewModel,
    Func<XamlRoot?> xamlRoot,
    Func<ContentDialog, Task<ContentDialogResult>> showDialog,
    Func<bool> isShuttingDown,
    Func<string, string, Task> showError,
    Action<Func<Task>, string> runUiOperation,
    Action<MenuFlyout, string, bool, Func<Task>> addMenuItem,
    Func<string, Task> copyText)
{
    private readonly ISubmoduleService _submoduleService = submoduleService;
    private readonly OpenRepositoryViewModel _viewModel = viewModel;
    private readonly RepositoryFilesViewModel _repositoryFilesViewModel = repositoryFilesViewModel;
    private readonly Func<XamlRoot?> _xamlRoot = xamlRoot;
    private readonly Func<ContentDialog, Task<ContentDialogResult>> _showDialog = showDialog;
    private readonly Func<bool> _isShuttingDown = isShuttingDown;
    private readonly Func<string, string, Task> _showError = showError;
    private readonly Action<Func<Task>, string> _runUiOperation = runUiOperation;
    private readonly Action<MenuFlyout, string, bool, Func<Task>> _addMenuItem = addMenuItem;
    private readonly Func<string, Task> _copyText = copyText;

    private (Repository Repository, SubmoduleInfo? Info)? FindSubmodule(RepositorySnapshotEntry entry)
    {
        var repository = _repositoryFilesViewModel.CurrentRepository;
        if (repository is null || _isShuttingDown() || !ReferenceEquals(repository, _viewModel.Repository)) return null;
        return (repository, _viewModel.Submodules.FirstOrDefault(info =>
            string.Equals(info.Path, entry.Path, StringComparison.Ordinal)));
    }

    internal async Task OpenSelectedSubmoduleAsync(RepositorySnapshotEntry entry)
    {
        try
        {
            var selected = FindSubmodule(entry);
            if (selected is not { } item) return;
            if (item.Info is not { CanOpen: true } info)
            {
                await ShowSubmoduleInfoAsync(entry, item.Info);
                return;
            }

            OpenRepository(item.Repository, info);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { await _showError("Could not open submodule", exception.Message); }
    }

    private static void OpenRepository(Repository repository, SubmoduleInfo info)
    {
        var folder = Path.GetFullPath(Path.Combine(repository.WorkingDirectory,
            info.Path.Replace('/', Path.DirectorySeparatorChar)));
        if (!Directory.Exists(folder))
            throw new InvalidOperationException("Submodule directory is unavailable.");
        var executable = Environment.ProcessPath
            ?? throw new InvalidOperationException("Application executable path is unavailable.");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet",
                StringComparison.OrdinalIgnoreCase))
        {
            var assembly = System.Reflection.Assembly.GetEntryAssembly()?.Location;
            if (string.IsNullOrWhiteSpace(assembly))
                throw new InvalidOperationException("Application entry assembly is unavailable.");
            start.ArgumentList.Add(assembly);
        }
        start.ArgumentList.Add(folder);
        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("Could not start another CSharpGit process.");
    }

    internal async Task OpenCurrentAsync(SubmoduleInfo selected)
    {
        var repository = _viewModel.Repository;
        if (repository is null || _isShuttingDown()) return;
        try
        {
            var info = _viewModel.Submodules.FirstOrDefault(item => item.Path == selected.Path);
            if (info is null) return;
            if (info.CanOpen) OpenRepository(repository, info);
            else if (!info.IsInitialized && !info.IsConflicted && info.ErrorMessage is null)
                await ConfirmOperationAsync(repository, "Initialize submodule?", info.Path,
                    token => _submoduleService.InitializeAsync(repository, info.Path, token));
            else await ShowSubmoduleInfoAsync(info.Path, null, info);
        }
        catch (Exception exception) { await _showError("Could not open submodule", exception.Message); }
    }

    internal void PopulateGroupMenu(MenuFlyout flyout)
    {
        if (_viewModel.Repository is not { } repository) return;
        var canMutate = _viewModel.CanStartUserGitOperation;
        var modules = _viewModel.Submodules;
        _addMenuItem(flyout, "Add Submodule…", canMutate, () => ConfigureDialogAsync(repository, null));
        _addMenuItem(flyout, "Initialize All Submodules", canMutate && modules.Any(m => !m.IsInitialized),
            () => RunSubmoduleOperationAsync(repository, "Initialize all submodules", token => _submoduleService.InitializeAllAsync(repository, token)));
        _addMenuItem(flyout, "Update All to Recorded Commits", canMutate && modules.Count > 0,
            () => RunSubmoduleOperationAsync(repository, "Update all submodules", token => _submoduleService.UpdateAllAsync(repository, token)));
        _addMenuItem(flyout, "Update All from Remote…", canMutate && modules.Any(m => m.IsInitialized),
            () => UpdateRemoteSelectionAsync(repository, modules));
        _addMenuItem(flyout, "Refresh", canMutate, async () => { if (ReferenceEquals(repository, _viewModel.Repository)) await _viewModel.RefreshAsyncForDesktopCheck(); });
    }

    internal void PopulateCurrentMenu(MenuFlyout flyout, SubmoduleInfo info)
    {
        if (_viewModel.Repository is not { } repository) return;
        PopulateModuleMenu(flyout, repository, info.Path, info, null);
    }

    private void PopulateModuleMenu(MenuFlyout flyout, Repository repository, string path, SubmoduleInfo? info, string? historical)
    {
        var canMutate = _viewModel.CanStartUserGitOperation && info is { IsConflicted: false, ErrorMessage: null };
        var initialized = info is { IsInitialized: true };
        _addMenuItem(flyout, "Information", true, () => ShowSubmoduleInfoAsync(path, historical, info));
        _addMenuItem(flyout, "Open Repository", info is { CanOpen: true }, () =>
            ReferenceEquals(repository, _viewModel.Repository) && info is not null ? OpenCurrentAsync(info) : Task.CompletedTask);
        _addMenuItem(flyout, "Initialize", canMutate && !initialized,
            () => RunSubmoduleOperationAsync(repository, "Initialize submodule", token => _submoduleService.InitializeAsync(repository, path, token)));
        _addMenuItem(flyout, "Update to Recorded Commit", canMutate && initialized,
            () => RunSubmoduleOperationAsync(repository, "Update submodule", token => _submoduleService.UpdateAsync(repository, path, token)));
        _addMenuItem(flyout, "Update from Remote…", canMutate && initialized,
            () => ConfirmOperationAsync(repository, "Update from remote?", path, token => _submoduleService.UpdateFromRemoteAsync(repository, path, token)));
        _addMenuItem(flyout, "Configure…", canMutate, () => ConfigureDialogAsync(repository, info));
        _addMenuItem(flyout, "Deinitialize…", canMutate && initialized,
            () => ConfirmOperationAsync(repository, "Deinitialize submodule?", path, token => _submoduleService.DeinitializeAsync(repository, path, token)));
        _addMenuItem(flyout, "Remove Submodule…", canMutate,
            () => ConfirmOperationAsync(repository, "Remove submodule?", path, token => _submoduleService.RemoveAsync(repository, path, token)));
        flyout.Items.Add(new MenuFlyoutSeparator());
        _addMenuItem(flyout, "Copy Relative Path", true, () => _copyText(path));
        if (!string.IsNullOrWhiteSpace(info?.Url))
            _addMenuItem(flyout, "Copy URL", true, () => _copyText(info.Url!));
        if (info is not null)
            _addMenuItem(flyout, "Copy Recorded Commit Hash", true, () => _copyText(info.RecordedCommit));
        if (info?.CurrentCommit is { } current)
            _addMenuItem(flyout, "Copy Current Commit Hash", true, () => _copyText(current));
        if (historical is not null && historical != info?.RecordedCommit)
            _addMenuItem(flyout, "Copy Historical Commit Hash", true, () => _copyText(historical));
    }

    private async Task ConfirmOperationAsync(Repository repository, string title, string description, Func<CancellationToken, Task> mutation)
    {
        if (!ReferenceEquals(repository, _viewModel.Repository) || _isShuttingDown()) return;
        var dialog = new ContentDialog
        {
            XamlRoot = _xamlRoot(), Title = title, Content = description,
            PrimaryButtonText = "Continue", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
        };
        if (await _showDialog(dialog) == ContentDialogResult.Primary)
            await RunSubmoduleOperationAsync(repository, title.TrimEnd('?'), mutation);
    }

    private async Task ConfigureDialogAsync(Repository repository, SubmoduleInfo? info)
    {
        if (!ReferenceEquals(repository, _viewModel.Repository) || _isShuttingDown()) return;
        var url = new TextBox { Header = "Repository URL", Text = info?.Url ?? "" };
        var path = new TextBox { Header = "Relative path", Text = info?.Path ?? "", IsReadOnly = info is not null };
        var branch = new TextBox { Header = "Tracking branch (optional)", Text = info?.TrackingBranch ?? "" };
        var fields = new StackPanel { Spacing = 8 };
        fields.Children.Add(url); fields.Children.Add(path); fields.Children.Add(branch);
        var dialog = new ContentDialog
        {
            XamlRoot = _xamlRoot(), Title = info is null ? "Add Submodule" : "Configure Submodule",
            Content = fields, PrimaryButtonText = info is null ? "Add" : "Save", CloseButtonText = "Cancel"
        };
        var suggested = "";
        void Validate() => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(url.Text) && !string.IsNullOrWhiteSpace(path.Text);
        url.TextChanged += (_, _) =>
        {
            if (info is null && (path.Text.Length == 0 || path.Text == suggested))
            {
                var value = url.Text.Trim().TrimEnd('/', '\\');
                suggested = value.Split('/', '\\', ':').LastOrDefault() ?? "";
                if (suggested.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) suggested = suggested[..^4];
                path.Text = suggested;
            }
            Validate();
        };
        path.TextChanged += (_, _) => Validate();
        Validate();
        if (await _showDialog(dialog) != ContentDialogResult.Primary) return;
        var tracking = string.IsNullOrWhiteSpace(branch.Text) ? null : branch.Text.Trim();
        await RunSubmoduleOperationAsync(repository, info is null ? "Add submodule" : "Configure submodule",
            token => info is null
                ? _submoduleService.AddAsync(repository, url.Text.Trim(), path.Text.Trim(), tracking, token)
                : _submoduleService.ConfigureAsync(repository, info.Path, url.Text.Trim(), tracking, token));
    }

    private async Task UpdateRemoteSelectionAsync(Repository repository, IReadOnlyList<SubmoduleInfo> modules)
    {
        if (!ReferenceEquals(repository, _viewModel.Repository) || _isShuttingDown()) return;
        var choices = modules.Select(module => (module, checkbox: new CheckBox { Content = module.Path, IsChecked = module.IsInitialized, IsEnabled = module.IsInitialized })).ToArray();
        var panel = new StackPanel { Spacing = 4 };
        foreach (var choice in choices) panel.Children.Add(choice.checkbox);
        var dialog = new ContentDialog
        {
            XamlRoot = _xamlRoot(), Title = "Update from remote",
            Content = new ScrollViewer { Content = panel, MaxHeight = 400 },
            PrimaryButtonText = "Update", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
        };
        if (await _showDialog(dialog) != ContentDialogResult.Primary) return;
        var paths = choices.Where(choice => choice.checkbox.IsChecked == true).Select(choice => choice.module.Path).ToArray();
        if (paths.Length == 0) return;
        IReadOnlyList<SubmoduleUpdateResult> results = [];
        await RunSubmoduleOperationAsync(repository, "Update submodules from remote", async token =>
        {
            results = await _submoduleService.UpdateFromRemoteAsync(repository, paths, token);
        });
        if (_isShuttingDown() || !ReferenceEquals(repository, _viewModel.Repository)) return;
        var lines = choices.Select(choice => results.FirstOrDefault(result => result.Path == choice.module.Path)
            ?? new SubmoduleUpdateResult(choice.module.Path, SubmoduleUpdateOutcome.Skipped));
        await _showDialog(new ContentDialog
        {
            XamlRoot = _xamlRoot(), Title = "Submodule update results", CloseButtonText = "Close",
            Content = new ScrollViewer { MaxHeight = 400, Content = new TextBlock { TextWrapping = TextWrapping.Wrap,
                Text = string.Join(Environment.NewLine, lines.Select(result => $"{result.Path}: {result.Outcome} {result.Message}")) } }
        });
    }

    internal async Task ShowSubmoduleMenuAsync(FrameworkElement target, RepositorySnapshotEntry entry)
    {
        try
        {
            var selected = FindSubmodule(entry);
            if (selected is not { } item) return;
            var repository = item.Repository;
            var info = item.Info;
            var flyout = new MenuFlyout();
            PopulateModuleMenu(flyout, repository, entry.Path, info, entry.ObjectId);
            _addMenuItem(flyout, "Update All to Recorded Commits", _viewModel.CanStartUserGitOperation,
                () => RunSubmoduleOperationAsync(repository, "Update all submodules", token => _submoduleService.UpdateAllAsync(repository, token)));
            flyout.ShowAt(target);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { await _showError("Could not read submodule", exception.Message); }
    }

    private Task ShowSubmoduleInfoAsync(RepositorySnapshotEntry entry, SubmoduleInfo? info) =>
        ShowSubmoduleInfoAsync(entry.Path, entry.ObjectId, info);

    private async Task ShowSubmoduleInfoAsync(string path, string? historical, SubmoduleInfo? info)
    {
        var details = string.Join(Environment.NewLine, new[]
        {
            $"Path: {path}",
            $"URL from .gitmodules: {info?.Url ?? "unavailable"}",
            info?.LocalUrl is { } localUrl && !string.Equals(localUrl, info.Url, StringComparison.Ordinal)
                ? $"Local URL: {localUrl}" : null,
            $"Tracking branch: {info?.TrackingBranch ?? "Git default"}",
            historical is null ? null : $"Historical snapshot commit: {historical}",
            $"Parent HEAD commit: {info?.ParentHeadCommit ?? "not present"}",
            $"Parent index commit: {info?.RecordedCommit ?? "not present"}",
            $"Current checkout commit: {info?.CurrentCommit ?? "not initialized"}",
            $"Branch: {info?.Branch ?? (info?.IsInitialized == true ? "detached HEAD" : "—")}",
            $"Status: {info?.StatusText ?? "Not present in current index"}",
            $"Modified internal content: {(info?.ModifiedContent == true ? "yes" : "no")}",
            $"Untracked internal content: {(info?.UntrackedContent == true ? "yes" : "no")}"
        }.Where(line => line is not null));
        var dialog = new ContentDialog
        {
            XamlRoot = _xamlRoot(),
            Title = "Submodule",
            Content = new TextBlock { Text = details, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "Close"
        };
        await _showDialog(dialog);
    }

    private async Task RunSubmoduleOperationAsync(
        Repository repository, string title, Func<CancellationToken, Task> mutation)
    {
        if (_isShuttingDown() || !ReferenceEquals(repository, _viewModel.Repository)) return;
        using var lease = _viewModel.TryBeginUserGitOperation(repository);
        if (lease is null) return;
        using var cancellation = new CancellationTokenSource();
        var ring = new ProgressRing { Width = 24, Height = 24, IsActive = true };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock { Text = "Git operation in progress…", TextWrapping = TextWrapping.Wrap });
        content.Children.Add(ring);
        var dialog = new ContentDialog
        {
            XamlRoot = _xamlRoot(),
            Title = title,
            Content = content,
            CloseButtonText = "Cancel"
        };
        var started = false;
        var finished = false;
        string? failure = null;
        dialog.Loaded += (_, _) =>
        {
            if (started) return;
            started = true;
            _runUiOperation(async () =>
            {
                try { await mutation(cancellation.Token); }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                catch (Exception exception) { failure = exception.Message; }
                finally
                {
                    finished = true;
                    ring.IsActive = false;
                    dialog.Hide();
                }
            }, title);
        };
        dialog.Closing += (_, args) =>
        {
            if (finished) return;
            cancellation.Cancel();
            args.Cancel = true;
        };
        await _showDialog(dialog);
        lease.Dispose();
        if (_isShuttingDown() || !ReferenceEquals(repository, _viewModel.Repository)) return;
        // A cancelled or failed recursive update may have changed earlier submodules.
        // Always reconcile the UI with Git, including partial success.
        try
        {
            await _viewModel.RefreshAsyncForDesktopCheck();
            await _repositoryFilesViewModel.RefreshAsync();
        }
        catch (Exception exception)
        {
            await _showError(title + " refresh failed", exception.Message);
        }
        if (failure is not null)
            await _showError(title + " failed", failure);
    }
}
