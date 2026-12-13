@echo off
rem build-installer.cmd - Course Studio's setup program, the same shape the Tech Disc mod's has.
rem
rem   Tools\build-installer.cmd [-GameRoot <DGM install>] [-Version <ver>] [-LoaderPackage <folder>]
rem                             [-NoBuild] [-Draft] [-Prerelease]
rem   -> installer\DiscGolfMasters-CourseStudio-Setup-<version>.exe
rem
rem -GameRoot defaults to game-root.txt; the version defaults to Plugin.cs. Inno Setup 6 must be
rem installed - see the message tools\build-installer.ps1 gives when it is not.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-installer.ps1" %*
exit /b %ERRORLEVEL%
