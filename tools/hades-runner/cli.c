#include <stdint.h>
#include <stdio.h>
#include <string.h>
#include "../unity-runner/il2cpp/src/bx.h"

int hades_probe(int argc, char **argv);
int main(int argc, char **argv)
{
    if (argc == 2 && !strcmp(argv[1], "--test-imports")) {
        // Follow the same linked lookup and binding path as the PE loader.
        bx_import_t *im = shim_lookup("msvcp140.dll", "_FInf");
        if (!im || !im->fn || bx_import_bridge(im) != im->fn) return 1;
        uint32_t bits;
        memcpy(&bits, im->fn, sizeof bits);
        if (bits != 0x7f800000u) return 1;
        puts("Hades collision constant bound as positive infinity");
        return 0;
    }
    return hades_probe(argc, argv);
}
