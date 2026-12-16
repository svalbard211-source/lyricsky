; LyricSky installer (Inno Setup 6)
; Built by .github/workflows/release.yml:
;   ISCC /DAppVersion=1.2.3 /DPublishDir=..\publish /DDepsDir=deps installer\LyricSky.iss
; PublishDir: output of "dotnet publish" (self-contained, win-x64).
; DepsDir: vc_redist.x64.exe and MicrosoftEdgeWebview2Setup.exe, downloaded from Microsoft by the workflow.
; The voice models are not in the installer: it downloads them from their original sources while installing
; (see [Code], PrepareToInstall). Needs Inno Setup 6.2 or later.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\publish"
#endif
#ifndef DepsDir
  #define DepsDir "deps"
#endif
#define AppName "LyricSky"
#define AppExe "LyricSky.exe"

; Voice models: same files, sizes and SHA-256 checksums as src/Models.cs (the release workflow checks that they match).
; Kim Vocal 2 has no published license: it is never shipped, only fetched from the public UVR model release.
#define KimUrl     "https://github.com/TRvlvr/model_repo/releases/download/all_public_uvr_models/Kim_Vocal_2.onnx"
#define KimName    "kim-vocal-2.onnx"
#define KimSize    "66759214"
#define KimSha     "CE74EF3B6A6024CE44211A07BE9CF8BC6D87728CC852A68AB34EB8E58CDE9C8B"
#define WhisperRev "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/"
#define SmallUrl   WhisperRev + "ggml-small-q5_1.bin"
#define SmallName  "whisper-small-q5_1.bin"
#define SmallSize  "190085487"
#define SmallSha   "AE85E4A935D7A567BD102FE55AFC16BB595BDB618E11B2FC7591BC08120411BB"
#define TurboUrl   WhisperRev + "ggml-large-v3-turbo-q5_0.bin"
#define TurboName  "whisper-large-v3-turbo-q5_0.bin"
#define TurboSize  "574041195"
#define TurboSha   "394221709CD5AD1F40C46E6031CA61BCE88931E6E088C188294C6D5A55FFA7E2"

[Setup]
AppId={{7C1B6E52-4D0A-4E7B-9C51-3F2A9E8D61B4}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=LyricSky contributors
AppPublisherURL=https://github.com/svalbard211-source/lyricsky
AppSupportURL=https://github.com/svalbard211-source/lyricsky/issues
; per-user install: no administrator rights needed
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#AppName}
DisableProgramGroupPage=yes
DisableDirPage=yes
DisableReadyPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=Output
OutputBaseFilename=LyricSky-Setup-{#AppVersion}
SetupIconFile=..\src\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ShowLanguageDialog=no
CloseApplications=yes
RestartApplications=no
; room for the voice models downloaded during installation (about 830 MB)
ExtraDiskSpaceRequired=835000000

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[CustomMessages]
en.StartWithWindows=Start LyricSky when Windows starts
fr.StartWithWindows=Lancer LyricSky au démarrage de Windows
en.DesktopIcon=Create a desktop shortcut
fr.DesktopIcon=Créer un raccourci sur le bureau
en.InstallingVC=Installing the Microsoft Visual C++ runtime...
fr.InstallingVC=Installation du runtime Microsoft Visual C++...
en.InstallingWebView=Installing Microsoft Edge WebView2...
fr.InstallingWebView=Installation de Microsoft Edge WebView2...
en.LaunchNow=Start LyricSky now
fr.LaunchNow=Lancer LyricSky maintenant
en.VCFailed=The Microsoft Visual C++ runtime could not be installed.%n%nLyricSky will run, but lining lyrics up with the singing and the voice models need it. You can install it later from:%nhttps://aka.ms/vs/17/release/vc_redist.x64.exe
fr.VCFailed=Le runtime Microsoft Visual C++ n'a pas pu être installé.%n%nLyricSky fonctionnera, mais le calage des paroles sur la voix et les modèles de voix en ont besoin. Vous pourrez l'installer plus tard depuis :%nhttps://aka.ms/vs/17/release/vc_redist.x64.exe
en.ModelsCaption=Downloading the voice models
fr.ModelsCaption=Téléchargement des modèles de voix
en.ModelsDescription=LyricSky downloads its voice models once (about %1 MB). Without Internet, the installation still finishes and LyricSky gets them later by itself.
fr.ModelsDescription=LyricSky télécharge une fois ses modèles de voix (environ %1 Mo). Sans Internet, l'installation se termine quand même et LyricSky les récupère plus tard tout seul.

[Tasks]
; off by default: LyricSky only starts with Windows if the user asks for it
Name: "autostart"; Description: "{cm:StartWithWindows}"; Flags: unchecked
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; Flags: unchecked

[InstallDelete]
; files of an older version that this one may no longer ship
Type: filesandordirs; Name: "{app}\web"
Type: filesandordirs; Name: "{app}\runtimes"
Type: filesandordirs; Name: "{app}\licenses"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#DepsDir}\vc_redist.x64.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: NeedsVCRedist
Source: "{#DepsDir}\MicrosoftEdgeWebview2Setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: NeedsWebView2

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#AppName}"; ValueData: """{app}\{#AppExe}"" --background"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
; The Visual C++ runtime is installed for the whole machine, so Windows asks for permission (UAC) only if it is missing.
Filename: "{tmp}\vc_redist.x64.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: "{cm:InstallingVC}"; Flags: shellexec waituntilterminated; Check: NeedsVCRedist; AfterInstall: WarnIfVCMissing
; Without admin rights, the WebView2 bootstrapper installs the runtime for the current user.
Filename: "{tmp}\MicrosoftEdgeWebview2Setup.exe"; Parameters: "/silent /install"; StatusMsg: "{cm:InstallingWebView}"; Flags: waituntilterminated; Check: NeedsWebView2
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchNow}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; settings, lyrics cache, logs and the voice models (about 830 MB)
Type: filesandordirs; Name: "{localappdata}\LyricSky"

[Code]
// ---------- voice models, downloaded while installing ----------
// No question and no checkbox: Kim Vocal 2 always, Whisper only if the processor has AVX2 (whisper.cpp needs it).
// Each file is checked against its SHA-256 checksum by the download page itself, then moved to
// %LOCALAPPDATA%\LyricSky\models next to a ".ok" file ("CHECKSUM SIZE"), the same marker the app writes: the app then
// knows the file is verified. A model that fails (no Internet, server down, Abort clicked) is simply left out: the
// installation goes on, and LyricSky downloads it later in the background.
const
  PF_AVX2_INSTRUCTIONS_AVAILABLE = 40;

// Win32 BOOL is a 32-bit integer
function IsProcessorFeaturePresent(ProcessorFeature: Cardinal): Integer;
  external 'IsProcessorFeaturePresent@kernel32.dll stdcall';

var
  ModelsPage: TDownloadWizardPage;
  ModelsStopped: Boolean;

// Windows versions that don't know this feature answer "no": Whisper is then left to the app, which checks the processor itself
function HasAvx2: Boolean;
begin
  Result := IsProcessorFeaturePresent(PF_AVX2_INSTRUCTIONS_AVAILABLE) <> 0;
end;

function ModelsDir: String;
begin
  Result := ExpandConstant('{localappdata}\{#AppName}\models');
end;

// already downloaded and verified (by an earlier installation or by the app): nothing to do
function ModelReady(const Name, Sha, Size: String): Boolean;
var
  Ok: AnsiString;
begin
  Result := FileExists(ModelsDir + '\' + Name) and LoadStringFromFile(ModelsDir + '\' + Name + '.ok', Ok) and
            (CompareText(Trim(String(Ok)), Sha + ' ' + Size) = 0);
end;

procedure DownloadModel(const Url, Name, Sha, Size: String);
var
  Tmp, Dest: String;
begin
  if ModelsStopped then Exit;
  if ModelReady(Name, Sha, Size) then
  begin
    Log('Voice model already there: ' + Name);
    Exit;
  end;
  ModelsPage.Clear;
  ModelsPage.Add(Url, Name, Lowercase(Sha));   // downloaded to {tmp}\Name, refused if the checksum differs
  try
    ModelsPage.Download;
  except
    Log('Voice model not downloaded (LyricSky will get it later): ' + Name + ': ' + GetExceptionMessage);
#if VER >= EncodeVer(6,3,0)
    if ModelsPage.AbortedByUser then ModelsStopped := True;   // Abort stops the other downloads too
#endif
    Exit;
  end;
  Tmp := ExpandConstant('{tmp}\') + Name;
  Dest := ModelsDir + '\' + Name;
  if not ForceDirectories(ModelsDir) then
  begin
    Log('Cannot create ' + ModelsDir);
    Exit;
  end;
  DeleteFile(Dest + '.ok');
  DeleteFile(Dest);
  // {tmp} is usually on the same drive: a rename, no copy
  if not RenameFile(Tmp, Dest) then
    if not FileCopy(Tmp, Dest, False) then
    begin
      Log('Cannot move the voice model to ' + Dest);
      Exit;
    end;
  if SaveStringToFile(Dest + '.ok', Uppercase(Sha) + ' ' + Size, False) then
    Log('Voice model downloaded and verified: ' + Name)
  else
    Log('Cannot write ' + Dest + '.ok');
end;

procedure InitializeWizard;
var
  TotalMB: String;
begin
  if HasAvx2 then TotalMB := '830' else TotalMB := '67';
  ModelsPage := CreateDownloadPage(CustomMessage('ModelsCaption'), FmtMessage(CustomMessage('ModelsDescription'), [TotalMB]), nil);
#if VER >= EncodeVer(6,3,0)
  ModelsPage.ShowBaseNameInsteadOfUrl := True;
#endif
end;

// Called once just before the files are installed, also for silent installs (the Ready page is turned off,
// so NextButtonClick(wpReady) would never run). Never returns an error: the installation always goes on.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Avx2: Boolean;
begin
  Result := '';
  Avx2 := HasAvx2;
  if not Avx2 then Log('No AVX2: Whisper is not downloaded');
  if ModelReady('{#KimName}', '{#KimSha}', '{#KimSize}') and
     (not Avx2 or (ModelReady('{#SmallName}', '{#SmallSha}', '{#SmallSize}') and ModelReady('{#TurboName}', '{#TurboSha}', '{#TurboSize}'))) then
    Exit;
  ModelsStopped := False;
  ModelsPage.Show;
  try
    // smallest and most useful first
    DownloadModel('{#KimUrl}', '{#KimName}', '{#KimSha}', '{#KimSize}');
    if Avx2 then
    begin
      DownloadModel('{#SmallUrl}', '{#SmallName}', '{#SmallSha}', '{#SmallSize}');
      DownloadModel('{#TurboUrl}', '{#TurboName}', '{#TurboSha}', '{#TurboSize}');
    end;
  finally
    ModelsPage.Hide;
  end;
end;

// Visual C++ 2015-2022 x64 runtime: needed by ONNX Runtime and whisper.cpp.
// Recent ONNX Runtime builds need 14.40 (Visual Studio 2022 17.10) or later.
// The redistributable records itself under the 32-bit registry view; the 64-bit view is checked too, just in case.
function VCRedistOk(Root: Integer): Boolean;
var
  Installed, Major, Minor: Cardinal;
  Key: String;
begin
  Key := 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64';
  Result := RegQueryDWordValue(Root, Key, 'Installed', Installed) and (Installed = 1) and
            RegQueryDWordValue(Root, Key, 'Major', Major) and RegQueryDWordValue(Root, Key, 'Minor', Minor) and
            ((Major > 14) or ((Major = 14) and (Minor >= 40)));
end;

function NeedsVCRedist: Boolean;
begin
  Result := not (VCRedistOk(HKLM32) or VCRedistOk(HKLM64));
end;

// The permission prompt for the C++ runtime may have been refused: say what that means instead of failing silently later.
procedure WarnIfVCMissing;
begin
  if NeedsVCRedist then
    SuppressibleMsgBox(CustomMessage('VCFailed'), mbInformation, MB_OK, IDOK);
end;

// Before files are removed: stop LyricSky and its WebView2 helper processes (/T: the whole process tree),
// then give them a moment to let go of %LOCALAPPDATA%\LyricSky so that it can be deleted.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /T /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, Code);
    Sleep(1500);
  end;
end;

// WebView2 Evergreen runtime: present on Windows 11 and most Windows 10 PCs.
// Documented check: a "pv" version other than empty or 0.0.0.0 under the EdgeUpdate client key.
function WebView2Version(Root: Integer; Key: String): String;
begin
  if not RegQueryStringValue(Root, Key, 'pv', Result) then Result := '';
end;

function NeedsWebView2: Boolean;
var
  V: String;
begin
  V := WebView2Version(HKLM32, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}');
  if (V = '') or (V = '0.0.0.0') then
    V := WebView2Version(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}');
  Result := (V = '') or (V = '0.0.0.0');
end;
