// 端末側の本体アプリ(ホーム・ペアリング・映す・設定の画面)。Compose + Material 3、固定の暗い配色。
// 依存の向きは app → link、app → camera。足した依存のライセンスはリポジトリ直下の THIRD-PARTY-NOTICES.md(合流の後にリーダーが書く)。
plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
    id("org.jetbrains.kotlin.plugin.compose")
}

android {
    namespace = "io.github.takosasidev.campane"
    compileSdk = 35

    defaultConfig {
        applicationId = "io.github.takosasidev.campane"
        minSdk = 24
        targetSdk = 35
        versionCode = 1
        versionName = "0.1.0"
    }

    // 配布の鍵は環境変数で渡したときだけ使う(TabSpan と同じ形)。鍵とパスワードをリポジトリに入れない
    val keystore = System.getenv("CAMPANE_KEYSTORE")
    signingConfigs {
        if (!keystore.isNullOrEmpty()) {
            create("release") {
                storeFile = file(keystore)
                storePassword = System.getenv("CAMPANE_KEYSTORE_PASSWORD")
                keyAlias = System.getenv("CAMPANE_KEY_ALIAS")
                keyPassword = System.getenv("CAMPANE_KEY_PASSWORD")
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            signingConfig = signingConfigs.findByName("release") ?: signingConfigs.getByName("debug")
        }
    }
    buildFeatures {
        compose = true
        buildConfig = true
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    kotlinOptions { jvmTarget = "17" }
}

dependencies {
    implementation(project(":link"))
    implementation(project(":camera"))
    implementation(platform("androidx.compose:compose-bom:2024.10.00"))
    implementation("androidx.compose.material3:material3")
    implementation("androidx.activity:activity-compose:1.9.3")
    testImplementation("junit:junit:4.13.2")
}
