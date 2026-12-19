param(
    [Parameter(Mandatory)][string]$Plugins,
    [string]$CraftFrom = "$PSScriptRoot/../../../craftfromcontainer",
    [ValidateSet('Debug','Release')][string]$Configuration = 'Debug'
)
$ErrorActionPreference = 'Stop'
$project = (Resolve-Path "$PSScriptRoot/../..").Path
$gt = Join-Path $project 'GameTest'
. (Join-Path $gt 'tools/Scenario.ps1')
$dlls = @("$project/bin/$Configuration/Groundwork.dll", "$PSScriptRoot/bin/$Configuration/net48/Groundwork.NativeTests.dll",
    "$CraftFrom/bin/$Configuration/net48/CraftFrom.dll", "$CraftFrom/Tests/bin/$Configuration/net48/CraftFrom.Tests.dll")
foreach ($name in 'PathOfValheiman.dll','Jotunn.dll') {
    $files = @(Get-ChildItem -LiteralPath $Plugins -File -Recurse -Filter $name)
    if ($files.Count -ne 1) { throw "Expected exactly one $name under $Plugins" }
    $dlls += $files[0].FullName
}
$session = Enter-ValheimScenario -GameTest $gt -Name GroundworkPoV -Mode Server -Native
$process = $null
try {
    $runtime = $session.Server
    $log = Join-Path $session.LogRoot 'Server'
    $save = Join-Path $session.SaveRoot 'Server'
    if (Get-ChildItem -LiteralPath "$runtime/BepInEx/plugins" -Force) { throw 'Unexpected server plugins' }
    Copy-Item -LiteralPath $dlls -Destination "$runtime/BepInEx/plugins"
    Get-FileHash -LiteralPath $dlls | Format-List Hash, Path | Out-File "$log/inputs.txt"
    $config = "$runtime/BepInEx/config/Groundwork"
    [void][IO.Directory]::CreateDirectory($config)
    Set-Content "$config/Groundwork.yml" -Encoding ascii -Value @(
        'Hoe:', '  raise_v2:', '    cost: {Stone: 2}', '    range:',
        '      enabled: true', '      min: 1', '      max: 5', '      default: 5', '      materialCostFactor: 1',
        'Cultivator:', '  cultivate_v2:', '    cost: {Stone: 2}', '    range:',
        '      enabled: true', '      min: 1', '      max: 5', '      default: 5', '      materialCostFactor: 0')
    Set-Content "$config/cultivation.yml" -Encoding ascii -Value @('- prefab: RaspberryBush', '  seedDropChance: 1, 1')
    $arguments = @('-batchmode','-nographics','-nosound','-public','0','-port',$session.Port,
        '-name','GWPoV','-world','Integration','-password',[guid]::NewGuid().ToString('N'),
        '-savedir',('"' + $save + '"'),'-logFile',('"' + $log + '\unity.log"'),'-cfc-groundwork-only','-gw-pov')
    $process = Start-Process -FilePath "$runtime/valheim_server.exe" -WorkingDirectory $runtime -ArgumentList $arguments -WindowStyle Hidden -PassThru
    $output = "$runtime/BepInEx/LogOutput.log"
    $until = [DateTime]::UtcNow.AddMinutes(3)
    do {
        Start-Sleep -Milliseconds 500
        if (Test-Path -LiteralPath $output) {
            $lines = Get-Content -LiteralPath $output
            if ($lines -match 'GW_CFC_SUITE_PASS|GW_POV_FAILED|GW_CFC_SKIPPED') {
                $lines | Select-String 'GW_CFC_(PASS|SUITE_PASS|FAIL|SKIPPED)|GW_POV|Building interrupted'
                if ($lines -match 'GW_CFC_SUITE_PASS 4 ' -and !($lines -match 'GW_CFC_FAIL|Building interrupted|Exception:')) { return }
                break
            }
        }
    } while (!$process.HasExited -and [DateTime]::UtcNow -lt $until)
    throw "Groundwork integration checks did not pass. See $log"
} finally {
    try {
        if ($process) {
            if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
            $process.Dispose()
        }
        if (Test-Path -LiteralPath "$runtime/BepInEx/LogOutput.log") {
            Copy-Item -LiteralPath "$runtime/BepInEx/LogOutput.log" -Destination "$log/integration.log"
        }
    } finally { Exit-ValheimScenario -Session $session }
}
