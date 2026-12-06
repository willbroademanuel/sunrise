; Sunrise installer and uninstaller (NSIS 3, Modern UI 2). Built by ..\build.ps1, which passes:
;   /DVERSION=0.1.0  /DPUBLISH_DIR=<dotnet publish output>  /DOUT_FILE=<setup exe>
;
;   Install:   Welcome > Licence > Location > Options > Installing > Finish
;   Uninstall: Goodbye > Clean up > Removing > Finish
;
; Per-user install (no admin prompt) into %LOCALAPPDATA%\Programs\Sunrise, like most modern Windows apps.
; Artwork comes from make-art.mjs; every bitmap exists at each display scale so nothing is ever stretched.

Unicode true
ManifestDPIAware true          ; otherwise Windows bitmap-scales the whole wizard and it looks blurry
ManifestSupportedOS all
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 64

!ifndef VERSION
  !error "Pass /DVERSION=x.y.z (build.ps1 does this)"
!endif
!ifndef PUBLISH_DIR
  !error "Pass /DPUBLISH_DIR=<folder> (build.ps1 does this)"
!endif
!ifndef OUT_FILE
  !define OUT_FILE "Sunrise-Setup-${VERSION}.exe"
!endif

!define APP_NAME   "Sunrise"
!define APP_ID     "com.watulab.sunrise"
!define COMPANY    "WatuLab Digital"
!define WEBSITE    "https://watulab.com"
!define EXE        "Sunrise.exe"
!define UNINSTALLER "Uninstall Sunrise.exe"
!define UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_ID}"
!define APP_KEY    "Software\WatuLab Digital\Sunrise"
!define ART        "${__FILEDIR__}\art"
!define WINGET_FFMPEG "winget install --id Gyan.FFmpeg.Essentials -e --silent --scope user --accept-source-agreements --accept-package-agreements --disable-interactivity"

Name "${APP_NAME}"
OutFile "${OUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\${APP_NAME}"
InstallDirRegKey HKCU "${APP_KEY}" "InstallLocation"
BrandingText "${COMPANY}"
ShowInstDetails hide
ShowUninstDetails hide

VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "${APP_NAME}"
VIAddVersionKey "CompanyName" "${COMPANY}"
VIAddVersionKey "LegalCopyright" "Copyright (c) 2026 ${COMPANY}. MIT License."
VIAddVersionKey "FileDescription" "${APP_NAME} Setup"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"

!include MUI2.nsh
!include nsDialogs.nsh
!include LogicLib.nsh
!include FileFunc.nsh

; ---- Look ---------------------------------------------------------------------------------------------------
!define MUI_ICON   "${__FILEDIR__}\..\Sunrise\Assets\icon.ico"
!define MUI_UNICON "${__FILEDIR__}\..\Sunrise\Assets\icon.ico"
!define MUI_ABORTWARNING
!define MUI_ABORTWARNING_TEXT "Stop installing Sunrise?"
!define MUI_UNABORTWARNING
!define MUI_HEADERIMAGE
!define MUI_HEADERIMAGE_RIGHT
!define MUI_HEADERIMAGE_BITMAP   "${ART}\header-150.bmp"
!define MUI_HEADERIMAGE_UNBITMAP "${ART}\header-150.bmp"
!define MUI_WELCOMEFINISHPAGE_BITMAP   "${ART}\side-welcome-164.bmp"
!define MUI_UNWELCOMEFINISHPAGE_BITMAP "${ART}\side-bye-164.bmp"
!define MUI_CUSTOMFUNCTION_GUIINIT   SunriseGuiInit
!define MUI_CUSTOMFUNCTION_UNGUIINIT un.SunriseGuiInit

Var HasFFmpeg       ; "1" when ffmpeg.exe was found
Var HasWinget
Var DesktopBox
Var MenuBox
Var FFmpegBox
Var NoDesktop       ; empty = keep (silent installs and updates skip the Options page)
Var NoMenu
Var WantFFmpeg
Var DataBox
Var RecBox
Var WipeData
Var WipeRecordings

; ---- Install pages -----------------------------------------------------------------------------------------
!define MUI_WELCOMEPAGE_TITLE "Good morning! Let's set up Sunrise."
!define MUI_WELCOMEPAGE_TEXT "Sunrise records your screen for tutorials and polishes them for you: smooth zooms where you click, a crisp cursor that glides, and click and whoosh sounds right on cue.$\r$\n$\r$\nRecord once, ship it polished.$\r$\n$\r$\nThis will install Sunrise ${VERSION} for your Windows account. No administrator rights needed.$\r$\n$\r$\nClick Next to continue."
!define MUI_PAGE_CUSTOMFUNCTION_SHOW WelcomeShow
!insertmacro MUI_PAGE_WELCOME

!define MUI_PAGE_HEADER_TEXT "Licence and terms"
!define MUI_PAGE_HEADER_SUBTEXT "Sunrise is free and open source. Please read this before you install."
!define MUI_LICENSEPAGE_TEXT_TOP "Sunrise is provided as is. Scroll to read everything."
!define MUI_LICENSEPAGE_CHECKBOX
!define MUI_LICENSEPAGE_CHECKBOX_TEXT "I have read and accept these terms"
!insertmacro MUI_PAGE_LICENSE "${__FILEDIR__}\license.txt"

!define MUI_PAGE_HEADER_SUBTEXT "Sunrise installs into its own folder, just for you."
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE DirectoryLeave
!insertmacro MUI_PAGE_DIRECTORY

Page custom OptionsShow OptionsLeave

!insertmacro MUI_PAGE_INSTFILES

!define MUI_FINISHPAGE_TITLE "All set. The sun is up!"
!define MUI_FINISHPAGE_TEXT "Sunrise is installed and ready.$\r$\n$\r$\nPress Start recording, show what you want to teach, then stop. Tip: hold Ctrl and scroll while you record to zoom in."
!define MUI_FINISHPAGE_TEXT_LARGE
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Open Sunrise now"
!define MUI_FINISHPAGE_LINK "A product of WatuLab Digital - watulab.com"
!define MUI_FINISHPAGE_LINK_LOCATION "${WEBSITE}"
!define MUI_PAGE_CUSTOMFUNCTION_SHOW FinishShow
!insertmacro MUI_PAGE_FINISH

; ---- Uninstall pages ---------------------------------------------------------------------------------------
!define MUI_WELCOMEPAGE_TITLE "Leaving already?"
!define MUI_WELCOMEPAGE_TEXT "The sun is setting on Sunrise for now.$\r$\n$\r$\nThis will remove Sunrise from your computer. On the next page you can choose whether to keep your settings, your sound library and your recordings.$\r$\n$\r$\nClick Next to continue."
!define MUI_PAGE_CUSTOMFUNCTION_SHOW un.ByeShow
!insertmacro MUI_UNPAGE_WELCOME

UninstPage custom un.CleanShow un.CleanLeave

!insertmacro MUI_UNPAGE_INSTFILES

!define MUI_FINISHPAGE_TITLE "Goodbye for now"
!define MUI_FINISHPAGE_TEXT "Sunrise has been removed.$\r$\n$\r$\nThank you for every tutorial you made with it. Whenever you have something new to show the world, come back. There's always another sunrise."
!define MUI_PAGE_CUSTOMFUNCTION_SHOW un.ByeFinishShow
!insertmacro MUI_UNPAGE_FINISH

!insertmacro MUI_LANGUAGE "English"

; ---- Sharp artwork ------------------------------------------------------------------------------------------
; MUI stretches bitmaps with nearest-neighbour scaling, so at 125-250% they look pixelated. make-art.mjs renders
; each image at every common scale; these macros measure the real control and load the matching file.

; Client width of control HWND in pixels -> $2. Uses $1 and $3; callers save them.
!macro SunriseWidth HWND
  StrCpy $3 ${HWND}
  System::Call '*(i, i, i, i) p .r1'
  System::Call 'user32::GetClientRect(p r3, p r1)'
  System::Call '*$1(i, i, i .r2, i)'
  System::Free $1
!macroend

; Sidebar (164 x 314 at 100%) on a welcome or finish page. KIND: welcome, finish or bye.
!macro SunriseSide KIND HWND
  Push $1
  Push $2
  Push $3
  !insertmacro SunriseWidth ${HWND}
  ${If} $2 < 185
    File "/oname=$PLUGINSDIR\side-${KIND}.bmp" "${ART}\side-${KIND}-164.bmp"
  ${ElseIf} $2 < 226
    File "/oname=$PLUGINSDIR\side-${KIND}.bmp" "${ART}\side-${KIND}-205.bmp"
  ${ElseIf} $2 < 267
    File "/oname=$PLUGINSDIR\side-${KIND}.bmp" "${ART}\side-${KIND}-246.bmp"
  ${ElseIf} $2 < 308
    File "/oname=$PLUGINSDIR\side-${KIND}.bmp" "${ART}\side-${KIND}-287.bmp"
  ${ElseIf} $2 < 370
    File "/oname=$PLUGINSDIR\side-${KIND}.bmp" "${ART}\side-${KIND}-328.bmp"
  ${Else}
    File "/oname=$PLUGINSDIR\side-${KIND}.bmp" "${ART}\side-${KIND}-410.bmp"
  ${EndIf}
  ${NSD_SetStretchedImage} ${HWND} "$PLUGINSDIR\side-${KIND}.bmp" $3
  Pop $3
  Pop $2
  Pop $1
!macroend

; Header (150 x 57 at 100%), top right of the inner pages.
!macro SunriseHeader
  Push $0
  Push $1
  Push $2
  Push $3
  GetDlgItem $0 $HWNDPARENT 1046
  !insertmacro SunriseWidth $0
  ${If} $2 < 170
    File "/oname=$PLUGINSDIR\header.bmp" "${ART}\header-150.bmp"
  ${ElseIf} $2 < 207
    File "/oname=$PLUGINSDIR\header.bmp" "${ART}\header-188.bmp"
  ${ElseIf} $2 < 245
    File "/oname=$PLUGINSDIR\header.bmp" "${ART}\header-225.bmp"
  ${ElseIf} $2 < 282
    File "/oname=$PLUGINSDIR\header.bmp" "${ART}\header-263.bmp"
  ${ElseIf} $2 < 338
    File "/oname=$PLUGINSDIR\header.bmp" "${ART}\header-300.bmp"
  ${Else}
    File "/oname=$PLUGINSDIR\header.bmp" "${ART}\header-375.bmp"
  ${EndIf}
  SetBrandingImage /IMGID=1046 /RESIZETOFIT "$PLUGINSDIR\header.bmp"
  Pop $3
  Pop $2
  Pop $1
  Pop $0
!macroend

Function SunriseGuiInit
  InitPluginsDir
  !insertmacro SunriseHeader
FunctionEnd
Function un.SunriseGuiInit
  InitPluginsDir
  !insertmacro SunriseHeader
FunctionEnd
Function WelcomeShow
  !insertmacro SunriseSide welcome $mui.WelcomePage.Image
FunctionEnd
Function FinishShow
  !insertmacro SunriseSide finish $mui.FinishPage.Image
FunctionEnd
Function un.ByeShow
  !insertmacro SunriseSide bye $mui.WelcomePage.Image
FunctionEnd
Function un.ByeFinishShow
  !insertmacro SunriseSide bye $mui.FinishPage.Image
FunctionEnd

; ---- Shared helpers -----------------------------------------------------------------------------------------

; Asks the user to close Sunrise while its exe is locked. A running exe can be renamed but not opened for writing.
!macro CloseRunning UN
Function ${UN}CloseRunning
  ${IfNot} ${FileExists} "$INSTDIR\${EXE}"
    Return
  ${EndIf}
  retry:
  ClearErrors
  FileOpen $0 "$INSTDIR\${EXE}" a
  ${If} ${Errors}
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "Sunrise is open. Please close it (your edits are saved automatically), then click Retry." /SD IDCANCEL IDRETRY retry
    Quit
  ${EndIf}
  FileClose $0
FunctionEnd
!macroend
!insertmacro CloseRunning ""
!insertmacro CloseRunning "un."

; ---- Install ------------------------------------------------------------------------------------------------

Function .onInit
  ; one copy per user: a newer setup updates the existing install in place
  ReadRegStr $0 HKCU "${APP_KEY}" "InstallLocation"
  ${If} $0 != ""
    StrCpy $INSTDIR $0
  ${EndIf}
  Call NormalizeInstDir
  Call DetectFFmpeg
FunctionEnd

; Sunrise always gets a folder of its own, so the uninstaller can safely remove that whole folder.
Function NormalizeInstDir
  ${GetFileName} "$INSTDIR" $0
  ${If} $0 != "${APP_NAME}"
    StrCpy $INSTDIR "$INSTDIR\${APP_NAME}"
  ${EndIf}
FunctionEnd

Function DirectoryLeave
  Call NormalizeInstDir
FunctionEnd

Function DetectFFmpeg
  StrCpy $HasFFmpeg ""
  SearchPath $0 "ffmpeg.exe"
  ${If} $0 != ""
    StrCpy $HasFFmpeg "1"
  ${ElseIf} ${FileExists} "$LOCALAPPDATA\Microsoft\WinGet\Links\ffmpeg.exe"
    StrCpy $HasFFmpeg "1"
  ${Else}
    FindFirst $1 $0 "$LOCALAPPDATA\Microsoft\WinGet\Packages\Gyan.FFmpeg*"
    FindClose $1
    ${If} $0 != ""
      StrCpy $HasFFmpeg "1"
    ${EndIf}
  ${EndIf}
  StrCpy $HasWinget ""
  SearchPath $0 "winget.exe"
  ${If} $0 != ""
  ${OrIf} ${FileExists} "$LOCALAPPDATA\Microsoft\WindowsApps\winget.exe"
    StrCpy $HasWinget "1"
  ${EndIf}
  ; silent installs fetch FFmpeg too, unless /NOFFMPEG is given
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/NOFFMPEG" $1
  ${If} $HasFFmpeg != "1"
  ${AndIf} $HasWinget == "1"
  ${AndIf} ${Errors}
    StrCpy $WantFFmpeg "1"
  ${EndIf}
FunctionEnd

Function OptionsShow
  !insertmacro MUI_HEADER_TEXT "Options" "A couple of choices, then Sunrise installs."
  nsDialogs::Create 1018
  Pop $0
  ${NSD_CreateLabel} 0 0 100% 12u "Where would you like to find Sunrise?"
  Pop $0
  ${NSD_CreateCheckbox} 8u 16u 100% 12u "Create a &desktop shortcut"
  Pop $DesktopBox
  ${NSD_CreateCheckbox} 8u 31u 100% 12u "Add to the &Start menu"
  Pop $MenuBox
  ${If} $NoDesktop != "1"
    ${NSD_Check} $DesktopBox
  ${EndIf}
  ${If} $NoMenu != "1"
    ${NSD_Check} $MenuBox
  ${EndIf}

  ${If} $HasFFmpeg == "1"
    ${NSD_CreateLabel} 0 58u 100% 24u "Video engine: FFmpeg is already on this computer. Sunrise will use it."
    Pop $0
  ${ElseIf} $HasWinget == "1"
    ${NSD_CreateLabel} 0 58u 100% 12u "Video engine"
    Pop $0
    ${NSD_CreateCheckbox} 8u 72u 100% 12u "Download &FFmpeg now (free, about 30 MB, needed to record)"
    Pop $FFmpegBox
    ${If} $WantFFmpeg == "1"
      ${NSD_Check} $FFmpegBox
    ${EndIf}
    ${NSD_CreateLabel} 20u 86u -20u 30u "FFmpeg is a separate program with its own licence. It comes from Windows Package Manager (winget). You can also install it later from Sunrise."
    Pop $0
    SetCtlColors $0 0x6B7280 transparent
  ${Else}
    ${NSD_CreateLabel} 0 58u 100% 36u "Video engine: Sunrise needs FFmpeg, a free program, to record. Sunrise will show you how to get it when it opens."
    Pop $0
  ${EndIf}
  nsDialogs::Show
FunctionEnd

Function OptionsLeave
  ${NSD_GetState} $DesktopBox $0
  ${NSD_GetState} $MenuBox $1
  StrCpy $NoDesktop ""
  StrCpy $NoMenu ""
  ${If} $0 != ${BST_CHECKED}
    StrCpy $NoDesktop "1"
  ${EndIf}
  ${If} $1 != ${BST_CHECKED}
    StrCpy $NoMenu "1"
  ${EndIf}
  StrCpy $WantFFmpeg ""
  ${If} $HasFFmpeg != "1"
  ${AndIf} $HasWinget == "1"
    ${NSD_GetState} $FFmpegBox $0
    ${If} $0 == ${BST_CHECKED}
      StrCpy $WantFFmpeg "1"
    ${EndIf}
  ${EndIf}
FunctionEnd

Section "Sunrise" SecMain
  SectionIn RO
  Call NormalizeInstDir
  Call CloseRunning

  ; replace the previous version completely (its own folder, so nothing else lives here)
  SetOutPath "$TEMP"
  ${If} ${FileExists} "$INSTDIR\${EXE}"
    DetailPrint "Removing the previous version..."
    RMDir /r "$INSTDIR"
  ${EndIf}

  SetOutPath "$INSTDIR"
  DetailPrint "Copying Sunrise..."
  File /r "${PUBLISH_DIR}\*.*"
  WriteUninstaller "$INSTDIR\${UNINSTALLER}"

  ; shortcuts
  ${If} $NoMenu != "1"
    CreateShortCut "$SMPROGRAMS\${APP_NAME}.lnk" "$INSTDIR\${EXE}" "" "$INSTDIR\${EXE}" 0 SW_SHOWNORMAL "" "Record polished tutorials"
  ${Else}
    Delete "$SMPROGRAMS\${APP_NAME}.lnk"
  ${EndIf}
  ${If} $NoDesktop != "1"
    CreateShortCut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\${EXE}" "" "$INSTDIR\${EXE}" 0 SW_SHOWNORMAL "" "Record polished tutorials"
  ${Else}
    Delete "$DESKTOP\${APP_NAME}.lnk"
  ${EndIf}

  ; Apps & features entry
  WriteRegStr HKCU "${APP_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayName" "${APP_NAME}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayIcon" "$INSTDIR\${EXE},0"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINST_KEY}" "Publisher" "${COMPANY}"
  WriteRegStr HKCU "${UNINST_KEY}" "URLInfoAbout" "${WEBSITE}"
  WriteRegStr HKCU "${UNINST_KEY}" "HelpLink" "${WEBSITE}"
  WriteRegStr HKCU "${UNINST_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINST_KEY}" "UninstallString" '"$INSTDIR\${UNINSTALLER}"'
  WriteRegStr HKCU "${UNINST_KEY}" "QuietUninstallString" '"$INSTDIR\${UNINSTALLER}" /S'
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoRepair" 1
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD HKCU "${UNINST_KEY}" "EstimatedSize" "$0"

  ${If} $WantFFmpeg == "1"
    DetailPrint "Downloading FFmpeg with winget. This can take a minute..."
    nsExec::ExecToLog '${WINGET_FFMPEG}'
    Pop $0
    ${If} $0 == "0"
      DetailPrint "FFmpeg is ready."
    ${Else}
      DetailPrint "FFmpeg couldn't be downloaded now ($0). Sunrise will offer it again when it opens."
    ${EndIf}
  ${EndIf}

  System::Call 'shell32::SHChangeNotify(i 0x8000000, i 0, p 0, p 0)'
SectionEnd

; ---- Uninstall ----------------------------------------------------------------------------------------------

Function un.onInit
  StrCpy $WipeData ""
  StrCpy $WipeRecordings ""
FunctionEnd

; Off by default. Updates never run this uninstaller, so nothing here can wipe data by accident.
Function un.CleanShow
  !insertmacro MUI_HEADER_TEXT "Clean up" "Keep your things, or take everything with you?"
  nsDialogs::Create 1018
  Pop $0
  ${NSD_CreateLabel} 0 0 100% 20u "Sunrise keeps a few things on this computer so it's ready if you come back. Leave the boxes empty to keep them."
  Pop $0
  ${NSD_CreateCheckbox} 0 26u 100% 12u "Delete my settings and sound library"
  Pop $DataBox
  ${NSD_CreateLabel} 12u 40u -12u 12u "Your preferences and imported sounds, in %APPDATA%\Sunrise"
  Pop $0
  SetCtlColors $0 0x6B7280 transparent
  ${NSD_CreateCheckbox} 0 60u 100% 12u "Also delete all my recordings"
  Pop $RecBox
  ${NSD_CreateLabel} 12u 74u -12u 20u "Every project in Videos\Sunrise: raw recordings and edits. Videos you exported to other folders are not touched."
  Pop $0
  SetCtlColors $0 0x6B7280 transparent
  ${NSD_CreateLabel} 0 104u 100% 20u "Deleting can't be undone."
  Pop $0
  SetCtlColors $0 0xB4232A transparent
  ${If} $WipeData == "1"
    ${NSD_Check} $DataBox
  ${EndIf}
  ${If} $WipeRecordings == "1"
    ${NSD_Check} $RecBox
  ${EndIf}
  nsDialogs::Show
FunctionEnd

Function un.CleanLeave
  ${NSD_GetState} $DataBox $0
  ${NSD_GetState} $RecBox $1
  StrCpy $WipeData ""
  StrCpy $WipeRecordings ""
  ${If} $0 == ${BST_CHECKED}
    StrCpy $WipeData "1"
  ${EndIf}
  ${If} $1 == ${BST_CHECKED}
    MessageBox MB_YESNO|MB_ICONEXCLAMATION|MB_DEFBUTTON2 "Delete every recording in Videos\Sunrise? This can't be undone." IDYES +2
    Abort
    StrCpy $WipeRecordings "1"
  ${EndIf}
FunctionEnd

Section "Uninstall"
  Call un.CloseRunning

  Delete "$SMPROGRAMS\${APP_NAME}.lnk"
  Delete "$DESKTOP\${APP_NAME}.lnk"

  SetOutPath "$TEMP"
  ${GetFileName} "$INSTDIR" $0
  ${If} $0 == "${APP_NAME}"
    RMDir /r "$INSTDIR"
  ${Else}
    ; never remove a folder Sunrise doesn't own
    Delete "$INSTDIR\${EXE}"
    Delete "$INSTDIR\${UNINSTALLER}"
    RMDir "$INSTDIR"
  ${EndIf}

  DeleteRegKey HKCU "${UNINST_KEY}"
  DeleteRegKey HKCU "${APP_KEY}"
  DeleteRegKey /ifempty HKCU "Software\WatuLab Digital"

  ${If} $WipeData == "1"
    RMDir /r "$APPDATA\${APP_NAME}"
  ${EndIf}
  ${If} $WipeRecordings == "1"
    RMDir /r "$VIDEOS\${APP_NAME}"
  ${EndIf}

  System::Call 'shell32::SHChangeNotify(i 0x8000000, i 0, p 0, p 0)'
SectionEnd
