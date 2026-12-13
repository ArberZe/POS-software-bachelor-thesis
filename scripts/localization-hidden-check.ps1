$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$exe=Join-Path $root 'src/ThesisPos/bin/Release/net10.0/ThesisPos.exe'
if(Get-NetTCPConnection -LocalPort 5188 -State Listen -ErrorAction SilentlyContinue){throw 'Port 5188 is occupied. No existing process was stopped.'}
$testRoot=Join-Path $root ('.data/ui-hidden-'+[DateTime]::UtcNow.ToString('yyyyMMddHHmmss'))
New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
$arguments=@('--Leva:Mode=Test','--Leva:Ui:ShowLanguageSelector=false',('--Leva:DataRoot="'+$testRoot+'"'))
$process=Start-Process -FilePath $exe -ArgumentList $arguments -WorkingDirectory (Split-Path $exe) -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $testRoot 'host.log') -RedirectStandardError (Join-Path $testRoot 'errors.log')
try {
    $response=$null
    for($attempt=0;$attempt -lt 30;$attempt++) {
        if($process.HasExited){throw 'Isolated test app exited before readiness'}
        try {$response=Invoke-WebRequest 'http://127.0.0.1:5188/Login' -UseBasicParsing -TimeoutSec 1 -Headers @{Cookie='LevaSef.Language=sr'};break}catch{Start-Sleep -Milliseconds 400}
    }
    if(-not $response){throw 'Isolated test app did not become ready'}
    if($response.Headers['Content-Language'] -ne 'sq'){throw 'Stale Serbian cookie was not overridden'}
    if($response.Content.Contains('id="language"')){throw 'Selector was not hidden'}
    if(-not $response.Content.Contains('lang="sq"')){throw 'Document language is incorrect'}
    @{result='PASS';hiddenSelector=$true;staleSerbianCookieIgnored=$true;defaultLanguage='sq';timeUtc=[DateTime]::UtcNow.ToString('o')} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'artifacts/evidence/localization-hidden.json') -Encoding UTF8
    Write-Host 'PASS hidden language selector; stale Serbian cookie overridden; Albanian enforced.'
} finally {if(-not $process.HasExited){Stop-Process -Id $process.Id -Force}}
