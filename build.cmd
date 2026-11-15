@echo off
rem Compila TokensWidget.exe con el csc de .NET Framework 4.8 (incluido en Windows; no requiere instalar nada).
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
"%CSC%" /nologo /target:winexe /optimize+ /out:"%~dp0TokensWidget.exe" /win32icon:"%~dp0icon.ico" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Net.Http.dll "%~dp0*.cs"
