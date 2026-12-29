[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Launcher,
    [Parameter(Mandatory)][string]$BuildDirectory,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [switch]$TestInstall,
    [switch]$WithFonts
)
$ErrorActionPreference='Stop'

function Get-InstallerFileName([string]$AppName,[string]$VersionName,[string]$Number,[switch]$WithFonts) {
    $parsed=$null
    if ($AppName -ne 'HOYO LACR+.exe' -or
        $VersionName -cnotmatch '\A(Dev|Beta)\.([0-9]+\.[0-9]+\.[0-9]+\.[0-9]+)_([0-9A-F]{7}|[0-9]{8})\z' -or
        $Matches[2] -cne $Number -or -not [version]::TryParse($Number,[ref]$parsed) -or
        $parsed.ToString(4) -cne $Number -or
        $parsed.Major -gt 65534 -or $parsed.Minor -gt 65534 -or $parsed.Build -gt 65534 -or $parsed.Revision -gt 65534) {
        throw '安装源或版本号不正确'
    }
    $edition=$Matches[1]
    $suffix=$Matches[3]
    if ($edition -ceq 'Beta' -and $parsed -ge [version]'0.5.0.54') {
        if ($suffix -cnotmatch '\A[0-9A-F]{7}\z') {throw 'Beta 版本名必须包含源码 SHA-256 的前七位大写字符'}
    } else {
        $date=[datetime]::MinValue
        if (-not [datetime]::TryParseExact($suffix,'yyyyMMdd',[Globalization.CultureInfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::None,[ref]$date)) {throw '安装源日期无效'}
    }
    if ($edition -ceq 'Beta') {
        if ($parsed -lt [version]'0.5.0.50' -or $parsed.Revision -lt 50 -or $parsed.Revision -gt 99) {
            throw 'Beta 版本从 0.5.0.50 开始，第四段须为 50 至 99。'
        }
        if ($WithFonts) {return "HoYoLacr-$Number-x64-Fonts-Setup.exe"}
        return "HoYoLacr-$Number-x64-Setup.exe"
    }
    if ($WithFonts) {return "HOYO LACR+_$($VersionName)_x64_Fonts_Setup.exe"}
    return "HOYO LACR+_$($VersionName)_x64_Setup.exe"
}

$app=Get-Item -LiteralPath $Launcher
$version=$app.VersionInfo.ProductVersion
$number=$app.VersionInfo.FileVersion
$hold='因 2026-12-28 自检防护告警，0.3.0.14 已暂停制作安装包及测试安装。请查阅启动器自检告警-20261228.md。'
if ($number -eq '0.3.0.14') {throw $hold}
$sourceHash=(Get-FileHash -LiteralPath $app.FullName -Algorithm SHA256).Hash
if ($sourceHash -notmatch '\A[0-9a-f]{64}\z') {throw '无法核实安装源 SHA-256 摘要，已停止打包。'}
if ($sourceHash -in @(
    '582571FC185F2A3051A12741AD71F897D3D8D0220C0A6725AEC4C6CA9BF5D413'
    'FC9B5479D5E68DE5F08A7F390BE05ECBB5DC4B3DDB6C1C5E1B5B7B040A2DA504'
)) {throw $hold}
$installerName=Get-InstallerFileName $app.Name $version $number -WithFonts:$WithFonts
# The shared-runtime executable stores the WPF Inter resource verbatim. Use
# the same bytes in the wizard without adding a second font to the package.
$inter=Get-Item -LiteralPath "$PSScriptRoot\..\assets\InterLatin.ttf"
if((Get-FileHash -LiteralPath $inter.FullName).Hash -cne 'ABC7174FFE07630BB09E4CAF0F8719680C88F76F9E564BB0DE0784C5F7EE2D47'){throw 'Inter 字体校验失败'}
$bytes=[Text.Encoding]::GetEncoding(28591)
$payload=$bytes.GetString([IO.File]::ReadAllBytes($app.FullName))
$face=$bytes.GetString([IO.File]::ReadAllBytes($inter.FullName))
$interAt=$payload.IndexOf($face,[StringComparison]::Ordinal)
if(!$TestInstall -and ($interAt -lt 0 -or $interAt -ne $payload.LastIndexOf($face,[StringComparison]::Ordinal))){throw '请使用含一份 Inter 字体的共享运行时版构建安装包。'}
$payload=$null
$build=[IO.Path]::GetFullPath($BuildDirectory)
$payloadSize=$app.Length
if($WithFonts){
    # Keep this branch before any downloads or compiler invocation. The
    # standard package can be built from a checkout without either font.
    $originals=[ordered]@{
        'assets\MiSansVF.ttf'='0DDEF90648998900175CFDCA9A6F087A2544C182F130B0AD4F7E94A03A115E79'
        'assets\MiSansL3.otf'='4C4D71526D260D13525F141F2333025C6C77368F598841E110E25C2CAE02B29A'
        'desktop\Components\MiSans.LICENSE.txt'='84D7059E1B957AFF8C563F732C82D9E8D75DB66131EDBBC8A9AE3513430C1097'
    }
    foreach($entry in $originals.GetEnumerator()){
        $inputFile=Get-Item -LiteralPath (Join-Path "$PSScriptRoot\.." $entry.Key) -Force
        if($inputFile.PSIsContainer -or $inputFile.Length -le 0 -or
            ($inputFile.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            (Get-FileHash -LiteralPath $inputFile.FullName -Algorithm SHA256).Hash -cne $entry.Value){
            throw "MiSans 原始字体或许可核对失败，已停止构建。$($entry.Key)"
        }
        $payloadSize+=$inputFile.Length
    }
}
$tools=Join-Path $build 'tools'
$null=New-Item -ItemType Directory -Path $tools,$OutputDirectory -Force
$nsisZip=Join-Path $build 'nsis.zip'
if(-not (Test-Path -LiteralPath $nsisZip)){
    Invoke-WebRequest -Uri 'https://github.com/tauri-apps/binary-releases/releases/download/nsis-3.13/nsis-3.13.zip' -OutFile $nsisZip
}
if((Get-FileHash -LiteralPath $nsisZip).Hash -ne 'BA63DFFC4410EE89193E1CB5A41989991BD77C61068DA17E3156D136B7B0B3D8'){
    throw 'NSIS 校验失败'
}
$compiler=Join-Path $build 'nsis-3.13\Bin\makensis.exe'
if(-not (Test-Path -LiteralPath $compiler)){Expand-Archive -LiteralPath $nsisZip -DestinationPath $build -Force}
$webview=Join-Path $tools 'MicrosoftEdgeWebview2Setup.exe'
if(-not (Test-Path -LiteralPath $webview)){
    Invoke-WebRequest -Uri 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' -OutFile $webview
}
$signature=Get-AuthenticodeSignature -FilePath $webview
if($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'CN=Microsoft Corporation,'){
    throw 'WebView2 引导器签名验证失败'
}
$helper=Join-Path $tools 'RuntimeSetup.exe'
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /optimize+ /target:winexe /platform:x64 /codepage:65001 "/win32icon:$PSScriptRoot\..\desktop\Launcher.ico" "/out:$helper" "$PSScriptRoot\RuntimeSetup.cs" "$PSScriptRoot\..\desktop\DesktopRuntime.cs"
if($LASTEXITCODE -ne 0){throw '无法生成运行时检测程序'}
$wizard=Join-Path $tools 'Wizard.exe';$wpf=Join-Path (Split-Path $csc) 'WPF'
& $csc /nologo /optimize+ /target:winexe /platform:x64 /codepage:65001 "/win32icon:$PSScriptRoot\..\desktop\Launcher.ico" "/out:$wizard" "/reference:$wpf\WindowsBase.dll" "/reference:$wpf\PresentationCore.dll" "/reference:$wpf\PresentationFramework.dll" /reference:System.Xaml.dll "/resource:$PSScriptRoot\Wizard.xaml,Wizard.xaml" "/resource:$PSScriptRoot\..\assets\brand.svg,brand.svg" "$PSScriptRoot\Wizard.cs"
if($LASTEXITCODE -ne 0){throw '无法生成安装向导'}
$out=[IO.Path]::GetFullPath($OutputDirectory)
$target=Join-Path $out $installerName
$params=@('/V2','/INPUTCHARSET','UTF8',"/DAppSource=$($app.FullName)","/DBuildName=$version","/DBuildNumber=$number",
    "/DSizeKB=$([math]::Ceiling($payloadSize/1024)+256)","/DRuntimeSetup=$helper","/DWebViewSetup=$webview","/DWizard=$wizard")
$params+="/DAppDigest=$sourceHash"
if($interAt -ge 0){$params+="/DInterAt=$interAt"}
if($WithFonts){$params+='/DWithFonts'}
if($TestInstall){
    $target=Join-Path $out 'Installer-QA.exe'
    if($WithFonts){$target=Join-Path $out 'Installer-Fonts-QA.exe'}
    $params+="/DTestInstall=$([guid]::NewGuid().ToString('N'))"
}
& $compiler @params "/DTarget=$target" "$PSScriptRoot\setup.nsi"
if($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $target)){throw '安装包构建失败'}
Get-Item -LiteralPath $target | Select-Object FullName,Length
Get-FileHash -LiteralPath $target -Algorithm SHA256 | Select-Object -ExpandProperty Hash
