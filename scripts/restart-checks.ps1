$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
Set-Location -LiteralPath $root
$exe=Join-Path $root 'artifacts/ThesisPOS-0.1.0-candidate-win-x64/app/ThesisPos.exe'
$login=Join-Path $env:LOCALAPPDATA 'ThesisPOS/Simulation/initial-login.txt'
python scripts/state_probe.py $login artifacts/evidence/restart-before.json
if($LASTEXITCODE -ne 0){throw 'Before-restart probe failed'}
$processes=@(Get-CimInstance Win32_Process -Filter "Name='ThesisPos.exe'" | Where-Object {$_.ExecutablePath -eq $exe -and $_.CommandLine -match 'Leva:Mode=Simulation'})
if($processes.Count -ne 1){throw 'Expected exactly one known preview Simulation process; none stopped'}
Stop-Process -Id $processes[0].ProcessId -Force
powershell -NoProfile -File Start-ThesisPOS.ps1 -NoBrowser
if($LASTEXITCODE -ne 0){throw 'Restart launch failed'}
$ready=$false
for($i=0;$i -lt 20;$i++){try {if((Invoke-WebRequest http://127.0.0.1:5187/Login -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200){$ready=$true;break}}catch{Start-Sleep -Seconds 1}}
if(-not $ready){throw 'Restart readiness failed'}
python scripts/state_probe.py $login artifacts/evidence/restart-after.json
if($LASTEXITCODE -ne 0){throw 'After-restart probe failed'}
$before=Get-Content artifacts/evidence/restart-before.json -Raw
$after=Get-Content artifacts/evidence/restart-after.json -Raw
if($before -ne $after){throw 'Receipt/report/queue state changed across restart'}
@{result='PASS';kind='Published executable abrupt process restart under current unelevated Windows user';timeUtc=[DateTime]::UtcNow.ToString('o');windowsServiceRebootTest=$false;dataUnchanged=$true} | ConvertTo-Json | Set-Content artifacts/evidence/restart-result.json -Encoding UTF8
Write-Host 'PASS published executable restart, fiscal persistence and audit validation. This is not a Windows service reboot test.'
