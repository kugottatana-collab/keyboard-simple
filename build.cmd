@echo off
rem Builds RuKeyboard.exe with the C# compiler that ships with Windows
cd /d "%~dp0"
set "FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
"%FW%\csc.exe" /nologo /codepage:65001 /target:winexe /out:RuKeyboard.exe /lib:"%FW%\WPF" /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:System.Xaml.dll /r:UIAutomationClient.dll /r:UIAutomationTypes.dll /r:System.Security.dll Keyboard.cs Phrases.cs
if errorlevel 1 (echo Build failed & exit /b 1)
echo Done: %~dp0RuKeyboard.exe
