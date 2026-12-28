using CSharpGit.Domain;
using CSharpGit.Presentation.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CSharpGit.Presentation.Workflows;

internal sealed partial class BranchDeletionController
{
    internal async Task ConfirmDeleteSelectedAsync(IReadOnlyList<RepositoryTreeNode> selectedNodes)
    {
        var targets = selectedNodes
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
        await ConfirmDeleteTargetsAsync(targets);
    }

    private async Task ConfirmDeleteTargetsAsync(
        IReadOnlyList<SelectedBranchDeletionTarget> initialTargets,
        string title = "Delete selected branches?",
        bool allowMatchingBranches = true,
        bool showResults = true)
    {
        var repository = _viewModel.Repository;
        if (repository is null || _viewModel.IsBusy) return;
        IReadOnlyList<SelectedBranchDeletionTarget> targets = RefreshWorktreeAssociations(initialTargets);
        if (targets.Count == 0) return;

        var local = targets.Where(target => !target.IsRemote).ToArray();
        var remote = targets.Where(target => target.IsRemote).ToArray();
        var protectedCount = local.Count(target =>
            target.Branch.IsCurrent || !string.IsNullOrWhiteSpace(target.AssociatedWorktreePath));
        var attemptedCount = targets.Count - protectedCount;
        var forceDeleteCheckBox = new CheckBox { Style = UiStyles.Resolve<Style>("CompactCheckBoxStyle"), Content = "Force delete local branches, even if not fully merged", IsChecked = false };
        var deleteRemoteCheckBox = new CheckBox { Style = UiStyles.Resolve<Style>("CompactCheckBoxStyle"), Content = "Also delete matching remote branches for selected local branches", IsChecked = false };
        var deleteLocalCheckBox = new CheckBox { Style = UiStyles.Resolve<Style>("CompactCheckBoxStyle"), Content = "Also delete matching local branches for selected remote branches", IsChecked = false };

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
        var offerRemote = allowMatchingBranches && local.Length > 0;
        var offerLocal = allowMatchingBranches && remote.Length > 0;
        if (offerRemote && local.Length == 1)
        {
            var match = _viewModel.Branches.ResolveRemoteDeletionTargetForLocal(local[0].Branch);
            offerRemote = match is not null;
            if (match is not null)
                deleteRemoteCheckBox.Content = $"Also delete remote branch '{match.Remote.Name}/{match.BranchName}'";
        }
        if (offerLocal && remote.Length == 1)
        {
            try
            {
                var match = _viewModel.Branches.ResolveRemoteDeletionTarget(remote[0].Branch).LocalBranch;
                offerLocal = match is not null;
                if (match is not null)
                {
                    deleteLocalCheckBox.Content = $"Also delete local branch '{match.Name}'";
                    deleteLocalCheckBox.IsEnabled = !match.IsCurrent;
                    if (match.IsCurrent)
                        content.Children.Add(new TextBlock { Text = "The local branch is currently checked out and cannot be deleted.", TextWrapping = TextWrapping.Wrap });
                }
            }
            catch (InvalidOperationException) { offerLocal = false; }
        }
        if (offerRemote) content.Children.Add(deleteRemoteCheckBox);
        if (offerLocal)
        {
            content.Children.Add(deleteLocalCheckBox);
            deleteLocalCheckBox.Checked += (_, _) => forceDeleteCheckBox.IsEnabled = true;
            deleteLocalCheckBox.Unchecked += (_, _) =>
            {
                forceDeleteCheckBox.IsChecked = false;
                forceDeleteCheckBox.IsEnabled = local.Length > 0;
            };
        }
        if (local.Length > 0 || offerLocal)
        {
            forceDeleteCheckBox.IsEnabled = local.Length > 0;
            content.Children.Add(forceDeleteCheckBox);
            content.Children.Add(new TextBlock { Text = "Force delete may remove the only branch reference to commits. Those commits may become difficult to recover.", TextWrapping = TextWrapping.Wrap, Opacity = 0.72 });
        }

        var dialog = new ContentDialog
        {
            XamlRoot = _xamlRoot(),
            Title = attemptedCount > 0 ? title : "Selected branches are protected",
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

        var worktreePaths = _currentWorktrees()
            .Where(worktree => !string.IsNullOrWhiteSpace(worktree.Branch))
            .GroupBy(worktree => worktree.Branch!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => (string?)group.First().Path, StringComparer.Ordinal);
        var options = new SelectedBranchDeletionOptions(
            forceDeleteCheckBox.IsChecked == true ? BranchDeletionMode.Force : BranchDeletionMode.Safe,
            deleteRemoteCheckBox.IsChecked == true,
            deleteLocalCheckBox.IsChecked == true,
            worktreePaths);
        var result = await _viewModel.Branches.DeleteSelectedBranchesAsync(
            repository, targets, options, reference => _viewModel.History.HandleReferenceDeleted(reference));
        if (result is null) return;
        if (!showResults && result.Failed.Count == 0 && result.Skipped.Count == 0) return;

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
