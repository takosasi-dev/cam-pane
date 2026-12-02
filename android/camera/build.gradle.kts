// カメラと圧縮の部品: Camera2 → SurfaceTexture → OpenGL ES → エンコーダーの面(probe の GL 経由の経路を写した物)。
// 依存のライブラリは持たない(Android の SDK だけ。CameraX は使わない)。接続と画面の型を参照しない。
plugins {
    id("com.android.library")
    id("org.jetbrains.kotlin.android")
}

android {
    namespace = "io.github.takosasidev.campane.camera"
    compileSdk = 35

    defaultConfig {
        minSdk = 24
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    kotlinOptions { jvmTarget = "17" }
}

dependencies {
    testImplementation("junit:junit:4.13.2")
}
