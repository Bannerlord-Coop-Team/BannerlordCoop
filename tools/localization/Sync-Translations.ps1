<#
.SYNOPSIS
    Regenerates the mod's translation files under deploy/ModuleData/Languages.

.DESCRIPTION
    Collects every localizable string the mod owns ({=id}English text in source/**/*.cs
    and deploy/ModuleData/*.xml), skips ids vanilla already translates, and writes:
      - Languages/std_coop_strings.xml           English reference (not loaded by the game)
      - Languages/<Lang>/language_data.xml       registers the file for that game language
      - Languages/<Lang>/std_coop_strings_<Lang>.xml
    Each entry is followed by a comment holding its English source. Translations are kept while that
    English is unchanged; new or changed strings get the English text, and removed ids are dropped.

.PARAMETER Check
    Write nothing; exit 1 when any file is out of date.
#>
[CmdletBinding()]
param(
    [switch]$Check
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$languagesDir = Join-Path $repoRoot 'deploy\ModuleData\Languages'

# Folder name => the game's LanguageData id (must match vanilla exactly).
$languages = [ordered]@{
    'BR'  = 'Português (BR)'
    'CNs' = '简体中文'
    'CNt' = '繁體中文'
    'DE'  = 'Deutsch'
    'FR'  = 'Français'
    'IT'  = 'Italiano'
    'JP'  = '日本語'
    'KO'  = '한국어'
    'PL'  = 'Polski'
    'RU'  = 'Русский'
    'SP'  = 'Español (LA)'
    'TR'  = 'Türkçe'
}

function Get-VanillaIds {
    $gameDir = [Environment]::GetEnvironmentVariable('BANNERLORD_DIR', 'Process')
    if (-not $gameDir) { $gameDir = [Environment]::GetEnvironmentVariable('BANNERLORD_DIR', 'User') }
    if (-not $gameDir -or -not (Test-Path $gameDir)) {
        throw 'BANNERLORD_DIR is not set; run runmefirst.cmd. Vanilla ids are needed to tell mod strings apart.'
    }

    $ids = New-Object 'System.Collections.Generic.HashSet[string]'
    # German ships for every official module, so its files hold every vanilla id.
    Get-ChildItem -Path (Join-Path $gameDir 'Modules\*\ModuleData\Languages\DE') -Filter '*.xml' -Recurse -ErrorAction SilentlyContinue |
        ForEach-Object {
            foreach ($m in [regex]::Matches([IO.File]::ReadAllText($_.FullName), '<string\s+id="([^"]+)"')) {
                [void]$ids.Add($m.Groups[1].Value)
            }
        }
    return ,$ids
}

function ConvertFrom-CSharpLiteral([string]$s) {
    return [regex]::Replace($s, '\\(["\\nt])', {
        param($m)
        switch ($m.Groups[1].Value) { 'n' { "`n" } 't' { "`t" } default { $m.Groups[1].Value } }
    })
}

function Get-ModStrings($vanillaIds) {
    $strings = [ordered]@{}
    $sources = @{}

    $add = {
        param($id, $text, $where)
        if ($id -eq '!' -or $vanillaIds.Contains($id)) { return }
        if ($strings.Contains($id)) {
            if ($strings[$id] -ne $text) {
                Write-Warning "Id '$id' has different text in $($sources[$id]) and $where; keeping the first."
            }
            return
        }
        $strings[$id] = $text
        $sources[$id] = $where
    }

    $csFiles = Get-ChildItem -Path (Join-Path $repoRoot 'source') -Filter '*.cs' -Recurse |
        Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and $_.FullName -notmatch '\\[^\\]*Tests[^\\]*\\' }
    foreach ($file in $csFiles) {
        $content = [IO.File]::ReadAllText($file.FullName)
        # A regular (non-verbatim) C# string literal that starts with {=id}, plus any literals "+"-concatenated onto it.
        $literal = '"((?:[^"\\\r\n]|\\.)*)"'
        $pattern = '(?<![@$])"\{=([A-Za-z0-9_.\-]+)\}((?:[^"\\\r\n]|\\.)*)"((?:\s*\+\s*' + $literal + ')*)'
        foreach ($m in [regex]::Matches($content, $pattern)) {
            $text = $m.Groups[2].Value
            foreach ($part in [regex]::Matches($m.Groups[3].Value, $literal)) { $text += $part.Groups[1].Value }
            & $add $m.Groups[1].Value (ConvertFrom-CSharpLiteral $text) $file.Name
        }
    }

    $xmlFiles = Get-ChildItem -Path (Join-Path $repoRoot 'deploy\ModuleData') -Filter '*.xml' -File
    foreach ($file in $xmlFiles) {
        $xml = New-Object System.Xml.XmlDocument
        $xml.Load($file.FullName)
        foreach ($attr in $xml.SelectNodes('//@*')) {
            $m = [regex]::Match($attr.Value, '^\{=([A-Za-z0-9_.\-]+)\}(.*)$', 'Singleline')
            if ($m.Success) { & $add $m.Groups[1].Value $m.Groups[2].Value $file.Name }
        }
    }

    $sorted = [ordered]@{}
    $ids = [string[]]@($strings.Keys)
    [Array]::Sort($ids, [StringComparer]::Ordinal)
    foreach ($id in $ids) { $sorted[$id] = $strings[$id] }
    return $sorted
}

function Read-Translations([string]$path) {
    $existing = @{}
    if (Test-Path $path) {
        $xml = New-Object System.Xml.XmlDocument
        $xml.Load($path)
        foreach ($node in $xml.SelectNodes('/base/strings/string')) {
            # The comment after each entry holds the English the translation was made from.
            $comment = $node.NextSibling
            $source = if ($comment -and $comment.NodeType -eq 'Comment') { $comment.Value.Replace("`r`n", "`n") } else { $null }
            $existing[$node.GetAttribute('id')] = @{ Text = $node.GetAttribute('text'); Source = $source }
        }
    }
    return $existing
}

# XML comments can't contain "--" or end in "-", so the English is padded and the dashes split.
function ConvertTo-CommentText([string]$english) {
    return ' ' + $english.Replace('--', '- -').Replace('--', '- -') + ' '
}

function New-StringsXml([string]$languageId, $entries, $sources) {
    $settings = New-Object System.Xml.XmlWriterSettings
    $settings.Indent = $true
    $settings.IndentChars = '  '
    $settings.Encoding = New-Object System.Text.UTF8Encoding($true)
    $stream = New-Object System.IO.MemoryStream
    $writer = [System.Xml.XmlWriter]::Create($stream, $settings)
    $writer.WriteStartDocument()
    $writer.WriteStartElement('base')
    $writer.WriteAttributeString('xmlns', 'xsi', $null, 'http://www.w3.org/2001/XMLSchema-instance')
    $writer.WriteAttributeString('xmlns', 'xsd', $null, 'http://www.w3.org/2001/XMLSchema')
    $writer.WriteAttributeString('type', 'string')
    $writer.WriteStartElement('tags')
    $writer.WriteStartElement('tag')
    $writer.WriteAttributeString('language', $languageId)
    $writer.WriteEndElement()
    $writer.WriteEndElement()
    $writer.WriteStartElement('strings')
    foreach ($id in $entries.Keys) {
        $writer.WriteStartElement('string')
        $writer.WriteAttributeString('id', $id)
        $writer.WriteAttributeString('text', $entries[$id])
        $writer.WriteEndElement()
        if ($sources) { $writer.WriteComment((ConvertTo-CommentText $sources[$id])) }
    }
    $writer.WriteEndElement()
    $writer.WriteEndElement()
    $writer.WriteEndDocument()
    $writer.Flush()
    # Keep each English comment on the same line as its entry.
    $text = [Text.Encoding]::UTF8.GetString($stream.ToArray(), 3, $stream.Length - 3)
    $text = [regex]::Replace($text, '/>\r?\n\s*<!--', '/> <!--')
    return $settings.Encoding.GetPreamble() + [Text.Encoding]::UTF8.GetBytes($text)
}

function New-LanguageDataXml([string]$folder, [string]$languageId) {
    $text = "<?xml version=`"1.0`" encoding=`"utf-8`"?>`r`n" +
        "<LanguageData id=`"$languageId`">`r`n" +
        "  <LanguageFile xml_path=`"$folder/std_coop_strings_$folder.xml`" />`r`n" +
        "</LanguageData>`r`n"
    return (New-Object System.Text.UTF8Encoding($true)).GetPreamble() + [Text.Encoding]::UTF8.GetBytes($text)
}

$stale = New-Object System.Collections.Generic.List[string]
function Write-IfChanged([string]$path, [byte[]]$bytes) {
    if ((Test-Path $path) -and [Convert]::ToBase64String([IO.File]::ReadAllBytes($path)) -eq [Convert]::ToBase64String($bytes)) { return }
    $stale.Add($path.Substring($repoRoot.Length + 1))
    if ($Check) { return }
    New-Item -ItemType Directory -Force -Path (Split-Path $path) | Out-Null
    [IO.File]::WriteAllBytes($path, $bytes)
}

$outdated = New-Object System.Collections.Generic.List[string]
$modStrings = Get-ModStrings (Get-VanillaIds)
Write-Host "Found $($modStrings.Count) mod strings."

Write-IfChanged (Join-Path $languagesDir 'std_coop_strings.xml') (New-StringsXml 'English' $modStrings)

foreach ($folder in $languages.Keys) {
    $languageId = $languages[$folder]
    $stringsPath = Join-Path $languagesDir "$folder\std_coop_strings_$folder.xml"
    $existing = Read-Translations $stringsPath

    $entries = [ordered]@{}
    foreach ($id in $modStrings.Keys) {
        $english = $modStrings[$id]
        $old = $existing[$id]
        if ($old -and $old.Source -eq (ConvertTo-CommentText $english)) {
            $entries[$id] = $old.Text
        }
        else {
            # New string, or its English changed since it was translated: fall back to English until retranslated.
            if ($old -and $old.Source) { $outdated.Add("$folder/$id") }
            $entries[$id] = $english
        }
    }

    Write-IfChanged (Join-Path $languagesDir "$folder\language_data.xml") (New-LanguageDataXml $folder $languageId)
    Write-IfChanged $stringsPath (New-StringsXml $languageId $entries $modStrings)
}

if ($outdated.Count -gt 0) {
    Write-Warning "$($outdated.Count) translations were reset to English because their English text changed:"
    $outdated | Select-Object -First 50 | ForEach-Object { Write-Warning "  $_" }
}

if ($stale.Count -eq 0) {
    Write-Host 'Translation files are up to date.'
    exit 0
}

if ($Check) {
    Write-Host 'Out of date (run tools\localization\Sync-Translations.ps1):'
    $stale | ForEach-Object { Write-Host "  $_" }
    exit 1
}

Write-Host 'Updated:'
$stale | ForEach-Object { Write-Host "  $_" }
