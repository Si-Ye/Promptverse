Unicode true
!include "MUI2.nsh"
!include "x64.nsh"
Name "Promptverse ${VERSION} (${ARCH})"
OutFile "${INSTALLER}"
InstallDir "$LOCALAPPDATA\Programs\Promptverse\${ARCH}"
RequestExecutionLevel user
SetCompressor /SOLID lzma
VIProductVersion "${NUMERIC_VERSION}"
VIAddVersionKey /LANG=1033 "ProductName" "Promptverse"
VIAddVersionKey /LANG=1033 "ProductVersion" "${VERSION}+${COMMIT}"
VIAddVersionKey /LANG=1033 "FileVersion" "${NUMERIC_VERSION}"
VIAddVersionKey /LANG=1033 "FileDescription" "Promptverse ${ARCH} self-contained installer"
VIAddVersionKey /LANG=1033 "LegalCopyright" "Promptverse and upstream contributors; AGPL-3.0"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "${PAYLOAD}\LICENSE"
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"
!insertmacro MUI_LANGUAGE "English"

Function .onInit
!if "${ARCH}" == "arm64"
    ${IfNot} ${IsNativeARM64}
        MessageBox MB_ICONSTOP "This package requires Windows ARM64."
        Abort
    ${EndIf}
!else
    ${IfNot} ${RunningX64}
        MessageBox MB_ICONSTOP "This package requires 64-bit Windows."
        Abort
    ${EndIf}
!endif
FunctionEnd

Section "Promptverse"
    SetShellVarContext current
    SetOutPath "$INSTDIR"
    File /r "${PAYLOAD}\*"
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    CreateDirectory "$SMPROGRAMS\Promptverse (${ARCH})"
    CreateShortcut "$SMPROGRAMS\Promptverse (${ARCH})\Promptverse.lnk" "$INSTDIR\Cotabby.exe"
    CreateShortcut "$SMPROGRAMS\Promptverse (${ARCH})\Uninstall.lnk" "$INSTDIR\Uninstall.exe"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Promptverse-${ARCH}" "DisplayName" "Promptverse (${ARCH})"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Promptverse-${ARCH}" "DisplayVersion" "${VERSION}"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Promptverse-${ARCH}" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Promptverse-${ARCH}" "InstallLocation" "$INSTDIR"
SectionEnd

Section "Uninstall"
    SetShellVarContext current
    !include "${UNINSTALL_INCLUDE}"
    Delete "$INSTDIR\Uninstall.exe"
    RMDir "$INSTDIR"
    Delete "$SMPROGRAMS\Promptverse (${ARCH})\Promptverse.lnk"
    Delete "$SMPROGRAMS\Promptverse (${ARCH})\Uninstall.lnk"
    RMDir "$SMPROGRAMS\Promptverse (${ARCH})"
    DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\Promptverse-${ARCH}"
SectionEnd
