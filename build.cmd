@echo off
setlocal
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /optimize+ /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /resource:dayfold.html,dayfold.html /resource:todolist_tool.ico,todolist_tool.ico /win32icon:todolist_tool.ico /target:winexe /main:Host /out:todolist_tool.exe Host.cs Cloud.cs Youdao.cs
exit /b %errorlevel%
