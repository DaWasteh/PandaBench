// ============================================================================
// SPLATTER SKATE - Physics-Driven Gore Skateboarding
// Single-file C++20, ZERO external libraries. Win32 + native OpenGL only.
// Build: see command at end of file.
// ============================================================================
#define _CRT_SECURE_NO_WARNINGS
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <GL/gl.h>
#include <mmsystem.h>
#include <cmath>
#include <cstring>
#include <cstdlib>
#include <string>
#include <vector>
#include <algorithm>
#include <random>
#include <functional>
#include <iostream>

#pragma comment(lib, "opengl32.lib")
#pragma comment(lib, "gdi32.lib")
#pragma comment(lib, "user32.lib")
#pragma comment(lib, "winmm.lib")

static const float PI = 3.14159265358979323846f;
static inline float clampf(float v, float a, float b){ return v<a?a:(v>b?b:v); }
static inline float lerp(float a, float b, float t){ return a+(b-a)*t; }
static inline float deg2rad(float d){ return d*PI/180.0f; }
static inline float rad2deg(float r){ return r*180.0f/PI; }
static std::mt19937 g_rng(1337);
static float frand(float a, float b){ return std::uniform_real_distribution<float>(a,b)(g_rng); }
static int irand(int a, int b){ return std::uniform_int_distribution<int>(a,b)(g_rng); }

// ============================ MATH =========================================
struct Vec3{
    float x=0,y=0,z=0;
    Vec3(){}
    Vec3(float _x,float _y,float _z):x(_x),y(_y),z(_z){}
    Vec3 operator+(const Vec3&o) const { return Vec3(x+o.x,y+o.y,z+o.z); }
    Vec3 operator-(const Vec3&o) const { return Vec3(x-o.x,y-o.y,z-o.z); }
    Vec3 operator*(float s) const { return Vec3(x*s,y*s,z*s); }
    Vec3 operator/(float s) const { return Vec3(x/s,y/s,z/s); }
    Vec3& operator+=(const Vec3&o){ x+=o.x; y+=o.y; z+=o.z; return *this; }
    Vec3& operator-=(const Vec3&o){ x-=o.x; y-=o.y; z-=o.z; return *this; }
    Vec3& operator*=(float s){ x*=s; y*=s; z*=s; return *this; }
    float length() const { return std::sqrt(x*x+y*y+z*z); }
    float lengthSq() const { return x*x+y*y+z*z; }
    Vec3 normalized() const { float l=length(); if(l<1e-6f) return Vec3(0,1,0); return *this/l; }
    float dot(const Vec3&o) const { return x*o.x+y*o.y+z*o.z; }
    Vec3 cross(const Vec3&o) const { return Vec3(y*o.z-z*o.y, z*o.x-x*o.z, x*o.y-y*o.x); }
};
static inline Vec3 operator*(float s,const Vec3&v){ return v*s; }
static Vec3 v_forward(float heading){ return Vec3(std::sin(heading),0, std::cos(heading)); }
static Vec3 v_right(float heading){ return Vec3(std::cos(heading),0, -std::sin(heading)); }

struct Mat4{
    float m[16];
    Mat4(){ std::memset(m,0,sizeof(m)); m[0]=m[5]=m[10]=m[15]=1.0f; }
};
static Mat4 quatToMat(const struct Quat&q);
struct Quat{
    float w=1,x=0,y=0,z=0;
    Quat(){}
    Quat(float _w,float _x,float _y,float _z):w(_w),x(_x),y(_y),z(_z){}
    static Quat axisAngle(Vec3 axis,float ang){
        axis=axis.normalized(); float s=std::sin(ang*0.5f);
        return Quat(std::cos(ang*0.5f), axis.x*s, axis.y*s, axis.z*s);
    }
    Quat operator*(const Quat&o) const {
        return Quat(w*o.w - x*o.x - y*o.y - z*o.z,
                    w*o.x + x*o.w + y*o.z - z*o.y,
                    w*o.y - x*o.z + y*o.w + z*o.x,
                    w*o.z + x*o.y - y*o.x + z*o.w);
    }
    Quat normalized() const { float l=std::sqrt(w*w+x*x+y*y+z*z); if(l<1e-6f) return Quat(); return Quat(w/l,x/l,y/l,z/l); }
    Vec3 rotate(Vec3 v) const {
        Vec3 qv(x,y,z); Vec3 t = qv.cross(v)*2.0f;
        return v + t*w + qv.cross(t);
    }
};
static Mat4 quatToMat(const Quat&q){
    Mat4 r; float w=q.w, x=q.x, y=q.y, z=q.z;
    r.m[0]=1-2*(y*y+z*z); r.m[1]=2*(x*y+z*w);   r.m[2]=2*(x*z-y*w);
    r.m[4]=2*(x*y-z*w);   r.m[5]=1-2*(x*x+z*z); r.m[6]=2*(y*z+x*w);
    r.m[8]=2*(x*z+y*w);   r.m[9]=2*(y*z-x*w);   r.m[10]=1-2*(x*x+y*y);
    r.m[15]=1; return r;
}
// Ray vs AABB (slab test)
struct AABB{ Vec3 mn,mx; };
static bool rayAABB(Vec3 ro, Vec3 rd, const AABB&b, float &tHit){
    float tmin=0.0f,tmax=1e9f;
    float o[3]={ro.x,ro.y,ro.z}, d[3]={rd.x,rd.y,rd.z}, lo[3]={b.mn.x,b.mn.y,b.mn.z}, hi[3]={b.mx.x,b.mx.y,b.mx.z};
    for(int i=0;i<3;i++){
        if(std::fabs(d[i])<1e-8f){ if(o[i]<lo[i]||o[i]>hi[i]) return false; }
        else{ float inv=1.0f/d[i]; float t0=(lo[i]-o[i])*inv, t1=(hi[i]-o[i])*inv; if(inv<0) std::swap(t0,t1);
              tmin=std::max(tmin,t0); tmax=std::min(tmax,t1); if(tmax<tmin) return false; }
    }
    tHit=tmin; return true;
}
static float distPointSeg(Vec3 p, Vec3 a, Vec3 b, float &tOut){
    Vec3 ab=b-a; float len2=ab.lengthSq(); float t=0;
    if(len2>1e-8f) t=clampf((p-a).dot(ab)/len2,0,1);
    tOut=t; return (p-(a+ab*t)).length();
}

// ============================ AUDIO (procedural PCM) ======================
static HWAVEOUT g_waveOut=nullptr;
static WAVEFORMATEX g_wfx{};
static void AudioInit(){
    std::memset(&g_wfx,0,sizeof(g_wfx));
    g_wfx.wFormatTag=WAVE_FORMAT_PCM; g_wfx.nChannels=1; g_wfx.nSamplesPerSec=22050;
    g_wfx.wBitsPerSample=16; g_wfx.nBlockAlign=2; g_wfx.nAvgBytesPerSec=22050*2;
    waveOutOpen(&g_waveOut, WAVE_MAPPER, &g_wfx, 0, 0, CALLBACK_NULL);
}
static void AudioPlaySamples(const std::vector<short>& s){
    if(!g_waveOut||s.empty()) return;
    BYTE* buf=new BYTE[s.size()*2]; std::memcpy(buf,s.data(),s.size()*2);
    WAVEHDR* h=new WAVEHDR(); std::memset(h,0,sizeof(*h));
    h->lpData=(LPSTR)buf; h->dwBufferLength=(DWORD)(s.size()*2); h->dwFlags=0;
    waveOutPrepareHeader(g_waveOut,h,sizeof(*h));
    waveOutWrite(g_waveOut,h,sizeof(*h));
    // buffers intentionally kept allocated for session lifetime (demo-safe)
}
enum SfxId{ S_POP=0,S_GRIND,S_THUD,S_SNAP,S_SPLAT,S_HORN,S_BRAKE,S_WHEEL,S_LAND,S_CRASH,S_GIB,S_PIGEON };
static void PlaySfx(int id, float vol=1.0f){
    if(!g_waveOut) return;
    const int SR=22050; std::vector<short> out;
    auto push=[&](float v){ out.push_back((short)clampf(v*vol,-1,1)*30000.0f); };
    if(id==S_POP){ int n=SR*0.09; for(int i=0;i<n;i++){ float t=(float)i/SR; push((frand(-1,1)*std::exp(-t*60.0f)*0.9f)+(std::sin(2*PI*140*t)*std::exp(-t*40)*0.5f)); } }
    else if(id==S_GRIND){ int n=SR*0.18; for(int i=0;i<n;i++){ float t=(float)i/SR; float nz=frand(-1,1); push(nz*0.55f*std::exp(-t*4.0f)+std::sin(2*PI*4200*t)*0.18f+std::sin(2*PI*7100*t)*0.1f); } }
    else if(id==S_THUD||id==S_LAND){ int n=SR*0.22; for(int i=0;i<n;i++){ float t=(float)i/SR; push(std::sin(2*PI*(70-30*t*4)*t)*std::exp(-t*18)*0.9f+frand(-1,1)*0.2f*std::exp(-t*30)); } }
    else if(id==S_SNAP){ int n=SR*0.12; for(int i=0;i<n;i++){ float t=(float)i/SR; push(frand(-1,1)*std::exp(-t*90)*0.9f + std::sin(2*PI*1800*t)*std::exp(-t*70)*0.3f); } }
    else if(id==S_SPLAT){ int n=SR*0.28; for(int i=0;i<n;i++){ float t=(float)i/SR; push(frand(-1,1)*std::exp(-t*12)*0.6f*0.5f + std::sin(2*PI*220*t)*std::exp(-t*10)*0.4f); } }
    else if(id==S_HORN){ int n=SR*0.7; for(int i=0;i<n;i++){ float t=(float)i/SR; push((std::sin(2*PI*370*t)+std::sin(2*PI*440*t))*0.35f); } }
    else if(id==S_BRAKE){ int n=SR*0.5; for(int i=0;i<n;i++){ float t=(float)i/SR; push(frand(-1,1)*0.45f*(0.5+0.5*std::sin(2*PI*30*t))); } }
    else if(id==S_WHEEL){ int n=SR*0.12; for(int i=0;i<n;i++){ float t=(float)i/SR; push(frand(-1,1)*0.18f+std::sin(2*PI*55*t)*0.15f); } }
    else if(id==S_CRASH){ int n=SR*0.6; for(int i=0;i<n;i++){ float t=(float)i/SR; push(frand(-1,1)*std::exp(-t*8)*0.9f+std::sin(2*PI*55*t)*std::exp(-t*6)*0.7f); } }
    else if(id==S_GIB){ int n=SR*0.35; for(int i=0;i<n;i++){ float t=(float)i/SR; push(frand(-1,1)*std::exp(-t*14)*0.7f+std::sin(2*PI*300*t)*std::exp(-t*12)*0.4f); } }
    else if(id==S_PIGEON){ int n=SR*0.3; for(int i=0;i<n;i++){ float t=(float)i/SR; push(std::sin(2*PI*(900-600*t*3)*t)*std::exp(-t*8)*0.4f+frand(-1,1)*0.2f*std::exp(-t*10)); } }
    AudioPlaySamples(out);
}

// ============================ FONT (5x7 bitmap) ===========================
static const unsigned char FONT5x7[128][7]={
    {0,0,0,0,0,0,0},{0,0,0,0,0,0,0},{0,0,0,0,0,0,0},{0,0,0,0,0,0,0},
    {0,0,0,0,0,0,0},{0,0,0,0,0,0,0},{0,0,0,0,0,0,0},{0,0,0,0,0,0,0},
    {0,0,0,0,0,0,0},{0,0,0,0,0,0,0},{0,0,0,0,0,0,0},{0,0,0,0,0,0,0},
    {0,0,0,0,0,0,0},{0,0,0,0,0,0,0},{0,0,0,0,0,0,0},{0,0,0,0,0,0,0},
    {0,0,0,0,0,0,0},{0,0,0,0,0,0,0},{0,0,0,0,0,0,0},{0,0,0,0,0,0,0},
    {0,0,0,0,0,0,0},{0,0,0,0,0,0,0},{0,0,0,0,0,0,0},{0,0,0,0,0,0,0},
    {0,0,0,0,0,0,0},{0,0,0,0,0,0,0},{0,0,0,0,0,0,0},{0,0,0,0,0,0,0},
    {0,0,0,0,0,0,0},{0,0,0,0,0,0,0},{0,0,0,0,0,0,0},{0,0,0,0,0,0,0},
    {0,0,0,0,0,0,0}, // space
    {0,4,4,4,4,4,0}, // !
    {10,10,10,0,0,0,0}, // "
    {5,7,5,5,5,7,5}, // #
    {0,10,10,31,10,10,0}, // $
    {31,4,15,4,13,4,31}, // %
    {15,16,8,4,2,1,30}, // &
    {0,4,8,0,0,0,0}, // '
    {0,4,8,16,8,4,0}, // (
    {0,2,1,15,1,2,0}, // )
    {8,4,2,1,2,4,8}, // *
    {0,31,0,31,0,0,0}, // +
    {0,1,2,4,0,0,0}, // ,
    {0,0,0,0,0,0,0}, // -
    {0,4,4,0,4,4,0}, // .
    {1,2,4,8,4,2,1}, // /
    {31,16,8,4,2,1,31}, // 0
    {4,12,4,4,4,4,31}, // 1
    {14,17,1,2,4,8,31}, // 2
    {31,2,4,2,1,17,14}, // 3
    {2,6,10,18,31,2,2}, // 4
    {31,8,14,1,1,17,14}, // 5
    {6,8,28,16,15,17,14}, // 6
    {31,1,2,4,8,8,8}, // 7
    {14,17,15,2,15,17,14}, // 8
    {14,17,15,1,13,2,12}, // 9
    {0,0,14,0,14,0,0}, // :
    {0,0,14,0,14,2,1}, // ;
    {8,4,2,1,2,4,8}, // <
    {0,0,31,0,31,0,0}, // =
    {1,2,4,8,16,8,4}, // >
    {31,16,8,4,2,1,0}, // ?
    {14,17,23,21,19,17,14}, // @
    {4,14,17,31,17,17,17}, // A
    {30,17,17,30,17,17,30}, // B
    {15,16,16,16,16,16,15}, // C
    {30,17,17,17,17,17,30}, // D
    {31,8,8,14,8,8,31}, // E
    {31,8,8,14,8,8,8}, // F
    {15,16,16,16,19,17,13}, // G
    {17,17,17,31,17,17,17}, // H
    {31,4,4,4,4,4,31}, // I
    {1,1,1,1,17,14,8}, // J
    {17,10,4,8,4,10,17}, // K
    {8,8,8,8,8,8,31}, // L
    {17,27,19,17,17,17,17}, // M
    {17,17,25,21,19,17,17}, // N
    {15,16,16,16,16,16,15}, // O
    {30,17,17,30,8,8,8}, // P
    {15,16,16,16,23,17,13}, // Q
    {30,17,17,30,18,10,17}, // R
    {14,17,1,2,4,17,14}, // S
    {31,4,4,4,4,4,4}, // T
    {17,17,17,17,17,17,15}, // U
    {17,17,17,17,10,4,2}, // V
    {17,17,17,19,21,21,10}, // W
    {17,10,4,2,4,10,17}, // X
    {31,4,4,4,4,4,4}, // Y
    {31,1,2,4,8,16,31}, // Z
    {6,8,8,8,8,8,6}, // [
    {1,2,4,8,16,2,1}, // backslash
    {24,8,8,8,8,8,24}, // ]
    {0,0,0,0,0,0,0}, // ^
    {0,0,0,0,0,0,0}, // _
    {0,0,0,0,0,0,0}, // `
    {16,24,20,18,17,17,17}, // a
    {12,14,15,14,15,14,13}, // b
    {0,14,16,16,16,16,13}, // c
    {2,12,14,15,15,14,12}, // d
    {0,14,23,16,16,16,14}, // e
    {8,14,8,8,8,8,8}, // f
    {0,13,14,14,14,13,11}, // g
    {6,8,15,8,17,17,17}, // h
    {4,0,12,4,4,4,6}, // i
    {0,1,1,1,15,12,8}, // j
    {16,8,8,12,8,8,19}, // k
    {8,8,8,8,8,8,14}, // l
    {0,26,21,17,17,17,17}, // m
    {0,12,14,8,17,17,17}, // n
    {0,14,17,17,17,17,14}, // o
    {0,14,17,17,30,8,8}, // p
    {0,14,17,17,15,10,4}, // q
    {0,12,14,8,8,8,8}, // r
    {0,14,1,2,4,17,14}, // s
    {6,8,8,8,8,8,0}, // t
    {0,17,17,17,17,17,14}, // u
    {0,17,17,10,4,2,0}, // v
    {0,17,17,21,21,10,4}, // w
    {0,17,10,4,10,17,0}, // x
    {0,17,17,15,5,2,12}, // y
    {0,15,2,4,8,16,15}, // z
    {2,1,2,1,2,1,2}, // {
    {8,4,8,4,8,4,8}, // |
    {4,8,4,8,4,8,4}, // }
    {0,0,0,0,0,0,0}
};
static void drawBitmapText(float x, float y, const std::string& s, float scale, float r, float g, float b){
    glColor3f(r,g,b);
    glBegin(GL_QUADS);
    for(size_t ci=0; ci<s.size(); ci++){
        unsigned char c=(unsigned char)s[ci]; if(c>=128) c='?';
        float cx=x+ci*6.0f*scale;
        for(int row=0; row<7; row++){
            unsigned char bits=FONT5x7[c][row];
            for(int col=0; col<5; col++){
                if(bits & (1<<(4-col))){
                    float px=cx+col*scale, py=y-row*scale;
                    glVertex2f(px,py); glVertex2f(px+scale,py); glVertex2f(px+scale,py-scale); glVertex2f(px,py-scale);
                }
            }
        }
    }
    glEnd();
}
static float textWidth(const std::string& s, float scale){ return (float)s.size()*6.0f*scale; }

// ============================ WORLD / COLLIDERS ===========================
struct BoxCol{ Vec3 mn, mx; float r,g,b; };
struct RailCol{ Vec3 a,b; float radius; };
static std::vector<BoxCol> g_boxes;
static std::vector<RailCol> g_rails;
static float groundHeight(float x, float z){
    float h=0.0f;
    if(x>-38 && x<-18 && std::fabs(z)<9.0f){ float t=clampf((-18.0f-x)/20.0f,0,1); h=std::max(h, 4.5f*std::pow(t,1.5f)); }
    if(x>14 && x<26 && std::fabs(z)<10.0f){ float t=clampf((x-14.0f)/12.0f,0,1); h=std::max(h, 2.0f*t); }
    if(z>-30 && z<-18 && std::fabs(x)<12.0f){ float t=clampf((-18.0f-z)/12.0f,0,1); h=std::max(h, 3.5f*std::pow(t,1.4f)); }
    if(x>2 && x<8 && z>12 && z<18){ float t=clampf((x-2.0f)/6.0f,0,1); h=std::max(h, 1.2f*t*t); }
    if(x>-52 && x<-44 && z>16 && z<28) h=std::max(h,0.15f); // basketball court slab
    return h;
}
static Vec3 groundNormal(float x, float z){
    float e=0.35f; float hx=groundHeight(x+e,z)-groundHeight(x-e,z);
    float hz=groundHeight(x,z+e)-groundHeight(x,z-e);
    return Vec3(-hx/(2*e), 1.0f, -hz/(2*e)).normalized();
}
static float boxTopAt(float x, float z, float yRef){
    float top=groundHeight(x,z);
    for(auto &b: g_boxes){
        if(x>=b.mn.x && x<=b.mx.x && z>=b.mn.z && z<=b.mx.z && yRef>=b.mx.y-0.7f && yRef<b.mx.y+0.8f)
            top=std::max(top, b.mx.y);
    }
    return top;
}
static void initWorld(){
    g_boxes.clear(); g_rails.clear();
    auto addBox=[&](float x0,float y0,float z0,float x1,float y1,float z1,float r,float g,float b){
        g_boxes.push_back({Vec3(x0,y0,z0),Vec3(x1,y1,z1),r,g,b}); };
    // ledges, benches, blocks
    addBox(8,0,-6, 14,1.0,-5, 0.55,0.55,0.58);
    addBox(-8,0,6, -2,1.0,7, 0.55,0.55,0.58);
    addBox(18,0,16, 22,0.9,17.2, 0.45,0.35,0.25);
    addBox(-14,0,-14, -10,0.9,-12.8, 0.45,0.35,0.25);
    addBox(28,0,-4, 31,1.1,-3, 0.6,0.6,0.62);
    addBox(-30,0,14, -26,1.1,15, 0.6,0.6,0.62);
    // stairs (5 steps) at z 22..27
    for(int i=0;i<5;i++) addBox(-4,0,22+i*1.0, 4, (5-i)*0.35f, 23+i*1.0, 0.6,0.6,0.6);
    // fountain base
    addBox(-2,0,28, 2,0.8,32, 0.7,0.7,0.72);
    // subway entrance
    addBox(34,0,-18, 38,1.6,-14, 0.2,0.2,0.25);
    // storefronts
    for(int i=0;i<6;i++) addBox(-38+i*13,0,-24, -26+i*13,5,-21, 0.35+0.05*i,0.22,0.18);
    // basketball fence posts
    addBox(-52,0,16, -51.8,3,16, 0.3,0.3,0.3); addBox(-44,0,16, -43.8,3,16, 0.3,0.3,0.3);
    addBox(-52,0,28, -51.8,3,28, 0.3,0.3,0.3); addBox(-44,0,28, -43.8,3,28, 0.3,0.3,0.3);
    // rails
    g_rails.push_back({Vec3(-3,0.9,24.5), Vec3(3,0.9,24.5), 0.08f}); // stair handrail
    g_rails.push_back({Vec3(6,0.9,-3), Vec3(16,0.9,-3), 0.08f}); // flat bar
    g_rails.push_back({Vec3(-16,0.9,10), Vec3(-16,0.9,20), 0.08f});
    g_rails.push_back({Vec3(20,0.9,6), Vec3(30,0.9,6), 0.08f});
    g_rails.push_back({Vec3(-20,0.9,-12), Vec3(-10,0.9,-12), 0.08f});
}

// ============================ PARTICLES & DECALS ==========================
struct Particle{ bool active=false; Vec3 pos,vel; float life=0,maxLife=1; int type=0; float size=0.1f; float r=1,g=0,b=0; };
static std::vector<Particle> g_parts;
static void initParticles(){ g_parts.resize(2500); }
static void spawnParticle(Vec3 p, Vec3 v, float life, int type, float sz, float r,float g,float b){
    for(auto &pt: g_parts) if(!pt.active){ pt.active=true; pt.pos=p; pt.vel=v; pt.life=life; pt.maxLife=life; pt.type=type; pt.size=sz; pt.r=r; pt.g=g; pt.b=b; return; }
}
struct Decal{ Vec3 pos; float radius; float alpha; float r,g,b; float rot; };
static std::vector<Decal> g_decals;
static void stampDecal(Vec3 p, float rad, float alpha, float r,float g,float b){
    if(g_decals.size()>1800) g_decals.erase(g_decals.begin());
    g_decals.push_back({p, rad, alpha, r,g,b, frand(0,6.28f)});
}
static void spawnBlood(Vec3 p, Vec3 baseVel, int count, float power=1.0f){
    for(int i=0;i<count;i++){
        Vec3 v=baseVel*frand(0.3f,1.0f)+Vec3(frand(-3,3),frand(2,6),frand(-3,3))*power;
        spawnParticle(p,v,frand(0.5f,1.4f),0,frand(0.05f,0.12f), 0.55f,0.02f,0.02f);
    }
    PlaySfx(S_SPLAT, 0.8f);
}
static void spawnGib(Vec3 p, Vec3 v){
    for(int i=0;i<6;i++) spawnParticle(p, v+Vec3(frand(-2,2),frand(1,4),frand(-2,2)), frand(0.8f,1.6f), 1, frand(0.12f,0.28f), frand(0.4f,0.7f),0.1f,0.05f);
    PlaySfx(S_GIB);
}
static void spawnFeathers(Vec3 p){
    for(int i=0;i<24;i++) spawnParticle(p, Vec3(frand(-4,4),frand(1,5),frand(-4,4)), frand(0.8f,1.8f), 2, frand(0.08f,0.18f), 0.9f,0.9f,0.92f);
    for(int i=0;i<10;i++) spawnParticle(p, Vec3(frand(-3,3),frand(1,4),frand(-3,3)), frand(0.4f,1.0f), 0, 0.08f, 0.6f,0.02f,0.02f);
    PlaySfx(S_PIGEON);
}
static void spawnSparks(Vec3 p){
    for(int i=0;i<4;i++) spawnParticle(p, Vec3(frand(-4,4),frand(0.5f,2.5f),frand(-4,4)), frand(0.15f,0.4f), 3, 0.05f, 1.0f,0.75f,0.2f);
}
static void spawnSteam(Vec3 p){ spawnParticle(p, Vec3(frand(-0.2f,0.2f),frand(0.8f,1.6f),frand(-0.2f,0.2f)), frand(0.8f,1.6f), 4, frand(0.25f,0.5f), 0.75f,0.78f,0.8f); }
static void spawnWater(Vec3 p, Vec3 v){ spawnParticle(p,v,frand(0.6f,1.2f),5,0.09f, 0.3f,0.55f,0.95f); }

// ============================ RAGDOLL =====================================
struct RNode{ Vec3 pos, prev; float invMass=1.0f; };
struct RLink{ int a,b; float rest; float maxStretch; bool broken=false; float stress=0; };
struct Ragdoll{
    std::vector<RNode> nodes; std::vector<RLink> links; bool active=false;
    void build(Vec3 origin, float heading, Vec3 vel){
        nodes.clear(); links.clear(); active=true;
        Vec3 f=v_forward(heading), r=v_right(heading);
        auto P=[&](float lx,float ly,float lz){ return origin + r*lx + Vec3(0,ly,0) + f*lz; };
        // 0 pelvis 1 chest 2 head 3 uArmL 4 fArmL 5 handL 6 uArmR 7 fArmR 8 handR 9 thighL 10 shinL 11 footL 12 thighR 13 shinR 14 footR
        Vec3 pp[15]={ P(0,1.0,0), P(0,1.55,0), P(0,1.95,0), P(0.38,1.45,0), P(0.55,1.05,0), P(0.62,0.75,0),
                      P(-0.38,1.45,0), P(-0.55,1.05,0), P(-0.62,0.75,0), P(0.16,0.65,0), P(0.16,0.25,0), P(0.16,0.02,0.08),
                      P(-0.16,0.65,0), P(-0.16,0.25,0), P(-0.16,0.02,0.08) };
        for(int i=0;i<15;i++){ RNode n; n.pos=pp[i]; n.prev=pp[i]-vel*0.016f; n.invMass=1.0f; nodes.push_back(n); }
        auto L=[&](int a,int b,float ms){ float d=(pp[a]-pp[b]).length(); links.push_back({a,b,d,ms,false,0}); };
        L(0,1,1.9f); L(1,2,0.85f); // neck weak
        L(1,3,1.3f); L(3,4,1.25f); L(4,5,1.1f);
        L(1,6,1.3f); L(6,7,1.25f); L(7,8,1.1f);
        L(0,9,1.5f); L(9,10,1.5f); L(10,11,1.4f);
        L(0,12,1.5f); L(12,13,1.5f); L(13,14,1.4f);
        L(9,12,2.2f); L(3,6,2.4f); // cross stabilizers (strong)
    }
};
static int g_trauma=0, g_bonesBroken=0, g_kills=0, g_deaths=0;
static void breakLinkEffect(Ragdoll& rag, RLink& ln){
    if(ln.broken) return; ln.broken=true; g_bonesBroken++; g_trauma+=25;
    Vec3 p=(rag.nodes[ln.a].pos+rag.nodes[ln.b].pos)*0.5f;
    spawnBlood(p, Vec3(0,1,0), 18, 1.2f); spawnGib(p, Vec3(frand(-2,2),2,frand(-2,2)));
    PlaySfx(S_SNAP); PlaySfx(S_GIB);
}
static void updateRagdoll(Ragdoll& rag, float dt){
    if(!rag.active) return;
    const float g=-22.0f;
    for(auto &n: rag.nodes){
        Vec3 vel=(n.pos-n.prev)*0.995f; n.prev=n.pos;
        n.pos+=vel; n.pos.y+=g*dt*dt;
        if(n.pos.y<0.22f){ n.pos.y=0.22f; n.prev.x=n.pos.x*0.7f; n.prev.z=n.pos.z*0.7f; }
        float gh=groundHeight(n.pos.x,n.pos.z);
        if(n.pos.y<gh+0.22f && n.pos.y>gh-0.5f) n.pos.y=gh+0.22f;
    }
    for(int iter=0; iter<4; iter++){
        for(auto &ln: rag.links){
            if(ln.broken) continue;
            Vec3 a=rag.nodes[ln.a].pos, b=rag.nodes[ln.b].pos;
            Vec3 d=b-a; float dist=d.length(); if(dist<1e-5f) continue;
            float diff=(dist-ln.rest)/dist;
            Vec3 corr=d*diff*0.5f;
            rag.nodes[ln.a].pos+=corr; rag.nodes[ln.b].pos-=corr;
            ln.stress=std::fabs(diff);
            if(dist>ln.rest*ln.maxStretch && iter==3){
                breakLinkEffect(rag,ln);
            }
        }
    }
    // box push-out
    for(auto &n: rag.nodes){
        for(auto &bx: g_boxes){
            if(n.pos.x>bx.mn.x && n.pos.x<bx.mx.x && n.pos.z>bx.mn.z && n.pos.z<bx.mx.z && n.pos.y<bx.mx.y && n.pos.y>bx.mn.y){
                if(n.pos.y>bx.mx.y-0.4f) n.pos.y=bx.mx.y+0.22f;
                else { // push along min axis
                    float dx0=n.pos.x-bx.mn.x, dx1=bx.mx.x-n.pos.x, dz0=n.pos.z-bx.mn.z, dz1=bx.mx.z-n.pos.z;
                    float m=std::min(std::min(dx0,dx1),std::min(dz0,dz1));
                    if(m==dx0) n.pos.x=bx.mn.x-0.1f; else if(m==dx1) n.pos.x=bx.mx.x+0.1f;
                    else if(m==dz0) n.pos.z=bx.mn.z-0.1f; else n.pos.z=bx.mx.z+0.1f;
                }
            }
        }
    }
}

// ============================ ENTITIES ====================================
struct Board{
    Vec3 pos{0,0.35,0}, vel{0,0,0};
    Vec3 angVel{0,0,0}; Quat quat{};
    bool isFree=false, grinding=false, manual=false;
    int grindRail=-1; float grindT=0; float grindBalance=0;
    float flipT=0; int flipType=0; float pitch=0; float roll=0; float spin=0;
    float mass=2.2f;
};
struct Skater{
    Vec3 pos{0,0.35,0}, vel{0,0,0};
    float heading=0, speed=0, walkPhase=0, crouch=0;
    bool airborne=false, charging=false; float charge=0;
    bool dead=false, ragdollOn=false, grinding=false, manual=false, manualBalance=0;
    float trickT=0; int pendingTrick=0; float balance=0;
    Ragdoll rag;
    float lastGroundY=0;
};
static Skater g_skater; static Board g_board;
struct Ped{ Vec3 pos; float heading=0, speed=1.2f, phase=0; int state=0; //0 walk 1 sit 2 ragdoll 3 dead
    float r=0.8f,g=0.3f,b=0.3f; Ragdoll rag; Vec3 home; float wanderT=0; };
static std::vector<Ped> g_peds;
struct Car{ Vec3 pos; float heading=0, speed=12, laneZ=0; int dir=1; float r=0.8f,g=0.2f,b=0.2f; float honkT=0; };
static std::vector<Car> g_cars;
struct Pigeon{ Vec3 pos, vel; float flap=0, state=0; //0 perch 1 fly 2 dead
    float homeY=0.15f; };
static std::vector<Pigeon> g_pigeons;
static float g_time=0, g_score=0, g_combo=0, g_mult=1;
static std::vector<std::string> g_feed;
static int g_camMode=0; static bool g_hud=true, g_replay=false; static float g_replayT=0;
static bool g_prevKey[256]={};
static float g_wheelSfxT=0, g_grindSfxT=0;
struct Snapshot{ Vec3 spos; float heading; Vec3 bpos; };
static std::vector<Snapshot> g_history;
static std::string g_lastTrick="";

static bool KeyDown(int vk){ return (GetAsyncKeyState(vk)&0x8000)!=0; }
static bool KeyPressed(int vk){ bool cur=KeyDown(vk); bool p=g_prevKey[vk&255]; g_prevKey[vk&255]=cur; return cur&&!p; }
static void addFeed(const std::string& s){ g_feed.push_back(s); if(g_feed.size()>6) g_feed.erase(g_feed.begin()); }
static void addScore(const std::string& name, float base){
    g_combo+=base*g_mult; g_mult+=0.5f; g_lastTrick=name;
    addFeed(name+" +"+std::to_string((int)(base*g_mult))+" x"+std::to_string((int)g_mult));
}
static void activateRagdoll(Vec3 impulse, float traumaAdd){
    if(g_skater.ragdollOn) return;
    g_skater.ragdollOn=true; g_skater.dead=true; g_skater.airborne=false; g_skater.grinding=false; g_skater.manual=false;
    g_skater.rag.build(g_skater.pos, g_skater.heading, g_skater.vel+impulse);
    g_board.isFree=true; g_board.pos=g_skater.pos+Vec3(0,-0.4,0);
    g_board.vel=g_skater.vel+impulse+Vec3(0,1,0); g_board.angVel=Vec3(frand(-8,8),frand(-6,6),frand(-8,8));
    g_board.grinding=false;
    g_trauma+=(int)traumaAdd; g_deaths++;
    spawnBlood(g_skater.pos+Vec3(0,1.2,0), impulse, 30, 1.5f);
    PlaySfx(S_CRASH); PlaySfx(S_SPLAT);
    addFeed("BAIL! TRAUMA +"+std::to_string((int)traumaAdd));
    if(g_combo>0){ g_score+=g_combo; addFeed("COMBO BANKED "+std::to_string((int)g_combo)); g_combo=0; g_mult=1; }
}
static void respawn(){
    g_skater.pos=Vec3(0,0.35,6); g_skater.vel=Vec3(0,0,0); g_skater.heading=0; g_skater.speed=0;
    g_skater.airborne=false; g_skater.charging=false; g_skater.charge=0; g_skater.dead=false; g_skater.ragdollOn=false;
    g_skater.grinding=false; g_skater.manual=false; g_skater.rag.active=false;
    g_board.isFree=false; g_board.grinding=false; g_board.manual=false; g_board.vel=Vec3(0,0,0); g_board.angVel=Vec3(0,0,0); g_board.quat=Quat(); g_board.pos=g_skater.pos;
    g_combo=0; g_mult=1;
    addFeed("RESPAWN");
}
static void detachBoardForTrick(){ /* board follows skater during tricks; free only on bail */ }

// ============================ PHYSICS =====================================
static void updateBoardFree(float dt){
    if(!g_board.isFree) return;
    g_board.vel.y-=22.0f*dt;
    g_board.vel*= (1.0f-0.15f*dt);
    g_board.angVel*=(1.0f-0.6f*dt);
    g_board.pos+=g_board.vel*dt;
    Quat dq=Quat::axisAngle(g_board.angVel.normalized(), g_board.angVel.length()*dt);
    if(g_board.angVel.lengthSq()>1e-6f) g_board.quat=(dq*g_board.quat).normalized();
    float gh=boxTopAt(g_board.pos.x,g_board.pos.z,g_board.pos.y);
    if(g_board.pos.y<gh+0.12f && g_board.vel.y<=0){
        float impact=std::fabs(g_board.vel.y);
        g_board.pos.y=gh+0.12f;
        if(impact>3.0f){ g_board.vel.y=impact*0.45f; g_board.angVel*=0.6f; PlaySfx(S_THUD,0.7f); spawnBlood(g_board.pos,Vec3(0,1,0),2,0.3f); }
        else { g_board.vel.y=0; g_board.vel.x*=0.85f; g_board.vel.z*=0.85f; g_board.angVel*=0.7f; }
    }
    // box side collision
    for(auto &bx: g_boxes){
        if(g_board.pos.x>bx.mn.x && g_board.pos.x<bx.mx.x && g_board.pos.z>bx.mn.z && g_board.pos.z<bx.mx.z && g_board.pos.y<bx.mx.y && g_board.pos.y>bx.mn.y){
            g_board.vel.y=std::max(g_board.vel.y,1.0f); g_board.vel.x*=-0.4f; g_board.vel.z*=-0.4f; g_board.angVel=Vec3(frand(-6,6),frand(-4,4),frand(-6,6));
            PlaySfx(S_THUD); if(frand(0,1)<0.5f) spawnBlood(g_board.pos,Vec3(0,2,0),8,1.0f);
        }
    }
    // hit peds / pigeons
    for(auto &pd: g_peds) if(pd.state==0||pd.state==1){
        if((pd.pos-g_board.pos).length()<1.1f && g_board.vel.length()>2.0f){
            pd.state=2; pd.rag.build(pd.pos, pd.heading, g_board.vel*1.2f+Vec3(0,3,0));
            g_trauma+=20; g_kills++; g_bonesBroken+=irand(1,3);
            spawnBlood(pd.pos+Vec3(0,1.2,0), g_board.vel, 30, 1.5f); spawnGib(pd.pos, g_board.vel);
            PlaySfx(S_CRASH); addFeed("BOARD KILLED PED!");
            g_board.vel*=-0.3f; g_board.angVel=Vec3(frand(-8,8),frand(-8,8),frand(-8,8));
        }
    }
    for(auto &pg: g_pigeons) if(pg.state!=2){
        if((pg.pos-g_board.pos).length()<0.6f){ pg.state=2; spawnFeathers(pg.pos); g_trauma+=5; g_kills++; addFeed("PIGEON SPLATTER!"); }
    }
}
static void updateSkater(float dt){
    if(g_skater.ragdollOn){ updateRagdoll(g_skater.rag, dt); return; }
    // camera / replay keys handled in frame loop for edges that matter; still check here
    if(KeyPressed('R')){ respawn(); return; }
    if(KeyPressed('B')){ activateRagdoll(Vec3(frand(-2,2),4,frand(-2,2)), 30); return; }
    if(KeyPressed('X')){ g_decals.clear(); addFeed("DECALS CLEARED"); }
    if(KeyPressed('H')) g_hud=!g_hud;
    if(KeyPressed('C')) g_camMode=(g_camMode+1)%3;
    // trick keys (consume on press)
    if(KeyPressed('1')) g_skater.pendingTrick=1;
    if(KeyPressed('2')) g_skater.pendingTrick=2;
    if(KeyPressed('3')) g_skater.pendingTrick=3;
    if(KeyPressed('4')) g_skater.pendingTrick=4;
    if(KeyPressed('5')) g_skater.pendingTrick=5;
    if(KeyPressed('6')){ if(!g_skater.airborne && !g_skater.manual){ g_skater.manual=true; g_skater.manualBalance=0; addFeed("MANUAL"); } }
    if(KeyDown(VK_SPACE) && !g_skater.airborne && !g_skater.charging){ g_skater.charging=true; g_skater.charge=0; }
    if(g_skater.charging && KeyDown(VK_SPACE)) g_skater.charge=clampf(g_skater.charge+dt*1.8f,0,1);
    if(g_skater.charging && !KeyDown(VK_SPACE)){
        g_skater.charging=false; g_skater.airborne=true;
        g_skater.vel.y=5.0f+g_skater.charge*7.0f;
        Vec3 f=v_forward(g_skater.heading);
        g_skater.vel.x=f.x*g_skater.speed; g_skater.vel.z=f.z*g_skater.speed;
        g_skater.crouch=0; PlaySfx(S_POP); g_skater.trickT=0;
        addFeed("OLLIE");
    }
    // grinding
    if(g_skater.grinding){
        auto &rl=g_rails[g_board.grindRail];
        Vec3 dir=(rl.b-rl.a).normalized();
        g_board.grindT+= (g_skater.speed*dt)/std::max(0.1f,(rl.b-rl.a).length());
        if(KeyDown('A')||KeyDown(VK_LEFT)) g_board.grindBalance-=dt*1.6f;
        if(KeyDown('D')||KeyDown(VK_RIGHT)) g_board.grindBalance+=dt*1.6f;
        g_board.grindBalance+=frand(-0.4f,0.4f)*dt*0.5f;
        g_skater.pos=rl.a+(rl.b-rl.a)*clampf(g_board.grindT,0,1)+Vec3(0,0.45f,0);
        g_board.pos=g_skater.pos;
        if(frand(0,1)<0.5f) spawnSparks(g_skater.pos);
        g_grindSfxT-=dt; if(g_grindSfxT<=0){ PlaySfx(S_GRIND,0.7f); g_grindSfxT=0.18f; }
        if(std::fabs(g_board.grindBalance)>1.0f){ g_skater.grinding=false; g_board.grinding=false; g_skater.airborne=true; g_skater.vel=dir*g_skater.speed+Vec3(0,2,0); activateRagdoll(dir*3+Vec3(0,1,0),15); return; }
        if(g_board.grindT>=1.0f||g_board.grindT<=0.0f){ g_skater.grinding=false; g_board.grinding=false; g_skater.airborne=true; g_skater.vel=dir*g_skater.speed+Vec3(0,1.5f,0); }
        return;
    }
    // midair control
    if(g_skater.airborne){
        if(KeyDown('Q')) g_skater.spin+=dt*6.0f;
        if(KeyDown('E')) g_skater.spin-=dt*6.0f;
        g_skater.heading+=g_skater.spin*dt*0.3f;
        if(KeyDown('A')||KeyDown(VK_LEFT)) g_board.roll-=dt*2.0f;
        if(KeyDown('D')||KeyDown(VK_RIGHT)) g_board.roll+=dt*2.0f;
        if(g_skater.pendingTrick!=0){
            g_board.flipType=g_skater.pendingTrick; g_board.flipT=0.001f;
            if(g_skater.pendingTrick==1) addFeed("KICKFLIP");
            if(g_skater.pendingTrick==2) addFeed("HEELFLIP");
            if(g_skater.pendingTrick==3) addFeed("POP SHOVE-IT");
            if(g_skater.pendingTrick==4) addFeed("360 FLIP");
            if(g_skater.pendingTrick==5) addFeed("GRAB");
            g_skater.pendingTrick=0;
        }
        if(g_board.flipT>0) g_board.flipT+=dt*2.2f;
        g_skater.vel.y-=22.0f*dt;
        g_skater.pos+=g_skater.vel*dt;
        float gh=boxTopAt(g_skater.pos.x,g_skater.pos.z,g_skater.pos.y);
        // rail grind catch
        if(g_skater.vel.y<0){
            for(int i=0;i<(int)g_rails.size();i++){
                float t; float d=distPointSeg(g_skater.pos,g_rails[i].a,g_rails[i].b,t);
                if(d<1.0f && std::fabs(g_skater.pos.y-g_rails[i].a.y)<1.0f){
                    g_skater.grinding=true; g_board.grinding=true; g_board.grindRail=i; g_board.grindT=t; g_board.grindBalance=0;
                    g_skater.speed=std::max(4.0f, g_skater.vel.length()*0.8f);
                    addScore("RAIL GRIND",60); PlaySfx(S_GRIND); return;
                }
            }
        }
        if(g_skater.pos.y<=gh+0.35f){
            Vec3 n=groundNormal(g_skater.pos.x,g_skater.pos.z);
            float align=n.dot(Vec3(0,1,0));
            float impact=std::fabs(g_skater.vel.y);
            g_skater.pos.y=gh+0.35f;
            if(impact>9.0f || (g_board.flipT>0 && g_board.flipT<0.9f)){
                // bad landing -> bail
                g_skater.vel.y=0; activateRagdoll(Vec3(0,1,0),20); return;
            }
            // landed
            if(g_board.flipT>=0.9f){
                if(g_board.flipType==1) addScore("KICKFLIP",100);
                else if(g_board.flipType==2) addScore("HEELFLIP",110);
                else if(g_board.flipType==3) addScore("POP SHOVE-IT",90);
                else if(g_board.flipType==4) addScore("360 FLIP",180);
                else if(g_board.flipType==5) addScore("GRAB",50);
            }
            g_board.flipT=0; g_board.flipType=0; g_board.roll=0; g_board.spin=0;
            g_skater.airborne=false; g_skater.vel.y=0;
            g_skater.speed=clampf(std::sqrt(g_skater.vel.x*g_skater.vel.x+g_skater.vel.z*g_skater.vel.z),0,28);
            PlaySfx(S_LAND,0.8f);
            if(impact>5.0f) g_trauma+= (int)(impact*1.5f);
        }
        return;
    }
    // grounded
    g_skater.crouch = g_skater.charging ? g_skater.charge*0.4f : 0;
    Vec3 fwd=v_forward(g_skater.heading);
    Vec3 nrm=groundNormal(g_skater.pos.x,g_skater.pos.z);
    // pump / push
    if(KeyDown('W')||KeyDown(VK_UP)){ g_skater.speed+=dt*9.0f; g_skater.walkPhase+=dt*10.0f; }
    if(KeyDown('S')||KeyDown(VK_DOWN)){ g_skater.speed-=dt*12.0f; }
    // lean steering: speed-dependent turning
    float steer=0;
    if(KeyDown('A')||KeyDown(VK_LEFT)) steer+=1;
    if(KeyDown('D')||KeyDown(VK_RIGHT)) steer-=1;
    float turnRate=clampf(2.2f - g_skater.speed*0.035f, 0.7f, 2.2f);
    g_skater.heading+=steer*turnRate*dt*(g_skater.speed>0.5f?1:0.3f);
    if(g_skater.manual){
        g_skater.manualBalance+=(frand(-1,1)*dt*0.4f);
        if(KeyDown('A')||KeyDown(VK_LEFT)) g_skater.manualBalance-=dt*1.5f;
        if(KeyDown('D')||KeyDown(VK_RIGHT)) g_skater.manualBalance+=dt*1.5f;
        if(std::fabs(g_skater.manualBalance)>1.0f){ g_skater.manual=false; activateRagdoll(Vec3(0,2,0),12); return; }
        if(KeyPressed('6')){ g_skater.manual=false; addScore("MANUAL",40); }
    }
    // slope gravity / pump
    float slopeAcc = -nrm.x*fwd.x*6.0f - nrm.z*fwd.z*6.0f; // crude downhill accel
    g_skater.speed+=slopeAcc*dt;
    g_skater.speed=clampf(g_skater.speed,0,30);
    g_skater.speed*=(1.0f-0.25f*dt); // rolling friction
    Vec3 vel=fwd*g_skater.speed;
    // project onto slope tangent roughly: keep y from ground
    Vec3 newPos=g_skater.pos+vel*dt;
    float newGh=boxTopAt(newPos.x,newPos.z,newPos.y);
    float oldGh=boxTopAt(g_skater.pos.x,g_skater.pos.z,g_skater.pos.y);
    if(newGh < oldGh-1.2f && g_skater.speed>4.0f){
        // launched off lip / edge: preserve velocity with slope launch
        g_skater.airborne=true;
        g_skater.vel=vel+Vec3(0, std::max(2.0f, g_skater.speed*0.25f), 0);
        g_skater.pos=newPos; g_skater.pos.y=oldGh+0.35f;
    } else {
        g_skater.pos=newPos; g_skater.pos.y=newGh+0.35f;
        // wall / box side crash
        for(auto &bx: g_boxes){
            if(g_skater.pos.x>bx.mn.x && g_skater.pos.x<bx.mx.x && g_skater.pos.z>bx.mn.z && g_skater.pos.z<bx.mx.z && g_skater.pos.y<bx.mx.y && g_skater.pos.y>bx.mn.y){
                if(g_skater.speed>6.0f){ activateRagdoll(fwd*4+Vec3(0,2,0),25); return; }
                g_skater.speed=0; g_skater.pos.x-=vel.x*dt; g_skater.pos.z-=vel.z*dt; break;
            }
        }
    }
    g_skater.vel=vel; g_board.pos=g_skater.pos;
    g_board.pitch=clampf(-nrm.x*fwd.x - nrm.z*fwd.z, -0.6f, 0.6f);
    // wheel rolling sound + blood tracks
    g_wheelSfxT-=dt;
    if(g_skater.speed>2 && g_wheelSfxT<=0){ PlaySfx(S_WHEEL, clampf(g_skater.speed/25.0f,0.2f,1.0f)); g_wheelSfxT=0.22f; }
    for(auto &d: g_decals) if((Vec3(d.pos.x,0,d.pos.z)-Vec3(g_skater.pos.x,0,g_skater.pos.z)).length()<d.radius && g_skater.speed>3){
        if(frand(0,1)<0.3f) stampDecal(g_skater.pos, 0.15f, 0.5f, 0.5f,0.02f,0.02f);
        break;
    }
    // car collision
    for(auto &car: g_cars){
        if((car.pos-g_skater.pos).length()<2.6f){
            Vec3 imp=Vec3(car.dir,0,0)*car.speed*0.7f+Vec3(0,3,0);
            g_trauma+=60; PlaySfx(S_HORN); PlaySfx(S_BRAKE);
            activateRagdoll(imp, 70); return;
        }
    }
    // ped collision
    for(auto &pd: g_peds) if(pd.state==0||pd.state==1){
        if((pd.pos-g_skater.pos).length()<1.25f && g_skater.speed>2.5f){
            pd.state=2; pd.rag.build(pd.pos, pd.heading, fwd*g_skater.speed*1.1f+Vec3(0,4,0));
            g_trauma+=20; g_kills++; g_bonesBroken+=irand(1,3);
            spawnBlood(pd.pos+Vec3(0,1.2,0), fwd*g_skater.speed, 30, 1.4f);
            PlaySfx(S_CRASH); addScore("PED SMASH",50); addFeed("PED RAGDOLLED!");
            g_skater.speed*=0.6f;
        }
    }
    // pigeon ground hit
    for(auto &pg: g_pigeons) if(pg.state==0 && (pg.pos-g_skater.pos).length()<1.0f){ pg.state=2; spawnFeathers(pg.pos); g_kills++; g_trauma+=5; addFeed("PIGEON SPLATTER!"); }
}
static void updatePeds(float dt){
    for(auto &pd: g_peds){
        if(pd.state==2){ updateRagdoll(pd.rag, dt); continue; }
        if(pd.state==3) continue;
        if(pd.state==1){ continue; } // sitting
        pd.wanderT-=dt;
        if(pd.wanderT<=0){ pd.wanderT=frand(1,3); pd.heading+=frand(-1.2f,1.2f); }
        // stay on sidewalks: steer back if out of bounds
        if(std::fabs(pd.pos.x)>55) pd.heading+=PI;
        if(std::fabs(pd.pos.z)>30 && pd.pos.z<33) pd.heading+=PI;
        pd.pos+=v_forward(pd.heading)*pd.speed*dt;
        pd.pos.y=groundHeight(pd.pos.x,pd.pos.z);
        pd.phase+=dt*6.0f;
        // car hit
        for(auto &car: g_cars) if((car.pos-pd.pos).length()<2.6f){
            pd.state=2; pd.rag.build(pd.pos,pd.heading, Vec3(car.dir,0,0)*car.speed*0.8f+Vec3(0,4,0));
            g_trauma+=20; g_kills++; spawnBlood(pd.pos+Vec3(0,1.2,0), Vec3(car.dir,2,0), 30, 1.5f); PlaySfx(S_CRASH); PlaySfx(S_HORN);
            addFeed("PED HIT BY CAR!");
        }
    }
}
static void updateCars(float dt){
    for(auto &car: g_cars){
        car.pos.x+=car.dir*car.speed*dt;
        if(car.pos.x>85) car.pos.x=-85; if(car.pos.x<-85) car.pos.x=85;
        car.honkT-=dt;
        if(frand(0,1)<dt*0.05f && car.honkT<=0){ PlaySfx(S_HORN,0.6f); car.honkT=3; }
        // hit free board handled in board update; hit ragdoll skater
        if(g_skater.ragdollOn && (car.pos-g_skater.rag.nodes[0].pos).length()<2.6f){
            spawnBlood(car.pos, Vec3(car.dir,3,0), 20, 1.3f); g_trauma+=15; PlaySfx(S_CRASH);
            for(auto &n: g_skater.rag.nodes) n.pos+=Vec3(car.dir,0.5f,0)*0.3f;
        }
    }
}
static void updatePigeons(float dt){
    for(auto &pg: g_pigeons){
        if(pg.state==2) continue;
        if(pg.state==0){
            if((pg.pos-g_skater.pos).length()<3.2f || (g_board.isFree && (pg.pos-g_board.pos).length()<1.5f)){
                pg.state=1; pg.vel=Vec3(frand(-3,3),frand(4,6),frand(-3,3)); PlaySfx(S_PIGEON,0.5f);
            }
        } else if(pg.state==1){
            pg.flap+=dt*18; pg.vel.y-=4*dt; pg.pos+=pg.vel*dt;
            if(pg.pos.y<0.2f){ pg.pos.y=0.15f; pg.state=0; pg.vel=Vec3(0,0,0); }
            if(g_board.isFree && (pg.pos-g_board.pos).length()<0.6f){ pg.state=2; spawnFeathers(pg.pos); g_kills++; addFeed("PIGEON SPLATTER!"); }
            if(!g_skater.ragdollOn && (pg.pos-g_skater.pos).length()<0.7f && g_skater.airborne){ pg.state=2; spawnFeathers(pg.pos); g_kills++; }
        }
    }
}
static void updateParticles(float dt){
    for(auto &p: g_parts){
        if(!p.active) continue;
        p.life-=dt; if(p.life<=0){ p.active=false; continue; }
        if(p.type==0||p.type==1||p.type==3||p.type==5) p.vel.y-=22*dt*(p.type==5?0.6f:1.0f);
        if(p.type==2) p.vel*= (1-1.2f*dt); // feathers drift
        if(p.type==4) p.vel.y+=dt*0.5f;
        p.pos+=p.vel*dt;
        float gh=groundHeight(p.pos.x,p.pos.z);
        if(p.pos.y<gh+0.05f){
            if(p.type==0){ stampDecal(Vec3(p.pos.x,gh+0.03f,p.pos.z), frand(0.15f,0.45f), frand(0.5f,0.9f), 0.5f,0.02f,0.02f); }
            else if(p.type==1){ stampDecal(Vec3(p.pos.x,gh+0.03f,p.pos.z), frand(0.25f,0.6f), 0.85f, 0.45f,0.08f,0.03f); }
            else if(p.type==5){ if(frand(0,1)<0.3f) stampDecal(Vec3(p.pos.x,gh+0.03f,p.pos.z), 0.2f, 0.25f, 0.3f,0.5f,0.8f); }
            p.active=false;
        }
        // wall/box hit -> decal on ground approximation + stop
        for(auto &bx: g_boxes) if(p.pos.x>bx.mn.x&&p.pos.x<bx.mx.x&&p.pos.z>bx.mn.z&&p.pos.z<bx.mx.z&&p.pos.y<bx.mx.y&&p.pos.y>bx.mn.y){
            if(p.type==0) stampDecal(Vec3(p.pos.x,bx.mx.y+0.03f,p.pos.z), 0.3f, 0.8f, 0.5f,0.02f,0.02f);
            p.active=false; break;
        }
    }
    // ambient: manholes steam + hydrant water
    static float steamT=0, hydT=0; steamT-=dt; hydT-=dt;
    if(steamT<=0){ steamT=0.12f; spawnSteam(Vec3(12,0.2,12)); spawnSteam(Vec3(-18,0.2,-8)); }
    if(hydT<=0){ hydT=0.03f; spawnWater(Vec3(24,0.9,20), Vec3(frand(-0.5f,0.5f),frand(6,8),frand(-1,0))); }
}

// ============================ TEXTURES ====================================
static GLuint g_texAsphalt=0, g_texConcrete=0, g_texBrick=0, g_texWater=0;
static GLuint makeTexture(int w,int h, std::function<void(int,int,unsigned char*,int)> fn){
    std::vector<unsigned char> px(w*h*3);
    for(int y=0;y<h;y++) for(int x=0;x<w;x++){ unsigned char* p=&px[(y*w+x)*3]; fn(x,y,p, (x*73856093)^(y*19349663)); }
    GLuint t; glGenTextures(1,&t); glBindTexture(GL_TEXTURE_2D,t);
    glTexParameteri(GL_TEXTURE_2D,GL_TEXTURE_WRAP_S,GL_REPEAT); glTexParameteri(GL_TEXTURE_2D,GL_TEXTURE_WRAP_T,GL_REPEAT);
    glTexParameteri(GL_TEXTURE_2D,GL_TEXTURE_MAG_FILTER,GL_LINEAR); glTexParameteri(GL_TEXTURE_2D,GL_TEXTURE_MIN_FILTER,GL_LINEAR);
    glTexImage2D(GL_TEXTURE_2D,0,GL_RGB,w,h,0,GL_RGB,GL_UNSIGNED_BYTE,px.data());
    return t;
}
static void initTextures(){
    g_texAsphalt=makeTexture(64,64,[](int x,int y,unsigned char* p,int seed){
        int n=(seed>>8)&31; p[0]=55+n; p[1]=55+n; p[2]=58+n; if((x%16==0)||(y%16==0)){ p[0]=45; p[1]=45; p[2]=45; } });
    g_texConcrete=makeTexture(64,64,[](int x,int y,unsigned char* p,int seed){
        int n=(seed>>7)&23; p[0]=150+n; p[1]=150+n; p[2]=148+n; if(y%16==0){ p[0]=120; p[1]=120; p[2]=120; } });
    g_texBrick=makeTexture(64,64,[](int x,int y,unsigned char* p,int seed){
        int row=y/8; int off=(row%2)*16; if((y%8==0)||((x+off)%32==0)){ p[0]=120; p[1]=110; p[2]=100; }
        else { int n=(seed>>9)&15; p[0]=140+n; p[1]=60+n/2; p[2]=45; } });
    g_texWater=makeTexture(64,64,[](int x,int y,unsigned char* p,int seed){
        int n=(seed>>8)&20; p[0]=20+n; p[1]=60+n; p[2]=120+n; if(((x+y)%12==0)){ p[1]=90; p[2]=160; } });
}

// ============================ RENDER HELPERS ==============================
static void setPerspective(float fov, float aspect, float n, float f){
    float t=std::tan(deg2rad(fov*0.5f));
    float m[16]={}; m[0]=1/(aspect*t); m[5]=1/t; m[10]=(f+n)/(n-f); m[11]=-1; m[14]=2*f*n/(n-f); m[15]=0;
    glMatrixMode(GL_PROJECTION); glLoadIdentity(); glMultMatrixf(m); glMatrixMode(GL_MODELVIEW);
}
static void lookAt(Vec3 eye, Vec3 center, Vec3 up){
    Vec3 f=(center-eye).normalized(); Vec3 s=f.cross(up).normalized(); Vec3 u=s.cross(f);
    float m[16]={ s.x,u.x,-f.x,0, s.y,u.y,-f.y,0, s.z,u.z,-f.z,0, -s.dot(eye),-u.dot(eye),f.dot(eye),1 };
    glLoadIdentity(); glMultMatrixf(m);
}
static void drawBoxMinMax(Vec3 mn, Vec3 mx, float r,float g,float b, GLuint tex=0){
    if(tex){ glEnable(GL_TEXTURE_2D); glBindTexture(GL_TEXTURE_2D,tex); glColor3f(1,1,1); }
    else { glDisable(GL_TEXTURE_2D); glColor3f(r,g,b); }
    float x0=mn.x,y0=mn.y,z0=mn.z, x1=mx.x,y1=mx.y,z1=mx.z;
    glBegin(GL_QUADS);
    // top
    glTexCoord2f(0,0); glVertex3f(x0,y1,z0); glTexCoord2f(1,0); glVertex3f(x1,y1,z0); glTexCoord2f(1,1); glVertex3f(x1,y1,z1); glTexCoord2f(0,1); glVertex3f(x0,y1,z1);
    // bottom
    glTexCoord2f(0,0); glVertex3f(x0,y0,z1); glTexCoord2f(1,0); glVertex3f(x1,y0,z1); glTexCoord2f(1,1); glVertex3f(x1,y0,z0); glTexCoord2f(0,1); glVertex3f(x0,y0,z0);
    // front
    glTexCoord2f(0,0); glVertex3f(x0,y0,z1); glTexCoord2f(1,0); glVertex3f(x1,y0,z1); glTexCoord2f(1,1); glVertex3f(x1,y1,z1); glTexCoord2f(0,1); glVertex3f(x0,y1,z1);
    // back
    glTexCoord2f(0,0); glVertex3f(x1,y0,z0); glTexCoord2f(1,0); glVertex3f(x0,y0,z0); glTexCoord2f(1,1); glVertex3f(x0,y1,z0); glTexCoord2f(0,1); glVertex3f(x1,y1,z0);
    // left
    glTexCoord2f(0,0); glVertex3f(x0,y0,z0); glTexCoord2f(1,0); glVertex3f(x0,y0,z1); glTexCoord2f(1,1); glVertex3f(x0,y1,z1); glTexCoord2f(0,1); glVertex3f(x0,y1,z0);
    // right
    glTexCoord2f(0,0); glVertex3f(x1,y0,z1); glTexCoord2f(1,0); glVertex3f(x1,y0,z0); glTexCoord2f(1,1); glVertex3f(x1,y1,z0); glTexCoord2f(0,1); glVertex3f(x1,y1,z1);
    glEnd(); glDisable(GL_TEXTURE_2D);
}
static void drawSphere(Vec3 c, float r, float cr,float cg,float cb){
    glDisable(GL_TEXTURE_2D); glColor3f(cr,cg,cb);
    glBegin(GL_QUAD_STRIP);
    for(int i=0;i<=6;i++){ float phi=PI*i/6.0f; float y=std::cos(phi)*r;
        for(int j=0;j<=8;j++){ float th=2*PI*j/8.0f; glVertex3f(c.x+std::sin(phi)*std::cos(th)*r, c.y+y, c.z+std::sin(phi)*std::sin(th)*r); } }
    glEnd();
}
static void drawLimb(Vec3 a, Vec3 b, float r, float cr,float cg,float cb){
    glDisable(GL_TEXTURE_2D); glColor3f(cr,cg,cb); glLineWidth((GLfloat)(r*22.0f));
    glBegin(GL_LINES); glVertex3f(a.x,a.y,a.z); glVertex3f(b.x,b.y,b.z); glEnd(); glLineWidth(1);
    drawSphere(a,r,cr,cg,cb); drawSphere(b,r,cr,cg,cb);
}
static void drawRampX(float x0,float x1,float z0,float z1){
    glEnable(GL_TEXTURE_2D); glBindTexture(GL_TEXTURE_2D,g_texConcrete); glColor3f(1,1,1);
    int steps=16; glBegin(GL_QUADS);
    for(int i=0;i<steps;i++){ float xa=lerp(x0,x1,(float)i/steps), xb=lerp(x0,x1,(float)(i+1)/steps);
        float ya=groundHeight(xa,0), yb=groundHeight(xb,0);
        glTexCoord2f(i*0.5f,0); glVertex3f(xa,ya,z0); glTexCoord2f((i+1)*0.5f,0); glVertex3f(xb,yb,z0);
        glTexCoord2f((i+1)*0.5f,1); glVertex3f(xb,yb,z1); glTexCoord2f(i*0.5f,1); glVertex3f(xa,ya,z1); }
    glEnd(); glDisable(GL_TEXTURE_2D);
}
static void drawRampZ(float z0,float z1,float x0,float x1){
    glEnable(GL_TEXTURE_2D); glBindTexture(GL_TEXTURE_2D,g_texConcrete); glColor3f(1,1,1);
    int steps=14; glBegin(GL_QUADS);
    for(int i=0;i<steps;i++){ float za=lerp(z0,z1,(float)i/steps), zb=lerp(z0,z1,(float)(i+1)/steps);
        float ya=groundHeight(0,za), yb=groundHeight(0,zb);
        glTexCoord2f(i*0.5f,0); glVertex3f(x0,ya,za); glTexCoord2f((i+1)*0.5f,0); glVertex3f(x0,yb,zb);
        glTexCoord2f((i+1)*0.5f,1); glVertex3f(x1,yb,zb); glTexCoord2f(i*0.5f,1); glVertex3f(x1,ya,za); }
    glEnd(); glDisable(GL_TEXTURE_2D);
}
static void drawBoardMesh(){
    glDisable(GL_TEXTURE_2D);
    // deck
    glColor3f(0.85f,0.25f,0.1f);
    glBegin(GL_QUADS);
    glVertex3f(-0.4,0,-0.1); glVertex3f(0.4,0,-0.1); glVertex3f(0.4,0,0.1); glVertex3f(-0.4,0,0.1);
    glVertex3f(-0.4,0.06,-0.1); glVertex3f(0.4,0.06,-0.1); glVertex3f(0.4,0.06,0.1); glVertex3f(-0.4,0.06,0.1);
    glEnd();
    glColor3f(0.1f,0.1f,0.1f);
    float wx[4]={-0.28,0.28,-0.28,0.28}; float wz[4]={-0.14, -0.14, 0.14, 0.14};
    for(int i=0;i<4;i++){ glBegin(GL_QUADS); glVertex3f(wx[i]-0.06,-0.08,wz[i]); glVertex3f(wx[i]+0.06,-0.08,wz[i]); glVertex3f(wx[i]+0.06,0.02,wz[i]); glVertex3f(wx[i]-0.06,0.02,wz[i]); glEnd(); }
}
static void drawHumanoid(Vec3 pos, float heading, float phase, float crouch, float r,float g,float b, bool pushing){
    glPushMatrix(); glTranslatef(pos.x, pos.y, pos.z); glRotatef(rad2deg(heading),0,1,0);
    float hipY=0.95f-crouch*0.25f;
    // legs
    float sw = pushing? std::sin(phase)*0.35f : 0.05f;
    glColor3f(0.15f,0.15f,0.2f);
    // use boxes for legs
    drawBoxMinMax(Vec3(-0.18,0.15,-0.07+sw*0.4f), Vec3(-0.05,hipY,0.07+sw*0.4f), 0.15f,0.15f,0.2f);
    drawBoxMinMax(Vec3(0.05,0.15,-0.07-sw*0.4f), Vec3(0.18,hipY,0.07-sw*0.4f), 0.15f,0.15f,0.2f);
    // torso
    drawBoxMinMax(Vec3(-0.22,hipY,-0.14), Vec3(0.22,hipY+0.55,0.14), r,g,b);
    // head
    drawSphere(Vec3(0,hipY+0.75,0), 0.16f, 0.85f,0.65f,0.5f);
    // arms
    drawLimb(Vec3(-0.28,hipY+0.5,0), Vec3(-0.38,hipY+0.15,0.1f+sw*0.2f), 0.07f, r,g,b);
    drawLimb(Vec3(0.28,hipY+0.5,0), Vec3(0.38,hipY+0.15,-0.1f-sw*0.2f), 0.07f, r,g,b);
    glPopMatrix();
}
static void drawRagdollMesh(const Ragdoll& rag){
    if(!rag.active) return;
    auto &n=rag.nodes;
    // torso / head / limbs as thick lines
    drawLimb(n[0].pos, n[1].pos, 0.16f, 0.75f,0.2f,0.15f);
    drawLimb(n[1].pos, n[2].pos, 0.11f, 0.75f,0.2f,0.15f);
    drawSphere(n[2].pos, 0.17f, 0.85f,0.6f,0.45f);
    drawLimb(n[1].pos, n[3].pos, 0.07f, 0.75f,0.2f,0.15f); drawLimb(n[3].pos, n[4].pos, 0.06f, 0.75f,0.2f,0.15f); drawSphere(n[5].pos,0.07f,0.85f,0.6f,0.45f);
    drawLimb(n[1].pos, n[6].pos, 0.07f, 0.75f,0.2f,0.15f); drawLimb(n[6].pos, n[7].pos, 0.06f, 0.75f,0.2f,0.15f); drawSphere(n[8].pos,0.07f,0.85f,0.6f,0.45f);
    drawLimb(n[0].pos, n[9].pos, 0.09f, 0.15f,0.15f,0.2f); drawLimb(n[9].pos, n[10].pos, 0.08f, 0.15f,0.15f,0.2f); drawSphere(n[11].pos,0.08f,0.85f,0.6f,0.45f);
    drawLimb(n[0].pos, n[12].pos, 0.09f, 0.15f,0.15f,0.2f); drawLimb(n[12].pos, n[13].pos, 0.08f, 0.15f,0.15f,0.2f); drawSphere(n[14].pos,0.08f,0.85f,0.6f,0.45f);
    // broken bone markers: red glow at broken links
    for(auto &ln: rag.links) if(ln.broken) drawSphere((n[ln.a].pos+n[ln.b].pos)*0.5f, 0.1f, 1,0,0);
}
static void drawCar(const Car& car){
    glPushMatrix(); glTranslatef(car.pos.x,0,car.pos.z); glRotatef(rad2deg(car.heading),0,1,0);
    drawBoxMinMax(Vec3(-1.9,0.3,-0.9), Vec3(1.9,1.0,0.9), car.r,car.g,car.b, g_texBrick);
    drawBoxMinMax(Vec3(-0.9,1.0,-0.8), Vec3(0.9,1.5,0.8), 0.15f,0.2f,0.25f);
    glDisable(GL_TEXTURE_2D); glColor3f(0.1f,0.1f,0.1f);
    float wx[4]={-1.3,1.3,-1.3,1.3}; float wz[4]={-0.9, -0.9, 0.9, 0.9};
    for(int i=0;i<4;i++){ glBegin(GL_QUADS); glVertex3f(wx[i]-0.3,0.2,wz[i]-0.12); glVertex3f(wx[i]+0.3,0.2,wz[i]-0.12); glVertex3f(wx[i]+0.3,0.7,wz[i]-0.12); glVertex3f(wx[i]-0.3,0.7,wz[i]-0.12); glEnd(); }
    glPopMatrix();
}
static void renderWorld(){
    glClearColor(0.08f,0.10f,0.14f,1); glClear(GL_COLOR_BUFFER_BIT|GL_DEPTH_BUFFER_BIT);
    // camera
    Vec3 eye, tgt; float fov=70;
    Vec3 focus = g_skater.ragdollOn ? g_skater.rag.nodes[0].pos : g_skater.pos;
    if(g_replay && !g_history.empty()){
        int idx=clampf((int)g_replayT,0,(int)g_history.size()-1);
        auto &sn=g_history[idx]; eye=sn.spos+Vec3(0,2.2,0)-v_forward(sn.heading)*5.0f; tgt=sn.spos+Vec3(0,1,0); fov=75;
    } else if(g_camMode==0){
        eye=focus-v_forward(g_skater.heading)*6.0f+Vec3(0,3.0f,0); tgt=focus+Vec3(0,1,0)+v_forward(g_skater.heading)*4.0f;
    } else if(g_camMode==1){ // low fisheye
        eye=focus-v_forward(g_skater.heading)*3.2f+Vec3(0,1.1f,0); tgt=focus+Vec3(0,0.8f,0)+v_forward(g_skater.heading)*3.0f; fov=105;
    } else { // orbit
        float a=g_time*0.5f; eye=focus+Vec3(std::cos(a)*8,3.2f,std::sin(a)*8); tgt=focus+Vec3(0,1,0);
    }
    setPerspective(fov, 1280.0f/720.0f, 0.1f, 300.0f);
    lookAt(eye,tgt,Vec3(0,1,0));
    // sun light
    GLfloat lp[4]={20,40,10,0}; glLightfv(GL_LIGHT0,GL_POSITION,lp);
    // ground
    glEnable(GL_TEXTURE_2D); glBindTexture(GL_TEXTURE_2D,g_texAsphalt); glColor3f(1,1,1);
    glBegin(GL_QUADS); glTexCoord2f(0,0); glVertex3f(-90,0,-45); glTexCoord2f(20,0); glVertex3f(90,0,-45); glTexCoord2f(20,5); glVertex3f(90,0,45); glTexCoord2f(0,5); glVertex3f(-90,0,45); glEnd();
    glDisable(GL_TEXTURE_2D);
    // street
    drawBoxMinMax(Vec3(-90,-0.05,32), Vec3(90,0.02,46), 0.12f,0.12f,0.12f);
    // river
    glEnable(GL_TEXTURE_2D); glBindTexture(GL_TEXTURE_2D,g_texWater); glColor3f(0.9,0.95,1.0);
    glBegin(GL_QUADS); glTexCoord2f(0,0); glVertex3f(-90,-1.2,-48); glTexCoord2f(20,0); glVertex3f(90,-1.2,-48); glTexCoord2f(20,6); glVertex3f(90,-1.2,-92); glTexCoord2f(0,6); glVertex3f(-90,-1.2,-92); glEnd(); glDisable(GL_TEXTURE_2D);
    // ramps
    drawRampX(-38,-18,-9,9); drawRampX(14,26,-10,10); drawRampZ(-30,-18,-12,12); drawRampX(2,8,12,18);
    // boxes
    for(auto &b: g_boxes) drawBoxMinMax(b.mn,b.mx,b.r,b.g,b.b, (b.mx.y-b.mn.y>2.5f? g_texBrick:g_texConcrete));
    // rails
    for(auto &rl: g_rails){
        glDisable(GL_TEXTURE_2D); glColor3f(0.75f,0.75f,0.8f); glLineWidth(5);
        glBegin(GL_LINES); glVertex3f(rl.a.x,rl.a.y,rl.a.z); glVertex3f(rl.b.x,rl.b.y,rl.b.z); glEnd(); glLineWidth(1);
        glColor3f(0.4f,0.4f,0.4f); glLineWidth(2);
        glBegin(GL_LINES); glVertex3f(rl.a.x,0,rl.a.z); glVertex3f(rl.a.x,rl.a.y,rl.a.z); glVertex3f(rl.b.x,0,rl.b.z); glVertex3f(rl.b.x,rl.b.y,rl.b.z); glEnd(); glLineWidth(1);
    }
    // skyline (NJ)
    for(int i=0;i<16;i++){ float x=-80+i*11+((i%3)*2); float h=18+((i*37)%22); drawBoxMinMax(Vec3(x,0,-96), Vec3(x+8,h,-88), 0.18f+0.02*i,0.18f,0.22f, g_texBrick); }
    // bridge
    drawBoxMinMax(Vec3(-90,6,-62), Vec3(90,7,-58), 0.35f,0.35f,0.35f);
    for(int i=0;i<10;i++){ float x=-80+i*18; drawBoxMinMax(Vec3(x,7,-60), Vec3(x+0.5,20,-60), 0.3f,0.3f,0.3f); }
    // bridge traffic dots
    for(int i=0;i<6;i++){ float bx=-80+fmod(g_time*14+i*27,160); drawBoxMinMax(Vec3(bx,7.2,-60.5), Vec3(bx+1.2,7.8,-59.5), 0.9f,0.7f,0.2f); }
    // fountain center + hydrant + manholes
    drawBoxMinMax(Vec3(-0.4,0.8,29.6), Vec3(0.4,2.2,30.4), 0.8f,0.8f,0.85f);
    drawBoxMinMax(Vec3(23.8,0,19.8), Vec3(24.2,0.9,20.2), 0.8f,0.1f,0.1f);
    drawSphere(Vec3(12,0.05,12),0.7f,0.25f,0.25f,0.25f); drawSphere(Vec3(-18,0.05,-8),0.7f,0.25f,0.25f,0.25f);
    // trees
    for(int i=0;i<5;i++){ float x=-45+i*22; drawBoxMinMax(Vec3(x,0,-14),Vec3(x+0.4,2.5,-13.6),0.35f,0.22f,0.1f); drawSphere(Vec3(x+0.2,3.4,-13.8),1.3f,0.15f,0.4f,0.12f); }
    // decals (blood pools / splats)
    glDisable(GL_DEPTH_TEST);
    for(auto &d: g_decals){
        glColor4f(d.r,d.g,d.b,d.alpha);
        glBegin(GL_QUADS);
        float c=std::cos(d.rot), s=std::sin(d.rot);
        for(int k=0;k<4;k++){ float a=d.rot+k*PI*0.5f; glVertex3f(d.pos.x+std::cos(a)*d.radius, d.pos.y, d.pos.z+std::sin(a)*d.radius); }
        glEnd();
    }
    glEnable(GL_DEPTH_TEST); glColor4f(1,1,1,1);
    // skater / board
    if(g_skater.ragdollOn){ drawRagdollMesh(g_skater.rag); }
    else {
        drawHumanoid(g_skater.pos+Vec3(0,0.35,0), g_skater.heading, g_skater.walkPhase, g_skater.crouch, 0.15f,0.55f,0.9f, KeyDown('W'));
        if(!g_board.isFree){
            glPushMatrix(); glTranslatef(g_board.pos.x, g_board.pos.y, g_board.pos.z);
            glRotatef(rad2deg(g_skater.heading),0,1,0);
            if(g_board.flipT>0){ float a=g_board.flipT*2*PI; if(g_board.flipType==1||g_board.flipType==2) glRotatef(rad2deg(a),0,0,1); else if(g_board.flipType==3) glRotatef(rad2deg(a),0,1,0); else if(g_board.flipType==4){ glRotatef(rad2deg(a),0,1,0); glRotatef(rad2deg(a),1,0,0);} }
            glRotatef(rad2deg(g_board.roll*30),0,0,1);
            drawBoardMesh(); glPopMatrix();
        }
    }
    if(g_board.isFree){
        glPushMatrix(); glTranslatef(g_board.pos.x,g_board.pos.y,g_board.pos.z);
        Mat4 mm=quatToMat(g_board.quat); glMultMatrixf(mm.m); drawBoardMesh(); glPopMatrix();
    }
    // peds
    for(auto &pd: g_peds){
        if(pd.state==2) drawRagdollMesh(pd.rag);
        else if(pd.state==0) drawHumanoid(pd.pos+Vec3(0,0,0), pd.heading, pd.phase, 0, pd.r,pd.g,pd.b, true);
        else if(pd.state==1) drawHumanoid(pd.pos+Vec3(0,-0.45,0), pd.heading, 0, 0.6f, pd.r,pd.g,pd.b, false);
    }
    // cars
    for(auto &car: g_cars) drawCar(car);
    // pigeons
    for(auto &pg: g_pigeons){
        if(pg.state==2) continue;
        glDisable(GL_TEXTURE_2D); glColor3f(0.45f,0.45f,0.5f);
        drawSphere(pg.pos,0.18f,0.45f,0.45f,0.5f);
        float w=std::sin(pg.flap)*0.35f;
        glBegin(GL_TRIANGLES);
        glVertex3f(pg.pos.x,pg.pos.y,pg.pos.z); glVertex3f(pg.pos.x-0.45,pg.pos.y+w,pg.pos.z); glVertex3f(pg.pos.x-0.1,pg.pos.y,pg.pos.z+0.1);
        glVertex3f(pg.pos.x,pg.pos.y,pg.pos.z); glVertex3f(pg.pos.x+0.45,pg.pos.y+w,pg.pos.z); glVertex3f(pg.pos.x+0.1,pg.pos.y,pg.pos.z+0.1);
        glEnd();
    }
    // particles
    glDisable(GL_LIGHTING);
    for(auto &p: g_parts) if(p.active){
        float fade=clampf(p.life/p.maxLife,0,1);
        glColor4f(p.r,p.g,p.b, fade);
        if(p.type==1) drawSphere(p.pos,p.size,p.r,p.g,p.b);
        else { glBegin(GL_POINTS); glVertex3f(p.pos.x,p.pos.y,p.pos.z); glEnd(); }
    }
    glColor4f(1,1,1,1); glEnable(GL_LIGHTING);
}
static void renderHUD(){
    glMatrixMode(GL_PROJECTION); glLoadIdentity(); glOrtho(0,1280,720,0,-1,1);
    glMatrixMode(GL_MODELVIEW); glLoadIdentity();
    glDisable(GL_DEPTH_TEST); glDisable(GL_LIGHTING); glDisable(GL_TEXTURE_2D);
    // vignette-ish top bar
    glColor4f(0,0,0,0.45f); glBegin(GL_QUADS); glVertex2f(0,0); glVertex2f(1280,0); glVertex2f(1280,28); glVertex2f(0,28); glEnd();
    drawBitmapText(10,18,"SPLATTER SKATE",2,1,0.3f,0.1f);
    drawBitmapText(400,18,"SCORE "+std::to_string((int)g_score)+"  COMBO "+std::to_string((int)g_combo)+"  x"+std::to_string((int)g_mult),1.4f,1,1,0.6f);
    if(g_hud){
        drawBitmapText(10,50,"SPEED "+std::to_string((int)(g_skater.speed*3.6f))+" KM/H",1.4f,1,1,1);
        drawBitmapText(10,72,"TRAUMA "+std::to_string(g_trauma)+"  BONES "+std::to_string(g_bonesBroken)+"  KILLS "+std::to_string(g_kills)+"  BAILS "+std::to_string(g_deaths),1.4f,1,0.4f,0.2f);
        drawBitmapText(10,94,"CAM "+std::to_string(g_camMode)+" (C)  HUD H  REPLAY P  BAIL B  RESPAWN R  CLEAR X",1.2f,0.8f,0.8f,0.8f);
        drawBitmapText(10,112,"WASD PUSH/LEAN  SPACE OLLIE  1 KICKFLIP 2 HEELFLIP 3 SHOVE-IT 4 360FLIP 5 GRAB 6 MANUAL",1.2f,0.8f,0.8f,0.8f);
        drawBitmapText(10,130,"Q/E SPIN  A/D GRIND BALANCE  HALL OF MEAT MODE ON",1.2f,0.8f,0.8f,0.8f);
        // feed
        int yi=155; for(int i=(int)g_feed.size()-1;i>=0 && i>(int)g_feed.size()-5; --i){ drawBitmapText(10,yi,g_feed[i],1.3f,1,0.9f,0.3f); yi+=20; }
        if(g_skater.charging){
            glColor3f(1,0.3f,0.1f); glBegin(GL_QUADS); glVertex2f(500,690); glVertex2f(500+300*g_skater.charge,690); glVertex2f(500+300*g_skater.charge,702); glVertex2f(500,702); glEnd();
            drawBitmapText(500,682,"OLLIE CHARGE",1.2f,1,1,1);
        }
        if(g_skater.manual) drawBitmapText(500,40,"MANUAL! BALANCE A/D",1.6f,1,0.9f,0.2f);
        if(g_skater.grinding) drawBitmapText(500,40,"GRINDING! BALANCE A/D",1.6f,0.6f,0.9f,1);
        if(g_replay) drawBitmapText(480,50,"<<< SLOW-MO INSTANT REPLAY >>>",2,1,0.3f,0.3f);
    }
    glEnable(GL_DEPTH_TEST); glEnable(GL_LIGHTING);
}

// ============================ WIN32 MAIN ==================================
static HWND g_hwnd=nullptr; static HDC g_hdc=nullptr; static HGLRC g_hglrc=nullptr;
static LRESULT CALLBACK WndProc(HWND h, UINT msg, WPARAM w, LPARAM l){
    if(msg==WM_DESTROY){ PostQuitMessage(0); return 0; }
    if(msg==WM_SIZE){ if(g_hdc){ glViewport(0,0,LOWORD(l),HIWORD(l)); } return 0; }
    return DefWindowProc(h,msg,w,l);
}
static void spawnWorld(){
    g_peds.clear();
    for(int i=0;i<8;i++){ Ped p; p.pos=Vec3(frand(-40,40),0, frand(-12,28)); p.heading=frand(0,6.28f); p.speed=frand(0.8f,1.6f); p.state=(i==5||i==6)?1:0; p.r=frand(0.3f,0.9f); p.g=frand(0.2f,0.6f); p.b=frand(0.2f,0.8f); p.home=p.pos; g_peds.push_back(p); }
    g_cars.clear();
    Car c1; c1.pos=Vec3(-40,0,34); c1.laneZ=34; c1.dir=1; c1.speed=13; c1.heading=PI/2; c1.r=0.9f; c1.g=0.7f; c1.b=0.15f; g_cars.push_back(c1);
    Car c2; c2.pos=Vec3(30,0,42); c2.laneZ=42; c2.dir=-1; c2.speed=15; c2.heading=-PI/2; c2.r=0.2f; c2.g=0.3f; c2.b=0.9f; g_cars.push_back(c2);
    Car c3; c3.pos=Vec3(0,0,34); c3.laneZ=34; c3.dir=1; c3.speed=10; c3.heading=PI/2; c3.r=0.8f; c3.g=0.2f; c3.b=0.2f; g_cars.push_back(c3);
    g_pigeons.clear();
    for(int i=0;i<12;i++){ Pigeon pg; pg.pos=Vec3(frand(-25,25),0.15f,frand(-10,20)); pg.state=0; g_pigeons.push_back(pg); }
}
int WINAPI WinMain(HINSTANCE hInst, HINSTANCE, LPSTR, int){
    AudioInit(); initWorld(); initParticles(); spawnWorld(); respawn();
    WNDCLASSEX wc{}; wc.cbSize=sizeof(wc); wc.style=CS_OWNDC|CS_HREDRAW|CS_VREDRAW; wc.lpfnWndProc=WndProc;
    wc.hInstance=hInst; wc.lpszClassName="SplatterSkate"; wc.hCursor=LoadCursor(nullptr,IDC_ARROW);
    RegisterClassEx(&wc);
    g_hwnd=CreateWindowEx(0,"SplatterSkate","SPLATTER SKATE - Hall of Meat", WS_OVERLAPPEDWINDOW|WS_VISIBLE, 100,60,1280,760,nullptr,nullptr,hInst,nullptr);
    g_hdc=GetDC(g_hwnd);
    PIXELFORMATDESCRIPTOR pfd{}; pfd.nSize=sizeof(pfd); pfd.nVersion=1; pfd.dwFlags=PFF_DRAW_TO_WINDOW|PFF_SUPPORT_OPENGL|PFF_DOUBLEBUFFER; pfd.iPixelType=PFD_TYPE_RGBA; pfd.cColorBits=24; pfd.cDepthBits=24;
    int pf=ChoosePixelFormat(g_hdc,&pfd); SetPixelFormat(g_hdc,pf,&pfd);
    g_hglrc=wglCreateContext(g_hdc); wglMakeCurrent(g_hdc,g_hglrc);
    glEnable(GL_DEPTH_TEST); glEnable(GL_LIGHTING); glEnable(GL_LIGHT0);
    GLfloat amb[4]={0.45f,0.45f,0.45f,1}; GLfloat dif[4]={0.9f,0.9f,0.85f,1};
    glLightModelfv(GL_LIGHT_MODEL_AMBIENT,amb); glLightfv(GL_LIGHT0,GL_DIFFUSE,dif);
    glEnable(GL_FOG); glFogf(GL_FOG_MODE,GL_LINEAR); glFogf(GL_FOG_START,60); glFogf(GL_FOG_END,160); glFogfv(GL_FOG_COLOR,(GLfloat[]){0.08f,0.1f,0.14f,1});
    glEnable(GL_TEXTURE_2D); glEnable(GL_BLEND); glBlendFunc(GL_SRC_ALPHA,GL_ONE_MINUS_SRC_ALPHA);
    initTextures();
    addFeed("WELCOME TO THE WATERFRONT"); addFeed("PRESS B TO RAGDOLL LAUNCH");
    const float FIXED=1.0f/120.0f; float acc=0; DWORD last=GetTickCount(); int frames=0; DWORD fpsT=last; int fps=0;
    bool running=true;
    while(running){
        MSG msg; while(PeekMessage(&msg,nullptr,0,0,PM_REMOVE)){ if(msg.message==WM_QUIT) running=false; TranslateMessage(&msg); DispatchMessage(&msg); }
        DWORD now=GetTickCount(); float dtReal=clampf((now-last)/1000.0f,0,0.05f); last=now; g_time+=dtReal;
        if(KeyPressed('P')){ if(!g_replay && g_history.size()>30){ g_replay=true; g_replayT=0; } else g_replay=false; }
        if(g_replay){
            g_replayT+=dtReal*0.25f*120.0f; // slow-mo playback index
            if(g_replayT>=(float)g_history.size()) g_replay=false;
            renderWorld(); renderHUD(); SwapBuffers(g_hdc);
            frames++; if(now-fpsT>=1000){ fps=frames; frames=0; fpsT=now; }
            continue;
        }
        acc+=dtReal;
        while(acc>=FIXED){
            updateSkater(FIXED);
            if(g_board.isFree) updateBoardFree(FIXED);
            updatePeds(FIXED); updateCars(FIXED); updatePigeons(FIXED); updateParticles(FIXED);
            if(g_combo>0 && !g_skater.airborne && !g_skater.grinding && !g_skater.ragdollOn){
                // bank combo after short delay handled by respawn/bail only; keep combo until bail
            }
            acc-=FIXED;
        }
        // record history (render-rate)
        g_history.push_back({g_skater.pos, g_skater.heading, g_board.pos});
        if(g_history.size()>720) g_history.erase(g_history.begin());
        renderWorld(); renderHUD();
        // FPS debug in title bar (cheap)
        frames++; if(now-fpsT>=1000){ fps=frames; frames=0; fpsT=now;
            std::string t="SPLATTER SKATE  FPS "+std::to_string(fps)+"  SCORE "+std::to_string((int)g_score)+"  TRAUMA "+std::to_string(g_trauma);
            SetWindowText(g_hwnd,t.c_str());
        }
        SwapBuffers(g_hdc);
    }
    if(g_hglrc){ wglMakeCurrent(nullptr,nullptr); wglDeleteContext(g_hglrc); }
    return 0;
}