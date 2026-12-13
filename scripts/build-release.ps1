[CmdletBinding()]
param([string]$Version='0.1.0-candidate')
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
Set-Location -LiteralPath $root
if($Version -ne '0.1.0-candidate'){throw 'Update source version and review fiscal changes before changing the release version.'}
dotnet restore ThesisPos.slnx --locked-mode
if($LASTEXITCODE -ne 0){throw 'Locked restore failed'}
dotnet build ThesisPos.slnx -c Release --no-restore
if($LASTEXITCODE -ne 0){throw 'Build failed'}
dotnet run --project tests/ThesisPos.Checks -c Release --no-build
if($LASTEXITCODE -ne 0){throw 'Fiscal checks failed'}
$package=Join-Path $root "artifacts/ThesisPOS-$Version-win-x64"
New-Item -ItemType Directory -Path $package -Force | Out-Null
dotnet publish src/ThesisPos -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=false -o "$package/app"
if($LASTEXITCODE -ne 0){throw 'Publish failed'}
python scripts/notices.py
if($LASTEXITCODE -ne 0){throw 'Dependency notices failed'}
Copy-Item -LiteralPath (Join-Path $root 'installer') -Destination $package -Recurse -Force
Copy-Item -LiteralPath (Join-Path $root 'docs') -Destination $package -Recurse -Force
Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination $package -Force
Copy-Item -LiteralPath (Join-Path $root 'THIRD-PARTY-NOTICES.md') -Destination $package -Force
Copy-Item -LiteralPath (Join-Path $root 'Start-ThesisPOS.ps1'),(Join-Path $root 'Start-ThesisPOS.cmd') -Destination $package -Force
$files=Get-ChildItem -LiteralPath $package -File -Recurse | Where-Object {$_.Name -ne 'release-manifest.json'} | Sort-Object FullName | ForEach-Object { @{path=$_.FullName.Substring($package.Length+1).Replace('\','/');sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant();bytes=$_.Length} }
@{product='ThesisPOS';version=$Version;createdUtc=[DateTime]::UtcNow.ToString('o');sdk='10.0.404';mode='Certification candidate only';files=@($files)} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $package 'release-manifest.json') -Encoding UTF8
Compress-Archive -Path "$package/*" -DestinationPath "$package.zip" -Force
Get-FileHash -LiteralPath "$package.zip" -Algorithm SHA256 | Format-List
