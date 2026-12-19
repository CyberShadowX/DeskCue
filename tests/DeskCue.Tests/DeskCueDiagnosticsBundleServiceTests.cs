using System.IO.Compression;
using DeskCue.Models;
using DeskCue.Services;

namespace DeskCue.Tests;

public sealed class DeskCueDiagnosticsBundleServiceTests : IDisposable
{
    private readonly string _temporaryRoot = Path.Combine(
        Path.GetTempPath(),
        "DeskCueDiagnosticsTests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ExportIncludesOnlyBoundedRecoveryEvidenceAndNeverDumpContentsOrNames()
    {
        string dir = Directory.CreateDirectory(Path.Combine(_temporaryRoot, "CrashDumps")).FullName;
        for (int i = 100; i < 107; i++)
            await File.WriteAllTextAsync(Path.Combine(dir, $"DeskCue.exe.{i}.dmp"), "PRIVATE-DATA");
        await File.WriteAllTextAsync(Path.Combine(dir, "DeskCue.exe.customer-name.dmp"), "OTHER");
        await File.WriteAllTextAsync(Path.Combine(dir, "Other.exe.123.dmp"), "OTHER");
        await File.WriteAllTextAsync(Path.Combine(_temporaryRoot, "DeskCue.Crash.log"),
            "pid=105 exit=0xC000027B recovery=started\nstep=Write hr=0x800401D0");
        string logPath = Path.Combine(_temporaryRoot, "DeskCue.log");
        await File.WriteAllTextAsync(logPath, "startup");
        string archivePath = await new DeskCueDiagnosticsBundleService().ExportAsync(_temporaryRoot, CreateSnapshot(), logPath);
        using var archive = ZipFile.OpenRead(archivePath);
        Assert.DoesNotContain(archive.Entries, entry => entry.FullName.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase));
        string metadata = await ReadEntryAsync(archive, "crash-dump-metadata.txt");
        Assert.Equal(5, metadata.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.DoesNotContain("PRIVATE-DATA", metadata);
        Assert.DoesNotContain("customer-name", metadata);
        Assert.DoesNotContain(_temporaryRoot, metadata);
        Assert.DoesNotContain("pid=123", metadata);
        Assert.Contains("0x800401D0", await ReadEntryAsync(archive, "DeskCue.Crash-sanitized.log"));
    }

    [Fact]
    public async Task ExportAsync_CreatesNarrowSanitizedSupportArchive()
    {
        Directory.CreateDirectory(_temporaryRoot);
        string logPath = Path.Combine(_temporaryRoot, "DeskCue.log");
        string userName = Environment.UserName;
        string privatePath = $@"C:\Users\{userName}\Private Folder\secret-file.txt";
        await File.WriteAllTextAsync(
            logPath,
            $"[TrayToggle] path='{privatePath}' user={userName} email=user@example.com SID=S-1-5-21-123-456-789-1001\n" +
            $"[Hotkey] executable={privatePath}\n");
        var service = new DeskCueDiagnosticsBundleService();

        string archivePath = await service.ExportAsync(
            _temporaryRoot,
            CreateSnapshot(),
            logPath);

        Assert.True(File.Exists(archivePath));
        using ZipArchive archive = ZipFile.OpenRead(archivePath);
        string[] entryNames = archive.Entries
            .Select(entry => entry.FullName)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            new[] { "DeskCue-sanitized.log", "README.txt", "diagnostics.json", "windows-events.json" }
                .Order(StringComparer.Ordinal),
            entryNames);

        string log = await ReadEntryAsync(archive, "DeskCue-sanitized.log");
        Assert.DoesNotContain(userName, log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret-file.txt", log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("user@example.com", log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("S-1-5-21", log, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<REDACTED>", log, StringComparison.Ordinal);

        string diagnostics = await ReadEntryAsync(archive, "diagnostics.json");
        Assert.Contains("\"schemaVersion\": 5", diagnostics, StringComparison.Ordinal);
        Assert.Contains("\"loadRecoveryState\": \"Primary\"", diagnostics, StringComparison.Ordinal);
        Assert.Contains("\"shortcutNative\"", diagnostics, StringComparison.Ordinal);
        Assert.Contains("\"moduleName\": \"deskcue_native.dll\"", diagnostics, StringComparison.Ordinal);
        Assert.DoesNotContain(AppContext.BaseDirectory, diagnostics, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"toggleReservedHookThreadId\"", diagnostics, StringComparison.Ordinal);
        Assert.Contains("\"toggleReservedHookInputFailureCount\"", diagnostics, StringComparison.Ordinal);
        Assert.Contains("\"widgetManager\"", diagnostics, StringComparison.Ordinal);
        Assert.Contains("\"fileHosts\"", diagnostics, StringComparison.Ordinal);
        Assert.Contains("\"strategy\": \"Unavailable\"", diagnostics, StringComparison.Ordinal);
        Assert.Contains("\"startupLedger\"", diagnostics, StringComparison.Ordinal);
        Assert.Contains("\"stormGuardActive\": true", diagnostics, StringComparison.Ordinal);
        Assert.Contains("\"assessmentReason\"", diagnostics, StringComparison.Ordinal);
        // The callback-radar section must survive source-generated
        // serialization (the dictionary value type has no other coverage).
        Assert.Contains("\"callbackRadar\"", diagnostics, StringComparison.Ordinal);
        Assert.Contains("\"totalWindowOperationsInCallback\": 1", diagnostics, StringComparison.Ordinal);
        Assert.Contains("\"SetWindowPos\": 1", diagnostics, StringComparison.Ordinal);
        Assert.DoesNotContain("settings.json", diagnostics, StringComparison.OrdinalIgnoreCase);

        // The crash-event report ships on every export — with events, empty,
        // or explicitly unavailable — because "was there a crash at all?" is
        // the first question every loop report raises (feedback #576).
        string crashEvents = await ReadEntryAsync(archive, "windows-events.json");
        Assert.Contains("\"schemaVersion\": 1", crashEvents, StringComparison.Ordinal);
        Assert.Contains("\"status\"", crashEvents, StringComparison.Ordinal);
        Assert.Contains("\"windowStartUtc\"", crashEvents, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExportAsync_IncludesSanitizedUpdaterLogWhenPresent()
    {
        Directory.CreateDirectory(_temporaryRoot);
        string logPath = Path.Combine(_temporaryRoot, "DeskCue.log");
        string updaterLogPath = Path.Combine(_temporaryRoot, "DeskCue.Updater.log");
        string userName = Environment.UserName;
        string privatePath = $@"C:\Users\{userName}\AppData\Local\DeskCue\updates\1.6.0\DeskCue_Setup_1.6.0_x64.exe";
        await File.WriteAllTextAsync(logPath, "[Startup] ready=True\n");
        await File.WriteAllTextAsync(
            updaterLogPath,
            $"2026-11-24 10:00:00.000 +08:00 Starting installer: {privatePath}\n" +
            "2026-11-24 10:00:01.000 +08:00 Installer exited with code 1 (elevationRequired=True, logWritten=False, validateAdminCodeSignatures=True).\n");
        var service = new DeskCueDiagnosticsBundleService();

        string archivePath = await service.ExportAsync(
            _temporaryRoot,
            CreateSnapshot(),
            logPath);

        Assert.True(File.Exists(archivePath));
        using ZipArchive archive = ZipFile.OpenRead(archivePath);
        Assert.Contains(
            archive.Entries,
            entry => string.Equals(entry.FullName, "DeskCue.Updater-sanitized.log", StringComparison.Ordinal));

        string updaterLog = await ReadEntryAsync(archive, "DeskCue.Updater-sanitized.log");
        Assert.DoesNotContain(userName, updaterLog, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DeskCue_Setup_1.6.0_x64.exe", updaterLog, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<PATH>", updaterLog, StringComparison.Ordinal);
        Assert.Contains("validateAdminCodeSignatures=True", updaterLog, StringComparison.Ordinal);
    }

    [Fact]
    public void SanitizeDiagnosticsValue_KeepsImageNameButRedactsDirectories()
    {
        string value = $@"C:\Users\{Environment.UserName}\AppData\Local\DeskCue\DeskCue.exe";

        string sanitized = DeskCueDiagnosticsBundleService.SanitizeDiagnosticsValue(value);

        Assert.DoesNotContain(Environment.UserName, sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AppData", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<PATH>\\DeskCue.exe", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public void SanitizeDiagnosticsValue_RedactsEmailsAndSids()
    {
        string sanitized = DeskCueDiagnosticsBundleService.SanitizeDiagnosticsValue(
            $"user-{Environment.UserName}@example.com S-1-5-21-1-2-3-4");

        Assert.DoesNotContain(Environment.UserName, sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@example.com", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("S-1-5-21-1-2-3-4", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public void SanitizeLog_RemovesUnquotedPathsAndAccountIdentifiers()
    {
        string source = $"open C:\\Users\\{Environment.UserName}\\private.txt " +
                        "contact me@example.com S-1-5-18";

        string sanitized = DeskCueDiagnosticsBundleService.SanitizeLog(source);

        Assert.DoesNotContain("private.txt", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.UserName, sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("me@example.com", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("S-1-5-18", sanitized, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("False", "True")]
    [InlineData("True", "False")]
    public void SanitizeLog_PreservesStartupChecksWhileRedactingActualPaths(
        string pathCheck,
        string executionLimitCheck)
    {
        string source =
            "expectedPath='C:\\Private Folder\\DeskCue.exe' " +
            "actualPath='C:\\Other Private Folder\\DeskCue.exe' " +
            $"checks=taskName=True path={pathCheck} arguments=True " +
            $"executionLimit={executionLimitCheck} restart=True";

        string sanitized = DeskCueDiagnosticsBundleService.SanitizeLog(source);

        Assert.DoesNotContain("Private Folder", sanitized, StringComparison.Ordinal);
        Assert.Contains("expectedPath=<REDACTED>", sanitized, StringComparison.Ordinal);
        Assert.Contains("actualPath=<REDACTED>", sanitized, StringComparison.Ordinal);
        Assert.Contains($"path={pathCheck}", sanitized, StringComparison.Ordinal);
        Assert.Contains($"executionLimit={executionLimitCheck}", sanitized, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("True\\private.txt")]
    [InlineData("'False/private.txt'")]
    public void SanitizeLog_StillRedactsPathsBeginningWithBooleanText(string path)
    {
        string sanitized = DeskCueDiagnosticsBundleService.SanitizeLog($"path={path} ready=True");

        Assert.Equal("path=<REDACTED> ready=True", sanitized);
    }

    [Fact]
    public void SanitizeLog_PreservesHResultHexValuesOnKeywordCollidingKeys()
    {
        string source =
            "[OpenFile] backend=explorer-hosted implementation=IExplorerShellLaunch " +
            "path='C:\\Users\\secret\\file.txt' applicationHr=0x00000000 executeHr=0x800704CF";

        string sanitized = DeskCueDiagnosticsBundleService.SanitizeLog(source);

        Assert.Contains("applicationHr=0x00000000", sanitized, StringComparison.Ordinal);
        Assert.Contains("executeHr=0x800704CF", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", sanitized, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SanitizeLog_PreservesExecuteHResultWithTrailingPeriod()
    {
        string source =
            "Native Explorer-shell launch failed: status=Failed, HRESULT=0x80004005, " +
            "execute=0x80004005.";

        string sanitized = DeskCueDiagnosticsBundleService.SanitizeLog(source);

        Assert.Contains("HRESULT=0x80004005", sanitized, StringComparison.Ordinal);
        Assert.Contains("execute=0x80004005.", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public void SanitizeLog_PreservesIntegerCountsWhileRedactingNumericSecrets()
    {
        string source =
            "[DragProtocol] stage=PackagePrepared paths=1 pathCount=4 file=2 failedItems=0 " +
            "token=123456 password=999999 pathSample='C:\\Users\\simon\\Desktop\\a.txt'";

        string sanitized = DeskCueDiagnosticsBundleService.SanitizeLog(source);

        Assert.Contains("paths=1", sanitized, StringComparison.Ordinal);
        Assert.Contains("pathCount=4", sanitized, StringComparison.Ordinal);
        Assert.Contains("file=2", sanitized, StringComparison.Ordinal);
        Assert.Contains("failedItems=0", sanitized, StringComparison.Ordinal);
        Assert.Contains("token=<REDACTED>", sanitized, StringComparison.Ordinal);
        Assert.Contains("password=<REDACTED>", sanitized, StringComparison.Ordinal);
        Assert.Contains("pathSample=<REDACTED>", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public void SanitizeStudioArchiveJson_PreservesValidJsonAndJsRegexLiterals_WhileRedactingPathsAndSecrets()
    {
        const string rawJson = """
            {
              "schemaVersion": 1,
              "entries": [
                {
                  "entryId": "1a764b590895",
                  "createdAtUtc": "2026-11-23T03:00:00Z",
                  "eventKind": "studio-commit",
                  "userPrompt": "Read C:\\Users\\alice\\Desktop\\secret.txt and call https://api.example.com/v1?api_key=abc123",
                  "summaryOrError": "Loaded /Users/alice/.config/token.json and \\\\corp-fs\\private\\plan.md",
                  "diagnostics": [
                    "Bearer eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9"
                  ],
                  "manifestJson": "{\n  \"id\": \"deskcue.todo-agenda\",\n  \"apiKey\": \"sk-1234567890abcdef123456\",\n  \"icon\": \"C:\\\\Users\\\\alice\\\\icon.png\",\n  \"when\": \"${$computed.hasParsedTokens == 'true'}\"\n}",
                  "logicJs": "function parse(iso) {\n  const m = /^(\\d{4})-(\\d{2})-(\\d{2})$/.exec(iso);\n  const tokenOffset = m ? m.index + 1 : 0;\n  const secret = \"my-super-secret-value\";\n  const localFile = \"D:\\\\private\\\\notes.txt\";\n  return String(iso).replace(/\\s+/g, ' ') + tokenOffset;\n}"
                }
              ]
            }
            """;

        string sanitized = DeskCueDiagnosticsBundleService.SanitizeStudioArchiveJson(rawJson);

        using System.Text.Json.JsonDocument parsed = System.Text.Json.JsonDocument.Parse(sanitized);
        System.Text.Json.JsonElement entry = parsed.RootElement.GetProperty("entries")[0];
        string logicJs = entry.GetProperty("logicJs").GetString()!;
        string manifestJson = entry.GetProperty("manifestJson").GetString()!;
        string prompt = entry.GetProperty("userPrompt").GetString()!;
        string summary = entry.GetProperty("summaryOrError").GetString()!;
        string diag = entry.GetProperty("diagnostics")[0].GetString()!;

        Assert.Contains(@"/^(\d{4})-(\d{2})-(\d{2})$/", logicJs, StringComparison.Ordinal);
        Assert.Contains(@"/\s+/g", logicJs, StringComparison.Ordinal);
        Assert.Contains("const tokenOffset = m ? m.index + 1 : 0;", logicJs, StringComparison.Ordinal);
        Assert.Contains("secret = \"<REDACTED>\"", logicJs, StringComparison.Ordinal);
        Assert.DoesNotContain("my-super-secret-value", logicJs, StringComparison.Ordinal);
        Assert.DoesNotContain("D:\\private\\notes.txt", logicJs, StringComparison.Ordinal);

        using System.Text.Json.JsonDocument parsedManifest = System.Text.Json.JsonDocument.Parse(manifestJson);
        Assert.Equal("<REDACTED>", parsedManifest.RootElement.GetProperty("apiKey").GetString());
        Assert.Equal("<PATH>", parsedManifest.RootElement.GetProperty("icon").GetString());
        Assert.Equal("${$computed.hasParsedTokens == 'true'}", parsedManifest.RootElement.GetProperty("when").GetString());

        Assert.Contains("<PATH>", prompt, StringComparison.Ordinal);
        Assert.Contains("https://api.example.com/v1?<QUERY_REDACTED>", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("abc123", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("corp-fs", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("/Users/alice", summary, StringComparison.Ordinal);
        Assert.Equal("<SECRET>", diag);
    }

    [Fact]
    public void SanitizeStudioArchiveJson_FailsClosedToValidEmptyArchiveOnCorruptJson()
    {
        string sanitized = DeskCueDiagnosticsBundleService.SanitizeStudioArchiveJson(
            "{\"schemaVersion\":1,\"entries\":[{\"secret\":\"sk-1234567890abcdef123456\"");

        using System.Text.Json.JsonDocument parsed = System.Text.Json.JsonDocument.Parse(sanitized);
        Assert.Equal(0, parsed.RootElement.GetProperty("entries").GetArrayLength());
        Assert.DoesNotContain("sk-1234567890abcdef123456", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExportAsync_RespectsIncludeStudioRecentContextFlag_AndUpdatesReadme()
    {
        Directory.CreateDirectory(_temporaryRoot);
        string logPath = Path.Combine(_temporaryRoot, "DeskCue.log");
        string studioCacheDir = Path.Combine(_temporaryRoot, "data", "cache");
        Directory.CreateDirectory(studioCacheDir);
        string studioArchivePath = Path.Combine(studioCacheDir, "studio-ai-recent.json");
        await File.WriteAllTextAsync(logPath, "[Startup] ready=True\n");
        await File.WriteAllTextAsync(
            studioArchivePath,
            """{"schemaVersion":1,"entries":[{"entryId":"e1","userPrompt":"Build a clock"}]}""");

        var service = new DeskCueDiagnosticsBundleService();

        string outWithDir = Path.Combine(_temporaryRoot, "out-with");
        string outWithoutDir = Path.Combine(_temporaryRoot, "out-without");

        string zipWith = await service.ExportAsync(outWithDir, CreateSnapshot(), logPath, includeStudioRecentContext: true);
        using (ZipArchive archiveWith = ZipFile.OpenRead(zipWith))
        {
            Assert.Contains(archiveWith.Entries, e => e.FullName == "studio-ai-recent.json");
            string readmeWith = await ReadEntryAsync(archiveWith, "README.txt");
            Assert.Contains("studio-ai-recent.json", readmeWith, StringComparison.Ordinal);
        }

        string zipWithout = await service.ExportAsync(outWithoutDir, CreateSnapshot(), logPath, includeStudioRecentContext: false);
        using (ZipArchive archiveWithout = ZipFile.OpenRead(zipWithout))
        {
            Assert.DoesNotContain(archiveWithout.Entries, e => e.FullName == "studio-ai-recent.json");
            string readmeWithout = await ReadEntryAsync(archiveWithout, "README.txt");
            Assert.Contains("excluded", readmeWithout, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task ExportAsync_IncludesUpToTwoMostRecentSanitizedInnoInstallerLogs()
    {
        Directory.CreateDirectory(_temporaryRoot);
        string logPath = Path.Combine(_temporaryRoot, "DeskCue.log");
        string updatesDir = Path.Combine(_temporaryRoot, "updates");
        Directory.CreateDirectory(updatesDir);
        string userName = Environment.UserName;
        await File.WriteAllTextAsync(logPath, "[Startup] ready=True\n");

        string oldestLog = Path.Combine(updatesDir, "installer-1.6.0.log");
        string prevLog = Path.Combine(updatesDir, "installer-1.6.1.log");
        string latestLog = Path.Combine(updatesDir, "installer-1.6.3.log");

        await File.WriteAllTextAsync(oldestLog, "Oldest installer log should be capped out.\n");
        File.SetLastWriteTimeUtc(oldestLog, new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc));

        await File.WriteAllTextAsync(
            prevLog,
            $"2026-11-28 12:00:00.000   Dest filename: C:\\Users\\{userName}\\AppData\\Local\\Programs\\DeskCue\\DeskCue.exe\n");
        File.SetLastWriteTimeUtc(prevLog, new DateTime(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc));

        await File.WriteAllTextAsync(
            latestLog,
            $"2026-12-01 15:00:00.000   Setup command line: /SL5=\"$10000\" /DIR=\"C:\\Users\\{userName}\\DeskCue\" /LOG=\"C:\\Users\\{userName}\\AppData\\Local\\DeskCue\\updates\\installer-1.6.3.log\"\n" +
            "2026-12-01 15:00:02.000   Installation process succeeded.\n");
        File.SetLastWriteTimeUtc(latestLog, new DateTime(2026, 12, 1, 15, 0, 0, DateTimeKind.Utc));

        var service = new DeskCueDiagnosticsBundleService();
        string archivePath = await service.ExportAsync(_temporaryRoot, CreateSnapshot(), logPath);

        using ZipArchive archive = ZipFile.OpenRead(archivePath);
        Assert.Contains(archive.Entries, e => e.FullName == "installer-latest-sanitized.log");
        Assert.Contains(archive.Entries, e => e.FullName == "installer-previous-sanitized.log");
        Assert.Equal(2, archive.Entries.Count(e => e.FullName.StartsWith("installer-", StringComparison.Ordinal)));

        string latestSanitized = await ReadEntryAsync(archive, "installer-latest-sanitized.log");
        Assert.Contains("Installation process succeeded.", latestSanitized, StringComparison.Ordinal);
        Assert.DoesNotContain(userName, latestSanitized, StringComparison.OrdinalIgnoreCase);

        string prevSanitized = await ReadEntryAsync(archive, "installer-previous-sanitized.log");
        Assert.DoesNotContain(userName, prevSanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Oldest installer log", prevSanitized, StringComparison.Ordinal);
    }

    [Fact]
    public void SanitizeLog_RedactsInnoSetupSpacedPathsAndPreservesProtocolDeepLinkOverShellQueueWakeup()
    {
        string innoSample =
            "2026-12-01 15:00:00.000   Original Setup EXE: C:\\Users\\John Smith\\Downloads\\DeskCue_Setup_1.6.3_x64.exe\r\n" +
            "2026-12-01 15:00:01.000   Creating directory: C:\\Users\\张三\\AppData\\Local\\Programs\\DeskCue\r\n" +
            "2026-12-01 15:00:02.000   Dest filename: D:\\Private Projects\\Client Alpha\\DeskCue\\DeskCue.exe\r\n";

        string sanitized = DeskCueDiagnosticsBundleService.SanitizeLog(innoSample);
        Assert.DoesNotContain("John Smith", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("张三", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("Client Alpha", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Original Setup EXE: <PATH>", sanitized, StringComparison.Ordinal);
        Assert.Contains("Dest filename: <PATH>", sanitized, StringComparison.Ordinal);

        Assert.True(DeskCueProtocolActivationService.TryParseProtocolUri(
            "deskcue://shell-queue",
            out DeskCueProtocolIntent? shellQueueIntent,
            out _));
        Assert.NotNull(shellQueueIntent);
        Assert.Equal(DeskCueProtocolAction.BackgroundStartup, shellQueueIntent.Action);
        Assert.False(StartupLaunchPolicy.IsStartupLaunch(["deskcue://shell-queue"]));
        Assert.True(StartupLaunchPolicy.IsStartupLaunch(["deskcue://startup"]));
    }

    [Fact]
    public async Task CodeIntegrityAndSmartAppControlDiagnostics_FormatStatesAndSerializeInBundle()
    {
        Assert.Equal("NotPresent", DeskCueDiagnosticsBundleService.FormatSmartAppControlPolicyState(null));
        Assert.Equal("Off", DeskCueDiagnosticsBundleService.FormatSmartAppControlPolicyState(0));
        Assert.Equal("Enforcement", DeskCueDiagnosticsBundleService.FormatSmartAppControlPolicyState(1));
        Assert.Equal("Evaluation", DeskCueDiagnosticsBundleService.FormatSmartAppControlPolicyState(2));
        Assert.Equal("Enforcement", DeskCueDiagnosticsBundleService.FormatSmartAppControlPolicyState("1"));
        Assert.Equal("Unknown(9)", DeskCueDiagnosticsBundleService.FormatSmartAppControlPolicyState(9));

        Directory.CreateDirectory(_temporaryRoot);
        string unsignedDummy = Path.Combine(_temporaryRoot, "DummyUnsigned.exe");
        await File.WriteAllBytesAsync(unsignedDummy, "MZ-unsigned"u8.ToArray());

        DeskCueCodeIntegrityDiagnostic unsignedDiag =
            DeskCueDiagnosticsBundleService.CaptureCodeIntegrityDiagnosticSafe(unsignedDummy);
        Assert.Equal("Unsigned", unsignedDiag.ExecutableSignatureStatus);
        Assert.False(unsignedDiag.IsTrustedOfficialRelease);

        string uacReport = DeskCue.App.GetUacPolicyReport();
        Assert.Contains("SmartAppControl=", uacReport, StringComparison.Ordinal);
        Assert.Contains("ExecutableSignature=", uacReport, StringComparison.Ordinal);

        string logPath = Path.Combine(_temporaryRoot, "DeskCue.log");
        await File.WriteAllTextAsync(logPath, "[Startup] ready=True\n");
        var snapshotWithCodeIntegrity = CreateSnapshot() with
        {
            CodeIntegrity = new DeskCueCodeIntegrityDiagnostic(
                ExecutableSignatureStatus: "Valid",
                IsTrustedOfficialRelease: true,
                SignerCommonName: "CyberShadowX",
                SmartAppControlState: "Enforcement")
        };

        var service = new DeskCueDiagnosticsBundleService();
        string archivePath = await service.ExportAsync(_temporaryRoot, snapshotWithCodeIntegrity, logPath);
        using ZipArchive archive = ZipFile.OpenRead(archivePath);
        string diagnosticsJson = await ReadEntryAsync(archive, "diagnostics.json");
        Assert.Contains("\"codeIntegrity\":", diagnosticsJson, StringComparison.Ordinal);
        Assert.Contains("\"executableSignatureStatus\": \"Valid\"", diagnosticsJson, StringComparison.Ordinal);
        Assert.Contains("\"signerCommonName\": \"CyberShadowX\"", diagnosticsJson, StringComparison.Ordinal);
        Assert.Contains("\"smartAppControlState\": \"Enforcement\"", diagnosticsJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HotkeyDiagnostics_CarryUIAccessRelayFields()
    {
        Directory.CreateDirectory(_temporaryRoot);
        string logPath = Path.Combine(_temporaryRoot, "DeskCue.log");
        await File.WriteAllTextAsync(logPath, "[Startup] ready=True\n");
        var snapshot = CreateSnapshot() with
        {
            SchemaVersion = DeskCueDiagnosticsBundleService.CurrentSchemaVersion,
            Hotkeys = CreateSnapshot().Hotkeys with
            {
                UsesUIAccessRelay = true,
                IsUIAccessActive = true,
                LastRelayFailureReason = "helper-exit:11"
            }
        };

        var service = new DeskCueDiagnosticsBundleService();
        string archivePath = await service.ExportAsync(_temporaryRoot, snapshot, logPath);
        using ZipArchive archive = ZipFile.OpenRead(archivePath);
        string diagnosticsJson = await ReadEntryAsync(archive, "diagnostics.json");
        Assert.Contains("\"usesUIAccessRelay\": true", diagnosticsJson, StringComparison.Ordinal);
        Assert.Contains("\"isUIAccessActive\": true", diagnosticsJson, StringComparison.Ordinal);
        Assert.Contains("\"lastRelayFailureReason\": \"helper-exit:11\"", diagnosticsJson, StringComparison.Ordinal);

        // Positional constructions written before the fields existed keep compiling and
        // read as "no relay information".
        var legacy = new DeskCueHotkeyDiagnostic(false, false, 0, 0, 0, 0, 0, false, 0, 0, 0, 0, 0, false, false, false, 0, 0);
        Assert.False(legacy.UsesUIAccessRelay);
        Assert.False(legacy.IsUIAccessActive);
        Assert.Null(legacy.LastRelayFailureReason);
    }

    [Fact]
    public async Task WidgetHostDiagnostics_CarryNativeLayerFactsInSchema13()
    {
        Assert.Equal(16, DeskCueDiagnosticsBundleService.CurrentSchemaVersion);

        Directory.CreateDirectory(_temporaryRoot);
        string logPath = Path.Combine(_temporaryRoot, "DeskCue.log");
        await File.WriteAllTextAsync(logPath, "[Startup] ready=True\n");
        DeskCueWidgetManagerDiagnostic manager = DeskCueWidgetManagerDiagnostic.Empty with
        {
            DesktopHostTopMost = true,
            Hosts =
            [
                new DeskCueWidgetHostDiagnostic(
                    1,
                    WidgetKind.Weather,
                    "weather",
                    true,
                    true,
                    false,
                    true,
                    false,
                    null,
                    new DeskCueDiagnosticRect(1825, 38, 719, 65),
                    new DeskCueDiagnosticRect(1825, 38, 719, 65))
                with
                {
                    NativeVisible = false,
                    DesktopOwned = true,
                    TopMost = true
                }
            ]
        };
        var snapshot = CreateSnapshot() with
        {
            SchemaVersion = DeskCueDiagnosticsBundleService.CurrentSchemaVersion,
            MusicPlayback = new MusicPlaybackDiagnostic(0, 0, 0, 0,
                [new(DateTimeOffset.UnixEpoch, "full", 37, MusicPlaybackState.Playing, 0, 0, null, 9, 0, false)]),
            Settings = CreateSnapshot().Settings with { VerboseLogEnabled = true },
            WidgetManager = manager
        };

        var service = new DeskCueDiagnosticsBundleService();
        string archivePath = await service.ExportAsync(_temporaryRoot, snapshot, logPath);
        using ZipArchive archive = ZipFile.OpenRead(archivePath);
        string diagnosticsJson = await ReadEntryAsync(archive, "diagnostics.json");
        Assert.Contains($"\"schemaVersion\": {DeskCueDiagnosticsBundleService.CurrentSchemaVersion}", diagnosticsJson, StringComparison.Ordinal);
        using var document = System.Text.Json.JsonDocument.Parse(diagnosticsJson);
        var music = document.RootElement.GetProperty("musicPlayback");
        Assert.Equal(0, music.GetProperty("openCaptureStreams").GetInt32());
        Assert.Equal(0, music.GetProperty("captureWorkers").GetInt32());
        Assert.Equal(0, music.GetProperty("spectrumSubscriptions").GetInt32());
        Assert.Equal(0, music.GetProperty("spectrumFrameTimers").GetInt32());
        var sample = Assert.Single(music.GetProperty("recentSamples").EnumerateArray());
        Assert.Equal(9, sample.GetProperty("previousDisplaySeconds").GetDouble());
        Assert.Equal(0, sample.GetProperty("displaySeconds").GetDouble());
        Assert.False(sample.GetProperty("hasPlayableMedia").GetBoolean());
        Assert.Contains("\"nativeVisible\": false", diagnosticsJson, StringComparison.Ordinal);
        Assert.Contains("\"desktopOwned\": true", diagnosticsJson, StringComparison.Ordinal);
        Assert.Contains("\"topMost\": true", diagnosticsJson, StringComparison.Ordinal);
        Assert.Contains("\"desktopHostTopMost\": true", diagnosticsJson, StringComparison.Ordinal);
        Assert.Contains("\"verboseLogEnabled\": true", diagnosticsJson, StringComparison.Ordinal);

        // Positional constructions written before the fields existed keep
        // compiling and read as "no native layer information".
        var legacyHost = new DeskCueWidgetHostDiagnostic(
            2,
            WidgetKind.Weather,
            "weather",
            false,
            true,
            false,
            false,
            false,
            null,
            new DeskCueDiagnosticRect(0, 0, 1, 1),
            new DeskCueDiagnosticRect(0, 0, 1, 1));
        Assert.True(legacyHost.NativeVisible);
        Assert.False(legacyHost.DesktopOwned);
        Assert.False(legacyHost.TopMost);
        Assert.False(legacyHost.Cloaked);
        Assert.False(DeskCueWidgetManagerDiagnostic.Empty.DesktopHostTopMost);
        Assert.False(CreateSnapshot().Settings.VerboseLogEnabled);
    }

    private static DeskCueDiagnosticSnapshot CreateSnapshot()
    {
        return new DeskCueDiagnosticSnapshot(
            5,
            new DateTimeOffset(2026, 8, 5, 12, 30, 0, TimeSpan.Zero),
            "1.3.6",
            "Direct",
            false,
            "Windows",
            "X64",
            "zh-CN",
            new DeskCueHotkeyDiagnostic(
                true,
                true,
                3,
                68,
                4,
                4,
                0,
                false,
                0,
                0,
                0,
                0,
                0,
                false,
                false,
                false,
                3,
                70),
            new DeskCueSettingsDiagnostic(
                SettingsLoadRecoveryState.Primary,
                false,
                null,
                null),
            new DeskCueRecoveryOfferDiagnostic(
                false,
                null,
                null,
                null,
                0,
                nameof(RecoveryOfferOutcome.NotOffered)),
            new DeskCueShortcutNativeDiagnostic(
                "CSharp",
                "deskcue_native.dll",
                true,
                "X64",
                new string('A', 64),
                false,
                "NotProbed",
                null,
                null),
            null,
            DeskCueWidgetManagerDiagnostic.Empty,
            [
                new DeskCueDisplayDiagnostic(
                    1,
                    true,
                    1.5,
                    new DeskCueDiagnosticRect(0, 0, 1920, 1080),
                    new DeskCueDiagnosticRect(0, 0, 1920, 1040))
            ],
            StartupLedger: new DeskCueStartupLedgerDiagnostic(
                true,
                "abnormal-exit-age=120s",
                new DateTimeOffset(2026, 10, 13, 13, 49, 49, TimeSpan.Zero)),
            CallbackRadar: new DeskCueCallbackRadarDiagnostic(
                1,
                new Dictionary<string, long> { ["SetWindowPos"] = 1 },
                0));
    }

    private static async Task<string> ReadEntryAsync(ZipArchive archive, string name)
    {
        ZipArchiveEntry entry = Assert.Single(
            archive.Entries,
            item => string.Equals(item.FullName, name, StringComparison.Ordinal));
        await using Stream stream = entry.Open();
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    public void Dispose()
    {
        if (Directory.Exists(_temporaryRoot))
        {
            Directory.Delete(_temporaryRoot, recursive: true);
        }
    }
}
