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

    $xmlPath = Join-Path $testRoot 'deploy/ModuleData/global_strings.xml'
    [IO.File]::WriteAllText($xmlPath, '<base><strings><string id="str_coop_test_farewell" text="{=str_coop_test_farewell}Bye" /></strings></base>')
    & $sync -RepoRoot $testRoot *> $null
    if ((Read-Translations $germanPath)['str_coop_test_farewell'].Text -ne 'Bye') { throw 'An XML-only id did not reach the language files' }
    Write-Host 'PASS: an XML-only id reaches the language files'

    [IO.File]::WriteAllText($xmlPath, '<base><strings><string id="str_coop_test_greeting" text="{=str_coop_test_greeting}Hi" /></strings></base>')
    $conflicts = (Get-ModStrings $testRoot).Conflicts
    if (-not ($conflicts | Where-Object { $_ -like "*str_coop_test_greeting*different text*" })) { throw 'Conflicting English for one id was not reported' }
    $failure = $null
    try { & $sync -RepoRoot $testRoot -Check *> $null } catch { $failure = $_.Exception.Message }
    if (-not $failure) { throw 'Conflicting English did not fail the run' }
    Write-Host 'PASS: conflicting English for one id fails the run'
    Remove-Item -LiteralPath $xmlPath

    [IO.File]::WriteAllText($sourcePath, 'class Greeting { object Text = new TextObject($"{=str_coop_test_greeting}Hello {name}"); }')
    $conflicts = (Get-ModStrings $testRoot).Conflicts
    if (-not ($conflicts | Where-Object { $_ -like '*str_coop_test_greeting*not in a plain string literal*' })) { throw 'An id in an interpolated string was skipped silently' }
    Write-Host 'PASS: an id the scan cannot read is reported'
} finally {
    $resolvedRoot = [IO.Path]::GetFullPath($testRoot)
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    if (-not $resolvedRoot.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Test cleanup escaped the temporary directory' }
    Remove-Item -LiteralPath $resolvedRoot -Recurse -Force
    $global:LASTEXITCODE = 0
}
