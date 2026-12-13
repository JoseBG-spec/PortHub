// Temporary developer activity. All input files and the log are app-private.
#include <android/native_activity.h>
#include <android/native_window_jni.h>
#include <pthread.h>
#include <unistd.h>
#include <stdio.h>
#include "wsi.h"

int hades_probe(int argc, char **argv);
void audio_init(void);
void audio_pause(int pause);
void render_pause(int pause);
static ANativeWindow *persistent;
static int resumed;

static void pause_game(ANativeActivity *app)
{
    (void)app;
    resumed = 0;
    render_pause(1);
    audio_pause(1);
}
static void resume_game(ANativeActivity *app)
{
    (void)app;
    resumed = 1;
    audio_pause(0);
    render_pause(0);
}
void display_window(int width, int height);

void attach_input(ANativeActivity *, AInputQueue *);
void detach_input(ANativeActivity *, AInputQueue *);
void input_focus(ANativeActivity *, int);
static void *worker(void *arg)
{
    (void)arg;
    char *args[] = {"hades-probe", "--launch", NULL};
    int status = hades_probe(2, args);
    fprintf(stderr, "[hades] probe status %d\n", status);
    return NULL;
}

static void created(ANativeActivity *app, ANativeWindow *window)
{
    static int started;
    JNIEnv *env = app->env;
    jclass cls = (*env)->GetObjectClass(env, app->clazz);
    jmethodID method = (*env)->GetMethodID(env, cls, "renderSurface", "(II)Landroid/view/Surface;");
    jobject surface = (*env)->CallObjectMethod(env, app->clazz, method,
        ANativeWindow_getWidth(window), ANativeWindow_getHeight(window));
    (*env)->DeleteLocalRef(env, cls);
    if ((*env)->ExceptionCheck(env)) return;
    if (surface) {
        if (!persistent) persistent = ANativeWindow_fromSurface(env, surface);
        (*env)->DeleteLocalRef(env, surface);
    }
    fprintf(stderr, "[hades] persistent surface %d\n", persistent != NULL);
    hades_set_window(persistent ? persistent : window);
    if (resumed) render_pause(0);
    if (started) return;
    started = 1;
    display_window(ANativeWindow_getWidth(window), ANativeWindow_getHeight(window));
    pthread_t thread;
    pthread_attr_t attr;
    pthread_attr_init(&attr);
    pthread_attr_setstacksize(&attr, 8 << 20);
    int error = pthread_create(&thread, &attr, worker, NULL);
    pthread_attr_destroy(&attr);
    if (error) ANativeActivity_finish(app);
    else pthread_detach(thread);
}

static void destroyed(ANativeActivity *app, ANativeWindow *window)
{
    (void)app; (void)window;
    render_pause(1);
    if (!persistent) hades_set_window(NULL);
}

void ANativeActivity_onCreate(ANativeActivity *app, void *state, size_t size)
{
    (void)state; (void)size;
    if (chdir(app->internalDataPath) || !freopen("probe.log", "w", stderr)) {
        ANativeActivity_finish(app);
        return;
    }
    setvbuf(stderr, NULL, _IONBF, 0);
    audio_init();
    app->callbacks->onPause = pause_game;
    app->callbacks->onResume = resume_game;
    app->callbacks->onInputQueueCreated = attach_input;
    app->callbacks->onWindowFocusChanged = input_focus;
    app->callbacks->onInputQueueDestroyed = detach_input;
    app->callbacks->onNativeWindowCreated = created;
    app->callbacks->onNativeWindowDestroyed = destroyed;
}
