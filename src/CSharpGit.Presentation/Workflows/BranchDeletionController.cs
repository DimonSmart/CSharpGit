using CSharpGit.Application;
using CSharpGit.Domain;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

using CSharpGit.Presentation;
using CSharpGit.Presentation.ViewModels;

namespace CSharpGit.Presentation.Workflows;

// Owns local and remote branch deletion confirmations, including branch folders, and partial-failure reports.
internal sealed partial class BranchDeletionController(
    OpenRepositoryViewModel viewModel,
    Func<XamlRoot?> xamlRoot,
    Func<ContentDialog, Task<ContentDialogResult>> showDialog,
    Func<bool> isShuttingDown,
    Func<IReadOnlyList<WorktreeInfo>> currentWorktrees)
{
    private readonly OpenRepositoryViewModel _viewModel = viewModel;
    private readonly Func<XamlRoot?> _xamlRoot = xamlRoot;
    private readonly Func<ContentDialog, Task<ContentDialogResult>> _showDialog = showDialog;
    private readonly Func<bool> _isShuttingDown = isShuttingDown;
    private readonly Func<IReadOnlyList<WorktreeInfo>> _currentWorktrees = currentWorktrees;
    private const double BranchFolderListMaxHeight = 360;

    internal async Task ConfirmDeleteAsync(
        RepositoryTreeNode folderNode,
        BranchFolderInfo folderInfo)
    {
        var kind = folderInfo.Scope == BranchFolderScope.Local
            ? RepositoryTreeNodeKind.LocalBranch
            : RepositoryTreeNodeKind.RemoteBranch;
        var targets = CollectBranchFolderCandidates(folderNode, kind)
            .Select(candidate => new SelectedBranchDeletionTarget(
                candidate.Branch,
                folderInfo.Scope == BranchFolderScope.Remote,
                candidate.AssociatedWorktreePath))
            .ToArray();
        await ConfirmDeleteTargetsAsync(targets,
            $"Delete {(folderInfo.Scope == BranchFolderScope.Remote ? "remote " : "")}branches in '{folderInfo.Prefix}'?",
            allowMatchingBranches: false, showResults: false);
    }

    private static IReadOnlyList<BranchFolderDeletionCandidate> CollectBranchFolderCandidates(
        RepositoryTreeNode folderNode,
        RepositoryTreeNodeKind branchKind) =>
        BranchFolderDeletionPlanner.Collect(
            folderNode,
            node => node.Children,
            node => node.Kind == branchKind && node.Value is GitBranch branch
                ? new BranchFolderDeletionCandidate(branch, node.AssociatedWorktreePath)
                : null);

    private static ScrollViewer CreateBoundedBranchList(UIElement content) =>
        new()
        {
            Content = content,
            MaxHeight = BranchFolderListMaxHeight,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

    internal Task ConfirmDeleteLocalAsync(GitBranch branch) =>
        ConfirmDeleteTargetsAsync([new SelectedBranchDeletionTarget(branch, IsRemote: false)], "Delete local branch?", showResults: false);

    internal Task ConfirmDeleteRemoteAsync(GitBranch branch) =>
        ConfirmDeleteTargetsAsync([new SelectedBranchDeletionTarget(branch, IsRemote: true)], "Delete remote branch?", showResults: false);
}
