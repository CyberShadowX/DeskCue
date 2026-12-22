"""Offline bootstrap checks; never download or execute a tool installer."""

import hashlib
import json
import shutil
import subprocess
import tempfile
import unittest
import zipfile
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
PWSH = shutil.which("pwsh")


@unittest.skipUnless(PWSH, "PowerShell 7 is required")
class BootstrapEnvironmentTests(unittest.TestCase):
    def setUp(self):
        self.assertTrue((ROOT / "deskcue/bootstrap.ps1").is_file(), "bootstrap implementation is missing")
        base = ROOT / ".artifacts/bootstrap-tests"
        base.mkdir(parents=True, exist_ok=True)
        self.directory = tempfile.TemporaryDirectory(dir=base)
        self.addCleanup(self.directory.cleanup)
        self.root = Path(self.directory.name)
        subprocess.run(["git", "init", "-q", str(self.root)], check=True, capture_output=True)
        for name in ("global.json", "rust-toolchain.toml"):
            shutil.copyfile(ROOT / name, self.root / name)

    def invoke(self, body, expected=0):
        data = self.root / "case.json"
        data.write_text(json.dumps({"source": str(ROOT), "root": str(self.root)}), encoding="utf-8")
        script = self.root / "case.ps1"
        script.write_text(
            "$ErrorActionPreference='Stop'\nSet-StrictMode -Version Latest\n"
            "$case=Get-Content -LiteralPath $args[0] -Raw | ConvertFrom-Json\n"
            ". (Join-Path $case.source 'deskcue/LocalEnvironment.ps1')\n"
            ". (Join-Path $case.source 'deskcue/bootstrap.ps1')\n"
            "$context=Get-DeskCueLocalEnvironment -SourceRoot $case.root\n" + body,
            encoding="utf-8",
        )
        result = subprocess.run(
            [PWSH, "-NoProfile", "-File", str(script), str(data)],
            capture_output=True, text=True, encoding="utf-8", timeout=90,
        )
        self.assertEqual(result.returncode, expected, result.stdout + result.stderr)
        return json.loads(result.stdout.strip().splitlines()[-1])

    def test_pins_are_exact_reviewed_official_distributions(self):
        value = self.invoke("Get-DeskCueBootstrapPins | ConvertTo-Json -Depth 5 -Compress\n")
        self.assertEqual(value["DotNet"]["Version"], "10.0.404")
        self.assertEqual(value["DotNet"]["Algorithm"], "SHA512")
        self.assertEqual(value["DotNet"]["Hash"].lower(),
                         "330ddd2665b43cd2e428216a0d8ea1ac7bb19b5434fdc530e62010dc3b52823a"
                         "620bf95489d628e1ed6f5122401793ee4887cca4a019122361a1231497f632ee")
        self.assertTrue(value["DotNet"]["Uri"].startswith("https://builds.dotnet.microsoft.com/"))
        self.assertEqual(value["Rustup"]["Version"], "1.29.2")
        self.assertEqual(value["Rustup"]["Hash"].upper(), "00F139DA614DCED87D3C3D4121C43EEBDAC3C1BF8A5EE86B9D80DFD71C8D70FD")
        self.assertEqual(value["RustVersion"], "1.96.0")
        self.assertEqual(value["Inno"]["Version"], "6.7.3")
        self.assertEqual(value["Inno"]["Hash"].upper(), "9C73C3BAE7ED48D44112A0F48E66742C00090BDB5BEF71D9D3C056C66E97B732")

    def test_hosted_inno_bootstrap_requests_only_the_pinned_compiler_and_cannot_install_bad_bytes(self):
        result = self.invoke("""
$script:requested = @()
$script:ran = $false
$oldPath = $env:PATH
$badDownload = {
    param($Uri,$Destination,$Proxy)
    $script:requested += $Uri
    [IO.File]::WriteAllText($Destination, 'wrong bytes')
}
$failed = $false
try {
    Invoke-DeskCueBootstrapInitialization -Environment $context -InnoOnly -DownloadOperation $badDownload -ExecuteOperation {
        $script:ran = $true
    } | Out-Null
} catch {
    $failed = $_.Exception.Message -match 'checksum mismatch'
}
@{blocked=$failed; executed=$script:ran; requested=$script:requested; restored=($env:PATH -ceq $oldPath)} | ConvertTo-Json -Compress
""")
        self.assertTrue(result["blocked"])
        self.assertFalse(result["executed"])
        self.assertTrue(result["restored"])
        self.assertEqual(result["requested"], ["https://github.com/jrsoftware/issrc/releases/download/is-6_7_3/innosetup-6.7.3.exe"])
        self.assertFalse((self.root / ".deskcue-tools/bootstrap-receipt.json").exists())

    def test_new_pinned_sdk_coexists_with_previous_installation_and_reuses_its_receipt(self):
        archive = self.root / "sdk-fixture.zip"
        with zipfile.ZipFile(archive, "w") as package:
            package.writestr("dotnet.exe", b"verified new fixture")
        legacy = self.root / ".deskcue-tools/dotnet"
        legacy.mkdir(parents=True)
        (legacy / "dotnet.exe").write_bytes(b"previous SDK")
        receipt = self.root / ".deskcue-tools/bootstrap/dotnet.json"
        receipt.parent.mkdir()
        receipt.write_bytes(b"previous receipt")
        result = self.invoke("""
$script:pins = Get-DeskCueBootstrapPins
$zip = Join-Path $case.root 'sdk-fixture.zip'
$script:pins.DotNet.Hash = (Get-FileHash -Algorithm SHA512 -LiteralPath $zip).Hash
function Get-DeskCueBootstrapPins { $script:pins }
$script:downloads = 0
$script:versionProbes = 0
$download = {
    param($Uri,$Destination,$Proxy)
    if ($Uri -ne $script:pins.DotNet.Uri) { throw 'End of SDK fixture' }
    $script:downloads++
    [IO.File]::Copy($zip, $Destination)
}
$execute = {
    param($Command,$Arguments)
    if ([IO.File]::ReadAllText($Command) -cne 'verified new fixture') { throw 'Unexpected SDK bytes' }
    $script:versionProbes++
    @{ExitCode=0; Output=$script:pins.DotNet.Version}
}
foreach ($attempt in 1..2) {
    try { Invoke-DeskCueBootstrapInitialization -Environment $context -DownloadOperation $download -ExecuteOperation $execute | Out-Null }
    catch { if ($_.Exception.Message -cne 'End of SDK fixture') { throw } }
}
@{downloads=$script:downloads; versionProbes=$script:versionProbes; sdk=$context.Paths.DotNetRoot} | ConvertTo-Json -Compress
""")
        self.assertEqual(result["downloads"], 1)
        self.assertEqual(result["versionProbes"], 3)
        self.assertEqual((Path(result["sdk"]) / "dotnet.exe").read_bytes(), b"verified new fixture")
        self.assertEqual((legacy / "dotnet.exe").read_bytes(), b"previous SDK")
        self.assertEqual(receipt.read_bytes(), b"previous receipt")

    def test_verified_cache_is_promoted_once_and_reused(self):
        digest = hashlib.sha256(b"complete fixture").hexdigest()
        value = self.invoke(f"""
$pin=@{{FileName='fixture.exe';Uri='https://example.invalid/fixture';Algorithm='SHA256';Hash='{digest}'}}
$script:calls=0
$download={{param($Uri,$Destination,$Proxy); $script:calls++; [IO.File]::WriteAllText($Destination,'complete fixture')}}
$first=Get-DeskCueBootstrapDownload -Root $context.ToolRoot -Pin $pin -DownloadOperation $download
$second=Get-DeskCueBootstrapDownload -Root $context.ToolRoot -Pin $pin -DownloadOperation $download
@{{calls=$script:calls;same=($first -eq $second);bytes=[IO.File]::ReadAllText($first);partial=@(Get-ChildItem -LiteralPath (Split-Path $first) -Filter '*.partial').Count}} | ConvertTo-Json -Compress
""")
        self.assertEqual(value, {"calls": 1, "same": True, "bytes": "complete fixture", "partial": 0})

    def test_bad_download_keeps_previous_cache_and_removes_partial(self):
        digest = hashlib.sha256(b"expected complete fixture").hexdigest()
        value = self.invoke(f"""
$cache=Join-Path $context.ToolRoot 'downloads'; New-Item -ItemType Directory -Path $cache -Force | Out-Null
$target=Join-Path $cache 'fixture.exe'; [IO.File]::WriteAllText($target,'previous cache')
$pin=@{{FileName='fixture.exe';Uri='https://example.invalid/fixture';Algorithm='SHA256';Hash='{digest}'}}
$failed=$false
try {{ Get-DeskCueBootstrapDownload -Root $context.ToolRoot -Pin $pin -DownloadOperation {{param($Uri,$Destination,$Proxy); [IO.File]::WriteAllText($Destination,'truncated')}} | Out-Null }} catch {{ $failed=$_.Exception.Message -match 'checksum' }}
@{{failed=$failed;bytes=[IO.File]::ReadAllText($target);partial=@(Get-ChildItem -LiteralPath $cache -Filter '*.partial').Count}} | ConvertTo-Json -Compress
""")
        self.assertEqual(value, {"failed": True, "bytes": "previous cache", "partial": 0})

    def test_validate_only_missing_toolchain_creates_nothing(self):
        value = self.invoke("""
$called=$false; $failed=$false
try { Invoke-DeskCueBootstrapInitialization -Environment $context -ValidateOnly -DownloadOperation { $script:called=$true } | Out-Null } catch { $failed=$_.Exception.Message -match 'missing|not initialized|not installed' }
@{failed=$failed;download=$called;toolRootExists=(Test-Path -LiteralPath $context.ToolRoot)} | ConvertTo-Json -Compress
""")
        self.assertEqual(value, {"failed": True, "download": False, "toolRootExists": False})

    def test_failed_initialization_restores_environment_and_never_executes_bad_bytes(self):
        value = self.invoke("""
$names=@('PATH','TEMP','TMP','DOTNET_ROOT','DOTNET_CLI_HOME','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH','CARGO_HOME','RUSTUP_HOME','RUSTUP_DIST_SERVER','RUSTUP_UPDATE_ROOT','NUGET_PACKAGES','MSBUILDUSEREXTENSIONSPATH')
$before=@{}; foreach($name in $names){$before[$name]=[Environment]::GetEnvironmentVariable($name,'Process')}
$script:downloadCalls=0; $script:executed=0; $script:observed=$false; $failed=$false
$download={param($Uri,$Destination,$Proxy); $script:downloadCalls++; $script:observed=($env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH -eq '0' -and $env:RUSTUP_DIST_SERVER -eq 'https://static.rust-lang.org' -and $env:RUSTUP_UPDATE_ROOT -eq 'https://static.rust-lang.org/rustup' -and $env:CARGO_HOME.StartsWith($context.CanonicalRoot) -and $env:TEMP.StartsWith($context.CanonicalRoot)); [IO.File]::WriteAllText($Destination,'incomplete SDK archive')}
try { Invoke-DeskCueBootstrapInitialization -Environment $context -DownloadOperation $download -ExecuteOperation { $script:executed++; @{ExitCode=0;Output='unexpected execution'} } | Out-Null } catch { $failed=$_.Exception.Message -match 'checksum' }
$restored=$true; foreach($name in $names){if([Environment]::GetEnvironmentVariable($name,'Process') -cne $before[$name]){$restored=$false}}
@{failed=$failed;download=$script:downloadCalls;executed=$script:executed;observed=$script:observed;restored=$restored} | ConvertTo-Json -Compress
""")
        self.assertEqual(value, {"failed": True, "download": 1, "executed": 0, "observed": True, "restored": True})

    @unittest.skipUnless(ROOT.drive, "requires Windows directory sharing semantics")
    def test_inno_promotion_recovers_after_a_real_file_handle_is_released(self):
        value = self.invoke("""
$root=$context.ToolRoot; $active=Join-Path $root 'inno'; $stage=Join-Path $root 'tmp/inno'
New-Item -ItemType Directory -Path $stage -Force | Out-Null
$exe=Join-Path $stage 'ISCC.exe'; [IO.File]::WriteAllText($exe,'fixture')
$script:moves=0
$move={
    param($From,$To)
    $script:moves++
    if($script:moves -eq 1){
        $held=[IO.File]::Open($exe,'Open','Read','Read')
        try { [IO.Directory]::Move($From,$To) } finally { $held.Dispose() }
    } else { [IO.Directory]::Move($From,$To) }
}
Move-DeskCueBootstrapDirectories -Root $root -Directories @{ $active=$stage } -MoveOperation $move
@{moves=$script:moves;file=[IO.File]::ReadAllText((Join-Path $active 'ISCC.exe'));stage=(Test-Path $stage)} | ConvertTo-Json -Compress
""")
        # The runner can hold another short-lived handle after ours closes.
        self.assertIn(value.pop("moves"), range(2, 9))
        self.assertEqual(value, {"file": "fixture", "stage": False})

    def test_bounded_retry_handles_backup_promotion_and_rollback_without_losing_previous_tools(self):
        value = self.invoke("""
$root=$context.ToolRoot; $active=Join-Path $root 'inno'; $stage=Join-Path $root 'tmp/inno'
New-Item -ItemType Directory -Path $active,$stage -Force | Out-Null
[IO.File]::WriteAllText((Join-Path $active 'tool'),'old')
[IO.File]::WriteAllText((Join-Path $stage 'tool'),'new')
$script:backup=0; $script:promote=0; $script:restore=0; $script:waits=@()
function Start-Sleep { param([int]$Milliseconds) $script:waits+=$Milliseconds }
$move={
    param($From,$To)
    if($From -eq $active){
        $script:backup++
        if($script:backup -eq 1){throw [IO.IOException]::new('sharing violation',0x80070020)}
    } elseif($From -eq $stage) {
        $script:promote++
        throw [UnauthorizedAccessException]::new('persistent denial')
    } else {
        $script:restore++
        if($script:restore -eq 1){throw [IO.IOException]::new('lock violation',0x80070021)}
    }
    [IO.Directory]::Move($From,$To)
}
$failure=''
try { Move-DeskCueBootstrapDirectories -Root $root -Directories @{ $active=$stage } -MoveOperation $move }
catch { $failure=$_.Exception.GetBaseException().Message }
@{backup=$script:backup;promote=$script:promote;restore=$script:restore;waits=$script:waits;failure=$failure
  active=[IO.File]::ReadAllText((Join-Path $active 'tool'));stage=[IO.File]::ReadAllText((Join-Path $stage 'tool'))} | ConvertTo-Json -Compress
""")
        self.assertEqual(value, {"backup": 2, "promote": 8, "restore": 2, "failure": "persistent denial",
                                 "active": "old", "stage": "new",
                                 "waits": [100, 100, 200, 400, 800, 1600, 2000, 2000, 100]})

    def test_non_lock_io_error_is_never_retried(self):
        value = self.invoke("""
$root=$context.ToolRoot; $active=Join-Path $root 'inno'; $stage=Join-Path $root 'tmp/inno'
New-Item -ItemType Directory -Path $stage -Force | Out-Null
$script:moves=0; $failure=''
$move={param($From,$To); $script:moves++; throw [IO.IOException]::new('disk full',0x80070070)}
try { Move-DeskCueBootstrapDirectories -Root $root -Directories @{ $active=$stage } -MoveOperation $move }
catch { $failure=$_.Exception.GetBaseException().Message }
@{moves=$script:moves;failure=$failure;active=(Test-Path $active);stage=(Test-Path $stage)} | ConvertTo-Json -Compress
""")
        self.assertEqual(value, {"moves": 1, "failure": "disk full", "active": False, "stage": True})

    def test_retry_rechecks_destination_before_attempting_to_move_again(self):
        value = self.invoke("""
$root=$context.ToolRoot; $active=Join-Path $root 'inno'; $stage=Join-Path $root 'tmp/inno'
New-Item -ItemType Directory -Path $stage -Force | Out-Null
$script:moves=0; $failed=$false
function Start-Sleep {
    param([int]$Milliseconds)
    New-Item -ItemType Directory -Path $active | Out-Null
    [IO.File]::WriteAllText((Join-Path $active 'tool'),'unrelated')
}
$move={param($From,$To); $script:moves++; throw [IO.IOException]::new('access denied',0x80070005)}
try { Move-DeskCueBootstrapDirectories -Root $root -Directories @{ $active=$stage } -MoveOperation $move }
catch { $failed=$true }
@{moves=$script:moves;failed=$failed;active=[IO.File]::ReadAllText((Join-Path $active 'tool'));stage=(Test-Path $stage)} | ConvertTo-Json -Compress
""")
        self.assertEqual(value, {"moves": 1, "failed": True, "active": "unrelated", "stage": True})

    def test_directory_promotion_failure_rolls_back_both_active_directories(self):
        value = self.invoke("""
$root=$context.ToolRoot; $dirs=[ordered]@{}
foreach($name in @('cargo','rustup')){
    $active=Join-Path $root $name; $candidate=Join-Path $root ('staging/'+$name)
    New-Item -ItemType Directory -Path $active,$candidate -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $active 'value.txt'),'old-'+$name)
    [IO.File]::WriteAllText((Join-Path $candidate 'value.txt'),'new-'+$name)
    $dirs[$active]=$candidate
}
$script:moves=0; $failed=$false
$move={param($From,$To); $script:moves++; if($script:moves -eq 4){throw 'fixture promotion failure'}; [IO.Directory]::Move($From,$To)}
try { Move-DeskCueBootstrapDirectories -Root $root -Directories $dirs -MoveOperation $move } catch { $failed=$true }
@{failed=$failed;cargo=[IO.File]::ReadAllText((Join-Path $root 'cargo/value.txt'));rustup=[IO.File]::ReadAllText((Join-Path $root 'rustup/value.txt'))} | ConvertTo-Json -Compress
""")
        self.assertEqual(value, {"failed": True, "cargo": "old-cargo", "rustup": "old-rustup"})

    def test_dotnet_probe_disables_global_path_before_execution_and_restores_on_failure(self):
        value = self.invoke("""
New-Item -ItemType Directory -Path $context.Paths.DotNetRoot -Force | Out-Null
$exe=Join-Path $context.Paths.DotNetRoot 'dotnet.exe'; [IO.File]::WriteAllText($exe,'never executed fixture')
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='original'; $script:saw=$false; $failed=$false
try { Invoke-DeskCueBootstrapCommand -Environment $context -Executable $exe -Arguments @('--version') -ExecuteOperation {param($Executable,$Arguments); $script:saw=($env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH -eq '0' -and $env:DOTNET_CLI_TELEMETRY_OPTOUT -eq '1' -and $env:DOTNET_GENERATE_ASPNET_CERTIFICATE -eq 'false'); @{ExitCode=7;Output='fixture failure'}} | Out-Null } catch { $failed=$true }
@{failed=$failed;saw=$script:saw;restored=($env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH -eq 'original')} | ConvertTo-Json -Compress
""")
        self.assertEqual(value, {"failed": True, "saw": True, "restored": True})

    def test_download_name_cannot_escape_local_cache(self):
        value = self.invoke("""
$failed=$false; $script:called=$false
$pin=@{FileName='../escape.exe';Uri='https://example.invalid/fixture';Algorithm='SHA256';Hash=('0'*64)}
try { Get-DeskCueBootstrapDownload -Root $context.ToolRoot -Pin $pin -DownloadOperation {$script:called=$true} | Out-Null } catch {$failed=$true}
@{failed=$failed;called=$script:called;escaped=(Test-Path -LiteralPath (Join-Path $context.ToolRoot 'escape.exe'))} | ConvertTo-Json -Compress
""")
        self.assertEqual(value, {"failed": True, "called": False, "escaped": False})

    def test_contained_file_links_are_only_accepted_for_rust_bin_shims(self):
        value = self.invoke("""
$script:executed=0; $blocked=0
foreach($item in @(@('dotnet','dotnet.exe'),@('inno','ISCC.exe'))){
    $directory=Join-Path $context.ToolRoot $item[0]; New-Item -ItemType Directory -Path $directory -Force | Out-Null
    $target=Join-Path $directory 'target.exe'; [IO.File]::WriteAllText($target,'fixture')
    $link=Join-Path $directory $item[1]; New-Item -ItemType SymbolicLink -Path $link -Target $target | Out-Null
    try { Invoke-DeskCueBootstrapCommand -Environment $context -Executable $link -ExecuteOperation {$script:executed++; @{ExitCode=0;Output='unexpected'}} | Out-Null } catch {$blocked++}
    try { Get-DeskCueBootstrapFileManifest -Root $context.ToolRoot -Directories @($directory) | Out-Null } catch {$blocked++}
}
$allowed=0
foreach($relative in @('cargo/bin',('tmp/bootstrap-rust-'+('a'*32)+'/cargo/bin'))){
    $directory=Join-Path $context.ToolRoot $relative; New-Item -ItemType Directory -Path $directory -Force | Out-Null
    $target=Join-Path $directory 'rustup.exe'; [IO.File]::WriteAllText($target,'fixture')
    $link=Join-Path $directory 'cargo.exe'; New-Item -ItemType SymbolicLink -Path $link -Target $target | Out-Null
    Invoke-DeskCueBootstrapCommand -Environment $context -Executable $link -ExecuteOperation {@{ExitCode=0;Output='rust shim'}} | Out-Null
    $manifest=Get-DeskCueBootstrapFileManifest -Root $context.ToolRoot -Directories @($directory)
    if($manifest.Count -eq 2){$allowed++}
}
@{blocked=$blocked;unexpectedExecution=$script:executed;allowedRustDirectories=$allowed} | ConvertTo-Json -Compress
""")
        self.assertEqual(value, {"blocked": 4, "unexpectedExecution": 0, "allowedRustDirectories": 2})


if __name__ == '__main__':
    unittest.main()
