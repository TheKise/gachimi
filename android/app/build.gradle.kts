plugins {
    id("com.android.application")
}

android {
    namespace = "com.phonelink.app"
    compileSdk = 35

    defaultConfig {
        applicationId = "com.phonelink.app"
        minSdk = 28
        targetSdk = 35
        versionCode = 4
        versionName = "1.2.0"
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            // Ký bằng khoá debug để cài trực tiếp (không đưa lên Play Store)
            signingConfig = signingConfigs.getByName("debug")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}

dependencies {
    implementation("com.journeyapps:zxing-android-embedded:4.3.0")
    // zxing cần androidx.core lúc chạy (thiếu là văng app khi mở màn quét QR)
    implementation("androidx.core:core:1.13.1")
}
