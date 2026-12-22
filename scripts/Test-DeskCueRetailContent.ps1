# Exercise the release check with filenames only. No application, test
# assembly or installer is loaded or executed by this test.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$guard = Join-Path $PSScriptRoot 'Assert-DeskCueRetailContent.ps1'
$valid = @(
    'DeskCue.exe', 'DeskCue.ThumbnailProxy.exe', 'DeskCue.UIAccess.exe',
    'DeskCue.Updater.exe', 'DeskCue.Shell.msix', 'deskcue_native.dll',
    'Assets/WebP-NOTICES.txt', 'zh-CN/Microsoft.ui.xaml.dll.mui',
    'assets/TestHostIcon.png', 'assets/DeskCue.TestsOverview.png'
)
& $guard -Paths $valid
$invalid = @(
    'DeskCue.Tests.dll', 'sub/obj/DESKCUE.TESTS.EXE', 'zh-CN\DeskCue.Tests.resources.dll',
    'nested/DeskCue.Tests.runtimeconfig.json', 'lib/testhost.exe', 'testhost.x86.dll',
    'xunit.assert.dll', 'tools/xunit.runner.visualstudio.testadapter.dll',
    'Microsoft.TestPlatform.CoreUtilities.dll', 'Microsoft.VisualStudio.TestPlatform.ObjectModel.dll',
    'skills/deskcue-widget/scripts/deskcue-install.ps1'
)
foreach ($path in $invalid) {
    try {
        & $guard -Paths ($valid + $path)
    }
    catch {
        if ($_.Exception.Message -ne "DeskCue retail payload includes test or Agent files: $path") {
            throw
        }
        continue
    }
    throw "The release check accepted an invalid path: $path"
}
Write-Host "Retail payload checks passed ($($valid.Count) allowed, $($invalid.Count) rejected)."
