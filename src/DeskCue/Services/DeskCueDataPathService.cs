using System.Security.Cryptography;
using System.Text;
using DeskCue.Platform;

namespace DeskCue.Services;

public sealed class DeskCueDataPathService
{
    public const string DevelopmentRootEnvironmentVariable = "DESKCUE_DEV_DATA_ROOT";
    public const string AotPreviewRootEnvironmentVariable = "DESKCUE_AOT_PREVIEW_DATA_ROOT";
    internal const string StoreDurableSubdirectoryName = ".appdata";
    internal const string StoreDurableRecoverySubdirectoryName = ".appdata-recovery";
    private const string ProductionInstanceScope = "0F10D29D";

    private static readonly object s_currentGate = new();
    private static DeskCueDataPathService? s_current;

    private readonly string _recoveryDirectory;
    private readonly string _legacyLocalAppDataRoot;
    private readonly string _legacyRecoveryRoot;
    private readonly bool _isMicrosoftStore;

    public static DeskCueDataPathService Current
    {
        get
        {
            DeskCueDataPathService? existing = Volatile.Read(ref s_current);
            if (existing is not null)
            {
                return existing;
            }

            lock (s_currentGate)
            {
                existing = s_current;
                if (existing is null)
                {
                    existing = new(ResolveConfiguredRoot(), deferStoreMigration: true);
                    Volatile.Write(ref s_current, existing);
                }

                return existing;
            }
        }
    }

    // Called once by the friend test assembly's module initializer, before
    // App or a service can capture any process-wide storage paths. Retail
    // environment-variable behavior remains unchanged.
    internal static void InitializeForTests(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        SetTestPaths(new DeskCueDataPathService(rootPath, deferStoreMigration: true));
    }

    internal static void SetTestPaths(DeskCueDataPathService paths)
    {
        if (!paths.IsDevelopmentRoot)
        {
            throw new ArgumentException("Tests require an isolated application root.", nameof(paths));
        }

        lock (s_currentGate)
        {
            if (s_current is not null)
            {
                throw new InvalidOperationException("Application data paths have already been initialized.");
            }

            Volatile.Write(ref s_current, paths);
        }
    }

    public DeskCueDataPathService(string? rootPath = null)
        : this(rootPath, deferStoreMigration: false)
    {
    }

    private DeskCueDataPathService(string? rootPath, bool deferStoreMigration)
        : this(
            rootPath,
            AppDistributionService.Current.IsMicrosoftStore,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            deferStoreMigration)
    {
    }

    internal DeskCueDataPathService(
        string? rootPath,
        bool isMicrosoftStore,
        string localAppDataPath,
        string userProfilePath,
        bool deferStoreMigration = false)
    {
        _isMicrosoftStore = isMicrosoftStore;
        string legacyLocalAppDataRoot = Path.GetFullPath(Path.Combine(
            localAppDataPath,
            "DeskCue"));
        _legacyLocalAppDataRoot = legacyLocalAppDataRoot;
        _legacyRecoveryRoot = Path.Combine(
            Path.GetDirectoryName(legacyLocalAppDataRoot) ?? legacyLocalAppDataRoot,
            "DeskCue-Recovery");
        string storeDurableRoot = Path.GetFullPath(Path.Combine(
            userProfilePath,
            "DeskCue",
            StoreDurableSubdirectoryName));
        string productionRoot = isMicrosoftStore && !string.IsNullOrWhiteSpace(userProfilePath)
            ? storeDurableRoot
            : legacyLocalAppDataRoot;
        RootPath = string.IsNullOrWhiteSpace(rootPath)
            ? productionRoot
            : Path.GetFullPath(rootPath.Trim());
        IsDevelopmentRoot = !string.Equals(
            RootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            productionRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
        InstanceScope = IsDevelopmentRoot
            ? CreateInstanceScope(RootPath)
            : ProductionInstanceScope;
        int sessionId = System.Diagnostics.Process.GetCurrentProcess().SessionId;
        SettingsIpcPipeName =
            $"DeskCue_Settings_Ipc_{InstanceScope}_S{sessionId}";
        StudioIpcPipeName =
            $"DeskCue_Studio_Ipc_{InstanceScope}_S{sessionId}";
        AgentBridgePipeName =
            $"DeskCue_Agent_Ipc_{InstanceScope}_S{sessionId}";
        PrimaryOwnerMappingName =
            $"DeskCue_PrimaryOwner_{InstanceScope}_S{sessionId}";

        if (IsDevelopmentRoot)
        {
            _recoveryDirectory = $"{RootPath}-Recovery";
        }
        else if (isMicrosoftStore && !string.IsNullOrWhiteSpace(userProfilePath))
        {
            _recoveryDirectory = Path.GetFullPath(Path.Combine(
                userProfilePath,
                "DeskCue",
                StoreDurableRecoverySubdirectoryName));
            if (!deferStoreMigration)
            {
                EnsureStoreDurableRootInitialized();
            }
        }
        else
        {
            _recoveryDirectory = Path.Combine(
                Path.GetDirectoryName(RootPath) ?? RootPath,
                "DeskCue-Recovery");
        }
    }

    internal string LegacyLocalAppDataRoot => _legacyLocalAppDataRoot;
    internal string LegacyRecoveryRoot => _legacyRecoveryRoot;
    internal bool IsMicrosoftStoreRoot => _isMicrosoftStore;

    internal void EnsureStoreDurableRootInitialized()
    {
        if (IsDevelopmentRoot || !_isMicrosoftStore)
        {
            return;
        }

        StoreUserAssetMigrationFileOps.EnsureStoreDurableRootInitialized(
            _legacyLocalAppDataRoot,
            RootPath,
            _legacyRecoveryRoot,
            _recoveryDirectory);
    }

    public string RootPath { get; }
    public bool IsDevelopmentRoot { get; }
    public string InstanceScope { get; }
    public string ActivationEventName => $"DeskCue_Activate_Event_{InstanceScope}";
    public string SingleInstanceMutexName => $"DeskCue_SingleInstance_Mutex_{InstanceScope}";
    public string PrimaryOwnerMappingName { get; }
    public string BuildGracefulExitEventName(int processId) => $"DeskCue_GracefulExit_{InstanceScope}_{processId}";
    /// <summary>Duplex pipe carrying settings-host IPC (batch 3b of the
    /// settings-process split); same user only, per instance scope.
    /// Named pipes live in a MACHINE-GLOBAL namespace (unlike the mutex and
    /// activation event above, whose kernel objects default to the
    /// session-local namespace): without a session discriminator, a DeskCue
    /// instance left running in a disconnected fast-user-switch session held
    /// the single pipe instance and the next user's settings host could
    /// never connect — settings silently unopenable for that whole session
    /// (batch R9).</summary>
    public string SettingsIpcPipeName { get; }
    public string StudioIpcPipeName { get; }
    public string AgentBridgePipeName { get; }
    public string DataDirectory => Path.Combine(RootPath, "data");
    public string UpdatesDirectory => Path.Combine(RootPath, "updates");
    // Recovery snapshots intentionally live beside, rather than inside, the
    // app-data root. Direct install uses %LOCALAPPDATA%\DeskCue-Recovery;
    // Store (MSIX) uses %USERPROFILE%\DeskCue\.appdata-recovery alongside
    // %USERPROFILE%\DeskCue\.appdata so MSIX LocalCache resets/reinstalls
    // never wipe automatic snapshots or user-owned attachments.
    public string RecoveryDirectory => _recoveryDirectory;
    public string LogFilePath => Path.Combine(RootPath, "DeskCue.log");

    /// <summary>
    /// The settings-host process's own log (batch 3c-3b): same directory and
    /// queue/rotation machinery as the main log, different file, so the two
    /// processes never append the same file concurrently.
    /// </summary>
    public string SettingsHostLogFilePath => Path.Combine(RootPath, "DeskCue.Settings.log");
    public string StudioHostLogFilePath => Path.Combine(RootPath, "DeskCue.Studio.log");
    public string UpdaterLogFilePath => Path.Combine(RootPath, "DeskCue.Updater.log");

    private static string? ResolveConfiguredRoot()
    {
#if DEBUG
        return Environment.GetEnvironmentVariable(DevelopmentRootEnvironmentVariable);
#elif DESKCUE_AOT_SMOKE_HARNESS || DESKCUE_PGO_INSTRUMENTATION
        return Environment.GetEnvironmentVariable(AotPreviewRootEnvironmentVariable);
#elif DESKCUE_NATIVE_AOT && !DESKCUE_STORE
        // Only uninstalled NativeAOT staging binaries (such as Stage 7C1's pre-installer
        // smoke gate under .artifacts\aot-retail\...\publish) may redirect data roots.
        // Any installed Direct instance (ProgramFiles, LocalAppData\Programs, or a custom
        // Inno Setup directory carrying unins000.exe/unins000.dat) ignores env overrides.
        string? candidate = Environment.GetEnvironmentVariable(AotPreviewRootEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return null;
        }

        try
        {
            string trimmedCandidate = candidate.Trim();
            if (trimmedCandidate.StartsWith(@"\\", StringComparison.Ordinal) ||
                trimmedCandidate.StartsWith(@"\??\", StringComparison.Ordinal))
            {
                return null;
            }

            string baseDir = Path.GetFullPath(AppContext.BaseDirectory);
            if (File.Exists(Path.Combine(baseDir, "unins000.exe")) ||
                File.Exists(Path.Combine(baseDir, "unins000.dat")))
            {
                return null;
            }

            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string localPrograms = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs");
            if ((!string.IsNullOrEmpty(programFiles) && IsSameOrSubPath(baseDir, programFiles)) ||
                (!string.IsNullOrEmpty(programFilesX86) && IsSameOrSubPath(baseDir, programFilesX86)) ||
                (!string.IsNullOrEmpty(localPrograms) && IsSameOrSubPath(baseDir, localPrograms)))
            {
                return null;
            }

            string fullCandidate = Path.GetFullPath(trimmedCandidate);
            if (fullCandidate.StartsWith(@"\\", StringComparison.Ordinal) ||
                HasReparsePointInChain(fullCandidate))
            {
                return null;
            }

            return fullCandidate;
        }
        catch
        {
            return null;
        }
#else
        return null;
#endif
    }

#if DESKCUE_NATIVE_AOT && !DESKCUE_STORE && !DEBUG && !DESKCUE_AOT_SMOKE_HARNESS && !DESKCUE_PGO_INSTRUMENTATION
    private static bool IsSameOrSubPath(string candidatePath, string rootPath)
    {
        string normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        string normalizedCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidatePath));
        if (string.Equals(normalizedCandidate, normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return normalizedCandidate.StartsWith(
            normalizedRoot + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasReparsePointInChain(string fullPath)
    {
        for (DirectoryInfo? current = new(fullPath); current is not null; current = current.Parent)
        {
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return true;
            }
        }

        return false;
    }
#endif

    private static string CreateInstanceScope(string rootPath)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(rootPath.ToUpperInvariant()));
        return Convert.ToHexString(hash.AsSpan(0, 8));
    }
}
