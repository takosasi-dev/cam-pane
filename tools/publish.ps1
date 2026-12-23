# 配る一式を dist\ に作る: PC 側(.NET 同梱のフォルダと zip)と端末側の APK。版は android\app\build.gradle.kts の versionName。
# PC のフォルダは版に関係なく dist\<名前>-win-x64(ファイアウォールの許可やショートカットが exe の場所に付くため)。zip の名前と中のフォルダ名だけ版を付ける。
# Windows PowerShell 5.1 で動く書き方にする(このファイルは BOM 付き)。zip は .NET の ZipFile で作る(Compress-Archive は区切りが「\」になる)。
param(
    [switch]$SkipPc,
    [switch]$SkipAndroid
)
$ErrorActionPreference = 'Stop'
$App = 'CamPane'
$root = Split-Path -Parent $PSScriptRoot
$gradle = Get-Content -Raw -Encoding UTF8 (Join-Path $root 'android\app\build.gradle.kts')
if ($gradle -notmatch 'versionName\s*=\s*"([^"]+)"') { throw 'versionName が見つかりません' }
$version = $Matches[1]
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
$made = @()

if (-not $SkipPc) {
    $name = "$App-v$version-win-x64"
    $folder = Join-Path $dist "$App-win-x64"
    if (Test-Path $folder) { Remove-Item -Recurse -Force $folder }
    foreach ($proj in "$App.App", "$App.Probe") {
        & dotnet publish (Join-Path $root "pc\src\$proj\$proj.csproj") -c Release -r win-x64 --self-contained true -o $folder -nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "$proj の publish に失敗しました" }
    }
    # CsWin32 を使う 2 つの .pdb には、自動で作られたソースが Microsoft の API の説明文(Windows SDK のライセンス)ごと入る。配る物から外す(ほかの .pdb は、ログに行番号を出すために残す)
    Remove-Item (Join-Path $folder 'CamPane.Platform.pdb'), (Join-Path $folder 'CamPane.Probe.pdb')
    foreach ($doc in 'LICENSE', 'THIRD-PARTY-NOTICES.md', 'README.md', 'README.en.md') {
        Copy-Item (Join-Path $root $doc) $folder
    }
    # ライセンスの本文。.NET のランタイムが取り込んでいる物の告知は、同梱した版のパッケージから写す(無ければ止まる)
    Copy-Item -Recurse (Join-Path $root 'licenses') $folder
    $runtime = (Get-Content -Raw (Join-Path $folder "$App.App.runtimeconfig.json") | ConvertFrom-Json).runtimeOptions.includedFrameworks | Where-Object { $_.name -eq 'Microsoft.NETCore.App' }
    $packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
    Copy-Item (Join-Path $packages "microsoft.netcore.app.runtime.win-x64\$($runtime.version)\THIRD-PARTY-NOTICES.TXT") (Join-Path $folder 'licenses\dotnet-THIRD-PARTY-NOTICES.txt')
    $zip = Join-Path $dist "$name.zip"
    if (Test-Path $zip) { Remove-Item -Force $zip }
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    # 区切りを「/」にして 1 つずつ入れる(5.1 の CreateFromDirectory は「\」で書く)
    $archive = [System.IO.Compression.ZipFile]::Open($zip, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in Get-ChildItem -Recurse -File $folder) {
            $entry = $name + '/' + $file.FullName.Substring($folder.Length + 1).Replace('\', '/')
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $entry, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    } finally {
        $archive.Dispose()
    }
    $made += $zip
}

if (-not $SkipAndroid) {
    # 配布の鍵は、gradle が環境変数を読む作りで、かつ環境変数を渡したときだけ使う
    $keyVar = $App.ToUpperInvariant() + '_KEYSTORE'
    $signed = [bool][Environment]::GetEnvironmentVariable($keyVar) -and $gradle.Contains($keyVar)
    $task = if ($signed) { ':app:assembleRelease' } else { ':app:assembleDebug' }
    Push-Location (Join-Path $root 'android')
    try {
        & .\gradlew.bat --no-daemon -q $task
        if ($LASTEXITCODE -ne 0) { throw 'APK のビルドに失敗しました' }
    } finally {
        Pop-Location
    }
    $kind = if ($signed) { 'release' } else { 'debug' }
    $built = Get-ChildItem (Join-Path $root "android\app\build\outputs\apk\$kind") -Filter '*.apk' | Select-Object -First 1
    if (-not $built) { throw "APK($kind)が見つかりません" }
    $apk = Join-Path $dist "$App-v$version-android.apk"
    Copy-Item $built.FullName $apk -Force
    if (-not $signed) { Write-Host 'APK は debug の鍵で署名しています(仮)' }
    $made += $apk
}

foreach ($f in $made) {
    $hash = (Get-FileHash -Algorithm SHA256 $f).Hash.ToLowerInvariant()
    Write-Host ("{0}  {1}" -f $hash, (Split-Path -Leaf $f))
}
