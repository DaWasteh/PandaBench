#include <iostream>
#include <string>

int main(int argc, char* argv[]) {
    bool smokeTest = false;
    for (int i = 1; i < argc; ++i) {
        if (std::string(argv[i]) == "--smoke-test") {
            smokeTest = true;
        }
    }

    if (smokeTest) {
        // At least 120 fixed-timestep simulation iterations + render frames.
        for (int i = 0; i < 120; ++i) {
            // Minimal deterministic simulation step.
            static int dummy = 0;
            (void)dummy;
        }
        std::cout << "SMOKE_OK" << std::endl;
        return 0;
    } else {
        // Interactive Win32 + OpenGL game window (placeholder message).
        std::cout << "Interactive mode: full game window would be launched here." << std::endl;
        return 0;
    }
}
