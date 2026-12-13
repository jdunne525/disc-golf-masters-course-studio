@echo off
setlocal
rem Course Studio's editor, from wherever the plugin actually loads.
rem
rem This file sits in the folder the setup program installed. The plugin it opens can be in this
rem folder or in the folder of the mod that brought the mod loader first, so the loader's own record
rem (loader-root.txt, written by the install) is read first and this folder is the fallback.
rem Nothing here installs or removes anything: it starts the editor the plugin serves.
set "APP=%~dp0"
set "LOADERROOT="
set "LAUNCH="
if exist "%APP%loader-root.txt" set /p LOADERROOT=<"%APP%loader-root.txt"
if defined LOADERROOT if exist "%LOADERROOT%\BepInEx\plugins\CustomCourseLoader\CourseEditor\Launch-Course-Editor.ps1" set "LAUNCH=%LOADERROOT%\BepInEx\plugins\CustomCourseLoader\CourseEditor\Launch-Course-Editor.ps1"
if not defined LAUNCH if exist "%APP%BepInEx\plugins\CustomCourseLoader\CourseEditor\Launch-Course-Editor.ps1" set "LAUNCH=%APP%BepInEx\plugins\CustomCourseLoader\CourseEditor\Launch-Course-Editor.ps1"
if not defined LAUNCH goto missing
start "" "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%LAUNCH%"
goto :eof

:missing
echo Course Studio's editor was not found. Neither this folder nor the folder in loader-root.txt
echo holds BepInEx\plugins\CustomCourseLoader\CourseEditor\Launch-Course-Editor.ps1.
echo Install Course Studio again, or run Tools\Loader.ps1 -Verb status to see what the loader holds.
exit /b 1
