package dev.porthub.hadesprobe;

import android.app.Activity;
import android.content.Intent;
import android.net.Uri;
import android.os.Bundle;
import android.view.Gravity;
import android.widget.TextView;
import java.io.*;
import java.nio.file.Files;
import java.nio.file.StandardCopyOption;
import java.util.concurrent.Executors;

public final class SetupActivity extends Activity {
    private static final java.util.concurrent.Executor IO = Executors.newSingleThreadExecutor();
    private TextView message;
    private static native boolean driverReady();

    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        message = new TextView(this);
        message.setGravity(Gravity.CENTER);
        message.setText("Preparing Hades…");
        setContentView(message);
        IO.execute(() -> {
            try {
                System.loadLibrary("hadesprobe");
                if (!driverReady()) {
                    runOnUiThread(() -> message.setText("Hades could not start the Vulkan 1.1 graphics driver. Check for a system update. This device may be unsupported."));
                    return;
                }
                prepare();
                runOnUiThread(() -> {
                    if (isFinishing() || isDestroyed()) return;
                    startActivity(new Intent(this, GameActivity.class));
                    finish();
                });
            } catch (UnsatisfiedLinkError e) {
                android.util.Log.e("Hades", "Runner unavailable", e);
                runOnUiThread(() -> message.setText("This device could not load the ARM64 Hades runner."));
            } catch (SecurityException e) {
                runOnUiThread(() -> message.setText("Open Hades from PortHub to finish importing the game files."));
            } catch (Exception e) {
                android.util.Log.e("Hades", "Setup failed", e);
                runOnUiThread(() -> message.setText("Could not prepare Hades. Check available storage and run Set up in PortHub again."));
            }
        });
    }

    private void prepare() throws Exception {
        File dir = getFilesDir().getCanonicalFile();
        File fmod = new File(dir, "fmod");
        long build = getPackageManager().getPackageInfo(getPackageName(), 0).lastUpdateTime;
        android.content.SharedPreferences prefs = getSharedPreferences("setup", MODE_PRIVATE);
        if (prefs.getLong("installed", -1) == build && new File(dir, "Hades.exe").isFile()) return;
        Files.createDirectories(fmod.toPath());
        for (String lib : new String[]{"libfmod.so", "libfmodstudio.so"}) {
            try (InputStream in = getAssets().open("install/" + lib)) {
                File file = new File(fmod, lib);
                Files.copy(in, file.toPath(), StandardCopyOption.REPLACE_EXISTING);
                if (!file.setReadOnly()) throw new IOException("Cannot protect audio library");
            }
        }
        // Only trust the provider named in the locally signed APK.
        final Uri root;
        try (BufferedReader reader = new BufferedReader(new InputStreamReader(getAssets().open("install/authority")))) {
            root = Uri.parse(reader.readLine());
        }
        GameFiles.importAll(dir, getAssets().open("install/files.bin"), name -> {
            Uri.Builder uri = root.buildUpon();
            for (String part : name.split("/")) uri.appendPath(part);
            InputStream in = getContentResolver().openInputStream(uri.build());
            if (in == null) throw new IOException("Download unavailable");
            return in;
        }, (done, count) -> {
            if (done % 10 == 0) runOnUiThread(() -> message.setText("Preparing Hades   " + done + " / " + count));
        });
        if (!prefs.edit().putLong("installed", build).commit()) throw new IOException("Cannot save setup status");
    }
}
