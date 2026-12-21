// skategame.cpp - Complete self-contained 3D physics-driven splatter skateboarding game
// Single file, C++20, Win32 + OpenGL (fixed pipeline), ZERO external libraries.
// Custom math, fixed-timestep physics, Verlet ragdoll, blood/gore, procedural textures/audio/font.
#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <mmsystem.h>
#include <mmreg.h>
#include <GL/gl.h>
#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <functional>
#include <random>
#include <string>
#include <vector>

static const float PI_F = 3.14159265358979323846f;
inline float clampf(float v, float a, float b) { return v < a ? a : (v > b ? b : v); }
inline float lerp(float a, float b, float t) { return a + (b - a) * t; }
inline float deg2rad(float d) { return d * PI_F / 180.0f; }
inline float rad2deg(float r) { return r * 180.0f / PI_F; }

// ============================== MATH ==============================
struct Vec3 {
    float x = 0, y = 0, z = 0;
    Vec3() = default;
    Vec3(float x_, float y_, float z_) : x(x_), y(y_), z(z_) {}
    Vec3 operator+(const Vec3& o) const { return {x + o.x, y + o.y, z + o.z}; }
    Vec3 operator-(const Vec3& o) const { return {x - o.x, y - o.y, z - o.z}; }
    Vec3 operator*(float s) const { return {x * s, y * s, z * s}; }
    Vec3 operator/(float s) const { return {x / s, y / s, z / s}; }
    Vec3 operator-() const { return {-x, -y, -z}; }
    Vec3& operator+=(const Vec3& o) { x += o.x; y += o.y; z += o.z; return *this; }
    Vec3& operator-=(const Vec3& o) { x -= o.x; y -= o.y; z -= o.z; return *this; }
    Vec3& operator*=(float s) { x *= s; y *= s; z *= s; return *this; }
    float lengthSq() const { return x * x + y * y + z * z; }
    float length() const { return std::sqrt(lengthSq()); }
    Vec3 normalized() const { float l = length(); return l > 1e-6f ? (*this) / l : Vec3(0, 1, 0); }
};
inline Vec3 operator*(float s, const Vec3& v) { return v * s; }
inline float dot(const Vec3& a, const Vec3& b) { return a.x * b.x + a.y * b.y + a.z * b.z; }
inline Vec3 cross(const Vec3& a, const Vec3& b) { return {a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x}; }
inline Vec3 lerp(const Vec3& a, const Vec3& b, float t) { return a + (b - a) * t; }
inline Vec3 forwardFromHeading(float h) { return {std::sin(h), 0, std::cos(h)}; }
inline Vec3 rightFromHeading(float h) { return {std::cos(h), 0, -std::sin(h)}; }

struct Mat4 {
    float m[16];
    Mat4() { std::memset(m, 0, sizeof(m)); m[0] = m[5] = m[10] = m[15] = 1.0f; }
    static Mat4 identity() { return Mat4(); }
    static Mat4 perspective(float fovDeg, float aspect, float nearP, float farP) {
        Mat4 r; std::memset(r.m, 0, sizeof(r.m));
        float f = 1.0f / std::tan(deg2rad(fovDeg) * 0.5f);
        r.m[0] = f / aspect; r.m[5] = f;
        r.m[10] = (farP + nearP) / (nearP - farP); r.m[11] = -1.0f;
        r.m[14] = 2.0f * farP * nearP / (nearP - farP);
        return r;
    }
    static Mat4 ortho(float l, float rgt, float b, float t, float n, float f) {
        Mat4 r; std::memset(r.m, 0, sizeof(r.m));
        r.m[0] = 2.0f / (rgt - l); r.m[5] = 2.0f / (t - b); r.m[10] = -2.0f / (f - n);
        r.m[12] = -(rgt + l) / (rgt - l); r.m[13] = -(t + b) / (t - b); r.m[14] = -(f + n) / (f - n); r.m[15] = 1.0f;
        return r;
    }
    static Mat4 lookAt(const Vec3& eye, const Vec3& center, const Vec3& up) {
        Vec3 f = (center - eye).normalized();
        Vec3 r = cross(f, up).normalized();
        Vec3 u = cross(r, f);
        Mat4 res; std::memset(res.m, 0, sizeof(res.m));
        res.m[0] = r.x; res.m[4] = r.y; res.m[8] = r.z;
        res.m[1] = u.x; res.m[5] = u.y; res.m[9] = u.z;
        res.m[2] = -f.x; res.m[6] = -f.y; res.m[10] = -f.z;
        res.m[12] = -dot(r, eye); res.m[13] = -dot(u, eye); res.m[14] = dot(f, eye); res.m[15] = 1.0f;
        return res;
    }
    static Mat4 translation(const Vec3& v) { Mat4 r; r.m[12] = v.x; r.m[13] = v.y; r.m[14] = v.z; return r; }
    static Mat4 scale(const Vec3& v) { Mat4 r; r.m[0] = v.x; r.m[5] = v.y; r.m[10] = v.z; return r; }
    Mat4 operator*(const Mat4& o) const {
        Mat4 r; for (int col = 0; col < 4; ++col) for (int row = 0; row < 4; ++row) {
            float s = 0; for (int k = 0; k < 4; ++k) s += m[k * 4 + row] * o.m[col * 4 + k]; r.m[col * 4 + row] = s;
        } return r;
    }
    Vec3 transformPoint(const Vec3& v) const {
        float x = m[0] * v.x + m[4] * v.y + m[8] * v.z + m[12];
        float y = m[1] * v.x + m[5] * v.y + m[9] * v.z + m[13];
        float z = m[2] * v.x + m[6] * v.y + m[10] * v.z + m[14];
        float w = m[3] * v.x + m[7] * v.y + m[11] * v.z + m[15];
        if (std::fabs(w) > 1e-6f && std::fabs(w - 1.0f) > 1e-6f) { x /= w; y /= w; z /= w; }
        return {x, y, z};
    }
};

struct Quaternion {
    float x = 0, y = 0, z = 0, w = 1;
    static Quaternion identity() { return {}; }
    static Quaternion fromAxisAngle(const Vec3& axis, float angle) {
        Vec3 a = axis.normalized(); float s = std::sin(angle * 0.5f), c = std::cos(angle * 0.5f);
        return {a.x * s, a.y * s, a.z * s, c};
    }
    Quaternion operator*(const Quaternion& o) const {
        return {w * o.x + x * o.w + y * o.z - z * o.y, w * o.y - x * o.z + y * o.w + z * o.x,
                w * o.z + x * o.y - y * o.x + z * o.w, w * o.w - x * o.x - y * o.y - z * o.z};
    }
    Quaternion conjugated() const { return {-x, -y, -z, w}; }
    Vec3 rotate(const Vec3& v) const {
        Vec3 qv{x, y, z};
        Vec3 t = cross(qv, v) * 2.0f;
        return v + t * w + cross(qv, t);
    }
};

struct AABB {
    Vec3 mn, mx;
    bool contains(const Vec3& p) const { return p.x >= mn.x && p.x <= mx.x && p.y >= mn.y && p.y <= mx.y && p.z >= mn.z && p.z <= mx.z; }
    bool intersectsRay(const Vec3& origin, const Vec3& dir, float& tHit) const {
        float tmin = 0.0f, tmax = 1e9f;
        const float o[3] = {origin.x, origin.y, origin.z}, d[3] = {dir.x, dir.y, dir.z};
        const float lo[3] = {mn.x, mn.y, mn.z}, hi[3] = {mx.x, mx.y, mx.z};
        for (int i = 0; i < 3; ++i) {
            if (std::fabs(d[i]) < 1e-8f) { if (o[i] < lo[i] || o[i] > hi[i]) return false; }
            else { float inv = 1.0f / d[i]; float t0 = (lo[i] - o[i]) * inv, t1 = (hi[i] - o[i]) * inv; if (t0 > t1) std::swap(t0, t1); tmin = std::max(tmin, t0); tmax = std::min(tmax, t1); if (tmax < tmin) return false; }
        } tHit = tmin; return true;
    }
};
struct Ray { Vec3 origin, dir; };
struct Capsule {
    Vec3 a, b; float radius = 0.3f;
    float distanceToPoint(const Vec3& p) const {
        Vec3 ab = b - a; float t = ab.lengthSq() > 1e-8f ? clampf(dot(p - a, ab) / ab.lengthSq(), 0.0f, 1.0f) : 0.0f;
        return (p - (a + ab * t)).length();
    }
    bool rayIntersect(const Ray& ray, float& tHit) const { // sphere-ish approximation along segment
        Vec3 ab = b - a; float t = clampf(dot(ray.origin - a, ab) / (ab.lengthSq() + 1e-8f), 0.0f, 1.0f);
        Vec3 c = a + ab * t; Vec3 oc = c - ray.origin; float tt = dot(oc, ray.dir);
        if (tt < 0) return false; float d2 = oc.lengthSq() - tt * tt; if (d2 > radius * radius) return false; tHit = tt; return true;
    }
};
struct OBB {
    Vec3 center; Vec3 axes[3]; Vec3 half;
    bool containsPoint(const Vec3& p) const { Vec3 d = p - center; return std::fabs(dot(d, axes[0])) <= half.x && std::fabs(dot(d, axes[1])) <= half.y && std::fabs(dot(d, axes[2])) <= half.z; }
    bool rayIntersect(const Ray& ray, float& tHit) const {
        // transform ray into local space, slab test
        Vec3 lo = ray.origin - center; Vec3 ld{dot(lo, axes[0]), dot(lo, axes[1]), dot(lo, axes[2])};
        Vec3 rd{dot(ray.dir, axes[0]), dot(ray.dir, axes[1]), dot(ray.dir, axes[2])};
        float o[3] = {ld.x, ld.y, ld.z}, d[3] = {rd.x, rd.y, rd.z}, h[3] = {half.x, half.y, half.z};
        float tmin = 0.0f, tmax = 1e9f;
        for (int i = 0; i < 3; ++i) { if (std::fabs(d[i]) < 1e-8f) { if (std::fabs(o[i]) > h[i]) return false; } else { float inv = 1.0f / d[i]; float t0 = (-h[i] - o[i]) * inv, t1 = (h[i] - o[i]) * inv; if (t0 > t1) std::swap(t0, t1); tmin = std::max(tmin, t0); tmax = std::min(tmax, t1); if (tmax < tmin) return false; } }
        tHit = tmin; return true;
    }
};
struct RigidBody {
    Vec3 pos, vel, angVel; float mass = 1.0f; float restitution = 0.4f; Quaternion orient = Quaternion::identity();
    void integrate(float dt) { vel.y -= 20.0f * dt; pos += vel * dt; orient = Quaternion::fromAxisAngle(angVel.length() > 1e-5f ? angVel.normalized() : Vec3(1, 0, 0), angVel.length() * dt) * orient; }
    void bounceGround(float dt, float radius) {
        if (pos.y < radius) { pos.y = radius; if (vel.y < 0) vel.y = -vel.y * restitution; vel.x *= 0.75f; vel.z *= 0.75f; angVel *= 0.6f; }
    }
};

// ============================== GLOBALS / INPUT ==============================
static HWND g_hwnd = nullptr; static HDC g_hdc = nullptr; static HGLRC g_hglrc = nullptr;
static int g_clientW = 1024, g_clientH = 640;
static bool g_keys[256] = {}; static bool g_pressed[256] = {};
static bool g_smoke = false;
static std::mt19937 g_rng(1337);
static float g_timeGlobal = 0.0f;
static int g_statDecals = 0, g_statBrokenJoints = 0, g_statBlood = 0, g_statOllies = 0, g_statGrinds = 0, g_statBails = 0;
inline float randFloat(float a, float b) { return std::uniform_real_distribution<float>(a, b)(g_rng); }
inline int randInt(int a, int b) { return std::uniform_int_distribution<int>(a, b)(g_rng); }
inline bool pressedKey(int c) { return c >= 0 && c < 256 && g_pressed[c]; }
inline bool keyDown(int c) { return c >= 0 && c < 256 && g_keys[c]; }

// ============================== AUDIO (procedural PCM / waveOut) ==============================
enum SoundId { SND_POP = 0, SND_GRIND, SND_SNAP, SND_SPLAT, SND_HORN, SND_THUD, SND_ROLL, SND_LAND, SND_CRASH, SND_SQUAWK, SND_COUNT };
struct SoundData { std::vector<short> data; };
static SoundData g_sounds[SND_COUNT];
static HWAVEOUT g_hWaveOut = nullptr; static bool g_audioEnabled = false;
struct PendingSound { WAVEHDR hdr; short* data = nullptr; };
static std::vector<PendingSound> g_pendingSounds;
static std::vector<short> makeNoiseBuffer(float dur, float decay, float lowpass) {
    int n = (int)(22050 * dur); std::vector<short> out(n); std::mt19937 r(99); float lp = 0;
    for (int i = 0; i < n; ++i) { float env = std::exp(-decay * (float)i / n); float white = (float)r() / (float)r.max() * 2.0f - 1.0f; lp = lp * lowpass + white * (1.0f - lowpass); out[i] = (short)clampf(lp * env * 14000.0f, -32767, 32767); }
    return out;
}
static std::vector<short> makeToneBuffer(float freq, float dur, float decay, bool square) {
    int n = (int)(22050 * dur); std::vector<short> out(n);
    for (int i = 0; i < n; ++i) { float ph = 2.0f * PI_F * freq * (float)i / 22050.0f; float s = square ? (std::sin(ph) >= 0 ? 1.0f : -1.0f) * 0.6f : std::sin(ph); out[i] = (short)(s * std::exp(-decay * (float)i / n) * 12000.0f); }
    return out;
}
static std::vector<short> makeSweepBuffer(float f0, float f1, float dur) {
    int n = (int)(22050 * dur); std::vector<short> out(n); float phase = 0;
    for (int i = 0; i < n; ++i) { float f = lerp(f0, f1, (float)i / n); phase += 2.0f * PI_F * f / 22050.0f; out[i] = (short)(std::sin(phase) * 11000.0f); }
    return out;
}
static std::vector<short> mixSounds(const std::vector<short>& a, const std::vector<short>& b) {
    size_t n = std::max(a.size(), b.size()); std::vector<short> out(n, 0);
    for (size_t i = 0; i < n; ++i) { int v = (i < a.size() ? a[i] : 0) + (i < b.size() ? b[i] : 0); out[i] = (short)clampf((float)v * 0.6f, -32767, 32767); } return out;
}
static void initAudio() {
    g_sounds[SND_POP] = { makeNoiseBuffer(0.09f, 6.0f, 0.35f) };
    g_sounds[SND_GRIND] = { makeNoiseBuffer(0.35f, 1.2f, 0.08f) };
    g_sounds[SND_SNAP] = { mixSounds(makeNoiseBuffer(0.13f, 7.0f, 0.25f), makeSweepBuffer(900, 180, 0.12f)) };
    g_sounds[SND_SPLAT] = { makeNoiseBuffer(0.28f, 4.0f, 0.75f) };
    g_sounds[SND_HORN] = { mixSounds(makeToneBuffer(370, 0.45f, 0.3f, true), makeToneBuffer(440, 0.45f, 0.3f, true)) };
    g_sounds[SND_THUD] = { makeToneBuffer(55, 0.28f, 5.0f, false) };
    g_sounds[SND_ROLL] = { makeNoiseBuffer(0.18f, 2.0f, 0.8f) };
    g_sounds[SND_LAND] = { mixSounds(makeToneBuffer(70, 0.18f, 6.0f, false), makeNoiseBuffer(0.12f, 5.0f, 0.5f)) };
    g_sounds[SND_CRASH] = { mixSounds(makeNoiseBuffer(0.55f, 3.0f, 0.3f), makeToneBuffer(90, 0.4f, 4.0f, false)) };
    g_sounds[SND_SQUAWK] = { makeSweepBuffer(1400, 650, 0.22f) };
    WAVEFORMATEX fmt{}; fmt.wFormatTag = WAVE_FORMAT_PCM; fmt.nChannels = 1; fmt.nSamplesPerSec = 22050;
    fmt.nAvgBytesPerSec = 22050 * 2; fmt.nBlockAlign = 2; fmt.wBitsPerSample = 16; fmt.cbSize = 0;
    MMRESULT res = waveOutOpen(&g_hWaveOut, WAVE_MAPPER, &fmt, 0, 0, CALLBACK_NULL);
    g_audioEnabled = (res == MMSYSERR_NOERROR && g_hWaveOut != nullptr);
}
static void processAudioQueue() {
    if (!g_audioEnabled) return;
    for (size_t i = 0; i < g_pendingSounds.size();) {
        if (g_pendingSounds[i].hdr.dwFlags & WHDR_DONE) { waveOutUnprepareHeader(g_hWaveOut, &g_pendingSounds[i].hdr, sizeof(WAVEHDR)); delete[] g_pendingSounds[i].data; g_pendingSounds.erase(g_pendingSounds.begin() + (long)i); }
        else ++i;
    }
}
static void playSound(int id, float volume = 1.0f) {
    if (!g_audioEnabled || id < 0 || id >= SND_COUNT || g_sounds[id].data.empty()) return;
    if (g_pendingSounds.size() > 32) return;
    const auto& src = g_sounds[id].data; short* buf = new short[src.size()];
    for (size_t i = 0; i < src.size(); ++i) buf[i] = (short)(src[i] * clampf(volume, 0.0f, 1.0f));
    PendingSound ps; ps.data = buf; std::memset(&ps.hdr, 0, sizeof(ps.hdr));
    ps.hdr.lpData = (LPSTR)buf; ps.hdr.dwBufferLength = (DWORD)(src.size() * sizeof(short)); ps.hdr.dwFlags = 0; ps.hdr.dwLoops = 0;
    if (waveOutPrepareHeader(g_hWaveOut, &ps.hdr, sizeof(WAVEHDR)) == MMSYSERR_NOERROR) { waveOutWrite(g_hWaveOut, &ps.hdr, sizeof(WAVEHDR)); g_pendingSounds.push_back(ps); }
    else delete[] buf;
}
static void shutdownAudio() { for (auto& p : g_pendingSounds) { if (p.data) delete[] p.data; } g_pendingSounds.clear(); if (g_hWaveOut) { waveOutClose(g_hWaveOut); g_hWaveOut = nullptr; } g_audioEnabled = false; }

// ============================== FONT (built-in 5x7 bitmap) ==============================
static std::array<std::string, 7> glyphFor(char c) {
    std::array<std::string, 7> blank = {"00000","00000","00000","00000","00000","00000","00000"};
    if (c >= 'a' && c <= 'z') c = (char)(c - 'a' + 'A');
    switch (c) {
        case 'A': return {"01110","10001","10001","11111","10001","10001","10001"};
        case 'B': return {"11110","10001","10001","11110","10001","10001","11110"};
        case 'C': return {"01110","10001","10000","10000","10000","10001","01110"};
        case 'D': return {"11110","10001","10001","10001","10001","10001","11110"};
        case 'E': return {"11111","10000","10000","11110","10000","10000","11111"};
        case 'F': return {"11111","10000","10000","11110","10000","10000","10000"};
        case 'G': return {"01110","10001","10000","10111","10001","10001","01111"};
        case 'H': return {"10001","10001","10001","11111","10001","10001","10001"};
        case 'I': return {"01110","00100","00100","00100","00100","00100","01110"};
        case 'J': return {"00111","00010","00010","00010","00010","10010","01100"};
        case 'K': return {"10001","10010","10100","11000","10100","10010","10001"};
        case 'L': return {"10000","10000","10000","10000","10000","10000","11111"};
        case 'M': return {"10001","11011","10101","10101","10001","10001","10001"};
        case 'N': return {"10001","11001","10101","10011","10001","10001","10001"};
        case 'O': return {"01110","10001","10001","10001","10001","10001","01110"};
        case 'P': return {"11110","10001","10001","11110","10000","10000","10000"};
        case 'Q': return {"01110","10001","10001","10001","10101","10010","01101"};
        case 'R': return {"11110","10001","10001","11110","10100","10010","10001"};
        case 'S': return {"01111","10000","10000","01110","00001","00001","11110"};
        case 'T': return {"11111","00100","00100","00100","00100","00100","00100"};
        case 'U': return {"10001","10001","10001","10001","10001","10001","01110"};
        case 'V': return {"10001","10001","10001","10001","10001","01010","00100"};
        case 'W': return {"10001","10001","10001","10101","10101","10101","01010"};
        case 'X': return {"10001","01010","00100","00100","00100","01010","10001"};
        case 'Y': return {"10001","10001","01010","00100","00100","00100","00100"};
        case 'Z': return {"11111","00001","00010","00100","01000","10000","11111"};
        case '0': return {"01110","10001","10011","10101","11001","10001","01110"};
        case '1': return {"00100","01100","00100","00100","00100","00100","01110"};
        case '2': return {"01110","10001","00001","00110","01000","10000","11111"};
        case '3': return {"11111","00010","00100","00010","00001","10001","01110"};
        case '4': return {"00010","00110","01010","10010","11111","00010","00010"};
        case '5': return {"11111","10000","11110","00001","00001","10001","01110"};
        case '6': return {"01110","10000","10000","11110","10001","10001","01110"};
        case '7': return {"11111","00001","00010","00100","01000","01000","01000"};
        case '8': return {"01110","10001","10001","01110","10001","10001","01110"};
        case '9': return {"01110","10001","10001","01111","00001","00001","01110"};
        case '.': return {"00000","00000","00000","00000","00000","01100","01100"};
        case ',': return {"00000","00000","00000","00000","01100","00100","01000"};
        case '!': return {"00100","00100","00100","00100","00100","00000","00100"};
        case '?': return {"01110","10001","00001","00110","00100","00000","00100"};
        case ':': return {"00000","01100","01100","00000","01100","01100","00000"};
        case ';': return {"00000","01100","01100","00000","01100","00100","01000"};
        case '-': return {"00000","00000","00000","01110","00000","00000","00000"};
        case '+': return {"00000","00100","00100","01110","00100","00100","00000"};
        case '/': return {"00001","00010","00010","00100","01000","01000","10000"};
        case '(': return {"00010","00100","01000","01000","01000","00100","00010"};
        case ')': return {"01000","00100","00010","00010","00010","00100","01000"};
        case '*': return {"00000","10101","01110","11111","01110","10101","00000"};
        case '%': return {"11001","11010","00010","00100","01000","01011","10011"};
        case '\'': return {"00100","00100","01000","00000","00000","00000","00000"};
        case '"': return {"01010","01010","01010","00000","00000","00000","00000"};
        case '=': return {"00000","00000","11111","00000","11111","00000","00000"};
        case '<': return {"00010","00100","01000","10000","01000","00100","00010"};
        case '>': return {"01000","00100","00010","00001","00010","00100","01000"};
        case '_': return {"00000","00000","00000","00000","00000","00000","11111"};
        case '#': return {"01010","01010","11111","01010","11111","01010","01010"};
        case '@': return {"01110","10001","10111","10101","10110","10000","01110"};
        case '&': return {"01100","10010","10100","01000","10101","10010","01101"};
        case '$': return {"00100","01111","10100","01110","00101","11110","00100"};
        case ' ': return blank;
        default: return blank;
    }
}
static void drawText(float x, float y, float scale, const char* text, float r, float g, float b) {
    if (!text) return;
    glColor3f(r, g, b);
    glBegin(GL_QUADS);
    float cx = x;
    for (const char* p = text; *p; ++p) {
        auto gl = glyphFor(*p);
        for (int row = 0; row < 7; ++row) for (int col = 0; col < 5; ++col) if (gl[row][col] == '1') {
            float px = cx + col * scale, py = y + row * scale;
            glVertex2f(px, py); glVertex2f(px + scale, py); glVertex2f(px + scale, py + scale); glVertex2f(px, py + scale);
        }
        cx += 6.0f * scale;
    }
    glEnd();
}
static void drawTextStr(float x, float y, float scale, const std::string& s, float r, float g, float b) { drawText(x, y, scale, s.c_str(), r, g, b); }

// ============================== PROCEDURAL TEXTURES ==============================
enum TexType { TEX_ASPHALT = 0, TEX_CONCRETE, TEX_BRICK, TEX_METAL, TEX_BLOOD, TEX_GRASS, TEX_WOOD, TEX_WATER, TEX_SIGN, TEX_COUNT };
static GLuint g_tex[TEX_COUNT] = {};
static GLuint createProceduralTexture(int type) {
    const int W = 128, H = 128;
    std::vector<unsigned char> px((size_t)W * H * 4, 0);
    std::mt19937 rng((unsigned)(1234 + type * 77));
    auto noise = [&]() { return (float)rng() / (float)rng.max(); };
    for (int y = 0; y < H; ++y) for (int x = 0; x < W; ++x) {
        unsigned char r = 0, g = 0, b = 0, a = 255;
        float n = noise();
        switch (type) {
            case TEX_ASPHALT: r = (unsigned char)(42 + n * 22); g = (unsigned char)(42 + n * 20); b = (unsigned char)(48 + n * 22); if ((x * 7 + y * 13) % 97 == 0) { r = 18; g = 18; b = 18; } break;
            case TEX_CONCRETE: r = (unsigned char)(128 + n * 36); g = (unsigned char)(128 + n * 34); b = (unsigned char)(122 + n * 30); if (y % 32 == 0) { r = 90; g = 90; b = 88; } break;
            case TEX_BRICK: { if (y % 16 < 2) { r = 170; g = 165; b = 155; } else { int off = ((y / 16) % 2) * 16; bool joint = ((x + off) % 32 < 2); if (joint) { r = 170; g = 165; b = 155; } else { r = (unsigned char)(150 + n * 50); g = (unsigned char)(55 + n * 25); b = (unsigned char)(45 + n * 20); } } break; }
            case TEX_METAL: r = (unsigned char)(110 + (x % 8 == 0 ? 40 : n * 30)); g = (unsigned char)(115 + n * 30); b = (unsigned char)(125 + n * 30); break;
            case TEX_BLOOD: { float dx = (x - 64) / 64.0f, dy = (y - 64) / 64.0f; float d = std::sqrt(dx * dx + dy * dy); if (d < 0.62f + n * 0.08f) { r = (unsigned char)(150 + n * 60); g = (unsigned char)(8 + n * 12); b = (unsigned char)(8 + n * 10); a = 235; } else if (n > 0.965f && d < 0.95f) { r = 165; g = 10; b = 10; a = 210; } else a = 0; break; }
            case TEX_GRASS: r = (unsigned char)(45 + n * 30); g = (unsigned char)(105 + n * 45); b = (unsigned char)(40 + n * 25); break;
            case TEX_WOOD: r = (unsigned char)(125 + n * 35 + (y % 24 == 0 ? -50 : 0)); g = (unsigned char)(85 + n * 25); b = (unsigned char)(45 + n * 18); break;
            case TEX_WATER: r = (unsigned char)(25 + n * 20); g = (unsigned char)(90 + n * 40); b = (unsigned char)(140 + n * 50); if ((x + y) % 17 == 0) { r = 200; g = 230; b = 255; } break;
            case TEX_SIGN: if (y < 28) { r = 230; g = 180; b = 30; } else { r = (unsigned char)(35 + n * 20); g = (unsigned char)(35 + n * 20); b = (unsigned char)(40 + n * 20); } break;
            default: r = 128; g = 128; b = 128; break;
        }
        size_t idx = ((size_t)y * W + x) * 4; px[idx] = r; px[idx + 1] = g; px[idx + 2] = b; px[idx + 3] = a;
    }
    GLuint id = 0; glGenTextures(1, &id); glBindTexture(GL_TEXTURE_2D, id);
    glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA, W, H, 0, GL_RGBA, GL_UNSIGNED_BYTE, px.data());
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_REPEAT); glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_REPEAT);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR); glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
    glTexEnvf(GL_TEXTURE_ENV, GL_TEXTURE_ENV_MODE, GL_MODULATE);
    return id;
}
static void initTextures() { for (int i = 0; i < TEX_COUNT; ++i) g_tex[i] = createProceduralTexture(i); }

// ============================== WORLD DATA ==============================
struct Rail { Vec3 a, b; };
struct StaticBox { Vec3 mn, mx; float r, g, b; int tex; };
static std::vector<Rail> g_rails;
static std::vector<StaticBox> g_boxes;
struct Car { Vec3 pos; float dir; float speed; int type; float r, g, b; bool active; }; // type 0 taxi,1 truck
static std::vector<Car> g_cars;
struct Pedestrian { Vec3 pos; float heading; float speed; float phase; float axis; float lo, hi; float r, g, b; bool active; bool ragdollReady; };
static std::vector<Pedestrian> g_peds;
struct Pigeon { Vec3 pos; Vec3 vel; bool flying; float flap; float phase; bool alive; };
static std::vector<Pigeon> g_pigeons;
static std::vector<Vec3> g_manholes = { {0, 0, 5}, {-8, 0, 8}, {15, 0, 5}, {-20, 0, 18} };
static const Vec3 HYDRANT_POS{8, 0, -5};
static const Vec3 FOUNTAIN_POS{12, 0, -18};
static const Vec3 SPAWN_POS{0, 0.12f, 0};

static float groundHeightAt(float x, float z, Vec3& normal, int& type) {
    normal = {0, 1, 0}; type = 0; float h = 0;
    // Quarter pipe 1 (west): x -35..-21, bottom z=-4, top z=-16, height 4
    if (x >= -35 && x <= -21 && z >= -20 && z <= -4) {
        if (z < -16) { h = 4; type = 1; }
        else { float d = clampf((-4 - z) / 12.0f, 0, 1); if (d < 1) { h = 4.0f * (1.0f - std::sqrt(std::max(0.001f, 1.0f - d * d))); float denom = std::sqrt(std::max(0.001f, 1.0f - d * d)); float dhdd = clampf(4.0f * d / denom, 0, 9); float dhdz = dhdd * (-1.0f / 12.0f); normal = Vec3(0, 1, -dhdz).normalized(); } else h = 4; type = 1; }
    }
    // Quarter pipe 2 (east): x 21..35, bottom z=16, top z=4
    if (x >= 21 && x <= 35 && z >= 4 && z <= 20) {
        float hh = 0; bool in = false;
        if (z > 16) { hh = 4; in = true; } else { float d = clampf((16 - z) / 12.0f, 0, 1); if (d < 1) { hh = 4.0f * (1.0f - std::sqrt(std::max(0.001f, 1.0f - d * d))); float denom = std::sqrt(std::max(0.001f, 1.0f - d * d)); float dhdd = clampf(4.0f * d / denom, 0, 9); float dhdz = dhdd * (-1.0f / 12.0f); normal = Vec3(0, 1, -dhdz).normalized(); } else hh = 4; in = true; }
        if (in && hh > h) { h = hh; type = 1; }
    }
    // Bank 1: x 10..20, z -30..-22, rises with +x
    if (x >= 10 && x <= 20 && z >= -30 && z <= -22) { float hh = (x - 10) / 10.0f * 2.5f; if (hh > h) { h = hh; type = 2; normal = Vec3(-0.25f, 1, 0).normalized(); } }
    // Bank 2: x -20..-10, z 15..25, rises with -z
    if (x >= -20 && x <= -10 && z >= 15 && z <= 25) { float hh = (25 - z) / 10.0f * 2.0f; if (hh > h) { h = hh; type = 2; normal = Vec3(0, 1, 0.2f).normalized(); } }
    // Stairs: x -19..-11, z -29..-22, 6 steps
    if (x >= -19 && x <= -11 && z >= -29 && z <= -22) { int idx = std::clamp((int)((-22 - z) / 1.2f), 0, 5); float hh = (idx + 1) * 0.5f; if (hh > h) { h = hh; type = 3; normal = {0, 1, 0}; } }
    return h;
}
static void buildWorld() {
    g_rails.clear(); g_boxes.clear(); g_cars.clear(); g_peds.clear(); g_pigeons.clear();
    g_rails.push_back({{2, 1.0f, -8}, {12, 1.0f, -8}});          // flat grind rail
    g_rails.push_back({{-20, 1.0f, 5}, {-10, 1.0f, 5}});          // west rail
    g_rails.push_back({{-15, 1.1f, -22}, {-9, 1.1f, -22}});       // stair handrail
    g_rails.push_back({{18, 1.0f, -14}, {26, 1.0f, -14}});        // east rail
    auto addBox = [](Vec3 mn, Vec3 mx, float r, float g, float b, int tex) { g_boxes.push_back({mn, mx, r, g, b, tex}); };
    addBox({-14, 0, 7}, {-8, 1.0f, 8.2f}, 0.75f, 0.75f, 0.72f, TEX_CONCRETE);   // ledge
    addBox({8, 0, 17}, {14, 1.0f, 18.2f}, 0.75f, 0.75f, 0.72f, TEX_CONCRETE);    // ledge
    addBox({-6, 0, 11}, {-3.5f, 0.9f, 12.2f}, 0.45f, 0.3f, 0.18f, TEX_WOOD);   // bench
    addBox({17, 0, 7}, {19.5f, 0.9f, 8.2f}, 0.45f, 0.3f, 0.18f, TEX_WOOD);     // bench
    addBox({9, 0, -21}, {15, 1.0f, -15}, 0.7f, 0.7f, 0.68f, TEX_CONCRETE);       // fountain
    for (int i = 0; i < 5; ++i) { float x = -20 + i * 9.0f; addBox({x, 0, -38}, {x + 7, 8, -34}, 0.6f, 0.35f, 0.3f, TEX_BRICK); }
    addBox({3, 0, -34}, {7, 2.2f, -31}, 0.15f, 0.15f, 0.16f, TEX_METAL);        // subway entrance
    addBox({20, 0, -10}, {23, 3, -7}, 0.3f, 0.55f, 0.3f, TEX_BRICK);            // kiosk
    addBox({-38, 0, 12}, {-34, 3.5f, 18}, 0.5f, 0.4f, 0.25f, TEX_WOOD);         // court shelter
    g_cars.push_back({{-30, 0, 28}, 1, 11.0f, 0, 0.95f, 0.8f, 0.05f, true});
    g_cars.push_back({{10, 0, 28}, 1, 9.0f, 0, 0.95f, 0.8f, 0.05f, true});
    g_cars.push_back({{20, 0, 32}, -1, 13.0f, 1, 0.8f, 0.8f, 0.8f, true});
    g_cars.push_back({{-15, 0, 32}, -1, 10.0f, 1, 0.25f, 0.4f, 0.6f, true});
    const float pedCols[][3] = {{0.8f,0.2f,0.2f},{0.2f,0.4f,0.8f},{0.9f,0.7f,0.2f},{0.3f,0.6f,0.3f},{0.6f,0.2f,0.6f},{0.85f,0.85f,0.85f}};
    for (int i = 0; i < 6; ++i) {
        Pedestrian p; p.pos = { -20 + i * 7.0f, 0, (i % 2 == 0 ? 12.0f : 20.0f) }; p.heading = 0; p.speed = 1.2f + (i % 3) * 0.3f;
        p.phase = i * 1.3f; p.axis = 0; p.lo = -24; p.hi = 24; p.r = pedCols[i][0]; p.g = pedCols[i][1]; p.b = pedCols[i][2]; p.active = true; p.ragdollReady = true;
        g_peds.push_back(p);
    }
    for (int i = 0; i < 12; ++i) { Pigeon pg; pg.pos = { randFloat(-25, 25), 0.15f, randFloat(-15, 15) }; pg.vel = {0, 0, 0}; pg.flying = false; pg.flap = randFloat(0, 6); pg.phase = randFloat(0, 6); pg.alive = true; g_pigeons.push_back(pg); }
}

// ============================== BLOOD / PARTICLES / DECALS ==============================
enum ParticleType { P_BLOOD, P_SPRAY, P_GIB, P_FEATHER, P_SPARK, P_STEAM, P_WATER, P_DUST };
struct Particle { Vec3 pos, vel; float life = 0, maxLife = 1, size = 0.15f; int type = P_BLOOD; float rot = 0, rotVel = 0; float r = 0.7f, g = 0.05f, b = 0.05f; };
static std::vector<Particle> g_particles;
struct Decal { Vec3 pos; Vec3 normal; float size = 0.4f; float rot = 0; float alpha = 0.9f; int type = 0; }; // 0 splat,1 pool,2 wheel track
static std::vector<Decal> g_decals;
static void stampBloodDecal(const Vec3& pos, const Vec3& normal, float size, int type = 0) {
    if (g_decals.size() >= 2500) g_decals.erase(g_decals.begin());
    Decal d; d.pos = pos + normal * 0.02f; d.normal = normal.normalized(); d.size = size; d.rot = randFloat(0, PI_F * 2); d.alpha = type == 1 ? 0.95f : 0.85f; d.type = type;
    g_decals.push_back(d); ++g_statDecals;
}
static void spawnParticle(const Vec3& pos, const Vec3& vel, float life, float size, int type, float r, float g, float b) {
    if (g_particles.size() >= 2500) g_particles.erase(g_particles.begin());
    Particle p; p.pos = pos; p.vel = vel; p.life = life; p.maxLife = life; p.size = size; p.type = type; p.r = r; p.g = g; p.b = b; p.rot = randFloat(0, 6); p.rotVel = randFloat(-8, 8);
    g_particles.push_back(p);
    if (type == P_BLOOD || type == P_SPRAY || type == P_GIB) ++g_statBlood;
}
static void spawnBloodBurst(const Vec3& pos, const Vec3& baseVel, int count, float intensity) {
    for (int i = 0; i < count; ++i) {
        Vec3 v = baseVel * 0.35f + Vec3(randFloat(-1, 1), randFloat(0.2f, 1.2f), randFloat(-1, 1)) * intensity * 0.55f;
        spawnParticle(pos, v, randFloat(0.6f, 1.6f), randFloat(0.08f, 0.22f), P_BLOOD, 0.75f, 0.04f, 0.04f);
    }
    for (int i = 0; i < count / 2; ++i) {
        Vec3 v = Vec3(randFloat(-1, 1), randFloat(0.5f, 1.5f), randFloat(-1, 1)).normalized() * (intensity * 0.9f);
        spawnParticle(pos, v, randFloat(0.25f, 0.6f), randFloat(0.05f, 0.12f), P_SPRAY, 0.85f, 0.08f, 0.08f);
    }
    playSound(SND_SPLAT, 0.9f);
}
static void spawnGib(const Vec3& pos, const Vec3& vel) {
    for (int i = 0; i < 6; ++i) spawnParticle(pos, vel * 0.4f + Vec3(randFloat(-3, 3), randFloat(1, 5), randFloat(-3, 3)), randFloat(1.2f, 2.2f), randFloat(0.12f, 0.22f), P_GIB, 0.65f, 0.1f, 0.08f);
    stampBloodDecal(pos, {0, 1, 0}, randFloat(0.6f, 1.1f), 0);
}
static void spawnSparks(const Vec3& pos, int count) {
    for (int i = 0; i < count; ++i) spawnParticle(pos, Vec3(randFloat(-4, 4), randFloat(1, 5), randFloat(-4, 4)), randFloat(0.2f, 0.5f), 0.06f, P_SPARK, 1.0f, 0.75f, 0.2f);
}
static void spawnFeathers(const Vec3& pos) {
    for (int i = 0; i < 14; ++i) spawnParticle(pos, Vec3(randFloat(-3, 3), randFloat(1, 4), randFloat(-3, 3)), randFloat(1.5f, 3.0f), 0.1f, P_FEATHER, 0.9f, 0.9f, 0.9f);
}

// ============================== RAGDOLL ==============================
struct RagdollParticle { Vec3 pos, prev; float radius = 0.18f; };
struct RagdollConstraint { int a = 0, b = 0; float rest = 0; float breakStretch = 1.45f; bool broken = false; const char* name = ""; };
struct Ragdoll {
    bool active = false; float timer = 0; bool isNPC = false; int owner = -1;
    std::vector<RagdollParticle> parts;
    std::vector<RagdollConstraint> cons;
};
static void addDamageLog(std::vector<std::string>& log, const std::string& s) { log.push_back(s); if (log.size() > 8) log.erase(log.begin()); }
static Ragdoll makeRagdoll(const Vec3& origin, float heading, const Vec3& vel, bool isNPC, int owner) {
    Ragdoll r; r.active = true; r.isNPC = isNPC; r.owner = owner;
    Vec3 fwd = forwardFromHeading(heading), right = rightFromHeading(heading);
    auto off = [&](float rx, float up, float fz) { return origin + right * rx + Vec3(0, up, 0) + fwd * fz; };
    // indices: 0 pelvis 1 torso 2 head 3 shoulderL 4 elbowL 5 handL 6 shoulderR 7 elbowR 8 handR 9 hipL 10 kneeL 11 footL 12 hipR 13 kneeR 14 footR
    std::vector<Vec3> p = {
        off(0, 1.0f, 0), off(0, 1.55f, 0), off(0, 2.05f, 0),
        off(0.45f, 1.5f, 0), off(0.55f, 1.05f, 0), off(0.6f, 0.65f, 0),
        off(-0.45f, 1.5f, 0), off(-0.55f, 1.05f, 0), off(-0.6f, 0.65f, 0),
        off(0.2f, 0.95f, 0), off(0.22f, 0.5f, 0), off(0.25f, 0.1f, 0),
        off(-0.2f, 0.95f, 0), off(-0.22f, 0.5f, 0), off(-0.25f, 0.1f, 0)
    };
    for (auto& q : p) { RagdollParticle rp; rp.pos = q; rp.prev = q - vel * (1.0f / 120.0f); rp.radius = 0.18f; r.parts.push_back(rp); }
    auto add = [&](int a, int b, float bs, const char* n) { RagdollConstraint c; c.a = a; c.b = b; c.rest = (p[a] - p[b]).length(); c.breakStretch = bs; c.name = n; r.cons.push_back(c); };
    add(0, 1, 1.35f, "SPINE"); add(1, 2, 1.3f, "NECK"); add(1, 3, 1.4f, "L SHOULDER"); add(3, 4, 1.5f, "L ELBOW"); add(4, 5, 1.5f, "L WRIST");
    add(1, 6, 1.4f, "R SHOULDER"); add(6, 7, 1.5f, "R ELBOW"); add(7, 8, 1.5f, "R WRIST");
    add(0, 9, 1.4f, "L HIP"); add(9, 10, 1.45f, "L KNEE"); add(10, 11, 1.45f, "L ANKLE");
    add(0, 12, 1.4f, "R HIP"); add(12, 13, 1.45f, "R KNEE"); add(13, 14, 1.45f, "R ANKLE");
    // joint-angle-limit / structural constraints (keep torso & limbs coherent)
    add(1, 9, 1.6f, "TORSO-HIP"); add(1, 12, 1.6f, "TORSO-HIP"); add(3, 6, 1.6f, "SHOULDER BAR");
    add(2, 3, 1.5f, "HEAD-SHOULDER"); add(2, 6, 1.5f, "HEAD-SHOULDER"); add(9, 12, 1.6f, "HIP BAR");
    add(0, 3, 1.7f, "BODY"); add(0, 6, 1.7f, "BODY"); add(10, 13, 1.7f, "KNEE BAR");
    return r;
}
static int countBroken(const Ragdoll& r) { int n = 0; for (auto& c : r.cons) if (c.broken) ++n; return n; }
static void breakConstraint(Ragdoll& r, int idx, std::vector<std::string>* damageLog, int* bonesBroken, float* health) {
    if (idx < 0 || idx >= (int)r.cons.size() || r.cons[idx].broken) return;
    r.cons[idx].broken = true; ++g_statBrokenJoints;
    Vec3 mid = (r.parts[r.cons[idx].a].pos + r.parts[r.cons[idx].b].pos) * 0.5f;
    spawnBloodBurst(mid, Vec3(randFloat(-1, 1), 2, randFloat(-1, 1)), 18, 5.0f);
    spawnGib(mid, Vec3(0, 3, 0));
    playSound(SND_SNAP, 1.0f);
    if (damageLog) addDamageLog(*damageLog, std::string("FRACTURED ") + r.cons[idx].name + " - LIMB SEVERED");
    if (bonesBroken) ++*bonesBroken;
    if (health) *health = std::max(0.0f, *health - 12.0f);
}
static void updateRagdoll(Ragdoll& r, float dt, std::vector<std::string>* damageLog, int* bonesBroken, float* health) {
    if (!r.active) return;
    r.timer += dt;
    const float g = -20.0f * dt * dt;
    for (auto& p : r.parts) {
        Vec3 vel = (p.pos - p.prev) * 0.985f;
        p.prev = p.pos;
        p.pos += vel; p.pos.y += g;
        Vec3 n; int t; float gh = groundHeightAt(p.pos.x, p.pos.z, n, t);
        if (p.pos.y < gh + p.radius) { p.pos.y = gh + p.radius; p.prev.x = p.pos.x - (p.pos.x - p.prev.x) * 0.4f; p.prev.z = p.pos.z - (p.pos.z - p.prev.z) * 0.4f; p.prev.y = p.pos.y; }
    }
    for (int iter = 0; iter < 20; ++iter) {
        for (auto& c : r.cons) {
            if (c.broken) continue;
            Vec3& a = r.parts[c.a].pos; Vec3& b = r.parts[c.b].pos;
            Vec3 delta = b - a; float dist = delta.length(); if (dist < 1e-6f) continue;
            float stretch = dist / c.rest;
            if (stretch > c.breakStretch && iter == 0) { breakConstraint(r, &c - &r.cons[0], damageLog, bonesBroken, health); continue; }
            float diff = (dist - c.rest) / dist * 0.5f;
            a += delta * diff; b -= delta * diff;
        }
    }
}

// ============================== SKATER / BOARD STATE ==============================
enum TrickType { TRICK_NONE = 0, TRICK_KICKFLIP, TRICK_HEELFLIP, TRICK_SHOVEIT, TRICK_FLIP360, TRICK_GRAB, TRICK_MANUAL };
struct Board {
    Vec3 pos = SPAWN_POS; Vec3 vel{0, 0, 0};
    float heading = 0, lean = 0, pitch = 0, roll = 0, flipAngle = 0;
    bool grounded = true, airborne = false, grinding = false, manual = false;
    bool ollieHeld = false, ollieActive = false; float ollieHoldTime = 0;
    Vec3 groundNormal{0, 1, 0}; int railIndex = -1; float grindT = 0; float grindSpeed = 0; float grindBalance = 0; float grindTimer = 0;
    int trick = TRICK_NONE; float trickTimer = 0, trickDuration = 0.5f;
    Quaternion orient = Quaternion::identity();
    bool ejected = false; Vec3 freePos = SPAWN_POS; Vec3 freeVel{0, 0, 0}; Vec3 freeAngVel{0, 0, 0}; float freePitch = 0, freeRoll = 0, ejectedTimer = 0;
    float manualTimer = 0; float speed = 0;
};
struct FeedItem { std::string text; float life = 0; };
struct Game {
    Board board;
    bool ragdollActive = false; Ragdoll skaterRagdoll;
    std::vector<Ragdoll> npcRagdolls;
    float score = 0, combo = 0, comboTimer = 0;
    std::vector<FeedItem> feed;
    std::vector<std::string> damageLog;
    int bonesBroken = 0; float health = 100; float trauma = 0;
    float time = 0, fps = 60; int frames = 0; float fpsTimer = 0;
    bool hudEnabled = true; int cameraMode = 0;
    bool replayActive = false; float replayTimer = 0;
    float wheelTrackTimer = 0, rollingTimer = 0, steamTimer = 0, hydrantTimer = 0, fountainTimer = 0;
    bool paused = false; int tricksLanded = 0;
};
static Game G;
static void addFeed(const std::string& s) { G.feed.push_back({s, 4.0f}); if (G.feed.size() > 6) G.feed.erase(G.feed.begin()); }
static const char* trickName(int t) {
    switch (t) { case TRICK_KICKFLIP: return "KICKFLIP"; case TRICK_HEELFLIP: return "HEELFLIP"; case TRICK_SHOVEIT: return "SHOVE-IT"; case TRICK_FLIP360: return "360 FLIP"; case TRICK_GRAB: return "GRAB"; case TRICK_MANUAL: return "MANUAL"; default: return "TRICK"; }
}
static void startTrick(int t) {
    if (!G.board.airborne || G.board.trick != TRICK_NONE) return;
    G.board.trick = t; G.board.trickTimer = 0; G.board.trickDuration = (t == TRICK_GRAB) ? 0.45f : 0.55f; G.board.flipAngle = 0;
}
static void bail(const char* reason, float impulse);
static void resetBoardOnly() {
    G.board = Board(); G.board.pos = SPAWN_POS; G.board.freePos = SPAWN_POS;
    G.ragdollActive = false; G.skaterRagdoll = Ragdoll();
    G.bonesBroken = 0; G.health = 100; G.trauma = 0; G.damageLog.clear(); G.combo = 0;
}
static void resetGame(bool keepDecals) {
    resetBoardOnly(); buildWorld(); G.score = 0; G.combo = 0; G.feed.clear(); G.npcRagdolls.clear(); G.tricksLanded = 0;
    G.hudEnabled = true; G.cameraMode = 0; G.replayActive = false; G.time = 0;
    if (!keepDecals) { g_decals.clear(); g_particles.clear(); }
}

// ============================== BAIL / RAGDOLL LAUNCH ==============================
static void bail(const char* reason, float impulse) {
    if (G.ragdollActive) return;
    ++g_statBails;
    G.ragdollActive = true;
    G.skaterRagdoll = makeRagdoll(G.board.pos, G.board.heading, G.board.vel + Vec3(randFloat(-1, 1), 2.5f, randFloat(-1, 1)), false, -1);
    // independent 3D rigid-body board ejection
    G.board.ejected = true; G.board.ejectedTimer = 0; G.board.freePos = G.board.pos;
    G.board.freeVel = G.board.vel + Vec3(randFloat(-2, 2), 3.5f, randFloat(-2, 2));
    G.board.freeAngVel = Vec3(randFloat(-8, 8), randFloat(-8, 8), randFloat(-8, 8));
    G.board.grinding = false; G.board.manual = false; G.board.trick = TRICK_NONE;
    if (impulse > 5.0f) spawnBloodBurst(G.board.pos, G.board.vel, (int)clampf(impulse * 4, 12, 60), impulse);
    if (impulse > 7.0f) {
        breakConstraint(G.skaterRagdoll, randInt(1, 4), &G.damageLog, &G.bonesBroken, &G.health);
        breakConstraint(G.skaterRagdoll, randInt(8, 12), &G.damageLog, &G.bonesBroken, &G.health);
    }
    if (impulse > 11.0f) breakConstraint(G.skaterRagdoll, randInt(0, 14), &G.damageLog, &G.bonesBroken, &G.health);
    G.health = std::max(0.0f, G.health - impulse * 1.6f); G.trauma = clampf(G.trauma + impulse * 0.06f, 0, 1); G.combo = 0;
    addFeed(std::string("BAIL! ") + reason); addDamageLog(G.damageLog, std::string("IMPACT: ") + reason);
    if (impulse > 8) playSound(SND_CRASH, 1.0f); else playSound(SND_THUD, 1.0f);
}

// ============================== BOARD PHYSICS ==============================
static void updateBoard(float dt) {
    Board& b = G.board;
    // ejected board: free rigid body
    if (b.ejected) {
        b.ejectedTimer += dt;
        RigidBody rb; rb.pos = b.freePos; rb.vel = b.freeVel; rb.angVel = b.freeAngVel; rb.restitution = 0.35f;
        rb.integrate(dt); rb.bounceGround(dt, 0.13f);
        b.freePos = rb.pos; b.freeVel = rb.vel; b.freeAngVel = rb.angVel;
        b.freePitch += b.freeAngVel.x * dt; b.freeRoll += b.freeAngVel.z * dt;
        if (b.ejectedTimer > 4.0f) b.ejected = false;
        return;
    }
    if (G.ragdollActive) return;
    bool wasGrounded = b.grounded; float prevVy = b.vel.y; float prevGroundH = 0; { Vec3 n; int t; prevGroundH = groundHeightAt(b.pos.x, b.pos.z, n, t); }
    bool fwdKey = keyDown('W') || keyDown(VK_UP), backKey = keyDown('S') || keyDown(VK_DOWN);
    bool leftKey = keyDown('A') || keyDown(VK_LEFT), rightKey = keyDown('D') || keyDown(VK_RIGHT);
    Vec3 fwd = forwardFromHeading(b.heading), right = rightFromHeading(b.heading);
    // grind state
    if (b.grinding && b.railIndex >= 0 && b.railIndex < (int)g_rails.size()) {
        const Rail& rail = g_rails[b.railIndex];
        Vec3 rd = (rail.b - rail.a); float railLen = rd.length(); rd = rd.normalized();
        b.grindT += b.grindSpeed * dt / railLen; b.grindTimer += dt;
        b.grindBalance += std::sin(G.time * 3.1f) * 0.35f * dt + (std::fabs(b.grindSpeed) * 0.015f) * dt;
        if (leftKey) b.grindBalance -= 1.1f * dt; if (rightKey) b.grindBalance += 1.1f * dt;
        b.pos = lerp(rail.a, rail.b, clampf(b.grindT, 0, 1)) + Vec3(0, 0.15f, 0);
        b.vel = rd * b.grindSpeed; b.speed = std::fabs(b.grindSpeed); b.grounded = true; b.airborne = false;
        if ((int)(G.time * 30) != (int)((G.time - dt) * 30)) { spawnSparks(b.pos, 3); playSound(SND_GRIND, 0.5f); }
        if (std::fabs(b.grindBalance) > 1.0f) { bail("GRIND BALANCE LOST", 8.0f); return; }
        if (b.grindT < 0 || b.grindT > 1) { b.grinding = false; b.airborne = true; b.grounded = false; b.vel = rd * b.grindSpeed + Vec3(0, 1.6f, 0); G.score += 50 + b.grindTimer * 40; addFeed("RAIL GRIND +50"); }
        else G.score += dt * 25.0f;
        return;
    }
    // steering / lean
    float leanTarget = (leftKey ? 1.0f : 0.0f) - (rightKey ? 1.0f : 0.0f);
    b.lean = lerp(b.lean, leanTarget, clampf(dt * 8, 0, 1));
    if (b.grounded) {
        float turnRate = std::fabs(b.speed) > 0.5f ? 1.9f * clampf(std::fabs(b.speed) / 7.0f, 0.25f, 1.2f) : 0.6f;
        b.heading += b.lean * turnRate * dt;
        fwd = forwardFromHeading(b.heading); right = rightFromHeading(b.heading);
        if (fwdKey) { // push / carve acceleration
            b.vel += fwd * 14.0f * dt;
            if (std::fabs(b.speed) < 2.0f) b.vel += fwd * 3.0f * dt;
        }
        if (backKey) b.vel -= fwd * 10.0f * dt;
        // rolling vs sliding friction: project, damp lateral (carve), light rolling drag
        float fComp = dot(b.vel, fwd), rComp = dot(b.vel, right);
        rComp *= (1.0f - clampf(3.2f * dt, 0, 1));
        b.vel = fwd * fComp + right * rComp + Vec3(0, b.vel.y, 0);
        b.vel.x *= (1.0f - 0.12f * dt); b.vel.z *= (1.0f - 0.12f * dt);
    } else {
        if (leftKey) b.heading += 2.2f * dt; if (rightKey) b.heading -= 2.2f * dt; // midair yaw spin
        if (pressedKey('Q')) b.pitch -= 0.5f; if (pressedKey('E')) b.pitch += 0.5f;
        if (keyDown('Q')) b.pitch -= 1.6f * dt; if (keyDown('E')) b.pitch += 1.6f * dt;
        b.vel *= (1.0f - 0.06f * dt); // air resistance
    }
    // ollie (tail pop impulse)
    if (pressedKey(VK_SPACE) && b.grounded && !b.ollieActive) {
        b.vel.y = 8.6f + clampf(std::fabs(b.speed) * 0.14f, 0, 2.2f);
        b.vel += fwd * 1.6f; b.airborne = true; b.grounded = false; b.ollieActive = true; b.ollieHeld = true; b.ollieHoldTime = 0; b.pitch = -0.55f;
        ++g_statOllies; playSound(SND_POP, 1.0f);
    }
    if (keyDown(VK_SPACE) && b.ollieActive) { b.ollieHoldTime += dt; b.pitch = clampf(b.pitch - 1.2f * dt, -1.1f, 1.1f); }
    if (!keyDown(VK_SPACE) && b.ollieActive) { b.ollieActive = false; b.ollieHeld = false; }
    // tricks
    if (pressedKey('1') || pressedKey('J')) startTrick(TRICK_KICKFLIP);
    if (pressedKey('2') || pressedKey('K')) startTrick(TRICK_HEELFLIP);
    if (pressedKey('3') || pressedKey('L')) startTrick(TRICK_SHOVEIT);
    if (pressedKey('4') || pressedKey('U')) startTrick(TRICK_FLIP360);
    if (pressedKey('5') || pressedKey('I')) startTrick(TRICK_GRAB);
    if ((pressedKey('6') || pressedKey('O')) && b.grounded) { b.manual = !b.manual; b.manualTimer = 0; if (b.manual) addFeed("MANUAL"); }
    if (b.trick != TRICK_NONE && b.airborne) {
        b.trickTimer += dt;
        if (b.trick == TRICK_GRAB) b.pitch = -0.35f;
        else b.flipAngle += (PI_F * 2.0f) * dt / b.trickDuration;
        if (b.trickTimer >= b.trickDuration) { /* keep flipAngle, evaluated on landing */ }
    }
    if (b.manual && b.grounded) { b.manualTimer += dt; G.score += dt * 20.0f; }
    // gravity + integrate
    b.vel.y -= 20.0f * dt;
    b.pos += b.vel * dt;
    b.speed = std::sqrt(b.vel.x * b.vel.x + b.vel.z * b.vel.z);
    // surface-normal projection on ramps / banks / stairs
    Vec3 n; int gtype; float gh = groundHeightAt(b.pos.x, b.pos.z, n, gtype);
    if (b.pos.y <= gh + 0.13f && b.vel.y <= 1.2f) {
        bool landing = b.airborne;
        b.grounded = true; b.airborne = false; b.pos.y = gh + 0.13f; b.groundNormal = n;
        float vn = dot(b.vel, n); if (vn < 0) b.vel -= n * vn; // momentum conservation: keep tangential
        if (gtype == 1 && std::fabs(b.speed) > 7 && n.y < 0.75f) b.vel += n * 0.4f; // lip pop assist
        if (landing) {
            if (b.trick != TRICK_NONE) {
                bool clean = (b.trick == TRICK_GRAB || b.flipAngle >= PI_F * 1.7f);
                if (clean && prevVy > -12.0f) { int pts = (b.trick == TRICK_FLIP360) ? 300 : (b.trick == TRICK_GRAB ? 120 : 200); G.score += pts; G.combo = pts; ++G.tricksLanded; addFeed(std::string(trickName(b.trick)) + " +" + std::to_string(pts)); playSound(SND_LAND, 0.9f); }
                else if (!clean) { bail("TRICK LANDING - BOARD SLIPPED", 7.0f); return; }
                b.trick = TRICK_NONE; b.flipAngle = 0;
            }
            if (prevVy < -12.0f) { bail("HARD LANDING", std::fabs(prevVy) * 0.8f); return; }
            if (std::fabs(b.pitch) > 1.25f) { bail("PITCHED OUT", 8.0f); return; }
            b.pitch = 0; playSound(SND_LAND, 0.6f);
            for (int i = 0; i < 4; ++i) spawnParticle(b.pos, Vec3(randFloat(-1, 1), randFloat(0.5f, 1.5f), randFloat(-1, 1)), 0.4f, 0.12f, P_DUST, 0.7f, 0.7f, 0.7f);
        }
        b.ollieActive = false;
    } else {
        // leaving a lip: ground fell away fast while fast -> launch
        if (wasGrounded && !b.airborne && gh < prevGroundH - 0.9f && std::fabs(b.speed) > 5.0f) b.vel.y += std::fabs(b.speed) * 0.28f;
        b.grounded = false; b.airborne = true;
    }
    // static box collision (ledges, benches, buildings, fountain...)
    for (auto& box : g_boxes) {
        if (b.pos.x > box.mn.x - 0.3f && b.pos.x < box.mx.x + 0.3f && b.pos.z > box.mn.z - 0.3f && b.pos.z < box.mx.z + 0.3f && b.pos.y < box.mx.y + 0.1f && b.pos.y > box.mn.y - 0.4f) {
            if (b.pos.y > box.mx.y - 0.35f && b.vel.y <= 0.5f) { b.pos.y = box.mx.y + 0.13f; b.grounded = true; b.airborne = false; b.vel.y = std::max(0.0f, b.vel.y); }
            else {
                float dxl = b.pos.x - (box.mn.x - 0.3f), dxr = (box.mx.x + 0.3f) - b.pos.x, dzl = b.pos.z - (box.mn.z - 0.3f), dzr = (box.mx.z + 0.3f) - b.pos.z;
                float m = std::min(std::min(dxl, dxr), std::min(dzl, dzr));
                if (m == dxl) b.pos.x = box.mn.x - 0.3f; else if (m == dxr) b.pos.x = box.mx.x + 0.3f; else if (m == dzl) b.pos.z = box.mn.z - 0.3f; else b.pos.z = box.mx.z + 0.3f;
                if (std::fabs(b.speed) > 6.5f) { bail("WALL / LEDGE IMPACT", std::fabs(b.speed)); return; }
                b.vel *= 0.5f;
            }
        }
    }
    // rail grind entry
    if (!b.grinding) {
        for (int ri = 0; ri < (int)g_rails.size(); ++ri) {
            const Rail& rail = g_rails[ri]; Vec3 ab = rail.b - rail.a; float len2 = ab.lengthSq(); if (len2 < 1e-6f) continue;
            float t = clampf(dot(b.pos - rail.a, ab) / len2, 0, 1); Vec3 closest = rail.a + ab * t;
            float distXZ = std::sqrt((b.pos.x - closest.x) * (b.pos.x - closest.x) + (b.pos.z - closest.z) * (b.pos.z - closest.z));
            if (distXZ < 0.45f && std::fabs(b.pos.y - (closest.y + 0.13f)) < 0.55f && b.vel.y < 2.5f) {
                b.grinding = true; b.railIndex = ri; b.grindT = t; b.grindSpeed = dot(b.vel, ab.normalized()); b.grindBalance = 0; b.grindTimer = 0; ++g_statGrinds;
                playSound(SND_GRIND, 0.8f); spawnSparks(b.pos, 6); addFeed("GRIND! A/D BALANCE"); break;
            }
        }
    }
    // rolling audio + wheel blood tracks
    if (b.grounded && std::fabs(b.speed) > 2.0f) {
        G.rollingTimer -= dt; if (G.rollingTimer <= 0) { playSound(SND_ROLL, clampf(std::fabs(b.speed) * 0.05f, 0.2f, 0.8f)); G.rollingTimer = 0.18f; }
        G.wheelTrackTimer -= dt;
        if (G.wheelTrackTimer <= 0) {
            G.wheelTrackTimer = 0.08f;
            for (auto& d : g_decals) { if (std::fabs(d.pos.x - b.pos.x) < 1.1f && std::fabs(d.pos.z - b.pos.z) < 1.1f && std::fabs(d.pos.y - b.pos.y) < 0.5f) {
                Vec3 r = rightFromHeading(b.heading);
                stampBloodDecal(b.pos - r * 0.28f, {0, 1, 0}, 0.32f, 2); stampBloodDecal(b.pos + r * 0.28f, {0, 1, 0}, 0.32f, 2); break; } }
        }
    }
    b.orient = Quaternion::fromAxisAngle(right, b.pitch) * Quaternion::fromAxisAngle(Vec3(0, 1, 0), b.heading);
}

// ============================== WORLD / NPC / VEHICLE UPDATES ==============================
static void updateParticles(float dt) {
    for (size_t i = 0; i < g_particles.size();) {
        Particle& p = g_particles[i]; p.life -= dt;
        if (p.life <= 0) { g_particles.erase(g_particles.begin() + (long)i); continue; }
        switch (p.type) {
            case P_BLOOD: case P_SPRAY: case P_GIB: p.vel.y -= 20.0f * dt; p.vel *= (1.0f - 0.3f * dt); break;
            case P_SPARK: p.vel.y -= 12.0f * dt; break;
            case P_STEAM: p.vel.y += 1.2f * dt; p.vel *= (1.0f - 0.8f * dt); p.size += dt * 0.5f; break;
            case P_WATER: p.vel.y -= 20.0f * dt; break;
            case P_FEATHER: p.vel.y -= 3.0f * dt; p.vel.x += std::sin(G.time * 6 + p.rot) * dt * 2; p.vel *= (1.0f - 0.6f * dt); break;
            case P_DUST: p.vel *= (1.0f - 1.5f * dt); break;
        }
        p.pos += p.vel * dt; p.rot += p.rotVel * dt;
        Vec3 n; int t; float gh = groundHeightAt(p.pos.x, p.pos.z, n, t);
        if (p.pos.y <= gh + 0.03f && (p.type == P_BLOOD || p.type == P_SPRAY || p.type == P_GIB || p.type == P_WATER)) {
            if (p.type == P_BLOOD || p.type == P_SPRAY) stampBloodDecal(p.pos, n, randFloat(0.12f, 0.38f), 0);
            if (p.type == P_GIB) stampBloodDecal(p.pos, n, randFloat(0.5f, 1.0f), 1);
            g_particles.erase(g_particles.begin() + (long)i); continue;
        }
        if (p.pos.y < 0.05f && p.type == P_FEATHER) { p.pos.y = 0.05f; p.vel = {0, 0, 0}; }
        ++i;
    }
}
static void updateCars(float dt) {
    for (auto& c : g_cars) {
        if (!c.active) continue;
        c.pos.x += c.dir * c.speed * dt;
        if (c.pos.x > 62) c.pos.x = -62; if (c.pos.x < -62) c.pos.x = 62;
        if (!G.ragdollActive && !G.board.ejected) {
            float hx = c.type == 1 ? 3.2f : 2.3f;
            if (std::fabs(G.board.pos.x - c.pos.x) < hx && std::fabs(G.board.pos.z - c.pos.z) < 1.3f && G.board.pos.y < 1.6f) {
                playSound(SND_HORN, 1.0f); playSound(SND_CRASH, 1.0f);
                spawnBloodBurst(G.board.pos, G.board.vel, 40, 9.0f);
                bail("HIT BY TRAFFIC", 13.0f);
            }
        }
    }
}
static void updatePedestrians(float dt) {
    for (auto& p : g_peds) {
        if (!p.active) continue;
        p.pos.x += p.speed * dt; p.heading = 0;
        if (p.pos.x > p.hi) { p.pos.x = p.hi; p.speed = -std::fabs(p.speed); }
        if (p.pos.x < p.lo) { p.pos.x = p.lo; p.speed = std::fabs(p.speed); }
        p.phase += dt * 5.0f;
        if (!G.ragdollActive && !G.board.ejected && std::fabs(G.board.pos.x - p.pos.x) < 1.1f && std::fabs(G.board.pos.z - p.pos.z) < 1.1f && std::fabs(G.board.speed) > 3.5f) {
            p.active = false;
            Ragdoll r = makeRagdoll(p.pos, 0, G.board.vel * 0.7f + Vec3(0, 3, 0), true, 0);
            if (std::fabs(G.board.speed) > 7) breakConstraint(r, randInt(1, 10), nullptr, nullptr, nullptr);
            G.npcRagdolls.push_back(r);
            if (std::fabs(G.board.speed) > 6) spawnBloodBurst(p.pos + Vec3(0, 1, 0), G.board.vel, 30, 7.0f);
            playSound(SND_THUD, 0.9f);
        }
    }
    for (size_t i = 0; i < G.npcRagdolls.size();) {
        updateRagdoll(G.npcRagdolls[i], dt, nullptr, nullptr, nullptr);
        if (G.npcRagdolls[i].timer > 9.0f) G.npcRagdolls.erase(G.npcRagdolls.begin() + (long)i); else ++i;
    }
}
static void updatePigeons(float dt) {
    for (auto& pg : g_pigeons) {
        if (!pg.alive) continue;
        pg.flap += dt * (pg.flying ? 14.0f : 2.0f);
        if (!pg.flying) {
            if (!G.ragdollActive && !G.board.ejected && std::fabs(G.board.pos.x - pg.pos.x) < 3.2f && std::fabs(G.board.pos.z - pg.pos.z) < 3.2f && std::fabs(G.board.speed) > 4.0f) {
                pg.flying = true; pg.vel = Vec3(randFloat(-3, 3), randFloat(3, 5), randFloat(-3, 3)); playSound(SND_SQUAWK, 0.7f);
            }
        } else {
            pg.vel.y -= 6.0f * dt; pg.pos += pg.vel * dt;
            if (pg.pos.y <= 0.15f) { pg.pos.y = 0.15f; pg.flying = false; pg.vel = {0, 0, 0}; }
            if (std::fabs(pg.pos.x) > 45 || std::fabs(pg.pos.z) > 45) { pg.pos.x = clampf(pg.pos.x, -40, 40); pg.pos.z = clampf(pg.pos.z, -40, 40); }
        }
        if (!G.ragdollActive && !G.board.ejected && (pg.pos - G.board.pos).length() < 0.65f && std::fabs(G.board.speed) > 4.0f) {
            pg.alive = false; spawnFeathers(pg.pos); spawnGib(pg.pos, G.board.vel); playSound(SND_SQUAWK, 1.0f); addFeed("PIGEON EXPLODED");
        }
    }
}
static void updateWorldEffects(float dt) {
    G.steamTimer -= dt; if (G.steamTimer <= 0) { G.steamTimer = 0.12f; for (auto& m : g_manholes) spawnParticle(m + Vec3(0, 0.2f, 0), Vec3(randFloat(-0.3f, 0.3f), randFloat(1.2f, 2.2f), randFloat(-0.3f, 0.3f)), randFloat(1.2f, 2.2f), 0.35f, P_STEAM, 0.9f, 0.9f, 0.92f); }
    G.hydrantTimer -= dt; if (G.hydrantTimer <= 0) { G.hydrantTimer = 0.04f; spawnParticle(HYDRANT_POS + Vec3(0.3f, 1.0f, 0), Vec3(randFloat(2.5f, 4.0f), randFloat(3.5f, 4.5f), randFloat(-1.0f, 1.0f)), 0.8f, 0.12f, P_WATER, 0.4f, 0.7f, 1.0f); }
    G.fountainTimer -= dt; if (G.fountainTimer <= 0) { G.fountainTimer = 0.07f; spawnParticle(FOUNTAIN_POS + Vec3(0, 1.3f, 0), Vec3(randFloat(-1.5f, 1.5f), randFloat(2.5f, 4.0f), randFloat(-1.5f, 1.5f)), 0.7f, 0.12f, P_WATER, 0.4f, 0.7f, 1.0f); }
}
static void stepPhysics(float dt) {
    if (G.paused) return;
    G.time += dt;
    processAudioQueue();
    if (pressedKey('H')) G.hudEnabled = !G.hudEnabled;
    if (pressedKey('C')) G.cameraMode = (G.cameraMode + 1) % 3;
    if (pressedKey('V') || pressedKey('F')) { G.replayActive = !G.replayActive; G.replayTimer = G.replayActive ? 4.0f : 0; if (G.replayActive) addFeed("INSTANT REPLAY - SLOW MOTION"); }
    if (pressedKey('X') || pressedKey(VK_DELETE)) { g_decals.clear(); addFeed("BLOOD DECALS CLEARED"); }
    if (pressedKey('R')) resetBoardOnly();
    if (pressedKey('P')) G.paused = !G.paused;
    if (pressedKey('B') && !G.ragdollActive) bail("MANUAL RAGDOLL LAUNCH", 9.0f);
    if (G.replayActive) { G.replayTimer -= dt; if (G.replayTimer <= 0) G.replayActive = false; }
    if (G.comboTimer > 0) { G.comboTimer -= dt; if (G.comboTimer <= 0) G.combo = 0; }
    for (auto& f : G.feed) f.life -= dt;
    G.feed.erase(std::remove_if(G.feed.begin(), G.feed.end(), [](const FeedItem& f) { return f.life <= 0; }), G.feed.end());
    updateBoard(dt);
    if (G.ragdollActive) { updateRagdoll(G.skaterRagdoll, dt, &G.damageLog, &G.bonesBroken, &G.health); if (G.skaterRagdoll.timer > 8.0f) resetBoardOnly(); }
    updateParticles(dt); updateCars(dt); updatePedestrians(dt); updatePigeons(dt); updateWorldEffects(dt);
    // keep skater inside world bounds
    if (!G.ragdollActive && !G.board.ejected) {
        if (std::fabs(G.board.pos.x) > 52 || std::fabs(G.board.pos.z) > 52) { G.board.vel *= -0.4f; G.board.pos.x = clampf(G.board.pos.x, -52, 52); G.board.pos.z = clampf(G.board.pos.z, -52, 52); }
    }
}

// ============================== RENDER HELPERS ==============================
static void drawTexturedBox(float cx, float cy, float cz, float sx, float sy, float sz, int texId, float r, float g, float b) {
    glBindTexture(GL_TEXTURE_2D, g_tex[texId]); glColor3f(r, g, b);
    float x0 = cx - sx / 2, x1 = cx + sx / 2, y0 = cy - sy / 2, y1 = cy + sy / 2, z0 = cz - sz / 2, z1 = cz + sz / 2;
    glBegin(GL_QUADS);
    // front z1, back z0, right x1, left x0, top y1, bottom y0
    glNormal3f(0, 0, 1); glTexCoord2f(0, 0); glVertex3f(x0, y0, z1); glTexCoord2f(1, 0); glVertex3f(x1, y0, z1); glTexCoord2f(1, 1); glVertex3f(x1, y1, z1); glTexCoord2f(0, 1); glVertex3f(x0, y1, z1);
    glNormal3f(0, 0, -1); glTexCoord2f(0, 0); glVertex3f(x1, y0, z0); glTexCoord2f(1, 0); glVertex3f(x0, y0, z0); glTexCoord2f(1, 1); glVertex3f(x0, y1, z0); glTexCoord2f(0, 1); glVertex3f(x1, y1, z0);
    glNormal3f(1, 0, 0); glTexCoord2f(0, 0); glVertex3f(x1, y0, z1); glTexCoord2f(1, 0); glVertex3f(x1, y0, z0); glTexCoord2f(1, 1); glVertex3f(x1, y1, z0); glTexCoord2f(0, 1); glVertex3f(x1, y1, z1);
    glNormal3f(-1, 0, 0); glTexCoord2f(0, 0); glVertex3f(x0, y0, z0); glTexCoord2f(1, 0); glVertex3f(x0, y0, z1); glTexCoord2f(1, 1); glVertex3f(x0, y1, z1); glTexCoord2f(0, 1); glVertex3f(x0, y1, z0);
    glNormal3f(0, 1, 0); glTexCoord2f(0, 0); glVertex3f(x0, y1, z1); glTexCoord2f(1, 0); glVertex3f(x1, y1, z1); glTexCoord2f(1, 1); glVertex3f(x1, y1, z0); glTexCoord2f(0, 1); glVertex3f(x0, y1, z0);
    glNormal3f(0, -1, 0); glTexCoord2f(0, 0); glVertex3f(x0, y0, z0); glTexCoord2f(1, 0); glVertex3f(x1, y0, z0); glTexCoord2f(1, 1); glVertex3f(x1, y0, z1); glTexCoord2f(0, 1); glVertex3f(x0, y0, z1);
    glEnd();
}
static void drawColoredBox(float cx, float cy, float cz, float sx, float sy, float sz, float r, float g, float b) {
    glDisable(GL_TEXTURE_2D); glColor3f(r, g, b);
    float x0 = cx - sx / 2, x1 = cx + sx / 2, y0 = cy - sy / 2, y1 = cy + sy / 2, z0 = cz - sz / 2, z1 = cz + sz / 2;
    glBegin(GL_QUADS);
    glNormal3f(0, 0, 1); glVertex3f(x0, y0, z1); glVertex3f(x1, y0, z1); glVertex3f(x1, y1, z1); glVertex3f(x0, y1, z1);
    glNormal3f(0, 0, -1); glVertex3f(x1, y0, z0); glVertex3f(x0, y0, z0); glVertex3f(x0, y1, z0); glVertex3f(x1, y1, z0);
    glNormal3f(1, 0, 0); glVertex3f(x1, y0, z1); glVertex3f(x1, y0, z0); glVertex3f(x1, y1, z0); glVertex3f(x1, y1, z1);
    glNormal3f(-1, 0, 0); glVertex3f(x0, y0, z0); glVertex3f(x0, y0, z1); glVertex3f(x0, y1, z1); glVertex3f(x0, y1, z0);
    glNormal3f(0, 1, 0); glVertex3f(x0, y1, z1); glVertex3f(x1, y1, z1); glVertex3f(x1, y1, z0); glVertex3f(x0, y1, z0);
    glNormal3f(0, -1, 0); glVertex3f(x0, y0, z0); glVertex3f(x1, y0, z0); glVertex3f(x1, y0, z1); glVertex3f(x0, y0, z1);
    glEnd(); glEnable(GL_TEXTURE_2D);
}
static void drawSphere(const Vec3& c, float radius, float r, float g, float b, int slices = 10, int stacks = 8) {
    glDisable(GL_TEXTURE_2D); glColor3f(r, g, b);
    for (int i = 0; i < stacks; ++i) {
        float phi0 = PI_F * (float)i / stacks - PI_F / 2, phi1 = PI_F * (float)(i + 1) / stacks - PI_F / 2;
        glBegin(GL_QUAD_STRIP);
        for (int j = 0; j <= slices; ++j) {
            float th = 2 * PI_F * (float)j / slices;
            for (int k = 0; k < 2; ++k) { float phi = k ? phi1 : phi0; Vec3 v{c.x + radius * std::cos(phi) * std::cos(th), c.y + radius * std::sin(phi), c.z + radius * std::cos(phi) * std::sin(th)}; glNormal3f(v.x - c.x, v.y - c.y, v.z - c.z); glVertex3f(v.x, v.y, v.z); }
        }
        glEnd();
    }
    glEnable(GL_TEXTURE_2D);
}
static void drawCylinderBetween(const Vec3& a, const Vec3& b, float radius, float r, float g, float bl, int segments = 10, int texId = -1) {
    Vec3 dir = (b - a).normalized(); Vec3 up = std::fabs(dir.y) > 0.9f ? Vec3(1, 0, 0) : Vec3(0, 1, 0);
    Vec3 u = cross(dir, up).normalized(); Vec3 v = cross(dir, u);
    if (texId >= 0) { glBindTexture(GL_TEXTURE_2D, g_tex[texId]); } else glDisable(GL_TEXTURE_2D);
    glColor3f(r, g, bl);
    glBegin(GL_QUAD_STRIP);
    for (int i = 0; i <= segments; ++i) {
        float th = 2 * PI_F * (float)i / segments; Vec3 off = u * (std::cos(th) * radius) + v * (std::sin(th) * radius);
        glNormal3f(off.x, off.y, off.z); if (texId >= 0) glTexCoord2f((float)i / segments, 0); glVertex3f(a.x + off.x, a.y + off.y, a.z + off.z);
        glNormal3f(off.x, off.y, off.z); if (texId >= 0) glTexCoord2f((float)i / segments, 1); glVertex3f(b.x + off.x, b.y + off.y, b.z + off.z);
    }
    glEnd(); glEnable(GL_TEXTURE_2D);
}
static void drawCapsuleBetween(const Vec3& a, const Vec3& b, float radius, float r, float g, float bl) {
    drawCylinderBetween(a, b, radius, r, g, bl, 8, -1);
    drawSphere(a, radius, r, g, bl, 8, 6); drawSphere(b, radius, r, g, bl, 8, 6);
}
static void drawQuarterPipe(float cx, float bottomZ, float topZ, float width, float height, bool flipX) {
    (void)flipX;
    float x0 = cx - width / 2, x1 = cx + width / 2;
    glBindTexture(GL_TEXTURE_2D, g_tex[TEX_CONCRETE]); glColor3f(0.9f, 0.9f, 0.88f);
    const int SEG = 16, ACROSS = 8;
    for (int i = 0; i < SEG; ++i) {
        float d0 = (float)i / SEG, d1 = (float)(i + 1) / SEG;
        float h0 = d0 >= 1 ? height : height * (1.0f - std::sqrt(std::max(0.001f, 1 - d0 * d0)));
        float h1 = d1 >= 1 ? height : height * (1.0f - std::sqrt(std::max(0.001f, 1 - d1 * d1)));
        float z0 = bottomZ + (topZ - bottomZ) * d0, z1 = bottomZ + (topZ - bottomZ) * d1;
        for (int j = 0; j < ACROSS; ++j) {
            float xa = lerp(x0, x1, (float)j / ACROSS), xb = lerp(x0, x1, (float)(j + 1) / ACROSS);
            glBegin(GL_QUADS);
            glNormal3f(0, 1, 0); glTexCoord2f((float)j / ACROSS * 2, d0 * 2); glVertex3f(xa, h0, z0);
            glTexCoord2f((float)(j + 1) / ACROSS * 2, d0 * 2); glVertex3f(xb, h0, z0);
            glTexCoord2f((float)(j + 1) / ACROSS * 2, d1 * 2); glVertex3f(xb, h1, z1);
            glTexCoord2f((float)j / ACROSS * 2, d1 * 2); glVertex3f(xa, h1, z1);
            glEnd();
        }
    }
    // top platform + side walls
    drawTexturedBox(cx, height / 2, topZ - 2.0f, width, height, 4.0f, TEX_CONCRETE, 0.9f, 0.9f, 0.88f);
    drawColoredBox(x0 - 0.3f, height / 2, (bottomZ + topZ) / 2, 0.6f, height, std::fabs(topZ - bottomZ), 0.55f, 0.55f, 0.52f);
    drawColoredBox(x1 + 0.3f, height / 2, (bottomZ + topZ) / 2, 0.6f, height, std::fabs(topZ - bottomZ), 0.55f, 0.55f, 0.52f);
}
static void drawStairs() {
    for (int i = 0; i < 6; ++i) {
        float z = -22 - i * 1.2f - 0.6f; float h = (i + 1) * 0.5f;
        drawTexturedBox(-15, h / 2, z, 8, h, 1.2f, TEX_CONCRETE, 0.85f, 0.85f, 0.82f);
    }
}
static void drawGroundQuad(float x0, float z0, float x1, float z1, float y, int texId, float repeat, float r, float g, float b) {
    glBindTexture(GL_TEXTURE_2D, g_tex[texId]); glColor3f(r, g, b);
    glBegin(GL_QUADS); glNormal3f(0, 1, 0);
    glTexCoord2f(0, 0); glVertex3f(x0, y, z0); glTexCoord2f(repeat, 0); glVertex3f(x1, y, z0);
    glTexCoord2f(repeat, repeat); glVertex3f(x1, y, z1); glTexCoord2f(0, repeat); glVertex3f(x0, y, z1);
    glEnd();
}
static void drawBoardAt(const Vec3& pos, float heading, float pitch, float roll, float flip, bool isFlipTrick) {
    glPushMatrix(); glTranslatef(pos.x, pos.y, pos.z); glRotatef(rad2deg(heading), 0, 1, 0); glRotatef(rad2deg(pitch), 1, 0, 0);
    if (isFlipTrick) glRotatef(rad2deg(flip), 0, 0, 1); else glRotatef(rad2deg(roll), 0, 0, 1);
    drawTexturedBox(0, 0, 0, 0.28f, 0.05f, 0.95f, TEX_WOOD, 1.0f, 0.35f, 0.15f);
    // wheels
    const float wx[4] = {-0.17f, 0.17f, -0.17f, 0.17f}; const float wz[4] = {-0.32f, -0.32f, 0.32f, 0.32f};
    for (int i = 0; i < 4; ++i) drawSphere({wx[i], -0.08f, wz[i]}, 0.07f, 0.85f, 0.85f, 0.85f, 8, 6);
    glPopMatrix();
}
static void drawHumanoid(const Vec3& base, float heading, float rShirt, float gShirt, float bShirt, float walkPhase, bool crouch, bool airborne) {
    Vec3 fwd = forwardFromHeading(heading), right = rightFromHeading(heading);
    float legLift = airborne ? 0.25f : (crouch ? 0.12f : 0.0f);
    float swing = airborne ? 0.2f : std::sin(walkPhase) * 0.18f;
    Vec3 hip = base + Vec3(0, 0.95f - (crouch ? 0.18f : 0.0f), 0);
    Vec3 footL = base + right * 0.22f + fwd * (swing + (airborne ? 0.15f : 0.0f)) + Vec3(0, legLift, 0);
    Vec3 footR = base + right * -0.22f + fwd * (-swing + (airborne ? -0.12f : 0.0f)) + Vec3(0, legLift + 0.08f, 0);
    Vec3 kneeL = (hip + right * 0.22f + footL) * 0.5f + Vec3(0, 0.15f, 0);
    Vec3 kneeR = (hip + right * -0.22f + footR) * 0.5f + Vec3(0, 0.15f, 0);
    drawCapsuleBetween(hip + right * 0.18f, kneeL, 0.09f, 0.15f, 0.2f, 0.45f);
    drawCapsuleBetween(kneeL, footL, 0.08f, 0.15f, 0.2f, 0.45f);
    drawCapsuleBetween(hip + right * -0.18f, kneeR, 0.09f, 0.15f, 0.45f, 0.2f);
    drawCapsuleBetween(kneeR, footR, 0.08f, 0.15f, 0.2f, 0.45f);
    drawSphere(footL, 0.09f, 0.9f, 0.9f, 0.9f); drawSphere(footR, 0.09f, 0.9f, 0.9f, 0.9f);
    Vec3 torsoTop = base + Vec3(0, 1.5f - (crouch ? 0.18f : 0.0f), 0) + fwd * 0.05f;
    drawCapsuleBetween(hip, torsoTop, 0.16f, rShirt, gShirt, bShirt);
    Vec3 head = torsoTop + Vec3(0, 0.38f, 0);
    drawSphere(head, 0.16f, 0.9f, 0.7f, 0.55f);
    float armSpread = airborne || crouch ? 0.55f : 0.25f;
    Vec3 shL = torsoTop + right * 0.25f, shR = torsoTop + right * -0.25f;
    Vec3 handL = shL + right * armSpread + Vec3(0, -0.55f, 0) + fwd * (-swing);
    Vec3 handR = shR + right * -armSpread + Vec3(0, -0.55f, 0) + fwd * (swing);
    Vec3 elL = (shL + handL) * 0.5f, elR = (shR + handR) * 0.5f;
    drawCapsuleBetween(shL, elL, 0.07f, rShirt, gShirt, bShirt); drawCapsuleBetween(elL, handL, 0.06f, 0.9f, 0.7f, 0.55f);
    drawCapsuleBetween(shR, elR, 0.07f, rShirt, gShirt, bShirt); drawCapsuleBetween(elR, handR, 0.06f, 0.9f, 0.7f, 0.55f);
}
static void drawRagdollMesh(const Ragdoll& r, float shirtR, float shirtG, float shirtB) {
    if (!r.active || r.parts.size() < 15) return;
    auto P = [&](int i) { return r.parts[i].pos; };
    drawCapsuleBetween(P(0), P(1), 0.17f, shirtR, shirtG, shirtB);
    drawCapsuleBetween(P(1), P(2), 0.13f, shirtR, shirtG, shirtB);
    drawSphere(P(2), 0.17f, 0.9f, 0.7f, 0.55f);
    drawCapsuleBetween(P(1), P(3), 0.08f, shirtR, shirtG, shirtB); drawCapsuleBetween(P(3), P(4), 0.07f, shirtR, shirtG, shirtB); drawCapsuleBetween(P(4), P(5), 0.06f, 0.9f, 0.7f, 0.55f);
    drawCapsuleBetween(P(1), P(6), 0.08f, shirtR, shirtG, shirtB); drawCapsuleBetween(P(6), P(7), 0.07f, shirtR, shirtG, shirtB); drawCapsuleBetween(P(7), P(8), 0.06f, 0.9f, 0.7f, 0.55f);
    drawCapsuleBetween(P(0), P(9), 0.1f, 0.15f, 0.2f, 0.45f); drawCapsuleBetween(P(9), P(10), 0.09f, 0.15f, 0.2f, 0.45f); drawCapsuleBetween(P(10), P(11), 0.08f, 0.15f, 0.2f, 0.45f);
    drawCapsuleBetween(P(0), P(12), 0.1f, 0.15f, 0.2f, 0.45f); drawCapsuleBetween(P(12), P(13), 0.09f, 0.15f, 0.2f, 0.45f); drawCapsuleBetween(P(13), P(14), 0.08f, 0.15f, 0.2f, 0.45f);
    drawSphere(P(11), 0.09f, 0.9f, 0.9f, 0.9f); drawSphere(P(14), 0.09f, 0.9f, 0.9f, 0.9f);
}
static void renderWorld() {
    // skyline + bridge (distant, across river at x < -55)
    for (int i = 0; i < 14; ++i) {
        float z = -55 + i * 8.5f; float h = 14 + ((i * 37) % 22);
        drawTexturedBox(-68, h / 2, z, 8, h, 6, TEX_BRICK, 0.35f, 0.38f, 0.45f);
    }
    // bridge deck + towers + cables
    drawColoredBox(-52, 6, 0, 22, 0.6f, 4, 0.4f, 0.4f, 0.42f);
    drawColoredBox(-55, 9, -2.5f, 1.2f, 18, 1.2f, 0.35f, 0.35f, 0.38f);
    drawColoredBox(-55, 9, 2.5f, 1.2f, 18, 1.2f, 0.35f, 0.35f, 0.38f);
    glDisable(GL_TEXTURE_2D); glColor3f(0.25f, 0.25f, 0.28f); glBegin(GL_LINES);
    for (int i = 0; i < 6; ++i) { float x = -62 + i * 3.0f; glVertex3f(-55, 18, -2.5f); glVertex3f(x, 6.2f, -2.5f); glVertex3f(-55, 18, 2.5f); glVertex3f(x, 6.2f, 2.5f); }
    glEnd(); glEnable(GL_TEXTURE_2D);
    // river + ground
    drawGroundQuad(-62, -62, -46, 62, -0.4f, TEX_WATER, 8, 0.8f, 0.95f, 1.0f);
    drawGroundQuad(-46, -62, 62, 62, 0.0f, TEX_ASPHALT, 24, 1, 1, 1);
    drawGroundQuad(-46, 24, 62, 36, 0.02f, TEX_CONCRETE, 10, 1, 1, 1); // street/sidewalk band
    // basketball court
    drawGroundQuad(-38, 10, -22, 20, 0.03f, TEX_ASPHALT, 3, 0.85f, 0.55f, 0.25f);
    glDisable(GL_TEXTURE_2D); glColor3f(1, 1, 1); glBegin(GL_QUADS);
    glVertex3f(-37, 0.05f, 11); glVertex3f(-23, 0.05f, 11); glVertex3f(-23, 0.05f, 11.4f); glVertex3f(-37, 0.05f, 11.4f);
    glVertex3f(-37, 0.05f, 19); glVertex3f(-23, 0.05f, 19); glVertex3f(-23, 0.05f, 18.6f); glVertex3f(-37, 0.05f, 18.6f);
    glEnd(); glEnable(GL_TEXTURE_2D);
    // fence (posts + transparent planes)
    for (float x = -38; x <= -22; x += 4) { drawCylinderBetween({x, 0, 10}, {x, 3, 10}, 0.06f, 0.5f, 0.5f, 0.5f, 6, TEX_METAL); drawCylinderBetween({x, 0, 20}, {x, 3, 20}, 0.06f, 0.5f, 0.5f, 0.5f, 6, TEX_METAL); }
    glEnable(GL_BLEND); glBlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
    glDisable(GL_TEXTURE_2D); glColor4f(0.6f, 0.7f, 0.8f, 0.25f);
    glBegin(GL_QUADS); glVertex3f(-38, 0, 10); glVertex3f(-22, 0, 10); glVertex3f(-22, 3, 10); glVertex3f(-38, 3, 10); glVertex3f(-38, 0, 20); glVertex3f(-22, 0, 20); glVertex3f(-22, 3, 20); glVertex3f(-38, 3, 20); glEnd();
    glDisable(GL_BLEND); glEnable(GL_TEXTURE_2D);
    // ramps / banks / stairs
    drawQuarterPipe(-28, -4, -16, 14, 4, false);
    drawQuarterPipe(28, 16, 4, 14, 4, true);
    glBindTexture(GL_TEXTURE_2D, g_tex[TEX_CONCRETE]); glColor3f(0.9f, 0.9f, 0.88f);
    glBegin(GL_QUADS); glNormal3f(0, 1, 0);
    glVertex3f(10, 0, -30); glVertex3f(20, 2.5f, -30); glVertex3f(20, 2.5f, -22); glVertex3f(10, 0, -22); glEnd(); // bank1
    glBegin(GL_QUADS); glVertex3f(-20, 2, 15); glVertex3f(-10, 2, 15); glVertex3f(-10, 0, 25); glVertex3f(-20, 0, 25); glEnd(); // bank2
    drawStairs();
    // static boxes
    for (auto& b : g_boxes) {
        drawTexturedBox((b.mn.x + b.mx.x) / 2, (b.mn.y + b.mx.y) / 2, (b.mn.z + b.mx.z) / 2, b.mx.x - b.mn.x, b.mx.y - b.mn.y, b.mx.z - b.mn.z, b.tex, b.r, b.g, b.b);
    }
    // storefront awnings + signs
    for (int i = 0; i < 5; ++i) { float x = -20 + i * 9 + 3.5f; drawColoredBox(x, 3.2f, -33.6f, 6, 0.15f, 1.2f, 0.85f, 0.2f + (i % 3) * 0.2f, 0.25f); drawTexturedBox(x, 4.4f, -33.8f, 5, 1.0f, 0.15f, TEX_SIGN, 1, 1, 1); }
    // subway entrance sign pole
    drawCylinderBetween({5, 0, -30.5f}, {5, 3.2f, -30.5f}, 0.07f, 0.2f, 0.2f, 0.2f, 6, TEX_METAL);
    drawColoredBox(5, 3.3f, -30.5f, 2.4f, 0.6f, 0.15f, 0.1f, 0.1f, 0.12f);
    // fountain details
    drawCylinderBetween({12, 1.0f, -18}, {12, 2.2f, -18}, 0.25f, 0.7f, 0.7f, 0.68f, 12, TEX_CONCRETE);
    drawSphere({12, 2.4f, -18}, 0.3f, 0.7f, 0.7f, 0.68f);
    glBindTexture(GL_TEXTURE_2D, g_tex[TEX_WATER]); glColor3f(0.6f, 0.85f, 1.0f);
    glBegin(GL_QUADS); glNormal3f(0, 1, 0); glVertex3f(9.5f, 1.05f, -20.5f); glVertex3f(14.5f, 1.05f, -20.5f); glVertex3f(14.5f, 1.05f, -15.5f); glVertex3f(9.5f, 1.05f, -15.5f); glEnd();
    // rails + supports
    for (auto& rail : g_rails) {
        drawCylinderBetween(rail.a, rail.b, 0.09f, 0.75f, 0.75f, 0.78f, 10, TEX_METAL);
        for (float t = 0.15f; t < 1.0f; t += 0.3f) { Vec3 p = lerp(rail.a, rail.b, t); drawCylinderBetween({p.x, 0, p.z}, {p.x, p.y, p.z}, 0.06f, 0.4f, 0.4f, 0.4f, 6, -1); }
    }
    // manholes
    for (auto& m : g_manholes) drawCylinderBetween({m.x, 0.02f, m.z}, {m.x, 0.06f, m.z}, 0.55f, 0.15f, 0.15f, 0.15f, 14, TEX_METAL);
    // hydrant
    drawCylinderBetween({HYDRANT_POS.x, 0, HYDRANT_POS.z}, {HYDRANT_POS.x, 0.9f, HYDRANT_POS.z}, 0.18f, 0.85f, 0.15f, 0.1f, 10, -1);
    drawSphere({HYDRANT_POS.x, 1.0f, HYDRANT_POS.z}, 0.22f, 0.85f, 0.15f, 0.1f);
    drawSphere({HYDRANT_POS.x + 0.3f, 0.6f, HYDRANT_POS.z}, 0.12f, 0.85f, 0.15f, 0.1f);
    // trees + lamps
    const Vec3 trees[6] = {{-5, 0, -28}, {24, 0, 6}, {-32, 0, -6}, {6, 0, 16}, {-12, 0, 26}, {30, 0, -26}};
    for (auto& tr : trees) { drawCylinderBetween({tr.x, 0, tr.z}, {tr.x, 3.2f, tr.z}, 0.22f, 0.35f, 0.22f, 0.12f, 8, TEX_WOOD); drawSphere({tr.x, 4.2f, tr.z}, 1.6f, 0.2f, 0.5f, 0.2f, 10, 8); }
    const Vec3 lamps[4] = {{-10, 0, 24}, {10, 0, 24}, {-10, 0, -24}, {10, 0, -24}};
    for (auto& lm : lamps) { drawCylinderBetween({lm.x, 0, lm.z}, {lm.x, 4.5f, lm.z}, 0.08f, 0.2f, 0.2f, 0.22f, 6, TEX_METAL); drawSphere({lm.x, 4.6f, lm.z}, 0.22f, 1.0f, 0.95f, 0.6f, 8, 6); }
    // cars
    for (auto& c : g_cars) {
        glPushMatrix(); glTranslatef(c.pos.x, 0, c.pos.z); glRotatef(rad2deg(c.dir > 0 ? PI_F / 2 : -PI_F / 2), 0, 1, 0);
        if (c.type == 0) { drawTexturedBox(0, 0.65f, 0, 1.8f, 0.9f, 4.2f, TEX_METAL, c.r, c.g, c.b); drawTexturedBox(0, 1.35f, -0.2f, 1.6f, 0.7f, 2.0f, TEX_METAL, 0.2f, 0.3f, 0.45f); drawColoredBox(0, 1.85f, -0.2f, 0.7f, 0.25f, 0.7f, 1.0f, 0.85f, 0.1f); }
        else { drawTexturedBox(0, 0.65f, 0, 1.9f, 1.0f, 6.0f, TEX_METAL, c.r, c.g, c.b); drawTexturedBox(0, 1.2f, 3.2f, 1.8f, 1.4f, 1.4f, TEX_METAL, 0.3f, 0.35f, 0.4f); }
        for (float wz : {-1.4f, 1.4f}) for (float wx : {-0.95f, 0.95f}) drawSphere({wx, 0.35f, wz}, 0.35f, 0.1f, 0.1f, 0.1f, 8, 6);
        glPopMatrix();
    }
    // pedestrians
    for (auto& p : g_peds) if (p.active) drawHumanoid(p.pos, p.heading, p.r, p.g, p.b, p.phase, false, false);
    // pigeons
    for (auto& pg : g_pigeons) if (pg.alive) {
        drawSphere(pg.pos, 0.14f, 0.55f, 0.55f, 0.6f, 8, 6);
        drawSphere(pg.pos + Vec3(0.1f, 0.12f, 0), 0.07f, 0.4f, 0.4f, 0.45f, 6, 5);
        float flap = pg.flying ? std::sin(pg.flap) * 0.5f : 0.05f;
        drawCapsuleBetween(pg.pos, pg.pos + Vec3(-0.3f, flap, 0), 0.04f, 0.7f, 0.7f, 0.72f);
        drawCapsuleBetween(pg.pos, pg.pos + Vec3(0.3f, flap, 0), 0.04f, 0.7f, 0.7f, 0.72f);
    }
    // blood decals (persistent, on ground / ramps / walls)
    if (!g_decals.empty()) {
        glEnable(GL_BLEND); glBlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA); glDepthMask(GL_FALSE);
        glBindTexture(GL_TEXTURE_2D, g_tex[TEX_BLOOD]);
        for (auto& d : g_decals) {
            Vec3 u = cross(d.normal, Vec3(0, 0, 1)); if (u.lengthSq() < 0.01f) u = cross(d.normal, Vec3(1, 0, 0)); u = u.normalized();
            Vec3 v = cross(d.normal, u).normalized();
            Vec3 c = d.pos + u * std::cos(d.rot) * (d.size / 2) + v * std::sin(d.rot) * (d.size / 2);
            Vec3 a = d.pos - u * std::cos(d.rot) * (d.size / 2) - v * std::sin(d.rot) * (d.size / 2);
            Vec3 b = d.pos + u * std::cos(d.rot) * (d.size / 2) - v * std::sin(d.rot) * (d.size / 2);
            Vec3 e = d.pos - u * std::cos(d.rot) * (d.size / 2) + v * std::sin(d.rot) * (d.size / 2);
            glColor4f(1, 1, 1, d.alpha);
            glBegin(GL_QUADS); glNormal3f(d.normal.x, d.normal.y, d.normal.z);
            glTexCoord2f(0, 0); glVertex3f(a.x, a.y, a.z); glTexCoord2f(1, 0); glVertex3f(b.x, b.y, b.z);
            glTexCoord2f(1, 1); glVertex3f(c.x, c.y, c.z); glTexCoord2f(0, 1); glVertex3f(e.x, e.y, e.z);
            glEnd();
        }
        glDepthMask(GL_TRUE); glDisable(GL_BLEND);
    }
    // particles
    if (!g_particles.empty()) {
        glDisable(GL_TEXTURE_2D);
        glBegin(GL_POINTS);
        for (auto& p : g_particles) { glColor3f(p.r, p.g, p.b); glVertex3f(p.pos.x, p.pos.y, p.pos.z); }
        glEnd();
        for (auto& p : g_particles) if (p.type == P_GIB) drawSphere(p.pos, p.size, p.r, p.g, p.b, 6, 5);
        glEnable(GL_TEXTURE_2D);
    }
    // npc ragdolls
    for (auto& r : G.npcRagdolls) drawRagdollMesh(r, 0.3f, 0.4f, 0.7f);
    // skater / board
    if (G.ragdollActive) {
        drawRagdollMesh(G.skaterRagdoll, 0.85f, 0.15f, 0.15f);
        if (G.board.ejected) drawBoardAt(G.board.freePos, G.board.heading, G.board.freePitch, G.board.freeRoll, 0, false);
    } else if (G.board.ejected) {
        drawBoardAt(G.board.freePos, G.board.heading, G.board.freePitch, G.board.freeRoll, 0, false);
    } else {
        bool flipTrick = (G.board.trick == TRICK_KICKFLIP || G.board.trick == TRICK_HEELFLIP);
        drawBoardAt(G.board.pos, G.board.heading, G.board.pitch, G.board.roll, G.board.flipAngle, flipTrick);
        drawHumanoid(G.board.pos + Vec3(0, 0.1f, 0), G.board.heading, 0.85f, 0.15f, 0.15f, G.time * 6, G.board.grinding || G.board.manual, G.board.airborne);
    }
}
static void renderHUD() {
    glMatrixMode(GL_PROJECTION); Mat4 ortho = Mat4::ortho(0, (float)g_clientW, (float)g_clientH, 0, -1, 1); glLoadMatrixf(ortho.m);
    glMatrixMode(GL_MODELVIEW); glLoadIdentity();
    glDisable(GL_DEPTH_TEST); glDisable(GL_LIGHTING); glDisable(GL_TEXTURE_2D);
    // top bar
    glColor4f(0, 0, 0, 0.55f); glEnable(GL_BLEND); glBlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
    glBegin(GL_QUADS); glVertex2f(0, 0); glVertex2f(g_clientW, 0); glVertex2f(g_clientW, 26); glVertex2f(0, 26); glEnd(); glDisable(GL_BLEND);
    drawText(10, 8, 2.0f, "SKATE SPLAT - NYC WATERFRONT", 1, 0.3f, 0.2f);
    char buf[256];
    std::snprintf(buf, sizeof(buf), "SPEED: %d KM/H  SCORE: %d  COMBO: %d", (int)(G.board.speed * 3.6f), (int)G.score, (int)G.combo);
    drawText(10, 34, 1.6f, buf, 1, 1, 1);
    std::snprintf(buf, sizeof(buf), "FPS: %d  CAM: %d (%s)  HEALTH: %d  BONES: %d  TRICKS: %d", (int)G.fps, G.cameraMode, G.cameraMode == 0 ? "CHASE" : (G.cameraMode == 1 ? "FISHEYE" : "ORBIT"), (int)G.health, G.bonesBroken, G.tricksLanded);
    drawText(10, 52, 1.4f, buf, 0.85f, 0.85f, 0.85f);
    // trick / combo feed
    float fy = 78;
    for (auto& f : G.feed) { drawTextStr(10, fy, 1.5f, f.text, 1.0f, 0.85f, 0.2f); fy += 18; }
    // trauma / damage readout (right)
    drawText(g_clientW - 330, 34, 1.4f, "TRAUMA READOUT", 1, 0.4f, 0.3f);
    float dy = 52;
    for (auto& d : G.damageLog) { drawTextStr(g_clientW - 330, dy, 1.2f, d, 1, 0.5f, 0.4f); dy += 15; }
    if (G.damageLog.empty()) drawText(g_clientW - 330, dy, 1.2f, "NO FRACTURES - YET", 0.7f, 0.9f, 0.7f);
    // controls bottom
    drawText(10, g_clientH - 42, 1.3f, "WASD/ARROWS PUSH+LEAN  SPACE OLLIE  Q/E PITCH  1-5 TRICKS  6 MANUAL  B BAIL  R RESPAWN", 0.9f, 0.9f, 0.9f);
    drawText(10, g_clientH - 24, 1.3f, "C CAMERA  V REPLAY  H HUD  X CLEAR BLOOD  GRIND: A/D BALANCE", 0.9f, 0.9f, 0.9f);
    if (G.board.grinding) {
        float bx = g_clientW / 2 - 100, by = g_clientH - 80;
        glColor3f(0.3f, 0.3f, 0.3f); glBegin(GL_QUADS); glVertex2f(bx, by); glVertex2f(bx + 200, by); glVertex2f(bx + 200, by + 14); glVertex2f(bx, by + 14); glEnd();
        glColor3f(1, 0.2f, 0.2f); float ix = bx + 100 + G.board.grindBalance * 90; glBegin(GL_QUADS); glVertex2f(ix - 4, by - 2); glVertex2f(ix + 4, by - 2); glVertex2f(ix + 4, by + 16); glVertex2f(ix - 4, by + 16); glEnd();
        drawText(bx, by - 20, 1.4f, "GRIND BALANCE A/D", 1, 1, 0.3f);
    }
    if (G.board.manual) drawText(g_clientW / 2 - 60, 90, 2.0f, "MANUAL!", 1, 1, 0.3f);
    if (G.replayActive) drawText(g_clientW / 2 - 200, 110, 3.0f, "INSTANT REPLAY", 1, 0.3f, 0.3f);
    if (G.ragdollActive) drawText(g_clientW / 2 - 120, 140, 2.0f, "RAGDOLL! PRESS R", 1, 0.3f, 0.3f);
    glEnable(GL_DEPTH_TEST); glEnable(GL_LIGHTING); glEnable(GL_TEXTURE_2D);
}
static void renderFrame() {
    glViewport(0, 0, g_clientW, g_clientH);
    glClearColor(0.45f, 0.62f, 0.85f, 1.0f);
    glClear(GL_COLOR_BUFFER_BIT | GL_DEPTH_BUFFER_BIT);
    Vec3 focus = G.ragdollActive && !G.skaterRagdoll.parts.empty() ? G.skaterRagdoll.parts[0].pos : G.board.pos;
    if (G.board.ejected && !G.ragdollActive) focus = G.board.freePos;
    float fov = 65;
    Vec3 eye, look;
    if (G.cameraMode == 0) { Vec3 f = forwardFromHeading(G.board.heading); eye = focus - f * 7.5f + Vec3(0, 3.2f, 0); look = focus + f * 3 + Vec3(0, 1.2f, 0); }
    else if (G.cameraMode == 1) { Vec3 f = forwardFromHeading(G.board.heading); eye = focus - f * 3.2f + Vec3(0, 1.1f, 0); look = focus + f * 4 + Vec3(0, 1.0f, 0); fov = 112; }
    else { float a = G.time * 0.45f; eye = focus + Vec3(std::sin(a) * 9, 4.5f, std::cos(a) * 9); look = focus + Vec3(0, 1.2f, 0); }
    glMatrixMode(GL_PROJECTION); Mat4 proj = Mat4::perspective(fov, (float)g_clientW / std::max(1, g_clientH), 0.1f, 300.0f); glLoadMatrixf(proj.m);
    glMatrixMode(GL_MODELVIEW); Mat4 view = Mat4::lookAt(eye, look, {0, 1, 0}); glLoadMatrixf(view.m);
    renderWorld();
    if (G.hudEnabled) renderHUD();
}

// ============================== WINDOW / GL ==============================
static void initGL() {
    glClearColor(0.45f, 0.62f, 0.85f, 1.0f);
    glEnable(GL_DEPTH_TEST); glEnable(GL_TEXTURE_2D); glEnable(GL_LIGHTING);
    glEnable(GL_LIGHT0); glEnable(GL_COLOR_MATERIAL);
    glColorMaterial(GL_FRONT_AND_BACK, GL_DIFFUSE);
    GLfloat amb[] = {0.45f, 0.45f, 0.48f, 1}; GLfloat diff[] = {0.95f, 0.95f, 0.95f, 1}; GLfloat pos[] = {40, 90, 30, 1};
    glLightfv(GL_LIGHT0, GL_AMBIENT, amb); glLightfv(GL_LIGHT0, GL_DIFFUSE, diff); glLightfv(GL_LIGHT0, GL_POSITION, pos);
    glShadeModel(GL_SMOOTH); glDisable(GL_CULL_FACE);
    glMatrixMode(GL_PROJECTION); glLoadIdentity(); glMatrixMode(GL_MODELVIEW); glLoadIdentity();
    glViewport(0, 0, g_clientW, g_clientH);
}
static LRESULT CALLBACK WindowProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
    switch (msg) {
        case WM_KEYDOWN: if (wp < 256 && !GetKeyState((int)wp & 0xFF00)) { g_keys[wp] = true; if (!(lp & (1L << 30))) g_pressed[wp] = true; } return 0;
        case WM_KEYUP: if (wp < 256) g_keys[wp] = false; return 0;
        case WM_SIZE: g_clientW = LOWORD(lp); g_clientH = HIWORD(lp); if (g_clientW > 0 && g_clientH > 0 && g_hdc) glViewport(0, 0, g_clientW, g_clientH); return 0;
        case WM_DESTROY: PostQuitMessage(0); return 0;
        default: return DefWindowProcA(hwnd, msg, wp, lp);
    }
}
static bool initWindow(int w, int h, bool smoke) {
    (void)smoke;
    g_clientW = w; g_clientH = h;
    WNDCLASSA wc{}; wc.lpfnWndProc = WindowProc; wc.hInstance = GetModuleHandleA(nullptr);
    wc.hCursor = LoadCursor(nullptr, IDC_ARROW); wc.lpszClassName = "SkateSplatClass"; wc.hbrBackground = (HBRUSH)GetStockObject(BLACK_BRUSH);
    if (!RegisterClassA(&wc)) { /* may already be registered */ }
    HWND hwnd = CreateWindowExA(0, "SkateSplatClass", "SKATE SPLAT - NYC Waterfront", WS_OVERLAPPEDWINDOW, 80, 40, w, h, nullptr, nullptr, GetModuleHandleA(nullptr), nullptr);
    if (!hwnd) return false;
    g_hwnd = hwnd; ShowWindow(hwnd, SW_SHOW); UpdateWindow(hwnd);
    g_hdc = GetDC(hwnd);
    PIXELFORMATDESCRIPTOR pfd{}; pfd.nSize = sizeof(pfd); pfd.nVersion = 1;
    pfd.dwFlags = PFD_DRAW_TO_WINDOW | PFD_SUPPORT_OPENGL | PFD_DOUBLEBUFFER; pfd.iPixelType = PFD_TYPE_RGBA; pfd.cColorBits = 24; pfd.cDepthBits = 24;
    int fmt = ChoosePixelFormat(g_hdc, &pfd); if (!fmt) return false;
    if (!SetPixelFormat(g_hdc, fmt, &pfd)) return false;
    g_hglrc = wglCreateContext(g_hdc); if (!g_hglrc) return false;
    if (!wglMakeCurrent(g_hdc, g_hglrc)) return false;
    initGL(); initTextures(); initAudio(); resetGame(false);
    timeBeginPeriod(1);
    return true;
}
static void destroyWindow() {
    if (g_hglrc) { wglMakeCurrent(nullptr, nullptr); wglDeleteContext(g_hglrc); g_hglrc = nullptr; }
    shutdownAudio();
    if (g_hdc && g_hwnd) { ReleaseDC(g_hwnd, g_hdc); g_hdc = nullptr; }
    if (g_hwnd) { DestroyWindow(g_hwnd); g_hwnd = nullptr; }
    timeEndPeriod(1);
}
static void drainMessages() {
    MSG msg; while (PeekMessageA(&msg, nullptr, 0, 0, PM_REMOVE)) { TranslateMessage(&msg); DispatchMessageA(&msg); }
}

// ============================== SMOKE TEST ==============================
static bool runSmokeTest() {
    g_smoke = true;
    if (!initWindow(800, 600, true)) { std::printf("SMOKE_FAIL: window\n"); return false; }
    g_rng.seed(12345);
    resetGame(false);
    const int FRAMES = 240; const float DT = 1.0f / 120.0f;
    for (int frame = 0; frame < FRAMES; ++frame) {
        std::memset(g_keys, 0, sizeof(g_keys)); std::memset(g_pressed, 0, sizeof(g_pressed));
        if (frame < 30) { g_keys['W'] = true; }
        else if (frame < 50) { g_keys['W'] = true; if (frame == 30) { g_pressed[VK_SPACE] = true; g_keys[VK_SPACE] = true; } if (frame == 40) g_pressed['1'] = true; }
        else if (frame < 90) {
            if (frame == 50) { G.board.pos = {-28, 0.12f, -3}; G.board.vel = {0, 0, -12}; G.board.heading = PI_F; G.board.grounded = true; G.board.airborne = false; }
            g_keys['W'] = true;
        }
        else if (frame < 110) { if (frame == 90) bail("SMOKE TEST BAIL", 12.0f); }
        else if (frame < 140) {
            if (frame == 100 && G.ragdollActive) {
                breakConstraint(G.skaterRagdoll, 2, &G.damageLog, &G.bonesBroken, &G.health);
                spawnBloodBurst(Vec3(-28, 1.0f, -10), Vec3(0, 2, 0), 40, 8.0f);
                stampBloodDecal(Vec3(-28, 0.05f, -10), {0, 1, 0}, 1.2f, 1);
                stampBloodDecal(Vec3(-27, 0.05f, -9), {0, 1, 0}, 0.5f, 0);
                spawnGib(Vec3(-28, 1.0f, -10), Vec3(0, 4, 0));
            }
        }
        else if (frame < 180) {
            if (frame == 140) { resetBoardOnly(); G.board.pos = {5, 1.15f, -8}; G.board.vel = {8, 0, 0}; G.board.heading = PI_F / 2; G.board.grounded = false; G.board.airborne = true; }
            g_keys['D'] = true;
        }
        else { g_keys['W'] = true; }
        for (int sub = 0; sub < 4; ++sub) stepPhysics(DT);
        std::memset(g_pressed, 0, sizeof(g_pressed));
        renderFrame();
        if (g_hdc) SwapBuffers(g_hdc);
        drainMessages();
    }
    bool ok = (g_statDecals > 0) && (g_statBrokenJoints > 0) && (g_statBlood > 0) && (g_statOllies > 0) && (g_statGrinds > 0) && (g_statBails > 0) && (g_decals.size() > 0);
    if (ok) std::printf("SMOKE_OK\n"); else std::printf("SMOKE_FAIL decals=%d broken=%d blood=%d ollies=%d grinds=%d bails=%d decalVec=%zu\n", g_statDecals, g_statBrokenJoints, g_statBlood, g_statOllies, g_statGrinds, g_statBails, g_decals.size());
    std::fflush(stdout);
    destroyWindow();
    return ok;
}

int main(int argc, char** argv) {
    for (int i = 1; i < argc; ++i) if (std::string(argv[i]) == "--smoke-test") return runSmokeTest() ? 0 : 1;
    if (!initWindow(1024, 640, false)) { std::printf("Failed to create window\n"); return 1; }
    MSG msg;
    DWORD lastTick = timeGetTime(); float accumulator = 0.0f; const float DT = 1.0f / 120.0f;
    bool quit = false;
    while (!quit) {
        while (PeekMessageA(&msg, nullptr, 0, 0, PM_REMOVE)) { if (msg.message == WM_QUIT) quit = true; TranslateMessage(&msg); DispatchMessageA(&msg); }
        if (quit) break;
        DWORD now = timeGetTime(); float dt = std::min(0.1f, (float)(now - lastTick) / 1000.0f); lastTick = now;
        float timescale = G.replayActive ? 0.12f : 1.0f;
        accumulator += dt * timescale;
        int steps = 0;
        while (accumulator >= DT && steps < 12) { stepPhysics(DT); accumulator -= DT; ++steps; }
        std::memset(g_pressed, 0, sizeof(g_pressed));
        ++G.frames; G.fpsTimer += dt;
        if (G.fpsTimer >= 0.5f) { G.fps = G.frames / std::max(0.001f, G.fpsTimer); G.frames = 0; G.fpsTimer = 0; }
        renderFrame();
        if (g_hdc) SwapBuffers(g_hdc);
    }
    destroyWindow();
    return 0;
}
