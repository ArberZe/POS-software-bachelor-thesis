#requires -RunAsAdministrator
$ErrorActionPreference='Stop'
$service=Get-Service -Name 'ThesisPOS' -ErrorAction SilentlyContinue
if($service){Stop-Service -Name 'ThesisPOS';$service.WaitForStatus('Stopped',[TimeSpan]::FromSeconds(40)); & sc.exe delete ThesisPOS | Out-Null; if($LASTEXITCODE -ne 0){throw 'Service removal failed'}}
$shortcut=Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'ThesisPOS.url'
if(Test-Path -LiteralPath $shortcut){Remove-Item -LiteralPath $shortcut}
$expected=[IO.Path]::GetFullPath((Join-Path $env:ProgramFiles 'ThesisPOS'))
if(Test-Path -LiteralPath $expected) {
    $resolved=(Resolve-Path -LiteralPath $expected).Path
    if($resolved -ne $expected -or (Get-Item -LiteralPath $expected).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)){throw 'Unexpected installation path; files preserved'}
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
Write-Host 'ThesisPOS removed. Fiscal data and protected keys in ProgramData\ThesisPOS are retained. Do not delete retained records.'
