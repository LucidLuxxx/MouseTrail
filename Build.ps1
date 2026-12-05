# Builds MouseTrail.exe with the C# compiler that ships with Windows.
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe" }
Set-Location $PSScriptRoot
& $csc /nologo /target:winexe /optimize+ /out:MouseTrail.exe /win32icon:MouseTrail.ico /reference:System.Windows.Forms.dll /reference:System.Drawing.dll MouseTrail.cs
if ($LASTEXITCODE -eq 0) { Write-Host "Built $PSScriptRoot\MouseTrail.exe" } else { Write-Host "Build failed." }
