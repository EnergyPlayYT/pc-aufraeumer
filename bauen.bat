@echo off
cd /d "%~dp0"
set OUT=%~1
if "%OUT%"=="" set OUT=PC-Aufraeumer.exe
set NET=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
"%NET%\csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize /out:"%OUT%" /lib:"%NET%\WPF" /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:System.Xaml.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Security.dll /r:System.Web.Extensions.dll /resource:Fenster.xaml,Fenster.xaml /resource:Logo.ico,Logo.ico /win32icon:Logo.ico *.cs
