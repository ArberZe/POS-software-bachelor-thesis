[CmdletBinding()]
param([ValidateSet('Simulation','Test')][string]$Mode='Simulation',[switch]$NoBrowser)
$ErrorActionPreference='Stop'
$root=$PSScriptRoot
$exe=Join-Path $root 'artifacts/ThesisPOS-0.1.0-candidate-win-x64/app/ThesisPos.exe'
if(Test-Path -LiteralPath (Join-Path $root 'app/ThesisPos.exe')){$exe=Join-Path $root 'app/ThesisPos.exe'}
if(-not(Test-Path -LiteralPath $exe)) { throw 'Build the release first: powershell -File scripts/build-release.ps1' }
$port=if($Mode -eq 'Simulation'){5187}else{5188}
$taskData=Join-Path $env:LOCALAPPDATA 'ThesisPOS'
$ready=$false
try {$ready=(Invoke-WebRequest -Uri "http://127.0.0.1:$port/Login" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200} catch {}
if(-not $ready) {
    New-Item -ItemType Directory -Path $taskData -Force | Out-Null
    $argsForApp=@("--Leva:Mode=$Mode",('--Leva:DataRoot="'+$taskData+'"'))
    $appProcess=Start-Process -FilePath $exe -ArgumentList $argsForApp -WorkingDirectory (Split-Path -Parent $exe) -WindowStyle Hidden -RedirectStandardOutput (Join-Path $taskData "$Mode-host.log") -RedirectStandardError (Join-Path $taskData "$Mode-errors.log") -PassThru
    for($attempt=0;$attempt -lt 30;$attempt++) {
        if($appProcess.HasExited){throw "ThesisPOS exited during startup. See $taskData\$Mode-errors.log and $taskData\$Mode-host.log"}
        try {$ready=(Invoke-WebRequest -Uri "http://127.0.0.1:$port/Login" -UseBasicParsing -TimeoutSec 1).StatusCode -eq 200} catch {}
        if($ready){break}
        Start-Sleep -Milliseconds 500
    }
    if(-not $ready){throw "ThesisPOS is not ready on port $port. See $taskData\$Mode-host.log"}
}
if(-not $NoBrowser){Start-Process "http://127.0.0.1:$port/"}
Write-Host "ThesisPOS ${Mode}: http://127.0.0.1:$port/"
Write-Host "Initial credentials: $taskData\$Mode\initial-login.txt"
Write-Host 'Preview launch only. Use installer/Install-ThesisPOS.ps1 from the package for the Windows service deployment.'
