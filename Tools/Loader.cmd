@echo off
rem Loader.cmd - the shared Disc Golf Masters mod loader, from Course Studio's side.
rem
rem   Tools\Loader.cmd status          what the loader holds: every mod, its state, its files
rem   Tools\Loader.cmd mods            the mods on this loader, one line each
rem   Tools\Loader.cmd install         bring the loader and this plugin, register the record,
rem                                    put the loader's manager and its shortcut on the machine,
rem                                    and leave a copy of this plugin for the manager to install from
rem   Tools\Loader.cmd install-offered put this mod back from the copy it left in the loader
rem   Tools\Loader.cmd gui             install or refresh the Disc Golf Masters Mod Manager and its shortcut
rem   Tools\Loader.cmd enable|disable  this mod by default; -Mod techdiscmod for another one
rem   Tools\Loader.cmd uninstall       this mod's own files only, keeping the other mod loaded
rem   Tools\Loader.cmd adopt           take over an install made before the loader repo existed
rem   Tools\Loader.cmd audit           the release gate: no member this build cannot answer
rem
rem The loader owns the game folder's doorstop_config.ini and winhttp.dll; a mod never rewrites
rem another mod's loader file. Exit codes are the loader's - see Tools\Loader.ps1.
rem The pinned loader library is checked against the loader repo by vendor\mod-loader\check-loader-sync.ps1.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Loader.ps1" %*
exit /b %ERRORLEVEL%
