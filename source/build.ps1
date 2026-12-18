# Build Luma.exe with the C# compiler that ships with .NET Framework 4.x (no SDK required).
# Usage:  powershell -ExecutionPolicy Bypass -File build.ps1 [-Out <exe path>]
param([string]$Out = "")
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe" }
if (-not (Test-Path $csc)) { throw "csc.exe (.NET Framework 4.x) not found" }

$sources = Get-ChildItem -Path $here -Filter *.cs | ForEach-Object { $_.FullName }
if (-not $Out) { $Out = Join-Path (Split-Path -Parent $here) "Luma.exe" }
$out = $Out

$argsList = @(
    "/nologo", "/target:winexe", "/optimize+", "/platform:anycpu", "/codepage:65001", "/utf8output",
    "/win32manifest:$here\app.manifest", "/win32icon:$here\Luma.ico",
    "/resource:$here\Luma.ico,Luma.Luma.ico",
    "/resource:$here\web\index.html,Luma.web.index.html",
    "/resource:$here\web\styles.css,Luma.web.styles.css",
    "/resource:$here\web\app.js,Luma.web.app.js",
    "/out:$out",
    "/r:System.dll", "/r:System.Core.dll", "/r:System.Drawing.dll", "/r:System.Windows.Forms.dll", "/r:System.Web.Extensions.dll"
)
foreach ($s in $sources) { $argsList += $s }

Write-Host "Compiling to $out ..."
& $csc @argsList
if ($LASTEXITCODE -ne 0) { throw "compile failed ($LASTEXITCODE)" }
$fi = Get-Item $out
Write-Host ("OK: {0} ({1:N0} bytes)" -f $fi.Name, $fi.Length)