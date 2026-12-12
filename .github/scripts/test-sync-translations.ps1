$ErrorActionPreference = 'Stop'

$sync = Join-Path $PSScriptRoot '../../tools/localization/Sync-Translations.ps1'
. $sync

$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('sync-translations-' + [guid]::NewGuid().ToString('N'))
$sourcePath = Join-Path $testRoot 'source/Fixture/Greeting.cs'
$germanPath = Join-Path $testRoot 'deploy/ModuleData/Languages/DE/std_coop_strings_DE.xml'
New-Item -ItemType Directory -Path (Split-Path $sourcePath), (Join-Path $testRoot 'deploy/ModuleData') | Out-Null

function Set-Greeting([string]$text) {
    [IO.File]::WriteAllText($sourcePath, "class Greeting { object Text = new TextObject(`"{=str_coop_test_greeting}$text`"); }")
}

function Get-GermanGreeting {
    return (Read-Translations $germanPath)['str_coop_test_greeting'].Text
}

try {
    Set-Greeting 'Hello'
    & $sync -RepoRoot $testRoot *> $null
    $german = [IO.File]::ReadAllText($germanPath).Replace('text="Hello"', 'text="Hallo"')
    [IO.File]::WriteAllText($germanPath, $german, [Text.UTF8Encoding]::new($true))
    & $sync -RepoRoot $testRoot -Check *> $null
    if ($LASTEXITCODE -ne 0) { throw 'Check failed on an up-to-date translation' }
    if ((Get-GermanGreeting) -ne 'Hallo') { throw 'Sync did not keep a current translation' }
    Write-Host 'PASS: current translation is kept'

    Set-Greeting 'Hello there'
    & $sync -RepoRoot $testRoot -Check *> $null
    if ($LASTEXITCODE -ne 1) { throw 'Check passed after the English changed' }
    if ((Get-GermanGreeting) -ne 'Hallo') { throw 'Check wrote a file' }
    Write-Host 'PASS: check fails when the English changes'

    & $sync -RepoRoot $testRoot *> $null
    if ((Get-GermanGreeting) -ne 'Hello there') { throw 'Changed English did not reset its translation' }
    Write-Host 'PASS: changed English resets its translation'

    [IO.File]::WriteAllText($sourcePath, 'class Greeting { object Text = new TextObject($"{=str_coop_test_greeting}Hello {name}"); }')
    $failure = $null
    try { & $sync -RepoRoot $testRoot -Check *> $null } catch { $failure = $_.Exception.Message }
    if (-not $failure) { throw 'An id in an interpolated string was skipped silently' }
    Write-Host 'PASS: an id the scan cannot read fails the run'
} finally {
    $resolvedRoot = [IO.Path]::GetFullPath($testRoot)
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    if (-not $resolvedRoot.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Test cleanup escaped the temporary directory' }
    Remove-Item -LiteralPath $resolvedRoot -Recurse -Force
    $global:LASTEXITCODE = 0
}
