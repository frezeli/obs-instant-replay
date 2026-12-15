# Builds obs-instant-replay.exe with the C# compiler that comes with Windows (.NET Framework 4.x); nothing to install.
$ErrorActionPreference = 'Stop'
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$src = Join-Path $PSScriptRoot 'obs-instant-replay\obs-instant-replay.cs'
$out = Join-Path $PSScriptRoot 'obs-instant-replay\obs-instant-replay.exe'
& $csc /nologo /target:winexe /optimize+ /platform:anycpu "/out:$out" `
    /r:System.Management.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
    $src
if ($LASTEXITCODE -ne 0) { throw "build failed" }
Write-Host "built $out"
