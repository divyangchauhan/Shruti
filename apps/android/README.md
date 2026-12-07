# Shruti for Android

This Kotlin and Gradle project is the starting point for the Android app. It has its own application ID and SDK settings. The debug APK verifies the build setup. The launcher, voice keyboard, and speech-server client belong to the Android implementation.

Install JDK 17 or newer, Android SDK Platform 36, and Build Tools 35.0.0. Set `ANDROID_HOME` or put `sdk.dir` in `apps/android/local.properties`.

From the repository root, run:

```sh
npm ci
npx nx run android:build
npx nx run android:test
```

The second Nx target runs Android Lint. The build places the debug APK under `apps/android/app/build/outputs/apk/debug/`. Android Studio can open `apps/android` as a standalone Gradle project.

See the [speech-server plan](../../services/speech-server/README.md) for the planned LAN connection.
