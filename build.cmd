@echo off
rem Builds RuKeyboard.exe and RuKeyboard-Setup.exe with the C# compiler that ships with Windows
cd /d "%~dp0"
set "FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
"%FW%\csc.exe" /nologo /codepage:65001 /platform:x64 /target:winexe /win32icon:app.ico /out:RuKeyboard.exe /lib:"%FW%\WPF" /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:System.Xaml.dll /r:UIAutomationClient.dll /r:UIAutomationTypes.dll /r:System.Security.dll Keyboard.cs Phrases.cs
if errorlevel 1 (echo Build failed & exit /b 1)
"%FW%\csc.exe" /nologo /codepage:65001 /platform:x64 /target:winexe /win32icon:app.ico /out:RuKeyboard-Setup.exe /resource:RuKeyboard.exe,app Setup.cs
if errorlevel 1 (echo Build failed & exit /b 1)
echo Done: %~dp0
