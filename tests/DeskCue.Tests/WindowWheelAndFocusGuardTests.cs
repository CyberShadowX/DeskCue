using System.Text.Json;
using DeskCue.Helpers;
using DeskCue.Models;
using DeskCue.Platform;
using DeskCue.Services;
using DeskCue.Views;

namespace DeskCue.Tests;

public sealed class WindowWheelAndFocusGuardTests
{
    [Fact]
    public void WheelForwardGate_ForwardsHostWheels_AndSuppressesBubbledIslandWheels()
    {
        var gate = new WheelForwardGate();

        // Direct host wheels while not inside an island dispatch are always forwarded.
        Assert.True(gate.ShouldForwardHostWheelToIsland(hasSubclassedIsland: true));
        Assert.False(gate.ShouldForwardHostWheelToIsland(hasSubclassedIsland: false));

        // Direct or PopupRoot wheel on InputSiteWindowClass enters the nesting guard;
        // synchronous DefWindowProc bubble-back to the host must NOT re-forward.
        gate.EnterIslandWheel();
        Assert.True(gate.IsInsideIslandWheel);
        Assert.False(gate.ShouldForwardHostWheelToIsland(hasSubclassedIsland: true));

        // Nested bubble/re-entry remains suppressed until all island frames unwind.
        gate.EnterIslandWheel();
        gate.ExitIslandWheel();
        Assert.False(gate.ShouldForwardHostWheelToIsland(hasSubclassedIsland: true));

        gate.ExitIslandWheel();
        Assert.False(gate.IsInsideIslandWheel);
        Assert.True(gate.ShouldForwardHostWheelToIsland(hasSubclassedIsland: true));
    }

    [Theory]
    [InlineData(36.0, 1.5, 54)]
    [InlineData(32.0, 1.0, 32)]
    [InlineData(0.0, 1.5, 60)]
    [InlineData(double.NaN, 1.25, 50)]
    [InlineData(38.0, 0.0, 38)]
    public void ResolveExpandedGroupWheelTitleHeightPixels_UsesMeasuredTitleHeightInsteadOfBroad72Dip(
        double actualTitleBarHeightDip,
        double dpiScale,
        int expectedPixels)
    {
        int actualPixels = WidgetWindowBase.ResolveExpandedGroupWheelTitleHeightPixels(
            actualTitleBarHeightDip,
            dpiScale);

        Assert.Equal(expectedPixels, actualPixels);
    }

    [Fact]
    public void AllScrollableHostWindows_AttachWindowWheelAndFocusGuard()
    {
        string[] hostWindowSources =
        [
            "src/DeskCue/Views/WidgetWindowBase.Bounds.cs",
            "src/DeskCue/Views/SearchPopupWindow.xaml.cs",
            "src/DeskCue/Views/SettingsWindow.xaml.cs",
            "src/DeskCue/Views/CustomWidgetStudioWindow.xaml.cs",
            "src/DeskCue/Views/ClipboardQuickPasteWindow.xaml.cs",
            "src/DeskCue/Views/StackPopoverHostWindow.cs",
            "src/DeskCue/Views/QuickCapturePopoutWindow.xaml.cs",
            "src/DeskCue/Views/DesktopOrganizationWindow.xaml.cs",
            "src/DeskCue/Views/ReleaseNotesWindow.xaml.cs",
            "src/DeskCue/Views/OnboardingWindow.xaml.cs",
            "src/DeskCue/Views/WidgetEditorPopoverWindow.cs",
            "src/DeskCue/Views/ElevationNoticeWindow.xaml.cs",
            "src/DeskCue/Views/AgentCommitApprovalWindow.xaml.cs",
            "src/DeskCue/Views/FolderMappingConflictWindow.xaml.cs",
            "src/DeskCue/Views/RecoveryOfferWindow.xaml.cs"
        ];

        foreach (string relativePath in hostWindowSources)
        {
            string source = File.ReadAllText(TestPaths.FromRepository(relativePath));
            Assert.Contains("WindowWheelAndFocusGuard.Attach(", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void MouseInputDiagnostic_QueriesLiveParametersAndRoundTripsThroughSourceGeneratedJson()
    {
        var (hoverEnabled, routingRaw, wheelLines, wheelChars) =
            Win32Helper.QuerySystemMouseWheelParameters();

        Assert.NotNull(hoverEnabled);
        Assert.NotNull(wheelLines);
        Assert.NotNull(wheelChars);

        var snapshot = new DeskCueDiagnosticSnapshot(
            SchemaVersion: 10,
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            AppVersion: "1.6.2",
            DistributionChannel: "Direct",
            IsPackaged: false,
            OperatingSystem: "Microsoft Windows 10.0.19044",
            ProcessArchitecture: "X64",
            UiCulture: "zh-CN",
            Hotkeys: new DeskCueHotkeyDiagnostic(
                true, true, 0, 118, 0, 0, 0, false, 0, 0, 0, 0, 0, false,
                true, true, 1, 68),
            Settings: new DeskCueSettingsDiagnostic(SettingsLoadRecoveryState.Primary, false, null, null),
            RecoveryOffer: new DeskCueRecoveryOfferDiagnostic(false, null, null, null, 0, "NotOffered"),
            ShortcutNative: new DeskCueShortcutNativeDiagnostic("Rust", "deskcue_native.dll", true, "X64", null, true, "Loaded", 2, 511),
            RuntimeHealth: null,
            WidgetManager: DeskCueWidgetManagerDiagnostic.Empty,
            Displays: [],
            MouseInput: new DeskCueMouseInputDiagnostic(
                HoverInactiveWindowScrollEnabled: false,
                MouseWheelRoutingRaw: routingRaw ?? 0,
                WheelScrollLines: 3,
                WheelScrollChars: 3,
                IsProcessElevated: true,
                IsExplorerElevated: true,
                IsUacEnabled: true));

        string json = JsonSerializer.Serialize(snapshot, DiagnosticsJsonContext.Default.DiagnosticSnapshot);
        Assert.Contains("\"mouseInput\":", json, StringComparison.Ordinal);
        Assert.Contains("\"hoverInactiveWindowScrollEnabled\": false", json, StringComparison.Ordinal);

        DeskCueDiagnosticSnapshot? roundTripped = JsonSerializer.Deserialize(
            json,
            DiagnosticsJsonContext.Default.DiagnosticSnapshot);
        Assert.NotNull(roundTripped?.MouseInput);
        Assert.Equal(false, roundTripped.MouseInput.HoverInactiveWindowScrollEnabled);
        Assert.Equal(3, roundTripped.MouseInput.WheelScrollLines);
        Assert.True(roundTripped.MouseInput.IsProcessElevated);
    }

    [Fact]
    public void AllLocales_DefineMouseWheelUipiHint()
    {
        string stringsDir = TestPaths.FromRepository("src/DeskCue/Strings");
        string[] localeFiles = Directory.GetFiles(stringsDir, "*.json");
        Assert.NotEmpty(localeFiles);

        foreach (string file in localeFiles)
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(file));
            Assert.True(
                doc.RootElement.TryGetProperty("Settings.DragDropPermission.MouseWheelUipiHint", out JsonElement val) &&
                !string.IsNullOrWhiteSpace(val.GetString()),
                $"Missing or empty Settings.DragDropPermission.MouseWheelUipiHint in {Path.GetFileName(file)}");
        }
    }
}
