# Hades I on Android

The developer APK reached the opening room in Tartarus on an arm64 Retroid Pocket 5 using the Steam Windows Vulkan build. Box64 runs the x64 game code. Android handles the window, Vulkan and input without a desktop container. Keep the recipe outside the Android catalog until Set up can download, prepare and launch the game without a second launcher or a manual import.

## Device checks

Injected Android gamepad events navigated the menu, selected an empty test slot and advanced past the title. The game played the intro, rendered Zagreus and the HUD, and accepted movement and interaction through the first door. In the next room, casting consumed a charge, enemies took and dealt damage, and death returned the player to the House of Hades. Physical controls, sustained performance and app resume still need testing. Unsupported imports can log a warning and return zero, so a successful launch does not establish full compatibility.

The game uses its bundled x64 Bink library for character animations as well as movies. The staging helper's `--no-video` option is for diagnostics only. It can leave characters invisible.

## File selection

Steam app 1145360 splits [content](https://steamdb.info/depot/1145361/) and [release binaries](https://steamdb.info/depot/1145363/). Keep the relative paths of Content and x64Vk. The Vulkan executable loads EngineWin64sv.dll, which exports AppMain and InitWindow. Select the 720p packages and movies alongside the Vulkan shaders, audio and scripts. On the tested Steam installation the plan covers 2,998 files (4,291,026,780 bytes). The display can still be 1920 by 1080. No game assets belong in Git.

Run the app unit tests with PORTHUB_HADES_DIR pointing to the root of a local Steam install for an optional read-only check. The synthetic selection test runs without the game.

## Native bridge

Build with an Android NDK toolchain from this directory.

```sh
cmake -S . -B build/android -DCMAKE_TOOLCHAIN_FILE="$NDK/build/cmake/android.toolchain.cmake" -DANDROID_ABI=arm64-v8a -DANDROID_PLATFORM=android-26
cmake --build build/android
```

The static library expects the existing Box64 bx_import_bridge implementation at final link. The host must call hades_set_window on window creation and clear it before releasing the window. After Box64 initialization, consult hades_wsi_proc from the guest Vulkan loader for global and enabled instance commands. The adapter maps the extension name in both directions and creates a real Android surface. [Android WSI](https://docs.vulkan.org/spec/latest/chapters/VK_KHR_surface/wsi.html) guarantees queue family presentation support. Surface creation takes a temporary window reference to cover concurrent teardown.

The adapter uses driver allocation and rejects unsupported instance and surface extension chains. Keep guest callbacks out of native driver calls. Unsupported commands return NULL from the lookup. The Hades dispatch table handles the tested renderer path and reports the first unsupported driver command. It maps the desktop BGRA backbuffer, image views and render passes to the Android RGBA surface.

Run the mock driver tests on a host with Vulkan headers. No GPU or Vulkan runtime is required.

```sh
cmake -S . -B build/host -DVULKAN_HEADERS=/path/to/include
cmake --build build/host
ctest --test-dir build/host --output-on-failure
```

## Reproduce the Android test

Build Box64 v0.4.4 first with the Android flags from [the IL2CPP runner](../unity-runner/il2cpp/build.sh). Set BOX64 to its source tree with the completed build-a64 subdirectory. The probe links its objects with PortHub’s PE loader, Windows shims and the macOS runner’s SDL controller support. It needs a JDK, Python 3, CMake, Ninja, Android SDK 36 and an arm64 Android 11 or later device. The packaging helper defaults to NDK 28.2.13676358 and build tools 36.0.0.

Run these commands from tools/hades-runner. Use a separate build directory from the standalone WSI build.

```sh
cmake -S . -B build/probe -G Ninja -DCMAKE_TOOLCHAIN_FILE="$NDK/build/cmake/android.toolchain.cmake" -DANDROID_ABI=arm64-v8a -DANDROID_PLATFORM=android-30 -DCMAKE_BUILD_TYPE=RelWithDebInfo -DBOX64="$BOX64"
cmake --build build/probe
python package_probe.py build/probe
adb -s "$SERIAL" install -r build/probe/hades-probe.apk
python stage_probe.py "$SERIAL" "$HADES_DIR" build/probe
adb -s "$SERIAL" shell am start -n dev.porthub.hadesprobe/android.app.NativeActivity
adb -s "$SERIAL" shell run-as dev.porthub.hadesprobe tail -100 files/probe.log
```

HADES_DIR must contain x64Vk and Content. Staging streams the selected files into the debug app’s private storage. No game or account data is bundled with the APK. The profile is offline, with audio and telemetry disabled. Uninstalling the debug app removes its files **including its local test saves**.
