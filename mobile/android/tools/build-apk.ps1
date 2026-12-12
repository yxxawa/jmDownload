# Build without changing tracked assets. Local builds use an isolated package ID.
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')] [string] $Configuration = 'Release',
    [ValidateSet('arm64', 'universal', 'x64')] [string] $Architecture = 'arm64',
    [string] $Toolchain,
    [string] $OutputDirectory,
    [switch] $DebugBuild,
    [switch] $DownloadCheck,
    [switch] $Official,
    [switch] $Incremental
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$project = Join-Path $root 'JmDownload.Mobile.csproj'
if (!$OutputDirectory) { $OutputDirectory = Join-Path $root 'dist' }
if ($DebugBuild -or $DownloadCheck) { $Configuration = 'Debug' }

if ($Toolchain) {
    $jdk = Join-Path $Toolchain 'jdk-21'
    $sdk = Join-Path $Toolchain 'sdk'
} else {
    $sdk = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, "$env:LOCALAPPDATA\Android\Sdk", 'C:\jm-mobile-toolchain\sdk') |
        Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $_ 'platforms')) } | Select-Object -First 1
    $jdk = @($env:JAVA_HOME, 'C:\jm-mobile-toolchain\jdk-21') |
        Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $_ 'bin\javac.exe')) } | Select-Object -First 1
}
if (!$jdk -or !(Test-Path -LiteralPath (Join-Path $jdk 'bin\javac.exe'))) { throw '请设置 JAVA_HOME 指向 JDK，或指定 -Toolchain。' }
if (!$sdk -or !(Test-Path -LiteralPath (Join-Path $sdk 'platforms'))) { throw '请设置 ANDROID_HOME 指向 Android SDK，或指定 -Toolchain。' }
$buildArgs = @("-p:AndroidSdkDirectory=$($sdk.TrimEnd('\'))", "-p:JavaSdkDirectory=$($jdk.TrimEnd('\'))")
if ($Architecture -ne 'universal') { $buildArgs += "-p:RuntimeIdentifiers=android-$Architecture" }
if ($Configuration -eq 'Debug') { $buildArgs += '-p:EmbedAssembliesIntoApk=true' }
if ($Official) {
    if ($Configuration -ne 'Release') { throw '正式签名只支持 Release 构建。' }
    if (!$env:JM_KEYSTORE -or !(Test-Path -LiteralPath $env:JM_KEYSTORE -PathType Leaf) -or
        !$env:JM_KEY_ALIAS -or !$env:JM_STORE_PASS -or !$env:JM_KEY_PASS) {
        throw '请设置 JM_KEYSTORE、JM_KEY_ALIAS、JM_STORE_PASS、JM_KEY_PASS。不会自动创建或替换正式密钥。'
    }
    $buildArgs += @('-p:AndroidKeyStore=true', "-p:AndroidSigningKeyStore=$env:JM_KEYSTORE",
        "-p:AndroidSigningKeyAlias=$env:JM_KEY_ALIAS", '-p:AndroidSigningStorePass=env:JM_STORE_PASS', '-p:AndroidSigningKeyPass=env:JM_KEY_PASS')
    $package = 'com.jmd.mobile'; $suffix = ''
} elseif ($DownloadCheck) {
    $buildArgs += '-p:AndroidDownloadCheck=true'
    $package = 'com.jmd.mobile.check'; $suffix = '-check'
} else {
    $buildArgs += '-p:LocalPreview=true'
    $package = 'com.jmd.mobile.preview'; $suffix = '-preview'
}
# Clear stale Java peers and ABI-specific outputs before changing variants.
if (!$Incremental) {
    foreach ($dir in @('bin','obj')) {
        $path = [IO.Path]::GetFullPath((Join-Path $root $dir))
        if (!(Test-Path -LiteralPath $path)) { continue }
        $target = Get-Item -LiteralPath $path -Force
        if ($target.Parent.FullName -ne $root -or $target.Name -ne $dir -or ($target.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "拒绝清理非项目构建目录：$path"
        }
        Remove-Item -LiteralPath $target.FullName -Recurse -Force
    }
}
& dotnet build $project -c $Configuration -t:SignAndroidPackage -v:minimal @buildArgs
if ($LASTEXITCODE -ne 0) { throw 'APK 构建失败' }
$built = Join-Path $root "bin\$Configuration\net10.0-android\$package-Signed.apk"
if (!(Test-Path -LiteralPath $built -PathType Leaf)) { throw "没有找到签名 APK：$built" }
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$target = Join-Path $OutputDirectory "JMDownload-android-$Architecture$suffix.apk"
Copy-Item -LiteralPath $built -Destination $target -Force
Write-Host "APK: $target ($Configuration, $package)" -ForegroundColor Green
