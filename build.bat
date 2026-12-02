@echo off
rem Compila o Chicote.exe usando o compilador C# que ja vem no Windows.
setlocal
cd /d "%~dp0"
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
if not exist "%FW%\csc.exe" set FW=%WINDIR%\Microsoft.NET\Framework\v4.0.30319
set CSC=%FW%\csc.exe
if not exist "%CSC%" (
  echo Nao encontrei o compilador C# do .NET Framework 4.
  pause
  exit /b 1
)
set ICON=
if exist chicote.ico set ICON=/win32icon:chicote.ico
set RES=
if exist estalo.wav set RES=/resource:estalo.wav,estalo.wav
if exist muleque.wav set RES=%RES% /resource:muleque.wav,muleque.wav
"%CSC%" /nologo /codepage:65001 /target:winexe /optimize+ /out:Chicote.exe %ICON% %RES% /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:"%FW%\WPF\UIAutomationClient.dll" /r:"%FW%\WPF\UIAutomationTypes.dll" /r:"%FW%\WPF\WindowsBase.dll" Chicote.cs
if errorlevel 1 (
  echo.
  echo Falha na compilacao.
  pause
  exit /b 1
)
echo Pronto: Chicote.exe
