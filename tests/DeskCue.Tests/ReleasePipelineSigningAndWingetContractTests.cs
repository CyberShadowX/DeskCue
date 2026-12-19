using System.Diagnostics;

namespace DeskCue.Tests;

public sealed class ReleasePipelineSigningAndWingetContractTests : IDisposable
{
    private readonly string _testRoot = Path.Combine(
        Path.GetTempPath(),
        "deskcue-signing-winget-tests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public void SignableFileSingleSourceOfTruth_IsUsedAcrossRetailRepackageAndDistributionScripts()
    {
        string retailPublish = File.ReadAllText(TestPaths.FromRepository("scripts/publish-aot-retail.ps1"));
        string repackage = File.ReadAllText(TestPaths.FromRepository("scripts/Repackage-SignedDirectInstaller.ps1"));
        string distribution = File.ReadAllText(TestPaths.FromRepository("scripts/build-stage-7c1-distribution.ps1"));
        string signHelper = File.ReadAllText(TestPaths.FromRepository("scripts/Sign-DeskCueFiles.ps1"));

        Assert.Contains("Get-DeskCueSignableFiles.ps1", retailPublish, StringComparison.Ordinal);
        Assert.Contains("-VerifySigned", retailPublish, StringComparison.Ordinal);
        Assert.DoesNotContain("$firstPartyPePaths = @(", retailPublish, StringComparison.Ordinal);

        Assert.Contains("Get-DeskCueSignableFiles.ps1", repackage, StringComparison.Ordinal);
        Assert.Contains("-VerifySigned", repackage, StringComparison.Ordinal);
        Assert.Contains("-TimestampUrls", repackage, StringComparison.Ordinal);
        Assert.DoesNotContain("$firstPartyPeFiles = @(", repackage, StringComparison.Ordinal);

        Assert.Contains("Get-DeskCueSignableFiles.ps1", distribution, StringComparison.Ordinal);
        Assert.Contains("-VerifySigned", distribution, StringComparison.Ordinal);
        Assert.Contains("-TimestampUrls", distribution, StringComparison.Ordinal);
        Assert.DoesNotContain("when signing goes live it MUST be regenerated", distribution, StringComparison.Ordinal);

        Assert.Contains(".msix", signHelper, StringComparison.Ordinal);
        Assert.Contains("Assert-AppxPublisherMatchesCertificate", signHelper, StringComparison.Ordinal);
    }

    [Fact]
    public void GetDeskCueSignableFiles_ResolvesCoreAnd163PayloadsAndBlocksUnsignedOrUnlistedFiles()
    {
        string publishDir = Path.Combine(_testRoot, "publish");
        Directory.CreateDirectory(publishDir);

        string[] coreFiles =
        [
            "DeskCue.exe",
            "DeskCue.Updater.exe",
            "DeskCue.ThumbnailProxy.exe",
            "deskcue_native.dll",
            "deskcue_qjs.dll"
        ];
        foreach (string file in coreFiles)
        {
            File.WriteAllBytes(Path.Combine(publishDir, file), [0x4D, 0x5A]);
        }

        ProcessResult coreResult = RunPowerShellScript(
            "scripts/Get-DeskCueSignableFiles.ps1",
            "-PublishDirectory", publishDir,
            "-DisableRepositoryFeatureProbes");
        Assert.Equal(0, coreResult.ExitCode);
        string[] resolvedLines = coreResult.StandardOutput
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, resolvedLines.Length);

        // Reverse scan gate blocks unsigned first-party files before ISCC runs.
        ProcessResult unsignedGate = RunPowerShellScript(
            "scripts/Get-DeskCueSignableFiles.ps1",
            "-PublishDirectory", publishDir,
            "-DisableRepositoryFeatureProbes",
            "-VerifySigned");
        Assert.NotEqual(0, unsignedGate.ExitCode);
        Assert.Contains("Reverse Authenticode scan failed", unsignedGate.CombinedOutput, StringComparison.Ordinal);

        // RequireAll163Payloads blocks when 1.6.3 companion payloads are missing.
        ProcessResult missing163 = RunPowerShellScript(
            "scripts/Get-DeskCueSignableFiles.ps1",
            "-PublishDirectory", publishDir,
            "-DisableRepositoryFeatureProbes",
            "-RequireAll163Payloads");
        Assert.NotEqual(0, missing163.ExitCode);
        Assert.Contains("DeskCue.UIAccess.exe", missing163.CombinedOutput, StringComparison.Ordinal);
        Assert.Contains("deskcue_shell_ext.dll", missing163.CombinedOutput, StringComparison.Ordinal);
        Assert.Contains("DeskCue.Shell.msix", missing163.CombinedOutput, StringComparison.Ordinal);

        // Once 1.6.3 payloads are present, all 8 first-party artifacts are returned.
        foreach (string extra in new[] { "DeskCue.UIAccess.exe", "deskcue_shell_ext.dll", "DeskCue.Shell.msix" })
        {
            File.WriteAllBytes(Path.Combine(publishDir, extra), [0x4D, 0x5A]);
        }

        ProcessResult full163 = RunPowerShellScript(
            "scripts/Get-DeskCueSignableFiles.ps1",
            "-PublishDirectory", publishDir,
            "-DisableRepositoryFeatureProbes",
            "-RequireAll163Payloads");
        Assert.Equal(0, full163.ExitCode);
        Assert.Equal(
            8,
            full163.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Length);

        // An unlisted non-Microsoft .dll is immediately caught and rejected.
        File.WriteAllBytes(Path.Combine(publishDir, "unlisted_helper.dll"), [0x4D, 0x5A]);
        ProcessResult unlisted = RunPowerShellScript(
            "scripts/Get-DeskCueSignableFiles.ps1",
            "-PublishDirectory", publishDir,
            "-DisableRepositoryFeatureProbes");
        Assert.NotEqual(0, unlisted.ExitCode);
        Assert.Contains("unlisted_helper.dll", unlisted.CombinedOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void WingetManifestGenerator_RefusesUnsignedBinariesAndDeclaresDualArchDualScopeContract()
    {
        string wingetScript = File.ReadAllText(TestPaths.FromRepository("scripts/New-DeskCueWingetManifest.ps1"));
        string verifyScript = File.ReadAllText(TestPaths.FromRepository("scripts/Verify-DeskCueSignedReleaseAssets.ps1"));
        string codeSigningDoc = File.ReadAllText(TestPaths.FromRepository("docs/code-signing.md"));

        foreach (string token in new[]
                 {
                     "$packageIdentifier = \"CyberShadowX.DeskCue\"",
                     @"winget\manifests\c\CyberShadowX\DeskCue\$Version",
                     "InstallerType: inno",
                     "Custom: /CURRENTUSER",
                     "Custom: /ALLUSERS",
                     "ElevationRequirement: elevatesSelf",
                     "UpgradeBehavior: install",
                     "- deskcue",
                     "- dbxwidget",
                     "Publisher: CyberShadowX",
                     "License: GPL-3.0-only"
                 })
        {
            Assert.Contains(token, wingetScript, StringComparison.Ordinal);
        }

        foreach (string token in new[]
                 {
                     "CN=CyberShadowX",
                     "Certum Code Signing",
                     "TimeStamperCertificate",
                     "AppxBundleManifest.xml"
                 })
        {
            Assert.Contains(token, verifyScript, StringComparison.Ordinal);
        }

        // This fork has no signing identity and does not submit WinGet manifests.
        Assert.Contains("New-DeskCueWingetManifest.ps1", codeSigningDoc, StringComparison.Ordinal);
        Assert.Contains("No DeskCue signing provider", codeSigningDoc, StringComparison.Ordinal);
        Assert.Contains("DeskCueVerifiedForkRelease", codeSigningDoc, StringComparison.Ordinal);
        string delivery = File.ReadAllText(TestPaths.FromRepository(".github/workflows/deskcue-upstream.yml"));
        Assert.DoesNotContain("wingetcreate submit", delivery, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("New-DeskCueWingetManifest", delivery, StringComparison.OrdinalIgnoreCase);

        string x64Unsigned = Path.Combine(_testRoot, "DeskCue_Setup_1.6.3.7_x64.exe");
        string arm64Unsigned = Path.Combine(_testRoot, "DeskCue_Setup_1.6.3.7_arm64.exe");
        Directory.CreateDirectory(_testRoot);
        File.WriteAllBytes(x64Unsigned, [0x4D, 0x5A, 0x00, 0x00]);
        File.WriteAllBytes(arm64Unsigned, [0x4D, 0x5A, 0x00, 0x00]);

        ProcessResult unsignedRun = RunPowerShellScript(
            "scripts/New-DeskCueWingetManifest.ps1",
            "-Version", "1.6.3.7",
            "-X64InstallerPath", x64Unsigned,
            "-Arm64InstallerPath", arm64Unsigned,
            "-OutputDirectory", Path.Combine(_testRoot, "winget-out"),
            "-SkipScoopManifest");
        Assert.NotEqual(0, unsignedRun.ExitCode);
        Assert.Contains("not Authenticode-signed", unsignedRun.CombinedOutput, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_testRoot, "winget-out")));
    }

    public void Dispose()
    {
        if (Directory.Exists(_testRoot))
        {
            Directory.Delete(_testRoot, recursive: true);
        }
    }

    private static ProcessResult RunPowerShellScript(string relativeScriptPath, params string[] arguments)
    {
        string powershell = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");
        ProcessStartInfo startInfo = new()
        {
            FileName = powershell,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(TestPaths.FromRepository(relativeScriptPath));
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Unable to start Windows PowerShell.");
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(30000), $"Script timed out: {relativeScriptPath}");
        return new ProcessResult(process.ExitCode, stdout, stderr);
    }

    private sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError)
    {
        public string CombinedOutput => string.Concat(StandardOutput, Environment.NewLine, StandardError);
    }
}
