namespace CSharpGit.Desktop.Tests;

public sealed class BranchMultiSelectDeletionUiContractTests
{
    [Fact]
    public void RepositoryTreeExposesMultiSelectionAndUsesTheCompleteBranchSelection()
    {
        var root = FindRepositoryRoot();
        var xaml = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Views", "RepositoryExplorerView.xaml"));
        var style = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Styles", "RepositoryTree.xaml"));
        var menu = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "RepositoryReferenceMenuController.cs"));
        var controller = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation", "Workflows", "BranchDeletionController.MultiSelect.cs"));
        var feature = File.ReadAllText(Path.Combine(root, "src", "CSharpGit.Presentation.Core", "ViewModels", "BranchesViewModel.cs"));

        Assert.Contains("SelectionMode=\"Single\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Visibility=\"{Binding BranchSelectionMarkVisibility}\"", style, StringComparison.Ordinal);
        Assert.Contains("Delete {selectedBranches.Count} selected branches", menu, StringComparison.Ordinal);
        Assert.Contains("ConfirmDeleteSelectedAsync(selectedBranches)", menu, StringComparison.Ordinal);
        Assert.Contains("content.Children.Add(CreateBoundedBranchList(branchList));", controller, StringComparison.Ordinal);
        Assert.Contains("Delete {attemptedCount} branches", controller, StringComparison.Ordinal);
        Assert.Contains("successful deletions will not be rolled back", controller, StringComparison.Ordinal);
        Assert.Contains("currently checked out", controller, StringComparison.Ordinal);
        Assert.Contains("used by worktree", controller, StringComparison.Ordinal);
        Assert.Contains("DeleteSelectedBranchesAsync", controller, StringComparison.Ordinal);
        Assert.Contains("BranchDeletionMode.Safe", feature, StringComparison.Ordinal);
        Assert.Contains("RemoteBranches.FirstOrDefault", feature, StringComparison.Ordinal);
        Assert.Contains("LocalBranches.FirstOrDefault", feature, StringComparison.Ordinal);
        Assert.Contains("catch (Exception exception) when (exception is not OperationCanceledException)", feature, StringComparison.Ordinal);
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
