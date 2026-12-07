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
    bool UpdateSubmodulesAfterPull { get; }
    SubmodulePushPolicy SubmodulePushPolicy { get; }

    Task SetUpdateSubmodulesAfterPullAsync(bool value, CancellationToken cancellationToken = default);
    Task SetSubmodulePushPolicyAsync(SubmodulePushPolicy value, CancellationToken cancellationToken = default);

    Task SetAutoSetupRemoteOnPushAsync(bool value, CancellationToken cancellationToken = default);
    Task SetDefaultPullStrategyAsync(PullStrategy strategy, CancellationToken cancellationToken = default);
    Task SetDefaultPushActionAsync(PushToolbarAction action, CancellationToken cancellationToken = default);
    Task SetForcePullAutoStashAsync(bool value, CancellationToken cancellationToken = default);
}
