using DeskCue.Models;

namespace DeskCue.Services;

public sealed partial class AppUpdateService
{
    // The settings host (IPC) and the background loop use the same service.
    // Only a result published while this caller waited is reusable. A later
    // manual refresh must always reach the feed, even after a failed check.
    private readonly SemaphoreSlim _checkGate = new(1, 1);
    private AppUpdateCheckResult? _lastCheckResult;

    public AppUpdateCheckResult? LastCheckResult => Volatile.Read(ref _lastCheckResult);

    public async Task<AppUpdateCheckResult> CheckForUpdatesAsync(
        string currentVersion, CancellationToken cancellationToken = default)
    {
        var observed = LastCheckResult;
        await _checkGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var completed = LastCheckResult;
            if (completed is not null && !ReferenceEquals(observed, completed) &&
                string.Equals(currentVersion, completed.CurrentVersion, StringComparison.Ordinal))
            {
                return completed;
            }

            var result = await QueryUpdateSourcesAsync(currentVersion, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return SetLastCheckResult(result);
        }
        finally
        {
            _checkGate.Release();
        }
    }
}
