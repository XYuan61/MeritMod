# MeritMod 多版本一键打包（官方 Bannerlord.ModuleLoader）
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $MyInvocation.MyCommand.Path
$projDir=Join-Path $root 'Projects'
$versions=@('v1.3.15','v1.4.5','v1.4.6','v1.4.7','v1.4.8')
$resDirs=@('GUI','ModuleData')
Write-Host '=== [1/4] Release 编译全部实现工程 ===' -ForegroundColor Cyan
foreach($v in $versions){
  Write-Host "  -> $v"
  dotnet build (Join-Path $projDir "MeritMod_$v.csproj") --configuration Release -v q | Out-Null
  if($LASTEXITCODE -ne 0){ throw "编译失败: $v" }
}
Write-Host '=== [2/4] 准备发布目录 ===' -ForegroundColor Cyan
$packRoot=Join-Path $root "BuildOutput\MeritMod_Pack\MeritMod"
$binOut=Join-Path $packRoot 'bin\Win64_Shipping_Client'
$packBase=Join-Path $root "BuildOutput\MeritMod_Pack"
if(Test-Path $packBase){ Remove-Item $packBase -Recurse -Force }
New-Item -ItemType Directory -Force -Path $binOut|Out-Null
Write-Host '=== [3/4] 汇集 ===' -ForegroundColor Cyan
Copy-Item (Join-Path $root 'Packaging\SubModule.xml') (Join-Path $packRoot 'SubModule.xml') -Force
Copy-Item (Join-Path $root 'LoaderLib\Bannerlord.ModuleLoader.MeritMod.dll') $binOut -Force
$built=Join-Path $root 'BuildOutput\ReleasePack\bin\Win64_Shipping_Client'
foreach($v in $versions){
  $f=Join-Path $built "MeritMod.$v.dll"; if(Test-Path $f){ Copy-Item $f $binOut -Force }
}
foreach($d in $resDirs){ $s=Join-Path $root "Packaging\$d"; if(Test-Path $s){ Copy-Item $s (Join-Path $packRoot $d) -Recurse -Force } }
# 自建面板唯一真源是 PrefabTemplates 双母本；发布包统一用 v1.4 母本覆盖，避免 Packaging 残留旧面板
$panelTpl=Join-Path $root 'PrefabTemplates\Panels'
$panelDst=Join-Path $packRoot 'GUI\Prefabs'
foreach($pn in @('MeritPanel','SquireArchivePanel','ProficiencyAllocPanel','SquireTitleInput')){
  $tf=Join-Path $panelTpl ($pn+'.v1.4.xml')
  if(Test-Path $tf){ Copy-Item $tf (Join-Path $panelDst ($pn+'.xml')) -Force }
}
Write-Host '=== [4/4] GameVersion 校验 ===' -ForegroundColor Cyan
Get-ChildItem $binOut -Filter '*.dll'|Sort-Object Name|ForEach-Object{
  $gv=ilspycmd $_.FullName 2>$null|Select-String -Pattern 'AssemblyMetadata\("GameVersion", "([^"]+)"\)'|Select-Object -First 1
  $tag=if($gv){$gv.Matches[0].Groups[1].Value}else{'(loader/无GameVersion)'}
  '  {0,-34} {1,7}KB  {2}' -f $_.Name,[math]::Round($_.Length/1kb,1),$tag
}
Write-Host "
打包完成: $packRoot" -ForegroundColor Green
