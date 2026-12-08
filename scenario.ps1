[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $SourceWorktree,
    [Parameter(Mandatory)][string] $ArtifactDirectory,
    [string] $RuntimeArtifactDirectory,
    [Parameter(Mandatory)][string] $ExpectedRunToken,
    [string] $ExpectedCommittedHead,
    [string] $ExpectedTree,
    [string] $VerificationContextPath,
    [Parameter(Mandatory)][string] $SkillRoot
)
$ErrorActionPreference = 'Stop'
$script:screenshotEvidence = [Collections.Generic.List[object]]::new()

function Write-ScenarioManifest([bool] $Passed) {
    $manifestPath = Join-Path $ArtifactDirectory 'manifest.json'
    $stagingPath = Join-Path $ArtifactDirectory "manifest.$([guid]::NewGuid().ToString('N')).tmp"
    $manifest = [ordered]@{
        schemaVersion = 1
        machineAssertionsPassed = $Passed
        sourceHead = $ExpectedCommittedHead
        sourceTree = $ExpectedTree
        runToken = $ExpectedRunToken
        scenarioEvidence = if ($Passed) { 'scenario-result.json' } else { $null }
        screenshots = @($script:screenshotEvidence.ToArray())
        evidenceProfile = 'visual'
    }
    [IO.File]::WriteAllText($stagingPath, ($manifest | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
    Move-Item -LiteralPath $stagingPath -Destination $manifestPath -Force
}

Write-ScenarioManifest $false
$job = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'job.json') -Raw | ConvertFrom-Json
$live = $job.liveTest
$role = 'testclient'
$steps = $live.verificationObligations.plan.steps
$reload = $steps -contains 'reload-saved-campaign'
$lord = 'lord_4_3'

if ($live.runToken -cne $ExpectedRunToken -or $live.expectedHead -cne $ExpectedCommittedHead -or
    $live.expectedTree -cne $ExpectedTree -or $live.clients -ne 1 -or $live.clientPlatformId -cne $role -or
    $live.serverMode -cne 'standalone' -or !$live.runtimePolicy.finalize -or $live.runtimePolicy.reuseCompatible) {
    throw 'The run identity does not match the pinned one-client standalone attempt.'
}

. (Join-Path $SkillRoot 'issue-to-pr\scripts\live_test_client.ps1') -ExpectedRunToken $ExpectedRunToken

function Invoke-Owned([string] $Target, [string] $Action, [string] $Name = '', [string[]] $Arguments = @()) {
    Invoke-LiveTestClientAction -RequestedAction $Action -TargetProcessId $channels[$Target] `
        -RequestedCommandName $Name -RequestedArgumentsJson (ConvertTo-LiveTestArgumentsJson -Arguments $Arguments) `
        -RequestedRunToken $ExpectedRunToken -RequestTimeoutMilliseconds 45000 |
        ForEach-Object Response
}

function Read-Command([string] $Target, [string] $Name, [string[]] $Arguments = @()) {
    $reply = Invoke-Owned $Target 'Command' $Name $Arguments
    if ($reply.ok -and $reply.result.succeeded -ne $false) { [string]$reply.result.output }
}

function Run-Command([string] $Target, [string] $Name, [string[]] $Arguments = @(), [string] $Expected = '\S') {
    $reply = Invoke-Owned $Target 'Command' $Name $Arguments
    $output = [string]$reply.result.output
    if (!$reply.ok -or $reply.result.succeeded -eq $false -or $output -notmatch $Expected) {
        throw "Failed $Target/${Name}: $output"
    }
    $output
}

function Wait-For([int] $Seconds, [string] $Description, [scriptblock] $Operation) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        $value = & $Operation
        if ($value) { return $value }
        Start-Sleep -Seconds 2
    } while ($clock.Elapsed.TotalSeconds -lt $Seconds)
    throw "Timed out waiting for $Description."
}

function Observe([string] $Target) {
    Read-Command $Target 'coop.debug.player_captivity.observe_player' @($lord)
}

function Assert-Released([string] $Target) {
    $value = Observe $Target
    if ($value -notmatch '(?m)^IsPrisoner: False\r?$' -or
        $value -notmatch '(?m)^CaptorPartyId: <none>\r?$' -or
        $value -notmatch '(?m)^CaptorPrisonerCount: 0\r?$') {
        throw "$lord is not released on $Target. $value"
    }
    $value
}

function Capture([string] $Label) {
    $screenshots = Join-Path $ArtifactDirectory 'screenshots'
    New-Item -ItemType Directory -Path $screenshots -Force | Out-Null
    $bmp = Join-Path $screenshots "$Label.bmp"
    $png = Join-Path $screenshots "$Label.png"
    $capture = @(Invoke-LiveTestScreenshotBatch -Captures @([pscustomobject]@{
        ProcessId = $channels[$role]; Path = $bmp
    }) -TimeoutMilliseconds 25000)[0]
    $image = Convert-LiveTestScreenshotToPng -BmpPath $capture.path -PngPath $png
    $request = $capture.response.result
    $script:screenshotEvidence.Add([ordered]@{
        role = $role
        checkpoint = $Label
        pid = $channels[$role]
        path = "screenshots/$Label.png"
        captureId = $request.captureId
        sha256 = $image.sha256
        requestedUtc = $request.captureRequestedUtc
        requestFrame = $request.captureRequestEngineFrame
        sample = @{ width = $image.width; height = $image.height }
    })
    "screenshots/$Label.png"
}

function Get-OwnedSaveDirectory {
    $readinessRoot = if ($RuntimeArtifactDirectory) { $RuntimeArtifactDirectory } else { $ArtifactDirectory }
    $receipt = Get-Content -LiteralPath (Join-Path $readinessRoot 'standalone-server-readiness.json') -Raw | ConvertFrom-Json
    $endpoint = $receipt.readinessEndpoint.process
    if ($receipt.runToken -cne $ExpectedRunToken -or $endpoint.runToken -cne $ExpectedRunToken -or
        $endpoint.role -cne 'server' -or $endpoint.pid -ne $channels.server -or
        $receipt.expectedServerHead -cne $live.expectedDedicatedServerHead -or
        $receipt.expectedCoopHead -cne $ExpectedCommittedHead -or $receipt.expectedCoopTree -cne $ExpectedTree) {
        throw 'The standalone readiness receipt does not match the owned server endpoint.'
    }
    # The bridge runs in the launcher descendant. The readiness receipt binds both processes.
    $launcher = [IO.Path]::GetFullPath([string]$receipt.launcherProcess.executablePath)
    $stage = Split-Path -Parent $launcher
    $data = [IO.Path]::GetFullPath([string]$receipt.pidState.serverData)
    if ((Split-Path -Leaf $launcher) -notin @('BannerlordCoopServer.exe', 'ServerTUI.exe') -or
        $launcher -ine [IO.Path]::GetFullPath([string]$receipt.stagedInputs.launcher) -or
        (Split-Path -Leaf $stage) -cne '.stage-win' -or $data -ine (Join-Path $stage 'server-data')) {
        throw 'The standalone readiness receipt has an unexpected launcher or save directory.'
    }
    $path = Get-Item -LiteralPath (Join-Path $data 'Game Saves') -ErrorAction Stop
    foreach ($parent in @($path, $path.Parent, $path.Parent.Parent)) {
        if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'Refusing a reparse point in the owned standalone save path.'
        }
    }
    $path.FullName
}

$clientDriver = @{
    ExpectedRunToken = $ExpectedRunToken
    ClientCount = 1
    ExpectedClientPlatformIds = @($role)
}
$null = Wait-LiveTestReadiness @clientDriver -ReadyFor ServerCampaign -ConnectedPlayerCount 1 -AllowLegacyServerConnectionProbe -EndpointStartupTimeoutMilliseconds 600000 -TimeoutMilliseconds 300000
$endpoints = @(Wait-LiveTestReadiness @clientDriver -ReadyFor Campaign -ConnectedPlayerCount 1 -AllowLegacyServerConnectionProbe -TimeoutMilliseconds 300000)
$channels = @{}
foreach ($endpoint in $endpoints) {
    if ($endpoint.process.role -ceq 'server') { $channels.server = [int]$endpoint.process.pid }
    if ($endpoint.process.role -ceq 'client' -and $endpoint.process.platformId -ceq $role) {
        $channels[$role] = [int]$endpoint.process.pid
    }
}
if (!$channels.server -or !$channels[$role]) { throw 'The owned DS and rendered client endpoints were not found.' }

$null = Run-Command server 'coop.debug.set_time_mode' @('Pause') 'Pause'
$result = [ordered]@{
    head = $ExpectedCommittedHead
    tree = $ExpectedTree
    runToken = $ExpectedRunToken
    lord = $lord
    lordName = 'Aldric'
    phase = if ($reload) { 'reload' } else { 'battle-save' }
    screenshots = @()
}

if ($reload) {
    $directory = Get-OwnedSaveDirectory
    foreach ($ext in 'sav','json') {
        $hash = (Get-FileHash -LiteralPath (Join-Path $directory "$($live.serverSave).$ext") -Algorithm SHA256).Hash.ToLowerInvariant()
        $expected = if ($ext -eq 'sav') { $live.serverSaveSha256 } else { $live.serverSaveJsonSha256 }
        if ($hash -cne $expected) { throw "Reloaded input $ext differs from the battle leg's recorded hash." }
    }
    $result.loadedSaveName = $live.serverSave
    $result.loadedSaveSha256 = $live.serverSaveSha256
    $result.loadedSaveJsonSha256 = $live.serverSaveJsonSha256
    $result.hostAfterReload = Assert-Released server
    $result.clientAfterReload = Assert-Released $role
    $result.screenshots += Capture 'reloaded-client-campaign'
} else {
    $identity = [regex]::Match((Run-Command $role 'coop.debug.mobile_party.who_am_i'),
        '\| hero id: ([^|\s]+) \| party id: ([^|\s]+)')
    if (!$identity.Success) { throw 'The rendered client hero and party could not be resolved.' }
    $hero = $identity.Groups[1].Value

    foreach ($i in 1..4) {
        $null = Run-Command server 'coop.debug.mobile_party.add_troops' @($hero) 'was given troops'
    }
    $spawn = Run-Command server 'coop.debug.bandits.spawn_deserters' @('town_ES1','3') 'near Danustica'
    $opponent = [regex]::Match($spawn, '\bstringId=(\S+)').Groups[1].Value
    if (!$opponent) { throw "Could not read the Danustica deserter party id: $spawn" }
    $result.captor = $opponent
    $result.fixture = Run-Command server 'coop.debug.map_event.bandit_attack_fixture_prepare' @($role,$opponent) 'fixture prepared'
    $null = Run-Command server 'coop.debug.player_captivity.capture_player' @($lord,$opponent) 'Hero captured successfully'
    $escaped = [regex]::Escape($opponent)
    foreach ($target in 'server',$role) {
        $result["$target-heldBefore"] = Wait-For 45 "$lord to appear in the registered captor roster on $target" {
            $value = Observe $target
            if ($value -match '(?m)^IsPrisoner: True\r?$' -and
                $value -match "(?m)^CaptorPartyId: $escaped\r?$" -and
                $value -match '(?m)^CaptorPrisonerCount: 1\r?$') { $value }
        }
    }
    $battle = Run-Command server 'coop.debug.map_event.bandit_attack_fixture_start' @($role,$opponent) 'fixture started'
    $result.battle = $battle
    $null = Wait-For 60 'the exact battle and the client encounter menu' {
        $value = Read-Command $role 'coop.debug.map_event.bandit_attack_fixture_state' @($role,$opponent)
        if ($value -match 'sharedMapEvent=True' -and $value -match 'graphCommitted=True' -and $value -match 'menu=encounter(?:_meeting)?[.]') { $value }
    }
    $result.screenshots += Capture 'captor-party-encounter'
    $meeting = Read-Command $role 'coop.debug.map_event.encounter_state'
    if ($meeting -match '(?m)^CurrentMenu:\s+encounter_meeting\r?$') {
        $null = Run-Command $role 'coop.debug.map_event.complete_encounter_meeting' @() 'Encounter meeting completed'
    }
    $null = Wait-For 45 'the battle menu' {
        $value = Read-Command $role 'coop.debug.map_event.encounter_state'
        if ($value -match '(?m)^CurrentMenu:\s+encounter\r?$') { $value }
    }
    $null = Run-Command $role 'coop.debug.map_event.choose_battle_mode' @('simulation') 'Battle simulation requested'
    $result.hostAfterVictory = Wait-For 120 'authoritative release after the victory' {
        $value = Observe server
        if ($value -match '(?m)^IsPrisoner: False\r?$' -and $value -match '(?m)^CaptorPartyId: <none>\r?$') { $value }
    }
    $result.clientAfterVictory = Wait-For 45 'release synchronized to the rendered client' {
        $value = Observe $role
        if ($value -match '(?m)^IsPrisoner: False\r?$' -and $value -match '(?m)^CaptorPartyId: <none>\r?$') { $value }
    }
    $result.clientEncounterAfterVictory = Read-Command $role 'coop.debug.map_event.encounter_state'
    $result.screenshots += Capture 'battle-aftermath-before-disconnect'

    $null = Run-Command server 'coop.debug.set_time_mode' @('Pause') 'Pause'
    $result.connectedBeforeDisconnect = Run-Command server 'coop.debug.players.party_state' @($role) '(?:^|\|)connected=True(?:\||$)'
    $beforeSave = Invoke-Owned $role 'Command' 'coop.debug.connection.disconnect'
    $acknowledged = [bool]$beforeSave.ok -and [bool]$beforeSave.result.succeeded
    $transportInterrupted = $beforeSave.error.code -ceq 'client_transport_error' -and [bool]$beforeSave.error.outcomeUncertain
    if (!$acknowledged -and !$transportInterrupted) {
        throw "The client disconnect command failed: $($beforeSave.error.code) $($beforeSave.result.output)"
    }
    $result.disconnectAcknowledged = $acknowledged
    $result.disconnect = Wait-For 60 'server confirmation of the rendered client disconnect' {
        $status = Read-Command server 'coop.debug.players.party_state' @($role)
        if ($status -match '(?:^|\|)connected=False(?:\||$)') { $status }
    }
    $result.hostBeforeSave = Assert-Released server
    $directory = Get-OwnedSaveDirectory
    $saveName = 'b5_5133_' + $ExpectedRunToken
    if ($saveName -notmatch '^[A-Za-z0-9_-]{1,64}$') { throw 'Invalid run-owned output save name.' }
    $saveReceipt = Run-Command server 'coop.debug.save.save_as' @($saveName) "Saved $saveName"
    $out = Join-Path $ArtifactDirectory 'saved-campaign'
    New-Item -ItemType Directory -Path $out -Force | Out-Null
    $result.savedCampaign = [ordered]@{name=$saveName; receipt=$saveReceipt; files=@()}
    foreach ($ext in 'sav','json') {
        $source = Join-Path $directory "$saveName.$ext"
        $destination = Join-Path $out "$saveName.$ext"
        if ((Get-Item -LiteralPath $source).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Unexpected reparse point for run-owned $ext."
        }
        Copy-Item -LiteralPath $source -Destination $destination
        $hash = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($hash -cne (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant()) {
            throw "Saved $ext changed during evidence capture."
        }
        $result.savedCampaign.files += [ordered]@{extension=$ext; path="saved-campaign/$saveName.$ext"; sha256=$hash}
    }
    # The runner restores its seed. These two new files belong only to this scenario.
    foreach ($ext in 'sav','json') {
        $source = Join-Path $directory "$saveName.$ext"
        Remove-Item -LiteralPath $source -WhatIf
        Remove-Item -LiteralPath $source -ErrorAction Stop
    }
}

$result | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $ArtifactDirectory 'scenario-result.json') -Encoding UTF8
Write-ScenarioManifest $true
