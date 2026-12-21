param(
    [switch]$SkipTests,
    [string]$OfflinePackages = ''
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dist = Join-Path $root 'dist'
$stage = Join-Path $dist 'stage'
$stageApp = Join-Path $stage 'app'
$stageReaders = Join-Path $stage 'readers'
$stageDocs = Join-Path $stage 'docs'

Push-Location $root
try {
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
        & dotnet build $csproj -c Release --no-restore
        if ($LASTEXITCODE -ne 0) { throw "Build failed: $project" }
    }

    if (-not $SkipTests) {
        Write-Host "=== Running DataBridge.Tests ==="
        $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
        $evidenceDir = Join-Path $env:TEMP "DataBridgeForAtas_Tests\run-$stamp"
        New-Item -ItemType Directory -Path $evidenceDir -Force | Out-Null
        $env:DATABRIDGE_TEST_EVIDENCE = $evidenceDir
        & dotnet (Join-Path $root 'Tests\bin\Release\net10.0-windows\DataBridge.Tests.dll') $root
        if ($LASTEXITCODE -ne 0) { throw "Tests failed. Evidence: $evidenceDir" }
        Write-Host "Test evidence written to: $evidenceDir"
    }

    Write-Host "=== Staging framework-dependent win-x64 release ==="
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
    New-Item -ItemType Directory -Path $stageApp, $stageReaders, $stageDocs -Force | Out-Null

    $publishArgs = @('-c', 'Release', '-r', 'win-x64', '--no-self-contained', '-o', $stageApp)
    if (-not [string]::IsNullOrWhiteSpace($OfflinePackages) -and (Test-Path -LiteralPath $OfflinePackages)) {
        $publishArgs += @('--source', $OfflinePackages)
    }

    & dotnet publish (Join-Path $root 'Host\Host.csproj') @publishArgs
    if ($LASTEXITCODE -ne 0) { throw 'Host publish failed.' }

    & dotnet publish (Join-Path $root 'Proxy\Proxy.csproj') @publishArgs
    if ($LASTEXITCODE -ne 0) { throw 'Proxy publish failed.' }

    Copy-Item -LiteralPath (Join-Path $root 'Reader\bin\Release\net10.0-windows\DataBridge.AtasReader.dll') -Destination $stageReaders -Force
    Copy-Item -LiteralPath (Join-Path $root 'ReaderX\bin\Release\net10.0\DataBridge.AtasReaderX.dll') -Destination $stageReaders -Force
    Copy-Item -Path (Join-Path $root 'docs\*') -Destination $stageDocs -Recurse -Force
    $licensePath = Join-Path $root 'LICENSE'
    if (Test-Path -LiteralPath $licensePath) {
        Copy-Item -LiteralPath $licensePath -Destination (Join-Path $stageDocs 'LICENSE.txt') -Force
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

    $isccCandidates = @(
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe',
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    )
    $iscc = $isccCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if ($iscc) {
        Write-Host "=== Compiling Inno Setup installer with $iscc ==="
        & $iscc (Join-Path $root 'installer\DataBridgeForAtas.iss')
        if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }
    } else {
        Write-Host "NOTE: Inno Setup 6 (ISCC.exe) not found. Stage is ready in dist\stage\."
        Write-Host "      Install Inno Setup 6 (e.g. 'winget install JRSoftware.InnoSetup') and re-run build-release.ps1 to compile dist\DataBridge-for-ATAS-Setup-1.0.0.exe."
    }

    Write-Host "=== Writing dist\SHA256SUMS.txt ==="
    $hashTargets = @()
    $hashTargets += Get-Item -LiteralPath (Join-Path $stageApp 'DataBridge.Host.exe'), (Join-Path $stageApp 'DataBridge.Host.dll'), (Join-Path $stageApp 'DataBridge.McpProxy.exe'), (Join-Path $stageApp 'DataBridge.McpProxy.dll')
    $hashTargets += Get-Item -LiteralPath (Join-Path $stageReaders 'DataBridge.AtasReader.dll'), (Join-Path $stageReaders 'DataBridge.AtasReaderX.dll')
    $installerExe = Join-Path $dist 'DataBridge-for-ATAS-Setup-1.0.0.exe'
    if (Test-Path -LiteralPath $installerExe) { $hashTargets += Get-Item -LiteralPath $installerExe }

    $sumLines = $hashTargets | ForEach-Object {
        $h = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $rel = $_.FullName.Substring($dist.Length).TrimStart('\')
        "$h  $rel"
    }
    Set-Content -LiteralPath (Join-Path $dist 'SHA256SUMS.txt') -Value $sumLines -Encoding UTF8
    Write-Host "Done."
    $sumLines | ForEach-Object { Write-Host "  $_" }
} finally {
    Pop-Location
}
