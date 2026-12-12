<#
.SYNOPSIS
    Regenerates the mod's translation files under deploy/ModuleData/Languages.

.DESCRIPTION
    Collects every localizable string the mod owns ({=id}English text in source/**/*.cs
    and deploy/ModuleData/*.xml, with an id starting str_coop_ or coop_), and writes:
      - Languages/std_coop_strings.xml           English reference (not loaded by the game)
      - Languages/<Lang>/language_data.xml       registers the file for that game language
      - Languages/<Lang>/std_coop_strings_<Lang>.xml
    Each entry is followed by a comment holding its English source. Translations are kept while that
    English is unchanged; new or changed strings get the English text, and removed ids are dropped.

.PARAMETER Check
    Write nothing; exit 1 when any file is out of date or an id has conflicting English.

.PARAMETER RepoRoot
    The repository to scan and update. Defaults to the one holding this script.
#>
[CmdletBinding()]
param(
    [switch]$Check,
    [string]$RepoRoot
)

$ErrorActionPreference = 'Stop'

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

function ConvertFrom-CSharpLiteral([string]$s) {
    return [regex]::Replace($s, '\\(["\\nt])', {
        param($m)
        switch ($m.Groups[1].Value) { 'n' { "`n" } 't' { "`t" } default { $m.Groups[1].Value } }
    })
}

# Other ids are vanilla's, which the game already translates.
function Test-ModId([string]$id) {
    return $id.StartsWith('str_coop_') -or $id.StartsWith('coop_')
}

# Yields an Id/Text/Where entry per mod string in source/**/*.cs, and a Conflict entry for any the scan can't read whole.
function Get-CSharpStrings([string]$repoRoot) {
    $csFiles = Get-ChildItem -Path (Join-Path $repoRoot 'source') -Filter '*.cs' -Recurse |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' -and $_.FullName -notmatch '[\\/][^\\/]*Tests[^\\/]*[\\/]' }
    # A regular (non-verbatim) C# string literal that starts with {=id}, plus any literals "+"-concatenated onto it.
    $literal = '"((?:[^"\\\r\n]|\\.)*)"'
    $pattern = '(?<![@$])"\{=([A-Za-z0-9_.\-]+)\}((?:[^"\\\r\n]|\\.)*)"((?:\s*\+\s*' + $literal + ')*)'
    $joined = New-Object regex '\G\s*\+'
    foreach ($file in $csFiles) {
        $content = [IO.File]::ReadAllText($file.FullName)
        $read = @{}
        foreach ($m in [regex]::Matches($content, $pattern)) {
            $tokenIndex = $m.Index + 1  # the "{=" after the opening quote
            $read[$tokenIndex] = $true
            if (-not (Test-ModId $m.Groups[1].Value)) { continue }
            if ($joined.IsMatch($content, $m.Index + $m.Length)) {
                [pscustomobject]@{ Conflict = "Id '$($m.Groups[1].Value)' in $($file.Name) is joined to a non-literal; the script would read only part of its text." }
            }
            $text = $m.Groups[2].Value
            foreach ($part in [regex]::Matches($m.Groups[3].Value, $literal)) { $text += $part.Groups[1].Value }
            [pscustomobject]@{ Id = $m.Groups[1].Value; Text = (ConvertFrom-CSharpLiteral $text); Where = $file.Name }
        }
        # Ids in $"..." or @"..." literals don't match the pattern above, so they would silently go untranslated.
        foreach ($token in [regex]::Matches($content, '\{=((?:str_coop_|coop_)[A-Za-z0-9_.\-]*)\}')) {
            if (-not $read.Contains($token.Index)) {
                [pscustomobject]@{ Conflict = "Id '$($token.Groups[1].Value)' in $($file.Name) is not in a plain string literal the script can read." }
            }
        }
    }
}

# Yields an Id/Text/Where entry per mod string in a deploy/ModuleData/*.xml attribute.
function Get-XmlStrings([string]$repoRoot) {
    $xmlFiles = Get-ChildItem -Path (Join-Path $repoRoot 'deploy/ModuleData') -Filter '*.xml' -File
    foreach ($file in $xmlFiles) {
        $xml = New-Object System.Xml.XmlDocument
        $xml.Load($file.FullName)
        foreach ($attr in $xml.SelectNodes('//@*')) {
            $m = [regex]::Match($attr.Value, '^\{=([A-Za-z0-9_.\-]+)\}(.*)$', 'Singleline')
            if ($m.Success -and (Test-ModId $m.Groups[1].Value)) {
                [pscustomobject]@{ Id = $m.Groups[1].Value; Text = $m.Groups[2].Value; Where = $file.Name }
            }
        }
    }
}

# Returns the mod's Strings (id => English, sorted by id) and the Conflicts that make them unreliable.
function Get-ModStrings([string]$repoRoot) {
    $strings = [ordered]@{}
    $sources = @{}
    $conflicts = New-Object System.Collections.Generic.List[string]
    foreach ($entry in @(Get-CSharpStrings $repoRoot) + @(Get-XmlStrings $repoRoot)) {
        if ($entry.Conflict) { $conflicts.Add($entry.Conflict); continue }
        if ($strings.Contains($entry.Id)) {
            if ($strings[$entry.Id] -ne $entry.Text) {
                $conflicts.Add("Id '$($entry.Id)' has different text in $($sources[$entry.Id]) and $($entry.Where).")
            }
            continue
        }
        $strings[$entry.Id] = $entry.Text
        $sources[$entry.Id] = $entry.Where
    }

    $sorted = [ordered]@{}
    $ids = [string[]]@($strings.Keys)
    [Array]::Sort($ids, [StringComparer]::Ordinal)
    foreach ($id in $ids) { $sorted[$id] = $strings[$id] }
    return @{ Strings = $sorted; Conflicts = $conflicts }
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
    # Replace doesn't rescan its own output, so "---" needs a second pass.
    return ' ' + $english.Replace('--', '- -').Replace('--', '- -') + ' '
}

# Returns the language file's Entries, keeping each translation whose English is unchanged,
# and the Outdated ids whose translation was reset to English.
function Merge-Translations($modStrings, $existing) {
    $entries = [ordered]@{}
    $outdated = New-Object System.Collections.Generic.List[string]
    foreach ($id in $modStrings.Keys) {
        $english = $modStrings[$id]
        $old = $existing[$id]
        if ($old -and $old.Source -eq (ConvertTo-CommentText $english)) {
            $entries[$id] = $old.Text
        }
        else {
            # New string, or its English changed since it was translated: fall back to English until retranslated.
            if ($old -and ($old.Source -or $old.Text -ne $english)) { $outdated.Add($id) }
            $entries[$id] = $english
        }
    }
    return @{ Entries = $entries; Outdated = $outdated }
}

function New-StringsXml([string]$languageId, $entries, $sources) {
    $settings = New-Object System.Xml.XmlWriterSettings
    $settings.Indent = $true
    $settings.IndentChars = '  '
    $settings.Encoding = New-Object System.Text.UTF8Encoding($true)
    # .gitattributes checks these files out as CRLF on every platform.
    $settings.NewLineChars = "`r`n"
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
    $preambleLength = $settings.Encoding.GetPreamble().Length
    $text = [Text.Encoding]::UTF8.GetString($stream.ToArray(), $preambleLength, $stream.Length - $preambleLength)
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

# Returns $true when the file is out of date; writes it unless $checkOnly.
function Write-IfChanged([string]$path, [byte[]]$bytes, [bool]$checkOnly) {
    if ((Test-Path $path) -and [Linq.Enumerable]::SequenceEqual([byte[]][IO.File]::ReadAllBytes($path), $bytes)) { return $false }
    if (-not $checkOnly) {
        New-Item -ItemType Directory -Force -Path (Split-Path $path) | Out-Null
        [IO.File]::WriteAllBytes($path, $bytes)
    }
    return $true
}

# Dot-sourcing only loads the functions, so tests can call them.
if ($MyInvocation.InvocationName -ne '.') {
    # Windows PowerShell leaves $PSScriptRoot empty in param defaults, so this can't be one.
    if (-not $RepoRoot) { $RepoRoot = Join-Path $PSScriptRoot '../..' }
    $repoRoot = (Resolve-Path $RepoRoot).Path
    $languagesDir = Join-Path $repoRoot 'deploy/ModuleData/Languages'

    $stale = New-Object System.Collections.Generic.List[string]
    $outdated = New-Object System.Collections.Generic.List[string]
    $scan = Get-ModStrings $repoRoot
    $modStrings = $scan.Strings
    $conflicts = $scan.Conflicts
    Write-Host "Found $($modStrings.Count) mod strings."

    if ($conflicts.Count -gt 0) {
        $conflicts | ForEach-Object { Write-Host $_ }
        throw "$($conflicts.Count) ids have conflicting English text or can't be read; give each text its own id in a plain string literal."
    }

    $referencePath = Join-Path $languagesDir 'std_coop_strings.xml'
    if (Write-IfChanged $referencePath (New-StringsXml 'English' $modStrings) $Check) { $stale.Add($referencePath) }

    foreach ($folder in $languages.Keys) {
        $languageId = $languages[$folder]
        $stringsPath = Join-Path $languagesDir "$folder/std_coop_strings_$folder.xml"
        $merged = Merge-Translations $modStrings (Read-Translations $stringsPath)
        foreach ($id in $merged.Outdated) { $outdated.Add("$folder/$id") }

        $languageDataPath = Join-Path $languagesDir "$folder/language_data.xml"
        if (Write-IfChanged $languageDataPath (New-LanguageDataXml $folder $languageId) $Check) { $stale.Add($languageDataPath) }
        if (Write-IfChanged $stringsPath (New-StringsXml $languageId $merged.Entries $modStrings) $Check) { $stale.Add($stringsPath) }
    }

    if ($outdated.Count -gt 0) {
        Write-Warning "$($outdated.Count) translations were reset to English because their English text changed or its comment is missing:"
        $outdated | Select-Object -First 50 | ForEach-Object { Write-Warning "  $_" }
    }

    if ($stale.Count -eq 0) {
        Write-Host 'Translation files are up to date.'
        exit 0
    }

    if ($Check) {
        Write-Host 'Out of date (run tools/localization/Sync-Translations.ps1):'
        $stale | ForEach-Object { Write-Host "  $($_.Substring($repoRoot.Length + 1))" }
        exit 1
    }

    Write-Host 'Updated:'
    $stale | ForEach-Object { Write-Host "  $($_.Substring($repoRoot.Length + 1))" }
}
