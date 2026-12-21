using CSharpGit.Presentation.ViewModels;
using Microsoft.UI.Input;
using Windows.System;
using Windows.UI.Core;

namespace CSharpGit.Presentation.Views;

public sealed partial class RepositoryExplorerView
{
    private HashSet<RepositoryTreeNode> _selectedBranches = [];
    private RepositoryTreeNode? _branchSelectionAnchor;
    private bool _showBranchFolderMarks;

    internal void UpdateBranchSelection(RepositoryTreeNode target, bool controlPressed, bool shiftPressed)
    {
        if (controlPressed && target.Kind == RepositoryTreeNodeKind.BranchFolder)
        {
            var folderBranches = EnumerateBranches(target.Children, visibleOnly: false).ToArray();
            var updatedSelection = new HashSet<RepositoryTreeNode>(_selectedBranches);
            if (folderBranches.All(_selectedBranches.Contains))
                updatedSelection.ExceptWith(folderBranches);
            else
                updatedSelection.UnionWith(folderBranches);
            SetBranchSelection(updatedSelection, includeSingleBranchFolder: true);
            return;
        }

        if (!IsBranch(target))
        {
            ClearBranchSelection();
            return;
        }

        if (shiftPressed && _branchSelectionAnchor is not null)
        {
            var visibleBranches = EnumerateBranches(_roots, visibleOnly: true).ToList();
            var anchorIndex = visibleBranches.IndexOf(_branchSelectionAnchor);
            var targetIndex = visibleBranches.IndexOf(target);
            if (anchorIndex >= 0 && targetIndex >= 0)
            {
                var start = Math.Min(anchorIndex, targetIndex);
                var count = Math.Abs(anchorIndex - targetIndex) + 1;
                var range = visibleBranches.GetRange(start, count);
                SetBranchSelection(controlPressed ? _selectedBranches.Union(range).ToHashSet() : range.ToHashSet(),
                    includeSingleBranchFolder: _showBranchFolderMarks);
                return;
            }
        }

        _branchSelectionAnchor = target;
        var selection = controlPressed ? new HashSet<RepositoryTreeNode>(_selectedBranches) : [];
        if (!selection.Add(target)) selection.Remove(target);
        SetBranchSelection(selection, includeSingleBranchFolder: controlPressed && _showBranchFolderMarks);
    }

    internal IReadOnlyList<RepositoryTreeNode> GetBranchSelectionForContext(RepositoryTreeNode target)
    {
        if (_selectedBranches.Count < 2) return [];
        if (_selectedBranches.Contains(target) || IsFullySelectedBranchFolder(target)) return _selectedBranches.ToArray();
        ClearBranchSelection();
        return [];
    }

    private bool IsFullySelectedBranchFolder(RepositoryTreeNode node)
    {
        if (node.Kind != RepositoryTreeNodeKind.BranchFolder) return false;
        var branches = EnumerateBranches(node.Children, visibleOnly: false).ToArray();
        return branches.Length > 0 && branches.All(_selectedBranches.Contains);
    }

    private void PruneBranchSelection()
    {
        if (_selectedBranches.Count == 0 && _branchSelectionAnchor is null) return;
        var branches = EnumerateBranches(_roots, visibleOnly: false).ToHashSet();
        if (_branchSelectionAnchor is not null && !branches.Contains(_branchSelectionAnchor))
            _branchSelectionAnchor = null;
        SetBranchSelection(_selectedBranches.Where(branches.Contains).ToHashSet(),
            includeSingleBranchFolder: _showBranchFolderMarks);
    }

    private void ClearBranchSelection()
    {
        _branchSelectionAnchor = null;
        SetBranchSelection([]);
    }

    private void SetBranchSelection(HashSet<RepositoryTreeNode> selection, bool includeSingleBranchFolder = false)
    {
        foreach (var removed in _selectedBranches.Except(selection)) removed.SetBranchSelectionMark(false);
        foreach (var selected in selection) selected.SetBranchSelectionMark(selection.Count > 1);
        _selectedBranches = selection;

        var showFolderMarks = selection.Count > 1 || (includeSingleBranchFolder && selection.Count == 1);
        if (showFolderMarks || _showBranchFolderMarks)
            foreach (var root in _roots) UpdateFolderSelectionMarks(root, showFolderMarks);
        _showBranchFolderMarks = showFolderMarks;
    }

    private bool UpdateFolderSelectionMarks(RepositoryTreeNode node, bool showFolderMarks)
    {
        if (IsBranch(node)) return _selectedBranches.Contains(node);

        var allChildrenSelected = node.Children.Count > 0;
        foreach (var child in node.Children)
            allChildrenSelected &= UpdateFolderSelectionMarks(child, showFolderMarks);
        if (node.Kind == RepositoryTreeNodeKind.BranchFolder)
            node.SetBranchSelectionMark(showFolderMarks && allChildrenSelected);
        return allChildrenSelected;
    }

    private static bool IsBranch(RepositoryTreeNode node) =>
        node.Kind is RepositoryTreeNodeKind.LocalBranch or RepositoryTreeNodeKind.RemoteBranch;

    private static IEnumerable<RepositoryTreeNode> EnumerateBranches(IEnumerable<RepositoryTreeNode> nodes, bool visibleOnly)
    {
        foreach (var node in nodes)
        {
            if (IsBranch(node)) yield return node;
            if (visibleOnly && !node.IsExpanded) continue;
            foreach (var child in EnumerateBranches(node.Children, visibleOnly)) yield return child;
        }
    }

    private static bool IsKeyDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;
}
