param()
$ErrorActionPreference='Stop'
$Framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$Compiler=Join-Path $Framework 'csc.exe'
if(-not(Test-Path -LiteralPath $Compiler)){throw 'compiler not found.'}
$BuildDir=Join-Path $PSScriptRoot 'build'
New-Item -ItemType Directory -Force -Path $BuildDir | Out-Null
$Out=Join-Path $BuildDir 'selftest.exe'
$Refs=@('System.dll','System.Core.dll','System.Security.dll','System.Web.Extensions.dll') | ForEach-Object { '/reference:'+(Join-Path $Framework $_) }
$SrcA=Join-Path $PSScriptRoot 'src\Models.cs'
$SrcB=Join-Path $PSScriptRoot 'src\CloudSync.cs'
$SrcC=Join-Path $PSScriptRoot 'src\Selftest.cs'
$OutArg='/out:'+$Out
& $Compiler /nologo /target:exe /platform:anycpu /optimize+ /utf8output /codepage:65001 $OutArg @Refs $SrcA $SrcB $SrcC
if($LASTEXITCODE -ne 0){throw 'selftest compile failed.'}
& $Out
