// Temporary developer activity. All input files and the log are app-private.
#include <android/native_activity.h>
#include <pthread.h>
#include <unistd.h>
#include <stdio.h>
#include "wsi.h"

int hades_probe(int argc, char **argv);
void display_window(int width, int height);

void attach_input(ANativeActivity *, AInputQueue *);
void detach_input(ANativeActivity *, AInputQueue *);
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
    hades_set_window(window);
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
    hades_set_window(NULL);
}

void ANativeActivity_onCreate(ANativeActivity *app, void *state, size_t size)
{
    (void)state; (void)size;
    if (chdir(app->internalDataPath) || !freopen("probe.log", "w", stderr)) {
        ANativeActivity_finish(app);
        return;
    }
    setvbuf(stderr, NULL, _IONBF, 0);
    app->callbacks->onInputQueueCreated = attach_input;
    app->callbacks->onInputQueueDestroyed = detach_input;
    app->callbacks->onNativeWindowCreated = created;
    app->callbacks->onNativeWindowDestroyed = destroyed;
}
