param([Parameter(Mandatory)][string]$CuisineDll,
      [string]$GamePath = 'C:/Program Files (x86)/Steam/steamapps/common/Valheim',
      [ValidateSet('d3d11','vulkan')][string]$GraphicsApi = 'd3d11',
      [string]$SnowFixDll)
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('gw-soil-client-' + [guid]::NewGuid().ToString('N'))
dotnet build "$PSScriptRoot/Groundwork.GraphicsTests.csproj" -c Debug "-p:GamePath=$GamePath"
if ($LASTEXITCODE) { throw 'Graphics probe build failed.' }
New-Item -ItemType Directory -Path "$root/BepInEx/core","$root/BepInEx/plugins","$root/savedata" | Out-Null
foreach ($name in 'valheim_Data','MonoBleedingEdge') {
    New-Item -ItemType Junction -Path "$root/$name" -Target "$GamePath/$name" | Out-Null
}
Get-ChildItem -LiteralPath $GamePath -File | Where-Object {
    $_.Extension -eq '.dll' -or $_.Name -in 'valheim.exe','doorstop_config.ini','steam_appid.txt','UnityCrashHandler64.exe'
} | Copy-Item -Destination $root
Get-ChildItem -LiteralPath "$GamePath/BepInEx/core" -File | Copy-Item -Destination "$root/BepInEx/core"
Copy-Item -LiteralPath "$PSScriptRoot/../../bin/Debug/Groundwork.dll",$CuisineDll,"$PSScriptRoot/bin/Debug/net48/Groundwork.GraphicsTests.dll" -Destination "$root/BepInEx/plugins"
$snowFlag = ''
if ($SnowFixDll) {
    Copy-Item -LiteralPath $SnowFixDll -Destination "$root/BepInEx/plugins"
    $snowFlag = '-gw-expect-snow-fix'
}
$process = Start-Process -FilePath "$root/valheim.exe" -WorkingDirectory $root -WindowStyle Hidden -PassThru -ArgumentList "-batchmode -force-$GraphicsApi -gw-soil-probe $snowFlag -savedir `"$root/savedata`" -logFile `"$root/unity.log`" -screen-fullscreen 0 -screen-width 640 -screen-height 480"
Write-Host "Graphics probe: $root"
try {
    $deadline = (Get-Date).AddMinutes(4)
    do {
        Start-Sleep -Seconds 2
        $result = Select-String -LiteralPath "$root/BepInEx/LogOutput.log" -Pattern 'GW_SOIL_RENDER_(PASS|FAIL)' -ErrorAction SilentlyContinue
    } while (!$result -and !$process.HasExited -and (Get-Date) -lt $deadline)
    Select-String -LiteralPath "$root/BepInEx/LogOutput.log" -Pattern 'GW_SOIL_' | ForEach-Object Line
    if (!$result -or $result.Line -notmatch 'GW_SOIL_RENDER_PASS') { throw "Graphics probe failed. See $root" }
}
finally {
    if (!$process.HasExited -and !$process.WaitForExit(5000)) { $process.Kill(); $process.WaitForExit() }
    $process.Dispose()
}
