[CmdletBinding()]
param([switch]$Apply)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$prefix=$root.TrimEnd('\')+'\'
$targets=@('src/ThesisPos/bin','src/ThesisPos/obj','tests/ThesisPos.Checks/bin','tests/ThesisPos.Checks/obj',
    'artifacts/ThesisPOS-0.1.0-candidate-win-x64.zip','artifacts/ThesisPOS-0.1.0-candidate-source.zip',
    'artifacts/SHA256SUMS.txt','reference/official/pages')
$targets+=@(Get-ChildItem -LiteralPath (Join-Path $root 'tmp') -Directory -ErrorAction SilentlyContinue |
    Where-Object Name -like '*-publish' | ForEach-Object { 'tmp/'+$_.Name })
$targets+=@(Get-ChildItem -LiteralPath (Join-Path $root '.data') -Directory -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -match '^(checks-\d+(-restored|-anchor)?|workflow-[a-f0-9]+)$' } |
    ForEach-Object { '.data/'+$_.Name })
$plan=@(foreach($relative in $targets){
    $path=[IO.Path]::GetFullPath((Join-Path $root $relative))
    if(-not $path.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)){throw "Path outside workspace: $path"}
    if(-not(Test-Path -LiteralPath $path)){continue}
    $item=Get-Item -LiteralPath $path -Force
    $children=@(if($item.PSIsContainer){Get-ChildItem -LiteralPath $path -Recurse -Force})
    if(@($item)+$children | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }){throw "Linked path skipped: $path"}
    $files=@(if($item.PSIsContainer){$children | Where-Object {-not $_.PSIsContainer}}else{$item})
    [pscustomobject]@{Path=$path;Relative=$relative;Directory=$item.PSIsContainer;Files=$files.Count;Bytes=($files|Measure-Object Length -Sum).Sum}
})
$plan | Select-Object Relative,Files,@{Name='MB';Expression={[math]::Round($_.Bytes/1MB,2)}} | Format-Table -AutoSize
if(-not $Apply){Write-Host 'Preview only. Use -Apply to move these generated files to the Recycle Bin.';return}
Add-Type -AssemblyName Microsoft.VisualBasic
$completed=@(foreach($target in $plan){
    if($target.Directory){
        [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteDirectory($target.Path,'OnlyErrorDialogs','SendToRecycleBin','ThrowException')
    }else{
        [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile($target.Path,'OnlyErrorDialogs','SendToRecycleBin','ThrowException')
    }
    $target
})
$evidence=Join-Path $root 'artifacts/evidence'
New-Item -ItemType Directory -Path $evidence -Force | Out-Null
@{TimeUtc=[DateTime]::UtcNow.ToString('o');Destination='Recycle Bin';Targets=$completed;Bytes=($completed|Measure-Object Bytes -Sum).Sum} |
    ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $evidence 'repository-cleanup.json') -Encoding UTF8
Write-Host ('Moved {0} generated paths to the Recycle Bin ({1:N1} MB).' -f $completed.Count,(($completed|Measure-Object Bytes -Sum).Sum/1MB))
