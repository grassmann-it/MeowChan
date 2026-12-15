/* Build only for the native experiment, linked to the exact test-output LibVLC. */
#include <mach-o/dyld.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>
#include <time.h>

typedef struct libvlc_instance_t libvlc_instance_t;
extern libvlc_instance_t *libvlc_new(int argc, const char *const *argv);
extern void libvlc_release(libvlc_instance_t *instance);
extern const char *libvlc_get_changeset(void);

static double milliseconds(void)
{
    struct timespec time;
    clock_gettime(CLOCK_MONOTONIC, &time);
    return time.tv_sec * 1000.0 + time.tv_nsec / 1000000.0;
}

int main(int argc, char **argv)
{
    if (argc != 2 || (strcmp(argv[1], "generate") && strcmp(argv[1], "measure")))
        return 2;
    if (!strstr(libvlc_get_changeset(), "6de05adcba"))
        return 3;

    const char *const generate[] = {"--quiet", "--ignore-config", "--reset-plugins-cache", "--"};
    const char *const measure[] = {"--no-audio", "--no-spu", "--no-osd", "--no-video-title-show",
                                   "--no-media-library", "--avcodec-hw=none"};
    int generating = !strcmp(argv[1], "generate");
    double before = milliseconds();
    libvlc_instance_t *instance = generating ? libvlc_new(4, generate) : libvlc_new(6, measure);
    double created = milliseconds();
    if (!instance)
        return 4;

    unsigned loaded = 0;
    if (!generating)
        for (uint32_t image = 0; image < _dyld_image_count(); image++)
        {
            const char *path = _dyld_get_image_name(image);
            if (path && strstr(path, "/vlc/plugins/"))
                loaded++;
        }

    double releasing = milliseconds();
    libvlc_release(instance);
    printf("{\"initMs\": %.3f, \"releaseMs\": %.3f, \"loadedPluginImages\": %u}\n",
           created - before, milliseconds() - releasing, loaded);
    return 0;
}
