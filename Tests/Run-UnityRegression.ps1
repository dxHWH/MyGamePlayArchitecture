[CmdletBinding()]
param(
    [string]$UnityPath,
    [string]$OutputDirectory,
    [string]$EntryPoint = 'GameplayRegression.RunPlayMode',
    [switch]$Wait,
    [int]$TimeoutMinutes = 20
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
if (-not $UnityPath) {
    $versionLine = Get-Content -LiteralPath (Join-Path $projectRoot 'ProjectSettings/ProjectVersion.txt') |
        Where-Object { $_ -match '^m_EditorVersion: ' } | Select-Object -First 1
    $version = $versionLine.Substring('m_EditorVersion: '.Length).Trim()
    $UnityPath = Join-Path $env:ProgramFiles "Unity/Hub/Editor/$version/Editor/Unity.exe"
}
if (-not (Test-Path -LiteralPath $UnityPath -PathType Leaf)) {
    throw "Unity Editor was not found: $UnityPath. Supply -UnityPath explicitly."
}
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path ([IO.Path]::GetTempPath()) ('GameplayRegression-' + [Guid]::NewGuid().ToString('N'))
}
if (Test-Path -LiteralPath $OutputDirectory) {
    throw "OutputDirectory must be new, to avoid modifying another project: $OutputDirectory"
}
$validationRoot = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $validationRoot | Out-Null
foreach ($directory in @('Assets', 'Packages', 'ProjectSettings')) {
    Copy-Item -LiteralPath (Join-Path $projectRoot $directory) -Destination $validationRoot -Recurse
}
$editorTests = Join-Path $validationRoot 'Assets/Editor/GameplayRegression'
$runtimeTests = Join-Path $validationRoot 'Assets/GameplayRegressionRuntime'
New-Item -ItemType Directory -Path $editorTests, $runtimeTests -Force | Out-Null
Copy-Item -Path (Join-Path $PSScriptRoot 'Unity/Editor/*.cs') -Destination $editorTests
Copy-Item -Path (Join-Path $PSScriptRoot 'Unity/Runtime/*.cs') -Destination $runtimeTests

$logPath = Join-Path $validationRoot 'unity-regression.log'
$arguments = @('-batchmode', '-nographics', '-projectPath', ('"' + $validationRoot + '"'),
    '-executeMethod', $EntryPoint, '-logFile', ('"' + $logPath + '"'))
$resultName = if ($EntryPoint -eq 'GameplayStartupRegression.RunPlayMode') { 'gameplay-startup-results.txt' } elseif ($EntryPoint -eq 'CombatRegression.RunPlayMode') { 'combat-regression-results.txt' } else { 'gameplay-regression-results.txt' }
$unityProcess = Start-Process -FilePath $UnityPath -ArgumentList $arguments -WindowStyle Hidden -PassThru
[pscustomobject]@{
    ProcessId = $unityProcess.Id
    Project = $validationRoot
    Log = $logPath
    Results = Join-Path $validationRoot $resultName
} | Format-List

if ($Wait) {
    $deadline = [DateTime]::UtcNow.AddMinutes($TimeoutMinutes)
    while (-not $unityProcess.WaitForExit(1000)) {
        if ([DateTime]::UtcNow -ge $deadline) {
            Stop-Process -Id $unityProcess.Id
            throw "Validation exceeded $TimeoutMinutes minutes. See $logPath"
        }
    }
    $resultPath = Join-Path $validationRoot $resultName
    if (Test-Path -LiteralPath $resultPath) { Get-Content -LiteralPath $resultPath }
    if ($unityProcess.ExitCode -ne 0) {
        throw "Unity validation failed with exit code $($unityProcess.ExitCode). See $logPath"
    }
    if (-not (Test-Path -LiteralPath $resultPath)) {
        throw "Unity exited without a regression result. See $logPath"
    }
}
