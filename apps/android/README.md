# Shruti for Android

An independent Kotlin app and Android voice keyboard. This first version uses Android’s on-device speech service. It needs Android 12 or later and an offline speech service for the phone’s selected language.

## Build

Install JDK 17 or newer, Android SDK Platform 36, and Build Tools 35.0.0. Set `ANDROID_HOME` or set `sdk.dir` in `apps/android/local.properties`.

From the repository root:

```sh
npm ci
npx nx run android:build
npx nx run android:test
```

The APK is written to `apps/android/app/build/outputs/apk/debug/app-debug.apk`. The `test` target runs Android Lint. Android Studio can also open this directory as a standalone Gradle project.

## Try the keyboard

1. Install the debug APK and open Shruti. Allow microphone access.
2. Tap **Start dictation** to try a short phrase in the preview field.
3. Tap **Enable Shruti keyboard**, enable **Shruti voice typing** in Android settings, then return to Shruti.
4. Tap **Choose keyboard** and select **Shruti voice typing**. Focus a regular text field in another app and tap **Start dictation**.
5. Use **Switch keyboard** to return to your typing keyboard.

The keyboard uses the active text connection. It drops a pending result if Android switches to another input field or if you close the keyboard. Password and non-text fields use the switch-keyboard action.

See the [speech-server plan](../../services/speech-server/README.md) for the planned LAN connection.
