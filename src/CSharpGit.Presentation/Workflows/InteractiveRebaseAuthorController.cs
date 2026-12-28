using CSharpGit.Application.Abstractions;
using CSharpGit.Presentation.Controls;
using CSharpGit.Presentation.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CSharpGit.Presentation.Workflows;

// Owns the Change Author interaction within the existing interactive-rebase editor.
internal sealed class InteractiveRebaseAuthorController(
    OpenRepositoryViewModel viewModel,
    ContentDialog rebaseDialog,
    Func<bool> isShuttingDown,
    Action<Func<Task>, string> runUiOperation,
    Action<Exception, string> reportUiFailure)
{
    private readonly OpenRepositoryViewModel _viewModel = viewModel;
    private readonly ContentDialog _rebaseDialog = rebaseDialog;
    private readonly Func<bool> _isShuttingDown = isShuttingDown;
    private readonly Action<Func<Task>, string> _runUiOperation = runUiOperation;
    private readonly Action<Exception, string> _reportUiFailure = reportUiFailure;
    private Button? _button;

    internal void Initialize() => _rebaseDialog.Loaded += RebaseDialog_Loaded;

    private void RebaseDialog_Loaded(object sender, RoutedEventArgs args)
    {
        if (_button is not null || _isShuttingDown()) return;
        var root = _rebaseDialog.Content as DependencyObject ?? _rebaseDialog;
        _button = Dialogs.PageDialogController.FindNamedDescendant<Button>(
            root, "ChangeInteractiveRebaseAuthorButton");
        if (_button is not null)
            _button.Click += ChangeInteractiveRebaseAuthor_Click;
    }

    internal void Shutdown()
    {
        _rebaseDialog.Loaded -= RebaseDialog_Loaded;
        if (_button is not null)
        {
            _button.Click -= ChangeInteractiveRebaseAuthor_Click;
            _button = null;
        }
    }

    private void ChangeInteractiveRebaseAuthor_Click(object sender, RoutedEventArgs e) =>
        _runUiOperation(() => ChangeInteractiveRebaseAuthorAsync(sender), "Change rebase author");

    private async Task ChangeInteractiveRebaseAuthorAsync(object sender)
    {
        var repository = _viewModel.Repository;
        if (repository is null || _isShuttingDown()) return;
        if (sender is not FrameworkElement target
            || Dialogs.PageDialogController.FindNamedDescendant<InteractiveRebaseTodoEditor>(
                _rebaseDialog,
                "InteractiveRebaseTodoEditor") is not { } editor)
        {
            return;
        }

        var todoText = editor.Text;
        var selectionStart = editor.SelectionStart;
        var selectionLength = editor.SelectionLength;

        InteractiveRebaseAuthorChangeAnalysis analysis;
        try
        {
            analysis = _viewModel.InteractiveRebase.AnalyzeInteractiveRebaseAuthorChange(
                todoText,
                selectionStart,
                selectionLength);
        }
        catch (Exception exception)
        {
            if (!_isShuttingDown())
                ShowChangeAuthorErrorFlyout(target, exception.Message);
            return;
        }

        string? identityFailure = null;
        CSharpGit.Domain.RepositoryIdentitySnapshot? identity = null;
        try
        {
            identity = await _viewModel.InteractiveRebase.ReadInteractiveRebaseAuthorIdentityAsync();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            identityFailure = exception.Message;
        }

        if (_isShuttingDown() || !ReferenceEquals(repository, _viewModel.Repository))
            return;

        var effectiveName = identity?.Name.EffectiveValue?.Trim();
        var effectiveEmail = identity?.Email.EffectiveValue?.Trim();
        var resources = Microsoft.UI.Xaml.Application.Current.Resources;
        var controlHeight = (double)resources["Height.Control"];
        var spacing = (double)resources["Spacing.M"];
        var compactButtonStyle = (Style)resources["CompactButtonStyle"];
        var compactTextBoxStyle = (Style)resources["CompactTextBoxStyle"];
        var compactCheckBoxStyle = (Style)resources["CompactCheckBoxStyle"];
        var titleTextStyle = (Style)resources["TitleTextStyle"];
        var bodyStrongTextStyle = (Style)resources["BodyStrongTextStyle"];
        var bodySubduedTextStyle = (Style)resources["BodySubduedTextStyle"];
        var secondaryTextStyle = (Style)resources["SecondaryTextStyle"];

        var resetMode = new RadioButton
        { Style = UiStyles.Resolve<Style>("CompactRadioButtonStyle"),
            Content = "Reset to current Git identity",
            GroupName = "ChangeAuthorSource",
            IsChecked = true,

        };
        var identityText = new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(effectiveName)
                   && !string.IsNullOrWhiteSpace(effectiveEmail)
                ? $"Current: {effectiveName} <{effectiveEmail}>"
                : identityFailure is null
                    ? "Git will resolve the current identity when rebase runs."
                    : "Current identity could not be read; Git will resolve it when rebase runs.",
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Margin = new Thickness(controlHeight, 0, 0, 0),
            Style = bodySubduedTextStyle
        };

        var explicitMode = new RadioButton
        { Style = UiStyles.Resolve<Style>("CompactRadioButtonStyle"),
            Content = "Set author explicitly",
            GroupName = "ChangeAuthorSource",

        };
        var nameBox = new TextBox
        {
            Header = "Name",
            Style = compactTextBoxStyle
        };
        var emailBox = new TextBox
        {
            Header = "Email",
            Style = compactTextBoxStyle
        };

        var resetAuthorDate = new CheckBox
        {
            Content = "Reset author date as well",
            IsChecked = false,
            Style = compactCheckBoxStyle
        };

        var selectedScope = new RadioButton
        { Style = UiStyles.Resolve<Style>("CompactRadioButtonStyle"),
            Content = $"Selected commit lines ({analysis.SelectedEligibleCount})",
            GroupName = "ChangeAuthorScope",
            IsEnabled = analysis.SelectedEligibleCount > 0,
            IsChecked = analysis.SelectedEligibleCount > 0,

        };
        var allScope = new RadioButton
        { Style = UiStyles.Resolve<Style>("CompactRadioButtonStyle"),
            Content = $"All eligible commits ({analysis.AllEligibleCount})",
            GroupName = "ChangeAuthorScope",
            IsEnabled = analysis.AllEligibleCount > 0,
            IsChecked = analysis.SelectedEligibleCount == 0 && analysis.AllEligibleCount > 0,

        };

        var scopeInfo = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
            Style = secondaryTextStyle
        };
        var validationError = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
            Style = secondaryTextStyle
        };
        var apply = new Button
        {
            Content = "Apply",
            Style = compactButtonStyle
        };
        var cancel = new Button
        {
            Content = "Cancel",
            Style = compactButtonStyle
        };

        var authorFields = new StackPanel
        {
            Spacing = spacing,
            Margin = new Thickness(controlHeight, 0, 0, 0),
            Visibility = Visibility.Collapsed
        };
        authorFields.Children.Add(nameBox);
        authorFields.Children.Add(emailBox);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = spacing
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(apply);

        var body = new StackPanel
        {
            Spacing = spacing
        };
        body.Children.Add(resetMode);
        body.Children.Add(identityText);
        body.Children.Add(explicitMode);
        body.Children.Add(authorFields);
        body.Children.Add(resetAuthorDate);
        body.Children.Add(new TextBlock
        {
            Text = "Apply to",
            Margin = new Thickness(0, spacing, 0, 0),
            Style = bodyStrongTextStyle
        });
        body.Children.Add(selectedScope);
        body.Children.Add(allScope);
        body.Children.Add(scopeInfo);
        body.Children.Add(new TextBlock
        {
            Text = "Rewrites Git history; commit hashes may change from the first modified commit onward.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, spacing, 0, 0),
            Style = secondaryTextStyle
        });
        body.Children.Add(validationError);

        var content = new StackPanel
        {
            Width = 400,
            Spacing = spacing
        };
        content.Children.Add(new TextBlock
        {
            Text = "Change author",
            Style = titleTextStyle
        });
        content.Children.Add(new ScrollViewer
        {
            Content = body,
            MaxHeight = 420,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Auto,
            HorizontalScrollMode = ScrollMode.Disabled
        });
        content.Children.Add(buttons);

        var flyout = new Flyout
        {
            Content = content
        };
        var rebaseDialog = _rebaseDialog;
        var start = Dialogs.PageDialogController.FindNamedDescendant<Button>(
            (DependencyObject)rebaseDialog.Content, "StartInteractiveRebaseButton");
        if (start is null) return;
        var startRebaseWasEnabled = start.IsEnabled;
        flyout.Closed += (_, _) =>
        {
            if (!_isShuttingDown())
                start.IsEnabled = startRebaseWasEnabled;
        };

        void UpdateAuthorMode()
        {
            var explicitAuthor = explicitMode.IsChecked == true;
            authorFields.Visibility = explicitAuthor
                ? Visibility.Visible
                : Visibility.Collapsed;
            UpdateApplyState();
        }

        void UpdateScopeInfo()
        {
            var selected = selectedScope.IsChecked == true;
            var unsupported = selected
                ? analysis.SelectedUnsupportedCount
                : analysis.AllUnsupportedCount;

            scopeInfo.Text = unsupported > 0
                ? $"{unsupported} commit rows in squash/fixup groups will be skipped."
                : string.Empty;
            scopeInfo.Visibility = unsupported > 0
                ? Visibility.Visible
                : Visibility.Collapsed;
            UpdateApplyState();
        }

        void UpdateApplyState()
        {
            var scopeAvailable = selectedScope.IsChecked == true
                ? analysis.SelectedEligibleCount > 0
                : allScope.IsChecked == true
                  && analysis.AllEligibleCount > 0;
            var sourceAvailable = resetMode.IsChecked == true
                                  || explicitMode.IsChecked == true;
            apply.IsEnabled = scopeAvailable && sourceAvailable;
        }

        resetMode.Checked += (_, _) => UpdateAuthorMode();
        explicitMode.Checked += (_, _) => UpdateAuthorMode();
        selectedScope.Checked += (_, _) => UpdateScopeInfo();
        allScope.Checked += (_, _) => UpdateScopeInfo();
        cancel.Click += (_, _) => flyout.Hide();
        apply.Click += (_, _) =>
            _runUiOperation(ApplyAuthorAsync, "Apply rebase author change");

        async Task ApplyAuthorAsync()
        {
            validationError.Visibility = Visibility.Collapsed;
            validationError.Text = string.Empty;

            try
            {
                var useCurrentIdentity = resetMode.IsChecked == true;
                var scope = selectedScope.IsChecked == true
                    ? InteractiveRebaseAuthorChangeScope.SelectedCommitLines
                    : InteractiveRebaseAuthorChangeScope.AllEligibleCommits;
                apply.IsEnabled = false;
                var result = await _viewModel.InteractiveRebase.ApplyInteractiveRebaseAuthorChangeAsync(
                    new InteractiveRebaseAuthorChangeRequest(
                        todoText,
                        selectionStart,
                        selectionLength,
                        scope,
                        useCurrentIdentity ? string.Empty : nameBox.Text,
                        useCurrentIdentity ? string.Empty : emailBox.Text,
                        resetAuthorDate.IsChecked == true,
                        ResetToCurrentGitIdentity: useCurrentIdentity));

                if (_isShuttingDown() || !ReferenceEquals(repository, _viewModel.Repository))
                    return;
                _viewModel.InteractiveRebase.RebaseTodoText = result.TodoText;
                editor.Text = result.TodoText;
                flyout.Hide();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _reportUiFailure(exception, "Apply rebase author change");
                if (!_isShuttingDown() && ReferenceEquals(repository, _viewModel.Repository))
                {
                    validationError.Text = exception.Message;
                    validationError.Visibility = Visibility.Visible;
                    UpdateApplyState();
                }
            }
        }

        UpdateAuthorMode();
        UpdateScopeInfo();
        start.IsEnabled = false;
        flyout.ShowAt(target);
    }

    private static void ShowChangeAuthorErrorFlyout(
        FrameworkElement target,
        string message)
    {
        var flyout = new Flyout
        {
            Content = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 480,
                IsTextSelectionEnabled = true
            }
        };
        flyout.ShowAt(target);
    }
}
