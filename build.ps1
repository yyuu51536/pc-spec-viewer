# PCInfo.cs を PCInfo.exe にビルドします (Windows 標準の .NET Framework 4.x を使用)
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe" }
Set-Location $PSScriptRoot
& $csc /nologo /target:winexe /optimize+ /codepage:65001 /out:PCInfo.exe `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Management.dll `
    PCInfo.cs
if ($LASTEXITCODE -eq 0) { Write-Host "Build OK: $(Join-Path $PSScriptRoot 'PCInfo.exe')" }
