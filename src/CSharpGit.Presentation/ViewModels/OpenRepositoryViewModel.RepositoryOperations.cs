using CSharpGit.Domain;

namespace CSharpGit.Presentation.ViewModels;

public sealed partial class OpenRepositoryViewModel : IRepositoryOperationsContext
{
    bool IRepositoryOperationsContext.CanRunRepositoryMutation => CanMutate();

    async Task<bool> IRepositoryOperationsContext.RunRepositoryOperationMutationAsync(
        Repository expectedRepository,
        Func<Task> mutation,
        string? errorContext)
    {
        if (!ReferenceEquals(Repository, expectedRepository) || !CanMutate()) return false;
        var previousHead = CurrentHeadCommit;
        var selectionIntent = History.SelectionIntentVersion;
        var completed = await MutateAsync(mutation, errorContext, expectedRepository: expectedRepository);
        if (completed && ReferenceEquals(Repository, expectedRepository)
            && !RepositoryOperations.HasOperationOrConflicts
            && CurrentHeadCommit is { } head
            && !string.Equals(previousHead, head, StringComparison.Ordinal)
            && History.SelectionIntentVersion == selectionIntent
            && Stashes.SelectedStash is null)
            await History.SelectCommitInCurrentHistoryAsync(head, selectionIntent);
        return completed;
    }
}
