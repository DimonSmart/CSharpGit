namespace CSharpGit.Application.Abstractions;

public enum PushToolbarAction
{
    Push,
    PushTo,
    ForcePushWithLease
}

/// <summary>Preferences governing Git synchronization workflows.</summary>
public interface IGitWorkflowSettings : IAppSettingsChangeSource
{
    bool AutoSetupRemoteOnPush { get; }
    PullStrategy DefaultPullStrategy { get; }
    PushToolbarAction DefaultPushAction { get; }
    bool ForcePullAutoStash { get; }
    bool UpdateSubmodulesAfterPull => false;
    SubmodulePushPolicy SubmodulePushPolicy => SubmodulePushPolicy.Default;

    Task SetUpdateSubmodulesAfterPullAsync(bool value, CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException("Submodule preferences are not supported by this settings provider."));
    Task SetSubmodulePushPolicyAsync(SubmodulePushPolicy value, CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException("Submodule preferences are not supported by this settings provider."));

    Task SetAutoSetupRemoteOnPushAsync(bool value, CancellationToken cancellationToken = default);
    Task SetDefaultPullStrategyAsync(PullStrategy strategy, CancellationToken cancellationToken = default);
    Task SetDefaultPushActionAsync(PushToolbarAction action, CancellationToken cancellationToken = default);
    Task SetForcePullAutoStashAsync(bool value, CancellationToken cancellationToken = default);
}
