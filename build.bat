@echo off
rem DSH launcher build script - needs csc.exe from .NET Framework 4.x
rem payload (dsh-purge zip) is NOT embedded: downloaded at runtime from Release / mirror and verified by SHA256
rem usage: build.bat          -> exe icon = deepy (blue whale)
rem        build.bat clawd    -> exe icon = clawd (orange critter)
setlocal enabledelayedexpansion
set ICON=deepy
if /i "%~1"=="clawd" set ICON=clawd
rem 两种构建：默认纯净版（PURE_BUILD=1）——不含教程与远程模块、不连远程服务器；
rem PURE_BUILD=0 教程版——内嵌三版教程 JSON（edition-1/2/3，对应 DSH 内核 0.2.2/0.3.0/0.4.0）、教程、排队、Star 校验与检查更新（原 dshlauncher.exe 加后缀「教程版」）
if not defined PURE_BUILD set PURE_BUILD=1
if not defined OUT set OUT=dshlauncher.exe
rem ADMIN_BUILD 由下面的 /define:ADMIN_BUILD 传入（默认不定义 = 用户端）
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" (echo [x] csc.exe not found: %CSC% & exit /b 1)
if not exist mascot\m.deepy.ico (echo [x] missing mascot dir & exit /b 1)
if not exist src\DSHLauncher.cs (echo [x] missing src dir & exit /b 1)
set RES=
for %%f in (mascot\*.png) do set RES=!RES! /resource:%%f,%%~nf
for %%f in (mascot\*.ico) do set RES=!RES! /resource:%%f,%%~nxf
set RES=!RES! /resource:mem-guard.mjs,mem-guard.mjs
if not exist tutorial-assets\edition-1.json (echo [x] missing tutorial-assets\edition-1.json & exit /b 1)
if not exist tutorial-assets\edition-2.json (echo [x] missing tutorial-assets\edition-2.json & exit /b 1)
if not exist tutorial-assets\edition-3.json (echo [x] missing tutorial-assets\edition-3.json & exit /b 1)
if "%PURE_BUILD%"=="0" set RES=!RES! /resource:tutorial-assets\edition-1.json,edition-1.json /resource:tutorial-assets\edition-2.json,edition-2.json /resource:tutorial-assets\edition-3.json,edition-3.json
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
if "%PURE_BUILD%"=="1" goto purecfg
goto notpurecfg
:purecfg
if defined DSH_UPDATE_BASE (
  set GEN=%TEMP%\dsl_pure_buildconfig_%RANDOM%.cs
  echo namespace DshLauncher { internal static class BuildConfig { public const string UpdateBase = "!DSH_UPDATE_BASE!"; public const string GitHubClientId = ""; public const string QueueBase = ""; public const string AdminToken = ""; } }> "!GEN!"
  set CFG=!GEN!
  echo [i] PURE_BUILD=1: pure build with DSH_UPDATE_BASE, empty QueueBase/AdminToken
  goto cfged
)
if exist src\BuildConfig.pure.cs (set CFG=src\BuildConfig.pure.cs& echo [i] PURE_BUILD=1: pure build UpdateBase from src\BuildConfig.pure.cs& goto cfged)
if exist src\BuildConfig.public.cs (set CFG=src\BuildConfig.public.cs& echo [i] PURE_BUILD=1: fallback public UpdateBase& goto cfged)
set CFG=src\BuildConfig.template.cs
goto cfged
:notpurecfg
if not defined DSH_UPDATE_BASE goto trylocal
set GEN=%TEMP%\dsl_buildconfig_%RANDOM%.cs
echo namespace DshLauncher { internal static class BuildConfig { public const string UpdateBase = "!DSH_UPDATE_BASE!"; public const string GitHubClientId = "!GITHUB_CLIENT_ID!"; public const string QueueBase = "!QUEUE_BASE!"; public const string AdminToken = "!ADMIN_TOKEN!"; } }> "!GEN!"
set CFG=!GEN!
echo [i] update base from env: !DSH_UPDATE_BASE!
goto cfged
:trylocal
rem 群主端构建（ADMIN_BUILD=1）才用含 token 的 local 配置；用户端用不含 token 的 public 配置
if "%ADMIN_BUILD%"=="1" if exist src\BuildConfig.local.cs (set CFG=src\BuildConfig.local.cs& echo [i] ADMIN_BUILD=1: config from src\BuildConfig.local.cs& goto cfged)
if exist src\BuildConfig.public.cs (set CFG=src\BuildConfig.public.cs& echo [i] config from src\BuildConfig.public.cs - public no admin token& goto cfged)
if exist src\BuildConfig.local.cs (set CFG=src\BuildConfig.local.cs& echo [i] config from src\BuildConfig.local.cs& goto cfged)
echo [i] DSH_UPDATE_BASE not set and no config, update check disabled in this build
:cfged

taskkill /f /im "%OUT%" >nul 2>&1
if exist "%OUT%" move /y "%OUT%" "%OUT%.old" >nul
set DEF=
set ADMIN_SRC=
if "%PURE_BUILD%"=="1" set DEF=/define:PURE_BUILD
if "%ADMIN_BUILD%"=="1" if not "%PURE_BUILD%"=="1" set DEF=!DEF! /define:ADMIN_BUILD
if "%ADMIN_BUILD%"=="1" set ADMIN_SRC=src\AdminForm.cs
set SOURCES=src\DSHLauncher.cs src\UiKit.cs src\Mascot.cs src\Ini.cs src\Updater.cs src\WelcomeForm.cs src\AboutForm.cs src\Takeover.cs src\AsarArchive.cs src\AvExclusion.cs src\Accel.cs src\TutorialForm.cs src\GitHubGate.cs src\QueueForm.cs src\TaskbarPinForm.cs src\PeerWindows.cs
if "%PURE_BUILD%"=="1" set SOURCES=src\DSHLauncher.cs src\UiKit.cs src\Mascot.cs src\Ini.cs src\Updater.cs src\AboutForm.cs src\Takeover.cs src\AsarArchive.cs src\AvExclusion.cs src\Accel.cs src\TaskbarPinForm.cs src\PeerWindows.cs
if "%ADMIN_BUILD%"=="1" set SOURCES=%SOURCES% src\AdminForm.cs
%CSC% /nologo /target:winexe /optimize+ !DEF! /out:"%OUT%" ^
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  /r:System.Core.dll /r:System.Management.dll /r:System.Numerics.dll ^
  /r:System.Web.Extensions.dll ^
  /win32icon:mascot\m.%ICON%.ico ^
  !RES! ^
  %SOURCES% %CFG%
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
