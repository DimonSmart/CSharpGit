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
            .ToArray();
        targets = RefreshWorktreeAssociations(targets);
        if (targets.Count < 2) return;

        var local = targets.Where(target => !target.IsRemote).ToArray();
        var remote = targets.Where(target => target.IsRemote).ToArray();
        var protectedCount = local.Count(target =>
            target.Branch.IsCurrent || !string.IsNullOrWhiteSpace(target.AssociatedWorktreePath));

        var content = new StackPanel { Spacing = UiStyles.Resolve<double>("Spacing.L") };
        content.Children.Add(new TextBlock
        {
            Text = $"Selected {targets.Count} branches. Deletions are independent: successful deletions will not be rolled back if another deletion fails.",
            TextWrapping = TextWrapping.Wrap
        });
        if (local.Length > 0)
        {
            content.Children.Add(new TextBlock { Text = $"Local branches ({local.Length})", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            var list = new StackPanel { Spacing = 4 };
            foreach (var target in local)
                list.Children.Add(new TextBlock
                {
                    Text = target.Branch.Name + (target.Branch.IsCurrent
                        ? " [currently checked out — skipped]"
                        : !string.IsNullOrWhiteSpace(target.AssociatedWorktreePath) ? " [used by worktree — skipped]" : ""),
                    TextWrapping = TextWrapping.Wrap
                });
            content.Children.Add(new ScrollViewer { Content = list, MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        }
        if (remote.Length > 0)
        {
            content.Children.Add(new TextBlock { Text = $"Remote branches ({remote.Length})", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            foreach (var group in remote.GroupBy(target =>
                         _viewModel.Branches.ResolveRemoteDeletionTarget(target.Branch).Remote.Name))
            {
                content.Children.Add(new TextBlock { Text = group.Key, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                var list = new StackPanel { Spacing = 4 };
                foreach (var target in group)
                    list.Children.Add(new TextBlock { Text = target.Branch.Name, TextWrapping = TextWrapping.Wrap });
                content.Children.Add(new ScrollViewer { Content = list, MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            }
        }
        if (protectedCount > 0)
            content.Children.Add(new TextBlock { Text = $"{protectedCount} protected local branches will be skipped.", TextWrapping = TextWrapping.Wrap });

        var dialog = new ContentDialog
        {
            XamlRoot = _xamlRoot(),
            Title = "Delete selected branches?",
            Content = content,
            PrimaryButtonText = $"Delete {targets.Count} branches",
            CloseButtonText = "Cancel",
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
            Content = new ScrollViewer { Content = summary, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close
        });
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
