using DeskCue;
using DeskCue.Models;
using DeskCue.Platform;
using DeskCue.Services;
using DeskCue.Views;
using Microsoft.UI.Xaml.Controls.Primitives;
using DrawingPoint = System.Drawing.Point;

namespace DeskCue.Tests;

/// <summary>
/// Pins the pure Win32 tray icon &amp; native popup menu host contracts that
/// replaced H.NotifyIcon.WinUI and its two permanent hidden XAML windows.
/// </summary>
public sealed class TrayContextMenuResilienceTests
{
    [Fact]
    public void Presentation_ObservedShellCloak_ClosesBeforeSwitchingAndShowsNativeOnce()
    {
        var policy = new TrayContextMenuPresentationPolicy(static () => true);
        var calls = new List<string>();
        long attempt = policy.BeginAttempt();
        bool nativeMode = false;
        int commands = 0;

        void CloseFluentMenu()
        {
            Assert.False(nativeMode);
            calls.Add("close");
        }
        void SwitchToNative()
        {
            nativeMode = true;
            calls.Add("switch");
        }
        void ShowNative()
        {
            Assert.True(nativeMode);
            calls.Add("native");
            commands++;
        }

        Assert.True(policy.TryComplete(attempt, TrayContextMenuPresentation.Cloaked,
            () => calls.Add("success"), CloseFluentMenu, SwitchToNative, ShowNative));
        Assert.False(policy.TryComplete(attempt, TrayContextMenuPresentation.Cloaked,
            () => calls.Add("success"), CloseFluentMenu, SwitchToNative, ShowNative));

        Assert.Equal(new[] { "close", "switch", "native" }, calls);
        Assert.Equal(1, commands);
    }

    [Fact]
    public void Presentation_HealthyHost_PreservesFluentMenuAndRecordsSuccess()
    {
        var policy = new TrayContextMenuPresentationPolicy(static () => true);
        long attempt = policy.BeginAttempt();
        int successes = 0;
        Assert.True(policy.TryComplete(attempt, TrayContextMenuPresentation.Visible,
            () => successes++, Unexpected, Unexpected, Unexpected));
        Assert.Equal(1, successes);
    }

    [Fact]
    public void Presentation_UnavailableEvidence_DoesNotFallBackOrRecordSuccess()
    {
        var policy = new TrayContextMenuPresentationPolicy(static () => true);
        long attempt = policy.BeginAttempt();
        Assert.False(policy.TryComplete(attempt, TrayContextMenuPresentation.Unknown,
            Unexpected, Unexpected, Unexpected, Unexpected));
        Assert.True(policy.IsCurrent(attempt));
        Assert.True(policy.TryComplete(attempt, TrayContextMenuPresentation.Visible,
            () => { }, Unexpected, Unexpected, Unexpected));
    }

    [Fact]
    public void Presentation_DismissedOrSupersededAttempt_CannotOpenALateNativeMenu()
    {
        var policy = new TrayContextMenuPresentationPolicy(static () => true);
        long first = policy.BeginAttempt();
        long second = policy.BeginAttempt();
        Assert.False(policy.TryComplete(first, TrayContextMenuPresentation.Cloaked,
            Unexpected, Unexpected, Unexpected, Unexpected));
        policy.Cancel(second);
        Assert.False(policy.TryComplete(second, TrayContextMenuPresentation.Cloaked,
            Unexpected, Unexpected, Unexpected, Unexpected));
    }

    private static void Unexpected() => Assert.Fail("Unexpected presentation action.");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Presentation_ShutdownBeforeDeferredProbe_PreventsAllPresentationActions(bool cloaked)
    {
        bool shuttingDown = false;
        var policy = new TrayContextMenuPresentationPolicy(() => !shuttingDown);
        long attempt = policy.BeginAttempt();
        Assert.True(policy.IsCurrent(attempt));

        shuttingDown = true;

        Assert.False(policy.IsCurrent(attempt));
        Assert.False(policy.TryComplete(attempt,
            cloaked ? TrayContextMenuPresentation.Cloaked : TrayContextMenuPresentation.Visible,
            Unexpected, Unexpected, Unexpected, Unexpected));
    }

    [Fact]
    public void Presentation_ShutdownBetweenUnknownProbes_PreventsTheNextProbe()
    {
        bool shuttingDown = false;
        var policy = new TrayContextMenuPresentationPolicy(() => !shuttingDown);
        long attempt = policy.BeginAttempt();
        Assert.False(policy.TryComplete(attempt, TrayContextMenuPresentation.Unknown,
            Unexpected, Unexpected, Unexpected, Unexpected));

        shuttingDown = true;

        Assert.False(policy.IsCurrent(attempt));
        Assert.False(policy.TryComplete(attempt, TrayContextMenuPresentation.Cloaked,
            Unexpected, Unexpected, Unexpected, Unexpected));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Presentation_ShutdownDuringFallback_PreventsRemainingSteps(bool shutdownOnClose)
    {
        bool shuttingDown = false;
        var policy = new TrayContextMenuPresentationPolicy(() => !shuttingDown);
        var calls = new List<string>();
        long attempt = policy.BeginAttempt();

        Assert.True(policy.TryComplete(attempt, TrayContextMenuPresentation.Cloaked,
            Unexpected,
            () => { calls.Add("close"); if (shutdownOnClose) shuttingDown = true; },
            () => { calls.Add("switch"); shuttingDown = true; },
            () => calls.Add("native")));

        Assert.Equal(shutdownOnClose ? new[] { "close" } : new[] { "close", "switch" }, calls);
        Assert.False(policy.TryComplete(attempt, TrayContextMenuPresentation.Cloaked,
            Unexpected, Unexpected, Unexpected, Unexpected));
    }

    [Fact]
    public void ReplacementTrayAtTop_OpensDownEvenWhenExplorerReportsBottom()
    {
        var monitor = new Win32Helper.RECT { Left = 0, Top = 0, Right = 2560, Bottom = 1440 };
        var placement = App.ResolveFallbackTrayMenuPlacement(new DrawingPoint(1158, 12), false,
            (monitor, monitor), App.TaskbarEdge.Bottom, shellIconRectRejected: true);

        Assert.Equal(TrayMenuVerticalAlignment.Top, placement.VerticalAlignment);
        Assert.Equal(new DrawingPoint(1158, 12), placement.Anchor);
    }

    [Fact]
    public void DeterministicIconGuid_IsCaseInsensitivePerExecutableAndDistinctAcrossPaths()
    {
        Guid installedLower = NativeTrayIconHost.ComputeDeterministicIconGuid(
            @"c:\program files\deskcue\deskcue.exe");
        Guid installedUpper = NativeTrayIconHost.ComputeDeterministicIconGuid(
            @"C:\Program Files\DeskCue\DeskCue.exe");
        Guid debugRepo = NativeTrayIconHost.ComputeDeterministicIconGuid(
            @"D:\project\wingezi\src\DeskCue\bin\Debug\net10.0-windows10.0.22621.0\DeskCue.exe");

        Assert.NotEqual(Guid.Empty, installedLower);
        Assert.Equal(installedLower, installedUpper);
        Assert.NotEqual(installedLower, debugRepo);
    }

    [Fact]
    public void MenuGlyphBitmapRenderer_ProducesValidBitmapAcrossThemesAndStates()
    {
        IntPtr darkEnabled = NativeTrayIconHost.CreateMenuGlyphBitmapForTesting(
            '\uE713',
            dpi: 120,
            isDarkTheme: true,
            isEnabled: true);
        IntPtr lightDisabled = NativeTrayIconHost.CreateMenuGlyphBitmapForTesting(
            '\uE74C',
            dpi: 96,
            isDarkTheme: false,
            isEnabled: false);

        try
        {
            Assert.NotEqual(IntPtr.Zero, darkEnabled);
            Assert.NotEqual(IntPtr.Zero, lightDisabled);
        }
        finally
        {
            NativeTrayIconHost.DeleteBitmapForTesting(darkEnabled);
            NativeTrayIconHost.DeleteBitmapForTesting(lightDisabled);
        }
    }

    [Fact]
    public void BuildTrayMenuEntriesCore_IncludesAllFixedActionsWidgetDescriptorsAndConditionalUpdate()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"deskcue-tray-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var settingsService = new SettingsService(Path.Combine(tempDir, "settings.json"));
            var localization = new LocalizationService(settingsService);
            var expectedCreateKinds = new WidgetContentFactory(localization)
                .GetCreateEntryDescriptors()
                .Select(descriptor => descriptor.WidgetKind)
                .ToArray();

            WidgetKind? invokedKind = null;
            IReadOnlyList<NativeTrayMenuEntry> withoutUpdate = App.BuildTrayMenuEntriesCore(
                localization,
                canCreateWidget: true,
                hasUpdateAvailable: false,
                availableUpdateVersion: null,
                () => Task.CompletedTask,
                kind =>
                {
                    invokedKind = kind;
                    return Task.CompletedTask;
                },
                () => Task.CompletedTask,
                () => Task.CompletedTask,
                () => Task.CompletedTask,
                () => Task.CompletedTask,
                () => Task.CompletedTask,
                () => Task.CompletedTask);

            IReadOnlyList<NativeTrayMenuEntry> withUpdate = App.BuildTrayMenuEntriesCore(
                localization,
                canCreateWidget: false,
                hasUpdateAvailable: true,
                availableUpdateVersion: "2.0.0",
                () => Task.CompletedTask,
                _ => Task.CompletedTask,
                () => Task.CompletedTask,
                () => Task.CompletedTask,
                () => Task.CompletedTask,
                () => Task.CompletedTask,
                () => Task.CompletedTask,
                () => Task.CompletedTask);

            Assert.Contains(expectedCreateKinds, kind => kind == WidgetKind.File);
            Assert.Equal(withUpdate.Count - 1, withoutUpdate.Count);

            var nonSeparatorItems = withoutUpdate.Where(entry => !entry.IsSeparator).ToList();
            Assert.Equal(6 + expectedCreateKinds.Length, nonSeparatorItems.Count);

            NativeTrayMenuEntry fileCreateEntry = nonSeparatorItems.First(
                entry => entry.CommandId >= 100 && entry.Text == localization.T("Common.NewWidget"));
            fileCreateEntry.Action!().GetAwaiter().GetResult();
            Assert.Equal(WidgetKind.File, invokedKind);

            // When WidgetManager is unavailable, widget-mutating items disable cleanly
            // while Settings and Exit remain clickable.
            var disabledItems = withUpdate.Where(entry => !entry.IsSeparator && !entry.IsEnabled).ToList();
            Assert.Equal(2 + expectedCreateKinds.Length, disabledItems.Count);
            Assert.Contains(withUpdate, entry => !entry.IsSeparator && entry.Text.Contains("2.0.0", StringComparison.Ordinal));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task BuildTrayMenuEntriesCore_IncludesGlobalSearchBelowOrganizeDesktopAndInvokesCallback()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"deskcue-tray-search-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var settingsService = new SettingsService(Path.Combine(tempDir, "settings.json"));
            var localization = new LocalizationService(settingsService);
            bool searchInvoked = false;

            IReadOnlyList<NativeTrayMenuEntry> entries = App.BuildTrayMenuEntriesCore(
                localization,
                canCreateWidget: false,
                hasUpdateAvailable: false,
                availableUpdateVersion: null,
                () => Task.CompletedTask,
                _ => Task.CompletedTask,
                () => Task.CompletedTask,
                () => Task.CompletedTask,
                () => Task.CompletedTask,
                () => Task.CompletedTask,
                () => Task.CompletedTask,
                () => Task.CompletedTask,
                onOpenGlobalSearch: () =>
                {
                    searchInvoked = true;
                    return Task.CompletedTask;
                });

            Assert.True(entries.Count >= 3);
            Assert.Equal(localization.T("Tray.OrganizeDesktop"), entries[0].Text);
            Assert.Equal(localization.T("Tray.GlobalSearch"), entries[1].Text);
            Assert.Equal("\uE721", entries[1].Glyph);
            Assert.True(entries[1].IsEnabled);
            Assert.True(entries[2].IsSeparator);

            await entries[1].Action!();
            Assert.True(searchInvoked);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void RunTraySettingsActionAsync_HasNoSecondWindowSettleDelay()
    {
        string tray = Read("src/DeskCue/App.Tray.cs");
        string settings = Slice(
            tray,
            "private async Task RunTraySettingsActionAsync",
            "internal async Task CreateFolderWidgetFromPickerAsync");

        Assert.Contains("BeginWidgetInteraction(\"tray-settings-opening\")", settings, StringComparison.Ordinal);
        Assert.Contains("EndWidgetInteraction(\"tray-settings-opened\")", settings, StringComparison.Ordinal);
        Assert.DoesNotContain("Task.Delay(300)", settings, StringComparison.Ordinal);
        Assert.DoesNotContain("SecondWindowContextMenuOpened", tray, StringComparison.Ordinal);
    }

    [Fact]
    public void TrayContextMenuWindow_ComputeAnchorPlacement_AlignsToTaskbarEdgesAndMapsFlyoutPlacement()
    {
        var workArea = new Win32Helper.RECT
        {
            Left = 0,
            Top = 0,
            Right = 1920,
            Bottom = 1032,
        };

        // Bottom taskbar centered above tray icon, clamped inside right screen edge margin (6 * 1.5 = 9px).
        var bottomRightCorner = TrayContextMenuWindow.ComputeAnchorPlacement(
            new DrawingPoint(1918, 1031),
            TrayMenuHorizontalAlignment.Center,
            TrayMenuVerticalAlignment.Bottom,
            dpiScale: 1.5,
            workArea);
        Assert.Equal(1920 - 9, bottomRightCorner.AnchorPoint.X);
        Assert.Equal(1031 - 9, bottomRightCorner.AnchorPoint.Y);
        Assert.Equal(FlyoutPlacementMode.Top, bottomRightCorner.PlacementMode);

        // Top taskbar drops downward with scaled gap.
        var topCentered = TrayContextMenuWindow.ComputeAnchorPlacement(
            new DrawingPoint(960, 48),
            TrayMenuHorizontalAlignment.Center,
            TrayMenuVerticalAlignment.Top,
            dpiScale: 1.0,
            new Win32Helper.RECT { Left = 0, Top = 48, Right = 1920, Bottom = 1080 });
        Assert.Equal(960, topCentered.AnchorPoint.X);
        Assert.Equal(48 + 6, topCentered.AnchorPoint.Y);
        Assert.Equal(FlyoutPlacementMode.Bottom, topCentered.PlacementMode);

        // Docked right & left taskbars open inward horizontally.
        var rightDocked = TrayContextMenuWindow.ComputeAnchorPlacement(
            new DrawingPoint(1859, 540),
            TrayMenuHorizontalAlignment.Right,
            TrayMenuVerticalAlignment.Center,
            dpiScale: 1.0,
            new Win32Helper.RECT { Left = 0, Top = 0, Right = 1860, Bottom = 1080 });
        Assert.Equal(1859 - 6, rightDocked.AnchorPoint.X);
        Assert.Equal(540, rightDocked.AnchorPoint.Y);
        Assert.Equal(FlyoutPlacementMode.Left, rightDocked.PlacementMode);

        var leftDocked = TrayContextMenuWindow.ComputeAnchorPlacement(
            new DrawingPoint(60, 540),
            TrayMenuHorizontalAlignment.Left,
            TrayMenuVerticalAlignment.Center,
            dpiScale: 1.0,
            new Win32Helper.RECT { Left = 60, Top = 0, Right = 1920, Bottom = 1080 });
        Assert.Equal(60 + 6, leftDocked.AnchorPoint.X);
        Assert.Equal(540, leftDocked.AnchorPoint.Y);
        Assert.Equal(FlyoutPlacementMode.Right, leftDocked.PlacementMode);

        // Cursor/RTL fallbacks preserve horizontal edge alignment.
        var rtlFallback = TrayContextMenuWindow.ComputeAnchorPlacement(
            new DrawingPoint(400, 1000),
            TrayMenuHorizontalAlignment.Right,
            TrayMenuVerticalAlignment.Bottom,
            dpiScale: 1.0,
            workArea);
        Assert.Equal(FlyoutPlacementMode.TopEdgeAlignedRight, rtlFallback.PlacementMode);
    }

    [Fact]
    public void WarmShadowlessAnchorTrayMenu_KeepsColdBootWin32OnlyAndHostsNativeMenuFlyout()
    {
        string tray = Read("src/DeskCue/App.Tray.cs");
        string createTray = Slice(
            tray,
            "private void CreateTrayIcon()",
            "private void OnTrayLeftClickRequested()");
        string menuWindow = Read("src/DeskCue/Views/TrayContextMenuWindow.cs");
        string closeMenu = Slice(
            menuWindow,
            "private void CloseMenu(",
            "private void ShutdownCore()");
        string shutdownCore = Slice(
            menuWindow,
            "private void ShutdownCore()",
            "\n}");

        // Cold-boot CreateTrayIcon stays 100% pure Win32 with zero XAML Window allocations.
        Assert.DoesNotContain("TrayContextMenuWindow", createTray, StringComparison.Ordinal);
        Assert.DoesNotContain("new Window", createTray, StringComparison.Ordinal);

        // Tray menu uses a prewarmed shadowless 1x1 anchor window + real MenuFlyout
        // (inheriting App.xaml's DesktopAcrylicBackdrop), parks on dismiss, and tears down on shutdown.
        Assert.Contains("TrayContextMenuWindow.TryShow(", tray, StringComparison.Ordinal);
        Assert.Contains("TrayContextMenuWindow.WarmUpIfNeeded(", tray, StringComparison.Ordinal);
        Assert.Contains("TrayContextMenuWindow.Shutdown();", tray, StringComparison.Ordinal);
        Assert.Contains("new MenuFlyout", menuWindow, StringComparison.Ordinal);
        Assert.Contains("ShouldConstrainToRootBounds = false", menuWindow, StringComparison.Ordinal);
        Assert.Contains("Win32Helper.DisableWindowFrameShadow(WindowHandle);", menuWindow, StringComparison.Ordinal);
        Assert.Contains("new SolidTintSystemBackdrop(Color.FromArgb(0, 0, 0, 0))", menuWindow, StringComparison.Ordinal);
        Assert.Contains("FlyoutBridgeBandPromoter.TryBegin()", menuWindow, StringComparison.Ordinal);
        Assert.Contains("ensureLifelineBeforeClose();", menuWindow, StringComparison.Ordinal);
        Assert.Contains("_appWindow.Hide();", closeMenu, StringComparison.Ordinal);
        Assert.DoesNotContain("Close();", closeMenu, StringComparison.Ordinal);
        Assert.Contains("SystemBackdrop = null;", shutdownCore, StringComparison.Ordinal);
        Assert.Contains("Close();", shutdownCore, StringComparison.Ordinal);
    }

    private static string Slice(string source, string startMarker, string endMarker)
    {
        int start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Start marker not found: {startMarker}");
        int end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        Assert.True(end > start, $"End marker not found: {endMarker}");
        return source[start..end];
    }

    private static string Read(string relativePath) =>
        File.ReadAllText(TestPaths.FromRepository(relativePath)).Replace("\r\n", "\n");
}
