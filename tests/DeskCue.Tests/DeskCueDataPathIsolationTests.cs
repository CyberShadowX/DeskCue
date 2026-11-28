using DeskCue.Services;

namespace DeskCue.Tests;

public sealed class DeskCueDataPathIsolationTests
{
    [Fact]
    public async Task TestHostCurrent_IsIsolatedBeforeAnyApplicationPathsAreCaptured()
    {
        var paths = DeskCueDataPathService.Current;
        Assert.True(paths.IsDevelopmentRoot);
        Assert.Equal(TestEnvironment.ApplicationRoot, paths.RootPath);
        Assert.StartsWith(paths.RootPath, paths.DataDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(paths.RootPath, paths.UpdatesDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(paths.RootPath, paths.LogFilePath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal($"{paths.RootPath}-Recovery", paths.RecoveryDirectory);
        string probe = Path.Combine(paths.DataDirectory, "test-host-isolation-probe.txt");
        Directory.CreateDirectory(paths.DataDirectory);
        File.WriteAllText(probe, "isolated");
        Assert.Equal("isolated", File.ReadAllText(probe));
        File.Delete(probe);

        string marker = $"test-host-log-{Guid.NewGuid():N}";
        App.Log(marker);
        bool found = false;
        for (int attempt = 0; attempt < 100 && !found; attempt++)
        {
            try
            {
                if (File.Exists(paths.LogFilePath))
                {
                    // Poll without denying the logger's concurrent append or
                    // rotation. File.ReadAllText's sharing mode can cause the
                    // logger to drop the very batch this assertion awaits.
                    using var stream = new FileStream(paths.LogFilePath,
                        FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    found = reader.ReadToEnd().Contains(marker, StringComparison.Ordinal);
                }
            }
            catch (IOException) { }
            if (!found) await Task.Delay(50);
        }
        Assert.True(found, "App.Log must write to the isolated test root.");
    }

    [Fact]
    public void TestHostRoot_CannotBeReplacedAfterInitialization()
    {
        var before = DeskCueDataPathService.Current;
        Assert.Throws<InvalidOperationException>(() => DeskCueDataPathService.InitializeForTests(
            TestEnvironment.ApplicationRoot + "-replacement"));
        Assert.Same(before, DeskCueDataPathService.Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProductionRoots_PreserveChannelPathsAndCannotBeUsedForTestStorage(bool store)
    {
        string sandbox = Path.Combine(TestEnvironment.ApplicationRoot, "channel-paths", Guid.NewGuid().ToString("N"));
        string localAppData = Path.Combine(sandbox, "LocalAppData");
        string profile = Path.Combine(sandbox, "UserProfile");
        var service = new DeskCueDataPathService(rootPath: null, isMicrosoftStore: store,
            localAppDataPath: localAppData, userProfilePath: profile, deferStoreMigration: true);

        Assert.Equal(store ? Path.Combine(profile, "DeskCue", ".appdata") : Path.Combine(localAppData, "DeskCue"),
            service.RootPath);
        Assert.False(service.IsDevelopmentRoot);
        Assert.Equal("DeskCue_Activate_Event_0F10D29D", service.ActivationEventName);
        Assert.Equal("DeskCue_SingleInstance_Mutex_0F10D29D", service.SingleInstanceMutexName);
        Assert.Equal(store ? Path.Combine(profile, "DeskCue", ".appdata-recovery") : Path.Combine(localAppData, "DeskCue-Recovery"),
            service.RecoveryDirectory);
        var before = DeskCueDataPathService.Current;
        Assert.Throws<ArgumentException>(() => DeskCueDataPathService.SetTestPaths(service));
        Assert.Same(before, DeskCueDataPathService.Current);
        Assert.False(Directory.Exists(sandbox));
    }

    [Fact]
    public void DevelopmentRoot_IsolatesDataRecoveryAndInstanceNames()
    {
        string firstRoot = Path.Combine(Path.GetTempPath(), "DeskCue-Dev-QuickCapture139");
        string secondRoot = Path.Combine(Path.GetTempPath(), "DeskCue-Dev-Todo139");
        var first = new DeskCueDataPathService(firstRoot);
        var same = new DeskCueDataPathService(firstRoot.ToLowerInvariant());
        var second = new DeskCueDataPathService(secondRoot);

        Assert.True(first.IsDevelopmentRoot);
        Assert.Equal($"{first.RootPath}-Recovery", first.RecoveryDirectory);
        Assert.StartsWith(first.RootPath, first.DataDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(first.SingleInstanceMutexName, same.SingleInstanceMutexName);
        Assert.NotEqual(first.SingleInstanceMutexName, second.SingleInstanceMutexName);
        Assert.NotEqual("DeskCue_SingleInstance_Mutex_0F10D29D", first.SingleInstanceMutexName);
    }

    [Fact]
    public void DebugEnvironmentVariable_IsPartOfTheStartupContract()
    {
        string source = File.ReadAllText(TestPaths.FromRepository(
            "src/DeskCue/Services/DeskCueDataPathService.cs"));

        Assert.Contains("DESKCUE_DEV_DATA_ROOT", source, StringComparison.Ordinal);
        Assert.Contains("#if DEBUG", source, StringComparison.Ordinal);
        Assert.Contains("ResolveConfiguredRoot", source, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("src/DeskCue/Services/SettingsService.cs")]
    [InlineData("src/DeskCue/Services/QuickCaptureStore.cs")]
    [InlineData("src/DeskCue/Services/TodoWidgetStore.cs")]
    [InlineData("src/DeskCue/Services/SearchHistoryService.cs")]
    [InlineData("src/DeskCue/Services/LegacySearchIndexCleanupService.cs")]
    [InlineData("src/DeskCue/Services/DesktopOrganizationRecoveryStore.cs")]
    public void AppOwnedStorage_UsesSharedDataRoot(string relativePath)
    {
        string source = File.ReadAllText(TestPaths.FromRepository(relativePath));

        Assert.Contains("DeskCueDataPathService.Current", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Environment.SpecialFolder.LocalApplicationData", source, StringComparison.Ordinal);
    }

    [Fact]
    public void DebugLauncher_DefaultsToAWorktreeScopedDataRoot()
    {
        string source = File.ReadAllText(TestPaths.FromRepository("scripts/start-debug.ps1"));

        Assert.Contains("DeskCue-Dev", source, StringComparison.Ordinal);
        Assert.Contains("DESKCUE_DEV_DATA_ROOT", source, StringComparison.Ordinal);
        Assert.Contains("UseProductionData", source, StringComparison.Ordinal);
        Assert.Contains("ExecutablePath.StartsWith($repoRootPath", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TestHosts_NeverConstructTheProductionPathOrganizerService()
    {
        // The public OrganizerService ctor hardcodes the production
        // suppression ledger and recovery journal; a test using it silently
        // reads and rewrites the real data directory and races the running
        // app. History: unisolated tests once grew the ledger to 8.4 MB and
        // left 27 quarantined corrupt backups. Every test must go through
        // TestOrganizerServices (or the internal ctor with injected paths).
        string testsRoot = TestPaths.FromRepository("tests/DeskCue.Tests");
        // Assembled from fragments so this test's own source does not carry
        // the literal it bans.
        string bannedConstruction = "new " + "OrganizerService(";
        foreach (string file in Directory.EnumerateFiles(
                     testsRoot,
                     "*.cs",
                     SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") ||
                Path.GetFileName(file) is "TestOrganizerServices.cs")
            {
                continue;
            }

            string source = File.ReadAllText(file);
            Assert.False(
                source.Contains(bannedConstruction, StringComparison.Ordinal),
                $"{file} constructs OrganizerService directly; use " +
                "TestOrganizerServices.Create so the suppression ledger and " +
                "recovery journal stay off the real data directory.");
        }
    }

    [Fact]
    public void TestHost_IsolatesSharedDataRootOffProductionProfile()
    {
        DeskCueDataPathService current = DeskCueDataPathService.Current;
        string directRoot = Path.GetFullPath(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskCue"));
        string storeRoot = Path.GetFullPath(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "DeskCue", ".appdata"));
        string fixtureDirectory = Path.GetFullPath(TestPaths.FromRepository(".artifacts/test-data"));
        string actualRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(current.RootPath));

        Assert.True(current.IsDevelopmentRoot);
        Assert.StartsWith(fixtureDirectory + Path.DirectorySeparatorChar, actualRoot, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(TestEnvironment.ApplicationRoot, actualRoot, StringComparer.OrdinalIgnoreCase);
        Assert.NotEqual(directRoot, actualRoot, StringComparer.OrdinalIgnoreCase);
        Assert.NotEqual(storeRoot, actualRoot, StringComparer.OrdinalIgnoreCase);
    }
}
