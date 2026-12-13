#requires -RunAsAdministrator
[CmdletBinding()]
param([ValidateSet('Simulation','Test')][string]$Mode='Simulation')
$ErrorActionPreference='Stop'
$packageRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$manifest=Get-Content -LiteralPath (Join-Path $packageRoot 'release-manifest.json') -Raw | ConvertFrom-Json
foreach($entry in $manifest.files) {
    $file=[IO.Path]::GetFullPath((Join-Path $packageRoot $entry.path))
    if(-not $file.StartsWith($packageRoot+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Invalid package path'}
    if((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $entry.sha256){throw "Package integrity check failed: $($entry.path)"}
}
$installRoot=Join-Path $env:ProgramFiles 'ThesisPOS'
$versionRoot=Join-Path $installRoot $manifest.version
$dataRoot=Join-Path $env:ProgramData 'ThesisPOS'
$existing=Get-Service -Name 'ThesisPOS' -ErrorAction SilentlyContinue
if($existing){Stop-Service -Name 'ThesisPOS'; $existing.WaitForStatus('Stopped',[TimeSpan]::FromSeconds(40))}
New-Item -ItemType Directory -Path $versionRoot,$dataRoot -Force | Out-Null
Copy-Item -Path (Join-Path $packageRoot 'app/*') -Destination $versionRoot -Recurse -Force
# LocalService owns secrets; administrator/SYSTEM retain emergency and installation access.
$acl=New-Object Security.AccessControl.DirectorySecurity
$acl.SetAccessRuleProtection($true,$false)
foreach($sidText in @('S-1-5-19','S-1-5-18','S-1-5-32-544')) {
    $sid=New-Object Security.Principal.SecurityIdentifier($sidText)
    $rule=New-Object Security.AccessControl.FileSystemAccessRule($sid,'FullControl','ContainerInherit,ObjectInherit','None','Allow')
    $acl.AddAccessRule($rule)
}
Set-Acl -LiteralPath $dataRoot -AclObject $acl
$exe=Join-Path $versionRoot 'ThesisPos.exe'
$bin='"'+$exe+'" --Leva:Mode='+$Mode+' --Leva:DataRoot="'+$dataRoot+'" --contentRoot="'+$versionRoot+'"'
if($existing){$result=Invoke-CimMethod -InputObject (Get-CimInstance Win32_Service -Filter "Name='ThesisPOS'") -MethodName Change -Arguments @{PathName=$bin;StartName='NT AUTHORITY\LocalService';StartMode='Automatic'}}
else {$result=Invoke-CimMethod -ClassName Win32_Service -MethodName Create -Arguments @{Name='ThesisPOS';DisplayName='ThesisPOS';PathName=$bin;ServiceType=[byte]16;ErrorControl=[byte]1;StartMode='Automatic';StartName='NT AUTHORITY\LocalService'}}
if($result.ReturnValue -ne 0){throw "Service registration failed: $($result.ReturnValue)"}
& sc.exe config ThesisPOS start= delayed-auto | Out-Null
& sc.exe description ThesisPOS 'ThesisPOS 0.1.0 certification candidate; local TEST / Simulation fiscal POS.' | Out-Null
& sc.exe failure ThesisPOS reset= 86400 actions= restart/5000/restart/15000/restart/60000 | Out-Null
& sc.exe failureflag ThesisPOS 1 | Out-Null
$port=if($Mode -eq 'Simulation'){5187}else{5188}
$shortcut=Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'ThesisPOS.url'
"[InternetShortcut]`r`nURL=http://127.0.0.1:$port/`r`n" | Set-Content -LiteralPath $shortcut -Encoding ASCII
Start-Service -Name 'ThesisPOS'
$ready=$false
for($attempt=0;$attempt -lt 30;$attempt++) {
    try { $response=Invoke-WebRequest -Uri "http://127.0.0.1:$port/Login" -UseBasicParsing -TimeoutSec 2; if($response.StatusCode -eq 200){$ready=$true;break} } catch { Start-Sleep -Seconds 1 }
}
if(-not $ready){throw 'Service did not become ready. Inspect Application Event Log, service identity, permissions and port availability.'}
Write-Host "ThesisPOS $($manifest.version) installed as LocalService ($Mode)."
Write-Host "Open desktop shortcut. Initial credential: $dataRoot\$Mode\initial-login.txt"
Write-Host 'No production fiscal issuance is enabled. Keep the backup passphrase outside this computer.'
