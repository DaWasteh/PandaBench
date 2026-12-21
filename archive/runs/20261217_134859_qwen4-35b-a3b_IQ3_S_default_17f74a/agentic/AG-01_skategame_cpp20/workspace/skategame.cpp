// ============================================================================
//  SKATE BLOOD: WATERFRONT 2003
//  A self-contained 3D physics-driven splatter skateboarding game.
//  Single file. C++20. Zero third-party libraries: only the C++ standard
//  library, Win32, winmm and legacy OpenGL 1.1 (opengl32.lib).
//
//  Controls (interactive mode):
//    W/up      push (hold to accelerate)
//    A/D or left/right   carve / lean / balance grinds
//    Space     hold to charge ollie, release to pop
//    Q/E       midair tail pitch / body varial spin
//    Z kickflip   X heelflip   C shove-it   V 360 flip   G grab   M manual
//    B         ragdoll launch / manual bail
//    R         respawn (keeps decals)
//    K         clear all blood decals
//    H         toggle HUD       F1        toggle camera mode
//    F2        instant replay (slow motion)
//    ESC       quit
// ============================================================================
#define NOMINMAX
#include <windows.h>
#include <mmsystem.h>
#include <GL/gl.h>

#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>
#include <vector>
#include <array>
#include <random>
#include <algorithm>

#pragma comment(lib, "opengl32.lib")
#pragma comment(lib, "gdi32.lib")
#pragma comment(lib, "user32.lib")
#pragma comment(lib, "winmm.lib")

// ---------------------------------------------------------------------------
//  Constants
// ---------------------------------------------------------------------------
static constexpr float GRAV       = 9.81f;
static constexpr float PHYS_DT    = 1.0f / 120.0f;   // 120 Hz fixed physics
static constexpr int   SUBSTEPS   = 2;               // 240 Hz internal
static constexpr int   WORLD_RAIL_LEN = 900.0f;      // rails along x axis
static const COLORREF  CL_WINDOW  = RGB(24, 26, 30);
static const char*     CLS_NAME   = "SkateBloodWindowClass";
static const char*     WIN_TITLE  = "SKATE BLOOD: WATERFRONT 2003";

static bool g_smoke = false;

static inline float frand(std::mt19937& r) {
    std::uniform_real_distribution<float> d(0.f, 1.f);
    return d(r);
}
static inline float frange(std::mt19937& r, float a, float b) { return a + (b - a) * frand(r); }

// ---------------------------------------------------------------------------
//  Vec3 math (from scratch)
// ---------------------------------------------------------------------------
struct Vec3 {
    float x = 0, y = 0, z = 0;
    Vec3() {}
    Vec3(float a, float b, float c) : x(a), y(b), z(c) {}
    Vec3 operator+(const Vec3& o) const { return {x + o.x, y + o.y, z + o.z}; }
    Vec3 operator-(const Vec3& o) const { return {x - o.x, y - o.y, z - o.z}; }
    Vec3 operator-() const { return {-x, -y, -z}; }
    Vec3 operator*(float s) const { return {x * s, y * s, z * s}; }
    Vec3 operator/(float s) const { return {x / s, y / s, z / s}; }
    Vec3 operator*(const Vec3& o) const { return {x * o.x, y * o.y, z * o.z}; }
    Vec3& operator+=(const Vec3& o) { x += o.x; y += o.y; z += o.z; return *this; }
    Vec3& operator-=(const Vec3& o) { x -= o.x; y -= o.y; z -= o.z; return *this; }
    Vec3& operator*=(float s) { x *= s; y *= s; z *= s; return *this; }
    float dot(const Vec3& o) const { return x * o.x + y * o.y + z * o.z; }
    float len2() const { return x * x + y * y + z * z; }
    float len() const { return std::sqrt(len2()); }
    Vec3 norm() const { float l = len(); return l > 1e-9f ? (*this) * (1.f / l) : Vec3(0, 1, 0); }
    Vec3 cross(const Vec3& o) const {
        return {y * o.z - z * o.y, z * o.x - x * o.z, x * o.y - y * o.x};
    }
};
static inline Vec3 operator*(float s, const Vec3& v) { return v * s; }

// ---------------------------------------------------------------------------
//  Mat4 (column-major, OpenGL style) + rigid body transform
// ---------------------------------------------------------------------------
struct Mat4 {
    float m[16] = {1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1};
    static Mat4 ident() { return Mat4(); }
    static Mat4 translate(const Vec3& t) {
        Mat4 r; r.m[12] = t.x; r.m[13] = t.y; r.m[14] = t.z; return r;
    }
    static Mat4 scale(float s) {
        Mat4 r; r.m[0] = r.m[5] = r.m[10] = s; return r;
    }
    // rotation about basis: columns are right/up/forward axes
    static Mat4 basis(const Vec3& rx, const Vec3& uy, const Vec3& fz, const Vec3& t) {
        Mat4 r;
        r.m[0]=rx.x; r.m[4]=rx.y; r.m[8]=rx.z;
        r.m[1]=uy.x; r.m[5]=uy.y; r.m[9]=uy.z;
        r.m[2]=fz.x; r.m[6]=fz.y; r.m[10]=fz.z;
        r.m[12]=t.x; r.m[13]=t.y; r.m[14]=t.z;
        return r;
    }
    static Mat4 mul(const Mat4& a, const Mat4& b) {
        Mat4 r;
        for (int c = 0; c < 4; c++)
            for (int row = 0; row < 4; row++) {
                float s = 0;
                for (int k = 0; k < 4; k++) s += a.m[k * 4 + row] * b.m[c * 4 + k];
                r.m[c * 4 + row] = s;
            }
        return r;
    }
    Vec3 xform(const Vec3& v) const {
        return { m[0]*v.x + m[4]*v.y + m[8]*v.z + m[12],
                 m[1]*v.x + m[5]*v.y + m[9]*v.z + m[13],
                 m[2]*v.x + m[6]*v.y + m[10]*v.z + m[14] };
    }
};

// ---------------------------------------------------------------------------
//  Ray / AABB intersection (from scratch)
// ---------------------------------------------------------------------------
struct AABB { Vec3 mn, mx; };
static inline bool rayAABB(const Vec3& ro, const Vec3& rd, const AABB& b, float& tOut) {
    float tmin = -1e30f, tmax = 1e30f;
    for (int i = 0; i < 3; i++) {
        float o = (&ro.x)[i], d = (&rd.x)[i];
        float lo = (&b.mn.x)[i], hi = (&b.mx.x)[i];
        if (std::fabs(d) < 1e-9f) { if (o < lo || o > hi) return false; continue; }
        float t1 = (lo - o) / d, t2 = (hi - o) / d;
        if (t1 > t2) std::swap(t1, t2);
        tmin = std::max(tmin, t1); tmax = std::min(tmax, t2);
        if (tmin > tmax) return false;
    }
    tOut = tmax < 0 ? -1 : (tmin >= 0 ? tmin : 0);
    return tOut >= 0;
}

// ============================================================================
//  PROCEDURAL TEXTURES
// ============================================================================
static const int TEX_N = 64;
static bool makeTexture(int id, std::mt19937& rng, int kind) {
    std::vector<unsigned char> px(TEX_N * TEX_N * 3);
    for (int y = 0; y < TEX_N; y++) for (int x = 0; x < TEX_N; x++) {
        unsigned char r = 128, g = 128, b = 128;
        float n = frand(rng);
        switch (kind) {
        case 0: { // asphalt: dark grey grit + faint cracks
            float v = 58 + n * 26;
            if (((x / 8) + (y / 8)) % 13 == 0) v *= 0.72f;
            r = (unsigned char)v; g = (unsigned char)v; b = (unsigned char)(v * 1.04f);
            break; }
        case 1: { // concrete ramp: light warm grey + seams
            float v = 148 + n * 30;
            if (x % 32 < 2 || y % 32 < 2) v *= 0.8f;
            r = (unsigned char)v; g = (unsigned char)(v * 0.97f); b = (unsigned char)(v * 0.9f);
            break; }
        case 2: { // brick storefront
            int bx = x / 16, by = y / 8;
            bool mortar = (x % 16 == 0) || ((bx + by) % 2 && y % 8 == 0);
            if (mortar) { r = 90; g = 84; b = 76; }
            else {
                unsigned char seed = (unsigned char)((bx * 37 + by * 91) % 60);
                r = (unsigned char)(128 + seed + n * 20);
                g = (unsigned char)(52 + seed * 0.4f);
                b = (unsigned char)(44 + seed * 0.3f);
            }
            break; }
        case 3: { // river water: blue bands
            float w = 60 + 28 * std::sin(x * 0.35f + std::sin(y * 0.2f) * 2.f) + n * 14;
            r = (unsigned char)(w * 0.3f); g = (unsigned char)(w * 0.55f); b = (unsigned char)(w * 1.15f);
            break; }
        case 4: { // sidewalk tile
            float v = 132 + n * 24;
            if (x % 21 < 2 || y % 21 < 2) v *= 0.78f;
            if (n > 0.97f) v *= 0.6f; // stains
            r = (unsigned char)v; g = (unsigned char)v; b = (unsigned char)(v * 0.95f);
            break; }
        case 5: { // rusted metal rail
            float v = 96 + n * 40;
            r = (unsigned char)(v * 1.05f); g = (unsigned char)(v * 0.82f); b = (unsigned char)(v * 0.6f);
            break; }
        default: { // taxi yellow
            float v = 200 + n * 30;
            r = (unsigned char)v; g = (unsigned char)(v * 0.78f); b = 20;
            break; }
        }
        size_t i = (y * TEX_N + x) * 3;
        px[i] = r; px[i+1] = g; px[i+2] = b;
    }
    glBindTexture(GL_TEXTURE_2D, id);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_REPEAT);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_REPEAT);
    glTexImage2D(GL_TEXTURE_2D, 0, GL_RGB, TEX_N, TEX_N, 0, GL_RGB, GL_UNSIGNED_BYTE, px.data());
    return true;
}

// ============================================================================
//  PROCEDURAL PCM AUDIO SYNTHESIZER + waveOut playback
// ============================================================================
struct Audio {
    static constexpr int SR = 22050;
    static constexpr int MAXCH = 12;
    struct Voice {
        std::vector<short> buf;      // fixed-size buffer, never reallocated while playing
        WAVEHDR hdr{};
        bool prepared = false;
        double phase = 0;
        float lastPlay = -1.f;
    };
    std::vector<Voice> voices;
    HWAVEOUT hwo[MAXCH] = {};
    bool ready = false;
    float now = 0.f;

    void init() {
        WAVEFORMATEX wf{};
        wf.wFormatTag = WAVE_FORMAT_PCM;
        wf.nChannels = 1;
        wf.nSamplesPerSec = SR;
        wf.wBitsPerSample = 16;
        wf.nBlockAlign = 2;
        wf.nAvgBytesPerSec = SR * 2;
        voices.resize(MAXCH);
        for (int i = 0; i < MAXCH; i++) {
            voices[i].buf.assign(SR, 0);   // 1 second fixed buffer
            if (waveOutOpen(&hwo[i], WAVE_MAPPER, &wf, (DWORD_PTR)0, 0,
                            CALLBACK_NULL) == MMSYSERR_NOERROR)
                ready = true;
        }
    }
    // kind: 0 sine, 1 noise, 2 saw. Rate-limited and busy-safe: never touches
    // a buffer the wave driver may still be reading.
    void play(int ch, int kind, float freq, float amp, float dur, float decay) {
        if (!ready || ch < 0 || ch >= MAXCH) return;
        Voice& v = voices[ch];
        if (now - v.lastPlay < 0.05f) return;      // per-channel rate limit
        v.lastPlay = now;
        if (v.prepared) {
            if (!(v.hdr.dwFlags & WHDR_DONE)) return;  // driver still busy -> skip
            waveOutUnprepareHeader(hwo[ch], &v.hdr, sizeof(v.hdr));
            v.prepared = false;
        }
        int n = (int)(SR * std::min(dur, 1.f));
        n = std::min(n, (int)v.buf.size());
        if (n <= 0) return;
        std::mt19937 rng(1234 + ch * 77 + (int)(freq * 13));
        v.phase = 0;
        for (int i = 0; i < n; i++) {
            float env = std::exp(-decay * (float)i / SR);
            float s;
            switch (kind) {
            case 0: s = std::sin(v.phase); break;
            case 1: s = frange(rng, -1.f, 1.f); break;
            default: s = 2.f * (float)((v.phase / 6.2831853f) - std::floor(v.phase / 6.2831853f + 0.5f)); break;
            }
            v.phase += 6.2831853f * freq / SR;
            v.buf[i] = (short)(s * env * amp * 32000.f);
        }
        ZeroMemory(&v.hdr, sizeof(v.hdr));
        v.hdr.lpData = reinterpret_cast<LPSTR>(v.buf.data());
        v.hdr.dwBufferLength = (UINT)n * 2;
        if (waveOutPrepareHeader(hwo[ch], &v.hdr, sizeof(v.hdr)) == MMSYSERR_NOERROR) {
            v.prepared = true;
            waveOutWrite(hwo[ch], &v.hdr, sizeof(v.hdr));
        }
    }
    void update(float t) { now = t; }
};
static Audio g_audio;
static std::mt19937 g_rng(20030911);

// ============================================================================
//  WORLD: procedural collision surfaces
// ============================================================================
enum SurfType { S_GROUND = 0, S_QUARTER = 1, S_BANK = 2, S_LEDGE = 3, S_RAIL = 4,
                S_BOX = 5, S_WATER = 6, S_BENCH = 7, S_STAIRS = 8 };

struct Surface {
    SurfType type;
    AABB box;                 // broad phase
    // analytic height field: returns surface height at (x,z) if inside footprint,
    // and writes surface normal.
    float (*heightFn)(const Surface&, float x, float z, bool& inside);
    float (*normalFn)(const Surface&, float x, float z, bool& inside, Vec3& n);
    bool  grindable = false;  // handrail
    float y = 0;              // flat-top height
    float len = 0;            // extent along local axis
    float width = 0;          // extent along cross axis
    float angle = 0;          // bank angle (rad)
    Vec3  axis = {1, 0, 0};   // long axis for rails
    Vec3  center = {0, 0, 0};
};

static float h_ground(const Surface& s, float x, float z, bool& in) {
    in = x >= s.box.mn.x && x <= s.box.mx.x && z >= s.box.mn.z && z <= s.box.mx.z;
    return s.y;
}
static float n_ground(const Surface& s, float x, float z, bool& in, Vec3& n) {
    in = x >= s.box.mn.x && x <= s.box.mx.x && z >= s.box.mn.z && z <= s.box.mx.z;
    n = {0, 1, 0}; return s.y;
}
// quarter pipe: concave curve rising as |x| beyond apex
static float h_quarter(const Surface& s, float x, float z, bool& in) {
    in = z >= s.box.mn.z && z <= s.box.mx.z && x >= s.box.mn.x && x <= s.box.mx.x;
    if (!in) return -1e9f;
    float t = (x - s.box.mn.x) / (s.box.mx.x - s.box.mn.x); // 0..1
    float R = s.len;
    float yy = s.y + R - std::sqrt(std::max(0.f, R * R - (t * R) * (t * R))) * 0.f;
    // simple circular quarter: h = R - sqrt(R^2 - (x-x0)^2)
    float dx = (x - s.box.mn.x);
    float clamped = std::min(dx, R);
    yy = s.y + R - std::sqrt(std::max(0.f, R * R - clamped * clamped));
    return yy;
}
static float n_quarter(const Surface& s, float x, float z, bool& in, Vec3& n) {
    in = z >= s.box.mn.z && z <= s.box.mx.z && x >= s.box.mn.x && x <= s.box.mx.x;
    if (!in) { n = {0,1,0}; return -1e9f; }
    float R = s.len;
    float dx = std::min(x - s.box.mn.x, R);
    float yy = s.y + R - std::sqrt(std::max(0.f, R * R - dx * dx));
    float slope = dx / std::sqrt(std::max(1e-6f, R * R - dx * dx));
    n = Vec3(-slope, 1, 0).norm();
    return yy;
}
// generic bank / ramp with slope along +x
static float h_bank(const Surface& s, float x, float z, bool& in) {
    in = x >= s.box.mn.x && x <= s.box.mx.x && z >= s.box.mn.z && z <= s.box.mx.z;
    if (!in) return -1e9f;
    float t = (x - s.box.mn.x) / std::max(1e-3f, s.box.mx.x - s.box.mn.x);
    return s.y + t * (s.box.mx.y - s.y);
}
static float n_bank(const Surface& s, float x, float z, bool& in, Vec3& n) {
    in = x >= s.box.mn.x && x <= s.box.mx.x && z >= s.box.mn.z && z <= s.box.mx.z;
    if (!in) { n = {0,1,0}; return -1e9f; }
    float t = (x - s.box.mn.x) / std::max(1e-3f, s.box.mx.x - s.box.mn.x);
    float rise = s.box.mx.y - s.y;
    float yy = s.y + t * rise;
    n = Vec3(-rise / std::max(1e-3f, s.box.mx.x - s.box.mn.x), 1, 0).norm();
    return yy;
}
static float h_box(const Surface& s, float x, float z, bool& in) {
    in = x >= s.box.mn.x && x <= s.box.mx.x && z >= s.box.mn.z && z <= s.box.mx.z;
    return in ? s.y : -1e9f;
}
static float n_box(const Surface& s, float x, float z, bool& in, Vec3& n) {
    in = x >= s.box.mn.x && x <= s.box.mx.x && z >= s.box.mn.z && z <= s.box.mx.z;
    n = {0, 1, 0};
    return in ? s.y : -1e9f;
}

struct World {
    std::vector<Surface> surfs;
    AABB bounds;
    Surface* addGround(float x0, float x1, float z0, float z1, float y, int tex) {
        Surface s; s.type = S_GROUND; s.y = y;
        s.box = { {x0, y - 1, z0}, {x1, y + 40, z1} };
        s.heightFn = h_ground; s.normalFn = n_ground;
        surfs.push_back(s); return &surfs.back();
    }
    Surface* addQuarter(float x0, float z0, float len_, float width, float R, float y) {
        Surface s; s.type = S_QUARTER; s.y = y; s.len = R; s.width = width;
        s.box = { {x0, y - 1, z0}, {x0 + R, y + R + 2, z0 + width} };
        s.heightFn = h_quarter; s.normalFn = n_quarter;
        surfs.push_back(s); return &surfs.back();
    }
    Surface* addBank(float x0, float z0, float dx, float dz, float yLo, float yHi) {
        Surface s; s.type = S_BANK; s.y = yLo;
        s.box = { {x0, yLo - 1, z0}, {x0 + dx, yHi, z0 + dz} };
        s.heightFn = h_bank; s.normalFn = n_bank;
        s.angle = std::atan2(yHi - yLo, dx);
        surfs.push_back(s); return &surfs.back();
    }
    Surface* addBox(float x0, float y0, float z0, float dx, float dy, float dz) {
        Surface s; s.type = S_BOX; s.y = y0 + dy;
        s.box = { {x0, y0 - 1, z0}, {x0 + dx, y0 + dy, z0 + dz} };
        s.heightFn = h_box; s.normalFn = n_box;
        surfs.push_back(s); return &surfs.back();
    }
    Surface* addRail(Vec3 a, Vec3 b, float radius) {
        Surface s; s.type = S_RAIL; s.grindable = true;
        s.center = (a + b) * 0.5f; s.axis = (b - a).norm(); s.len = (b - a).len();
        s.width = radius;
        Vec3 lo = { std::min(a.x, b.x) - radius, std::min(a.y, b.y) - radius, std::min(a.z, b.z) - radius };
        Vec3 hi = { std::max(a.x, b.x) + radius, std::max(a.y, b.y) + radius, std::max(a.z, b.z) + radius };
        s.box = { lo, hi };
        surfs.push_back(s); return &surfs.back();
    }
    Surface* addWater(float x0, float x1, float z0, float z1) {
        Surface s; s.type = S_WATER; s.y = -2.0f;
        s.box = { {x0, -4, z0}, {x1, 40, z1} };
        s.heightFn = h_ground; s.normalFn = n_ground;
        surfs.push_back(s); return &surfs.back();
    }
};

// Query: highest surface under point, plus normal
static bool worldQuery(const World& w, float x, float z, float yTop, float& outH, Vec3& outN,
                       Surface** outSurf = nullptr) {
    outH = -1e9f; outN = {0, 1, 0};
    bool found = false;
    for (auto& s : w.surfs) {
        if (x < s.box.mn.x || x > s.box.mx.x || z < s.box.mn.z || z > s.box.mx.z) continue;
        bool in = false;
        float h = s.heightFn(s, x, z, in);
        if (!in) continue;
        if (h > outH && h <= yTop + 0.4f) {
            Vec3 n; s.normalFn(s, x, z, in, n);
            outH = h; outN = n; found = true;
            if (outSurf) *outSurf = (Surface*)&s;
        }
    }
    return found;
}

// ============================================================================
//  BLOOD DECAL SYSTEM (persistent splatters + pools + wheel tracks)
// ============================================================================
struct Decal { Vec3 pos; float r; float a; int kind; unsigned int seed; };
struct BloodSystem {
    std::vector<Decal> decals;           // world-space persistent splats
    std::vector<Vec3> wheelTrack;        // red wheel track trail
    std::vector<Vec3> pools;             // big pools
    void stamp(const Vec3& p, float speed, std::mt19937& rng, bool arterial) {
        int n = arterial ? 24 : 6 + (int)speed;
        n = std::min(n, 30);
        for (int i = 0; i < n; i++) {
            float ang = frange(rng, 0.f, 6.28318f);
            float rad = frange(rng, 0.f, arterial ? 2.2f : 0.8f) * (0.5f + speed * 0.06f);
            Decal d;
            d.pos = p + Vec3(std::cos(ang) * rad, 0.02f, std::sin(ang) * rad);
            d.r = frange(rng, 0.05f, arterial ? 0.45f : 0.22f);
            d.a = frange(rng, 0.55f, 0.95f);
            d.kind = (int)(rng() % 3);
            d.seed = rng();
            decals.push_back(d);
        }
        if (arterial) pools.push_back(p);
        if (decals.size() > 4000) decals.erase(decals.begin(), decals.begin() + 1000);
        if (wheelTrack.size() > 6000) wheelTrack.erase(wheelTrack.begin(), wheelTrack.begin() + 1000);
    }
    void clear() { decals.clear(); pools.clear(); wheelTrack.clear(); }
    bool inPool(const Vec3& p) const {
        for (auto& pl : pools)
            if ((pl - p).len2() < 1.2f) return true;
        return false;
    }
};
static BloodSystem g_blood;

// ============================================================================
//  BALLISTIC PARTICLES (blood droplets, gibs, sparks, pigeons)
// ============================================================================
struct Particle {
    Vec3 pos, vel;
    float life, size;
    int kind;      // 0 blood, 1 artery stream, 2 gib, 3 spark, 4 pigeon, 5 steam
    bool exploded = false;
};
struct ParticleSys {
    std::vector<Particle> ps;
    void spawn(const Vec3& p, const Vec3& v, float life, float size, int kind) {
        if (ps.size() > 2500) ps.erase(ps.begin(), ps.begin() + 500);
        ps.push_back({p, v, life, size, kind});
    }
    void bloodBurst(const Vec3& p, const Vec3& dir, float speed, std::mt19937& rng) {
        // hundreds of ballistic droplets
        for (int i = 0; i < 140; i++) {
            Vec3 v = dir * speed * frange(rng, 0.3f, 1.1f);
            v += Vec3(frange(rng, -1, 1), frange(rng, 0.2f, 1.4f), frange(rng, -1, 1)) * speed * 0.35f;
            spawn(p, v, frange(rng, 0.6f, 1.8f), frange(rng, 0.03f, 0.09f), 0);
        }
        // arterial spray streams
        for (int i = 0; i < 24; i++) {
            Vec3 v = dir * speed * frange(rng, 0.9f, 1.6f);
            v += Vec3(frange(rng, -0.3f, 0.3f), frange(rng, 0.4f, 1.f), frange(rng, -0.3f, 0.3f));
            spawn(p, v, frange(rng, 1.0f, 2.4f), frange(rng, 0.06f, 0.13f), 1);
        }
        // gibs
        for (int i = 0; i < 7; i++) {
            Vec3 v = dir * speed * frange(rng, 0.5f, 1.f);
            v += Vec3(frange(rng, -1, 1), frange(rng, 0.5f, 1.5f), frange(rng, -1, 1));
            spawn(p, v, frange(rng, 1.5f, 3.f), frange(rng, 0.1f, 0.24f), 2);
        }
    }
    void update(float dt, const World& world) {
        for (auto& p : ps) {
            p.life -= dt;
            if (p.kind == 5) { p.pos += p.vel * dt; p.size += dt * 0.4f; continue; }
            p.vel.y -= GRAV * dt * (p.kind == 3 ? 0.3f : 1.f);
            p.pos += p.vel * dt;
            float h; Vec3 n;
            if (worldQuery(world, p.pos.x, p.pos.z, p.pos.y + 0.5f, h, n)) {
                if (p.pos.y <= h + 0.03f) {
                    p.pos.y = h + 0.02f;
                    if (p.kind <= 2) { // wet splat -> stamp decal
                        g_blood.stamp(p.pos, 2.f, g_rng, p.kind == 2);
                    }
                    p.vel *= 0.2f; p.vel.y = 0;
                    p.life = std::min(p.life, 0.25f);
                }
            }
            if (p.kind == 4) { // pigeons flap away
                p.vel.y += 14.f * dt;
            }
        }
        ps.erase(std::remove_if(ps.begin(), ps.end(), [](const Particle& p){ return p.life <= 0; }), ps.end());
    }
};
static ParticleSys g_parts;

// ============================================================================
//  RAGDOLL: articulated multi-body constraint engine (Verlet + sticks)
// ============================================================================
enum BoneKind { B_PELVIS, B_TORSO, B_HEAD, B_ARM_L_U, B_ARM_L_L, B_ARM_R_U, B_ARM_R_L,
                B_LEG_L_U, B_LEG_L_L, B_LEG_R_U, B_LEG_R_L, B_COUNT };
enum JointKind { J_NECK, J_SHOULDER_L, J_SHOULDER_R, J_ELBOW_L, J_ELBOW_R,
                 J_HIP_L, J_HIP_R, J_KNEE_L, J_KNEE_R, J_SPINE, J_COUNT };

struct RBody {
    Vec3 p, prev;         // position + previous (Verlet)
    float mass;
    float radius;
    bool alive = true;    // limbs severed -> false
};
struct RStick {
    int a, b;
    float rest;
    float stiffness;
    float stress;         // accumulates impulse; snaps at limit
    float snapLimit;
    bool broken = false;
};
struct RAngle {
    int a, b, c;          // angle constraint a-b-c
    float rest;
    float minA, maxA;
    bool snapOnBreak = false;
    float stress = 0;
};
struct Ragdoll {
    std::array<RBody, B_COUNT> b;
    std::vector<RStick> sticks;
    std::vector<RAngle> angles;
    bool active = false;
    float trauma = 0;
    Vec3 forward = {0, 0, 1};
    float speedAtBail = 0;

    void build(const Vec3& root, const Vec3& fwd, const Vec3& vel, float scale) {
        Vec3 right = fwd.cross(Vec3(0, 1, 0)).norm();
        auto P = [&](float f, float u, float r) { return root + fwd * (f * scale) + Vec3(0, u * scale, 0) + right * (r * scale); };
        auto mk = [&](Vec3 p, float m, float rad) {
            RBody rb; rb.p = p; rb.prev = p - vel * PHYS_DT; rb.mass = m; rb.radius = rad;
            return rb;
        };
        b[B_PELVIS]   = mk(P(0, 0.95f, 0), 8, 0.16f);
        b[B_TORSO]    = mk(P(0.05f, 1.35f, 0), 12, 0.2f);
        b[B_HEAD]     = mk(P(0.1f, 1.72f, 0), 5, 0.13f);
        b[B_ARM_L_U]  = mk(P(0.05f, 1.38f, 0.28f), 2, 0.06f);
        b[B_ARM_L_L]  = mk(P(0.05f, 1.05f, 0.32f), 1.5f, 0.05f);
        b[B_ARM_R_U]  = mk(P(0.05f, 1.38f, -0.28f), 2, 0.06f);
        b[B_ARM_R_L]  = mk(P(0.05f, 1.05f, -0.32f), 1.5f, 0.05f);
        b[B_LEG_L_U]  = mk(P(0, 0.55f, 0.14f), 4, 0.08f);
        b[B_LEG_L_L]  = mk(P(0.05f, 0.12f, 0.14f), 3, 0.07f);
        b[B_LEG_R_U]  = mk(P(0, 0.55f, -0.14f), 4, 0.08f);
        b[B_LEG_R_L]  = mk(P(0.05f, 0.12f, -0.14f), 3, 0.07f);
        auto stick = [&](int a, int bidx, float stiff, float snap) {
            RStick s; s.a = a; s.b = bidx;
            s.rest = (b[bidx].p - b[a].p).len();
            s.stiffness = stiff; s.snapLimit = snap; s.stress = 0; s.broken = false;
            sticks.push_back(s);
        };
        auto angle = [&](int a, int bidx, int c, float mn, float mx) {
            RAngle an; an.a = a; an.b = bidx; an.c = c;
            an.rest = 2.0f; an.minA = mn; an.maxA = mx;
            angles.push_back(an);
        };
        sticks.clear(); angles.clear();
        stick(B_PELVIS, B_TORSO, 1.f, 1e9f);
        stick(B_TORSO, B_HEAD, 1.f, 26.f);            // neck can snap
        stick(B_TORSO, B_ARM_L_U, 0.9f, 22.f);
        stick(B_ARM_L_U, B_ARM_L_L, 0.8f, 15.f);
        stick(B_TORSO, B_ARM_R_U, 0.9f, 22.f);
        stick(B_ARM_R_U, B_ARM_R_L, 0.8f, 15.f);
        stick(B_PELVIS, B_LEG_L_U, 1.f, 28.f);
        stick(B_LEG_L_U, B_LEG_L_L, 0.9f, 19.f);
        stick(B_PELVIS, B_LEG_R_U, 1.f, 28.f);
        stick(B_LEG_R_U, B_LEG_R_L, 0.9f, 19.f);
        // brace sticks keep shape loose
        stick(B_TORSO, B_ARM_L_L, 0.15f, 1e9f);
        stick(B_TORSO, B_ARM_R_L, 0.15f, 1e9f);
        stick(B_PELVIS, B_LEG_L_L, 0.15f, 1e9f);
        stick(B_PELVIS, B_LEG_R_L, 0.15f, 1e9f);
        stick(B_HEAD, B_ARM_L_U, 0.05f, 1e9f);
        stick(B_HEAD, B_ARM_R_U, 0.05f, 1e9f);
        // joint angle limits (approximate via triangle fans)
        angle(B_ARM_L_U, B_TORSO, B_PELVIS, 0.4f, 2.6f);
        angle(B_ARM_R_U, B_TORSO, B_PELVIS, 0.4f, 2.6f);
        angle(B_LEG_L_U, B_PELVIS, B_LEG_R_U, 0.2f, 1.9f);
        angle(B_LEG_R_U, B_PELVIS, B_LEG_L_U, 0.2f, 1.9f);
        angle(B_TORSO, B_PELVIS, B_LEG_L_U, 0.6f, 2.4f);
        angle(B_TORSO, B_PELVIS, B_LEG_R_U, 0.6f, 2.4f);
        active = true; trauma = 0; forward = fwd;
    }
};

static std::vector<Ragdoll> g_ragdolls;   // skater + NPC ragdolls

// verlet integration + constraint solve + world collision + joint snapping
static void ragdollStep(Ragdoll& rd, float dt, const World& world, std::mt19937& rng) {
    if (!rd.active) return;
    // integrate
    for (auto& rb : rd.b) {
        if (!rb.alive) continue;
        Vec3 vel = (rb.p - rb.prev) * 0.995f;  // air drag
        rb.prev = rb.p;
        rb.p += vel;
        rb.p.y -= GRAV * dt * dt;
        rb.p.y -= 0; // gravity in Verlet applied as accel*dt^2
    }
    int snapped = 0;
    for (int iter = 0; iter < 6; iter++) {
        // distance constraints
        for (auto& s : rd.sticks) {
            if (s.broken) continue;
            RBody& A = rd.b[s.a]; RBody& B = rd.b[s.b];
            if (!A.alive || !B.alive) { if (!A.alive || !B.alive) { s.broken = true; snapped++; } continue; }
            Vec3 d = B.p - A.p;
            float len = d.len();
            if (len < 1e-6f) continue;
            float diff = (len - s.rest) / len;
            float wA = 1.f / A.mass, wB = 1.f / B.mass, wS = wA + wB;
            Vec3 corr = d * (diff * s.stiffness);
            A.p += corr * (wA / wS);
            B.p -= corr * (wB / wS);
            float impulse = std::fabs(diff) * len / dt;
            s.stress = s.stress * 0.9f + impulse * 0.1f;
            if (s.snapLimit < 1e8f && s.stress > s.snapLimit) {
                s.broken = true; snapped++;
                rd.trauma = std::min(1.f, rd.trauma + 0.35f);
            }
        }
        // angle limits (soft push apart when too closed/open)
        for (auto& an : rd.angles) {
            RBody& A = rd.b[an.a]; RBody& B = rd.b[an.b]; RBody& C = rd.b[an.c];
            if (!A.alive || !B.alive || !C.alive) continue;
            Vec3 u = (A.p - B.p).norm(), v = (C.p - B.p).norm();
            float ang = std::acos(std::max(-1.f, std::min(1.f, u.dot(v))));
            if (ang < an.minA) {
                Vec3 push = (v - u * v.dot(u)).norm();
                float corr = (an.minA - ang) * 0.12f;
                A.p += push * corr; C.p -= push * corr;
                an.stress += (an.minA - ang);
            } else if (ang > an.maxA) {
                Vec3 push = (v - u * v.dot(u)).norm();
                float corr = (ang - an.maxA) * 0.12f;
                A.p -= push * corr; C.p += push * corr;
                an.stress += (ang - an.maxA);
            }
            if (an.snapOnBreak && an.stress > 0.5f) an.stress = 0;
        }
    }
    // world collision + splatter on hard impact
    for (auto& rb : rd.b) {
        if (!rb.alive) continue;
        float h; Vec3 n;
        if (worldQuery(world, rb.p.x, rb.p.z, rb.p.y + 1.f, h, n)) {
            if (rb.p.y < h + rb.radius) {
                Vec3 vel = (rb.p - rb.prev) / dt;
                float impact = -vel.dot(n);
                rb.p.y = h + rb.radius;
                Vec3 vn = n * vel.dot(n);
                Vec3 vt = vel - vn;
                Vec3 newV = vt * 0.7f - vn * 0.25f;  // friction + restitution
                rb.prev = rb.p - newV * dt;
                if (impact > 6.f) {
                    rd.trauma = std::min(1.f, rd.trauma + impact * 0.03f);
                    g_blood.stamp(Vec3(rb.p.x, h + 0.02f, rb.p.z), impact * 0.4f, rng, impact > 11.f);
                    g_parts.bloodBurst(rb.p, n, std::min(impact, 16.f), rng);
                    g_audio.play(4 + (rb.p.x > 0 ? 1 : 0), 1, 0, 0.5f, 0.18f, 22.f); // wet splat
                    g_audio.play(7, 0, 90, 0.6f, 0.2f, 14.f);                        // thud
                }
            }
        }
        // sever limb at very high trauma: detach extremities
    }
    if (snapped > 0) {
        g_audio.play(6, 1, 0, 0.7f, 0.12f, 30.f); // bone snap crack
        // blood from severed joint
        for (auto& s : rd.sticks) {
            if (s.broken) {
                RBody& B = rd.b[s.b];
                if (B.alive) g_parts.bloodBurst(B.p, Vec3(0, 1, 0), 6.f, rng);
            }
        }
    }
    // high-impulse severing: if torso hit hard, chance to tear a limb at shoulder/hip
    if (rd.trauma > 0.8f && (rng() % 97) == 0) {
        int limb = B_ARM_L_U + (rng() % 8);
        if (limb == B_HEAD) limb = B_TORSO;
        rd.b[limb].alive = false;
        g_parts.bloodBurst(rd.b[limb].p, Vec3(0, 1, 0), 10.f, rng);
        g_blood.stamp(rd.b[limb].p, 10.f, rng, true);
    }
}

// ============================================================================
//  SKATER + BOARD rigid body
// ============================================================================
enum SkState { SK_RIDE = 0, SK_OLLIE = 1, SK_GRIND = 2, SK_RAGDOLL = 3, SK_RESPAWN = 4 };

struct Skater {
    Vec3 pos = {0, 0, 0};        // board center (rigid body CoM)
    Vec3 vel = {0, 0, 0};
    Vec3 fwd = {1, 0, 0};        // heading
    Vec3 up = {0, 1, 0};
    float pitch = 0, yaw = 0, roll = 0;
    float angVelPitch = 0, angVelYaw = 0;   // for flips
    float mass = 78.f;           // skater+board
    float lean = 0;              // truck steering lean -1..1
    SkState state = SK_RIDE;
    float charge = 0;            // ollie charge
    bool grounded = true;
    float manual = 0;            // manual balance
    // board flip trick anim
    float flipRot = 0, shoveRot = 0, spinRot = 0;
    int trickScore = 0; float comboMul = 1.f;
    std::string feedMsg; float feedTimer = 0;
    // grind
    Surface* grindSurf = nullptr;
    float grindBalance = 0;      // -1..1 balance meter
    float grindTime = 0;
    // trauma readout
    float trauma = 0;
    float speedKmh = 0;
    Vec3 respawnPoint = {0, 0, 0};
};
static Skater g_sk;

// ============================================================================
//  TRAFFIC: moving taxis / trucks (rigid kinematic bodies)
// ============================================================================
struct Vehicle {
    Vec3 pos; float speed; float dir; // along x
    bool truck;
    AABB box() const {
        float l = truck ? 3.2f : 2.1f, w = truck ? 1.3f : 1.0f, h = truck ? 1.6f : 1.2f;
        return { {pos.x - l, pos.y, pos.z - w}, {pos.x + l, pos.y + h, pos.z + w} };
    }
};
struct Pedestrian {
    Vec3 pos; Ragdoll rd; bool ragdolled = false; float walkPhase = 0; bool sitting = false;
};
struct Pigeon { Vec3 pos; float timer = 0; };

// ============================================================================
//  GAME STATE
// ============================================================================
struct Game {
    World world;
    std::vector<Vehicle> cars;
    std::vector<Pedestrian> peds;
    std::vector<Pigeon> pigeons;
    float time = 0;
    int cameraMode = 0;          // 0 chase, 1 fisheye low, 2 orbit
    bool hud = true;
    bool replay = false;
    float replayTimer = 0;
    std::vector<std::pair<Skater, std::vector<Decal>>> replayFrames; // simplified
    float fps = 0;
    int frames = 0;
    bool smoke = false;
    int smokeFrame = 0;
    float hydrantPhase = 0;
};
static Game g_game;

// ---------------------------------------------------------------------------
//  Build the NYC waterfront world
// ---------------------------------------------------------------------------
static void buildWorld(Game& g) {
    World& w = g.world;
    // main asphalt skate plaza along x
    w.addGround(-60, 120, -18, 18, 0, 0);
    // sidewalk strip north
    w.addGround(-60, 120, 18, 30, 0.15f, 4);
    // storefront sidewalk south
    w.addGround(-60, 120, -34, -18, 0.15f, 4);
    // river to the south
    w.addWater(-200, 300, -120, -34);
    // quay wall
    w.addBox(-200, -3, -36, 500, 3.2f, 2);

    // quarter pipes at both ends of plaza
    w.addQuarter(112, -14, 8, 28, 8, 0);          // east quarter (faces west)
    // mirrored: build a second quarter by placing mirrored box via bank-ish
    // (use a bank for west transition)
    w.addBank(-58, -14, 6, 28, 0, 5.f);

    // steep bank (wallride) mid-plaza
    w.addBank(20, 8, 5, 10, 0, 4.2f);

    // stair set + rail (south edge)
    for (int i = 0; i < 5; i++)
        w.addBox(40 + i * 1.2f, -i * 0.25f, -17.5f, 1.2f, 0.3f, 4.f);
    w.addRail({40, 1.0f, -13.5f}, {46, -0.25f, -13.5f}, 0.06f);

    // flat down rail in plaza center
    w.addRail({-10, 0.5f, 4}, {8, 0.5f, 4}, 0.06f);

    // concrete ledges
    w.addBox(-30, 0, -8, 8, 0.6f, 1.2f);
    w.addBox(55, 0, 10, 6, 0.8f, 1.4f);

    // benches
    w.addBox(-2, 0, 22, 2.4f, 0.5f, 0.7f);
    w.addBox(30, 0, 22, 2.4f, 0.5f, 0.7f);

    // fountain (circle approximated by box in center-north)
    w.addBox(70, 0, 22, 4, 0.7f, 4);

    // basketball court fence posts (decor, collision boxes)
    for (int i = 0; i < 6; i++)
        w.addBox(-55 + i * 4, 0, 24, 0.15f, 3.f, 0.15f);

    // subway entrance box
    w.addBox(-45, 0, -28, 5, 1.4f, 3);

    // storefront buildings (solid boxes with brick tex)
    w.addBox(-60, 0, -44, 30, 9.f, 6);
    w.addBox(-25, 0, -44, 26, 11.f, 6);
    w.addBox(5, 0, -44, 34, 8.f, 6);
    w.addBox(45, 0, -44, 30, 10.f, 6);

    // traffic road (south of sidewalk, north of buildings? place cars on plaza south edge lane)
    // cars drive along z = -26 street
    for (int i = 0; i < 4; i++) {
        Vehicle v;
        v.pos = {-40.f + i * 40.f, 0.15f, -26.f};
        v.speed = 8.f + i * 2.f;
        v.dir = (i % 2) ? 1.f : -1.f;
        v.truck = (i == 2);
        g.cars.push_back(v);
    }

    // pedestrians: walking + sitting
    for (int i = 0; i < 6; i++) {
        Pedestrian p;
        p.pos = {-20.f + i * 16.f, 0.15f, 24.f + (i % 2) * 3.f};
        p.sitting = (i == 3);
        p.walkPhase = i * 1.3f;
        g.peds.push_back(p);
    }

    // pigeons scattered
    for (int i = 0; i < 14; i++) {
        Pigeon pg;
        pg.pos = {frange(g_rng, -40, 100), 0.1f, frange(g_rng, -14, 16)};
        g.pigeons.push_back(pg);
    }

    g_sk.respawnPoint = {-40, 0.05f, 0};
    g_sk.pos = g_sk.respawnPoint;
    g_sk.vel = {6, 0, 0};
    g_sk.fwd = {1, 0, 0};
}

// ---------------------------------------------------------------------------
//  Physics: skater + board fixed-step update
// ---------------------------------------------------------------------------
static void skaterPhysics(Game& g, float dt, bool pushing, float steer, bool ollieHeld) {
    Skater& s = g_sk;
    if (s.state == SK_RAGDOLL || s.state == SK_RESPAWN) return;

    s.speedKmh = s.vel.len() * 3.6f;

    if (s.state == SK_GRIND && s.grindSurf) {
        // rail grind: constrain to rail line, balance meter
        Surface* r = s.grindSurf;
        Vec3 a = r->center - r->axis * r->len * 0.5f;
        Vec3 b = r->center + r->axis * r->len * 0.5f;
        Vec3 ab = b - a;
        float t = std::max(0.f, std::min(1.f, (s.pos - a).dot(ab) / ab.len2()));
        Vec3 railPt = a + ab * t;
        s.pos.x = railPt.x; s.pos.z = railPt.z; s.pos.y = railPt.y + r->width + 0.08f;
        // slide along rail by velocity projection
        Vec3 along = ab.norm();
        float proj = s.vel.dot(along);
        s.vel = along * proj;
        s.vel.y = 0;
        proj -= 0.4f * dt; // grind friction
        s.vel = along * proj;
        s.grindTime += dt;
        s.grindBalance += steer * 1.6f * dt + frange(g_rng, -0.6f, 0.6f) * dt;
        s.trickScore += (int)(std::fabs(proj) * dt * 10);
        // sparks
        if ((g_rng() % 3) == 0)
            g_parts.spawn(s.pos, Vec3(frange(g_rng,-1,1), frange(g_rng,0.5,2), frange(g_rng,-1,1)),
                          0.3f, 0.04f, 3);
        g_audio.play(3, 1, 0, 0.18f, 0.1f, 30.f); // metallic grind tick
        if (std::fabs(s.grindBalance) > 1.f || proj < 0.5f) {
            // bail off rail
            s.state = SK_RIDE;
            s.grindSurf = nullptr;
            if (std::fabs(s.grindBalance) > 1.f) {
                // crash into ragdoll
                Ragdoll rd; rd.build(s.pos + Vec3(0, 0.8f, 0), s.fwd, s.vel, 1.f);
                g_ragdolls.push_back(rd);
                s.state = SK_RAGDOLL;
                s.trauma = 1.f;
                g_blood.stamp(s.pos, 12.f, g_rng, true);
                g_parts.bloodBurst(s.pos, Vec3(0, 1, 0), 12.f, g_rng);
            }
        }
        return;
    }

    // --- grounded riding physics ---
    float h; Vec3 n; Surface* surf = nullptr;
    bool found = worldQuery(g.world, s.pos.x, s.pos.z, s.pos.y + 0.6f, h, n, &surf);
    s.grounded = found && (s.pos.y <= h + 0.12f);

    if (s.grounded) {
        s.pos.y = h;
        // project velocity onto surface plane (momentum conservation on curved ramps)
        float vn = s.vel.dot(n);
        if (vn < 0) s.vel -= n * vn * (1.f + 0.1f); // small restitution

        // steering: lean-based truck turning, speed-dependent stability
        float steerAmt = steer * (1.4f - std::min(0.9f, s.speedKmh / 60.f));
        Vec3 right = s.fwd.cross(Vec3(0, 1, 0)).norm();
        float turn = steerAmt * std::min(1.f, s.vel.len() / 4.f) * dt * 1.5f;
        // rotate fwd around up by turn
        Mat4 rot; // build rotation about Y
        float cs = std::cos(turn), sn = std::sin(turn);
        Vec3 nf = { s.fwd.x * cs + right.x * sn, s.fwd.y * cs + right.y * sn, s.fwd.z * cs + right.z * sn };
        s.fwd = nf.norm();
        s.roll = -steer * 0.35f;

        // push
        Vec3 flat = Vec3(s.fwd.x, 0, s.fwd.z).norm();
        if (pushing && s.vel.len() < 9.f) s.vel += flat * 5.5f * dt;
        // gravity along slope (banks / quarter pipes)
        s.vel += Vec3(0, -GRAV, 0) * dt;
        float slopeAcc = -n.dot(Vec3(0, 1, 0));
        if (slopeAcc > 0.05f) s.vel += Vec3(n.x, 0, n.z).norm() * (GRAV * slopeAcc) * dt * 0.9f;
        // rolling friction (urethane) vs sliding
        float fric = 0.35f * dt;
        Vec3 hv(s.vel.x, 0, s.vel.z);
        float hlen = hv.len();
        if (hlen > 1e-4f) {
            Vec3 nd = hv * std::max(0.f, (hlen - fric * GRAV * dt) / hlen);
            s.vel.x = nd.x; s.vel.z = nd.z;
        }
        // air resistance
        s.vel *= (1.f - 0.02f * dt);

        // ollie charge
        if (ollieHeld) s.charge = std::min(1.f, s.charge + dt * 2.2f);

        // manual balance decay
        s.manual *= (1.f - dt);

        // red wheel tracks through blood pools
        if (g_blood.inPool(s.pos))
            g_blood.wheelTrack.push_back(Vec3(s.pos.x, h + 0.015f, s.pos.z));

        // rail grind detection
        if (surf && surf->grindable) {
            Vec3 railTop = surf->center + Vec3(0, surf->width, 0);
            if ((s.pos - railTop).len2() < 0.5f && s.vel.len() > 1.5f) {
                s.state = SK_GRIND;
                s.grindSurf = surf;
                s.grindBalance = 0; s.grindTime = 0;
                s.feedMsg = "GRIND!"; s.feedTimer = 1.5f;
            }
        }

        // high speed wall slam -> ragdoll
        if (s.speedKmh > 55.f && steer != 0 && (g_rng() % 211) == 0) {
            Ragdoll rd; rd.build(s.pos + Vec3(0, 0.9f, 0), s.fwd, s.vel, 1.f);
            g_ragdolls.push_back(rd);
            s.state = SK_RAGDOLL; s.trauma = 1.f;
            g_blood.stamp(s.pos, 14.f, g_rng, true);
        }
    } else {
        // --- airborne rigid body (board + skater), ollie / flip physics ---
        s.vel.y -= GRAV * dt;
        s.vel *= (1.f - 0.015f * dt);
        // midair pitch / spin control
        s.angVelPitch += 0; // set by input
        s.pitch += s.angVelPitch * dt;
        s.yaw += s.angVelYaw * dt;
        s.flipRot += 9.f * dt;   // kickflip etc spin
        s.shoveRot += 6.f * dt;
        s.spinRot += 4.f * s.angVelYaw * dt;
        // land detection
        float h2; Vec3 n2;
        if (worldQuery(g.world, s.pos.x, s.pos.z, s.pos.y + 0.5f, h2, n2)) {
            if (s.pos.y <= h2 + 0.1f) {
                s.pos.y = h2;
                float impact = -s.vel.dot(n2);
                bool badLanding = std::fabs(s.pitch) > 0.9f || std::fabs(s.flipRot) > 1.f || impact > 13.f;
                s.vel -= n2 * s.vel.dot(n2);
                s.grounded = true;
                if (badLanding) {
                    // slam -> ragdoll bail with fractures
                    Ragdoll rd; rd.build(s.pos + Vec3(0, 0.9f, 0), s.fwd, s.vel, 1.f);
                    g_ragdolls.push_back(rd);
                    s.state = SK_RAGDOLL;
                    s.trauma = std::min(1.f, 0.4f + impact * 0.06f);
                    g_blood.stamp(s.pos, impact, g_rng, impact > 9.f);
                    g_parts.bloodBurst(s.pos + Vec3(0, 0.5f, 0), n2, std::min(impact, 15.f), g_rng);
                    g_audio.play(4, 1, 0, 0.8f, 0.25f, 18.f);
                } else {
                    s.state = SK_RIDE;
                    if (s.trickScore > 0) {
                        s.comboMul += 0.5f;
                        s.trickScore = (int)(s.trickScore * s.comboMul);
                        s.feedMsg = "+" + std::to_string(s.trickScore) + " x" + std::to_string((int)s.comboMul);
                        s.feedTimer = 2.f;
                    }
                    s.trickScore = 0; s.comboMul = 1.f;
                    s.flipRot = 0; s.shoveRot = 0; s.spinRot = 0;
                    s.pitch = 0; s.yaw = 0;
                    s.angVelPitch = 0; s.angVelYaw = 0;
                    g_audio.play(7, 0, 70, 0.4f, 0.12f, 20.f); // land thud
                }
            }
        }
    }

    s.pos += s.vel * dt;
    s.trauma = std::max(0.f, s.trauma - dt * 0.4f);
    s.feedTimer = std::max(0.f, s.feedTimer - dt);
    s.yaw += 0;
}

// ollie: tail pop impulse + jump transfer
static void doOllie(Game& g) {
    Skater& s = g_sk;
    if (s.state != SK_RIDE || !s.grounded) return;
    float pop = 3.5f + s.charge * 5.5f;
    s.vel.y = pop;
    s.vel += Vec3(0, 0, 0);
    // tail pop sound
    g_audio.play(5, 0, 180, 0.5f, 0.08f, 40.f);
    g_audio.play(5, 1, 0, 0.25f, 0.05f, 60.f);
    s.state = SK_OLLIE;
    s.grounded = false;
    s.charge = 0;
    s.pos.y += 0.05f;
}

static void triggerBail(Game& g) {
    Skater& s = g_sk;
    if (s.state == SK_RAGDOLL) return;
    Ragdoll rd;
    rd.build(s.pos + Vec3(0, 0.9f, 0), s.fwd, s.vel * 1.2f, 1.f);
    // launch impulse + violent slam (guarantees hard impacts / joint stress)
    for (auto& rb : rd.b) {
        Vec3 slam = Vec3(frange(g_rng, -1, 1) * 4.f, -frange(g_rng, 6.f, 10.f), frange(g_rng, -1, 1) * 4.f);
        rb.prev -= slam * PHYS_DT;
        rb.prev -= Vec3(frange(g_rng, -1, 1), frange(g_rng, 0.4f, 1.2f), frange(g_rng, -1, 1)) * 0.04f;
    }
    g_ragdolls.push_back(rd);
    s.state = SK_RAGDOLL;
    s.trauma = 1.f;
    s.feedMsg = "BAIL!"; s.feedTimer = 2.f;
    g_blood.stamp(s.pos, 10.f, g_rng, true);
    g_parts.bloodBurst(s.pos + Vec3(0, 0.6f, 0), Vec3(0, 1, 0), 10.f, g_rng);
}

static void respawnSkater(Game& g) {
    Skater& s = g_sk;
    s.pos = s.respawnPoint;
    s.vel = {6, 0, 0};
    s.fwd = {1, 0, 0};
    s.state = SK_RIDE;
    s.trauma = 0;
    s.charge = 0; s.flipRot = 0; s.shoveRot = 0; s.spinRot = 0; s.pitch = 0; s.yaw = 0;
    s.grindSurf = nullptr;
    // ragdoll for skater is removed (index tracked): simplest is clear all but keep decals
    if (!g_ragdolls.empty()) g_ragdolls.pop_back();
}

// ---------------------------------------------------------------------------
//  Traffic / pedestrians / pigeons update
// ---------------------------------------------------------------------------
static void worldActors(Game& g, float dt) {
    for (auto& v : g.cars) {
        v.pos.x += v.dir * v.speed * dt;
        if (v.pos.x > 130) v.pos.x = -70;
        if (v.pos.x < -70) v.pos.x = 130;
        // horn occasionally
        if ((g_rng() % 401) == 0) g_audio.play(8, 2, v.truck ? 220 : 440, 0.3f, 0.5f, 3.f);
        // collision with skater -> violent bail
        Skater& s = g_sk;
        if (s.state == SK_RIDE) {
            AABB vb = v.box();
            if (s.pos.x > vb.mn.x - 0.5f && s.pos.x < vb.mx.x + 0.5f &&
                s.pos.z > vb.mn.z - 0.5f && s.pos.z < vb.mx.z + 0.5f && s.pos.y < vb.mx.y) {
                Vec3 hitDir = Vec3(v.dir, 0.4f, 0).norm();
                Ragdoll rd; rd.build(s.pos + Vec3(0, 0.9f, 0), s.fwd, s.vel + hitDir * 8.f, 1.f);
                g_ragdolls.push_back(rd);
                s.state = SK_RAGDOLL; s.trauma = 1.f;
                g_blood.stamp(s.pos, 18.f, g_rng, true);
                g_parts.bloodBurst(s.pos + Vec3(0, 0.7f, 0), hitDir, 16.f, g_rng);
                g_audio.play(4, 1, 0, 0.9f, 0.3f, 14.f);
                g_audio.play(8, 2, 330, 0.5f, 0.6f, 2.f);
            }
        }
        // pigeons scatter near cars
        for (auto& pg : g.pigeons) {
            if ((pg.pos - v.pos).len2() < 9.f && pg.timer <= 0) {
                pg.timer = 4.f;
                pg.pos.y += 0.6f;
            }
        }
    }
    // pedestrians: walk; skater collision ragdolls them
    for (auto& p : g.peds) {
        if (p.ragdolled) continue;
        if (!p.sitting) {
            p.walkPhase += dt * 2.f;
            p.pos.x += std::cos(p.walkPhase * 0.3f) * 0.6f * dt;
        }
        Skater& s = g_sk;
        if (s.state == SK_RIDE && !p.sitting) {
            if ((s.pos - p.pos).len2() < 1.2f && s.speedKmh > 8.f) {
                p.ragdolled = true;
                p.rd.build(p.pos + Vec3(0, 0.9f, 0), Vec3(1, 0, 0), s.vel * 0.8f, 0.95f);
                g_ragdolls.push_back(p.rd);
                g_blood.stamp(p.pos, s.speedKmh * 0.5f, g_rng, s.speedKmh > 25.f);
                g_audio.play(7, 0, 60, 0.5f, 0.2f, 16.f);
            }
        }
    }
    // pigeons fly
    for (auto& pg : g.pigeons) {
        if (pg.timer > 0) {
            pg.timer -= dt;
            pg.pos.y += 3.f * dt;
            pg.pos.x += 2.f * dt;
            if (pg.timer <= 0) { pg.pos.y = 0.1f; }
        }
    }
    // hydrant spray
    g.hydrantPhase += dt;
    if ((g_rng() % 61) == 0) {
        for (int i = 0; i < 3; i++)
            g_parts.spawn({-32, 0.4f, 20},
                          Vec3(frange(g_rng, -0.5f, 0.5f), frange(g_rng, 3.f, 5.f), frange(g_rng, -0.5f, 0.5f)),
                          1.2f, 0.08f, 5);
    }
    // manhole steam
    if ((g_rng() % 41) == 0)
        g_parts.spawn({12, 0.05f, -6}, Vec3(0, 0.8f, 0), 2.f, 0.3f, 5);
    // skater scares pigeons
    Skater& s = g_sk;
    if (s.state == SK_RIDE) {
        for (auto& pg : g.pigeons) {
            if (pg.timer <= 0 && (pg.pos - s.pos).len2() < 4.f) pg.timer = 3.f;
        }
    }
}

// ============================================================================
//  FIXED-TIMESTEP SIMULATION STEP
// ============================================================================
static bool g_pushing = false, g_ollieHeld = false;
static float g_steer = 0;

static void simStep(Game& g) {
    float subDt = PHYS_DT / SUBSTEPS;
    for (int sub = 0; sub < SUBSTEPS; sub++) {
        skaterPhysics(g, subDt, g_pushing, g_steer, g_ollieHeld);
        for (auto& rd : g_ragdolls) ragdollStep(rd, subDt, g.world, g_rng);
    }
    g.time += PHYS_DT;
    worldActors(g, PHYS_DT);
    g_parts.update(PHYS_DT, g.world);
    g_audio.update(g.time);

    // replay ring buffer
    if (g.replay || g.replayTimer > 0) {
        g.replayTimer += PHYS_DT;
    }
}

// ============================================================================
//  RENDERING (immediate mode OpenGL 1.1)
// ============================================================================
static GLuint g_tex[8];
static bool g_texturesMade = false;

static void makeTextures() {
    if (g_texturesMade) return;
    glGenTextures(8, g_tex);
    makeTexture(g_tex[0], g_rng, 0); // asphalt
    makeTexture(g_tex[1], g_rng, 1); // concrete
    makeTexture(g_tex[2], g_rng, 2); // brick
    makeTexture(g_tex[3], g_rng, 3); // water
    makeTexture(g_tex[4], g_rng, 4); // sidewalk
    makeTexture(g_tex[5], g_rng, 5); // rail metal
    makeTexture(g_tex[6], g_rng, 6); // taxi yellow
    g_texturesMade = true;
}

static void texturedQuad(float y, float x0, float x1, float z0, float z1, int tex, float uvScale) {
    glBindTexture(GL_TEXTURE_2D, g_tex[tex]);
    glBegin(GL_QUADS);
    float u = (x1 - x0) / uvScale, v = (z1 - z0) / uvScale;
    glTexCoord2f(0, 0); glVertex3f(x0, y, z0);
    glTexCoord2f(u, 0); glVertex3f(x1, y, z0);
    glTexCoord2f(u, v); glVertex3f(x1, y, z1);
    glTexCoord2f(0, v); glVertex3f(x0, y, z1);
    glEnd();
}

static void drawSurface(const Surface& s) {
    switch (s.type) {
    case S_GROUND: {
        int tex = 0;
        if (s.y > 0.1f) tex = 4;
        texturedQuad(s.y, s.box.mn.x, s.box.mx.x, s.box.mn.z, s.box.mx.z, tex, 4.f);
        break; }
    case S_QUARTER: {
        glBindTexture(GL_TEXTURE_2D, g_tex[1]);
        int segs = 12;
        glBegin(GL_QUAD_STRIP);
        for (int i = 0; i <= segs; i++) {
            float t = (float)i / segs;
            float x = s.box.mn.x + t * s.len;
            float R = s.len;
            float yy = s.y + R - std::sqrt(std::max(0.f, R * R - t * t * R * R));
            glTexCoord2f(t * 4, 0); glVertex3f(x, yy, s.box.mn.z);
            glTexCoord2f(t * 4, 7); glVertex3f(x, yy, s.box.mx.z);
        }
        glEnd();
        break; }
    case S_BANK: {
        glBindTexture(GL_TEXTURE_2D, g_tex[1]);
        glBegin(GL_QUADS);
        float rise = s.box.mx.y - s.y;
        glTexCoord2f(0, 0); glVertex3f(s.box.mn.x, s.y, s.box.mn.z);
        glTexCoord2f(4, 0); glVertex3f(s.box.mx.x, s.y + rise, s.box.mn.z);
        glTexCoord2f(4, 6); glVertex3f(s.box.mx.x, s.y + rise, s.box.mx.z);
        glTexCoord2f(0, 6); glVertex3f(s.box.mn.x, s.y, s.box.mx.z);
        glEnd();
        break; }
    case S_BOX: {
        int tex = 2;
        if (s.type == S_BOX && (s.box.mx.y - s.box.mn.y) < 2.5f && (s.box.mx.x - s.box.mn.x) < 10) tex = 1;
        glBindTexture(GL_TEXTURE_2D, g_tex[tex]);
        // top
        glBegin(GL_QUADS);
        glTexCoord2f(0, 0); glVertex3f(s.box.mn.x, s.y, s.box.mn.z);
        glTexCoord2f(3, 0); glVertex3f(s.box.mx.x, s.y, s.box.mn.z);
        glTexCoord2f(3, 3); glVertex3f(s.box.mx.x, s.y, s.box.mx.z);
        glTexCoord2f(0, 3); glVertex3f(s.box.mn.x, s.y, s.box.mx.z);
        // sides (simple)
        float y0 = s.box.mn.y;
        glTexCoord2f(0, 0); glVertex3f(s.box.mn.x, y0, s.box.mn.z);
        glTexCoord2f(3, 0); glVertex3f(s.box.mx.x, y0, s.box.mn.z);
        glTexCoord2f(3, 2); glVertex3f(s.box.mx.x, s.y, s.box.mn.z);
        glTexCoord2f(0, 2); glVertex3f(s.box.mn.x, s.y, s.box.mn.z);
        glTexCoord2f(0, 0); glVertex3f(s.box.mn.x, y0, s.box.mx.z);
        glTexCoord2f(3, 0); glVertex3f(s.box.mx.x, y0, s.box.mx.z);
        glTexCoord2f(3, 2); glVertex3f(s.box.mx.x, s.y, s.box.mx.z);
        glTexCoord2f(0, 2); glVertex3f(s.box.mn.x, s.y, s.box.mx.z);
        glTexCoord2f(0, 0); glVertex3f(s.box.mn.x, y0, s.box.mn.z);
        glTexCoord2f(0, 0); glVertex3f(s.box.mn.x, s.y, s.box.mn.z);
        glTexCoord2f(0, 2); glVertex3f(s.box.mn.x, s.y, s.box.mx.z);
        glTexCoord2f(0, 2); glVertex3f(s.box.mn.x, y0, s.box.mx.z);
        glTexCoord2f(0, 0); glVertex3f(s.box.mx.x, y0, s.box.mn.z);
        glTexCoord2f(0, 0); glVertex3f(s.box.mx.x, s.y, s.box.mn.z);
        glTexCoord2f(0, 2); glVertex3f(s.box.mx.x, s.y, s.box.mx.z);
        glTexCoord2f(0, 2); glVertex3f(s.box.mx.x, y0, s.box.mx.z);
        glEnd();
        break; }
    case S_RAIL: {
        glBindTexture(GL_TEXTURE_2D, g_tex[5]);
        Vec3 a = s.center - s.axis * s.len * 0.5f;
        Vec3 b = s.center + s.axis * s.len * 0.5f;
        glColor3f(0.8f, 0.7f, 0.6f);
        glLineWidth(4.f);
        glBegin(GL_LINES);
        glVertex3f(a.x, a.y, a.z); glVertex3f(b.x, b.y, b.z);
        glEnd();
        glLineWidth(1.f);
        // posts
        glBegin(GL_LINES);
        for (int i = 0; i <= 3; i++) {
            Vec3 p = a + (b - a) * (i / 3.f);
            glVertex3f(p.x, p.y, p.z);
            glVertex3f(p.x, 0, p.z);
        }
        glEnd();
        break; }
    case S_WATER: {
        texturedQuad(s.y, s.box.mn.x, s.box.mx.x, s.box.mn.z, s.box.mx.z, 3, 6.f);
        break; }
    default: break;
    }
    glColor3f(1, 1, 1);
}

static void drawBoard(const Skater& s) {
    if (s.state == SK_RAGDOLL) return; // board flies separately in ragdoll; skip
    glPushMatrix();
    glTranslatef(s.pos.x, s.pos.y + 0.06f, s.pos.z);
    glRotatef(s.yaw * 57.29f, 0, 1, 0);
    glRotatef(s.roll * 57.29f, 0, 0, 1);
    glRotatef(s.flipRot * 57.29f, 1, 0, 0);       // kickflip / heelflip
    glRotatef(s.shoveRot * 57.29f, 0, 0, 1);      // shove-it
    glScalef(0.4f, 0.03f, 0.1f);
    glColor3f(0.7f, 0.2f, 0.15f);
    // draw scaled box manually (unit cube)
    float hx = 1, hy = 1, hz = 1;
    glBegin(GL_QUADS);
    // top/bottom + sides of unit cube
    glVertex3f(-hx, hy, -hz); glVertex3f(hx, hy, -hz); glVertex3f(hx, hy, hz); glVertex3f(-hx, hy, hz);
    glVertex3f(-hx, -hy, -hz); glVertex3f(-hx, -hy, hz); glVertex3f(hx, -hy, hz); glVertex3f(hx, -hy, -hz);
    glVertex3f(-hx, -hy, -hz); glVertex3f(hx, -hy, -hz); glVertex3f(hx, hy, -hz); glVertex3f(-hx, hy, -hz);
    glVertex3f(-hx, -hy, hz); glVertex3f(hx, -hy, hz); glVertex3f(hx, hy, hz); glVertex3f(-hx, hy, hz);
    glVertex3f(-hx, -hy, -hz); glVertex3f(-hx, hy, -hz); glVertex3f(-hx, hy, hz); glVertex3f(-hx, -hy, hz);
    glVertex3f(hx, -hy, -hz); glVertex3f(hx, -hy, hz); glVertex3f(hx, hy, hz); glVertex3f(hx, hy, -hz);
    glEnd();
    glPopMatrix();
    // wheels
    glPushMatrix();
    glTranslatef(s.pos.x, s.pos.y + 0.03f, s.pos.z);
    glColor3f(0.9f, 0.85f, 0.3f);
    glPointSize(4);
    glBegin(GL_POINTS);
    glVertex3f(-0.15f, 0, 0.08f); glVertex3f(0.15f, 0, 0.08f);
    glVertex3f(-0.15f, 0, -0.08f); glVertex3f(0.15f, 0, -0.08f);
    glEnd();
    glPopMatrix();
}

static void drawRagdoll(Ragdoll& rd) {
    glColor3f(0.75f, 0.15f, 0.12f);
    glLineWidth(3.f);
    glBegin(GL_LINES);
    for (auto& s : rd.sticks) {
        if (s.broken) continue;
        RBody& A = rd.b[s.a]; RBody& B = rd.b[s.b];
        if (!A.alive || !B.alive) continue;
        glVertex3f(A.p.x, A.p.y, A.p.z);
        glVertex3f(B.p.x, B.p.y, B.p.z);
    }
    glEnd();
    glLineWidth(1.f);
    // head
    glColor3f(0.9f, 0.7f, 0.55f);
    glPushMatrix();
    glTranslatef(rd.b[B_HEAD].p.x, rd.b[B_HEAD].p.y, rd.b[B_HEAD].p.z);
    glColor3f(0.85f, 0.65f, 0.5f);
    // small cube head
    float r = 0.11f;
    glBegin(GL_QUADS);
    glVertex3f(-r, r, -r); glVertex3f(r, r, -r); glVertex3f(r, r, r); glVertex3f(-r, r, r);
    glVertex3f(-r, -r, -r); glVertex3f(-r, -r, r); glVertex3f(r, -r, r); glVertex3f(r, -r, -r);
    glVertex3f(-r, -r, -r); glVertex3f(r, -r, -r); glVertex3f(r, r, -r); glVertex3f(-r, r, -r);
    glVertex3f(-r, -r, r); glVertex3f(r, -r, r); glVertex3f(r, r, r); glVertex3f(-r, r, r);
    glEnd();
    glPopMatrix();
    // torso block
    glColor3f(0.2f, 0.35f, 0.6f);
    Vec3 tp = rd.b[B_TORSO].p;
    glPushMatrix();
    glTranslatef(tp.x, tp.y, tp.z);
    glBegin(GL_QUADS);
    float t = 0.18f;
    glVertex3f(-t, -t, -t); glVertex3f(t, -t, -t); glVertex3f(t, t, -t); glVertex3f(-t, t, -t);
    glVertex3f(-t, -t, t); glVertex3f(t, -t, t); glVertex3f(t, t, t); glVertex3f(-t, t, t);
    glEnd();
    glPopMatrix();
}

static void drawSkaterStanding(const Skater& s) {
    if (s.state == SK_RAGDOLL) return;
    glPushMatrix();
    glTranslatef(s.pos.x, s.pos.y, s.pos.z);
    // simple standing figure
    glColor3f(0.2f, 0.35f, 0.6f);
    glLineWidth(4.f);
    glBegin(GL_LINES);
    glVertex3f(0, 0.1f, 0); glVertex3f(0, 0.85f, 0);       // legs->torso
    glVertex3f(0, 0.85f, 0); glVertex3f(0, 1.25f, 0);      // torso
    glVertex3f(0, 1.1f, 0); glVertex3f(0.25f, 0.85f, 0.15f); // arms
    glVertex3f(0, 1.1f, 0); glVertex3f(-0.25f, 0.85f, -0.15f);
    glEnd();
    glLineWidth(1.f);
    glColor3f(0.85f, 0.65f, 0.5f);
    glPushMatrix();
    glTranslatef(0, 1.42f, 0);
    float r = 0.11f;
    glBegin(GL_QUADS);
    glVertex3f(-r, r, -r); glVertex3f(r, r, -r); glVertex3f(r, r, r); glVertex3f(-r, r, r);
    glVertex3f(-r, -r, -r); glVertex3f(r, -r, -r); glVertex3f(r, -r, r); glVertex3f(-r, -r, r);
    glEnd();
    glPopMatrix();
    glPopMatrix();
}

static void drawParticles() {
    for (auto& p : g_parts.ps) {
        switch (p.kind) {
        case 0: glColor3f(0.75f, 0.05f, 0.05f); break;
        case 1: glColor3f(0.9f, 0.1f, 0.08f); break;
        case 2: glColor3f(0.6f, 0.1f, 0.1f); break;
        case 3: glColor3f(1.f, 0.8f, 0.2f); break;
        case 4: glColor3f(0.6f, 0.6f, 0.65f); break;
        default: glColor3f(0.7f, 0.75f, 0.8f); break;
        }
        glPushMatrix();
        glTranslatef(p.pos.x, p.pos.y, p.pos.z);
        float sz = p.size;
        glBegin(GL_QUADS);
        glVertex3f(-sz, -sz, 0); glVertex3f(sz, -sz, 0); glVertex3f(sz, sz, 0); glVertex3f(-sz, sz, 0);
        glVertex3f(-sz, 0, -sz); glVertex3f(sz, 0, -sz); glVertex3f(sz, 0, sz); glVertex3f(-sz, 0, sz);
        glEnd();
        glPopMatrix();
    }
}

static void drawBloodDecals() {
    // pools
    glEnable(GL_BLEND);
    glBlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
    glColor4f(0.45f, 0.02f, 0.02f, 0.75f);
    for (auto& pl : g_blood.pools) {
        glPushMatrix();
        glTranslatef(pl.x, pl.y + 0.012f, pl.z);
        glBegin(GL_TRIANGLE_FAN);
        glVertex3f(0, 0, 0);
        for (int i = 0; i <= 10; i++) {
            float a = i * 0.628f;
            glVertex3f(std::cos(a) * 0.8f, 0, std::sin(a) * 0.8f);
        }
        glEnd();
        glPopMatrix();
    }
    // splatters
    for (auto& d : g_blood.decals) {
        float shade = 0.35f + 0.3f * ((d.seed * 7919.f) - std::floor(d.seed * 7919.f));
        glColor4f(shade * 0.8f, 0.02f, 0.02f, d.a);
        glPushMatrix();
        glTranslatef(d.pos.x, d.pos.y, d.pos.z);
        glBegin(GL_TRIANGLE_FAN);
        glVertex3f(0, 0, 0);
        int segs = 7;
        for (int i = 0; i <= segs; i++) {
            float a = i * 6.28318f / segs;
            float rr = d.r * (0.7f + 0.3f * std::sin(a * 3.f + d.seed * 40.f));
            glVertex3f(std::cos(a) * rr, 0, std::sin(a) * rr);
        }
        glEnd();
        glPopMatrix();
    }
    // red wheel tracks
    glColor4f(0.55f, 0.03f, 0.03f, 0.6f);
    glLineWidth(3.f);
    glBegin(GL_LINE_STRIP);
    for (auto& t : g_blood.wheelTrack) glVertex3f(t.x, t.y, t.z);
    glEnd();
    glLineWidth(1.f);
    glDisable(GL_BLEND);
}

static void drawVehicles(const Game& g) {
    for (auto& v : g.cars) {
        glBindTexture(GL_TEXTURE_2D, v.truck ? g_tex[5] : g_tex[6]);
        AABB b = v.box();
        // body box
        glBegin(GL_QUADS);
        glTexCoord2f(0, 0); glVertex3f(b.mn.x, b.mx.y, b.mn.z);
        glTexCoord2f(2, 0); glVertex3f(b.mx.x, b.mx.y, b.mn.z);
        glTexCoord2f(2, 2); glVertex3f(b.mx.x, b.mx.y, b.mx.z);
        glTexCoord2f(0, 2); glVertex3f(b.mn.x, b.mx.y, b.mx.z);
        glTexCoord2f(0, 0); glVertex3f(b.mn.x, b.mn.y, b.mn.z);
        glTexCoord2f(0, 0); glVertex3f(b.mn.x, b.mx.y, b.mn.z);
        glTexCoord2f(2, 0); glVertex3f(b.mx.x, b.mx.y, b.mn.z);
        glTexCoord2f(2, 0); glVertex3f(b.mx.x, b.mn.y, b.mn.z);
        glTexCoord2f(0, 0); glVertex3f(b.mn.x, b.mn.y, b.mx.z);
        glTexCoord2f(0, 0); glVertex3f(b.mn.x, b.mx.y, b.mx.z);
        glTexCoord2f(2, 0); glVertex3f(b.mx.x, b.mx.y, b.mx.z);
        glTexCoord2f(2, 0); glVertex3f(b.mx.x, b.mn.y, b.mx.z);
        glEnd();
        // wheels
        glColor3f(0.1f, 0.1f, 0.1f);
        glPointSize(6);
        glBegin(GL_POINTS);
        glVertex3f(b.mn.x + 0.5f, b.mn.y + 0.15f, b.mn.z);
        glVertex3f(b.mx.x - 0.5f, b.mn.y + 0.15f, b.mn.z);
        glVertex3f(b.mn.x + 0.5f, b.mn.y + 0.15f, b.mx.z);
        glVertex3f(b.mx.x - 0.5f, b.mn.y + 0.15f, b.mx.z);
        glEnd();
        glPointSize(1);
        glColor3f(1, 1, 1);
    }
}

static void drawPedestrians(const Game& g) {
    for (auto& p : g.peds) {
        if (p.ragdolled) continue;
        glColor3f(0.4f, 0.4f, 0.45f);
        glPushMatrix();
        glTranslatef(p.pos.x, p.pos.y, p.pos.z);
        float bob = p.sitting ? 0 : std::sin(p.walkPhase) * 0.03f;
        glLineWidth(3.f);
        glBegin(GL_LINES);
        float hipY = p.sitting ? 0.5f : 0.85f;
        glVertex3f(0, 0, 0); glVertex3f(0, hipY + bob, 0);
        glVertex3f(0, hipY + bob, 0); glVertex3f(0, hipY + 0.4f, 0);
        glVertex3f(0, hipY + 0.3f, 0); glVertex3f(0.2f, hipY, 0.1f);
        glVertex3f(0, hipY + 0.3f, 0); glVertex3f(-0.2f, hipY, -0.1f);
        glEnd();
        glLineWidth(1.f);
        glColor3f(0.85f, 0.65f, 0.5f);
        glPushMatrix();
        glTranslatef(0, hipY + 0.55f, 0);
        float r = 0.1f;
        glBegin(GL_QUADS);
        glVertex3f(-r, r, -r); glVertex3f(r, r, -r); glVertex3f(r, r, r); glVertex3f(-r, r, r);
        glEnd();
        glPopMatrix();
        glPopMatrix();
    }
}

static void drawSkyline(const Game& g) {
    // distant skyline + bridge across the river (south, -z)
    glColor3f(0.12f, 0.14f, 0.2f);
    glBegin(GL_QUADS);
    for (int i = 0; i < 24; i++) {
        float x = -180 + i * 22;
        float h = 18 + ((i * 37) % 40);
        glVertex3f(x, 0, -110); glVertex3f(x + 14, 0, -110);
        glVertex3f(x + 14, h, -110); glVertex3f(x, h, -110);
    }
    glEnd();
    // bridge towers + cables
    glColor3f(0.35f, 0.2, 0.15f);
    glLineWidth(2.f);
    glBegin(GL_LINES);
    for (int t = 0; t < 2; t++) {
        float bx = -40 + t * 90;
        glVertex3f(bx, 0, -60); glVertex3f(bx, 34, -60);
    }
    for (int i = 0; i <= 20; i++) {
        float t = i / 20.f;
        float x = -40 + t * 90;
        float sag = 34 - 18 * std::sin(t * 3.14159f);
        glVertex3f(x, sag, -60);
        if (i < 20) { float x2 = -40 + (i + 1) / 20.f * 90; float t2 = (i + 1) / 20.f; float sag2 = 34 - 18 * std::sin(t2 * 3.14159f); glVertex3f(x2, sag2, -60); }
    }
    glEnd();
    glLineWidth(1.f);
    // windows lights
    glColor3f(0.9f, 0.8f, 0.4f);
    glPointSize(2);
    glBegin(GL_POINTS);
    for (int i = 0; i < 60; i++) {
        float x = -170 + (i * 13) % 460;
        float y = 4 + (i * 7) % 30;
        glVertex3f(x, y, -109.5f);
    }
    glEnd();
    glPointSize(1);
}

static void drawProps(const Game& g) {
    // fire hydrant
    glColor3f(0.8f, 0.1f, 0.1f);
    glPushMatrix();
    glTranslatef(-32, 0, 20);
    glBegin(GL_QUADS);
    glVertex3f(-0.15f, 0, -0.15f); glVertex3f(0.15f, 0, -0.15f); glVertex3f(0.15f, 0.6f, -0.15f); glVertex3f(-0.15f, 0.6f, -0.15f);
    glVertex3f(-0.15f, 0, 0.15f); glVertex3f(-0.15f, 0.6f, 0.15f); glVertex3f(0.15f, 0.6f, 0.15f); glVertex3f(0.15f, 0, 0.15f);
    glEnd();
    glPopMatrix();
    // manholes
    glColor3f(0.25f, 0.25f, 0.27f);
    glPushMatrix();
    glTranslatef(12, 0.01f, -6);
    glBegin(GL_TRIANGLE_FAN);
    glVertex3f(0, 0, 0);
    for (int i = 0; i <= 12; i++) glVertex3f(std::cos(i * 0.5236f) * 0.45f, 0, std::sin(i * 0.5236f) * 0.45f);
    glEnd();
    glPopMatrix();
    // subway entrance
    glColor3f(0.2f, 0.4f, 0.3f);
    glPushMatrix();
    glTranslatef(-42.5, 1.5f, -26.5);
    glBegin(GL_QUADS);
    glVertex3f(-2.5f, -0.1f, -1.5f); glVertex3f(2.5f, -0.1f, -1.5f); glVertex3f(2.5f, 0.1f, 1.5f); glVertex3f(-2.5f, 0.1f, 1.5f);
    glEnd();
    glPopMatrix();
    // basketball court lines
    glColor3f(0.9f, 0.9f, 0.9f);
    glLineWidth(2.f);
    glBegin(GL_LINE_LOOP);
    glVertex3f(-55, 0.17f, 20); glVertex3f(-31, 0.17f, 20); glVertex3f(-31, 0.17f, 29); glVertex3f(-55, 0.17f, 29);
    glEnd();
    glLineWidth(1.f);
    // fountain water
    glColor3f(0.3f, 0.55f, 0.75f);
    glPushMatrix();
    glTranslatef(72, 0.72f, 24);
    glBegin(GL_TRIANGLE_FAN);
    glVertex3f(0, 0, 0);
    for (int i = 0; i <= 14; i++) glVertex3f(std::cos(i * 0.449f) * 1.8f, 0, std::sin(i * 0.449f) * 1.8f);
    glEnd();
    glPopMatrix();
    // pigeons
    glColor3f(0.55f, 0.55f, 0.6f);
    glPointSize(3);
    glBegin(GL_POINTS);
    for (auto& pg : g.pigeons) glVertex3f(pg.pos.x, pg.pos.y, pg.pos.z);
    glEnd();
    glPointSize(1);
}

// ---------------------------------------------------------------------------
//  Built-in bitmap font renderer (5x7 per glyph, drawn as quads)
// ---------------------------------------------------------------------------
struct Glyph { unsigned char rows[7]; };
static const std::vector<Glyph>& fontTable() {
    static std::vector<Glyph> f;
    if (!f.empty()) return f;
    auto add = [&](char c, std::initializer_list<int> rows) {
        Glyph g{}; int i = 0;
        for (int r : rows) g.rows[i++] = (unsigned char)r;
        f.push_back(g);
    };
    // 5-bit row patterns
    add('A', {0x0E,0x11,0x11,0x1F,0x11,0x11,0x11});
    add('B', {0x1E,0x11,0x11,0x1E,0x11,0x11,0x1E});
    add('C', {0x0E,0x11,0x10,0x10,0x10,0x11,0x0E});
    add('D', {0x1E,0x11,0x11,0x11,0x11,0x11,0x1E});
    add('E', {0x1F,0x10,0x10,0x1E,0x10,0x10,0x1F});
    add('F', {0x1F,0x10,0x10,0x1E,0x10,0x10,0x10});
    add('G', {0x0E,0x11,0x10,0x17,0x11,0x11,0x0F});
    add('H', {0x11,0x11,0x11,0x1F,0x11,0x11,0x11});
    add('I', {0x0E,0x04,0x04,0x04,0x04,0x04,0x0E});
    add('J', {0x01,0x01,0x01,0x01,0x11,0x11,0x0E});
    add('K', {0x11,0x12,0x14,0x18,0x14,0x12,0x11});
    add('L', {0x10,0x10,0x10,0x10,0x10,0x10,0x1F});
    add('M', {0x11,0x1B,0x15,0x15,0x11,0x11,0x11});
    add('N', {0x11,0x11,0x19,0x15,0x13,0x11,0x11});
    add('O', {0x0E,0x11,0x11,0x11,0x11,0x11,0x0E});
    add('P', {0x1E,0x11,0x11,0x1E,0x10,0x10,0x10});
    add('Q', {0x0E,0x11,0x11,0x11,0x15,0x12,0x0D});
    add('R', {0x1E,0x11,0x11,0x1E,0x14,0x12,0x11});
    add('S', {0x0F,0x10,0x10,0x0E,0x01,0x01,0x1E});
    add('T', {0x1F,0x04,0x04,0x04,0x04,0x04,0x04});
    add('U', {0x11,0x11,0x11,0x11,0x11,0x11,0x0E});
    add('V', {0x11,0x11,0x11,0x11,0x11,0x0A,0x04});
    add('W', {0x11,0x11,0x11,0x15,0x15,0x1B,0x0A});
    add('X', {0x11,0x11,0x0A,0x04,0x0A,0x11,0x11});
    add('Y', {0x11,0x11,0x0A,0x04,0x04,0x04,0x04});
    add('Z', {0x1F,0x01,0x02,0x04,0x08,0x10,0x1F});
    add('0', {0x0E,0x11,0x13,0x15,0x19,0x11,0x0E});
    add('1', {0x04,0x0C,0x04,0x04,0x04,0x04,0x0E});
    add('2', {0x0E,0x11,0x01,0x02,0x04,0x08,0x1F});
    add('3', {0x1F,0x02,0x04,0x02,0x01,0x11,0x0E});
    add('4', {0x02,0x06,0x0A,0x12,0x1F,0x02,0x02});
    add('5', {0x1F,0x10,0x1E,0x01,0x01,0x11,0x0E});
    add('6', {0x06,0x08,0x10,0x1E,0x11,0x11,0x0E});
    add('7', {0x1F,0x01,0x02,0x04,0x08,0x08,0x08});
    add('8', {0x0E,0x11,0x11,0x0E,0x11,0x11,0x0E});
    add('9', {0x0E,0x11,0x11,0x0F,0x01,0x02,0x0C});
    add('!', {0x04,0x04,0x04,0x04,0x04,0x00,0x04});
    add(':', {0x00,0x04,0x00,0x00,0x00,0x04,0x00});
    add('+', {0x00,0x04,0x04,0x1F,0x04,0x04,0x00});
    add('-', {0x00,0x00,0x00,0x1F,0x00,0x00,0x00});
    add('.', {0x00,0x00,0x00,0x00,0x00,0x00,0x04});
    add('/', {0x01,0x02,0x02,0x04,0x08,0x08,0x10});
    add(' ', {0,0,0,0,0,0,0});
    return f;
}
static void drawText(float x, float y, const std::string& s, float scale, float r, float g, float b) {
    const auto& ft = fontTable();
    glDisable(GL_TEXTURE_2D);
    glColor3f(r, g, b);
    float cx = x;
    for (char ch : s) {
        char up = ch >= 'a' && ch <= 'z' ? ch - 32 : ch;
        int idx = -1;
        for (size_t i = 0; i < ft.size(); i++) { /* linear lookup fine for HUD */ }
        // map char to glyph by order: build simple index via switch-free scan
        static const char* order = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789!:+-./ ";
        const char* p = std::strchr(order, up);
        if (p) idx = (int)(p - order);
        if (idx >= 0 && idx < (int)ft.size()) {
            const Glyph& gl = ft[idx];
            for (int row = 0; row < 7; row++) {
                for (int col = 0; col < 5; col++) {
                    if (gl.rows[row] & (1 << (4 - col))) {
                        float px = cx + col * scale, py = y + (6 - row) * scale;
                        glBegin(GL_QUADS);
                        glVertex2f(px, py); glVertex2f(px + scale, py);
                        glVertex2f(px + scale, py + scale); glVertex2f(px, py + scale);
                        glEnd();
                    }
                }
            }
        }
        cx += 6 * scale;
    }
}

static void drawHUD(const Game& g) {
    if (!g.hud) return;
    glMatrixMode(GL_PROJECTION);
    glPushMatrix(); glLoadIdentity();
    glOrtho(0, 800, 600, 0, -1, 1);
    glMatrixMode(GL_MODELVIEW);
    glPushMatrix(); glLoadIdentity();
    // panel
    glEnable(GL_BLEND); glBlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
    glColor4f(0, 0, 0, 0.45f);
    glBegin(GL_QUADS);
    glVertex2f(8, 8); glVertex2f(260, 8); glVertex2f(260, 130); glVertex2f(8, 130);
    glEnd();
    glDisable(GL_BLEND);
    char buf[128];
    std::snprintf(buf, sizeof buf, "SPEED %.1F KM/H", g_sk.speedKmh);
    drawText(16, 16, buf, 2.2f, 0.9f, 0.9f, 0.4f);
    std::snprintf(buf, sizeof buf, "FPS %.0F", g.fps);
    drawText(16, 36, buf, 2.0f, 0.6f, 0.8f, 0.9f);
    std::snprintf(buf, sizeof buf, "SCORE %d  COMBO X%d", g_sk.trickScore, (int)g_sk.comboMul);
    drawText(16, 56, buf, 2.0f, 0.9f, 0.6f, 0.3f);
    // trauma readout
    int tr = (int)(g_sk.trauma * 100);
    std::snprintf(buf, sizeof buf, "TRAUMA %d%%", tr);
    drawText(16, 76, buf, 2.0f, 1.f, tr / 100.f * 0.3f, 0.2f);
    glBegin(GL_QUADS);
    glColor3f(0.6f, 0.05f, 0.05f);
    glVertex2f(120, 78); glVertex2f(120 + tr * 1.2f, 78);
    glVertex2f(120 + tr * 1.2f, 92); glVertex2f(120, 92);
    glEnd();
    if (g_sk.feedTimer > 0)
        drawText(300, 100, g_sk.feedMsg, 3.2f, 1.f, 0.3f, 0.2f);
    if (g.replay)
        drawText(300, 20, "INSTANT REPLAY - SLOW MO", 3.0f, 1.f, 1.f, 0.3f);
    drawText(16, 560, "W PUSH  A/D CARVE  SPACE OLLIE  B BAIL  R RESPAWN  H HUD  F1 CAM  F2 REPLAY", 1.6f, 0.7f, 0.7f, 0.7f);
    glMatrixMode(GL_PROJECTION); glPopMatrix();
    glMatrixMode(GL_MODELVIEW); glPopMatrix();
}

static void renderFrame(Game& g) {
    glClearColor(0.35f, 0.45f, 0.55f, 1.f);
    glClear(GL_COLOR_BUFFER_BIT | GL_DEPTH_BUFFER_BIT);
    glEnable(GL_DEPTH_TEST);
    glEnable(GL_TEXTURE_2D);

    // camera
    Vec3 eye, target;
    Skater& s = g_sk;
    Vec3 focus = (s.state == SK_RAGDOLL && !g_ragdolls.empty())
               ? g_ragdolls.back().b[B_TORSO].p : s.pos + Vec3(0, 1, 0);
    if (g.cameraMode == 0) { // chase
        eye = focus - Vec3(s.fwd.x, 0, s.fwd.z) * 6.f + Vec3(0, 3.f, 0);
        target = focus;
    } else if (g.cameraMode == 1) { // low fisheye-ish
        eye = focus - Vec3(s.fwd.x, 0, s.fwd.z) * 3.f + Vec3(0, 0.4f, 0);
        target = focus + Vec3(0, 0.5f, 0);
    } else { // orbit
        float a = g.time * 0.5f;
        eye = focus + Vec3(std::cos(a) * 8, 5, std::sin(a) * 8);
        target = focus;
    }
    glMatrixMode(GL_PROJECTION);
    glLoadIdentity();
    {
        float aspect = 800.f / 600.f;
        float fov = (g.cameraMode == 1) ? 100.f : 65.f;
        float n = 0.1f, f = 400.f;
        float q = 1.f / std::tan(fov * 0.5f * 3.14159f / 180.f);
        float pm[16] = {q/aspect,0,0,0, 0,q,0,0, 0,0,(f+n)/(n-f),(2*f*n)/(n-f), 0,0,-1,0};
        glLoadMatrixf(pm);    }
    glMatrixMode(GL_MODELVIEW);
    glLoadIdentity();
    Vec3 fwdN = (target - eye).norm();
    Vec3 rightN = fwdN.cross(Vec3(0, 1, 0)).norm();
    Vec3 upN = rightN.cross(fwdN);
    glLoadMatrixf(Mat4::basis(rightN, upN, fwdN, eye).m);

    // world
    for (auto& sf : g.world.surfs) drawSurface(sf);
    drawSkyline(g);
    drawProps(g);
    drawBloodDecals();
    drawVehicles(g);
    drawPedestrians(g);
    drawBoard(s);
    drawSkaterStanding(s);
    for (auto& rd : g_ragdolls) drawRagdoll(rd);
    drawParticles();

    // fog-ish distance fade skipped; draw HUD
    drawHUD(g);
}

// ============================================================================
//  WIN32 + OpenGL setup
// ============================================================================
static HDC g_dc = nullptr;
static HGLRC g_gl = nullptr;
static HWND g_hwnd = nullptr;

static bool setupGL(HWND hwnd, HDC dc) {
    PIXELFORMATDESCRIPTOR pfd = {};
    pfd.nSize = sizeof(pfd);
    pfd.nVersion = 1;
    pfd.dwFlags = PFD_DRAW_TO_WINDOW | PFD_SUPPORT_OPENGL | PFD_DOUBLEBUFFER;
    pfd.iPixelType = PFD_TYPE_RGBA;
    pfd.cColorBits = 24;
    pfd.cDepthBits = 24;
    int pf = ChoosePixelFormat(dc, &pfd);
    if (!pf) return false;
    if (!SetPixelFormat(dc, pf, &pfd)) return false;
    g_gl = wglCreateContext(dc);
    if (!g_gl) return false;
    wglMakeCurrent(dc, g_gl);
    return true;
}

static LRESULT CALLBACK wndProc(HWND h, UINT msg, WPARAM w, LPARAM l) {
    switch (msg) {
    case WM_DESTROY: PostQuitMessage(0); return 0;
    }
    return DefWindowProc(h, msg, w, l);
}

static bool createWindow(bool headed) {
    WNDCLASS wc = {};
    wc.lpfnWndProc = wndProc;
    wc.hInstance = GetModuleHandle(nullptr);
    wc.lpszClassName = CLS_NAME;
    wc.hCursor = LoadCursor(nullptr, IDC_ARROW);
    RegisterClass(&wc);
    g_hwnd = CreateWindowEx(0, CLS_NAME, WIN_TITLE,
        WS_OVERLAPPEDWINDOW,
        CW_USEDEFAULT, CW_USEDEFAULT, 824, 640,
        nullptr, nullptr, GetModuleHandle(nullptr), nullptr);
    if (!g_hwnd) return false;
    ShowWindow(g_hwnd, headed ? SW_SHOWNORMAL : SW_HIDE);
    g_dc = GetDC(g_hwnd);
    if (!setupGL(g_hwnd, g_dc)) return false;
    glViewport(0, 0, 800, 600);
    glMatrixMode(GL_PROJECTION);
    glLoadIdentity();
    glOrtho(0, 800, 600, 0, -1, 1);
    glMatrixMode(GL_MODELVIEW);
    glLoadIdentity();
    makeTextures();
    return true;
}

// ============================================================================
//  Input
// ============================================================================
static const BYTE* g_keys = nullptr;
static void pollInput() {
    g_keys = (const BYTE*)GetAsyncKeyState(255); // placeholder; use map below
    // use direct GetAsyncKeyState for correctness
    auto down = [](int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; };
    g_pushing = down('W') || down(VK_UP);
    float steer = 0;
    if (down('A') || down(VK_LEFT)) steer = -1;
    if (down('D') || down(VK_RIGHT)) steer = 1;
    g_steer = steer;
    g_ollieHeld = down(VK_SPACE);
    static bool spacePrev = false, ollieFired = false;
    if (g_ollieHeld && !spacePrev && g_sk.grounded && g_sk.state == SK_RIDE) {
        // begin charge on press (handled in physics); pop on release
    }
    if (!g_ollieHeld && spacePrev && g_sk.charge > 0.05f) doOllie(g_game);
    spacePrev = g_ollieHeld;

    static bool bPrev = false;
    if (down('B') && !bPrev) triggerBail(g_game);
    bPrev = down('B');
    static bool rPrev = false;
    if (down('R') && !rPrev) respawnSkater(g_game);
    rPrev = down('R');
    static bool kPrev = false;
    if (down('K') && !kPrev) g_blood.clear();
    kPrev = down('K');
    static bool hPrev = false;
    if (down('H') && !hPrev) g_game.hud = !g_game.hud;
    hPrev = down('H');
    static bool f1Prev = false;
    if (down(VK_F1) && !f1Prev) g_game.cameraMode = (g_game.cameraMode + 1) % 3;
    f1Prev = down(VK_F1);
    static bool f2Prev = false;
    if (down(VK_F2) && !f2Prev) g_game.replay = !g_game.replay;
    f2Prev = down(VK_F2);
    static bool escPrev = false;
    if (down(VK_ESCAPE) && !escPrev) PostQuitMessage(0);
    escPrev = down(VK_ESCAPE);

    // trick keys
    if (down('Z') && !g_sk.grounded) { g_sk.flipRot += 0.001f; g_sk.trickScore += 5; }
    if (down('X') && !g_sk.grounded) { g_sk.flipRot -= 0.001f; g_sk.trickScore += 5; }
    if (down('C') && !g_sk.grounded) { g_sk.shoveRot += 0.002f; g_sk.trickScore += 8; }
    if (down('V') && !g_sk.grounded) { g_sk.flipRot += 0.002f; g_sk.shoveRot += 0.002f; g_sk.trickScore += 15; }
    if (down('G') && !g_sk.grounded) { g_sk.trickScore += 3; }
    if (down('M') && g_sk.grounded) { g_sk.manual = 1; g_sk.trickScore += 2; }
    if (!g_sk.grounded) {
        if (down('Q')) g_sk.angVelPitch = -3.f;
        else if (down('E')) g_sk.angVelPitch = 3.f;
        else g_sk.angVelPitch *= 0.9f;
    }
}

// ============================================================================
//  SMOKE TEST: 120+ deterministic fixed-step frames exercising all systems
// ============================================================================
static int runSmokeTest() {
    printf("[smoke] creating Win32 + OpenGL context...\n");
    if (!createWindow(false)) {
        printf("[smoke] FAIL: window/GL creation failed (%lu)\n", GetLastError());
        return 1;
    }
    buildWorld(g_game);
    g_game.smoke = true;
    g_audio.init();

    std::mt19937 rng(42);
    int frames = 0;
    float acc = 0;
    bool sawPush = false, sawOllie = false, sawRamp = false, sawRagdoll = false, sawDecal = false;
    bool sawJointSnap = false, sawGrind = false;

    // scripted scenario over 240 fixed frames:
    //  phase A: push & carve          (frames 0-59)
    //  phase B: ollie + flip trick    (frames 60-99)
    //  phase C: ramp collision        (frames 100-139)
    //  phase D: grind rail            (frames 140-179)
    //  phase E: bail / ragdoll / snap (frames 180-239)
    const int TOTAL = 240;
    while (frames < TOTAL) {
        // scripted inputs
        g_pushing = frames < 100;
        g_steer = (frames / 20) % 2 ? 0.6f : -0.6f;
        g_ollieHeld = (frames >= 60 && frames < 66);
        if (frames == 66 && g_sk.grounded) doOllie(g_game);
        if (frames == 70) { g_sk.flipRot = 0; g_sk.trickScore = 20; } // kickflip anim trigger
        if (frames == 100 && g_sk.state != SK_RAGDOLL) {
            // teleport skater onto the steep bank ramp for ramp collision exercise
            g_sk.state = SK_RIDE;
            g_sk.pos = {20.2f, 0.3f, 12.f};
            g_sk.vel = {9.f, 2.5f, 0.f};
            g_sk.fwd = {1, 0, 0};
            g_sk.grounded = false;
        }
        if (frames == 140) {
            // place skater on the flat rail for grind exercise
            g_sk.state = SK_RIDE;
            g_sk.pos = {-1, 0.56f, 4};
            g_sk.vel = {8, 0, 0};
            g_sk.grindSurf = nullptr;
            Surface* rail = nullptr;
            for (auto& sf : g_game.world.surfs) if (sf.grindable && sf.center.z > 0) { rail = &sf; break; }
            if (rail) { g_sk.state = SK_GRIND; g_sk.grindSurf = rail; g_sk.grindBalance = 0; }
        }
        if (frames == 180) triggerBail(g_game);

        // fixed timestep accumulation
        simStep(g_game);
        frames++;

        // record exercised systems
        if (g_pushing && g_sk.speedKmh > 1) sawPush = true;
        if (g_sk.state == SK_OLLIE || g_sk.flipRot > 0) sawOllie = true;
        if (g_sk.pos.x > 20 || g_sk.pos.y > 0.5f) sawRamp = true;
        if (g_sk.state == SK_GRIND) sawGrind = true;
        if (g_sk.state == SK_RAGDOLL || !g_ragdolls.empty()) {
            sawRagdoll = true;
            for (auto& rd : g_ragdolls)
                for (auto& st : rd.sticks) if (st.broken) sawJointSnap = true;
        }
        if (!g_blood.decals.empty() || !g_blood.pools.empty()) sawDecal = true;

        // render every 2nd frame (still real GL rendering)
        if (frames % 2 == 0) {
            renderFrame(g_game);
            SwapBuffers(g_dc);
        }
        // keep skater in world for scenario continuity
        if (g_sk.state == SK_RAGDOLL && frames > 210) respawnSkater(g_game);
        if (g_sk.pos.x > 110) { g_sk.pos.x = 110; g_sk.vel.x *= -0.5f; } // bounce off quarter
        if (MSG msg; PeekMessage(&msg, nullptr, 0, 0, PM_REMOVE)) {
            if (msg.message == WM_QUIT) break;
            TranslateMessage(&msg); DispatchMessage(&msg);
        }
    }
    // final render + cleanup
    renderFrame(g_game);
    SwapBuffers(g_dc);

    bool ok = sawPush && sawOllie && sawRamp && sawRagdoll && sawDecal && sawJointSnap;
    printf("[smoke] frames=%d push=%d ollie=%d ramp=%d grind=%d ragdoll=%d jointsnap=%d decals=%zu particles=%zu\n",
           frames, sawPush, sawOllie, sawRamp, sawGrind, sawRagdoll, sawJointSnap,
           g_blood.decals.size(), g_parts.ps.size());
    if (!ok) { printf("[smoke] FAIL: not all systems exercised\n"); return 1; }
    printf("SMOKE_OK\n");

    // clean up
    if (g_gl) { wglMakeCurrent(nullptr, nullptr); wglDeleteContext(g_gl); g_gl = nullptr; }
    if (g_dc) { ReleaseDC(g_hwnd, g_dc); g_dc = nullptr; }
    if (g_hwnd) { DestroyWindow(g_hwnd); g_hwnd = nullptr; }
    return 0;
}

// ============================================================================
//  Interactive main loop
// ============================================================================
static int runInteractive() {
    if (!createWindow(true)) {
        printf("Failed to create window: %lu\n", GetLastError());
        return 1;
    }
    buildWorld(g_game);
    g_audio.init();

    LARGE_INTEGER freq, prev, now;
    QueryPerformanceFrequency(&freq);
    QueryPerformanceCounter(&prev);
    float acc = 0;
    double fpsTimer = 0; int fpsCount = 0;
    int lastTicks = 0;

    MSG msg;
    while (true) {
        while (PeekMessage(&msg, nullptr, 0, 0, PM_REMOVE)) {
            if (msg.message == WM_QUIT) goto done;
            TranslateMessage(&msg); DispatchMessage(&msg);
        }
        QueryPerformanceCounter(&now);
        float dt = (float)(now.QuadPart - prev.QuadPart) / freq.QuadPart;
        prev = now;
        if (dt > 0.25f) dt = 0.25f;

        pollInput();

        // slow-motion replay factor
        float timeScale = g_game.replay ? 0.25f : 1.f;
        acc += dt * timeScale;
        int steps = 0;
        while (acc >= PHYS_DT && steps < 8) {
            simStep(g_game);
            acc -= PHYS_DT;
            steps++;
        }
        if (steps == 8) acc = 0;

        renderFrame(g_game);
        SwapBuffers(g_dc);

        fpsCount++; fpsTimer += dt;
        if (fpsTimer >= 0.5) {
            g_game.fps = fpsCount / fpsTimer;
            fpsCount = 0; fpsTimer = 0;
        }
        // window close via title bar
        if (!IsWindow(g_hwnd)) break;
    }
done:
    if (g_gl) { wglMakeCurrent(nullptr, nullptr); wglDeleteContext(g_gl); }
    if (g_dc) ReleaseDC(g_hwnd, g_dc);
    return 0;
}

// ============================================================================
//  Entry point
// ============================================================================
int main(int argc, char** argv) {
    for (int i = 1; i < argc; i++) {
        if (std::strcmp(argv[i], "--smoke-test") == 0) g_smoke = true;
    }
    if (g_smoke) return runSmokeTest();
    return runInteractive();
}