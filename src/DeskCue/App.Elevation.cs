using DeskCue.Platform;
using DeskCue.Services;

namespace DeskCue;

public partial class App
{
    private bool _startupElevationRelaunchAttempted;

    private bool SkipAutomaticElevationRepair =>
        DeskCueDataPathService.Current.IsDevelopmentRoot ||
        IsAutomatedProbeOrSmokeLaunch(_normalizedLaunchCommandLineArgs) ||
        NativeNotificationActivationBootstrap.IsNotificationLaunch(_normalizedLaunchCommandLineArgs);

    private bool TryRelaunchForStartupElevation()
    {
        bool alreadyAttempted = _startupElevationRelaunchAttempted ||
            TryGetAwaitParentExitProcessId(_normalizedLaunchCommandLineArgs) is not null;
        if (!StartupElevationPolicy.ShouldRelaunch(
                _startupElevationAssessment, alreadyAttempted, SkipAutomaticElevationRepair))
        {
            return false;
        }

        _startupElevationRelaunchAttempted = true;
        _ = DragDropPermissionService.ClearElevationCompatibilityFlags();
        _ = DragDropPermissionService.ClearShortcutRunAsFlags();
        string? packagedProtocolUri = DeskCueProtocolActivationService.TryExtractProtocolUri(
            null, SingleInstanceAndActivationInterop.TryGetPackagedProtocolUri(Log));
        string arguments = BuildUnelevatedRelaunchArguments(_normalizedLaunchCommandLineArgs,
            Environment.ProcessId, _processStartupLaunchDetected, packagedProtocolUri);
        bool started = DragDropPermissionService.TryRelaunchAsExplorerUser(arguments);
        if (!started)
        {
            Log("[Elevation] Standard-user handoff failed; continuing current instance");
        }

        return started;
    }

    private async Task RefreshStartupElevationAsync()
    {
        if (IsShuttingDown || UiDispatch.Phase != UiDispatch.PhaseKind.Ready)
        {
            return;
        }

        MarkStartupProgress();
        try
        {
            StartupElevationAssessment assessment = await StartupElevationPolicy.AssessWhenShellReadyAsync(
                DragDropPermissionService.AssessStartupElevation, Task.Delay, _startupElevationCancellation.Token);
            await UiDispatch.RunAsync(() =>
            {
                if (!IsShuttingDown)
                {
                    _startupElevationAssessment = assessment;
                    LogStartupElevationAssessment();
                    MarkStartupProgress();
                }
                return Task.CompletedTask;
            });
        }
        catch (OperationCanceledException) when (IsShuttingDown || UiDispatch.Phase != UiDispatch.PhaseKind.Ready)
        {
            // Normal shutdown also cancels the bounded shell-readiness wait.
        }
    }

    private async Task HandleStartupElevationAsync()
    {
        if (IsShuttingDown || UiDispatch.Phase != UiDispatch.PhaseKind.Ready)
        {
            return;
        }

        try
        {
            await UiDispatch.RunAsync(async () =>
            {
                if (IsShuttingDown)
                {
                    return;
                }

                // The tray/lifeline await may have outlived Explorer. Unknown
                // after a restart suppresses action rather than reusing a stale
                // known token or starting another unbounded reassessment.
                _startupElevationAssessment = DragDropPermissionService.AssessStartupElevation();
                LogStartupElevationAssessment();
                if (IsStartupMode && TryRelaunchForStartupElevation())
                {
                    Log("[Elevation] Verified unattended relaunch started; shutting down current instance");
                    await ShutdownForRestartAsync();
                    return;
                }

                ShowElevationNoticeIfNeeded();
            });
        }
        catch (OperationCanceledException) when (IsShuttingDown || UiDispatch.Phase != UiDispatch.PhaseKind.Ready)
        {
            // A rejected or shutting-down dispatcher must never create UI.
        }
    }

    private void LogStartupElevationAssessment() => Log(
        $"[Elevation] Startup assessment appElevated={_startupElevationAssessment.IsCurrentProcessElevated} " +
        $"explorerElevated={_startupElevationAssessment.IsExplorerElevated?.ToString() ?? "Unknown"} " +
        $"uacDisabled={_startupElevationAssessment.IsUacDisabled} " +
        $"canRelaunch={_startupElevationAssessment.CanRelaunchUnelevated} " +
        $"mismatch={_startupElevationAssessment.Mismatch}");
}
