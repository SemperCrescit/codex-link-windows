@echo off
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /target:winexe /r:System.Web.Extensions.dll /out:CodexLink.exe src\CodexLink.cs
exit /b %errorlevel%
