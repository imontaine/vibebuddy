Unicode true
!include "MUI2.nsh"
!include "x64.nsh"
!include "LogicLib.nsh"
!define VERSION "0.1.0"
!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\BuddyPair"
Name "BuddyPair"
OutFile "BuddyPair-${VERSION}-windows-x64-setup.exe"
InstallDir "$LOCALAPPDATA\Programs\BuddyPair"
RequestExecutionLevel user
SetCompressor /SOLID lzma
VIProductVersion "0.1.0.0"
VIAddVersionKey "ProductName" "BuddyPair"
VIAddVersionKey "FileDescription" "BuddyPair for Windows"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "BuddyPair contributors, GPL-3.0-or-later"

!define MUI_WELCOMEPAGE_TITLE "Install BuddyPair"
!define MUI_WELCOMEPAGE_TEXT "Use two VibeBuddy boxes for Claude Code and Codex.$\r$\n$\r$\nConnect both agents in VibeBuddy first, then quit it from the tray. Connect each box by USB. You can choose which box watches each agent when you start BuddyPair.$\r$\n$\r$\nThis unofficial companion installs only for your Windows account."
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\BuddyPair.exe"
!define MUI_FINISHPAGE_RUN_PARAMETERS "--appearance"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

!macro CheckClosed file
  ${If} ${FileExists} "$INSTDIR\${file}"
    ClearErrors
    FileOpen $0 "$INSTDIR\${file}" a
    ${If} ${Errors}
      MessageBox MB_OK|MB_ICONSTOP "Quit BuddyPair from the tray and try again." /SD IDOK
      Abort
    ${EndIf}
    FileClose $0
  ${EndIf}
!macroend

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_OK|MB_ICONSTOP "BuddyPair requires 64-bit Windows." /SD IDOK
    Abort
  ${EndIf}
  SetRegView 64
  ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
  ${If} $0 < 528040
    MessageBox MB_OK|MB_ICONSTOP "Install .NET Framework 4.8 or later, then run setup again." /SD IDOK
    Abort
  ${EndIf}
  IfFileExists "$LOCALAPPDATA\Programs\VibeBuddy\vibebuddyd.exe" +3
  MessageBox MB_OK|MB_ICONSTOP "Install the official VibeBuddy Windows app for this account first, then run setup again." /SD IDOK
  Abort
  !insertmacro CheckClosed "BuddyPair.exe"
  !insertmacro CheckClosed "BuddyPair.Service.exe"
FunctionEnd

Section "BuddyPair"
  SetShellVarContext current
  SetOutPath "$INSTDIR"
  File "BuddyPair.exe"
  File "BuddyPair.exe.config"
  File "BuddyPair.Service.exe"
  File "README.md"
  SetOutPath "$INSTDIR\licenses"
  File "licenses\LICENSE"
  File "licenses\LICENSE-ASSETS"
  File "licenses\THIRD-PARTY-APP.txt"
  File "licenses\SOURCE.txt"
  SetOutPath "$INSTDIR"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "$SMPROGRAMS\BuddyPair.lnk" "$INSTDIR\BuddyPair.exe" "--appearance"
  WriteRegStr HKCU "${KEY}" "DisplayName" "BuddyPair"
  WriteRegStr HKCU "${KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${KEY}" "DisplayIcon" "$INSTDIR\BuddyPair.exe"
  WriteRegStr HKCU "${KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "${KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${KEY}" "NoRepair" 1
SectionEnd

Function un.onInit
  SetRegView 64
  !insertmacro CheckClosed "BuddyPair.exe"
  !insertmacro CheckClosed "BuddyPair.Service.exe"
FunctionEnd

Section "Uninstall"
  SetShellVarContext current
  Delete "$SMPROGRAMS\BuddyPair.lnk"
  DeleteRegKey HKCU "${KEY}"
  Delete "$INSTDIR\BuddyPair.exe"
  Delete "$INSTDIR\BuddyPair.exe.config"
  Delete "$INSTDIR\BuddyPair.Service.exe"
  Delete "$INSTDIR\README.md"
  Delete "$INSTDIR\licenses\LICENSE"
  Delete "$INSTDIR\licenses\LICENSE-ASSETS"
  Delete "$INSTDIR\licenses\THIRD-PARTY-APP.txt"
  Delete "$INSTDIR\licenses\SOURCE.txt"
  RMDir "$INSTDIR\licenses"
  Delete "$INSTDIR\Uninstall.exe"
  ; Keep the user's USB assignments and per-device settings on uninstall.
  RMDir "$INSTDIR"
SectionEnd
