using CSharpGit.Presentation.Controls;
using CSharpGit.Presentation.Threading;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

using CSharpGit.Presentation.ViewModels;

namespace CSharpGit.Presentation.Dialogs;

// Owns page-scoped modal serialization, cancellation and rebase editor layout.
internal sealed class PageDialogController(Page page, OpenRepositoryViewModel viewModel, Func<bool> isShuttingDown)
{
    private readonly Page _page = page;
    private readonly OpenRepositoryViewModel _viewModel = viewModel;
    private readonly Func<bool> _isShuttingDown = isShuttingDown;
    private ContentDialog InteractiveRebaseDialog => GetDialog("InteractiveRebaseDialog");
    private readonly UiPageDialogGate _pageDialogGate = new();
    private readonly CancellationTokenSource _pageDialogLifetime = new();

    private ContentDialog? _activeDialog;
    private TaskCompletionSource? _activeDialogCompletion;

    internal void Shutdown()
    {
        _pageDialogLifetime.Cancel();
        _activeDialog?.Hide();
    }

    internal async Task DismissActiveDialogForDesktopCheckAsync()
    {
        var completion = _activeDialogCompletion;
        if (completion is null) return;
        _activeDialog?.Hide();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    internal Task<ContentDialogResult> ShowAsync(ContentDialog dialog) =>
        _pageDialogGate.ExecuteAsync(
            async () =>
            {
                if (_isShuttingDown() || _page.XamlRoot is null)
                    return ContentDialogResult.None;

                dialog.XamlRoot = _page.XamlRoot;
                var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _activeDialog = dialog;
                _activeDialogCompletion = completion;
                try { return await dialog.ShowAsync(); }
                finally
                {
                    _activeDialog = null;
                    _activeDialogCompletion = null;
                    completion.TrySetResult();
                }
            },
            ContentDialogResult.None,
            _pageDialogLifetime.Token);



    internal async Task ShowInteractiveRebaseEditorAsync()
    {
        var dialog = InteractiveRebaseDialog;

        // Size the actual content before ShowAsync. Resizing the popup from
        // Opened can leave the rendered footer and hit-test bounds out of sync.
        var editor = (dialog.Content as Panel)?.Children
            .OfType<InteractiveRebaseTodoEditor>().SingleOrDefault()
            ?? throw new InvalidOperationException("The interactive rebase editor is missing.");
        var rootSize = _page.XamlRoot?.Size;
        var viewportWidth = rootSize?.Width ?? _page.ActualWidth;
        var viewportHeight = rootSize?.Height ?? _page.ActualHeight;
        var dialogWidth = Math.Min(1200d, Math.Max(280d, viewportWidth - 96d));
        dialog.MaxWidth = dialogWidth;
        dialog.MinWidth = Math.Min(900d, dialogWidth);
        editor.Width = Math.Max(200d, dialogWidth - 48d);
        // Keep space for the title, context, footer and dialog padding.
        var editorHeight = Math.Clamp(viewportHeight - 260d, 140d, 600d);
        editor.MinHeight = Math.Min(350d, editorHeight);
        editor.MaxHeight = editorHeight;
        editor.Height = editorHeight;

        void Dialog_Opened(ContentDialog sender, ContentDialogOpenedEventArgs args) =>
            editor.FocusEditor();

        string? submittedTodo = null;
        void Dialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args) =>
            submittedTodo = editor.Text;

        var repository = _viewModel.Repository;
        dialog.Opened += Dialog_Opened;
        dialog.PrimaryButtonClick += Dialog_PrimaryButtonClick;
        ContentDialogResult result;
        try
        {
            result = await ShowAsync(dialog);
        }
        finally
        {
            dialog.Opened -= Dialog_Opened;
            dialog.PrimaryButtonClick -= Dialog_PrimaryButtonClick;
        }

        if (result != ContentDialogResult.Primary || _isShuttingDown()
            || !ReferenceEquals(repository, _viewModel.Repository))
            return;

        // Don't look for an editor in a popup's visual tree after it closes.
        await _viewModel.InteractiveRebase.StartPreparedInteractiveRebaseAsync(submittedTodo ?? editor.Text);
    }

    internal static T? FindNamedDescendant<T>(DependencyObject root, string name)
        where T : FrameworkElement
    {
        if (root is T element && string.Equals(element.Name, name, StringComparison.Ordinal))
            return element;

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            if (FindNamedDescendant<T>(VisualTreeHelper.GetChild(root, index), name) is { } child)
                return child;
        }

        return null;
    }

    internal ContentDialog GetDialog(string key)
    {
        if (_page.Resources[key] is not ContentDialog dialog)
            throw new InvalidOperationException($"Page dialog resource '{key}' was not found.");

        dialog.DataContext = _viewModel;
        dialog.XamlRoot = _page.XamlRoot;
        return dialog;
    }
}
