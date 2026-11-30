param([string]$DistributionDirectory)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$unityRoot = Join-Path $projectRoot 'SpatialPositionRelation'
$qtRoot = Join-Path $projectRoot 'Spatial_Qt/SpatialPositionRelation'
$qtBuild = Join-Path $qtRoot 'build/Release'
$unityExe = 'D:\Software\Unity\2022.3.62f3\Editor\Unity.exe'
$qtBin = 'D:\Software\QT\6.12.0\mingw_64\bin'
$mingwBin = 'D:\Software\QT\Tools\mingw1310_64\bin'
$cmakeExe = 'D:\Software\QT\Tools\CMake_64\bin\cmake.exe'
$deployExe = Join-Path $qtBin 'windeployqt.exe'
$releaseRoot = if ($DistributionDirectory) { [IO.Path]::GetFullPath($DistributionDirectory) } else { Join-Path $projectRoot 'dist' }
$archiveRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot '归档')).TrimEnd('\', '/')
$releaseRoot = [IO.Path]::GetFullPath($releaseRoot).TrimEnd('\', '/')
if ($releaseRoot.Equals($archiveRoot, [StringComparison]::OrdinalIgnoreCase) -or
    $releaseRoot.StartsWith($archiveRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Release output must be outside the archive. Default: $projectRoot\dist"
}
$evidenceRoot = Join-Path $qtRoot 'build/logs'

$stamp = Get-Date -Format 'yyyyMMdd_HHmmss_fff'
New-Item -ItemType Directory -Force -Path $evidenceRoot | Out-Null
$buildTemp = Join-Path $qtRoot 'build/temp'
New-Item -ItemType Directory -Force -Path $buildTemp | Out-Null
$env:TEMP = $env:TMP = $buildTemp
$env:PATH = "$mingwBin;$qtBin;D:\Software\QT\Tools\CMake_64\bin;$env:PATH"
$env:CMAKE_GENERATOR = 'MinGW Makefiles'

foreach ($tool in @($unityExe, $cmakeExe, $deployExe)) {
    if (-not (Test-Path -LiteralPath $tool)) { throw "Required build tool is missing: $tool" }
}

$releaseExe = Join-Path $releaseRoot 'SpatialPositionRelation.exe'
if (Test-Path -LiteralPath $releaseRoot) {
    $unexpected = @(Get-ChildItem -Force -LiteralPath $releaseRoot | Where-Object { $_.FullName -ne $releaseExe -or $_.PSIsContainer })
    if ($unexpected.Count) { throw "Single-file output directory contains other items: $releaseRoot" }
}

$distRoot = Join-Path $qtRoot "build/release-payload/$stamp"

function Invoke-CapturedProcess {
    param(
        [string]$Name,
        [string]$Program,
        [string[]]$Arguments,
        [string]$WorkingDirectory,
        [string]$LogPath
    )
    $stdoutPath = "$LogPath.stdout"
    $stderrPath = "$LogPath.stderr"
    # Start-Process joins the array without quoting individual arguments.
    $quotedArguments = ($Arguments | ForEach-Object {
        if ($_ -match '\s') { '"' + ($_ -replace '(\\+)$', '$1$1') + '"' } else { $_ }
    }) -join ' '
    $process = Start-Process -FilePath $Program -ArgumentList $quotedArguments -WorkingDirectory $WorkingDirectory `
        -Wait -PassThru -WindowStyle Hidden -RedirectStandardOutput $stdoutPath -RedirectStandardError $stderrPath
    $lines = @("STEP=$Name", "EXIT_CODE=$($process.ExitCode)")
    if (Test-Path -LiteralPath $stdoutPath) { $lines += Get-Content -LiteralPath $stdoutPath }
    if (Test-Path -LiteralPath $stderrPath) { $lines += Get-Content -LiteralPath $stderrPath }
    $lines | Set-Content -LiteralPath $LogPath -Encoding utf8
    if ($process.ExitCode -ne 0) { throw "$Name failed with exit code $($process.ExitCode). Log: $LogPath" }
}

$nativeLog = Join-Path $evidenceRoot "native7dof-$stamp.log"
& (Join-Path $unityRoot 'Native7Dof/build-native.ps1') -Verify *> $nativeLog

$testLog = Join-Path $evidenceRoot "unity-algorithm-tests-$stamp.log"
Invoke-CapturedProcess 'Unity occlusion algorithm checks' $unityExe @(
    '-batchmode', '-nographics', '-quit', '-projectPath', $unityRoot,
    '-executeMethod', 'SpatialAlgorithmSelfTest.RunBatch', '-logFile', $testLog
) $unityRoot (Join-Path $evidenceRoot "unity-algorithm-run-$stamp.log")
if (-not (Select-String -LiteralPath $testLog -Pattern 'SPATIAL_ALGORITHM_TESTS_OK' -Quiet)) {
    throw "Unity algorithm test sentinel is missing. Log: $testLog"
}

$unityBuildLog = Join-Path $evidenceRoot "unity-player-$stamp.log"
Invoke-CapturedProcess 'Unity Windows x64 Player build' $unityExe @(
    '-batchmode', '-nographics', '-quit', '-projectPath', $unityRoot, '-buildTarget', 'Win64',
    '-executeMethod', 'SpatialSceneBuilder.BuildWindowsPlayer', '-logFile', $unityBuildLog
) $unityRoot (Join-Path $evidenceRoot "unity-player-run-$stamp.log")
if (-not (Select-String -LiteralPath $unityBuildLog -Pattern 'SPATIAL_PLAYER_BUILD_OK' -Quiet)) {
    throw "Unity Player build sentinel is missing. Log: $unityBuildLog"
}

$qtConfigureLog = Join-Path $evidenceRoot "qt-configure-$stamp.log"
Invoke-CapturedProcess 'Qt Release configure' $cmakeExe @(
    '-G', 'MinGW Makefiles', '-S', $qtRoot, '-B', $qtBuild, '-DCMAKE_BUILD_TYPE=Release',
    "-DCMAKE_PREFIX_PATH=D:\Software\QT\6.12.0\mingw_64"
) $projectRoot $qtConfigureLog

$qtBuildLog = Join-Path $evidenceRoot "qt-release-$stamp.log"
Invoke-CapturedProcess 'Qt Release build' $cmakeExe @('--build', $qtBuild, '--parallel', '4') $projectRoot $qtBuildLog

$qtExe = Join-Path $qtBuild 'SpatialPositionRelation.exe'
if (-not (Test-Path -LiteralPath $qtExe)) { throw "Qt executable is missing: $qtExe" }
New-Item -ItemType Directory -Force -Path $distRoot | Out-Null
Copy-Item -LiteralPath $qtExe -Destination (Join-Path $distRoot 'SpatialPositionRelation.exe') -Force
Invoke-CapturedProcess 'Qt runtime deployment' $deployExe @(
    '--release', '--compiler-runtime', '--dir', $distRoot, (Join-Path $distRoot 'SpatialPositionRelation.exe')
) $projectRoot (Join-Path $evidenceRoot "qt-deploy-$stamp.log")

$unityBuildRoot = Join-Path $unityRoot 'Build/Windows'
$unityDistRoot = Join-Path $distRoot 'Unity'
if (-not (Test-Path -LiteralPath (Join-Path $unityBuildRoot 'SpatialUnity.exe'))) {
    throw "Unity Player is missing: $unityBuildRoot"
}
New-Item -ItemType Directory -Force -Path $unityDistRoot | Out-Null
Copy-Item -Path (Join-Path $unityBuildRoot '*') -Destination $unityDistRoot -Recurse -Force
New-Item -ItemType Directory -Force -Path (Join-Path $distRoot 'config') | Out-Null
Copy-Item -LiteralPath (Join-Path $qtRoot 'config/default_config.json') `
    -Destination (Join-Path $distRoot 'config/default_config.json') -Force
function Get-ReleaseSha256([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '')
    } finally {
        $sha.Dispose()
        $stream.Dispose()
    }
}

$launcher = Join-Path $qtRoot 'build/ReleaseLauncher.exe'
Invoke-CapturedProcess 'Single-file Windows launcher build' (Join-Path $mingwBin 'g++.exe') @(
    '-std=c++17', '-O2', '-Wall', '-Wextra', '-municode', '-mwindows', '-static',
    (Join-Path $PSScriptRoot 'ReleaseLauncher.cpp'), '-o', $launcher, '-lshell32'
) $projectRoot (Join-Path $evidenceRoot "release-launcher-$stamp.log")

& (Join-Path $PSScriptRoot 'Pack-Release.ps1') -PayloadDirectory $distRoot -Launcher $launcher `
    -Output $releaseExe -Inventory (Join-Path $evidenceRoot "payload-$stamp.csv")

@(
    "BUILD_COMPLETE_UTC=$([DateTime]::UtcNow.ToString('o'))",
    "Build=$stamp",
    "ReleaseExe=$releaseExe",
    "ReleaseSHA256=$(Get-ReleaseSha256 $releaseExe)",
    "QtExe=$(Join-Path $distRoot 'SpatialPositionRelation.exe')",
    "QtSHA256=$(Get-ReleaseSha256 (Join-Path $distRoot 'SpatialPositionRelation.exe'))",
    "UnityExe=$(Join-Path $unityDistRoot 'SpatialUnity.exe')",
    "UnitySHA256=$(Get-ReleaseSha256 (Join-Path $unityDistRoot 'SpatialUnity.exe'))",
    "DefaultConfigSHA256=$(Get-ReleaseSha256 (Join-Path $distRoot 'config/default_config.json'))",
    "UnityAlgorithmLog=$testLog",
    "UnityPlayerLog=$unityBuildLog",
    "QtBuildLog=$qtBuildLog",
    "Native7DofLog=$nativeLog"
) | Set-Content -LiteralPath (Join-Path $evidenceRoot "build-summary-$stamp.log") -Encoding utf8
Write-Output "Build completed. Launch: $releaseExe"
