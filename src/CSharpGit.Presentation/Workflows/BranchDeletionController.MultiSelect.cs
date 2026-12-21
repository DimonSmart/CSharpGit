using CSharpGit.Domain;
using CSharpGit.Presentation.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CSharpGit.Presentation.Workflows;

internal sealed partial class BranchDeletionController
{
    internal async Task ConfirmDeleteSelectedAsync(IReadOnlyList<RepositoryTreeNode> selectedNodes)
    {
        var repository = _viewModel.Repository;
        if (repository is null || _viewModel.IsBusy) return;

        IReadOnlyList<SelectedBranchDeletionTarget> targets = selectedNodes
            .Where(node => node.Kind is RepositoryTreeNodeKind.LocalBranch or RepositoryTreeNodeKind.RemoteBranch)
            .Where(node => node.Value is GitBranch)
            .DistinctBy(node => (node.Kind, node.ReferenceName))
            .Select(node => new SelectedBranchDeletionTarget(
                (GitBranch)node.Value!,
                node.Kind == RepositoryTreeNodeKind.RemoteBranch,
                node.AssociatedWorktreePath))
            .OrderBy(target => target.Branch.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(target => target.Branch.Name, StringComparer.Ordinal)
            .ToArray();
        targets = RefreshWorktreeAssociations(targets);
        if (targets.Count < 2) return;

        var local = targets.Where(target => !target.IsRemote).ToArray();
        var remote = targets.Where(target => target.IsRemote).ToArray();
        var protectedCount = local.Count(target =>
            target.Branch.IsCurrent || !string.IsNullOrWhiteSpace(target.AssociatedWorktreePath));
        var attemptedCount = targets.Count - protectedCount;

        var content = new StackPanel { Spacing = UiStyles.Resolve<double>("Spacing.L") };
        content.Children.Add(new TextBlock
        {
            Text = $"Selected {targets.Count} branches. Deletions are independent: successful deletions will not be rolled back if another deletion fails.",
            TextWrapping = TextWrapping.Wrap
        });
        var branchList = new StackPanel { Spacing = 4 };
        AddSelectedBranchList(branchList, "Local branches", local);
        AddSelectedBranchList(branchList, "Remote branches", remote);
        content.Children.Add(CreateBoundedBranchList(branchList));
        if (protectedCount > 0)
            content.Children.Add(new TextBlock { Text = $"{protectedCount} protected local branches will be skipped.", TextWrapping = TextWrapping.Wrap });

        var dialog = new ContentDialog
        {
            XamlRoot = _xamlRoot(),
            Title = attemptedCount > 0 ? "Delete selected branches?" : "Selected branches are protected",
            Content = content,
            PrimaryButtonText = attemptedCount switch
            {
                0 => string.Empty,
                1 => "Delete 1 branch",
                _ => $"Delete {attemptedCount} branches"
            },
            CloseButtonText = attemptedCount > 0 ? "Cancel" : "Close",
            DefaultButton = ContentDialogButton.Close
        };
        if (await _showDialog(dialog) != ContentDialogResult.Primary) return;
        if (_isShuttingDown() || !ReferenceEquals(repository, _viewModel.Repository) || _viewModel.IsBusy) return;
        targets = RefreshWorktreeAssociations(targets);

        var result = await _viewModel.Branches.DeleteSelectedBranchesAsync(
            repository, targets, reference => _viewModel.History.HandleReferenceDeleted(reference));
        if (result is null) return;

        var summary = new StackPanel { Spacing = 6 };
        summary.Children.Add(new TextBlock
        {
            Text = $"Deleted: {result.Deleted.Count}; skipped: {result.Skipped.Count}; failed: {result.Failed.Count}.",
            TextWrapping = TextWrapping.Wrap
        });
        if (result.Deleted.Count > 0)
        {
            summary.Children.Add(new TextBlock { Text = "Deleted", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            foreach (var item in result.Deleted)
                summary.Children.Add(new TextBlock { Text = item, TextWrapping = TextWrapping.Wrap });
        }
        if (result.Skipped.Count > 0)
        {
            summary.Children.Add(new TextBlock { Text = "Skipped", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            foreach (var item in result.Skipped)
                summary.Children.Add(new TextBlock { Text = item, TextWrapping = TextWrapping.Wrap });
        }
        if (result.Failed.Count > 0)
        {
            summary.Children.Add(new TextBlock { Text = "Failed", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            foreach (var item in result.Failed)
            {
                summary.Children.Add(new TextBlock { Text = item.BranchName, TextWrapping = TextWrapping.Wrap });
                summary.Children.Add(new TextBlock { Text = $"Git: {item.Message}", TextWrapping = TextWrapping.Wrap });
            }
        }
        await _showDialog(new ContentDialog
        {
            XamlRoot = _xamlRoot(),
            Title = "Selected branch deletion results",
            Content = CreateBoundedBranchList(summary),
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close
        });
    }

    private static void AddSelectedBranchList(StackPanel list, string heading, IReadOnlyList<SelectedBranchDeletionTarget> targets)
    {
        if (targets.Count == 0) return;
        list.Children.Add(new TextBlock { Text = $"{heading} ({targets.Count})", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        foreach (var target in targets)
        {
            var suffix = target switch
            {
                { IsRemote: false, Branch.IsCurrent: true } => " [currently checked out — skipped]",
                { IsRemote: false } when !string.IsNullOrWhiteSpace(target.AssociatedWorktreePath) => " [used by worktree — skipped]",
                _ => string.Empty
            };
            list.Children.Add(new TextBlock { Text = target.Branch.Name + suffix, TextWrapping = TextWrapping.Wrap });
        }
    }

    private IReadOnlyList<SelectedBranchDeletionTarget> RefreshWorktreeAssociations(
        IReadOnlyList<SelectedBranchDeletionTarget> targets)
    {
        var worktrees = _currentWorktrees();
        return targets.Select(target => target.IsRemote
            ? target
            : target with
            {
                AssociatedWorktreePath = worktrees.FirstOrDefault(worktree =>
                    string.Equals(worktree.Branch, target.Branch.Name, StringComparison.Ordinal))?.Path
            }).ToArray();
    }
}
