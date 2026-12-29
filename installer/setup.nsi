Unicode true
ManifestDPIAware true
RequestExecutionLevel user
!ifdef WithFonts
  SetCompressor zlib
!else
  SetCompressor /SOLID lzma
  SetCompressorDictSize 32
!endif
SetDatablockOptimize on
AllowSkipFiles off
!include "WinMessages.nsh"
!include "x64.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"
!include "WordFunc.nsh"
!include "Win\COM.nsh"

!define Product "HOYO LACR+"
!define AppFile "${Product}.exe"
!define RemoveFile "卸载 HOYO LACR+.exe"
Name "${Product}"
OutFile "${Target}"
VIProductVersion "${BuildNumber}"
VIAddVersionKey "ProductName" "${Product}"
VIAddVersionKey "ProductVersion" "${BuildName}"
VIAddVersionKey "FileVersion" "${BuildNumber}"
!ifdef WithFonts
  VIAddVersionKey "FileDescription" "${Product} 内置字库安装程序"
!else
  VIAddVersionKey "FileDescription" "${Product} 安装程序"
!endif
VIAddVersionKey "LegalCopyright" "HOYO LACR+"

!ifdef TestInstall
  !define RunningMutex "Local\HOYO.LACR.InstallTest.${TestInstall}"
  !define Key "Software\HOYO.LACR.InstallTest.${TestInstall}"
  !define Programs "$INSTDIR\..\qa-menu"
  !define Desktop "$INSTDIR\..\qa-desktop"
  InstallDir "$EXEDIR\qa-app"
!else
  !define RunningMutex "Local\HOYO.LACR.Plus.Public.v2"
  !define Key "Software\Microsoft\Windows\CurrentVersion\Uninstall\HOYO.LACR.Plus"
  !define Programs "$SMPROGRAMS"
  !define Desktop "$DESKTOP"
  InstallDir "$LOCALAPPDATA\Programs\HoYoLacr"
!endif

!ifdef WithFonts
  !define Edition "fonts"
!else
  !define Edition "standard"
!endif
; WPF owns the interactive pages. The NSIS worker remains the sole writer
; of installed files, registry entries and shortcuts.
Icon "..\desktop\Launcher.ico"
UninstallIcon "..\desktop\Launcher.ico"
LoadLanguageFile "${NSISDIR}\Contrib\Language files\SimpChinese.nlf"
AutoCloseWindow true

Var WizardProcess
Var WizardPid
Var WizardMode
Var WizardChoice
Var WizardFile
Var Recovery

!ifndef AppDigest
  !ifdef TestInstall
    !define AppDigest "0"
  !else
    !error "Missing installer payload digest"
  !endif
!endif

!ifndef InterAt
  !ifdef TestInstall
    !define InterAt -1
  !else
    !error "Missing Inter resource location"
  !endif
!endif

!macro Stage Name
  ${If} $WizardProcess != ""
    FileOpen $WizardFile "$PLUGINSDIR\stage" w
    FileWriteUTF16LE $WizardFile "${Name}"
    FileClose $WizardFile
    ClearErrors
  ${EndIf}
!macroend

!macro WizardFunctions Prefix
Function ${Prefix}StartWizard
  IfSilent done
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  File "/oname=Wizard.exe" "${Wizard}"
  !if "${Prefix}" == ""
    ; Compare same-build reinstallations against our own uninstaller, never run the old one.
    StrCmp $WizardMode "install" 0 +2
    WriteUninstaller "$PLUGINSDIR\matching-uninstaller.exe"
    ; The installer reuses these same NSIS blocks in InstallFiles / InstallFonts.
    ; The uninstaller reads verified bytes from the installed copy instead.
    !if ${InterAt} >= 0
      File "/oname=font-source.bin" "${AppSource}"
    !else
      File "/oname=InterLatin.ttf" "..\assets\InterLatin.ttf"
    !endif
    !ifdef WithFonts
      SetCompress off
      File "/oname=MiSansVF.ttf" "..\assets\MiSansVF.ttf"
      File "/oname=MiSansL3.otf" "..\assets\MiSansL3.otf"
      SetCompress auto
    !endif
  !endif
  ClearErrors
  FileOpen $WizardFile "$PLUGINSDIR\initial" w
  FileWriteUTF16LE $WizardFile "$INSTDIR"
  FileClose $WizardFile
  IfErrors problem
  ; NSIS 3.13 x86 Unicode worker, including on 64-bit Windows. Keep the
  ; process handle so cancellation and unexpected UI exits never imply consent.
  System::Call 'kernel32::GetCurrentProcessId()i.r3'
  System::Alloc 68
  Pop $0
  System::Call '*$0(i 68)'
  System::Alloc 16
  Pop $1
  System::Call 'kernel32::CreateProcessW(w "$PLUGINSDIR\Wizard.exe",w "Wizard.exe $3 $WizardMode ${Edition} ${BuildName} ${SizeKB} ${InterAt} ${AppDigest}",p 0,p 0,i 0,i 0,p 0,w "$PLUGINSDIR",p r0,p r1)i.r2'
  System::Free $0
  System::Call '*$1(p .r0,p .r3,i .r4)'
  System::Free $1
  StrCmp $2 1 0 problem
  StrCpy $WizardProcess $0
  StrCpy $WizardPid $4
  System::Call 'kernel32::CloseHandle(p r3)'
  wait:
    System::Call 'kernel32::WaitForSingleObject(p $WizardProcess,i 75)i.r0'
    StrCmp $0 258 polling
    Call ${Prefix}CloseWizard
    StrCmp $WizardChoice 0 cancel problem
  polling:
    IfFileExists "$PLUGINSDIR\selected" 0 wait
    ClearErrors
    FileOpen $WizardFile "$PLUGINSDIR\selected" r
    FileReadUTF16LE $WizardFile $0
    FileClose $WizardFile
    IfErrors problem
    StrCmp $0 "" problem
    ; A manual upgrade and a removal must keep the registered path, even
    ; if the directory displayed by the UI was altered.
    StrCmp $WizardMode "install" 0 accepted
    StrCpy $INSTDIR "$0"
    IfFileExists "$PLUGINSDIR\recovery" 0 accepted
    StrCpy $Recovery 1
  accepted:
    ; Suppress only the built-in pages. Restore interactive prompts in
    ; the section. Explicit /S never starts the wizard.
    SetSilent silent
    Goto done
  cancel:
    SetErrorLevel 1
    Abort
  problem:
    MessageBox MB_OK|MB_ICONSTOP "安装向导未能正常运行。请检查临时目录权限后重试。"
    SetErrorLevel 17
    Abort
  done:
FunctionEnd

Function ${Prefix}CloseWizard
  StrCpy $WizardChoice 0
  ${If} $WizardProcess != ""
    System::Call 'kernel32::WaitForSingleObject(p $WizardProcess,i -1)i.r0'
    System::Call 'kernel32::GetExitCodeProcess(p $WizardProcess,*i .r0)'
    StrCpy $WizardChoice $0
    System::Call 'kernel32::CloseHandle(p $WizardProcess)'
    StrCpy $WizardProcess ""
  ${EndIf}
FunctionEnd
!macroend
!insertmacro WizardFunctions ""
!insertmacro WizardFunctions "un."

Var Previous
Var Orphan
Var ScopedInstall
Var UpdateSource
Var UpdateRequested
Var AutoUpdate
Var WaitTicks
Var Installed
Var StagedApp
Var StagedRemoval
Var PriorRemoval
Var FontFolder
Var CheckFonts
Var FontMask
!ifdef WithFonts
  Var StagedFont
  Var NewFonts
!endif

!macro CheckApp
  StrCpy $WaitTicks 0
  ${Do}
    System::Call 'kernel32::OpenMutexW(i 0x100000,i 0,w "${RunningMutex}")p.r0 ?e'
    Pop $1
    ${If} $0 == 0
      ${If} $1 == 2
        ${ExitDo}
      ${EndIf}
    ${Else}
      ; Holding the handle open would keep the old instance's mutex alive.
      System::Call 'kernel32::CloseHandle(p r0)'
      ${If} $UpdateRequested == 1
      ${AndIf} $WaitTicks < 200
        Sleep 100
        IntOp $WaitTicks $WaitTicks + 1
        ${Continue}
      ${EndIf}
    ${EndIf}
    StrCpy $WaitTicks 0
    MessageBox MB_ICONEXCLAMATION|MB_RETRYCANCEL "尚未确认 HOYO LACR+ 已退出。请先关闭启动器，再点击「重试」继续。" /SD IDCANCEL IDRETRY +3
    SetErrorLevel 10
    Abort
  ${Loop}
!macroend

; The flag alone never authorizes an unattended install. Never take a target
; directory or an executable command from the launcher's environment.
Function ReadUpdateRequest
  ReadEnvStr $UpdateSource "LACR_UPDATE_SOURCE"
  System::Call 'kernel32::SetEnvironmentVariableW(w "LACR_UPDATE_SOURCE",p 0)'
  ${GetParameters} $0
  ClearErrors
  ${GetOptionsS} "$0" "/LACRUPDATE" $1
  ${IfNot} ${Errors}
    SetSilent normal
  ${EndIf}
  StrCmpS $0 "/LACRUPDATE" 0 done
  SetSilent normal
  StrCmp $UpdateSource "" done
  ; NSIS removes /D= from $CMDLINE. Also check the original argument count.
  System::Call 'kernel32::GetCommandLineW() p.r0'
  System::Call 'shell32::CommandLineToArgvW(p r0,*i .r1) p.r2'
  StrCmp $2 0 done
  System::Call 'kernel32::LocalFree(p r2)'
  StrCmp $1 2 0 done
  StrCpy $UpdateRequested 1
  done:
FunctionEnd

; Only the registered, locally installed, older copy can skip the wizard.
; A portable launcher may coexist with that copy on the same computer.
Function CheckUpdateTarget
  StrCpy $AutoUpdate 0
  StrCmp $UpdateRequested 1 0 done
  StrCmp $Previous "" done
  StrCmp $UpdateSource "$Previous\${AppFile}" 0 done
  StrCmp $INSTDIR "$Previous" 0 done
  ReadRegStr $0 HKCU "${Key}" "InstallLocation"
  StrCmp $0 "$Previous" 0 done
  ReadRegStr $0 HKCU "${Key}" "DisplayName"
  StrCmp $0 "${Product}" 0 done
  ReadRegStr $0 HKCU "${Key}" "UninstallString"
  StrCmp $0 '"$Previous\${RemoveFile}"' 0 done
  GetFullPathName $0 "$Previous"
  StrCmp $0 "$Previous" 0 done
  ${GetRoot} "$Previous" $2
  StrLen $1 $2
  StrCmp $1 2 0 done
  StrCpy $1 "$2\"
  StrCmp "$Previous" "$1" done
  System::Call 'kernel32::GetDriveTypeW(w r1) i.r1'
  StrCmp $1 3 0 done
  StrCpy $0 "$Previous"
  ${Do}
    System::Call 'kernel32::GetFileAttributesW(w r0) i.r1'
    IntOp $1 $1 & 0x410
    StrCmp $1 16 0 done
    ${GetParent} "$0" $0
    StrCmp $0 "" done
  ${LoopUntil} $0 == $2
  System::Call 'kernel32::GetFileAttributesW(w "$Previous\${AppFile}") i.r0'
  System::Call 'kernel32::GetFileAttributesW(w "$Previous\${RemoveFile}") i.r1'
  IntOp $0 $0 | $1
  IntOp $0 $0 & 0x410
  StrCmp $0 0 0 done
  ReadRegStr $0 HKCU "${Key}" "DisplayVersion"
  ; Older Beta and Dev builds used a date. New Beta builds carry seven
  ; uppercase hexadecimal characters from the source snapshot instead.
  StrCpy $1 $0 1 -8
  ${If} $1 == "_"
    StrCpy $2 $0 "" -7
    System::Call 'shlwapi::StrSpnW(w r2,w "0123456789ABCDEF")i.r1'
    StrCmp $1 7 0 done
    StrCpy $0 $0 -8
    StrCpy $1 $0 5
    StrCmpS $1 "Beta." 0 done
  ${Else}
    StrCpy $1 $0 1 -9
    StrCmp $1 "_" 0 done
    StrCpy $2 $0 "" -8
    System::Call 'shlwapi::StrSpnW(w r2,w "0123456789")i.r1'
    StrCmp $1 8 0 done
    StrCpy $0 $0 -9
  ${EndIf}
  StrCmp $0 "Dev.0.3.0.14" done
  ${GetFileVersion} "$Previous\${AppFile}" $1
  StrCmp $1 "" done
  StrCmp $0 "Dev.$1" +2
  StrCmp $0 "Beta.$1" 0 done
  ${VersionCompare} "${BuildNumber}" "$1" $0
  StrCmp $0 1 0 done
  StrCpy $AutoUpdate 1
  done:
FunctionEnd

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP|MB_OK "需要 64 位 Windows 系统。" /SD IDOK
    Abort
  ${EndIf}
  SetShellVarContext current
  SetRegView 64
  Call ReadUpdateRequest
  ReadRegStr $Previous HKCU "${Key}" "InstallLocation"
  ${If} $Previous != ""
    ${If} ${FileExists} "$Previous\${AppFile}"
    ${OrIf} ${FileExists} "$Previous\${RemoveFile}"
      StrCpy $INSTDIR "$Previous"
    ${Else}
      StrCpy $Orphan "$Previous"
      StrCpy $Previous ""
    ${EndIf}
  ${EndIf}
  Call CheckUpdateTarget
  ${If} $UpdateRequested != 1
    !insertmacro CheckApp
  ${EndIf}
  ${If} $AutoUpdate == 1
    StrCpy $WizardMode "auto"
  ${Else}
    StrCpy $WizardMode "install"
    ${If} $Previous != ""
      StrCpy $WizardMode "upgrade"
    !ifndef TestInstall
    ${ElseIf} $INSTDIR == "$LOCALAPPDATA\Programs\HoYoLacr"
    ${AndIfNot} ${Silent}
    ${AndIfNot} ${FileExists} "$INSTDIR\${AppFile}"
    ${AndIfNot} ${FileExists} "$INSTDIR\${RemoveFile}"
    ${AndIf} ${FileExists} "$LOCALAPPDATA\Programs\${Product}\${AppFile}"
      ; Preserve the old default when its registration is missing. The wizard verifies it first.
      StrCpy $INSTDIR "$LOCALAPPDATA\Programs\${Product}"
    !endif
    ${EndIf}
  ${EndIf}
  Call StartWizard
FunctionEnd

Function un.onInit
  SetShellVarContext current
  SetRegView 64
  !insertmacro CheckApp
  StrCpy $WizardMode "remove"
  Call un.StartWizard
FunctionEnd

Function LaunchInstalled
  IfSilent done
  StrCmp $Installed 1 0 done
  retry:
  ClearErrors
  SetOutPath "$INSTDIR"
  ${GetFileVersion} "$INSTDIR\${AppFile}" $0
  StrCmp $0 "${BuildNumber}" 0 failed
  Exec '"$INSTDIR\${AppFile}"'
  IfErrors 0 done
  failed:
  MessageBox MB_ICONEXCLAMATION|MB_RETRYCANCEL "已完成安装，但未能打开 HOYO LACR+。如有安全防护告警，请取消并保持防护开启。否则可检查安装目录后重试，或稍后从开始菜单打开。" /SD IDCANCEL IDRETRY retry
  SetErrorLevel 16
  done:
FunctionEnd

Function .onInstSuccess
  ${If} $AutoUpdate == 1
    Call LaunchInstalled
  ${EndIf}
FunctionEnd

Function DesktopLink
  IfFileExists "${Desktop}\${Product}.lnk" done
  ClearErrors
  CreateShortcut "${Desktop}\${Product}.lnk" "$INSTDIR\${AppFile}"
  IfErrors done
  WriteRegDWORD HKCU "${Key}" "DesktopLink" 1
  done:
FunctionEnd

!macro LinkCheck Prefix
Function ${Prefix}IsOrphanLink
  StrCpy $5 0
  !insertmacro ComHlpr_CreateInProcInstance ${CLSID_ShellLink} ${IID_IShellLink} r1 ""
  ${If} $1 P<> 0
    ${IUnknown::QueryInterface} $1 '("${IID_IPersistFile}",.r2)'
    ${If} $2 P<> 0
      ${IPersistFile::Load} $2 '("$0",0).r3'
      ${If} $3 == 0
        ${IShellLink::GetPath} $1 '(.r4,${NSIS_MAX_STRLEN},0,4).r3'
        ${If} $3 == 0
        ${AndIf} $4 == "$Orphan\${AppFile}"
          ${IShellLink::GetArguments} $1 '(.r4,${NSIS_MAX_STRLEN}).r3'
          ${If} $3 == 0
          ${AndIf} $4 == ""
            StrCpy $5 1
          ${EndIf}
        ${EndIf}
      ${EndIf}
      ${IUnknown::Release} $2 '()'
    ${EndIf}
    ${IUnknown::Release} $1 '()'
  ${EndIf}
FunctionEnd
!macroend
!insertmacro LinkCheck ""
!insertmacro LinkCheck "un."

!macro RecoverLink Folder Marker
  DeleteRegValue HKCU "${Key}" "${Marker}"
  StrCpy $0 "${Folder}\${Product}.lnk"
  IfFileExists "$0" 0 +4
  Call IsOrphanLink
  StrCmp $5 1 0 +2
  WriteRegDWORD HKCU "${Key}" "${Marker}" 1
!macroend

!macro RemoveOwnedLink Folder Marker
  ReadRegDWORD $0 HKCU "${Key}" "${Marker}"
  ${If} $0 == 1
    StrCpy $0 "${Folder}\${Product}.lnk"
    Call un.IsOrphanLink
    ${If} $5 == 1
      Delete "${Folder}\${Product}.lnk"
    ${EndIf}
  ${EndIf}
!macroend

!macro RepairLink Folder Marker
  ReadRegDWORD $0 HKCU "${Key}" "${Marker}"
  ${If} $0 == 1
    StrCpy $0 "${Folder}\${Product}.lnk"
    Call IsOrphanLink
    ${If} $5 == 1
      CreateShortcut "$0" "$INSTDIR\${AppFile}"
    ${Else}
      DeleteRegValue HKCU "${Key}" "${Marker}"
    ${EndIf}
  ${EndIf}
!macroend

Function Requirements
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  File "/oname=RuntimeSetup.exe" "${RuntimeSetup}"
  File "/oname=MicrosoftEdgeWebview2Setup.exe" "${WebViewSetup}"
  retry:
  DetailPrint "正在检查运行环境…"
  ClearErrors
  StrCpy $0 4
  IfSilent silent
  ExecWait '"$PLUGINSDIR\RuntimeSetup.exe" --install $WizardPid' $0
  Goto result
  silent:
  ExecWait '"$PLUGINSDIR\RuntimeSetup.exe" --check' $0
  result:
  IfErrors problem
  ${If} $0 == 0
    Return
  ${EndIf}
  ${If} $0 == 6
    MessageBox MB_OK|MB_ICONINFORMATION "运行时需要重启 Windows。重启后请再次打开安装包。" /SD IDOK
    SetErrorLevel 3010
    Abort
  ${EndIf}
  ${If} $0 == 5
    !insertmacro Stage "cancelled"
    Call CloseWizard
    SetErrorLevel 5
    Abort "已取消安装所需的运行时。"
  ${EndIf}
  problem:
  MessageBox MB_ICONEXCLAMATION|MB_YESNOCANCEL "运行时尚未安装完成。请检查网络，或从微软官网手动安装。$\r$\n$\r$\n选择「是」重新检测并重试。$\r$\n选择「否」打开微软下载页。$\r$\n选择「取消」退出安装。" /SD IDCANCEL IDYES retry IDCANCEL stop
  ${If} $0 != 2
    ExecShell "open" "https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0"
  ${EndIf}
  ${If} $0 != 1
    ExecShell "open" "https://developer.microsoft.com/zh-cn/microsoft-edge/webview2/"
  ${EndIf}
  MessageBox MB_ICONINFORMATION|MB_RETRYCANCEL "在微软页面完成安装后，点击「重试」重新检测运行环境。" /SD IDCANCEL IDRETRY retry
  stop:
  SetErrorLevel 11
  Abort "缺少运行时，未安装启动器。"
FunctionEnd

; Missing entries may be created. Access failures, devices, reparse points
; and file/directory collisions are never treated as missing entries.
!macro OrdinaryEntry Path Kind
  System::Call 'kernel32::GetFileAttributesW(w "${Path}") i.r5 ?e'
  Pop $6
  ${If} $5 == -1
    StrCmp $6 2 +2
    StrCmp $6 3 0 unsafe
  ${Else}
    IntOp $5 $5 & 0x450
    StrCmp $5 ${Kind} 0 unsafe
  ${EndIf}
!macroend

!macro InstallPathFunction Prefix
Function ${Prefix}CheckInstallPath
  StrLen $0 "$INSTDIR"
  ${If} $0 <= 3
  ${OrIf} $0 > 220
    Goto unsafe
  ${EndIf}
  System::Call 'kernel32::GetFullPathNameW(w "$INSTDIR",i ${NSIS_MAX_STRLEN},w .r0,p 0) i.r1'
  StrCmp $1 0 unsafe
  StrCmp $0 "$INSTDIR" 0 unsafe
  ${GetRoot} "$INSTDIR" $2
  StrLen $1 "$2"
  StrCmp $1 2 0 unsafe
  StrCpy $1 "$2\"
  System::Call 'kernel32::GetDriveTypeW(w r1) i.r1'
  StrCmp $1 3 0 unsafe
  StrCpy $0 "$INSTDIR" "" 3
  ${DoWhile} $0 != ""
    StrCpy $1 "$0" 1
    StrCmp $1 ":" unsafe
    StrCmp $1 "*" unsafe
    StrCmp $1 "?" unsafe
    StrCpy $0 "$0" "" 1
  ${Loop}
  StrCpy $0 "$INSTDIR"
  ${Do}
    !insertmacro OrdinaryEntry "$0" 16
    ${GetParent} "$0" $0
    StrCmp $0 "" unsafe
  ${LoopUntil} $0 == $2
  !insertmacro OrdinaryEntry "$INSTDIR\${AppFile}" 0
  !insertmacro OrdinaryEntry "$INSTDIR\${RemoveFile}" 0
  ${If} $CheckFonts == 1
    !insertmacro OrdinaryEntry "$INSTDIR\Fonts" 16
    !insertmacro OrdinaryEntry "$INSTDIR\Fonts\MiSansVF.ttf" 0
    !insertmacro OrdinaryEntry "$INSTDIR\Fonts\MiSansL3.otf" 0
    !insertmacro OrdinaryEntry "$INSTDIR\Fonts\MiSans.LICENSE.txt" 0
  ${EndIf}
  ClearErrors
  Return
  unsafe:
  MessageBox MB_ICONSTOP|MB_OK "无法核对安装路径。请使用本地磁盘上的普通目录，避免使用链接或重定向目录。" /SD IDOK
  SetErrorLevel 13
  Abort
FunctionEnd
!macroend
!insertmacro InstallPathFunction ""
!insertmacro InstallPathFunction "un."

; Only exact originals can be reused or removed. A file replaced by the
; user remains theirs, even if it has one of the three installation names.
!define VfHash "0DDEF90648998900175CFDCA9A6F087A2544C182F130B0AD4F7E94A03A115E79"
!define L3Hash "4C4D71526D260D13525F141F2333025C6C77368F598841E110E25C2CAE02B29A"
!define LicenseHash "84D7059E1B957AFF8C563F732C82D9E8D75DB66131EDBBC8A9AE3513430C1097"
!macro FontHashFunction Prefix
Function ${Prefix}FontHash
  ; $0 = fixed local path, $1 = expected length, $8 = digest or empty.
  StrCpy $8 ""
  System::Call 'kernel32::CreateFileW(w r0,i 0x80000000,i 1,p 0,i 3,i 0x00200080,p 0) p.r2'
  StrCmp $2 -1 done
  System::Call 'kernel32::GetFileSize(p r2,*i .r4) i.r3'
  StrCmp $4 0 0 close
  StrCmp $3 $1 0 close
  System::Call 'kernel32::CreateFileMappingW(p r2,p 0,i 2,i 0,i 0,p 0) p.r3'
  StrCmp $3 0 close
  System::Call 'kernel32::MapViewOfFile(p r3,i 4,i 0,i 0,p r1) p.r4'
  StrCmp $4 0 release
  System::Alloc 32
  Pop $5
  StrCmp $5 0 unmap
  System::Call 'crypt32::CryptHashCertificate2(w "SHA256",i 0,p 0,p r4,i r1,p r5,*i 32) i.r6'
  StrCmp $6 0 free
  System::Call 'crypt32::CryptBinaryToStringW(p r5,i 32,i 0x4000000c,w .r7,*i 65) i.r6'
  StrCmp $6 0 free
  StrCpy $8 "$7"
  free:
  System::Free $5
  unmap:
  System::Call 'kernel32::UnmapViewOfFile(p r4)'
  release:
  System::Call 'kernel32::CloseHandle(p r3)'
  close:
  System::Call 'kernel32::CloseHandle(p r2)'
  done:
FunctionEnd
!macroend
!insertmacro FontHashFunction "un."

!ifdef WithFonts
!insertmacro FontHashFunction ""
!macro InstallFont Name Source Size Hash Marker
  Call CheckInstallPath
  ${IfNot} ${FileExists} "$INSTDIR\Fonts\${Name}"
    ClearErrors
    GetTempFileName $StagedFont "$INSTDIR\Fonts"
    IfErrors problem
    File "/oname=$StagedFont" "${Source}"
    IfErrors problem
    StrCpy $0 "$StagedFont"
    StrCpy $1 ${Size}
    Call FontHash
    StrCmp $8 "${Hash}" 0 problem
    Call CheckInstallPath
    ; Write-through, no replace. A newly arrived file is never overwritten.
    System::Call 'kernel32::MoveFileExW(w "$StagedFont",w "$INSTDIR\Fonts\${Name}",i 8) i.r0'
    StrCmp $0 1 0 problem
    StrCpy $StagedFont ""
    IntOp $NewFonts $NewFonts | ${Marker}
  ${Else}
    StrCpy $0 "$INSTDIR\Fonts\${Name}"
    StrCpy $1 ${Size}
    Call FontHash
    StrCmp $8 "${Hash}" 0 problem
  ${EndIf}
!macroend

Function InstallFonts
  retry:
  Call CheckInstallPath
  CreateDirectory "$INSTDIR\Fonts"
  IfErrors problem
  !insertmacro InstallFont "MiSans.LICENSE.txt" "..\desktop\Components\MiSans.LICENSE.txt" 9759 "${LicenseHash}" 1
  SetCompress off
  !insertmacro InstallFont "MiSansVF.ttf" "..\assets\MiSansVF.ttf" 20093424 "${VfHash}" 2
  !insertmacro InstallFont "MiSansL3.otf" "..\assets\MiSansL3.otf" 14730752 "${L3Hash}" 4
  SetCompress auto
  Return
  problem:
  ${If} $StagedFont != ""
    Call CheckInstallPath
    Delete "$StagedFont"
    StrCpy $StagedFont ""
  ${EndIf}
  MessageBox MB_ICONEXCLAMATION|MB_RETRYCANCEL "无法安装完整的 MiSans 字库。请检查磁盘空间、目录权限或同名文件。如有安全防护告警，请取消安装。" /SD IDCANCEL IDRETRY retry
  SetErrorLevel 15
  Abort "未能安装字体。"
FunctionEnd
!endif

!macro RemoveFont Prefix Name Size Hash
  Call ${Prefix}CheckInstallPath
  StrCpy $0 "$INSTDIR\Fonts\${Name}"
  StrCpy $1 ${Size}
  Call ${Prefix}FontHash
  ${If} $8 == "${Hash}"
    Delete "$INSTDIR\Fonts\${Name}"
  ${EndIf}
!macroend

; A missing registration is recoverable only with explicit consent from the
; interactive folder page. Never accept an arbitrary target from /S or /D.
Function VerifyRecovery
  StrCmp $Recovery 1 0 done
  StrCmp $WizardMode "install" 0 changed
  StrCmp $WizardProcess "" changed
  StrCmp $Previous "" 0 changed
  ReadRegStr $0 HKCU "${Key}" "InstallLocation"
  StrCmp $0 "" check
  StrCmp $0 $Orphan 0 changed
  IfFileExists "$Orphan\${AppFile}" changed
  IfFileExists "$Orphan\${RemoveFile}" changed
  check:
    Call CheckInstallPath
    StrCpy $0 1
    ClearErrors
    ExecWait '"$PLUGINSDIR\Wizard.exe" --verify-install "${BuildNumber}" "${AppDigest}" "${Edition}" "$INSTDIR"' $0
    IfErrors changed
    StrCmp $0 0 done
  changed:
    MessageBox MB_ICONSTOP|MB_OK "安装目录或文件已变更。请重新打开安装包，选择原安装目录。" /SD IDOK
    SetErrorLevel 13
    Abort "无法确认原安装目录。"
  done:
FunctionEnd

; Check before leaving the folder page. Repeat before writing for silent installs
; and in case a different installer created files during the prerequisites.
Function CheckDirectory
  !ifdef WithFonts
    StrCpy $CheckFonts 1
  !endif
  Call CheckInstallPath
  ${If} $Previous != ""
  ${AndIf} $Previous != $INSTDIR
    MessageBox MB_ICONEXCLAMATION|MB_OK "请使用原安装位置升级。$\r$\n$Previous$\r$\n如需更换位置，请先卸载原版本，用户数据会保留。" /SD IDOK
    IfSilent 0 +2
      SetErrorLevel 12
    Abort
  ${EndIf}
  ${If} $Recovery == 1
    Call VerifyRecovery
    Return
  ${EndIf}
  ${If} $Previous == ""
    IfFileExists "$INSTDIR\${AppFile}" occupied
    IfFileExists "$INSTDIR\${RemoveFile}" occupied free
    occupied:
      MessageBox MB_ICONSTOP|MB_OK "所选目录已存在同名文件，请更换安装位置。" /SD IDOK
      IfSilent 0 +2
        SetErrorLevel 13
      Abort
    free:
  ${EndIf}
  !ifdef WithFonts
    ReadRegStr $FontFolder HKCU "${Key}" "FontFolder"
    ${If} $Previous != $INSTDIR
    ${OrIf} $FontFolder != "$INSTDIR\Fonts"
      IfFileExists "$INSTDIR\Fonts\MiSansVF.ttf" occupied
      IfFileExists "$INSTDIR\Fonts\MiSansL3.otf" occupied
      IfFileExists "$INSTDIR\Fonts\MiSans.LICENSE.txt" occupied
    ${EndIf}
    ClearErrors
  !endif
FunctionEnd

; Stage in the installed directory so that replacement never requires a
; cross-volume copy. The old launcher remains intact if it is still locked.
Function ClearStaging
  ${If} $AutoUpdate == 1
  ${OrIf} $Recovery == 1
    ${If} $StagedApp != ""
      Delete "$StagedApp"
      StrCpy $StagedApp ""
    ${EndIf}
    ${If} $StagedRemoval != ""
      Delete "$StagedRemoval"
      StrCpy $StagedRemoval ""
    ${EndIf}
  ${EndIf}
FunctionEnd

Function un.onUninstFailed
  ${If} $ScopedInstall != $INSTDIR
    !insertmacro Stage "wrong-location"
  ${Else}
    !insertmacro Stage "failed"
  ${EndIf}
  Call un.CloseWizard
FunctionEnd

Function .onInstFailed
  !insertmacro Stage "failed"
  Call CloseWizard
  Call ClearStaging
  !ifdef WithFonts
    ; A cancelled repair must leave any previously installed originals intact.
    ${If} $StagedFont != ""
      Call CheckInstallPath
      Delete "$StagedFont"
    ${EndIf}
    IntOp $0 $NewFonts & 2
    ${If} $0 != 0
      !insertmacro RemoveFont "" "MiSansVF.ttf" 20093424 "${VfHash}"
    ${EndIf}
    IntOp $0 $NewFonts & 4
    ${If} $0 != 0
      !insertmacro RemoveFont "" "MiSansL3.otf" 14730752 "${L3Hash}"
    ${EndIf}
    IntOp $0 $NewFonts & 1
    ${If} $0 != 0
      !insertmacro RemoveFont "" "MiSans.LICENSE.txt" 9759 "${LicenseHash}"
    ${EndIf}
  !endif
FunctionEnd

Function RecheckUpdate
  ${If} $AutoUpdate == 1
    retry:
    Call CheckUpdateTarget
    ${If} $AutoUpdate != 1
      StrCpy $AutoUpdate 1
      MessageBox MB_ICONEXCLAMATION|MB_RETRYCANCEL "原安装信息已变更。请确认安装目录和版本，或取消后手动打开安装包。" /SD IDCANCEL IDRETRY retry
      SetErrorLevel 15
      Abort "更新已停止。"
    ${EndIf}
  ${EndIf}
FunctionEnd

Function InstallFiles
  retry:
  Call CheckInstallPath
  ClearErrors
  SetOutPath "$INSTDIR"
  IfErrors problem
  Call CheckInstallPath
  SetOverwrite on
  ${If} $AutoUpdate == 1
  ${OrIf} $Recovery == 1
    GetTempFileName $StagedApp "$INSTDIR"
    IfErrors problem
    GetTempFileName $StagedRemoval "$INSTDIR"
    IfErrors problem
  ${Else}
    StrCpy $StagedApp "$INSTDIR\${AppFile}"
    StrCpy $StagedRemoval "$INSTDIR\${RemoveFile}"
  ${EndIf}
  File "/oname=$StagedApp" "${AppSource}"
  IfErrors problem
  WriteUninstaller "$StagedRemoval"
  IfErrors problem
  ${GetFileVersion} "$StagedApp" $0
  StrCmp $0 "${BuildNumber}" 0 problem
  ${If} $AutoUpdate == 1
  ${OrIf} $Recovery == 1
    !insertmacro CheckApp
    Call RecheckUpdate
    Call VerifyRecovery
    ; Preserve the original pair if a running instance locks the executable
    ; after the folder was checked. A failed retry must still recognize it.
    StrCpy $PriorRemoval ""
    ${If} ${FileExists} "$INSTDIR\${RemoveFile}"
      ClearErrors
      GetTempFileName $PriorRemoval "$INSTDIR"
      IfErrors problem
      System::Call 'kernel32::MoveFileExW(w "$INSTDIR\${RemoveFile}",w "$PriorRemoval",i 9) i.r0'
      ${If} $0 != 1
        Delete "$PriorRemoval"
        Goto problem
      ${EndIf}
    ${EndIf}
    System::Call 'kernel32::MoveFileExW(w "$StagedRemoval",w "$INSTDIR\${RemoveFile}",i 8) i.r0'
    StrCmp $0 1 0 restore
    StrCpy $StagedRemoval ""
    System::Call 'kernel32::MoveFileExW(w "$StagedApp",w "$INSTDIR\${AppFile}",i 9) i.r0'
    StrCmp $0 1 0 restore
    StrCpy $StagedApp ""
    ${If} $PriorRemoval != ""
      Delete "$PriorRemoval"
    ${EndIf}
  ${EndIf}
  Return
  restore:
  ${If} $StagedRemoval == ""
    Delete "$INSTDIR\${RemoveFile}"
  ${EndIf}
  ${If} $PriorRemoval != ""
    System::Call 'kernel32::MoveFileExW(w "$PriorRemoval",w "$INSTDIR\${RemoveFile}",i 8) i.r0'
    ${If} $0 != 1
      MessageBox MB_ICONSTOP|MB_OK "无法还原旧卸载程序。原文件已保存在以下位置。$\r$\n$PriorRemoval" /SD IDOK
      SetErrorLevel 15
      Abort "未能还原旧卸载程序。"
    ${EndIf}
  ${EndIf}
  problem:
  Call ClearStaging
  MessageBox MB_ICONEXCLAMATION|MB_RETRYCANCEL "无法写入安装文件。请检查磁盘空间、目录权限和文件占用情况。如有安全防护告警，请取消安装。" /SD IDCANCEL IDRETRY retry
  SetErrorLevel 15
  Abort "安装未完成。"
FunctionEnd

Section
  ${If} $WizardProcess != ""
    SetSilent normal
  ${EndIf}
  ; The launcher payload is extracted in a function outside this section.
  AddSize ${SizeKB}
  SetRegView 64
  Call CheckDirectory
  ${If} $UpdateRequested == 1
    DetailPrint "正在等待 HOYO LACR+ 退出…"
    !insertmacro Stage "wait"
    !insertmacro CheckApp
  ${EndIf}
  !insertmacro Stage "check"
  Call Requirements
  !insertmacro CheckApp
  Call CheckDirectory
  Call RecheckUpdate
  !ifdef WithFonts
    !insertmacro Stage "fonts"
    Call InstallFonts
  !endif
  !insertmacro Stage "files"
  Call InstallFiles
  !insertmacro Stage "links"
  !ifdef WithFonts
    ; Old registered versions own their original fonts. During recovery
    ; only take ownership of newly written files, never preexisting ones.
    StrCpy $FontMask 0
    ${If} $Previous != ""
    ${AndIf} $FontFolder == "$INSTDIR\Fonts"
      ClearErrors
      ReadRegDWORD $FontMask HKCU "${Key}" "FontMask"
      ${If} ${Errors}
        StrCpy $FontMask 7
      ${EndIf}
    ${EndIf}
    IntOp $FontMask $FontMask | $NewFonts
  !endif
  register:
  ClearErrors
  WriteRegStr HKCU "${Key}" "DisplayName" "${Product}"
  WriteRegStr HKCU "${Key}" "DisplayVersion" "${BuildName}"
  WriteRegStr HKCU "${Key}" "Publisher" "HOYO LACR+"
  WriteRegStr HKCU "${Key}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${Key}" "DisplayIcon" "$INSTDIR\${AppFile},0"
  WriteRegStr HKCU "${Key}" "UninstallString" '"$INSTDIR\${RemoveFile}"'
  WriteRegStr HKCU "${Key}" "QuietUninstallString" '"$INSTDIR\${RemoveFile}" /S'
  WriteRegDWORD HKCU "${Key}" "NoModify" 1
  WriteRegDWORD HKCU "${Key}" "NoRepair" 1
  WriteRegDWORD HKCU "${Key}" "EstimatedSize" ${SizeKB}
  !ifdef WithFonts
    WriteRegStr HKCU "${Key}" "FontFolder" "$INSTDIR\Fonts"
    WriteRegDWORD HKCU "${Key}" "FontMask" $FontMask
  !else
    ; A standard update keeps any previous owned fonts and their uninstall marker.
    ${If} $Previous == ""
      WriteRegStr HKCU "${Key}" "FontFolder" ""
    ${EndIf}
  !endif
  ${If} ${Errors}
    MessageBox MB_ICONEXCLAMATION|MB_RETRYCANCEL "无法保存当前账户的安装信息。请检查权限后重试，或取消后重新打开安装包修复。" /SD IDCANCEL IDRETRY register
    SetErrorLevel 15
    Abort "安装信息尚未保存。"
  ${EndIf}
  !ifdef TestInstall
    CreateDirectory "${Programs}"
    CreateDirectory "${Desktop}"
  !endif
  ${If} $Orphan != ""
    !insertmacro RepairLink "${Programs}" "MenuLink"
    !insertmacro RepairLink "${Desktop}" "DesktopLink"
  ${EndIf}
  ${If} $Recovery == 1
    StrCpy $Orphan "$INSTDIR"
    !insertmacro RecoverLink "${Programs}" "MenuLink"
    !insertmacro RecoverLink "${Desktop}" "DesktopLink"
  ${EndIf}
  IfFileExists "${Programs}\${Product}.lnk" done
  ClearErrors
  CreateShortcut "${Programs}\${Product}.lnk" "$INSTDIR\${AppFile}"
  IfErrors done
  WriteRegDWORD HKCU "${Key}" "MenuLink" 1
  done:
  IfSilent 0 +2
    Call DesktopLink
  StrCpy $Installed 1
  ${If} $WizardProcess != ""
    !insertmacro Stage "done"
    Call CloseWizard
    ${If} $AutoUpdate == 1
      StrCpy $WizardChoice 0
    ${EndIf}
    ${If} $WizardChoice == 12
    ${OrIf} $WizardChoice == 13
      Call DesktopLink
    ${EndIf}
    ${If} $WizardChoice == 11
    ${OrIf} $WizardChoice == 13
      Call LaunchInstalled
    ${EndIf}
  ${EndIf}
SectionEnd

Section "Uninstall"
  ${If} $WizardProcess != ""
    SetSilent normal
  ${EndIf}
  !insertmacro Stage "files"
  ReadRegStr $ScopedInstall HKCU "${Key}" "InstallLocation"
  ${If} $ScopedInstall != $INSTDIR
    SetErrorLevel 14
    Abort "未找到对应的安装信息，已保留原文件。"
  ${EndIf}
  ReadRegStr $FontFolder HKCU "${Key}" "FontFolder"
  ${If} $FontFolder == "$INSTDIR\Fonts"
    StrCpy $CheckFonts 1
  ${EndIf}
  ${Do}
    !insertmacro CheckApp
    Call un.CheckInstallPath
    ClearErrors
    Delete "$INSTDIR\${AppFile}"
    ${IfNot} ${Errors}
      ${ExitDo}
    ${EndIf}
    MessageBox MB_ICONEXCLAMATION|MB_RETRYCANCEL "无法移除启动器。请关闭占用文件的程序或检查目录权限，再点击「重试」。" /SD IDCANCEL IDRETRY +2
    Abort "未能移除程序文件，已停止卸载。"
  ${Loop}
  !insertmacro Stage "links"
  StrCpy $Orphan "$INSTDIR"
  !insertmacro RemoveOwnedLink "${Programs}" "MenuLink"
  !insertmacro RemoveOwnedLink "${Desktop}" "DesktopLink"
  ${If} $CheckFonts == 1
    ClearErrors
    ReadRegDWORD $FontMask HKCU "${Key}" "FontMask"
    ${If} ${Errors}
      StrCpy $FontMask 7
    ${EndIf}
    IntOp $0 $FontMask & 2
    ${If} $0 != 0
      !insertmacro RemoveFont "un." "MiSansVF.ttf" 20093424 "${VfHash}"
    ${EndIf}
    IntOp $0 $FontMask & 4
    ${If} $0 != 0
      !insertmacro RemoveFont "un." "MiSansL3.otf" 14730752 "${L3Hash}"
    ${EndIf}
    IntOp $0 $FontMask & 1
    ${If} $0 != 0
      !insertmacro RemoveFont "un." "MiSans.LICENSE.txt" 9759 "${LicenseHash}"
    ${EndIf}
    RMDir "$INSTDIR\Fonts"
  ${EndIf}
  Call un.CheckInstallPath
  DeleteRegKey HKCU "${Key}"
  Delete "$INSTDIR\${RemoveFile}"
  RMDir "$INSTDIR"
  !insertmacro Stage "done"
  Call un.CloseWizard
SectionEnd
