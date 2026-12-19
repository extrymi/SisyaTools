@echo off
setlocal
cd /d "%~dp0" || exit /b 1
set "compiler=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%compiler%" exit /b 1
if not exist out mkdir out
set "options=/nologo /noconfig /codepage:65001 /langversion:5 /warn:4 /warnaserror+ /optimize+ /r:System.dll /r:System.Core.dll /r:System.Management.dll /r:System.DirectoryServices.dll /r:System.Runtime.Serialization.dll /r:System.Xml.dll /lib:%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\WPF /r:WindowsBase.dll /r:UIAutomationTypes.dll /r:UIAutomationClient.dll"
"%compiler%" %options% /target:winexe /platform:anycpu /win32manifest:Sis_A_Tools\app.manifest /out:out\SisyaTools.exe Sis_A_Tools\*.cs || exit /b 1
for %%A in (x86 anycpu) do (
  "%compiler%" %options% /platform:%%A /main:SisyaTools.Tests /out:out\Tests-%%A.exe Sis_A_Tools\*.cs tests\*.cs || exit /b 1
  "out\Tests-%%A.exe" || exit /b 1
)
powershell.exe -NoProfile -NonInteractive -Command "$ErrorActionPreference='Stop'; $p='out\SisyaTools.exe'; $hash=(Get-FileHash -Algorithm SHA256 $p).Hash.ToLowerInvariant(); Set-Content -Encoding Ascii -Path ($p+'.sha256') -Value ($hash+'  SisyaTools.exe'); Write-Host (Get-Item $p).Length 'bytes' $hash" || exit /b 1
exit /b 0
