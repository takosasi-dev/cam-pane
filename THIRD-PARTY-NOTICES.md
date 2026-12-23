# Third-party notices

CamPane 自身のコードは MIT です。ビルドのときに NuGet と Maven から取る物、配布物に同梱する物と、そのライセンスは次のとおりです(2026-11-24 に確認。PC 側は各パッケージの nuspec とライセンスの本文、Android 側は Gradle の依存の一覧と各プロジェクトが公表しているライセンス)。

ライセンスの本文は [licenses/](licenses/) にあり、v0.1.1 からは Windows の zip にも入っています。v0.0.1 と v0.0.2 の分は、2026-12-23 に、リリースのページへ `CamPane-Probe-licenses.zip` として足しました。

In English: CamPane's own code is under the MIT License. The license texts are in [licenses/](licenses/) and are included in the Windows zips from v0.1.1; for v0.0.1 and v0.0.2 they are attached to the release pages as `CamPane-Probe-licenses.zip`.

## PC 側(ビルドの時だけ使う物。配る物には入らない)

| パッケージ | 版 | ライセンス | 役目 |
|---|---|---|---|
| Microsoft.Windows.CsWin32 | 0.3.371 | MIT | Win32 と COM の宣言をビルドの時に生成する |
| Microsoft.Windows.SDK.Win32Metadata | 71.0.45-preview | Microsoft Windows SDK のライセンス | 上が読むメタデータ |
| Microsoft.Windows.WDK.Win32Metadata | 0.13.25-experimental | Microsoft Windows SDK のライセンス | 同上 |
| Microsoft.Windows.SDK.Win32Docs | 0.1.42-alpha | Microsoft Windows SDK のライセンス | 同上(説明文) |

Windows SDK のライセンスの 3 つは、このリポジトリにも、配る zip にも入りません。自分でビルドすると、`CamPane.Platform.pdb` と `CamPane.Probe.pdb`(デバッグ用の記号)に、`Win32Docs` の説明文の一部が入ります。ビルドした物を配るときは、この 2 つを外してください(`tools/publish.ps1` は外します)。

## PC 側(参照するが、出力には入らない物)

| パッケージ | 版 | ライセンス | 役目 |
|---|---|---|---|
| System.Security.Cryptography.ProtectedData | 10.0.0 | MIT | `CamPane.Link` が参照する。PC の識別の鍵を DPAPI で守る(動く時は、同梱する Windows Desktop のランタイムに入っている同じ物を使う) |

## PC 側(テストの時だけ使う物)

| パッケージ | 版 | ライセンス |
|---|---|---|
| xunit(xunit.core / xunit.assert / xunit.analyzers / xunit.extensibility.* を含む) | 2.9.3(analyzers は 1.18.0) | Apache-2.0 |
| xunit.abstractions | 2.0.3 | Apache-2.0 |
| xunit.runner.visualstudio | 3.1.4 | Apache-2.0 |
| Microsoft.NET.Test.Sdk(Microsoft.CodeCoverage / Microsoft.TestPlatform.* を含む) | 17.14.1 | MIT |
| Newtonsoft.Json | 13.0.3 | MIT |

## PC 側(Windows の zip に同梱する物)

Releases の Windows の zip は、.NET を入れていない PC でも動くように、次のランタイムを同梱しています(自己完結型の発行。版は zip を作った SDK による。v0.1.1 は 10.0.16、v0.0.1 と v0.0.2 は 10.0.11)。

| 同梱する物 | ライセンス | ライセンスの本文 | ソース |
|---|---|---|---|
| .NET 10 のランタイム(Microsoft.NETCore.App) | MIT | `licenses/MIT-dotnet.txt` | https://github.com/dotnet/runtime |
| Windows Desktop のランタイム(Microsoft.WindowsDesktop.App。WPF と Windows Forms を含む) | MIT | `licenses/MIT-dotnet.txt` | https://github.com/dotnet/wpf 、https://github.com/dotnet/winforms |

Microsoft.NETCore.App の中に含まれる他者のコードの表示は、同梱した版の物を `licenses/dotnet-THIRD-PARTY-NOTICES.txt` として配ります(zip を作る時に入れるので、リポジトリにはありません)。WPF と Windows Forms の分は、それぞれのリポジトリの THIRD-PARTY-NOTICES.TXT にあります。

## Android 側(app の APK に入る物)

`:app` が直接使うのは Compose の BOM 2024.10.00(`androidx.compose.material3:material3` 1.3.0 ほか)と `androidx.activity:activity-compose` 1.9.3 です。`:link` と `:camera` は Android の SDK だけを使います。下は推移的な物を含む全部で、2026-12-23 に `cd android; .\gradlew.bat -q :app:dependencies --configuration releaseRuntimeClasspath` で出した解決後の版です(ライセンスは各版の POM の `<licenses>` で確かめた物)。本文は `licenses/Apache-2.0.txt` です。

| ライブラリ | 版 | ライセンス |
|---|---|---|
| androidx.activity:activity-compose | 1.9.3 | Apache-2.0 |
| androidx.activity:activity-ktx | 1.9.3 | Apache-2.0 |
| androidx.activity:activity | 1.9.3 | Apache-2.0 |
| androidx.annotation:annotation-experimental | 1.4.1 | Apache-2.0 |
| androidx.annotation:annotation-jvm | 1.8.1 | Apache-2.0 |
| androidx.annotation:annotation | 1.8.1 | Apache-2.0 |
| androidx.arch.core:core-common | 2.2.0 | Apache-2.0 |
| androidx.arch.core:core-runtime | 2.2.0 | Apache-2.0 |
| androidx.autofill:autofill | 1.0.0 | Apache-2.0 |
| androidx.collection:collection-jvm | 1.4.4 | Apache-2.0 |
| androidx.collection:collection-ktx | 1.4.4 | Apache-2.0 |
| androidx.collection:collection | 1.4.4 | Apache-2.0 |
| androidx.compose.animation:animation-android | 1.7.4 | Apache-2.0 |
| androidx.compose.animation:animation-core-android | 1.7.4 | Apache-2.0 |
| androidx.compose.animation:animation-core | 1.7.4 | Apache-2.0 |
| androidx.compose.animation:animation | 1.7.4 | Apache-2.0 |
| androidx.compose.foundation:foundation-android | 1.7.4 | Apache-2.0 |
| androidx.compose.foundation:foundation-layout-android | 1.7.4 | Apache-2.0 |
| androidx.compose.foundation:foundation-layout | 1.7.4 | Apache-2.0 |
| androidx.compose.foundation:foundation | 1.7.4 | Apache-2.0 |
| androidx.compose.material3:material3-android | 1.3.0 | Apache-2.0 |
| androidx.compose.material3:material3 | 1.3.0 | Apache-2.0 |
| androidx.compose.material:material-icons-core-android | 1.7.4 | Apache-2.0 |
| androidx.compose.material:material-icons-core | 1.7.4 | Apache-2.0 |
| androidx.compose.material:material-ripple-android | 1.7.4 | Apache-2.0 |
| androidx.compose.material:material-ripple | 1.7.4 | Apache-2.0 |
| androidx.compose.runtime:runtime-android | 1.7.4 | Apache-2.0 |
| androidx.compose.runtime:runtime-saveable-android | 1.7.4 | Apache-2.0 |
| androidx.compose.runtime:runtime-saveable | 1.7.4 | Apache-2.0 |
| androidx.compose.runtime:runtime | 1.7.4 | Apache-2.0 |
| androidx.compose.ui:ui-android | 1.7.4 | Apache-2.0 |
| androidx.compose.ui:ui-geometry-android | 1.7.4 | Apache-2.0 |
| androidx.compose.ui:ui-geometry | 1.7.4 | Apache-2.0 |
| androidx.compose.ui:ui-graphics-android | 1.7.4 | Apache-2.0 |
| androidx.compose.ui:ui-graphics | 1.7.4 | Apache-2.0 |
| androidx.compose.ui:ui-text-android | 1.7.4 | Apache-2.0 |
| androidx.compose.ui:ui-text | 1.7.4 | Apache-2.0 |
| androidx.compose.ui:ui-unit-android | 1.7.4 | Apache-2.0 |
| androidx.compose.ui:ui-unit | 1.7.4 | Apache-2.0 |
| androidx.compose.ui:ui-util-android | 1.7.4 | Apache-2.0 |
| androidx.compose.ui:ui-util | 1.7.4 | Apache-2.0 |
| androidx.compose.ui:ui | 1.7.4 | Apache-2.0 |
| androidx.compose:compose-bom | 2024.10.00 | Apache-2.0(版をそろえる表だけ。APK に中身は入らない) |
| androidx.concurrent:concurrent-futures | 1.1.0 | Apache-2.0 |
| androidx.core:core-ktx | 1.13.1 | Apache-2.0 |
| androidx.core:core | 1.13.1 | Apache-2.0 |
| androidx.customview:customview-poolingcontainer | 1.0.0 | Apache-2.0 |
| androidx.emoji2:emoji2 | 1.3.0 | Apache-2.0 |
| androidx.graphics:graphics-path | 1.0.1 | Apache-2.0 |
| androidx.interpolator:interpolator | 1.0.0 | Apache-2.0 |
| androidx.lifecycle:lifecycle-common-java8 | 2.8.3 | Apache-2.0 |
| androidx.lifecycle:lifecycle-common-jvm | 2.8.3 | Apache-2.0 |
| androidx.lifecycle:lifecycle-common | 2.8.3 | Apache-2.0 |
| androidx.lifecycle:lifecycle-livedata-core | 2.8.3 | Apache-2.0 |
| androidx.lifecycle:lifecycle-process | 2.8.3 | Apache-2.0 |
| androidx.lifecycle:lifecycle-runtime-android | 2.8.3 | Apache-2.0 |
| androidx.lifecycle:lifecycle-runtime-compose-android | 2.8.3 | Apache-2.0 |
| androidx.lifecycle:lifecycle-runtime-compose | 2.8.3 | Apache-2.0 |
| androidx.lifecycle:lifecycle-runtime-ktx-android | 2.8.3 | Apache-2.0 |
| androidx.lifecycle:lifecycle-runtime-ktx | 2.8.3 | Apache-2.0 |
| androidx.lifecycle:lifecycle-runtime | 2.8.3 | Apache-2.0 |
| androidx.lifecycle:lifecycle-viewmodel-android | 2.8.3 | Apache-2.0 |
| androidx.lifecycle:lifecycle-viewmodel-ktx | 2.8.3 | Apache-2.0 |
| androidx.lifecycle:lifecycle-viewmodel-savedstate | 2.8.3 | Apache-2.0 |
| androidx.lifecycle:lifecycle-viewmodel | 2.8.3 | Apache-2.0 |
| androidx.profileinstaller:profileinstaller | 1.3.1 | Apache-2.0 |
| androidx.savedstate:savedstate-ktx | 1.2.1 | Apache-2.0 |
| androidx.savedstate:savedstate | 1.2.1 | Apache-2.0 |
| androidx.startup:startup-runtime | 1.1.1 | Apache-2.0 |
| androidx.tracing:tracing | 1.0.0 | Apache-2.0 |
| androidx.versionedparcelable:versionedparcelable | 1.1.1 | Apache-2.0 |
| com.google.guava:listenablefuture | 1.0 | Apache-2.0(親 POM に記載) |
| org.jetbrains.kotlin:kotlin-stdlib-common | 2.0.21 | Apache-2.0 |
| org.jetbrains.kotlin:kotlin-stdlib-jdk7 | 1.8.20 | Apache-2.0 |
| org.jetbrains.kotlin:kotlin-stdlib-jdk8 | 1.8.20 | Apache-2.0 |
| org.jetbrains.kotlin:kotlin-stdlib | 2.0.21 | Apache-2.0 |
| org.jetbrains.kotlinx:kotlinx-coroutines-android | 1.7.3 | Apache-2.0 |
| org.jetbrains.kotlinx:kotlinx-coroutines-bom | 1.7.3 | Apache-2.0(版をそろえる表だけ。APK に中身は入らない) |
| org.jetbrains.kotlinx:kotlinx-coroutines-core-jvm | 1.7.3 | Apache-2.0 |
| org.jetbrains.kotlinx:kotlinx-coroutines-core | 1.7.3 | Apache-2.0 |
| org.jetbrains:annotations | 23.0.0 | Apache-2.0 |

## Android 側(probe の APK に入る物)

v0.0.1 と v0.0.2 で出した測定用の APK の物です。版は `cd android; .\gradlew.bat -q :probe:dependencies --configuration releaseRuntimeClasspath` で確かめました。本文は `licenses/Apache-2.0.txt` です。

| パッケージ | 版 | ライセンス |
|---|---|---|
| org.jetbrains.kotlin:kotlin-stdlib | 2.0.21 | Apache-2.0 |
| org.jetbrains:annotations | 13.0 | Apache-2.0 |

## Android 側(テストの時だけ使う物。APK には入らない)

| パッケージ | 版 | ライセンス |
|---|---|---|
| junit:junit | 4.13.2 | EPL-1.0 |
| org.hamcrest:hamcrest-core | 1.3 | BSD-3-Clause |
| com.vaadin.external.google:android-json | 0.0.20131108.vaadin1 | Apache-2.0(AOSP の org.json を切り出した物) |

junit(EPL-1.0)は、作者の判断でテスト専用の例外にしました。APK には入りません。
