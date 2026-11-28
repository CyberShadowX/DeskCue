using DeskCue.Models;
using DeskCue.Platform;
using DeskCue.Services;

namespace DeskCue.Views;

public abstract partial class WidgetWindowBase
{
    internal bool IsExpandedCapsule =>
        _collapseInitialized &&
        EffectiveCollapseBehavior is WidgetCollapseBehavior.Click or WidgetCollapseBehavior.Smart &&
        !IsSettledCollapsedCapsule;

    private void SettleCollapseAnimationBeforeBoundsInteraction()
    {
        if (_isCollapseAnimationRendering)
        {
            StopCollapseAnimation(cancelShellTransition: true);
        }
    }

    private bool EvaluateCompactPointerOwnership(
        bool pointerInsideWindow,
        IntPtr pointerRootWindow,
        bool clearPendingHoverOnPeerOcclusion)
    {
        bool nativeRootCanReceivePointer = CanReceivePointerFromRootWindow(pointerRootWindow);
        bool isOccludedByPeerDeskCueWindow =
            !nativeRootCanReceivePointer &&
            WidgetLayerService.IsPeerDeskCueWindow(pointerRootWindow, HWnd);
        bool trusted = WidgetCompactInteractionPolicy.CanTrustPointerOwnership(
            pointerInsideWindow,
            nativeRootCanReceivePointer,
            HasRecentCompactRoutedPointerAuthority(),
            isOccludedByPeerDeskCueWindow);
        if (!trusted && clearPendingHoverOnPeerOcclusion && isOccludedByPeerDeskCueWindow)
        {
            CancelTimer(ref _collapseHoverTimer);
            ClearCompactRoutedPointerAuthority();
        }

        return trusted;
    }

    private void GuardHiddenExpandedLayerRestore(out bool shouldAbortRestore)
    {
        shouldAbortRestore = !Visible || IsHideAnimationRunning || IsClosing;
        if (shouldAbortRestore)
        {
            ReleaseExpandedWidgetLayerLease("expanded-state-hidden");
        }
    }
}
