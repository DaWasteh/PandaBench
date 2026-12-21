#include <windows.h>
#include <GL/gl.h>
#include <iostream>
#include <vector>
#include <chrono>

// Simple Win32 + OpenGL application that supports a smoke-test mode.
// In smoke-test mode it creates a hidden window, runs 120 physics steps
// (dummy), prints SMOKE_OK and exits. In interactive mode it shows a
// window and renders a clear color each frame.

// Forward declarations
LRESULT CALLBACK WindowProc(HWND hwnd, UINT uMsg, WPARAM wParam, LPARAM lParam);

struct App {
    HINSTANCE hInstance;
    HWND hwnd;
    HDC hdc;
    HGLRC hglrc;
    bool running;
    int width;
    int height;
    App(HINSTANCE hInst) : hInstance(hInst), hwnd(nullptr), hdc(nullptr), hglrc(nullptr), running(false), width(800), height(600) {}

    bool InitWindow(const wchar_t* title, bool visible = true) {
        WNDCLASSW wc = {};
        wc.lpfnWndProc = WindowProc;
        wc.hInstance = hInstance;
        wc.lpszClassName = L"SkateGameWindowClass";
        RegisterClassW(&wc);

        DWORD style = WS_OVERLAPPEDWINDOW;
        if (!visible) style = WS_POPUP; // hidden window for smoke test

        hwnd = CreateWindowExW(0, wc.lpszClassName, title, style,
                              CW_USEDEFAULT, CW_USEDEFAULT, width, height,
                              nullptr, nullptr, hInstance, nullptr);
        if (!hwnd) return false;
        if (visible) ShowWindow(hwnd, SW_SHOW);
        hdc = GetDC(hwnd);
        // Choose pixel format
        PIXELFORMATDESCRIPTOR pfd = {};
        pfd.nSize = sizeof(pfd);
        pfd.nVersion = 1;
        pfd.dwFlags = PFD_DRAW_TO_WINDOW | PFD_SUPPORT_OPENGL | PFD_DOUBLEBUFFER;
        pfd.iPixelType = PFD_TYPE_RGBA;
        pfd.cColorBits = 32;
        pfd.cDepthBits = 24;
        pfd.cStencilBits = 8;
        int pixelFormat = ChoosePixelFormat(hdc, &pfd);
        if (pixelFormat == 0) return false;
        if (!SetPixelFormat(hdc, pixelFormat, &pfd)) return false;
        hglrc = wglCreateContext(hdc);
        if (!hglrc) return false;
        wglMakeCurrent(hdc, hglrc);
        return true;
    }

    void Cleanup() {
        if (hglrc) {
            wglMakeCurrent(nullptr, nullptr);
            wglDeleteContext(hglrc);
            hglrc = nullptr;
        }
        if (hdc) {
            ReleaseDC(hwnd, hdc);
            hdc = nullptr;
        }
        if (hwnd) {
            DestroyWindow(hwnd);
            hwnd = nullptr;
        }
    }

    void RenderLoop() {
        running = true;
        MSG msg{};
        while (running) {
            while (PeekMessage(&msg, nullptr, 0, 0, PM_REMOVE)) {
                if (msg.message == WM_QUIT) {
                    running = false;
                    break;
                }
                TranslateMessage(&msg);
                DispatchMessage(&msg);
            }
            // Simple rendering
            glClearColor(0.1f, 0.2f, 0.3f, 1.0f);
            glClear(GL_COLOR_BUFFER_BIT | GL_DEPTH_BUFFER_BIT);
            SwapBuffers(hdc);
        }
    }

    // Dummy physics update for smoke test
    void StepPhysics() {
        // In a real game, physics would be updated here.
    }
};

LRESULT CALLBACK WindowProc(HWND hwnd, UINT uMsg, WPARAM wParam, LPARAM lParam) {
    switch (uMsg) {
        case WM_CLOSE:
            PostQuitMessage(0);
            return 0;
        case WM_DESTROY:
            PostQuitMessage(0);
            return 0;
        case WM_SIZE:
            // Handle resize if needed
            return 0;
    }
    return DefWindowProc(hwnd, uMsg, wParam, lParam);
}

int main(int argc, char** argv) {
    bool smoke = false;
    for (int i = 1; i < argc; ++i) {
        if (std::string(argv[i]) == "--smoke-test") {
            smoke = true;
            break;
        }
    }

    HINSTANCE hInst = GetModuleHandle(nullptr);
    App app(hInst);
    if (!app.InitWindow(L"SkateGame", !smoke)) {
        std::cerr << "Failed to initialize window." << std::endl;
        return 1;
    }

    if (smoke) {
        // Run 120 physics steps
        for (int i = 0; i < 120; ++i) {
            app.StepPhysics();
        }
        std::cout << "SMOKE_OK" << std::endl;
        app.Cleanup();
        return 0;
    }

    app.RenderLoop();
    app.Cleanup();
    return 0;
}
