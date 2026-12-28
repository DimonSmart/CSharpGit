namespace CSharpGit.Desktop.Tests;

public sealed class BranchDeletionUiContractTests
{
    [Fact]
    public void RepositoryTreeUsesConfirmedBranchDeletionWorkflow()
    {
        var root = FindRepositoryRoot();
        var xaml = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Views", "RepositoryExplorerView.xaml"));
        var treeState = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Composition/WindowWorkspaceComposition.Shell.cs"));
        var workflow = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "RepositoryReferenceMenuController.cs")).ReplaceLineEndings("\n");
        var controller = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "BranchDeletionController.cs"));

        Assert.Contains("RightTapped=\"Tree_RightTapped\"", xaml, StringComparison.Ordinal);
        var explorer = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Views", "RepositoryExplorerView.xaml.cs"));
        Assert.Contains("_referenceMenus.Show(source, e, target, GetBranchSelectionForContext(target));", explorer, StringComparison.Ordinal);
        Assert.DoesNotContain("ReferenceMenuRequested", explorer, StringComparison.Ordinal);
        Assert.DoesNotContain("RightTapped -= RepositoryTree_RightTapped", treeState, StringComparison.Ordinal);
        Assert.DoesNotContain("RightTapped += RepositoryTreeBranchDeletion_RightTapped", treeState, StringComparison.Ordinal);
        Assert.Contains("_branchDeletion.ConfirmDeleteLocalAsync(branch)", workflow, StringComparison.Ordinal);
        var shared = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "BranchDeletionController.MultiSelect.cs"));
        Assert.Contains("ConfirmDeleteTargetsAsync([new SelectedBranchDeletionTarget(branch, IsRemote: false)]", controller, StringComparison.Ordinal);
        Assert.Contains("ConfirmDeleteTargetsAsync([new SelectedBranchDeletionTarget(branch, IsRemote: true)]", controller, StringComparison.Ordinal);
        Assert.Contains("Delete local branch?", controller, StringComparison.Ordinal);
        Assert.Contains("Delete remote branch?", controller, StringComparison.Ordinal);
        Assert.Contains("forceDeleteCheckBox.IsChecked == true", shared, StringComparison.Ordinal);
        Assert.Contains("BranchDeletionMode.Force : BranchDeletionMode.Safe", shared, StringComparison.Ordinal);
        Assert.Contains("Force delete may remove the only branch reference to commits.", shared, StringComparison.Ordinal);
        Assert.Contains("deleteLocalCheckBox.Unchecked", shared, StringComparison.Ordinal);
        Assert.Contains("forceDeleteCheckBox.IsChecked = false", shared, StringComparison.Ordinal);
        Assert.Contains("DefaultButton = ContentDialogButton.Close", shared, StringComparison.Ordinal);
        Assert.Contains("_viewModel.Branches.DeleteSelectedBranchesAsync(", shared, StringComparison.Ordinal);
        Assert.Contains("AddMenuItem(flyout, \"Delete\", () => !_viewModel.IsBusy,\n            () => _branchDeletion.ConfirmDeleteRemoteAsync(remoteBranch))", workflow, StringComparison.Ordinal);
        Assert.Equal(2, CountOccurrences(workflow, "Show branch history only"));
        Assert.Contains("_showReferenceHistory(branch.Name", workflow, StringComparison.Ordinal);
        Assert.Contains("_showReferenceHistory(remoteBranch.Name", workflow, StringComparison.Ordinal);

        Assert.DoesNotContain("_referenceService.DeleteBranchAsync", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("_repositorySyncService.DeleteRemoteBranchAsync", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("_viewModel.RunMutationAsync(", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void CombinedDeletionOrderingAndPartialSuccessBelongToBranchesFeature()
    {
        var root = FindRepositoryRoot();
        var feature = File.ReadAllText(Path.Combine(
            root,
            "src",
            "CSharpGit.Presentation.Core",
            "ViewModels",
            "BranchesViewModel.cs"));

        var localStart = feature.IndexOf("public async Task<BranchDeletionOperationResult> DeleteLocalBranchAsync", StringComparison.Ordinal);
        var remoteStart = feature.IndexOf("public async Task<BranchDeletionOperationResult> DeleteRemoteBranchAsync", StringComparison.Ordinal);
        Assert.True(localStart >= 0 && remoteStart > localStart);

        var localWorkflow = feature[localStart..remoteStart];
        var localDelete = localWorkflow.IndexOf("_referenceService.DeleteBranchAsync(", StringComparison.Ordinal);
        var remoteDelete = localWorkflow.IndexOf("_syncService.DeleteRemoteBranchAsync(", StringComparison.Ordinal);
        Assert.True(localDelete >= 0 && remoteDelete > localDelete);
        Assert.Contains("secondaryFailure = exception.Message;", localWorkflow, StringComparison.Ordinal);
        Assert.Contains("localDeleted = true;", localWorkflow, StringComparison.Ordinal);
        Assert.Contains("remoteDeleted = true;", localWorkflow, StringComparison.Ordinal);

        var remoteEnd = feature.IndexOf("internal BranchFolderDeletionPlan", remoteStart, StringComparison.Ordinal);
        Assert.True(remoteEnd > remoteStart);
        var remoteWorkflow = feature[remoteStart..remoteEnd];
        remoteDelete = remoteWorkflow.IndexOf("_syncService.DeleteRemoteBranchAsync(", StringComparison.Ordinal);
        localDelete = remoteWorkflow.IndexOf("_referenceService.DeleteBranchAsync(", StringComparison.Ordinal);
        Assert.True(remoteDelete >= 0 && localDelete > remoteDelete);
        Assert.Contains("secondaryFailure = exception.Message;", remoteWorkflow, StringComparison.Ordinal);
        Assert.Contains("remoteDeleted = true;", remoteWorkflow, StringComparison.Ordinal);
        Assert.Contains("localDeleted = true;", remoteWorkflow, StringComparison.Ordinal);
    }

    [Fact]
    public void BranchFolderContextMenuUsesStronglyTypedMetadataAndScopedLabels()
    {
        var root = FindRepositoryRoot();
        var menu = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "RepositoryReferenceMenuController.cs")).ReplaceLineEndings("\n");

        Assert.Contains("case RepositoryTreeNodeKind.BranchFolder when node.Value is BranchFolderInfo folderInfo:", menu, StringComparison.Ordinal);
        Assert.Contains("Delete all branches in this folder…", menu, StringComparison.Ordinal);
        Assert.Contains("Delete all remote branches in this folder…", menu, StringComparison.Ordinal);
        Assert.Contains("!_viewModel.IsBusy", menu, StringComparison.Ordinal);
        Assert.Contains("_branchDeletion.ConfirmDeleteAsync(node, folderInfo)", menu, StringComparison.Ordinal);
        Assert.DoesNotContain("case RepositoryTreeNodeKind.Group when node.Name == \"Branches\"", menu, StringComparison.Ordinal);
        Assert.Contains("case RepositoryTreeNodeKind.Remote when node.Value is GitRemote remote:", menu, StringComparison.Ordinal);
        Assert.Contains("Remove remote…", menu, StringComparison.Ordinal);
        Assert.Contains("ConfirmRemoveRemoteAsync(remote)", menu, StringComparison.Ordinal);
    }

    [Fact]
    public void BranchFolderDeletionLeavesTreeTranslationInViewAndMutationInFeature()
    {
        var root = FindRepositoryRoot();
        var workflow = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "BranchDeletionController.cs"));
        var feature = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation.Core", "ViewModels", "BranchesViewModel.cs"));
        var planner = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation.Core", "ViewModels", "BranchFolderDeletionPlanning.cs"));

        Assert.Contains("BranchFolderDeletionPlanner.Collect(", workflow, StringComparison.Ordinal);
        var shared = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "BranchDeletionController.MultiSelect.cs"));
        Assert.Contains("allowMatchingBranches: false", workflow, StringComparison.Ordinal);
        Assert.Contains("ConfirmDeleteTargetsAsync(targets", workflow, StringComparison.Ordinal);
        Assert.Contains("BranchFolderListMaxHeight = 360", workflow, StringComparison.Ordinal);
        Assert.Contains("VerticalScrollBarVisibility = ScrollBarVisibility.Auto", workflow, StringComparison.Ordinal);
        Assert.Contains("DeleteSelectedBranchesAsync(", shared, StringComparison.Ordinal);
        Assert.Contains("Git: {item.Message}", shared, StringComparison.Ordinal);
        Assert.DoesNotContain("_referenceService.DeleteBranchAsync", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("_repositorySyncService.DeleteRemoteBranchAsync", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("RunMutationAsync(", workflow, StringComparison.Ordinal);
        Assert.Contains("BranchFolderDeletionExecutor.ExecuteAsync(", feature, StringComparison.Ordinal);
        Assert.Contains("_referenceService.DeleteBranchAsync(", feature, StringComparison.Ordinal);
        Assert.Contains("_syncService.DeleteRemoteBranchAsync(", feature, StringComparison.Ordinal);
        Assert.Contains("successfulBranches.Add(branchName)", planner, StringComparison.Ordinal);
        Assert.Contains("catch (Exception exception) when (exception is not OperationCanceledException)", planner, StringComparison.Ordinal);
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "CSharpGit.slnx"))) return directory.FullName;
            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate CSharpGit repository root.");
    }
}
