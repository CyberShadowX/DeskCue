using DeskCue.Platform;
using DeskCue.Services;

namespace DeskCue.Tests;

public sealed class StartupElevationGateTests
{
    [Fact]
    public void InitialAssessment_IsAwaitedBeforeAnyStartupWidgetConstruction()
    {
        // FileSurfaceContent initializes its empty-state warning only once in
        // its constructor. A late assessment can get the final notice right
        // while every restored/default widget retains the initial Unknown.
        // Inspect the real App integration: invoking that WinUI lifecycle in
        // a headless unit host would create windows and use machine state.
        string source = File.ReadAllText(TestPaths.FromRepository("src/DeskCue/App.xaml.cs"));
        int launchStart = source.IndexOf("protected override async void OnLaunched", StringComparison.Ordinal);
        int launchEnd = source.IndexOf("FailStartup(\"exception during startup\", ex);", launchStart, StringComparison.Ordinal);
        string launch = source[launchStart..launchEnd];
        var awaitedAssessment = System.Text.RegularExpressions.Regex.Match(launch,
            @"await\s+RunOptionalStartupStepAsync\s*\(\s*""elevation-assessment""\s*,\s*RefreshStartupElevationAsync\s*\)");

        Assert.True(awaitedAssessment.Success, "Initial elevation publication must complete before constructing widget consumers.");
        foreach (string consumer in new[] { "WidgetManager = new WidgetManager", "widgetManager.RestoreWidgetsAsync", "EnsureInitialFileWidgetSetupAsync" })
        {
            int consumerPosition = launch.IndexOf(consumer, StringComparison.Ordinal);
            Assert.True(consumerPosition > awaitedAssessment.Index + awaitedAssessment.Length,
                $"{consumer} must not capture startup elevation before the initial assessment completes.");
        }
    }

    [Fact]
    public void EarlyLogonWait_OnlyProbesAndReassessesBeforeTheSingleHandoff()
    {
        string app = File.ReadAllText(TestPaths.FromRepository("src/DeskCue/App.xaml.cs"));
        int wait = app.IndexOf("CanRelaunchThroughDesktop(waitForShell: true", StringComparison.Ordinal);
        Assert.True(wait > 0);
        int refreshed = app.IndexOf("DragDropPermissionService.AssessStartupElevation()", wait, StringComparison.Ordinal);
        int handoff = app.IndexOf("if (TryRelaunchForStartupElevation())", StringComparison.Ordinal);
        Assert.True(wait < refreshed && refreshed < handoff);
        Assert.Contains("_processStartupLaunchDetected && !SkipAutomaticElevationRepair", app[..wait], StringComparison.Ordinal);
        Assert.Contains("!_startupElevationAssessment.ExplorerTokenKnown", app[..wait], StringComparison.Ordinal);
        Assert.DoesNotContain("TryRelaunchAsExplorerUser(", app[wait..handoff], StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownShell_DoesNotBecomeAnAppAboveShellMismatch()
    {
        var assessment = new StartupElevationAssessment(true, null, false, false);

        Assert.NotEqual(ShellIntegrityMismatch.AppAboveShell, assessment.Mismatch);
        Assert.Equal(FullyElevatedSessionAttribution.None, assessment.FullyElevatedAttribution);
    }

    [Fact]
    public void UnknownShell_CannotPromiseAnUnelevatedRelaunch()
    {
        Assert.False(DragDropPermissionService.ComputeCanRelaunchUnelevated(false, null));
        Assert.False(DragDropPermissionService.ComputeNeedsRelaunchDiagnostic(true, false, null));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    public void Relaunch_UnknownOrElevatedShellNeverStartsAReplacement(bool? shellElevated)
    {
        var assessment = new StartupElevationAssessment(true, shellElevated, false, true);
        Assert.False(DragDropPermissionService.TryRelaunchAsExplorerUser(
            assessment, @"F:\fixture\DeskCue.exe", "--startup --await-parent-exit 1234",
            (_, _) => throw new InvalidOperationException("Must not start without a known standard-user shell.")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Relaunch_PreservesStartupAndParentWaitArgumentsAndReturnsTheVerifiedLauncherResult(bool started)
    {
        string? observedExecutable = null;
        string? observedArguments = null;
        var assessment = new StartupElevationAssessment(true, false, false, true);
        bool result = DragDropPermissionService.TryRelaunchAsExplorerUser(
            assessment, @"F:\fixture\DeskCue.exe", "--await-parent-exit 1234 --startup",
            (executable, arguments) => { observedExecutable = executable; observedArguments = arguments; return started; });

        Assert.Equal(started, result);
        Assert.Equal(@"F:\fixture\DeskCue.exe", observedExecutable);
        Assert.Equal("--await-parent-exit 1234 --startup", observedArguments);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, null, false)]
    [InlineData(true, false, true)]
    [InlineData(true, null, true)]
    [InlineData(true, true, false)]
    public void OrdinaryLaunchRequiresExplorerWhenLocalWouldElevate(
        bool caller, bool? shell, bool expected) =>
        Assert.Equal(expected, IsolatedShellLaunch.RequiresDesktop(caller, shell));

    [Fact]
    public void TokenElevationProbe_ReadsTheFixedSizeTokenOfThisProcess()
    {
        // CI can run without a desktop. Exercise the same fixed-size
        // TOKEN_ELEVATION query on the current process in that case too.
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        Assert.Equal((bool?)ShellUnelevatedLaunch.IsCurrentProcessElevated(),
            ShellUnelevatedLaunch.ReadProcessElevation(process.Handle, out int error));
        Assert.Equal(0, error);
    }

    [Theory]
    [InlineData(false, false, true)]   // UAC on, Explorer standard: relaunch works
    [InlineData(false, true, false)]   // UAC on but Explorer elevated: parent handover would stay elevated
    [InlineData(true, false, false)]   // UAC off: no reliable standard-user context to promise
    [InlineData(true, true, false)]    // UAC off and Explorer elevated (the typical UAC-off machine)
    public void ComputeCanRelaunchUnelevated_OnlyPromisesARelaunchIntoAStandardUserContext(
        bool isUacDisabled,
        bool isExplorerElevated,
        bool expected)
    {
        Assert.Equal(
            expected,
            DragDropPermissionService.ComputeCanRelaunchUnelevated(isUacDisabled, isExplorerElevated));
    }

    [Fact]
    public void StartupElevationAssessment_UnrelaunchableWhenExplorerIsElevated()
    {
        // Guards against regressing to Diagnose's looser NeedsRelaunch gate
        // (which would offer a restart that lands on an elevated instance
        // again whenever Explorer itself runs elevated).
        bool uacOffWithElevatedExplorer = DragDropPermissionService.ComputeCanRelaunchUnelevated(
            isUacDisabled: true,
            isExplorerElevated: true);
        bool uacOnWithElevatedExplorer = DragDropPermissionService.ComputeCanRelaunchUnelevated(
            isUacDisabled: false,
            isExplorerElevated: true);

        Assert.False(uacOffWithElevatedExplorer);
        Assert.False(uacOnWithElevatedExplorer);
    }

    [Fact]
    public void WaitForProcessExitLimited_ResolvesEntryPointsAndHandlesLiveAndMissingProcesses()
    {
        // Entry-point probe + behavior test: PID 0 / negative PID returns AlreadyExited,
        // and waiting 0ms on the current live process returns TimedOut without throwing.
        Assert.Equal(
            DragDropPermissionNativeMethods.CrossIntegrityProcessWaitOutcome.AlreadyExited,
            DragDropPermissionNativeMethods.WaitForProcessExitLimited(0, 50, out _));

        Assert.Equal(
            DragDropPermissionNativeMethods.CrossIntegrityProcessWaitOutcome.TimedOut,
            DragDropPermissionNativeMethods.WaitForProcessExitLimited(Environment.ProcessId, 0, out int win32Err));
        Assert.Equal(0, win32Err);
    }

    [Fact]
    public void ShortcutRunAsFlag_ClearsInPlaceWhilePreservingTargetArgumentsAndIcon()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"deskcue-lnk-runas-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string lnkPath = Path.Combine(tempDir, "DeskCueCustom.lnk");
            string targetExe = Environment.ProcessPath ?? Path.Combine(Environment.SystemDirectory, "notepad.exe");
            string customIcon = Path.Combine(Environment.SystemDirectory, "shell32.dll");
            Exception? threadError = null;

            var staThread = new Thread(() =>
            {
                try
                {
                    DragDropPermissionService.CreateOrUpdateShortcut(
                        lnkPath,
                        targetExe,
                        "--jump-action open-settings",
                        customIcon);

                    Assert.False(DragDropPermissionService.TryGetShortcutRunAsFlag(lnkPath));

                    Assert.True(DragDropPermissionService.TrySetShortcutRunAsFlag(
                        lnkPath,
                        enableRunAs: true,
                        out bool setModified,
                        out string? setErr), setErr);
                    Assert.True(setModified);
                    Assert.True(DragDropPermissionService.TryGetShortcutRunAsFlag(lnkPath));

                    Assert.True(DragDropPermissionService.TryClearShortcutRunAsFlag(
                        lnkPath,
                        out bool clearModified,
                        out string? clearErr), clearErr);
                    Assert.True(clearModified);
                    Assert.False(DragDropPermissionService.TryGetShortcutRunAsFlag(lnkPath));

                    // Second clear is an idempotent no-op.
                    Assert.True(DragDropPermissionService.TryClearShortcutRunAsFlag(
                        lnkPath,
                        out bool secondModified,
                        out _));
                    Assert.False(secondModified);

                    Assert.True(Helpers.WindowsShellLinkTestOracle.TryReadShortcut(
                        lnkPath,
                        out string preservedTarget,
                        out string preservedArgs));
                    Assert.Equal(Path.GetFullPath(targetExe), Path.GetFullPath(preservedTarget), ignoreCase: true);
                    Assert.Equal("--jump-action open-settings", preservedArgs);
                }
                catch (Exception ex)
                {
                    threadError = ex;
                }
            });
            staThread.SetApartmentState(ApartmentState.STA);
            staThread.Start();
            Assert.True(staThread.Join(TimeSpan.FromSeconds(10)));
            if (threadError is not null)
            {
                throw new AggregateException(threadError);
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void BuildUnelevatedRelaunchArguments_StripsOldAwaitPidQuotesTokensAndPreservesFlags()
    {
        string interactive = DeskCue.App.BuildUnelevatedRelaunchArguments(
            [@"C:\Program Files\DeskCue\DeskCue.exe", "--await-parent-exit", "111", "--jump", "my folder"],
            currentProcessId: 4321,
            includeStartupFlagWhenMissing: false);
        Assert.Equal("--await-parent-exit 4321 --jump \"my folder\"", interactive);

        string startupTask = DeskCue.App.BuildUnelevatedRelaunchArguments(
            [@"C:\Program Files\DeskCue\DeskCue.exe", "--await-parent-exit=999"],
            currentProcessId: 8765,
            includeStartupFlagWhenMissing: true);
        Assert.Equal("--await-parent-exit 8765 --startup", startupTask);

        Assert.True(DeskCue.App.IsAutomatedProbeOrSmokeLaunch(
            [@"C:\DeskCue.exe", "--aot-shortcut-smoke"],
            devDataRootOverride: string.Empty));
        Assert.True(DeskCue.App.IsAutomatedProbeOrSmokeLaunch(
            [@"C:\DeskCue.exe"],
            devDataRootOverride: @"C:\temp\probe"));
        Assert.False(DeskCue.App.IsAutomatedProbeOrSmokeLaunch(
            [@"C:\DeskCue.exe", "--startup"],
            devDataRootOverride: string.Empty));
    }

    [Fact]
    public void AppConstructor_RunsPreMutexElevationSelfHealBeforeSingleInstanceKernelObjects()
    {
        string appSource = File.ReadAllText(TestPaths.FromRepository("src/DeskCue/App.xaml.cs"));
        int ctorStart = appSource.IndexOf("public App()", StringComparison.Ordinal);
        Assert.True(ctorStart >= 0);

        int assessIndex = appSource.IndexOf(
            "_startupElevationAssessment = DragDropPermissionService.AssessStartupElevation();",
            ctorStart,
            StringComparison.Ordinal);
        int eventIndex = appSource.IndexOf(
            "_activationEvent = SingleInstanceAndActivationInterop.CreateOrOpenActivationEvent(",
            ctorStart,
            StringComparison.Ordinal);
        int mutexIndex = appSource.IndexOf(
            "(_singleInstanceMutex, bool createdNew) = SingleInstanceAndActivationInterop.CreateOrOpenSingleInstanceMutex(",
            ctorStart,
            StringComparison.Ordinal);

        Assert.True(assessIndex > ctorStart);
        Assert.True(eventIndex > assessIndex, "Elevation self-heal must execute before creating _activationEvent.");
        Assert.True(mutexIndex > assessIndex, "Elevation self-heal must execute before creating _singleInstanceMutex.");
    }

    [Fact]
    public void AllSecondaryXamlDragSurfaces_GuardAgainstElevatedStartDragCrash()
    {
        string[] guardedFiles =
        [
            "src/DeskCue/Controls/WidgetContents/TodoWidgetContent.xaml.cs",
            "src/DeskCue/Controls/WidgetContents/TodoWidgetContent.DragDrop.cs",
            "src/DeskCue/Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs",
            "src/DeskCue/Controls/WidgetContents/ClipboardWidgetContent.xaml.cs",
            "src/DeskCue/Controls/WidgetGroupTitleSwitcher.xaml.cs",
            "src/DeskCue/Views/SettingsWindow.Navigation.cs",
            "src/DeskCue/Views/SettingsSections/CustomWidgetSettingsSection.xaml.cs"
        ];

        foreach (string relativePath in guardedFiles)
        {
            string source = File.ReadAllText(TestPaths.FromRepository(relativePath));
            Assert.Contains(
                "DragDropPermissionService.IsCurrentProcessElevatedCached()",
                source,
                StringComparison.Ordinal);
        }
    }
}
