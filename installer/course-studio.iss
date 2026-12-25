; Disc Golf Course Studio - the installer.
;
; One file you run: it finds where Disc Golf Masters is installed, puts Course Studio in its own
; folder (C:\Games\DiscGolfMasters_CourseStudio unless another is chosen) - the plugin, the Course
; Editor, the mod loader's library and its manager - and gives the game folder the two files that make
; the game load them: winhttp.dll and doorstop_config.ini, which belong to the shared Disc Golf
; Masters mod loader. Installed means working: from the next launch the offline course selector carries
; your custom courses and imported maps.
;
; The loader is not installed as a thing of your own. Whoever installs first brings it: this setup, or
; the Tech Disc mod's setup. When the game already has a loader, Course Studio copies only its own
; plugin onto it and writes no loader file. Either mod's setup leaves the player the mod loader's
; manager - one window listing every mod on this loader, each switched off, back on and uninstalled on
; its own - with a Windows shortcut of its own in Start Menu\Programs\Disc Golf Masters.
;
; Your own content is never deleted by this setup: CustomCourseLoader\Courses and \Maps, the generated
; catalog and the map previews belong to the person playing. Uninstalling Course Studio takes its own
; plugin and its own files; the loader goes only when nothing else loads through it, which is the
; loader's own answer at uninstall time.
;
; Built by Tools\build-installer.ps1, which stages the payload folder this reads and runs Inno Setup's
; compiler (ISCC, from Inno Setup 6 - https://jrsoftware.org/). The version comes from Plugin.cs, the
; same file New-ReleasePackage.ps1 reads, so the setup program and the plugin it carries are one
; version.
;
;   Tools\build-installer.cmd
;   -> installer\DiscGolfMasters-CourseStudio-Setup-<version>.exe

#define AppName "Disc Golf Course Studio"
#ifndef AppVersion
  #error AppVersion must be defined: build this with Tools\build-installer.ps1
#endif
; The numeric version Windows reads out of the setup's properties, passed by the build script:
; it cannot be derived here because AppVersion may carry a -DRAFT or -BETA suffix, and Inno
; rejects a suffixed VersionInfoVersion.
#ifndef AppVersionNumeric
  #error AppVersionNumeric must be defined: build this with Tools\build-installer.ps1
#endif
; Where Course Studio's own files go when you do not pick another folder. The game is given only the
; loader's two files, which point back here.
#define StudioHomeDefault "C:\Games\DiscGolfMasters_CourseStudio"
#define PayloadDir "..\_sandbox\installer-payload\package"
; The compiled setup program is written next to this script, in the repo's installer folder.
#define OutDir AddBackslash(SourcePath)

[Setup]
; A stable AppId: running this setup again upgrades the same entry rather than stacking a second
; "Disc Golf Course Studio" in Add/Remove Programs.
AppId={{6E2A9C1D-7F4B-4A85-9C3E-2D6B8A1F5E77}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=Disc Golf Course Studio
DefaultDirName={#StudioHomeDefault}
; Always offer that folder: an earlier install of this AppId may have gone somewhere else, and the
; folder this setup promises is Course Studio's own.
UsePreviousAppDir=no
DefaultGroupName=Disc Golf Course Studio
DisableProgramGroupPage=yes
DisableDirPage=no
InfoBeforeFile=install-notes.txt
; The game usually lives in a user-owned Steam library, so no elevation is asked for. A library under
; Program Files, or a drive root that will not hand out a folder, is the exception: run this setup as
; administrator and it writes there.
PrivilegesRequired=lowest
; The game is a 64-bit build and its BepInEx payload is 64-bit, so the install runs in 64-bit mode:
; that is also what makes Steam's own 64-bit registry view readable below.
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\vendor\mod-loader\DiscGolfMastersModManager.exe
Compression=LZMA2
SolidCompression=yes
WizardStyle=modern
OutputDir={#OutDir}
OutputBaseFilename=DiscGolfMasters-CourseStudio-Setup-{#AppVersion}
DisableWelcomePage=no
; Windows reads these out of the setup file's own properties, so "0.5.118" is what a folder shows
; beside the name. This version of Inno Setup accepts no preprocessor conditionals inside a section,
; which is why the number is always there rather than wrapped in one.
VersionInfoVersion={#AppVersionNumeric}
VersionInfoProductVersion={#AppVersionNumeric}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
; The built-in folder page picks Course Studio's folder, not the game's, so its words say so.
SelectDirDesc=Where Course Studio's files go
SelectDirLabel3=Setup will put Course Studio - the plugin, the Course Editor and the mod loader it installs onto - in the following folder.
SelectDirBrowseLabel=To continue, click Next. To choose a different folder, click Browse. The game itself is picked on the next page; it is given two files that point at this folder.

[Tasks]
; The editor and its Start menu shortcut always come with the mod, and so does the mod manager's
; Desktop shortcut - the manager is the point of entry to the mods, so it is not this box's to
; choose (a silent install, or one run with a cleared /TASKS list, would otherwise leave the
; Desktop with no way into the mods). What this box chooses is the editor's Desktop shortcut,
; and it is ticked by default, because it is how the editor is opened again.
Name: "desktopicon"; Description: "Create a shortcut on the Desktop for the Course Studio editor"; GroupDescription: "Extras:"

[InstallDelete]
; The shortcut this setup used to write: the web editor by itself. The window replaces it, so the old
; name is removed rather than left beside the new one - a person would otherwise find two entries and
; no way to tell which one opens what.
Type: files; Name: "{autodesktop}\Disc Golf Course Studio.lnk"
Type: files; Name: "{group}\Disc Golf Course Studio.lnk"

[Files]
; The package as it is staged: the plugin beside the Course Editor, the scripts that install them, the
; pinned mod loader (library, command line, manager), CourseStudioEditor.cmd, and loader-package.zip -
; the loader's own files (BepInEx core, the .NET coreclr, the doorstop shim) for a game that has no
; loader yet. The zip is unpacked at install time by Setup-CourseStudio.ps1, so the loader's files are
; not this setup's to delete: whether they go is the loader's answer at uninstall time.
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
; The window is what a person comes back for: it finds the library, installs a map file and imports a
; GlideLine course, and it opens the web editor from inside. The editor's cmd stays in the payload -
; the window's buttons run it, and it still reads loader-root.txt to reach the plugin the game actually
; loads. The mod loader's manager keeps its own shortcuts, written by the loader into
; Start Menu\Programs\Disc Golf Masters and always on the Desktop; this setup neither writes nor
; removes those.
Name: "{group}\Course Studio"; Filename: "{app}\CourseStudioManager.exe"
Name: "{group}\Course Studio - the web editor"; Filename: "{app}\CourseStudioEditor.cmd"
Name: "{group}\Course Studio - mod loader status"; Filename: "{app}\Tools\Loader.cmd"; Parameters: "status"
Name: "{autodesktop}\Course Studio"; Filename: "{app}\CourseStudioManager.exe"; Tasks: desktopicon

[Run]
; Course Studio installed by its own setup script, which asks the mod loader for everything the loader
; owns: bringing the loader when the game has none, writing the game folder's two files, copying this
; plugin into the loader's plugin folder, recording the install in the loader's registry, installing
; the manager onto the loader and giving that manager its shortcut. Hidden, and it waits: an install
; that has not finished before the setup program closes is an install nobody can read.
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "{code:SetupArgs}"; StatusMsg: "Installing Course Studio on the mod loader"; Flags: runhidden waituntilterminated
; Offered on the finish page, ticked by Inno's own default: the window is the reason for the install.
Filename: "{app}\CourseStudioManager.exe"; Description: "Open Course Studio"; Flags: nowait postinstall skipifsilent

[Code]
const
  GameExeName = 'Disc Golf Masters.exe';
  Il2CppDllName = 'GameAssembly.dll';
  SteamAppId = '2819400';
  LoaderRegistryName = 'loader-mods.json';
  GameRecordName = 'game-root.txt';
  LoaderRecordName = 'loader-root.txt';
  PluginDllName = 'CustomCourseLoader.dll';
  PluginFolderName = 'CustomCourseLoader';
  UninstallLogName = 'course-studio-uninstall-loader.log';
  // The mod loader's manager shortcut: the loader writes it and records it in loader-mods.json, so
  // the loader's own removal takes it out. Named here because the words this setup says about the
  // manager name the file a person can look for.
  LoaderShortcutName = 'Disc Golf Masters Mod Manager.lnk';
  // An apostrophe, spelled the way this script spells one: a path holding one cannot be quoted
  // into a PowerShell command line, so it is looked for rather than assumed away.
  QuoteChar = '''';

var
  DetectedDir: string;
  GameDirValue: string;
  GamePage: TInputDirWizardPage;
  // Where the loader is, read from this folder's own record when the uninstall runs: this plugin can
  // sit in this folder or in the folder of the mod that brought the loader first.
  InstalledLoaderRoot: string;

function ValueAfterKey(const Line: string; const Key: string): string;
var
  P, Q1, Q2: Integer;
  Rest: string;
begin
  Result := '';
  P := Pos(Key, Line);
  if P = 0 then Exit;
  Rest := Copy(Line, P + Length(Key), Length(Line));
  Q1 := Pos('"', Rest);
  if Q1 = 0 then Exit;
  Rest := Copy(Rest, Q1 + 1, Length(Rest));
  Q2 := Pos('"', Rest);
  if Q2 = 0 then Exit;
  // a vdf path writes its separators doubled, and that is what a folder name has to be undone from
  StringChange(Rest, '\\', '\');
  Result := Copy(Rest, 1, Q2 - 1);
end;

procedure AddDir(var Arr: TArrayOfString; const S: string);
var
  I: Integer;
  Known: Boolean;
begin
  if S = '' then Exit;
  Known := False;
  for I := 0 to GetArrayLength(Arr) - 1 do
    if CompareText(Arr[I], S) = 0 then
      Known := True;
  if not Known then begin
    SetArrayLength(Arr, GetArrayLength(Arr) + 1);
    Arr[GetArrayLength(Arr) - 1] := S;
  end;
end;

function SteamRegRoot(I: Integer): Integer;
begin
  case I of
    0: Result := HKLM64;
    1: Result := HKLM32;
    2: Result := HKCU;
  else
    Result := 0;
  end;
end;

procedure SteamInstallPaths(var Paths: TArrayOfString);
var
  I: Integer;
  S: string;
begin
  for I := 0 to 2 do begin
    S := '';
    if RegQueryStringValue(SteamRegRoot(I), 'SOFTWARE\Valve\Steam', 'InstallPath', S) then
      AddDir(Paths, S);
  end;
end;

procedure SteamLibraries(const SteamPath: string; var Libs: TArrayOfString);
var
  Lines: TArrayOfString;
  I: Integer;
  Vdf: string;
begin
  AddDir(Libs, SteamPath);
  Vdf := AddBackslash(SteamPath) + 'steamapps\libraryfolders.vdf';
  if LoadStringsFromFile(Vdf, Lines) then
    for I := 0 to GetArrayLength(Lines) - 1 do
      AddDir(Libs, ValueAfterKey(Lines[I], '"path"'));
end;

procedure DefaultLibraryRoots(var Libs: TArrayOfString);
var
  Roots: TArrayOfString;
  I: Integer;
begin
  SetArrayLength(Roots, 5);
  Roots[0] := 'C:\SteamLibrary';
  Roots[1] := 'D:\SteamLibrary';
  Roots[2] := 'E:\SteamLibrary';
  Roots[3] := 'F:\SteamLibrary';
  Roots[4] := 'C:\Program Files (x86)\Steam';
  for I := 0 to 4 do
    if DirExists(AddBackslash(Roots[I]) + 'steamapps') then
      AddDir(Libs, Roots[I]);
end;

function ShippedInstallInLibrary(const Library: string): string;
var
  Common, Acf, Installdir: string;
  Lines: TArrayOfString;
  I: Integer;
begin
  Result := '';
  Common := AddBackslash(Library) + 'steamapps\common\';
  if FileExists(Common + 'Disc Golf Masters\' + GameExeName) then
    Result := Common + 'Disc Golf Masters';
  // Steam's own record of this app: its installdir survives a folder renamed after install.
  Acf := AddBackslash(Library) + 'steamapps\appmanifest_' + SteamAppId + '.acf';
  if (Result = '') and LoadStringsFromFile(Acf, Lines) then
    for I := 0 to GetArrayLength(Lines) - 1 do begin
      Installdir := ValueAfterKey(Lines[I], '"installdir"');
      if Installdir <> '' then
        if FileExists(Common + Installdir + '\' + GameExeName) then begin
          Result := Common + Installdir;
          Break;
        end;
    end;
end;

function DetectedGameDir: string;
var
  Paths, Libs: TArrayOfString;
  I: Integer;
  Dir: string;
begin
  Result := '';
  SteamInstallPaths(Paths);
  for I := 0 to GetArrayLength(Paths) - 1 do
    SteamLibraries(Paths[I], Libs);
  DefaultLibraryRoots(Libs);
  for I := 0 to GetArrayLength(Libs) - 1 do begin
    Dir := ShippedInstallInLibrary(Libs[I]);
    if (Dir <> '') and FileExists(AddBackslash(Dir) + Il2CppDllName) then begin
      Result := Dir;
      Break;
    end;
  end;
end;

// The game this install wires, for {code:...} in [Run].
function GameFolder(Param: string): string;
begin
  Result := GameDirValue;
end;

// The folder the mod loader's manager shortcut lives in: the loader's own folder under the Start
// Menu's Programs, the same folder the loader writes when nothing names one. Both mods hand over this
// folder, so the manager has one shortcut whoever installed first. Named here for the words this
// setup says about it; the file is the loader's to write and to take out.
function LoaderShortcutDir: string;
begin
  Result := AddBackslash(ExpandConstant('{userprograms}')) + 'Disc Golf Masters';
end;

function ReadRecordFile(const Name: string): string;
var
  Lines: TArrayOfString;
  I: Integer;
  Line: string;
begin
  Result := '';
  if LoadStringsFromFile(AddBackslash(ExpandConstant('{app}')) + Name, Lines) then
    for I := 0 to GetArrayLength(Lines) - 1 do begin
      Line := Trim(Lines[I]);
      if Line <> '' then begin
        Result := Line;
        Break;
      end;
    end;
end;

// The package this setup installed says whether it is a local review build: Setup-CourseStudio.ps1
// refuses a draft package unless it is told to go ahead, and a silent setup must not stop on a box
// nobody is watching.
function PackageIsDraft: Boolean;
var
  Lines: TArrayOfString;
  I: Integer;
begin
  Result := False;
  if LoadStringsFromFile(AddBackslash(ExpandConstant('{app}')) + 'package-manifest.json', Lines) then
    for I := 0 to GetArrayLength(Lines) - 1 do
      if (Pos('draft', Lowercase(Lines[I])) > 0) and (Pos('true', Lowercase(Lines[I])) > 0) then begin
        Result := True;
        Break;
      end;
end;

function GameProcessRunning: Boolean;
var
  Params: string;
  ResultCode: Integer;
begin
  Result := False;
  Params := '/C tasklist /NH /FI "IMAGENAME eq ' + GameExeName +
            '" | findstr /I /C:"' + GameExeName + '" > NUL';
  if not Exec('cmd.exe', Params, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then Exit;
  Result := ResultCode = 0;
end;

// Whether this uninstall was started quietly. WizardSilent is an install-time question: asked during
// an uninstall it raises 'Cannot call WizardSilent function during Uninstall', which Inno reports as
// a fatal internal error and the uninstall does nothing at all - so a refusal meant to be explained
// in words would leave the person with an internal error instead. The uninstall's own command line is
// what says it is quiet.
function UninstallIsQuiet: Boolean;
var
  I: Integer;
  Param: string;
begin
  Result := False;
  for I := 1 to ParamCount() do begin
    Param := ParamStr(I);
    if (CompareText(Copy(Param, 1, 11), '/VERYSILENT') = 0) or
       (CompareText(Copy(Param, 1, 7), '/SILENT') = 0) then begin
      Result := True;
      Break;
    end;
  end;
end;

function SetupArgs(Param: string): string;
var
  App, Gui, LoaderCli, ShortcutDirs, Desktop: string;
begin
  App := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  Result := '-NoProfile -ExecutionPolicy Bypass -File "' + App + '\Setup-CourseStudio.ps1"' +
            ' -GameRoot "' + RemoveBackslashUnlessRoot(GameDirValue) + '"' +
            ' -PackageRoot "' + App + '"' +
            ' -LoaderRoot "' + App + '"' +
            ' -LoaderPackageZip "' + AddBackslash(App) + 'loader-package.zip"' +
            // what the install said, in this folder, for a person who has no console open: a silent
            // setup shows nothing, and these words are the answer when something refuses
            ' -InstallLog "' + AddBackslash(App) + 'setup-install.log"' +
            // the shortcuts are this setup's, so the script makes none of its own
            ' -NoShortcut';
  Gui := AddBackslash(App) + 'vendor\mod-loader\DiscGolfMastersModManager.exe';
  LoaderCli := AddBackslash(App) + 'vendor\mod-loader\loader-cli.ps1';
  if FileExists(Gui) then
    Result := Result + ' -LoaderGui "' + Gui + '"';
  if FileExists(LoaderCli) then
    Result := Result + ' -LoaderCli "' + LoaderCli + '"';
  // This mod's own window and this setup's own file, recorded on the loader. The manager opens the
  // window, which in turn opens the web editor; the editor's cmd stays this mod's program with this
  // mod's courses in it, and naming this setup is what lets a re-install find the folder again when a
  // mod uninstalled from a manager has no folder left.
  Result := Result + ' -ControlPanel "' + AddBackslash(App) + 'CourseStudioManager.exe"';
  Result := Result + ' -Setup "' + ExpandConstant('{srcexe}') + '"';
  // Where the mod loader's manager shortcut goes: the loader's own Start Menu folder, and the Desktop
  // always. The manager is the point of entry to the mods, so its Desktop copy is not the desktopicon
  // box's to choose - that box is the editor's Desktop shortcut alone, and a silent install or a
  // cleared /TASKS list leaves the Desktop with no way into the mods when the box is not ticked.
  // Two folders, joined for one parameter - Tools\Loader.cmd hands the list through cmd.exe as one
  // string, and Setup-CourseStudio.ps1 splits it back.
  ShortcutDirs := LoaderShortcutDir;
  Desktop := RemoveBackslashUnlessRoot(ExpandConstant('{autodesktop}'));
  if Desktop <> '' then
    ShortcutDirs := ShortcutDirs + ';' + Desktop;
  Result := Result + ' -ShortcutDir "' + ShortcutDirs + '"';
  if PackageIsDraft then
    Result := Result + ' -AllowDraft';
end;

function HasFileIn(const Dir: string): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if not DirExists(Dir) then Exit;
  if FindFirst(AddBackslash(Dir) + '*.*', FindRec) then begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) = 0 then begin
          Result := True;
          Break;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

function PluginContentDir(const LoaderRoot: string): string;
begin
  Result := AddBackslash(LoaderRoot) + 'BepInEx\plugins\' + PluginFolderName;
end;

// Your own content: courses and imported maps, gigabytes of bundles this setup never wrote and never
// deletes. The check is the two folders, not the plugin folder as a whole.
function HasPlayerContent(const LoaderRoot: string): Boolean;
begin
  Result := HasFileIn(PluginContentDir(LoaderRoot) + '\Courses') or
            HasFileIn(PluginContentDir(LoaderRoot) + '\Maps');
end;

// Plugin dlls in the loader's plugin folder that are not Course Studio's - another mod loading
// through this loader, whether switched on or switched off by the manager.
function OtherPluginDlls(const LoaderRoot: string): string;
var
  FindRec: TFindRec;
  Plugins: string;
begin
  Result := '';
  Plugins := AddBackslash(AddBackslash(LoaderRoot) + 'BepInEx\plugins');
  if FindFirst(Plugins + '*.dll', FindRec) then begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) = 0 then
          if CompareText(FindRec.Name, PluginDllName) <> 0 then
            Result := Result + FindRec.Name + ' ';
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
  if FindFirst(Plugins + '*.disabled', FindRec) then begin
    try
      repeat
        if CompareText(FindRec.Name, PluginDllName + '.disabled') <> 0 then
          Result := Result + FindRec.Name + ' ';
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

// Where the loader's answer is written while it runs: the uninstaller's own temporary folder, or the
// Windows folder when there is none. The words are read back below and put in Setup's log.
function UninstallTempDir: string;
begin
  Result := ExpandConstant('{tmp}');
  if not DirExists(Result) then
    Result := ExpandConstant('{win}');
end;

// Ask the loader to uninstall this mod: its own files, and the loader itself only when nothing else
// loads through it. The loader's words go to a log file in ASCII, because Windows PowerShell writes a
// redirected pipe as UTF-16 and that reads as noise here.
function RunLoaderUninstall(var Output: string; var Reason: string): Integer;
var
  LoaderScript, Game, LoaderRoot, LogPath, Params: string;
  Lines: TArrayOfString;
  I: Integer;
  ResultCode: Integer;
begin
  Result := 0;
  Output := '';
  Reason := '';
  LoaderScript := AddBackslash(ExpandConstant('{app}')) + 'Tools\Loader.ps1';
  Game := ReadRecordFile(GameRecordName);
  LoaderRoot := ReadRecordFile(LoaderRecordName);
  if (LoaderRoot = '') and FileExists(AddBackslash(ExpandConstant('{app}')) + LoaderRegistryName) then
    LoaderRoot := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  if Game = '' then Reason := 'no game folder is recorded in ' + GameRecordName;
  if LoaderRoot = '' then begin
    if Reason <> '' then Reason := Reason + ' and ';
    Reason := Reason + 'no mod loader folder is recorded in ' + LoaderRecordName;
  end;
  if not FileExists(LoaderScript) then begin
    if Reason <> '' then Reason := Reason + ' and ';
    Reason := Reason + 'no ' + LoaderScript + ' to ask';
  end;
  if Reason <> '' then begin
    Result := 6;
    Exit;
  end;
  if (Pos(QuoteChar, Game) > 0) or (Pos(QuoteChar, LoaderRoot) > 0) or (Pos(QuoteChar, LoaderScript) > 0) then begin
    // A path holding an apostrophe cannot be quoted into a PowerShell command line. Uninstalling
    // anyway would leave the loader's files behind in silence, so the words say what to run instead.
    Result := 6;
    Reason := 'a recorded path holds an apostrophe, which cannot be passed to the loader here: run '
      + LoaderScript + ' -Verb uninstall -Mod coursestudio yourself';
    Exit;
  end;
  LogPath := AddBackslash(UninstallTempDir) + UninstallLogName;
  Params := '-NoProfile -ExecutionPolicy Bypass -Command "& ''' + LoaderScript +
            ''' -Verb uninstall -Mod coursestudio -GameRoot ''' + Game + ''' -LoaderRoot ''' +
            LoaderRoot + ''' 2>&1 | Out-File -Encoding ascii ''' + LogPath + '''; exit $LASTEXITCODE"';
  if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), Params, '',
              SW_HIDE, ewWaitUntilTerminated, ResultCode) then begin
    Result := 1;
    Reason := 'the loader could not be run at all';
    Exit;
  end;
  Result := ResultCode;
  if LoadStringsFromFile(LogPath, Lines) then begin
    for I := 0 to GetArrayLength(Lines) - 1 do
      Output := Output + Trim(Lines[I]) + #13#10;
    DeleteFile(LogPath);
  end;
end;

// A parameter this setup reads from its own command line: /GameDir=<folder>. Inno ignores a parameter
// it does not know, so this is how a silent run names the game - a silent run has no page to ask on,
// and this repo's own test runs install against a copy of the install, not the real one.
function CommandLineValue(const Name: string): string;
var
  I: Integer;
  Param: string;
begin
  Result := '';
  for I := 1 to ParamCount() do begin
    Param := ParamStr(I);
    if CompareText(Copy(Param, 1, Length(Name) + 1), Name + '=') = 0 then begin
      Result := Copy(Param, Length(Name) + 2, Length(Param));
      Break;
    end;
  end;
end;

function GameDirProblem(const Dir: string): string;
var
  Folder: string;
begin
  Result := '';
  if Dir = '' then begin
    Result := 'No folder was chosen.';
    Exit;
  end;
  Folder := RemoveBackslashUnlessRoot(Dir);
  if not FileExists(AddBackslash(Folder) + GameExeName) then begin
    Result := Folder + ' does not hold ' + GameExeName + '. Name the folder Steam installed the game in.';
    Exit;
  end;
  if not FileExists(AddBackslash(Folder) + Il2CppDllName) then begin
    Result := Folder + ' does not hold ' + Il2CppDllName + ', so it is not an IL2CPP install of the game.';
    Exit;
  end;
end;

function InitializeSetup: Boolean;
var
  Problem, Chosen: string;
  I: Integer;
begin
  Result := True;
  for I := 1 to ParamCount() do Log('parameter ' + IntToStr(I) + ': ' + ParamStr(I));
  DetectedDir := DetectedGameDir;
  GameDirValue := DetectedDir;
  if GameProcessRunning then begin
    MsgBox('Disc Golf Masters is running, and a running game holds the mod loader''s files - the'
      + ' doorstop shim in the game folder above all.' + #13#10#10
      + 'Close the game and run this setup again. Nothing has been changed.', mbError, MB_OK);
    Result := False;
    Exit;
  end;
  Chosen := CommandLineValue('/GameDir');
  if Chosen <> '' then begin
    Problem := GameDirProblem(Chosen);
    if Problem <> '' then begin
      Log(Problem);
      // A silent run waits on a MsgBox the way an interactive one does, so the words go to the log
      // and Setup stops rather than opening a window nobody is watching.
      if not WizardSilent() then MsgBox(Problem, mbError, MB_OK);
      Result := False;
      Exit;
    end;
    GameDirValue := Chosen;
  end else if WizardSilent() and (GameDirValue = '') then begin
    // Nothing found and nobody to ask: say so in the log and stop, rather than reaching
    // PrepareToInstall, whose error message a silent run would sit and wait on.
    Log('No Disc Golf Masters install was found through Steam on this machine, and no'
      + ' /GameDir=<folder> was given. ' + GameExeName + ' and ' + Il2CppDllName +
      ' must be in the folder named, or start the game once so Steam records it.');
    Result := False;
    Exit;
  end;
end;

function InitializeUninstall: Boolean;
begin
  Result := True;
  if GameProcessRunning then begin
    Log('Uninstall refused: ' + GameExeName + ' is running and holds the loader files. '
      + 'Close the game and run Uninstall again.');
    if not UninstallIsQuiet then
      MsgBox('Disc Golf Masters is running, and a running game holds the files this uninstall has to'
        + ' delete - the loader in the game folder (winhttp.dll) above all.' + #13#10#10
        + 'Close the game and run Uninstall again. Nothing has been removed.', mbError, MB_OK);
    Result := False;
    Exit;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Output, Reason, Others, LoaderRoot, Message: string;
  Code: Integer;
begin
  if CurUninstallStep = usUninstall then begin
    InstalledLoaderRoot := ReadRecordFile(LoaderRecordName);
    if InstalledLoaderRoot = '' then
      InstalledLoaderRoot := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
    // The loader answers for this mod's files: its plugin dll in the plugin folder of whichever
    // loader carried it, and the loader itself - core, runtime, the game folder's two files, the
    // manager and its shortcut, the registry - only when nothing else loads through it.
    Code := RunLoaderUninstall(Output, Reason);
    Log('Mod loader uninstall of coursestudio answered with ' + IntToStr(Code));
    if Reason <> '' then Log(Reason);
    if Output <> '' then Log(Output);
    if Code <> 0 then begin
      if Reason = '' then
        Reason := 'the loader answered with ' + IntToStr(Code) +
          ': its own files were left where they stand, and your courses and imported maps with them';
      Log('Course Studio''s own files are removed by this uninstall. ' + Reason + '. Run '
        + 'Tools\Loader.ps1 -Verb uninstall -Mod coursestudio once Disc Golf Masters is closed to'
        + ' finish the loader''s side.');
    end;
    Exit;
  end;

  if CurUninstallStep <> usPostUninstall then Exit;

  LoaderRoot := InstalledLoaderRoot;
  Others := OtherPluginDlls(LoaderRoot);

  // The loader's files were unpacked from loader-package.zip rather than installed by this setup, so
  // they are not in Inno's uninstall log: the loader decided whether they go, and what is left of the
  // unpacked folder is only swept when the loader is gone.
  if (LoaderRoot <> '') and FileExists(AddBackslash(LoaderRoot) + LoaderRegistryName) then begin
    Log('The mod loader is still at ' + LoaderRoot + '. Only the files this setup installed go; the'
      + ' loader and what loads through it stay as they are.');
    if not UninstallIsQuiet then begin
      Message := 'Course Studio is uninstalled: its plugin, its editor and its own files are gone.'
        + #13#10#10 + 'The mod loader stayed at ' + LoaderRoot;
      if Others <> '' then
        Message := Message + #13#10 + 'because another mod loads through it: ' + Others;
      Message := Message + #13#10#10 +
        'Your courses and imported maps are where they were, and the mod loader''s manager still'
        + ' lists what is installed: ' + LoaderShortcutDir + '\' + LoaderShortcutName + '.';
      MsgBox(Message, mbInformation, MB_OK);
    end;
    Exit;
  end;

  if LoaderRoot <> '' then begin
    // What was unpacked from loader-package.zip is a staging copy, not the loader's own files: the
    // loader copied what it needed out of it. Inno's uninstall log never saw these files, because
    // the setup program unpacked them after installing, so this is where they go - once the loader
    // is gone, which the check above has already settled.
    if DirExists(AddBackslash(RemoveBackslashUnlessRoot(ExpandConstant('{app}'))) + 'loader-package') then begin
      if DelTree(AddBackslash(RemoveBackslashUnlessRoot(ExpandConstant('{app}'))) + 'loader-package', True, True, True) then
        Log('Removed the unpacked loader archive: a staging copy of files the loader copied out of it.')
      else
        Log('Could not remove the unpacked loader archive. Delete it yourself once nothing holds it.');
    end;
    if HasPlayerContent(LoaderRoot) then begin
      Log('Left in place: ' + PluginContentDir(LoaderRoot) + '\Courses and \Maps - courses and'
        + ' imported maps are the person''s own content, and this uninstall has no claim on them.');
      if not UninstallIsQuiet then
        MsgBox('Course Studio is uninstalled, and the mod loader was removed with it because no other'
          + ' mod loads through it.' + #13#10#10 + 'Your courses and imported maps were left where'
          + ' they are: ' + PluginContentDir(LoaderRoot) + '\Courses and \Maps.'
          + #13#10#10 + 'The game now starts exactly as Steam installed it.',
          mbInformation, MB_OK);
    end else begin
      if CompareText(LoaderRoot, RemoveBackslashUnlessRoot(ExpandConstant('{app}'))) = 0 then
        if not DelTree(LoaderRoot, True, True, True) and DirExists(LoaderRoot) then
          Log('Could not remove ' + LoaderRoot + '. Delete it yourself once nothing holds it.');
    end;
  end;
end;

procedure InitializeWizard;
begin
  GamePage := CreateInputDirPage(wpSelectDir,
    'Where is Disc Golf Masters?',
    'Setup found the game through Steam. Check the folder and continue.',
    'Setup will give this folder two files - winhttp.dll and doorstop_config.ini - that make the game'
    + ' load the mod loader, and takes them out again when the mod is uninstalled. Nothing else in'
    + ' this folder is touched.' + #13#10#10 +
    'If Steam did not say where the game is, browse to the folder holding Disc Golf Masters.exe and'
    + ' GameAssembly.dll.',
    False, '');
  GamePage.Add('');
  // What InitializeSetup settled on - /GameDir when a silent run named one, otherwise what Steam
  // answered. The pages still exist in a silent run, so this must not re-ask Steam: doing that would
  // hand the real install back to a test that named a copy.
  if GameDirValue <> '' then
    GamePage.Values[0] := GameDirValue;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Dir: string;
begin
  Result := True;
  if CurPageID = GamePage.ID then begin
    Dir := GamePage.Values[0];
    if Dir = '' then begin
      MsgBox('Name the folder where Disc Golf Masters is installed.', mbError, MB_OK);
      Result := False;
      Exit;
    end;
    Dir := RemoveBackslashUnlessRoot(Dir);
    if not FileExists(AddBackslash(Dir) + GameExeName) or
       not FileExists(AddBackslash(Dir) + Il2CppDllName) then begin
      MsgBox(Dir + ' is not a Disc Golf Masters IL2CPP install: it needs ' + GameExeName + ' and ' +
        Il2CppDllName + '.', mbError, MB_OK);
      Result := False;
      Exit;
    end;
    GameDirValue := Dir;
  end;
end;
