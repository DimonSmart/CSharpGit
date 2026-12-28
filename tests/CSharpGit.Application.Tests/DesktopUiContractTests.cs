using System.Xml.Linq;

namespace CSharpGit.Application.Tests;

public sealed class DesktopUiContractTests
{
    [Fact]
    public void MainWindowKeepsLaunchLayoutScrollingClippingAndBusyContracts()
    {
        var root = FindRepositoryRoot();
        var document = XDocument.Load(Path.Combine(root, "src", "CSharpGit.Presentation", "MainPage.xaml"));
        var xaml = document.ToString(SaveOptions.DisableFormatting)
            + File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Views", "WorkingTreeView.xaml"))
            + File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Views", "HistoryWorkspaceView.xaml"))
            + File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Views", "HistoryView.xaml"))
            + File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Views", "StartScreenView.xaml"))
            + File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Views", "RepositoryToolbarView.xaml"));
        var operationBanner = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Controls", "OperationBanner.xaml"));
        var viewModel = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "ViewModels", "OpenRepositoryViewModel.cs"));
        var program = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Platforms", "Desktop", "Program.cs"));
        var splitter = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Controls", "GridSplitter.cs"));
        var selectableDiff = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Controls", "SelectableDiffViewer.xaml"));

        Assert.Contains("OpenRepository_Click", xaml);
        Assert.Contains("HistoryFilter", xaml);
        Assert.Contains("UpdateSourceTrigger=PropertyChanged", xaml);
        Assert.Contains("UnoPlatformHostBuilder.Create", program);
        Assert.Contains("host.RunAsync()", program);
        Assert.Contains(".UseWin32(", program);
        Assert.Contains("Win32RenderingBackend.Vulkan", program);
        Assert.All(new[] { ".UseMacOS()", ".UseX11()" }, platform => Assert.Contains(platform, program));
        Assert.True(Count(xaml, "GridSplitter") >= 3, "All principal panes must remain resizable.");
        Assert.Contains("UserControl", splitter);
        Assert.Contains("HasVisualSurfaceForCheck", splitter);
        Assert.Contains("ResizeCompleted", splitter);
        Assert.Contains("layout.json", splitter);
        Assert.Contains("HorizontalScrollBarVisibility=\"Auto\"", selectableDiff);
        Assert.Contains("VerticalScrollBarVisibility=\"Auto\"", selectableDiff);
        Assert.Contains("TextTrimming=\"CharacterEllipsis\"", xaml);
        Assert.Contains("MaxHeight=", xaml);
        Assert.Contains("IsActive=\"{Binding IsBusy}\"", xaml);
        Assert.Contains("Opening repository…", xaml);
        Assert.Contains("OperationBanner", xaml);
        Assert.Contains("OperationDisplay", operationBanner);
        Assert.Contains("!IsBusy", viewModel);
        Assert.Contains("SemaphoreSlim", viewModel);
        Assert.Contains("RaiseCanExecuteChanged", viewModel);
    }

    [Fact]
    public void GlobalThemeLivesInSettingsAndIsAppliedBeforeActivation()
    {
        var root = FindRepositoryRoot();
        var mainXaml = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "MainPage.xaml"));
        var mainPage = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Composition/WindowWorkspaceComposition.cs"));
        var dialogs = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Dialogs", "PageDialogController.cs"));
        var settingsWindow = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "SettingsWindowController.cs"));
        var settingsXaml = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "SettingsPage.xaml"));
        var settingsPage = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "SettingsPage.xaml.cs"));
        var settingsController = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "SettingsWindowController.cs"));
        var settingsViewModel = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation.Core", "ViewModels", "SettingsViewModel.cs"));
        var repositoryViewModel = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "ViewModels", "OpenRepositoryViewModel.cs"));
        var themeManager = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "ApplicationThemeManager.cs"));
        var app = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "App.xaml.cs"));
        var applicationContract = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Application", "Abstractions", "IAppearanceSettings.cs"));
        var infrastructure = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Infrastructure.Core", "JsonAppSettingsService.cs"));

        Assert.DoesNotContain("AppearanceDialog", mainXaml);
        Assert.DoesNotContain("AppearanceDialog", dialogs);
        Assert.DoesNotContain("Appearance_Click", mainPage);
        Assert.DoesNotContain("Appearance…", mainXaml);
        Assert.DoesNotContain("RequestedTheme=\"{Binding SelectedTheme", mainXaml);
        Assert.DoesNotContain("RequestedTheme = RootLayout.RequestedTheme", settingsWindow);

        Assert.Contains("Appearance", settingsXaml);
        Assert.Contains("ThemeModeComboBox", settingsXaml);
        Assert.True(
            settingsXaml.IndexOf("Appearance", StringComparison.Ordinal) < settingsXaml.IndexOf("Commit time display", StringComparison.Ordinal),
            "Appearance must be shown before commit-time settings.");
        Assert.All(new[] { "ApplicationThemeMode.System, \"System\"", "ApplicationThemeMode.Light, \"Light\"", "ApplicationThemeMode.Dark, \"Dark\"" },
            option => Assert.Contains(option, settingsViewModel));
        Assert.Contains("ApplyThemeModeAsync", settingsPage);
        Assert.Contains("ShowSettingsError(exception)", settingsPage);
        Assert.Contains("Could not apply settings", settingsPage);
        Assert.Contains("SettingsViewModel viewModel", settingsPage);
        Assert.Contains("new SettingsViewModel(_settings, _uiDispatcher)", settingsController);
        Assert.Contains("IUiDispatcher _uiDispatcher", settingsController);
        Assert.DoesNotContain("AppSettingsContext", settingsPage);
        Assert.DoesNotContain("AppSettingsContext", settingsViewModel);
        Assert.DoesNotContain("AppSettingsContext", repositoryViewModel);

        Assert.DoesNotContain("SelectedTheme", repositoryViewModel);
        Assert.DoesNotContain("SelectedThemeName", repositoryViewModel);
        Assert.DoesNotContain("IReadOnlyList<UiChoice<ElementTheme>> Themes", repositoryViewModel);
        Assert.DoesNotContain("ElementTheme", repositoryViewModel);

        Assert.Contains("ApplicationThemeMode ThemeMode", applicationContract);
        Assert.Contains("SetThemeModeAsync", applicationContract);
        Assert.Contains("ApplicationThemeManager", app);
        Assert.Contains("IAppearanceSettings _settings", themeManager);
        Assert.Contains("_settings.Changed += Settings_Changed", themeManager);
        Assert.Contains("_settings.Changed -= Settings_Changed", themeManager);
        Assert.Contains("ApplicationThemeMode.System => ElementTheme.Default", themeManager);
        Assert.Contains("ApplicationThemeMode.Light => ElementTheme.Light", themeManager);
        Assert.Contains("ApplicationThemeMode.Dark => ElementTheme.Dark", themeManager);
        Assert.Contains("ApplyCurrentTheme(root);", themeManager);
        Assert.Contains("ToElementTheme(_settings.ThemeMode)", themeManager);
        Assert.Contains("root.DispatcherQueue", themeManager);
        Assert.Contains("root.RequestedTheme != requestedTheme", themeManager);
        Assert.Contains("Unregister(root)", themeManager);
        Assert.Contains("_themeManager.Register(page)", settingsController);

        Assert.Contains("INotifyPropertyChanged", settingsViewModel);
        Assert.Contains("_settings.Changed += Settings_Changed", settingsViewModel);
        Assert.Contains("_settings.Changed -= Settings_Changed", settingsViewModel);

        var registrationIndex = app.IndexOf("_mainThemeRegistration = themeManager.Register(mainPage)", StringComparison.Ordinal);
        var contentIndex = app.IndexOf("_window.Content = mainPage", StringComparison.Ordinal);
        var activationIndex = app.LastIndexOf("_window.Activate();", StringComparison.Ordinal);
        Assert.True(registrationIndex >= 0 && registrationIndex < contentIndex && contentIndex < activationIndex,
            "Main root theme registration must happen before content assignment and Window.Activate().");

        Assert.DoesNotContain("Microsoft.UI.Xaml", applicationContract);
        Assert.DoesNotContain("ElementTheme", applicationContract);
        Assert.DoesNotContain("Microsoft.UI.Xaml", infrastructure);
        Assert.DoesNotContain("ElementTheme", infrastructure);
    }

    [Fact]
    public void MainWindowExposesAllOperationActionsAndStateDependentCommands()
    {
        var root = FindRepositoryRoot();
        var xaml = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "MainPage.xaml"))
            + File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Views", "WorkingTreeView.xaml"))
            + File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Views", "HistoryWorkspaceView.xaml"))
            + File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Views", "RepositoryToolbarView.xaml"))
            + File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Views", "WorkingTreeCommitEditorView.xaml"));
        var operationBanner = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Controls", "OperationBanner.xaml"));
        var page = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Composition/WindowWorkspaceComposition.cs"));
        var confirmationDialogs = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "RepositoryConfirmationController.cs"));
        var forcePushPage = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "RepositoryPushController.cs"));
        var commitActions = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "CommitActionController.cs"));
        var workingTreeMenus = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Views", "WorkingTreeView.ContextMenu.cs"));
        var branchMenus = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "RepositoryReferenceMenuController.cs"));
        var navigation = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "WorkspaceNavigationController.cs"));
        var pull = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "RepositoryPullController.cs"));
        var toolbar = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "RepositoryToolbarActionController.cs"));
        var surface = xaml + operationBanner + page + navigation + confirmationDialogs + forcePushPage + commitActions + workingTreeMenus + branchMenus + pull + toolbar;
        var viewModel = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "ViewModels", "OpenRepositoryViewModel.cs"));
        var repositorySync = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation.Core", "ViewModels", "RepositorySyncViewModel.cs"));
        var repositoryOperations = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation.Core", "ViewModels", "RepositoryOperationsViewModel.cs"));
        foreach (var command in new[]
        {
            "StageSelectedCommand", "StageAllCommand", "UnstageSelectedCommand", "UnstageAllCommand",
            "CommitCommand", "AmendCommand", "RequestDiscardSelectedCommand", "RequestDiscardAllCommand",
            "ConfirmBatchDiscardCommand", "CancelBatchDiscardCommand",
            "FetchCommand", "FetchAllCommand", "PullCommand", "Stashes.ApplyCommand",
            "Stashes.PopCommand", "MergeCommand", "InteractiveRebaseFromHere_Click", "ContinueOperationCommand", "SkipOperationCommand",
            "AbortOperationCommand", "MergeToolCommand", "MergeToolWorkflowCommand"
        }) Assert.Contains(command, surface);

        Assert.Contains("Push_Click", surface);
        Assert.Contains("_viewModel.RepositorySync.PushAsync", forcePushPage);
        Assert.Contains("Force push with lease…", surface);
        Assert.Contains("ForcePushWithLeaseAsync(repository, snapshot)", forcePushPage);
        Assert.Equal(1, Count(xaml, "IsEnabled=\"{Binding RepositorySync.CanForcePushWithLease}\""));
        Assert.Contains("public bool CanForcePushWithLease =>", repositorySync);
        Assert.Contains("Repository: not null", repositorySync);
        Assert.Contains("_context.CurrentOperation == RepositoryOperation.None", repositorySync);
        Assert.Contains("_context.CurrentLocalBranch is not null", repositorySync);
        Assert.DoesNotContain("public bool CanForcePushWithLease", viewModel);

        Assert.Contains("OperationState.CanContinue", repositoryOperations);
        Assert.Contains("OperationState.CanSkip", repositoryOperations);
        Assert.Contains("OperationState.CanAbort", repositoryOperations);
        Assert.Contains("SelectedConflict?.CanRunMergeTool", repositoryOperations);
    }

    [Fact]
    public void CommitWorkflowRequiresModalExplicitEmptyIndexChoiceAndProtectsDraftOnClose()
    {
        var root = FindRepositoryRoot();
        var xaml = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "MainPage.xaml"))
            + File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Views", "WorkingTreeView.xaml"))
            + File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Views", "HistoryWorkspaceView.xaml"));
        var dialogs = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "RepositoryConfirmationController.cs"));
        var viewModel = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "ViewModels", "OpenRepositoryViewModel.cs"));
        var commitCreation = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation.Core", "ViewModels", "CommitCreationViewModel.cs"));
        var page = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Composition/WindowWorkspaceComposition.cs"));
        var lifecycle = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Composition/WindowWorkspaceComposition.Lifetime.cs"));
        var app = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "App.xaml.cs"));
        var program = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Platforms", "Desktop", "Program.cs"));
        var close = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Windowing", "WindowCloseOrchestrator.cs"));
        var draftConfirmation = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Windowing", "CommitDraftCloseConfirmationDialog.cs"));

        Assert.DoesNotContain("EmptyIndexChoiceVisibility", xaml);
        Assert.DoesNotContain("Title=\"The index is empty\"", xaml);
        Assert.Contains("Title = \"Nothing is staged\"", dialogs);
        Assert.Contains("Content = \"There are working-tree changes, but nothing is staged for commit.\"", dialogs);
        Assert.Contains("PrimaryButtonText = \"Stage all and commit\"", dialogs);
        Assert.Contains("SecondaryButtonText = \"Create empty commit\"", dialogs);
        Assert.Contains("CloseButtonText = \"Cancel\"", dialogs);
        Assert.Contains("DefaultButton = ContentDialogButton.Close", dialogs);
        Assert.All(new[] { "StageAllAndCommitCommand", "ConfirmEmptyCommitCommand", "CancelCommitCommand" }, command => Assert.Contains(command, dialogs));
        Assert.Contains("!context.HasStagedChanges && context.HasUnstagedChanges", commitCreation);
        Assert.Contains("_workingTreeService.StageAllAsync", commitCreation);
        Assert.Contains("HasUnappliedCommitMessage", draftConfirmation);
        Assert.Contains("Keep editing", draftConfirmation);
        Assert.Contains("CloseConfirmation = new Windowing.CommitDraftCloseConfirmationDialog(", page);
        Assert.Contains("RequiresCloseConfirmation", close);
        Assert.Contains("session.RequiresCloseConfirmation", close);
        Assert.Contains("eventArgs.Cancel = true", app);
        Assert.Contains("WindowCloseDecision.Confirm", close);
        Assert.Contains("_coordinator.CancelConfirmation()", close);
        Assert.Contains("await UiBoundedTaskWait.WaitAsync(", close);
        Assert.Contains("DiagnosticsShutdownBudget,", close);
        Assert.Contains("session.PrepareForShutdownAsync(CancellationToken.None)", close);
        Assert.Contains("session.CompleteShutdown()", close);
        Assert.DoesNotContain("_window.Closed += async", app);
        Assert.Contains("application?.StopHost()", program);
    }

    [Fact]
    public void DestructiveConfirmationsUseContentDialogsAndStatusInfoBarsRemainInline()
    {
        var root = FindRepositoryRoot();
        var xaml = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "MainPage.xaml"))
            + File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Views", "WorkingTreeView.xaml"))
            + File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Views", "HistoryWorkspaceView.xaml"));
        var confirmationDialogs = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "RepositoryConfirmationController.cs"));
        var branchDeletion = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "BranchDeletionController.cs"));
        var commitActions = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "CommitActionController.cs"));
        var forcePush = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "RepositoryPushController.cs"));
        var page = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Composition/WindowWorkspaceComposition.cs"));
        var draftConfirmation = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Windowing", "CommitDraftCloseConfirmationDialog.cs"));

        Assert.Contains("<controls:OperationBanner", xaml);
        Assert.Contains("Binary file — text diff is not available.", xaml);
        Assert.Contains("The selected delta no longer exists.", xaml);
        Assert.Contains("Severity=\"Error\"", xaml);
        Assert.DoesNotContain("BatchDiscardConfirmationVisibility", xaml);
        Assert.DoesNotContain("EmptyIndexChoiceVisibility", xaml);
        Assert.DoesNotContain("Title=\"Discard unstaged changes?\"", xaml);
        Assert.DoesNotContain("Title=\"The index is empty\"", xaml);

        Assert.Contains("Title = \"Discard changes?\"", confirmationDialogs);
        Assert.Contains("DefaultButton = ContentDialogButton.Close", confirmationDialogs);

        Assert.Contains("Delete local branch?", branchDeletion);
        Assert.Contains("Delete remote branch?", branchDeletion);
        var sharedBranchDeletion = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "BranchDeletionController.MultiSelect.cs"));
        Assert.Contains("DefaultButton = ContentDialogButton.Close", sharedBranchDeletion);

        Assert.Contains("Checkout commit", commitActions);
        Assert.Contains("Soft reset", commitActions);
        Assert.Contains("Mixed reset", commitActions);
        Assert.Contains("Hard reset", commitActions);
        Assert.True(Count(commitActions, "DefaultButton = ContentDialogButton.Close") >= 2);

        Assert.Contains("Title = \"Force push with lease\"", forcePush);
        Assert.Contains("PrimaryButtonText = \"Force push with lease\"", forcePush);
        Assert.Contains("DefaultButton = ContentDialogButton.Close", forcePush);

        Assert.Contains("Title = \"Discard commit message?\"", draftConfirmation);
        Assert.Contains("PrimaryButtonText = \"Discard and close\"", draftConfirmation);
        Assert.Contains("CloseButtonText = \"Keep editing\"", draftConfirmation);
        Assert.Contains("DefaultButton = ContentDialogButton.Close", draftConfirmation);
        Assert.DoesNotContain("Title = \"Discard commit message?\"", page);
    }

    private static int Count(string value, string fragment) =>
        (value.Length - value.Replace(fragment, string.Empty, StringComparison.Ordinal).Length) / fragment.Length;

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CSharpGit.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("CSharpGit repository root was not found.");
    }
}
