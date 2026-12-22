param(
    [Parameter(Mandatory = $true)][string]$RepoRoot,
    [Parameter(Mandatory = $true)][string]$StageDir,
    [string]$ReleaseDir = '',
    [string]$InstallerExe = '',
    [string]$SourceZip = '',
    [string]$ReleaseZip = '',
    [string]$IsccLogPath = '',
    [string]$ReportPath = ''
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

# Dependency-free PE Debug Directory reader (works on Windows PowerShell 5.1 and PowerShell 7+).
function Get-PeDebugTypes([byte[]]$Bytes) {
    $types = [System.Collections.Generic.List[int]]::new()
    if ($Bytes.Length -lt 64 -or $Bytes[0] -ne 0x4D -or $Bytes[1] -ne 0x5A) { return $types }
    $peOffset = [BitConverter]::ToInt32($Bytes, 0x3C)
    if ($peOffset -lt 0 -or ($peOffset + 24) -gt $Bytes.Length) { return $types }
    if ($Bytes[$peOffset] -ne 0x50 -or $Bytes[$peOffset + 1] -ne 0x45 -or $Bytes[$peOffset + 2] -ne 0 -or $Bytes[$peOffset + 3] -ne 0) { return $types }

    $numSections = [BitConverter]::ToUInt16($Bytes, $peOffset + 6)
    $optSize = [BitConverter]::ToUInt16($Bytes, $peOffset + 20)
    $optOffset = $peOffset + 24
    if (($optOffset + $optSize) -gt $Bytes.Length -or $optSize -lt 2) { return $types }

    $magic = [BitConverter]::ToUInt16($Bytes, $optOffset)
    # DataDirectory[6] (IMAGE_DIRECTORY_ENTRY_DEBUG) offset inside optional header:
    # PE32 (0x10B): 96 + 6*8 = 144; PE32+ (0x20B): 112 + 6*8 = 160
    $ddBase = if ($magic -eq 0x20B) { 112 } elseif ($magic -eq 0x10B) { 96 } else { return $types }
    $debugDirEntryOff = $optOffset + $ddBase + (6 * 8)
    if (($debugDirEntryOff + 8) -gt $Bytes.Length -or $debugDirEntryOff -ge ($optOffset + $optSize)) { return $types }

    $debugRva = [BitConverter]::ToUInt32($Bytes, $debugDirEntryOff)
    $debugSize = [BitConverter]::ToUInt32($Bytes, $debugDirEntryOff + 4)
    if ($debugRva -eq 0 -or $debugSize -lt 28) { return $types }

    $secBase = $optOffset + $optSize
    $fileOffset = -1
    for ($i = 0; $i -lt $numSections; $i++) {
        $sOff = $secBase + ($i * 40)
        if (($sOff + 40) -gt $Bytes.Length) { break }
        $virtSize = [BitConverter]::ToUInt32($Bytes, $sOff + 8)
        $virtAddr = [BitConverter]::ToUInt32($Bytes, $sOff + 12)
        $rawSize = [BitConverter]::ToUInt32($Bytes, $sOff + 16)
        $rawPtr = [BitConverter]::ToUInt32($Bytes, $sOff + 20)
        $span = [Math]::Max($virtSize, $rawSize)
        if ($debugRva -ge $virtAddr -and $debugRva -lt ($virtAddr + $span)) {
            $fileOffset = [int]($rawPtr + ($debugRva - $virtAddr))
            break
        }
    }
    if ($fileOffset -lt 0 -or ($fileOffset + $debugSize) -gt $Bytes.Length) { return $types }

    $count = [int][Math]::Floor($debugSize / 28)
    for ($j = 0; $j -lt $count; $j++) {
        $eOff = $fileOffset + ($j * 28)
        $entryType = [BitConverter]::ToInt32($Bytes, $eOff + 12)
        $types.Add($entryType)
    }
    return $types
}

$repoFull = (Resolve-Path -LiteralPath $RepoRoot).Path
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
if ([string]::IsNullOrWhiteSpace($ReportPath)) {
    $reportDir = Join-Path $env:TEMP 'DataBridgeForAtas_PrivacyScan'
    New-Item -ItemType Directory -Path $reportDir -Force | Out-Null
    $ReportPath = Join-Path $reportDir "scan-$stamp.json"
} else {
    $reportParent = Split-Path -Parent $ReportPath
    if (-not [string]::IsNullOrWhiteSpace($reportParent)) {
        New-Item -ItemType Directory -Path $reportParent -Force | Out-Null
    }
}

$tempWork = Join-Path $env:TEMP ("DataBridgeForAtas_PrivacyScan\work-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempWork -Force | Out-Null

# Runtime-derived dynamic local terms (never hardcoded in source).
$dynamicTerms = [System.Collections.Generic.List[string]]::new()
foreach ($candidate in @(
    $env:USERPROFILE,
    ($env:USERPROFILE -replace '\\', '/'),
    $repoFull,
    ($repoFull -replace '\\', '/')
)) {
    if (-not [string]::IsNullOrWhiteSpace($candidate) -and $candidate.Length -ge 4) {
        if (-not $dynamicTerms.Contains($candidate)) { $dynamicTerms.Add($candidate) }
    }
}
if (-not [string]::IsNullOrWhiteSpace($env:USERNAME) -and $env:USERNAME.Length -ge 3) {
    $dynamicTerms.Add($env:USERNAME)
}
if (-not [string]::IsNullOrWhiteSpace($env:COMPUTERNAME) -and $env:COMPUTERNAME.Length -ge 4) {
    $dynamicTerms.Add($env:COMPUTERNAME)
}

# Generic patterns assembled without committing any personal identifier.
$genericPatterns = @(
    @{ Name = 'win_users_path';      Regex = '(?i)[A-Za-z]:\\Users\\[^\\/:*?"<>|\r\n]+' },
    @{ Name = 'posix_users_path';    Regex = '(?i)[A-Za-z]:/Users/[^/\r\n]+' },
    @{ Name = 'onedrive_path';       Regex = '(?i)\\OneDrive\\' },
    @{ Name = 'gdrive_path';         Regex = '(?i)[A-Za-z]:\\My Drive\\' },
    @{ Name = 'workspace_exports';   Regex = '(?i)ATAS_Exports' },
    @{ Name = 'workspace_wrl';       Regex = '(?i)ATAS_WORK_WRL' },
    @{ Name = 'research_dir';        Regex = '(?i)TRADING_RESEARCH' },
    @{ Name = 'bearer_token';        Regex = 'Bearer\s+[A-Za-z0-9+/=_\-]{20,}' },
    @{ Name = 'github_classic_pat';  Regex = 'ghp_[A-Za-z0-9]{20,}' },
    @{ Name = 'github_fine_pat';     Regex = 'github_pat_[A-Za-z0-9_]{20,}' }
)

$forbiddenExt = @('.pdb', '.dbg', '.log', '.trx', '.user', '.dmp')
$forbiddenExact = @('web.config', 'config.json', 'host.lock', 'atas.datafeedscore.dll', 'utils.common.dll', 'system.drawing.common.dll', 'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'clrjit.dll')
$forbiddenWildcards = @('*staticwebassets*', 'atas.indicators*.dll', 'oft.*.dll')

$textExt = @('.md', '.html', '.txt', '.json', '.cs', '.csproj', '.props', '.targets', '.ps1', '.iss', '.gitignore')
$binaryExt = @('.dll', '.exe')

$managedOwnBinaries = @(
    'databridge.host.dll',
    'databridge.mcpproxy.dll',
    'databridge.atasreader.dll',
    'databridge.atasreaderx.dll'
)
$apphostStubBinaries = @(
    'databridge.host.exe',
    'databridge.mcpproxy.exe'
)
$allowedApphostPdb = 'D:\a\_work\1\s\src\runtime\artifacts\obj\win-x64.Release\corehost\apphost\standalone\apphost.pdb'

$findings = [System.Collections.Generic.List[object]]::new()
$scannedCounts = @{
    ForbiddenChecks = 0
    PeDebugChecks = 0
    ApphostStubChecks = 0
    BinaryScans = 0
    TextScans = 0
    IsccCompressedEntries = 0
}

function Add-Finding([string]$Scope, [string]$Category, [string]$Item, [string]$Rule) {
    $findings.Add([pscustomobject]@{
        scope    = $Scope
        category = $Category
        item     = $Item
        rule     = $Rule
    })
}

function Test-ForbiddenFileName([string]$Scope, [string]$Name, [string]$RelPath, [bool]$AllowXml) {
    $scannedCounts.ForbiddenChecks++
    $lower = $Name.ToLowerInvariant()
    $ext = [System.IO.Path]::GetExtension($lower)
    if ($forbiddenExt -contains $ext) {
        Add-Finding $Scope 'forbidden_extension' $RelPath "ext:$ext"
    }
    if (-not $AllowXml -and $ext -eq '.xml') {
        Add-Finding $Scope 'forbidden_extension' $RelPath 'ext:.xml'
    }
    if ($forbiddenExact -contains $lower) {
        Add-Finding $Scope 'forbidden_name' $RelPath "exact:$lower"
    }
    foreach ($wc in $forbiddenWildcards) {
        if ($lower -like $wc) {
            Add-Finding $Scope 'forbidden_name' $RelPath "pattern:$wc"
        }
    }
}

function Scan-Content([string]$Scope, [string]$RelPath, [string]$Content, [bool]$SkipGenericLiterals) {
    foreach ($term in $dynamicTerms) {
        $pattern = if ($term.Length -le 8 -and $term -match '^[A-Za-z0-9._\-]+$') {
            '(?i)(?<![A-Za-z0-9])' + [regex]::Escape($term) + '(?![A-Za-z0-9])'
        } else {
            '(?i)' + [regex]::Escape($term)
        }
        if ([regex]::IsMatch($Content, $pattern)) {
            Add-Finding $Scope 'dynamic_local_term' $RelPath 'matched_local_term'
        }
    }
    if (-not $SkipGenericLiterals) {
        foreach ($gp in $genericPatterns) {
            if ([regex]::IsMatch($Content, $gp.Regex)) {
                Add-Finding $Scope 'generic_private_pattern' $RelPath $gp.Name
            }
        }
    }
}

function Scan-File([string]$Scope, [string]$FullPath, [string]$RelPath, [bool]$IsManagedOwn, [bool]$IsApphostStub, [bool]$SkipGenericForSelf) {
    $ext = [System.IO.Path]::GetExtension($FullPath).ToLowerInvariant()
    if ($binaryExt -contains $ext) {
        $scannedCounts.BinaryScans++
        $bytes = [System.IO.File]::ReadAllBytes($FullPath)
        $ascii = [System.Text.Encoding]::ASCII.GetString($bytes)
        $utf16 = [System.Text.Encoding]::Unicode.GetString($bytes)
        Scan-Content $Scope $RelPath $ascii $false
        Scan-Content $Scope $RelPath $utf16 $false

        if ($IsManagedOwn) {
            $scannedCounts.PeDebugChecks++
            if ($ascii -match '(?i)\.pdb\b' -or $utf16 -match '(?i)\.pdb\b') {
                Add-Finding $Scope 'pe_pdb_string' $RelPath 'pdb_reference_in_binary'
            }
            foreach ($dbgType in (Get-PeDebugTypes $bytes)) {
                # 2 = IMAGE_DEBUG_TYPE_CODEVIEW, 19 = IMAGE_DEBUG_TYPE_PDBCHECKSUM
                if ($dbgType -eq 2 -or $dbgType -eq 19) {
                    $label = if ($dbgType -eq 2) { 'CodeView' } else { 'PdbChecksum' }
                    Add-Finding $Scope 'pe_debug_directory' $RelPath "entry:$label"
                }
            }
        } elseif ($IsApphostStub) {
            $scannedCounts.ApphostStubChecks++
            $pdbRefs = @([regex]::Matches($ascii, '[A-Za-z0-9_.\-\\/:]{0,160}\.pdb') | ForEach-Object { $_.Value } | Sort-Object -Unique)
            foreach ($ref in $pdbRefs) {
                if ($ref -ne $allowedApphostPdb) {
                    Add-Finding $Scope 'apphost_unexpected_pdb' $RelPath 'unexpected_pdb_reference'
                }
            }
            if ($utf16 -match '(?i)\.pdb\b') {
                Add-Finding $Scope 'apphost_unexpected_pdb' $RelPath 'unexpected_utf16_pdb_reference'
            }
        }
    } elseif ($textExt -contains $ext -or [string]::IsNullOrEmpty($ext)) {
        $scannedCounts.TextScans++
        $text = [System.IO.File]::ReadAllText($FullPath, [System.Text.Encoding]::UTF8)
        Scan-Content $Scope $RelPath $text $SkipGenericForSelf
    }
}

function Scan-Directory([string]$Scope, [string]$RootDir, [bool]$CheckOwnBinaries, [bool]$AllowXml, [bool]$IsSourceArchive) {
    $rootNorm = (Resolve-Path -LiteralPath $RootDir).Path.TrimEnd('\')
    foreach ($f in (Get-ChildItem -LiteralPath $rootNorm -Recurse -File)) {
        $rel = $f.FullName.Substring($rootNorm.Length).TrimStart('\')
        Test-ForbiddenFileName $Scope $f.Name $rel $AllowXml
        $lowerName = $f.Name.ToLowerInvariant()
        $isManaged = $CheckOwnBinaries -and ($managedOwnBinaries -contains $lowerName)
        $isApphost = $CheckOwnBinaries -and ($apphostStubBinaries -contains $lowerName)
        $skipGeneric = $IsSourceArchive -and ($rel.Replace('\', '/') -ieq 'scripts/Test-ReleasePrivacy.ps1')
        Scan-File $Scope $f.FullName $rel $isManaged $isApphost $skipGeneric
    }
}

try {
    # 1. Stage directory
    if (-not (Test-Path -LiteralPath $StageDir)) {
        throw "Stage directory not found: $StageDir"
    }
    Scan-Directory 'stage' $StageDir $true $false $false

    # 2. Release staging directory (if supplied)
    if (-not [string]::IsNullOrWhiteSpace($ReleaseDir) -and (Test-Path -LiteralPath $ReleaseDir)) {
        Scan-Directory 'release_dir' $ReleaseDir $true $false $false
    }

    # 3. Installer EXE raw scan + ISCC Compressing manifest
    if (-not [string]::IsNullOrWhiteSpace($InstallerExe)) {
        if (-not (Test-Path -LiteralPath $InstallerExe)) {
            throw "Installer EXE not found: $InstallerExe"
        }
        $instName = [System.IO.Path]::GetFileName($InstallerExe)
        Test-ForbiddenFileName 'installer_exe' $instName $instName $false
        Scan-File 'installer_exe' $InstallerExe $instName $false $false $false
    }
    if (-not [string]::IsNullOrWhiteSpace($IsccLogPath)) {
        if (-not (Test-Path -LiteralPath $IsccLogPath)) {
            throw "ISCC log not found: $IsccLogPath"
        }
        $logLines = Get-Content -LiteralPath $IsccLogPath
        foreach ($line in $logLines) {
            if ($line -match '^\s*Compressing:\s+(.+)$') {
                $entryPath = $matches[1].Trim()
                $scannedCounts.IsccCompressedEntries++
                $entryName = [System.IO.Path]::GetFileName($entryPath)
                Test-ForbiddenFileName 'installer_manifest' $entryName $entryName $false
            }
        }
        if ($scannedCounts.IsccCompressedEntries -eq 0) {
            Add-Finding 'installer_manifest' 'missing_entries' 'iscc.log' 'no_compressing_lines_found'
        }
    }

    # 4. Source ZIP extraction & scan
    if (-not [string]::IsNullOrWhiteSpace($SourceZip)) {
        if (-not (Test-Path -LiteralPath $SourceZip)) {
            throw "Source ZIP not found: $SourceZip"
        }
        $srcExtract = Join-Path $tempWork 'source'
        [System.IO.Compression.ZipFile]::ExtractToDirectory($SourceZip, $srcExtract)
        Scan-Directory 'source_zip' $srcExtract $false $true $true
    }

    # 5. Public-beta ZIP extraction & scan
    if (-not [string]::IsNullOrWhiteSpace($ReleaseZip)) {
        if (-not (Test-Path -LiteralPath $ReleaseZip)) {
            throw "Release ZIP not found: $ReleaseZip"
        }
        $relExtract = Join-Path $tempWork 'release'
        [System.IO.Compression.ZipFile]::ExtractToDirectory($ReleaseZip, $relExtract)
        Scan-Directory 'release_zip' $relExtract $true $false $false
    }

    $report = [ordered]@{
        utc             = [DateTime]::UtcNow.ToString('o')
        passed          = ($findings.Count -eq 0)
        findingCount    = $findings.Count
        counts          = $scannedCounts
        findings        = $findings
    }
    $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $ReportPath -Encoding UTF8

    Write-Host "Privacy scan complete: $($findings.Count) finding(s) | Managed PE checks=$($scannedCounts.PeDebugChecks) | Apphost checks=$($scannedCounts.ApphostStubChecks) | Binary=$($scannedCounts.BinaryScans) | Text=$($scannedCounts.TextScans) | ForbiddenChecks=$($scannedCounts.ForbiddenChecks) | ISCC entries=$($scannedCounts.IsccCompressedEntries)"
    Write-Host "Private scan report saved to: $ReportPath"
    if ($findings.Count -gt 0) {
        foreach ($item in $findings | Select-Object -First 20) {
            Write-Host "  FINDING [$($item.scope)] $($item.category) rule=$($item.rule) item=$($item.item)"
        }
        exit 1
    }
    exit 0
} finally {
    if (Test-Path -LiteralPath $tempWork) {
        Remove-Item -LiteralPath $tempWork -Recurse -Force -ErrorAction SilentlyContinue
    }
}
