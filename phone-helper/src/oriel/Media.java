// SPDX-License-Identifier: GPL-3.0-or-later
package oriel;

import android.content.ComponentName;
import android.content.Context;
import android.content.ContextWrapper;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.media.MediaMetadata;
import android.media.session.MediaController;
import android.media.session.MediaSession;
import android.os.IBinder;
import android.net.Uri;
import android.os.Looper;
import android.util.Base64;

import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.lang.reflect.Constructor;
import java.lang.reflect.Field;
import java.lang.reflect.Method;
import java.net.HttpURLConnection;
import java.net.URL;
import java.util.ArrayList;
import java.util.List;

/**
 * Prints one app's media metadata, album art included, which {@code dumpsys media_session} leaves out.
 * Run by Oriel through {@code app_process} as the shell user, which holds MEDIA_CONTENT_CONTROL:
 * <pre>CLASSPATH=/data/local/tmp/oriel-media.dex app_process / oriel.Media [package] [art size]</pre>
 * Output: {@code key=value} lines (version, package, title, artist, album, duration, art as base64 JPEG), then {@code end}.
 */
public final class Media {
    /** For people reading the output; Oriel itself compares the phone's copy by hash and replaces an old one. */
    private static final int VERSION = 1;
    private static final String SHELL_PACKAGE = "com.android.shell";

    public static void main(String[] args) {
        int status = 0;
        try {
            run(args.length > 0 && !args[0].isEmpty() ? args[0] : null, args.length > 1 ? Integer.parseInt(args[1]) : 192);
        } catch (Throwable t) {
            Throwable cause = t;
            while (cause.getCause() != null) cause = cause.getCause();
            System.out.println("error=" + oneLine(cause.toString()));
            if (System.getenv("ORIEL_DEBUG") != null) t.printStackTrace(System.out);
            status = 1;
        }
        System.out.println("end");
        System.out.flush();
        // Binder threads would keep the process alive.
        System.exit(status);
    }

    private static void run(String pkg, int artSize) throws Exception {
        System.out.println("version=" + VERSION);
        Context context = shellContext();
        boolean debug = System.getenv("ORIEL_DEBUG") != null;
        List<MediaSession.Token> tokens = activeSessions(pkg);
        if (debug) System.out.println("debug=" + tokens.size() + " sessions");
        for (MediaSession.Token token : tokens) {
            MediaController controller = new MediaController(context, token);
            if (debug) System.out.println("debug=" + controller.getPackageName() + " metadata " + (controller.getMetadata() != null));
            if (pkg != null && !pkg.equals(controller.getPackageName())) continue;
            MediaMetadata metadata = controller.getMetadata();
            if (metadata == null) continue;

            System.out.println("package=" + controller.getPackageName());
            print("title", text(metadata, MediaMetadata.METADATA_KEY_TITLE, MediaMetadata.METADATA_KEY_DISPLAY_TITLE));
            print("artist", text(metadata, MediaMetadata.METADATA_KEY_ARTIST, MediaMetadata.METADATA_KEY_ALBUM_ARTIST, MediaMetadata.METADATA_KEY_DISPLAY_SUBTITLE));
            print("album", text(metadata, MediaMetadata.METADATA_KEY_ALBUM));
            long duration = metadata.getLong(MediaMetadata.METADATA_KEY_DURATION);
            if (duration > 0) System.out.println("duration=" + duration);

            Bitmap art = art(context, metadata);
            if (art != null) {
                System.out.println("art=" + encode(art, artSize));
            }
            return;
        }
    }

    private static String text(MediaMetadata metadata, String... keys) {
        for (String key : keys) {
            CharSequence value = metadata.getText(key);
            if (value != null && value.length() > 0) return value.toString();
        }
        return null;
    }

    private static Bitmap art(Context context, MediaMetadata metadata) {
        for (String key : new String[] {
                MediaMetadata.METADATA_KEY_ALBUM_ART, MediaMetadata.METADATA_KEY_ART, MediaMetadata.METADATA_KEY_DISPLAY_ICON }) {
            Bitmap bitmap = metadata.getBitmap(key);
            if (bitmap != null) return bitmap;
        }
        // Apps that only give a link: what the phone's own media controls would load.
        for (String key : new String[] {
                MediaMetadata.METADATA_KEY_ALBUM_ART_URI, MediaMetadata.METADATA_KEY_ART_URI, MediaMetadata.METADATA_KEY_DISPLAY_ICON_URI }) {
            String uri = metadata.getString(key);
            if (uri == null || uri.isEmpty()) continue;
            try {
                Bitmap bitmap = load(context, uri);
                if (bitmap != null) return bitmap;
            } catch (Throwable ignored) {
                // Not readable by the shell user (an app's private content provider): try the next one.
            }
        }
        return null;
    }

    private static Bitmap load(Context context, String uri) throws Exception {
        if (uri.startsWith("http://") || uri.startsWith("https://")) {
            HttpURLConnection connection = (HttpURLConnection) new URL(uri).openConnection();
            connection.setConnectTimeout(3000);
            connection.setReadTimeout(3000);
            try (InputStream in = connection.getInputStream()) {
                return BitmapFactory.decodeStream(in);
            } finally {
                connection.disconnect();
            }
        }
        try (InputStream in = context.getContentResolver().openInputStream(Uri.parse(uri))) {
            return in == null ? null : BitmapFactory.decodeStream(in);
        }
    }

    private static String encode(Bitmap art, int size) {
        int w = art.getWidth(), h = art.getHeight();
        float scale = Math.min(1f, (float) size / Math.max(w, h));
        Bitmap scaled = scale < 1f ? Bitmap.createScaledBitmap(art, Math.max(1, Math.round(w * scale)), Math.max(1, Math.round(h * scale)), true) : art;
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        scaled.compress(Bitmap.CompressFormat.JPEG, 88, out);
        return Base64.encodeToString(out.toByteArray(), Base64.NO_WRAP);
    }

    private static void print(String key, String value) {
        if (value != null) System.out.println(key + "=" + oneLine(value));
    }

    private static String oneLine(String s) {
        return s.replace('\r', ' ').replace('\n', ' ');
    }

    /**
     * A context for system services outside an app, as scrcpy's server makes one: a bare ActivityThread's system
     * context, reporting the shell's package so permission checks see who we are.
     */
    private static Context shellContext() throws Exception {
        if (Looper.getMainLooper() == null) Looper.prepareMainLooper();
        Class<?> activityThreadClass = Class.forName("android.app.ActivityThread");
        Constructor<?> constructor = activityThreadClass.getDeclaredConstructor();
        constructor.setAccessible(true);
        Object activityThread = constructor.newInstance();
        Field current = activityThreadClass.getDeclaredField("sCurrentActivityThread");
        current.setAccessible(true);
        current.set(null, activityThread);
        Field systemThread = activityThreadClass.getDeclaredField("mSystemThread");
        systemThread.setAccessible(true);
        systemThread.setBoolean(activityThread, true);
        if (android.os.Build.VERSION.SDK_INT >= 31) {
            // Android 12+: the system context reads the configuration through a ConfigurationController,
            // which a bare ActivityThread lacks (scrcpy issue 4467).
            Class<?> controllerClass = Class.forName("android.app.ConfigurationController");
            Class<?> internalClass = Class.forName("android.app.ActivityThreadInternal");
            Constructor<?> controllerConstructor = controllerClass.getDeclaredConstructor(internalClass);
            controllerConstructor.setAccessible(true);
            Field controller = activityThreadClass.getDeclaredField("mConfigurationController");
            controller.setAccessible(true);
            controller.set(activityThread, controllerConstructor.newInstance(activityThread));
        }
        Method getSystemContext = activityThreadClass.getDeclaredMethod("getSystemContext");
        Context system = (Context) getSystemContext.invoke(activityThread);
        return new ContextWrapper(system) {
            @Override public String getPackageName() { return SHELL_PACKAGE; }
            @Override public String getOpPackageName() { return SHELL_PACKAGE; }
            @Override public Context getApplicationContext() { return this; }
        };
    }

    /**
     * The active sessions' tokens, most recent first, straight from the media_session system service: what
     * MediaSessionManager.getActiveSessions(null) asks for, without that class, which since Android 12 only works in
     * app processes (it needs the MediaServiceManager that ActivityThread installs for apps). Needs MEDIA_CONTENT_CONTROL.
     */
    @SuppressWarnings("unchecked")
    private static List<MediaSession.Token> activeSessions(String pkg) throws Exception {
        Class<?> serviceManager = Class.forName("android.os.ServiceManager");
        IBinder binder = (IBinder) serviceManager.getMethod("getService", String.class).invoke(null, "media_session");
        if (binder == null) throw new IllegalStateException("No media_session service");
        Class<?> stub = Class.forName("android.media.session.ISessionManager$Stub");
        Object service = stub.getMethod("asInterface", IBinder.class).invoke(null, binder);
        // getSessions(ComponentName notificationListener, int userId) since Android 10; Android 17 adds the
        // a package filter: getSessions(ComponentName, int, String).
        for (Method method : service.getClass().getMethods()) {
            if (!method.getName().equals("getSessions")) continue;
            Class<?>[] types = method.getParameterTypes();
            Object[] args = new Object[types.length];
            boolean known = types.length >= 2 && types[0] == ComponentName.class && types[1] == int.class;
            for (int i = 2; known && i < types.length; i++) {
                if (types[i] == String.class) args[i] = pkg;   // Android 17: only that app's sessions (null: all)
                else known = false;
            }
            if (!known) continue;
            args[1] = 0;   // the main user
            List<MediaSession.Token> tokens = (List<MediaSession.Token>) method.invoke(service, args);
            return tokens != null ? tokens : new ArrayList<>();
        }
        StringBuilder found = new StringBuilder();
        for (Method method : service.getClass().getMethods()) {
            if (method.getName().equals("getSessions")) found.append(' ').append(method);
        }
        throw new IllegalStateException("Unknown ISessionManager.getSessions:" + found);
    }

    private Media() {}
}
