param(
    [switch]$SkipTests,
    [switch]$AllowNoInstaller,
    [string]$OfflinePackages = ''
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$root = $PSScriptRoot
$propsPath = Join-Path $root 'Directory.Build.props'
[xml]$propsXml = Get-Content -LiteralPath $propsPath
$version = ($propsXml.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1).Trim()
if ([string]::IsNullOrWhiteSpace($version)) {
    throw "Could not determine <Version> from Directory.Build.props"
}

$dist = Join-Path $root 'dist'
$stage = Join-Path $dist 'stage'
$stageApp = Join-Path $stage 'app'
$stageReaders = Join-Path $stage 'readers'
$stageDocs = Join-Path $stage 'docs'
$releaseParent = Join-Path $dist 'release'
$releaseFolderName = "DataBridge-for-ATAS-$version"
$releaseDir = Join-Path $releaseParent $releaseFolderName
$installerName = "DataBridge-for-ATAS-Setup-$version.exe"
$installerExe = Join-Path $dist $installerName
$sourceZipName = "DataBridge-for-ATAS-$version-source.zip"
$sourceZip = Join-Path $dist $sourceZipName
$releaseZipName = "DataBridge-for-ATAS-$version-public-beta.zip"
$releaseZip = Join-Path $dist $releaseZipName
$releaseZipShaFile = "$releaseZip.sha256"

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$scanTempRoot = Join-Path $env:TEMP 'DataBridgeForAtas_PrivacyScan'
New-Item -ItemType Directory -Path $scanTempRoot -Force | Out-Null
$isccLog = Join-Path $scanTempRoot "iscc-$stamp.log"
$scanReport = Join-Path $scanTempRoot "scan-$stamp.json"

Push-Location $root
try {
    Write-Host "=== Preparing DataBridge for ATAS v$version ==="

    # Clean stale distribution artifacts so an old installer or ZIP can never be packaged.
    New-Item -ItemType Directory -Path $dist -Force | Out-Null
    foreach ($old in @(
        (Join-Path $dist 'DataBridge-for-ATAS-Setup-*.exe'),
        (Join-Path $dist 'DataBridge-for-ATAS-*-source.zip'),
        (Join-Path $dist 'DataBridge-for-ATAS-*-public-beta.zip'),
        (Join-Path $dist 'DataBridge-for-ATAS-*-public-beta.zip.sha256'),
        (Join-Path $dist 'SHA256SUMS.txt')
    )) {
        Get-Item -Path $old -ErrorAction SilentlyContinue | Remove-Item -Force
    }
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
    if (Test-Path -LiteralPath $releaseParent) { Remove-Item -LiteralPath $releaseParent -Recurse -Force }

    $releaseProps = @(
        '-p:Deterministic=true',
        '-p:ContinuousIntegrationBuild=true',
        '-p:DebugSymbols=false',
        '-p:DebugType=none',
        '-p:IncludeSourceRevisionInInformationalVersion=false'
    )

    $projects = @('Reader', 'ReaderX', 'Host', 'Proxy', 'Tests')
    foreach ($project in $projects) {
        $csproj = Join-Path $root "$project\$project.csproj"
        Write-Host "=== Restore & Build: $project ==="
        if (-not [string]::IsNullOrWhiteSpace($OfflinePackages) -and (Test-Path -LiteralPath $OfflinePackages)) {
            & dotnet restore $csproj --source $OfflinePackages --ignore-failed-sources
            if ($LASTEXITCODE -ne 0) { throw "Offline restore failed: $project" }
        } else {
            & dotnet restore $csproj
            if ($LASTEXITCODE -ne 0) { throw "Restore failed: $project" }
        }
        & dotnet build $csproj -c Release --no-restore @releaseProps
        if ($LASTEXITCODE -ne 0) { throw "Build failed: $project" }
    }

    if (-not $SkipTests) {
        Write-Host "=== Running DataBridge.Tests ==="
        $evidenceDir = Join-Path $env:TEMP "DataBridgeForAtas_Tests\run-$stamp"
        New-Item -ItemType Directory -Path $evidenceDir -Force | Out-Null
        $env:DATABRIDGE_TEST_EVIDENCE = $evidenceDir
        & dotnet (Join-Path $root 'Tests\bin\Release\net10.0-windows\DataBridge.Tests.dll') $root
        if ($LASTEXITCODE -ne 0) { throw "Tests failed. Evidence: $evidenceDir" }
        Write-Host "Test evidence written to: $evidenceDir"
    }

    Write-Host "=== Staging framework-dependent win-x64 release ==="
    New-Item -ItemType Directory -Path $stageApp, $stageReaders, $stageDocs -Force | Out-Null

    $publishArgs = @('-c', 'Release', '-r', 'win-x64', '--no-self-contained', '-o', $stageApp) + $releaseProps
    if (-not [string]::IsNullOrWhiteSpace($OfflinePackages) -and (Test-Path -LiteralPath $OfflinePackages)) {
        $publishArgs += @('--source', $OfflinePackages)
    }

    & dotnet publish (Join-Path $root 'Host\Host.csproj') @publishArgs
    if ($LASTEXITCODE -ne 0) { throw 'Host publish failed.' }

    & dotnet publish (Join-Path $root 'Proxy\Proxy.csproj') @publishArgs
    if ($LASTEXITCODE -ne 0) { throw 'Proxy publish failed.' }

    # Remove any accidental non-allowlisted outputs if an SDK target ever emits them, then enforce allowlist.
    Copy-Item -LiteralPath (Join-Path $root 'Reader\bin\Release\net10.0-windows\DataBridge.AtasReader.dll') -Destination $stageReaders -Force
    Copy-Item -LiteralPath (Join-Path $root 'ReaderX\bin\Release\net10.0\DataBridge.AtasReaderX.dll') -Destination $stageReaders -Force
    Copy-Item -Path (Join-Path $root 'docs\*') -Destination $stageDocs -Recurse -Force
    $licensePath = Join-Path $root 'LICENSE'
    if (Test-Path -LiteralPath $licensePath) {
        Copy-Item -LiteralPath $licensePath -Destination (Join-Path $stageDocs 'LICENSE.txt') -Force
    }

    Write-Host "=== Enforcing strict stage allowlists ==="
    $allowedApp = @(
        'DataBridge.Host.exe',
        'DataBridge.Host.dll',
        'DataBridge.Host.deps.json',
        'DataBridge.Host.runtimeconfig.json',
        'DataBridge.McpProxy.exe',
        'DataBridge.McpProxy.dll',
        'DataBridge.McpProxy.deps.json',
        'DataBridge.McpProxy.runtimeconfig.json',
        'ModelContextProtocol.dll',
        'ModelContextProtocol.Core.dll',
        'ModelContextProtocol.AspNetCore.dll',
        'Microsoft.Extensions.AI.Abstractions.dll'
    )
    $actualApp = @(Get-ChildItem -LiteralPath $stageApp -Recurse -File | ForEach-Object { $_.FullName.Substring($stageApp.Length).TrimStart('\') })
    $unexpectedApp = @($actualApp | Where-Object { $allowedApp -notcontains $_ })
    if ($unexpectedApp.Count -gt 0) {
        throw ("Unexpected file(s) in dist\stage\app: " + ($unexpectedApp -join ', '))
    }

    $allowedReaders = @('DataBridge.AtasReader.dll', 'DataBridge.AtasReaderX.dll')
    $actualReaders = @(Get-ChildItem -LiteralPath $stageReaders -Recurse -File | ForEach-Object { $_.FullName.Substring($stageReaders.Length).TrimStart('\') })
    $unexpectedReaders = @($actualReaders | Where-Object { $allowedReaders -notcontains $_ })
    if ($unexpectedReaders.Count -gt 0) {
        throw ("Unexpected file(s) in dist\stage\readers: " + ($unexpectedReaders -join ', '))
    }

    $allowedDocs = @(
        'COMPATIBILITY.md',
        'CONNECTION_GUIDE.html',
        'CONNECTION_GUIDE.md',
        'INSTALLER_INFO_AFTER.txt',
        'INSTALLER_INFO_BEFORE.txt',
        'LICENSE.txt',
        'PILOT_CHECKLIST.md',
        "RELEASE_NOTES_v$version.md",
        'USER_GUIDE.html',
        'USER_GUIDE.md'
    )
    $actualDocs = @(Get-ChildItem -LiteralPath $stageDocs -Recurse -File | ForEach-Object { $_.FullName.Substring($stageDocs.Length).TrimStart('\') })
    $unexpectedDocs = @($actualDocs | Where-Object { $allowedDocs -notcontains $_ })
    if ($unexpectedDocs.Count -gt 0) {
        throw ("Unexpected file(s) in dist\stage\docs: " + ($unexpectedDocs -join ', '))
    }

    Write-Host "=== Verifying framework-dependent outputs (no bundled .NET runtime) ==="
    $forbiddenRuntimeFiles = @('coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'clrjit.dll')
    $bundled = Get-ChildItem -LiteralPath $stage -Recurse -File | Where-Object { $forbiddenRuntimeFiles -contains $_.Name.ToLowerInvariant() }
    if ($bundled) {
        throw ("Bundled .NET runtime files found in stage: " + (($bundled | ForEach-Object { $_.FullName }) -join ', '))
    }

    $expectedFrameworks = @{
        'DataBridge.Host.runtimeconfig.json' = @('Microsoft.NETCore.App', 'Microsoft.AspNetCore.App')
        'DataBridge.McpProxy.runtimeconfig.json' = @('Microsoft.NETCore.App')
    }
    foreach ($rcName in $expectedFrameworks.Keys) {
        $rcPath = Join-Path $stageApp $rcName
        if (-not (Test-Path -LiteralPath $rcPath)) { throw "Missing runtimeconfig: $rcPath" }
        $rc = Get-Content -LiteralPath $rcPath -Raw | ConvertFrom-Json
        $fwNames = @()
        if ($rc.runtimeOptions.frameworks) {
            $fwNames = @($rc.runtimeOptions.frameworks | ForEach-Object { $_.name })
        } elseif ($rc.runtimeOptions.framework) {
            $fwNames = @($rc.runtimeOptions.framework.name)
        }
        if ($fwNames -contains 'Microsoft.WindowsDesktop.App') {
            throw "$rcName unexpectedly depends on Microsoft.WindowsDesktop.App!"
        }
        foreach ($req in $expectedFrameworks[$rcName]) {
            if ($fwNames -notcontains $req) {
                throw "$rcName is missing expected framework dependency $req (found: $($fwNames -join ', '))."
            }
        }
        if ($fwNames.Count -ne $expectedFrameworks[$rcName].Count) {
            throw "$rcName has unexpected extra framework dependencies: $($fwNames -join ', ')."
        }
        Write-Host "OK $rcName -> [$($fwNames -join ', ')]"
    }

    Write-Host "=== Creating matching GPL-3.0 source archive ==="
    $sourceStage = Join-Path $scanTempRoot "src-stage-$stamp"
    if (Test-Path -LiteralPath $sourceStage) { Remove-Item -LiteralPath $sourceStage -Recurse -Force }
    New-Item -ItemType Directory -Path $sourceStage -Force | Out-Null
    $rootFiles = @('.gitignore', 'Directory.Build.props', 'LICENSE', 'README.md', 'build-release.ps1')
    foreach ($rf in $rootFiles) {
        $srcFile = Join-Path $root $rf
        if (Test-Path -LiteralPath $srcFile) {
            Copy-Item -LiteralPath $srcFile -Destination $sourceStage -Force
        }
    }
    $sourceDirs = @('docs', 'History', 'Host', 'installer', 'Proxy', 'Reader', 'ReaderX', 'scripts', 'Shared', 'Tests')
    foreach ($sd in $sourceDirs) {
        $dirFull = Join-Path $root $sd
        if (-not (Test-Path -LiteralPath $dirFull)) { continue }
        foreach ($file in (Get-ChildItem -LiteralPath $dirFull -Recurse -File)) {
            $rel = $file.FullName.Substring($root.Length).TrimStart('\')
            if ($rel -match '(^|\\)(bin|obj|dist|evidence|\.git)(\\|$)') { continue }
            if ($file.Extension -in @('.user', '.pdb', '.dbg', '.log', '.trx')) { continue }
            $destFile = Join-Path $sourceStage $rel
            New-Item -ItemType Directory -Path (Split-Path -Parent $destFile) -Force | Out-Null
            Copy-Item -LiteralPath $file.FullName -Destination $destFile -Force
        }
    }
    try {
        [System.IO.Compression.ZipFile]::CreateFromDirectory($sourceStage, $sourceZip)
    } finally {
        Remove-Item -LiteralPath $sourceStage -Recurse -Force -ErrorAction SilentlyContinue
    }
    Write-Host "Created source archive: $sourceZipName"

    $isccCandidates = @(
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe',
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    )
    $iscc = $isccCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if ($iscc) {
        Write-Host "=== Compiling Inno Setup installer with $iscc ==="
        & $iscc "/DAppVersion=$version" (Join-Path $root 'installer\DataBridgeForAtas.iss') 2>&1 | Tee-Object -FilePath $isccLog | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed; see $isccLog" }
        if (-not (Test-Path -LiteralPath $installerExe)) { throw "Expected installer missing: $installerExe" }
        Write-Host "Compiled installer: $installerName (log: $isccLog)"
    } elseif ($AllowNoInstaller) {
        Write-Host "NOTE: Inno Setup 6 (ISCC.exe) not found and -AllowNoInstaller set; skipping installer & public-beta ZIP."
    } else {
        throw "Inno Setup 6 (ISCC.exe) not found. Install Inno Setup 6 before building a release package (or pass -AllowNoInstaller for stage-only builds)."
    }

    if (Test-Path -LiteralPath $installerExe) {
        Write-Host "=== Assembling recipient release folder & public-beta ZIP ==="
        New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null
        Copy-Item -LiteralPath $installerExe -Destination $releaseDir -Force
        Copy-Item -LiteralPath $sourceZip -Destination $releaseDir -Force
        Copy-Item -LiteralPath (Join-Path $stageDocs 'LICENSE.txt') -Destination $releaseDir -Force
        Copy-Item -LiteralPath (Join-Path $stageDocs "RELEASE_NOTES_v$version.md") -Destination (Join-Path $releaseDir 'RELEASE_NOTES.md') -Force
        Copy-Item -LiteralPath (Join-Path $stageDocs 'COMPATIBILITY.md') -Destination $releaseDir -Force
        Copy-Item -LiteralPath (Join-Path $stageDocs 'CONNECTION_GUIDE.html') -Destination $releaseDir -Force
        Copy-Item -LiteralPath (Join-Path $stageDocs 'USER_GUIDE.html') -Destination $releaseDir -Force
        Copy-Item -LiteralPath (Join-Path $stageDocs 'PILOT_CHECKLIST.md') -Destination $releaseDir -Force

        $recipientLines = Get-ChildItem -LiteralPath $releaseDir -File | Sort-Object Name | ForEach-Object {
            $h = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            "$h  $($_.Name)"
        }
        Set-Content -LiteralPath (Join-Path $releaseDir 'SHA256SUMS.txt') -Value $recipientLines -Encoding UTF8

        [System.IO.Compression.ZipFile]::CreateFromDirectory($releaseDir, $releaseZip)
        $zipHash = (Get-FileHash -LiteralPath $releaseZip -Algorithm SHA256).Hash.ToLowerInvariant()
        Set-Content -LiteralPath $releaseZipShaFile -Value "$zipHash  $releaseZipName" -Encoding UTF8
        Write-Host "Created public-beta ZIP: $releaseZipName"
    }

    Write-Host "=== Writing dist\SHA256SUMS.txt ==="
    $hashTargets = @()
    $hashTargets += Get-Item -LiteralPath (Join-Path $stageApp 'DataBridge.Host.exe'), (Join-Path $stageApp 'DataBridge.Host.dll'), (Join-Path $stageApp 'DataBridge.McpProxy.exe'), (Join-Path $stageApp 'DataBridge.McpProxy.dll')
    $hashTargets += Get-Item -LiteralPath (Join-Path $stageReaders 'DataBridge.AtasReader.dll'), (Join-Path $stageReaders 'DataBridge.AtasReaderX.dll')
    $hashTargets += Get-Item -LiteralPath $sourceZip
    if (Test-Path -LiteralPath $installerExe) { $hashTargets += Get-Item -LiteralPath $installerExe }
    if (Test-Path -LiteralPath $releaseZip) { $hashTargets += Get-Item -LiteralPath $releaseZip }

    $sumLines = $hashTargets | ForEach-Object {
        $h = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $rel = $_.FullName.Substring($dist.Length).TrimStart('\')
        "$h  $rel"
    }
    Set-Content -LiteralPath (Join-Path $dist 'SHA256SUMS.txt') -Value $sumLines -Encoding UTF8

    Write-Host "=== Running automated release privacy scan ==="
    $scanScript = Join-Path $root 'scripts\Test-ReleasePrivacy.ps1'
    $scanArgs = @{
        RepoRoot   = $root
        StageDir   = $stage
        SourceZip  = $sourceZip
        ReportPath = $scanReport
    }
    if (Test-Path -LiteralPath $releaseDir) { $scanArgs.ReleaseDir = $releaseDir }
    if (Test-Path -LiteralPath $installerExe) { $scanArgs.InstallerExe = $installerExe }
    if (Test-Path -LiteralPath $isccLog) { $scanArgs.IsccLogPath = $isccLog }
    if (Test-Path -LiteralPath $releaseZip) { $scanArgs.ReleaseZip = $releaseZip }
    & $scanScript @scanArgs
    if ($LASTEXITCODE -ne 0) { throw "Release privacy scan failed! See private report: $scanReport" }

    Write-Host "Done."
    $sumLines | ForEach-Object { Write-Host "  $_" }
} finally {
    Pop-Location
}
