@echo off
rem DSH launcher build script - needs csc.exe from .NET Framework 4.x
rem usage: build.bat          -> exe icon = deepy (blue whale)
rem        build.bat clawd    -> exe icon = clawd (orange critter)
setlocal enabledelayedexpansion
set ICON=deepy
if /i "%~1"=="clawd" set ICON=clawd
rem 不收费了：单一版本（教程 + Star 解锁视频 + 免费远程排队）
if not defined OUT set OUT=dshlauncher.exe
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" (echo [x] csc.exe not found: %CSC% & exit /b 1)
if not exist mascot\m.deepy.ico (echo [x] missing mascot dir & exit /b 1)
if not exist src\DSHLauncher.cs (echo [x] missing src dir & exit /b 1)
set RES=
for %%f in (mascot\*.png) do set RES=!RES! /resource:%%f,%%~nf
for %%f in (mascot\*.ico) do set RES=!RES! /resource:%%f,%%~nxf
set RES=!RES! /resource:mem-guard.mjs,mem-guard.mjs
if not exist tutorial-assets\steps.json (echo [x] missing tutorial-assets\steps.json & exit /b 1)
if not exist tutorial-assets\payload.zip (echo [x] missing tutorial-assets\payload.zip & exit /b 1)
set RES=!RES! /resource:tutorial-assets\steps.json,steps.json
set RES=!RES! /resource:tutorial-assets\payload.zip,payload.zip
rem 更新源地址不在源码里。三条回落，优先级从高到低：
rem   1) 环境变量 DSH_UPDATE_BASE（生成临时 cs，编完即删，磁盘不留明文）
rem   2) src\BuildConfig.local.cs（本机发布专用，已被 .gitignore 排除）
rem   3) src\BuildConfig.template.cs（UpdateBase 为空 = 不检查更新）
rem （!VAR! 是延迟展开，值里的 : / . 不会被 cmd 当元字符解析）
set CFG=src\BuildConfig.template.cs
if not defined GITHUB_CLIENT_ID set GITHUB_CLIENT_ID=
if not defined QUEUE_BASE set QUEUE_BASE=http://127.0.0.1:8787
if not defined ADMIN_TOKEN set ADMIN_TOKEN=
set GEN=
if not defined DSH_UPDATE_BASE goto trylocal
set GEN=%TEMP%\dsl_buildconfig_%RANDOM%.cs
echo namespace DshLauncher { internal static class BuildConfig { public const string UpdateBase = "!DSH_UPDATE_BASE!"; public const string GitHubClientId = "!GITHUB_CLIENT_ID!"; public const string QueueBase = "!QUEUE_BASE!"; public const string AdminToken = "!ADMIN_TOKEN!"; } }> "!GEN!"
set CFG=!GEN!
echo [i] update base from env: !DSH_UPDATE_BASE!
goto cfged
:trylocal
if exist src\BuildConfig.local.cs (set CFG=src\BuildConfig.local.cs& echo [i] update base from src\BuildConfig.local.cs& goto cfged)
echo [i] DSH_UPDATE_BASE not set and no BuildConfig.local.cs, update check disabled in this build
:cfged

taskkill /f /im "%OUT%" >nul 2>&1
if exist "%OUT%" move /y "%OUT%" "%OUT%.old" >nul
%CSC% /nologo /target:winexe /optimize+ /out:"%OUT%" ^
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  /r:System.Core.dll /r:System.Management.dll /r:System.Numerics.dll ^
  /r:System.Web.Extensions.dll ^
  /win32icon:mascot\m.%ICON%.ico ^
  !RES! ^
  src\DSHLauncher.cs src\Mascot.cs src\Ini.cs src\Updater.cs src\WelcomeForm.cs src\Takeover.cs src\TutorialForm.cs src\GitHubGate.cs src\QueueForm.cs src\AdminForm.cs %CFG%
if defined GEN if exist "!GEN!" del /f /q "!GEN!"
if errorlevel 1 (
  echo [x] build failed, restoring old exe
  if exist "%OUT%.old" move /y "%OUT%.old" "%OUT%" >nul
  exit /b 1
)
if exist "%OUT%.old" del /f /q "%OUT%.old"
echo [ok] %OUT% built, icon: %ICON%
endlocal
exit /b 0
