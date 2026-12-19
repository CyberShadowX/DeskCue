namespace DeskCue.Tests;

/// <summary>
/// Pins the storm-guard wiring: the ledger's clean-exit call sites, the two
/// startup gates, and the watcher's pre-start settings guard. The unit tests
/// cover the policy; these pins keep the App-side integration from silently
/// losing a call site to a refactor (feedback #576 batch).
/// </summary>
public sealed class StartupStormGuardContractTests
{
    private const string AppSource = "src/DeskCue/App.xaml.cs";
    private const string AppStartupSource = "src/DeskCue/App.Startup.cs";
    private const string WatcherSource = "src/DeskCue/Services/DesktopAutoOrganizationWatcher.cs";
    private const string SnapshotSource = "src/DeskCue/App.DiagnosticsBundle.cs";

    [Fact]
    public void CleanExitIsRecordedOnEveryIntentionalExitPath()
    {
        string app = File.ReadAllText(TestPaths.FromRepository(AppSource));

        // The shared shutdown sequence and end-session flush close the ledger.
        // Only the early handoff may exit without a ledger. Once initialized,
        // the late relaunch must go through the shared shutdown sequence.
        int handoff = app.IndexOf("if (TryRelaunchForStartupElevation())", StringComparison.Ordinal);
        int ledger = app.IndexOf("_startupSessionLedger = new StartupSessionLedger(", StringComparison.Ordinal);
        Assert.True(handoff >= 0 && handoff < ledger);
        Assert.Contains("Environment.Exit(0);", app[handoff..ledger], StringComparison.Ordinal);
        Assert.Equal(2, Count(app, "_startupSessionLedger?.MarkCleanExit();"));
        string elevation = File.ReadAllText(TestPaths.FromRepository("src/DeskCue/App.Elevation.cs"));
        Assert.Contains("await ShutdownForRestartAsync();", elevation, StringComparison.Ordinal);
        Assert.DoesNotContain("Environment.Exit(", elevation, StringComparison.Ordinal);
    }

    [Fact]
    public void FatalStartupClosesTheBreadcrumbThroughTheStaticPath()
    {
        string startup = File.ReadAllText(TestPaths.FromRepository(AppStartupSource));

        Assert.Contains(
            "Current?._startupSessionLedger?.MarkCleanExit();",
            startup,
            StringComparison.Ordinal);
    }

    [Fact]
    public void StormGatesCoverOrganizationRecoveryAndWatcherStart()
    {
        string app = File.ReadAllText(TestPaths.FromRepository(AppSource));

        // The recovery skip and the deferred watcher start are the two
        // file-mutating startup surfaces the guard suppresses.
        Assert.Contains(
            "Storm guard: deferring desktop-organization recovery",
            app,
            StringComparison.Ordinal);
        Assert.Contains(
            "Storm guard: desktop auto-organization watcher start deferred",
            app,
            StringComparison.Ordinal);
        Assert.Contains(
            "SuppressFileMutatingStartup",
            app,
            StringComparison.Ordinal);
    }

    [Fact]
    public void WatcherIgnoresSettingsTogglesBeforeStart()
    {
        string watcher = File.ReadAllText(TestPaths.FromRepository(WatcherSource));

        // Without this guard a settings save during the deferred window
        // re-enables the FileSystemWatcher and bypasses the storm guard.
        Assert.Contains(
            "Settings toggles must not bypass the deferred start",
            watcher,
            StringComparison.Ordinal);
    }

    [Fact]
    public void DiagnosticSnapshotCarriesTheStartupLedgerSummary()
    {
        string snapshot = File.ReadAllText(TestPaths.FromRepository(SnapshotSource));

        Assert.Contains("StartupLedger: startupLedger", snapshot, StringComparison.Ordinal);
    }

    private static int Count(string source, string value) =>
        source.Split(value, StringSplitOptions.None).Length - 1;
}
