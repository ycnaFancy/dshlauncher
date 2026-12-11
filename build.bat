@echo off
chcp 65001 >nul
rem Desktop launcher core build script - requires only csc.exe from .NET Framework 4.x
rem usage: build.bat          -> resource icons from assets/ (default)
setlocal enabledelayedexpansion
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
set OUT=desktop-launcher-core.exe
if not exist "%CSC%" (echo [x] csc.exe not found & exit /b 1)
if not exist src\LauncherCore.cs (echo [x] src directory missing & exit /b 1)
set RES=
if exist assets\*.png for %%f in (assets\*.png) do set RES=!RES! /resource:%%f,%%~nf
if exist assets\*.ico for %%f in (assets\*.ico) do set RES=!RES! /resource:%%f,%%~nxf
set RES=!RES! /resource:mem-guard.mjs,mem-guard.mjs
taskkill /f /im "%OUT%" >nul 2>&1
if exist "%OUT%" move /y "%OUT%" "%OUT%.old" >nul
%CSC% /nologo /target:winexe /optimize+ /out:"%OUT%" ^
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  /r:System.Core.dll /r:System.Management.dll /r:System.Numerics.dll ^
  !RES! ^
  src\LauncherCore.cs src\Mascot.cs src\Ini.cs src\Updater.cs
if errorlevel 1 (
  echo [x] build failed; restoring previous exe
  if exist "%OUT%.old" move /y "%OUT%.old" "%OUT%" >nul
  exit /b 1
)
if exist "%OUT%.old" del /f /q "%OUT%.old"
echo [ok] %OUT% built.
endlocal
exit /b 0
