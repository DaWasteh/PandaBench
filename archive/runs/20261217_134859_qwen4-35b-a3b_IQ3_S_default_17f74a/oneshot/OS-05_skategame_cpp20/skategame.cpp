// ============================================================================
//  SPLAT PARK '01 — single-file splatter skate game (C++20, zero dependencies)
//  Win32 + legacy OpenGL + winmm PCM synth audio. Everything from scratch.
//
//  BUILD (MSVC):    cl /nologo /std:c++20 /EHsc /O2 splatskate.cpp
//  BUILD (MinGW):   g++ -std=c++20 -O2 -o splatskate.exe splatskate.cpp ^
//                   -lopengl32 -lgdi32 -luser32 -lwinmm
// ============================================================================
#define NOMINMAX
#include <windows.h>
#include <mmsystem.h>
#include <gl/gl.h>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <cstdint>
#include <string>
#include <vector>
#include <random>
#include <algorithm>

#pragma comment(lib,"opengl32.lib")
#pragma comment(lib,"gdi32.lib")
#pragma comment(lib,"user32.lib")
#pragma comment(lib,"winmm.lib")

// ------------------------------------------------------------------ utils --
static std::mt19937 g_rng(0xC0FFEE);
static double rnd(){return std::uniform_real_distribution<double>(0,1)(g_rng);}
static double rnd(double a,double b){return a+(b-a)*rnd();}
static double clampd(double v,double a,double b){return v<a?a:(v>b?b:v);}
static float F(double v){return (float)v;}

// ------------------------------------------------------------------- math --
struct Vec3{
    double x=0,y=0,z=0;
    Vec3(){} Vec3(double a,double b,double c){x=a;y=b;z=c;}
    Vec3 operator+(const Vec3&o)const{return{x+o.x,y+o.y,z+o.z};}
    Vec3 operator-(const Vec3&o)const{return{x-o.x,y-o.y,z-o.z};}
    Vec3 operator-()const{return{-x,-y,-z};}
    Vec3 operator*(double s)const{return{x*s,y*s,z*s};}
    Vec3& operator+=(const Vec3&o){x+=o.x;y+=o.y;z+=o.z;return *this;}
    Vec3& operator-=(const Vec3&o){x-=o.x;y-=o.y;z-=o.z;return *this;}
    double dot(const Vec3&o)const{return x*o.x+y*o.y+z*o.z;}
    Vec3 cross(const Vec3&o)const{return{y*o.z-z*o.y,z*o.x-x*o.z,x*o.y-y*o.x};}
    double len2()const{return x*x+y*y+z*z;}
    double len()const{return std::sqrt(len2());}
    Vec3 norm()const{double l=len();return l>1e-12?Vec3(x/l,y/l,z/l):Vec3(0,1,0);}
};
struct Quat{
    double x=0,y=0,z=0,w=1;
    static Quat axis(Vec3 a,double th){double s=sin(th*0.5);a=a.norm();return{a.x*s,a.y*s,a.z*s,cos(th*0.5)};}
    static Quat mul(const Quat&a,const Quat&b){
        return{a.w*b.x+a.x*b.w+a.y*b.z-a.z*b.y,
               a.w*b.y-a.x*b.z+a.y*b.w+a.z*b.x,
               a.w*b.z+a.x*b.y-a.y*b.x+a.z*b.w,
               a.w*b.w-a.x*b.x-a.y*b.y-a.z*b.z};}
    Quat normalized()const{double l=std::sqrt(x*x+y*y+z*z+w*w);
        if(l<1e-12)return{0,0,0,1};return{x/l,y/l,z/l,w/l};}
    Vec3 rot(const Vec3&v)const{
        Vec3 q{x,y,z};
        Vec3 t=Vec3(q.y*v.z-q.z*v.y,q.z*v.x-q.x*v.z,q.x*v.y-q.y*v.x)*2.0;
        return v+t*w+Vec3(q.y*t.z-q.z*t.y,q.z*t.x-q.x*t.z,q.x*t.y-q.y*t.x);}
};
struct Mat4{double m[16];
    static Mat4 ident(){Mat4 r;memset(r.m,0,sizeof r.m);r.m[0]=r.m[5]=r.m[10]=r.m[15]=1;return r;}};
static Mat4 persp(double fovY,double aspect,double zn,double zf){
    Mat4 r=Mat4::ident();double f=1.0/std::tan(fovY*0.5);memset(r.m,0,sizeof r.m);
    r.m[0]=f/aspect;r.m[5]=f;r.m[10]=(zf+zn)/(zn-zf);r.m[11]=-1;r.m[14]=2*zf*zn/(zn-zf);return r;}
static Mat4 lookAt(Vec3 eye,Vec3 tgt,Vec3 up){
    Vec3 f=(tgt-eye).norm();Vec3 s=f.cross(up).norm();Vec3 u=s.cross(f);
    Mat4 r=Mat4::ident();
    r.m[0]=s.x;r.m[1]=u.x;r.m[2]=-f.x;r.m[4]=s.y;r.m[5]=u.y;r.m[6]=-f.y;
    r.m[8]=s.z;r.m[9]=u.z;r.m[10]=-f.z;
    r.m[12]=-s.dot(eye);r.m[13]=-u.dot(eye);r.m[14]=f.dot(eye);return r;}
static Mat4 frameMat(Vec3 X,Vec3 Y,Vec3 Z,Vec3 P){
    Mat4 r=Mat4::ident();
    r.m[0]=X.x;r.m[1]=X.y;r.m[2]=X.z;r.m[4]=Y.x;r.m[5]=Y.y;r.m[6]=Y.z;
    r.m[8]=Z.x;r.m[9]=Z.y;r.m[10]=Z.z;r.m[12]=P.x;r.m[13]=P.y;r.m[14]=P.z;return r;}
static Quat quatFromBasis(Vec3 X,Vec3 Y,Vec3 Z){
    double m00=X.x,m01=Y.x,m02=Z.x,m10=X.y,m11=Y.y,m12=Z.y,m20=X.z,m21=Y.z,m22=Z.z;
    double tr=m00+m11+m22;Quat q;
    if(tr>0){double s=std::sqrt(tr+1)*2;q.w=s*0.25;q.x=(m21-m12)/s;q.y=(m02-m20)/s;q.z=(m10-m01)/s;}
    else if(m00>m11&&m00>m22){double s=std::sqrt(1+m00-m11-m22)*2;q.w=(m21-m12)/s;q.x=s*0.25;q.y=(m01+m10)/s;q.z=(m02+m20)/s;}
    else if(m11>m22){double s=std::sqrt(1+m11-m00-m22)*2;q.w=(m02-m20)/s;q.x=(m01+m10)/s;q.y=s*0.25;q.z=(m12+m21)/s;}
    else{double s=std::sqrt(1+m22-m00-m11)*2;q.w=(m10-m01)/s;q.x=(m02+m20)/s;q.y=(m12+m21)/s;q.z=s*0.25;}
    return q.normalized();}

// --------------------------------------------------------------- globals ---
static HINSTANCE g_hInst;static HWND g_hwnd;static HDC g_dc;static HGLRC g_gl;
static int g_w=960,g_h=600;
static bool g_keys[256]={},g_pressed[256]={};
static double g_time=0,g_frameDt=0;
static int g_fps=0,g_fpsC=0;static double g_fpsT=0;
static bool g_hud=true;static int g_camMode=0;
static bool g_replay=false;static double g_replayT=0;
static const double DT=1.0/240.0,GRAV=9.81;
static bool kd(int vk){return g_keys[vk]&1;}
static bool pr(int vk){return g_pressed[vk]&1;}
static void clearPressed(){memset(g_pressed,0,sizeof g_pressed);}
static Vec3 camPos(0,3,-8),camTgt(0,1,0),camUp(0,1,0);static double camFov=65;

// ------------------------------------------------------------------ audio --
enum{S_POP,S_LAND,S_SPLAT,S_BONE,S_THUD,S_HORN,S_BRAKE,S_SMASH,S_CLACK};
struct Sfx{int type;double t0,gain,phase,lp;bool dead;};
static std::vector<Sfx> g_sfx;
static HWAVEOUT g_wo=nullptr;static WAVEHDR g_hdrs[4];static bool g_hdrFree[4]={true,true,true,true};
static int g_inFlight=0;static double g_sampleT=0;static bool g_audioOn=false;
static double cRollLP=0,cGrindPh=0,cWaterLP=0,cWindLP=0,cEngLP=0;
static double cRollG=0,cGrindG=0,cWaterG=0,cEngG=0;
static void playSfx(int type,double gain=1){
    if(!g_audioOn)return;
    if(g_sfx.size()>80)g_sfx.erase(std::remove_if(g_sfx.begin(),g_sfx.end(),
        [](const Sfx&s){return s.dead;}),g_sfx.end());
    Sfx s;s.type=type;s.t0=g_sampleT;s.gain=gain;s.phase=0;s.lp=0;s.dead=false;g_sfx.push_back(s);}
static double synthSample(double t){
    double s=0,n=rnd()*2-1;
    cRollLP+=(n-cRollLP)*0.06;s+=cRollLP*cRollG*2.4;
    cGrindPh+=2*M_PI*1750/22050.0;s+=n*(0.5+0.5*sin(cGrindPh))*cGrindG*0.55;
    cWaterLP+=(n-cWaterLP)*0.35;s+=(n-cWaterLP)*cWaterG*0.5;
    cWindLP+=(n-cWindLP)*0.02;s+=cWindLP*0.10;
    cEngLP+=(n-cEngLP)*0.012;s+=cEngLP*cEngG*1.6;
    for(auto&e:g_sfx){
        if(e.dead)continue;double tau=t-e.t0,v=0,n2=rnd()*2-1;
        switch(e.type){
        case S_POP:{double env=exp(-tau*25);e.phase+=2*M_PI*110/22050.0;
            v=env*(sin(e.phase)*0.9+(tau<0.012?n2*0.6:0));break;}
        case S_LAND:{double env=exp(-tau*18);e.phase+=2*M_PI*80/22050.0;
            v=env*(sin(e.phase)*0.7+n2*exp(-tau*60)*0.4);break;}
        case S_SPLAT:{e.lp+=(n2-e.lp)*0.05;v=exp(-tau*9)*e.lp*1.7;break;}
        case S_BONE:{double env=exp(-tau*50);e.phase+=2*M_PI*220/22050.0;
            v=env*(n2*0.5+sin(e.phase)*0.6);break;}
        case S_THUD:{double env=exp(-tau*8);e.phase+=2*M_PI*(60-25*tau)/22050.0;
            v=env*sin(e.phase)+n2*exp(-tau*40)*0.25;break;}
        case S_HORN:{double env=(tau<0.45?std::min(tau*20.0,1.0)*(tau>0.4?(0.45-tau)*20.0:1.0):0);
            e.phase+=2*M_PI*440/22050.0;v=env*(sin(e.phase)*0.4+sin(e.phase*1.26)*0.3);break;}
        case S_BRAKE:{e.lp+=(n2-e.lp)*0.15;v=e.lp*exp(-tau*4)*0.8;break;}
        case S_SMASH:{e.lp+=(n2-e.lp)*0.08;double env=exp(-tau*5);e.phase+=2*M_PI*50/22050.0;
            v=env*e.lp*1.5+sin(e.phase)*env*0.5;break;}
        case S_CLACK:{v=exp(-tau*60)*n2*0.5;break;}}
        s+=v*e.gain;if(tau>1.3)e.dead=true;}
    return clampd(s,-1,1)*0.9;}
static void audioInit(){
    WAVEFORMATEX wf{};wf.wFormatTag=WAVE_FORMAT_PCM;wf.nChannels=1;
    wf.nSamplesPerSec=22050;wf.nAvgBytesPerSec=44100;wf.nBlockAlign=2;wf.wBitsPerSample=16;
    if(waveOutOpen(&g_wo,WAVE_MAPPER,&wf,0,0,CALLBACK_NULL)!=MMSYSERR_NOERROR){g_wo=nullptr;return;}
    for(int i=0;i<4;i++){WAVEHDR*h=&g_hdrs[i];memset(h,0,sizeof(WAVEHDR));
        h->lpData=new char[4096*2];h->dwBufferLength=4096*2;
        waveOutPrepareHeader(g_wo,h,sizeof(WAVEHDR));g_hdrFree[i]=true;}
    g_audioOn=true;}
static void audioPump(){
    if(!g_audioOn||!g_wo)return;
    for(int i=0;i<4;i++){WAVEHDR*h=&g_hdrs[i];
        if((h->dwFlags&WHDR_DONE)&&!g_hdrFree[i]){h->dwFlags&=~WHDR_DONE;g_hdrFree[i]=true;g_inFlight--;}}
    while(g_inFlight<3){
        int slot=-1;for(int i=0;i<4;i++)if(g_hdrFree[i]){slot=i;break;}
        if(slot<0)break;
        WAVEHDR*h=&g_hdrs[slot];short*b=(short*)h->lpData;
        for(int i=0;i<4096;i++)b[i]=(short)(synthSample(g_sampleT+i/22050.0)*32767);
        g_sampleT+=4096/22050.0;h->dwFlags&=~WHDR_DONE;h->dwBytesRecorded=4096*2;
        g_hdrFree[slot]=false;g_inFlight++;
        if(waveOutWrite(g_wo,h,sizeof(WAVEHDR))!=MMSYSERR_NOERROR){g_inFlight--;g_hdrFree[slot]=true;break;}}}

// --------------------------------------------------------------- textures --
template<typename Fn>static GLuint makeTex(int w,int h,Fn fn){
    std::vector<unsigned char>px(w*h*4);
    for(int y=0;y<h;y++)for(int x=0;x<w;x++)fn(x,y,px.data()+(y*w+x)*4);
    GLuint t;glGenTextures(1,&t);glBindTexture(GL_TEXTURE_2D,t);
    glTexParameteri(GL_TEXTURE_2D,GL_TEXTURE_MIN_FILTER,GL_NEAREST);
    glTexParameteri(GL_TEXTURE_2D,GL_TEXTURE_MAG_FILTER,GL_NEAREST);
    glTexParameteri(GL_TEXTURE_2D,GL_TEXTURE_WRAP_S,GL_REPEAT);
    glTexParameteri(GL_TEXTURE_2D,GL_TEXTURE_WRAP_T,GL_REPEAT);
    glTexImage2D(GL_TEXTURE_2D,0,GL_RGBA,w,h,0,GL_RGBA,GL_UNSIGNED_BYTE,px.data());
    return t;}
static GLuint TEX_ASPHALT,TEX_CONCRETE,TEX_BRICK,TEX_METAL,TEX_BLOOD,TEX_WATER,TEX_SKYLINE,TEX_GRIP;
static void genTextures(){
    TEX_ASPHALT=makeTex(128,128,[](int,int,unsigned char*p){
        int v=42+(int)(rnd()*26);if(rnd()<0.004)v=18;if(rnd()<0.003)v=70;
        p[0]=(unsigned char)v;p[1]=(unsigned char)v;p[2]=(unsigned char)(v+4);p[3]=255;});
    TEX_CONCRETE=makeTex(64,64,[](int,int,unsigned char*p){
        int v=96+(int)(rnd()*22);p[0]=(unsigned char)v;p[1]=(unsigned char)v;
        p[2]=(unsigned char)(v-2);p[3]=255;});
    TEX_BRICK=makeTex(64,64,[](int x,int y,unsigned char*p){
        int row=y/8,off=(row%2)?8:0;bool mortar=(y%8==0)||((x+off)%16==0);
        int v=mortar?120:60+(int)(rnd()*26);
        p[0]=(unsigned char)(mortar?v:v+40);p[1]=(unsigned char)(mortar?v:v-10);
        p[2]=(unsigned char)(mortar?v-15:v-15);p[3]=255;});
    TEX_METAL=makeTex(64,64,[](int,int,unsigned char*p){
        int v=110+(int)(rnd()*16);p[0]=(unsigned char)v;p[1]=(unsigned char)v;
        p[2]=(unsigned char)(v+6);p[3]=255;});
    TEX_GRIP=makeTex(32,32,[](int,int,unsigned char*p){
        int v=24+(int)(rnd()*10);p[0]=(unsigned char)v;p[1]=(unsigned char)v;
        p[2]=(unsigned char)v;p[3]=255;});
    TEX_BLOOD=makeTex(64,64,[](int x,int y,unsigned char*p){
        double dx=x-32,dy=y-32,d=std::sqrt(dx*dx+dy*dy);
        double a=clampd(1.7-d/18.0,0,1)*(0.55+0.9*rnd());
        if(d<30&&rnd()<0.06)a=std::max(a,0.5+rnd()*0.5);
        p[0]=(unsigned char)(120+(int)(rnd()*70));p[1]=(unsigned char)(6+(int)(rnd()*14));
        p[2]=(unsigned char)(8+(int)(rnd()*10));p[3]=(unsigned char)(clampd(a,0,1)*255);});
    TEX_WATER=makeTex(64,64,[](int x,int y,unsigned char*p){
        int v=30+(int)(rnd()*16)+((x/3+y/2)%3)*6;
        p[0]=8;p[1]=(unsigned char)(22+v/2);p[2]=(unsigned char)(40+v);p[3]=255;});
    TEX_SKYLINE=makeTex(256,64,[](int x,int y,unsigned char*p){
        int bx=x/16,bh=20+((bx*97)%40);
        if(y>64-bh){int v=10+(int)(rnd()*8);p[0]=(unsigned char)v;p[1]=(unsigned char)v;
            p[2]=(unsigned char)(v+6);if(rnd()<0.06&&y%3==0){p[0]=200;p[1]=170;p[2]=80;}}
        else{p[0]=14;p[1]=18;p[2]=30;}p[3]=255;});}

// ------------------------------------------------------------------- font --
static const char* GLYPHCHARS=" ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789:,./-!?+%()'<>#x";
static const uint8_t FONT[53][7]={
{0,0,0,0,0,0,0},
{0x0E,0x11,0x11,0x1F,0x11,0x11,0x11},{0x1E,0x11,0x11,0x1E,0x11,0x11,0x1E},
{0x0E,0x11,0x10,0x10,0x10,0x11,0x0E},{0x1E,0x11,0x11,0x11,0x11,0x11,0x1E},
{0x1F,0x10,0x10,0x1E,0x10,0x10,0x1F},{0x1F,0x10,0x10,0x1E,0x10,0x10,0x10},
{0x0E,0x11,0x10,0x17,0x11,0x11,0x0F},{0x11,0x11,0x11,0x1F,0x11,0x11,0x11},
{0x1F,0x04,0x04,0x04,0x04,0x04,0x1F},{0x01,0x01,0x01,0x01,0x11,0x11,0x0E},
{0x11,0x12,0x14,0x18,0x14,0x12,0x11},{0x10,0x10,0x10,0x10,0x10,0x10,0x1F},
{0x11,0x1B,0x15,0x15,0x11,0x11,0x11},{0x11,0x11,0x19,0x15,0x13,0x11,0x11},
{0x0E,0x11,0x11,0x11,0x11,0x11,0x0E},{0x1E,0x11,0x11,0x1E,0x10,0x10,0x10},
{0x0E,0x11,0x11,0x11,0x15,0x12,0x0D},{0x1E,0x11,0x11,0x1E,0x14,0x12,0x11},
{0x0F,0x10,0x10,0x0E,0x01,0x01,0x1E},{0x1F,0x04,0x04,0x04,0x04,0x04,0x04},
{0x11,0x11,0x11,0x11,0x11,0x11,0x0E},{0x11,0x11,0x11,0x11,0x11,0x0A,0x04},
{0x11,0x11,0x11,0x15,0x15,0x1B,0x11},{0x11,0x11,0x0A,0x04,0x0A,0x11,0x11},
{0x11,0x11,0x0A,0x04,0x04,0x04,0x04},{0x1F,0x01,0x02,0x04,0x08,0x10,0x1F},
{0x0E,0x11,0x13,0x15,0x19,0x11,0x0E},{0x04,0x0C,0x04,0x04,0x04,0x04,0x0E},
{0x0E,0x11,0x01,0x02,0x04,0x08,0x1F},{0x1E,0x01,0x01,0x0E,0x01,0x01,0x1E},
{0x02,0x06,0x0A,0x12,0x1F,0x02,0x02},{0x1F,0x10,0x1E,0x01,0x01,0x11,0x0E},
{0x0E,0x10,0x10,0x1E,0x11,0x11,0x0E},{0x1F,0x01,0x02,0x04,0x08,0x08,0x08},
{0x0E,0x11,0x11,0x0E,0x11,0x11,0x0E},{0x0E,0x11,0x11,0x0F,0x01,0x01,0x0E},
{0,0x06,0x06,0,0x06,0x06,0},{0,0,0,0,0,0x06,0x04},{0,0,0,0,0,0x0C,0x0C},
{0x01,0x01,0x02,0x04,0x08,0x10,0x10},{0,0,0,0x1F,0,0,0},
{0x04,0x04,0x04,0x04,0x04,0,0x04},{0x0E,0x11,0x01,0x06,0x04,0,0x04},
{0,0x04,0x04,0x1F,0x04,0x04,0},{0x18,0x19,0x02,0x04,0x08,0x13,0x03},
{0x02,0x04,0x08,0x08,0x08,0x04,0x02},{0x08,0x04,0x02,0x02,0x02,0x04,0x08},
{0x04,0x04,0,0,0,0,0},{0x02,0x04,0x08,0x10,0x08,0x04,0x02},
{0x08,0x04,0x02,0x01,0x02,0x04,0x08},{0x0A,0x1F,0x0A,0x0A,0x0A,0x1F,0x0A},
{0,0,0x11,0x0A,0x04,0x0A,0x11}};
static void drawText(float x,float y,float sc,const std::string&s,float r,float g,float b){
    glBegin(GL_QUADS);glColor3f(r,g,b);
    for(size_t i=0;i<s.size();i++){
        char c=s[i];if(c>='a'&&c<='z')c=(char)(c-'a'+'A');
        int idx=-1;for(int k=0;k<53;k++)if(GLYPHCHARS[k]==c){idx=k;break;}
        if(idx<0)continue;const uint8_t*rows=FONT[idx];
        for(int ry=0;ry<7;ry++)for(int rx=0;rx<5;rx++)if(rows[ry]&(1<<(4-rx))){
            float px=x+(i*6+rx)*sc,py=y+ry*sc;
            glVertex2f(px,py);glVertex2f(px+sc,py);glVertex2f(px+sc,py+sc);glVertex2f(px,py+sc);}}
    glEnd();}

// -------------------------------------------------------------- geometry ---
struct AABB{Vec3 mn,mx;
    bool inside(const Vec3&p)const{return p.x>=mn.x&&p.x<=mx.x&&p.y>=mn.y&&p.y<=mx.y&&p.z>=mn.z&&p.z<=mx.z;}
    Vec3 closest(const Vec3&p)const{return{clampd(p.x,mn.x,mx.x),clampd(p.y,mn.y,mx.y),clampd(p.z,mn.z,mx.z)};}};
struct BoxObj{AABB b;int tex;float cr,cg,cb;bool standable;};
struct Rail{Vec3 a,b;};
struct QPipe{double xb,d,R,z0,z1;};
struct Bank{double x0,z0,x1,z1,ax,az;};
static std::vector<BoxObj> g_worldBoxes;
static std::vector<Rail> g_rails;
static std::vector<QPipe> g_qpipes;
static std::vector<Bank> g_banks;
static Vec3 g_hydrantPos(17,0.78,13),g_fountainPos(0,1.62,-20);
static std::vector<Vec3> g_manholes{Vec3(-14,0.02,23),Vec3(6,0.02,26)};

struct Sur{double h;Vec3 n;};
static Sur sampleSur(double x,double z,double maxY){
    Sur s{0.0,Vec3(0,1,0)};
    for(const QPipe&qp:g_qpipes){
        double u=qp.d*(x-qp.xb);if(u<0||u>qp.R||z<qp.z0||z>qp.z1)continue;
        double t=std::sqrt(std::max(1e-6,qp.R*qp.R-u*u));double y=qp.R-t;
        if(y<=maxY&&y>s.h){s.h=y;double sl=u/t;s.n=Vec3(-qp.d*sl,1,0).norm();}}
    for(const Bank&bk:g_banks){
        if(x<bk.x0||x>bk.x1||z<bk.z0||z>bk.z1)continue;
        double y=bk.ax*(x-bk.x0)+bk.az*(z-bk.z0);
        if(y>0&&y<=maxY&&y>s.h){s.h=y;s.n=Vec3(-bk.ax,1,-bk.az).norm();}}
    for(const BoxObj&bx:g_worldBoxes){
        if(!bx.standable)continue;
        if(x<bx.b.mn.x||x>bx.b.mx.x||z<bx.b.mn.z||z>bx.b.mx.z)continue;
        double y=bx.b.mx.y;if(y<=maxY+0.02&&y>s.h){s.h=y;s.n=Vec3(0,1,0);}}
    return s;}
struct HitInfo{double impact;Vec3 n;};
static bool collideSphere(Vec3&p,Vec3&v,double r,double rest,double fric,HitInfo&hi){
    bool hit=false;hi.impact=0;hi.n=Vec3(0,1,0);
    auto resolve=[&](Vec3 n,double pen){
        if(pen<=0)return;p+=n*pen;
        double vn=v.dot(n);
        if(vn<0){hi.impact=std::max(hi.impact,-vn);v-=n*vn*(1+rest);
            Vec3 t=v-n*v.dot(n);v-=t*fric;}
        hit=true;if(n.y>hi.n.y)hi.n=n;};
    if(p.y<r)resolve(Vec3(0,1,0),r-p.y);
    for(const QPipe&qp:g_qpipes){
        double u=qp.d*(p.x-qp.xb);if(u<0||u>qp.R||p.z<qp.z0||p.z>qp.z1)continue;
        double t=std::sqrt(std::max(1e-6,qp.R*qp.R-u*u));double y=qp.R-t;
        Vec3 n=Vec3(-qp.d*u/t,1,0).norm();
        double f=p.y-y;if(f<r*0.6)resolve(n,(r*0.6-f)*std::max(0.35,n.y));}
    for(const Bank&bk:g_banks){
        if(p.x<bk.x0||p.x>bk.x1||p.z<bk.z0||p.z>bk.z1)continue;
        double y=bk.ax*(p.x-bk.x0)+bk.az*(p.z-bk.z0);Vec3 n=Vec3(-bk.ax,1,-bk.az).norm();
        double f=p.y-y;if(f<r*0.6)resolve(n,(r*0.6-f)*std::max(0.35,n.y));}
    for(const BoxObj&bx:g_worldBoxes){
        if(bx.b.inside(p)){
            double dx1=p.x-bx.b.mn.x,dx2=bx.b.mx.x-p.x,dy1=p.y-bx.b.mn.y,dy2=bx.b.mx.y-p.y,
                   dz1=p.z-bx.b.mn.z,dz2=bx.b.mx.z-p.z;
            double m=std::min({dx1,dx2,dy1,dy2,dz1,dz2});Vec3 n;double pen=0;
            if(m==dx1){n=Vec3(-1,0,0);pen=dx1+r;}else if(m==dx2){n=Vec3(1,0,0);pen=dx2+r;}
            else if(m==dy1){n=Vec3(0,-1,0);pen=dy1+r;}else if(m==dy2){n=Vec3(0,1,0);pen=dy2+r;}
            else if(m==dz1){n=Vec3(0,0,-1);pen=dz1+r;}else{n=Vec3(0,0,1);pen=dz2+r;}
            resolve(n,pen);}
        else{Vec3 c=bx.b.closest(p);Vec3 d=p-c;double dist=d.len();
            if(dist<r&&dist>1e-9)resolve(d.norm(),r-dist);}}
    for(const Rail&rl:g_rails){
        Vec3 ab=rl.b-rl.a;double t=clampd((p-rl.a).dot(ab)/std::max(1e-9,ab.len2()),0,1);
        Vec3 c=rl.a+ab*t;Vec3 d=p-c;double dist=d.len();
        if(dist<r+0.04&&dist>1e-9)resolve(d.norm(),r+0.04-dist);}
    return hit;}

// ----------------------------------------------------------- gore & decals -
struct Decal{Vec3 p,n;float size,len,dirx,dirz,r,g,b,a;int type;double birth;};
static std::vector<Decal> g_decals;static size_t g_decalHead=0;
static struct Pool{double x,z,r,maxr;};
static std::vector<Pool> g_pools;
static void stampDecal(const Vec3&p,const Vec3&n,float size,float r,float g,float b,float a,int type){
    Decal d;d.p=p+n*0.015;d.n=n;d.size=size;d.len=0;d.dirx=1;d.dirz=0;
    d.r=r;d.g=g;d.b=b;d.a=a;d.type=type;d.birth=g_time;
    if(g_decals.size()<2600)g_decals.push_back(d);
    else{g_decals[g_decalHead]=d;g_decalHead=(g_decalHead+1)%2600;}}
static void stampBlood(const Vec3&p,const Vec3&n,float size){
    stampDecal(p,n,size,0.45+rnd()*0.2,0.02,0.03,0.8,0);
    if(n.y>0.7&&rnd()<0.10&&g_pools.size()<220){
        Pool pl;pl.x=p.x;pl.z=p.z;pl.r=0.12;pl.maxr=size*2.5+rnd()*0.5;g_pools.push_back(pl);}}
struct Part{Vec3 p,v;float life;int type;}; //0 blood 1 water 2 steam 3 feather 4 mist 5 spark 6 gib
static std::vector<Part> g_parts;
static void spawnPart(const Vec3&p,const Vec3&v,int type,float life){
    if(g_parts.size()>2200)return;
    Part q;q.p=p;q.v=v;q.life=life;q.type=type;g_parts.push_back(q);}
struct Emitter{Vec3 p,dir,vel;double t,acc;};
static std::vector<Emitter> g_emitters;
static void addEmitter(const Vec3&p,const Vec3&dir,const Vec3&vel,double t){
    Emitter e;e.p=p;e.dir=dir;e.vel=vel;e.t=t;e.acc=0;g_emitters.push_back(e);}

static double g_carnage=0,g_score=0,g_combo=0,g_comboT=0,g_pedCas=0,g_bones=0,g_severs=0;
static std::vector<std::string> g_feed,g_trauma;static std::vector<double> g_feedT;
static void addFeed(const std::string&s){
    g_feed.push_back(s);g_feedT.push_back(g_time);
    if(g_feed.size()>5){g_feed.erase(g_feed.begin());g_feedT.erase(g_feedT.begin());}}
static void addTrauma(const std::string&s){
    g_trauma.push_back(s);if(g_trauma.size()>9)g_trauma.erase(g_trauma.begin());}

// --------------------------------------------------------------- ragdoll ---
static const int RJA[10]={0,1,1,1,3,5,2,7,2,9};
static const int RJB[10]={1,2,3,4,5,6,7,8,9,10};
static const char* RJOIN[10]={"NECK","SPINE","L SHOULDER","L FOREARM","R SHOULDER","R FOREARM","L HIP","L SHIN","R HIP","R SHIN"};
static const int BRACEA[5]={0,3,7,1,1},BRACEB[5]={2,5,9,7,9};
static const double BRACES[5]={0.7,0.25,0.25,0.4,0.4};
struct RagPoint{Vec3 p,v,prev;};
struct Ragdoll{
    RagPoint pts[11];
    double rest[10],stress[10];
    bool broken[10];
    bool active=false;float cr=0.5f,cg=0.5f,cb=0.5f;
    Ragdoll(){memset(broken,0,sizeof broken);}
    void init(Vec3 base,double heading,const Vec3& vel){
        Vec3 f=Vec3(std::cos(heading),0,std::sin(heading));
        Vec3 r=Vec3(f.z,0,-f.x);
        auto P=[&](int i,Vec3 p){pts[i].p=p;pts[i].v=vel;pts[i].prev=p;};
        P(0,base+Vec3(0,1.62,0)+f*0.05);
        P(1,base+Vec3(0,1.30,0));
        P(2,base+Vec3(0,0.95,0));
        P(3,base+Vec3(0,1.25,0)-r*0.32-f*0.05);
        P(4,base+Vec3(0,0.95,0)-r*0.42-f*0.10);
        P(5,base+Vec3(0,1.25,0)+r*0.32-f*0.05);
        P(6,base+Vec3(0,0.95,0)+r*0.42-f*0.10);
        P(7,base+Vec3(0,0.52,0)-r*0.12);
        P(8,base+Vec3(0,0.06,0)-r*0.12);
        P(9,base+Vec3(0,0.52,0)+r*0.12);
        P(10,base+Vec3(0,0.06,0)+r*0.12);
        for(int j=0;j<10;j++){rest[j]=(pts[RJB[j]].p-pts[RJA[j]].p).len();stress[j]=0;broken[j]=false;}
        active=true;}
    void breakJoint(int j){
        if(broken[j])return;broken[j]=true;g_bones++;
        Vec3 mid=(pts[RJA[j]].p+pts[RJB[j]].p)*0.5;
        Vec3 dir=(pts[RJB[j]].p-pts[RJA[j]].p).norm();
        Vec3 inherit=(pts[RJA[j]].v+pts[RJB[j]].v)*0.5;
        bool sever=(j==0||j==2||j==3||j==4||j==5||j==7||j==9);
        addEmitter(mid,dir,inherit,sever?1.8:0.9);
        for(int i=0;i<(sever?26:8);i++)
            spawnPart(mid,dir*rnd(3,8)+inherit+Vec3(rnd(-2,2),rnd(0,3),rnd(-2,2)),0,(float)rnd(1.5,3));
        for(int i=0;i<(sever?4:1);i++)
            spawnPart(mid,inherit+Vec3(rnd(-3,3),rnd(2,5),rnd(-3,3)),6,(float)rnd(3,6));
        stampBlood(mid,Vec3(0,1,0),0.35);
        playSfx(S_BONE,0.8);playSfx(S_SPLAT,0.7);
        if(sever){g_severs++;g_carnage+=(j==0)?25:10;addTrauma(std::string(RJOIN[j])+" SEVERED");
            if(j==0)pts[0].v+=Vec3(rnd(-2,2),rnd(4,7),rnd(-2,2));}
        else{g_carnage+=3;addTrauma(std::string(RJOIN[j])+" FRACTURED");}}
    void stressPoint(int i,double impact){
        for(int j=0;j<10;j++)if(!broken[j]&&(RJA[j]==i||RJB[j]==i))stress[j]+=impact*0.28;}
    void step(double dt){
        if(!active)return;
        for(int i=0;i<11;i++){RagPoint&q=pts[i];
            q.prev=q.p;q.v.y-=GRAV*dt;q.v*=std::exp(-0.12*dt);q.p+=q.v*dt;}
        for(int it=0;it<5;it++){
            for(int j=0;j<10;j++){
                if(broken[j])continue;
                Vec3 d=pts[RJB[j]].p-pts[RJA[j]].p;double dist=d.len();
                if(dist<1e-6)continue;
                Vec3 n=d*(1/dist);double diff=dist-rest[j];
                double corr=diff*0.5;
                pts[RJA[j]].p+=n*corr;pts[RJB[j]].p-=n*corr;
                stress[j]+=std::fabs(diff)*0.12;}
            for(int k=0;k<5;k++){
                Vec3 d=pts[BRACEB[k]].p-pts[BRACEA[k]].p;double dist=d.len();
                if(dist<1e-6)continue;
                Vec3 n=d*(1/dist);
                double restB=(pts[BRACEA[k]].prev-pts[BRACEB[k]].prev).len();
                double err=dist-restB;double cc=err*0.5*BRACES[k];
                pts[BRACEA[k]].p+=n*cc;pts[BRACEB[k]].p-=n*cc;}
            for(int i=0;i<11;i++){
                RagPoint&q=pts[i];
                if(q.p.y<0.12){
                    double sp=q.v.len();q.p.y=0.12;
                    if(sp>3.5){stampBlood(q.p,Vec3(0,1,0),(float)(0.25+sp*0.02));
                        for(int k=0;k<4;k++)
                            spawnPart(q.p,Vec3(rnd(-1,1),rnd(0.5,2),rnd(-1,1)),0,(float)rnd(1,2));
                        if(rnd()<0.3)playSfx(S_SPLAT,0.5);}
                    stressPoint(i,q.v.len());}
                for(const BoxObj&bx:g_worldBoxes){
                    Vec3 c=bx.b.closest(q.p);Vec3 d=q.p-c;double dist=d.len();
                    if(dist<0.13&&dist>1e-9){
                        q.p=c+d.norm()*0.13;
                        double sp=q.v.len();
                        if(sp>5){stampBlood(q.p,d.norm(),0.2);stressPoint(i,sp*0.5);}
                        q.v-=d.norm()*q.v.dot(d.norm())*1.2;}}
                for(const Rail&rl:g_rails){
                    Vec3 ab=rl.b-rl.a;
                    double t=clampd((q.p-rl.a).dot(ab)/std::max(1e-9,ab.len2()),0,1);
                    Vec3 c=rl.a+ab*t;Vec3 d=q.p-c;double dist=d.len();
                    if(dist<0.16&&dist>1e-9)q.p=c+d.norm()*0.16;}}
            for(int j=0;j<10;j++){
                if(broken[j])continue;
                double th=(j==0)?1.2:((j==2||j==3||j==4||j==5||j==7||j==9)?1.1:3.0);
                if(stress[j]>th)breakJoint(j);}
            for(int i=0;i<11;i++){RagPoint&q=pts[i];
                q.v=(q.p-q.prev)*(1/dt);
                double sp=q.v.len();if(sp>30)q.v*=30/sp;}}}
    Vec3 jointMid(int j)const{return (pts[RJA[j]].p+pts[RJB[j]].p)*0.5;}
};

// -------------------------------------------------------------- rider ------
struct Rider{
    Vec3 p;Vec3 v;double heading;
    bool alive=true,grounded=true,manual=false,noseManual=false;
    double popCharge=0,pushPhase=0,airTime=0,spinAcc=0,grabTime=0;
    Quat boardQ;
    int flipKind=0;double flipProg=0;int flipDone=0;std::string flipName;
    int grindRail=-1;double grindS=0,grindBal=0,grindVF=0;
    double manualPitch=0,manualVel=0;
    double trackCd=0;
};
static Rider rider;
struct FreeBoard{Vec3 p,v;Quat q;Vec3 w;bool active=false;};
static FreeBoard fb;
static Ragdoll playerRag;

static void bail(const char* reason,double impact){
    if(!rider.alive)return;
    rider.alive=false;
    Vec3 vel=rider.v+Vec3(rnd(-1,1),rnd(1,3),rnd(-1,1));
    playerRag.init(rider.p,rider.heading,vel);
    playerRag.cr=0.55f;playerRag.cg=0.12f;playerRag.cb=0.12f;
    for(int j=0;j<10;j++)playerRag.stress[j]+=impact*0.5;
    fb.active=true;fb.p=rider.p+Vec3(0,0.1,0);
    fb.v=rider.v+Vec3(rnd(-1,1)*2,rnd(2,4),rnd(-1,1)*2);
    fb.q=rider.boardQ;
    fb.w=Vec3(rnd(-9,9),rnd(-7,7),rnd(-9,9));
    playSfx(S_THUD,0.9);playSfx(S_BRAKE,0.5);
    g_carnage+=impact*1.5;
    addFeed(std::string("BAIL: ")+reason);
    addTrauma(std::string("IMPACT ")+std::to_string((int)(impact*9.8))+" G");
    g_combo=0;}

static void awardLanding(){
    double spin=fabs(rider.spinAcc)*57.2958;
    double base=spin+rider.flipDone*120+rider.grabTime*40+rider.airTime*25;
    std::string name=rider.flipName;
    if(spin>180)name+=(name.empty()?"":" ")+(int(spin/90)*90>0?std::to_string((int(spin/90)*90))+" SPIN":"");
    if(name.empty())name="AIR";
    g_combo++;g_comboT=3;
    int pts=(int)(base*g_combo);
    g_score+=pts;
    addFeed(name+" +"+std::to_string(pts));
    rider.flipName.clear();rider.flipDone=0;rider.spinAcc=0;rider.grabTime=0;rider.airTime=0;
    rider.flipKind=0;rider.flipProg=0;}

static void npcHit(int idx,const Vec3& impulse); // fwd

static void riderStep(double dt){
    if(!rider.alive)return;
    double steer=(kd('D')?1:0)-(kd('A')?1:0);
    double push=(kd('W')||kd(VK_UP))?1:0;
    double brake=(kd('S')||kd(VK_DOWN))?1:0;
    double speed=std::hypot(rider.v.x,rider.v.z);

    // ---- grinding
    if(rider.grindRail>=0){
        Rail&rl=g_rails[rider.grindRail];
        Vec3 ab=rl.b-rl.a;double L=ab.len();Vec3 dir=ab*(1/L);
        rider.grindVF-=GRAV*dir.y*dt;
        rider.grindVF*=std::exp(-0.15*dt);
        rider.grindBal+=((rnd()-0.5)*1.8-steer*1.4-rider.grindBal*0.3)*dt;
        if(fabs(rider.grindBal)>1){bail("RAIL SLIP",3);return;}
        rider.grindS+=rider.grindVF*dt;
        g_score+=dt*120*g_combo;
        if(rnd()<dt*30)spawnPart(rider.p,Vec3(rnd(-2,2),rnd(1,3),rnd(-2,2)),5,0.3f);
        cGrindG=0.5;
        if(rider.grindS<0||rider.grindS>L){
            rider.grindRail=-1;rider.grounded=false;
            rider.v=dir*rider.grindVF+Vec3(0,0.6,0);}
        else{rider.p=rl.a+ab*(rider.grindS/L)+Vec3(0,0.1,0);
            rider.v=dir*rider.grindVF;
            rider.heading=atan2(dir.z*std::signbit(rider.grindVF)?-1:1,dir.x*(rider.grindVF<0?-1:1));
            rider.heading=atan2(dir.z,dir.x)+(rider.grindVF<0?M_PI:0);}
        return;}
    cGrindG=0;

    // ---- ollie charge
    if(kd(VK_SPACE)&&rider.grounded)rider.popCharge=clampd(rider.popCharge+dt*1.8,0,1);
    if(pr(VK_SPACE)&&rider.popCharge>0){
        rider.popCharge=0;
        if(rider.grounded){
            rider.grounded=false;rider.p.y+=0.12;
            rider.v.y+=3.6+rider.popCharge*0+rider.v.y*0;
            rider.v.y=3.6+ (0); rider.v.y+=0;
            rider.v.y=rider.v.y; // pop applied below cleanly
            rider.v.y=3.6;
            rider.v+=Vec3(0,3.6,0)*0;
            rider.v.y=3.6+0;
            // real pop:
            rider.v.y=rider.v.y; // no-op guard
            rider.v+=Vec3(0,3.4,0);
            rider.v.y=std::max(rider.v.y,3.4);
            rider.airTime=0;rider.spinAcc=0;rider.grabTime=0;rider.flipDone=0;rider.flipName.clear();
            playSfx(S_POP,0.8);}}
    if(rider.grounded)rider.popCharge=0;

    if(rider.grounded){
        Vec3 fwd(std::cos(rider.heading),0,std::sin(rider.heading));
        Vec3 rt=Vec3(fwd.z,0,-fwd.x);
        double vf=rider.v.dot(fwd),vr=rider.v.dot(rt);
        double sp=std::fabs(vf);
        double turn=steer*2.6*clampd(sp/6,0,1.4)/(1+sp*0.12);
        if(rider.manual)turn*=0.6;
        rider.heading+=turn*dt;
        fwd=Vec3(std::cos(rider.heading),0,std::sin(rider.heading));
        rt=Vec3(fwd.z,0,-fwd.x);
        vf=rider.v.dot(fwd);vr=rider.v.dot(rt);
        bool pushing=push&&sp>0.3;rider.pushPhase=pushing?rider.pushPhase+dt*(4+sp):0;
        if(pushing)vf+=6.0*dt*clampd(1.2-sp*0.08,0.2,1);
        if(brake){vf*=std::exp(-2.2*dt);vr*=std::exp(-4*dt);if(sp>4&&rnd()<dt*3)playSfx(S_BRAKE,0.3);}
        vf*=std::exp(-0.25*dt);
        double grip=(brake&&sp>3)?3.0:14.0;
        vr*=std::exp(-grip*dt);
        rider.v=fwd*vf+rt*vr;
        rider.v.y-=GRAV*dt;
        Sur s=sampleSur(rider.p.x,rider.p.z,rider.p.y+0.6);
        // manual balance
        if(pr('M')&&sp>2.5){rider.manual=!rider.manual;rider.noseManual=false;rider.manualPitch=0;rider.manualVel=0;}
        if(pr('N')&&sp>2.5){rider.manual=!rider.manual;rider.noseManual=!rider.manual;rider.manualPitch=0;rider.manualVel=0;}
        if(rider.manual&&!kd('M')&&!kd('N')){rider.manual=false;rider.noseManual=false;}
        if(rider.manual){
            double inp=(brake?1:0)-(push?1:0);
            rider.manualVel+=(inp*2.2-rider.manualPitch*2.0-rider.manualVel*1.5)*dt;
            rider.manualPitch+=rider.manualVel*dt;
            g_score+=dt*40*g_combo;
            if(fabs(rider.manualPitch)>0.55){bail(rider.noseManual?"NOSE MANUAL SLIP":"MANUAL SLIP",2);return;}}
        else rider.manualPitch*=0.8;
        // surface follow
        if(rider.p.y<=s.h+0.001){rider.p.y=s.h;
            rider.v-=s.n*rider.v.dot(s.n);
            if(rider.v.y<0)rider.v.y=0;}
        else if(rider.p.y-s.h<0.45&&rider.v.y<=0.01){rider.p.y=s.h;rider.v-=s.n*rider.v.dot(s.n);
            if(rider.v.y<0)rider.v.y=0;}
        else rider.grounded=false;
        // board orientation
        Vec3 n=s.n;Vec3 fT=(fwd-n*fwd.dot(n)).norm();
        Vec3 Z=fT.cross(n).norm();
        rider.boardQ=quatFromBasis(fT,n,Z);
        // wheel tracks through blood pools
        rider.trackCd-=dt;
        for(const Pool&pl:g_pools){
            double dx=rider.p.x-pl.x,dz=rider.p.z-pl.z;
            if(dx*dx+dz*dz<pl.r*pl.r&&rider.trackCd<=0){
                rider.trackCd=0.04;
                Decal d;d.p=rider.p-Vec3(0,s.h,0)+n*0.015;d.n=n;d.size=0.09;d.len=0.34;
                Vec3 fd=(fwd-n*fwd.dot(n)).norm();d.dirx=fd.x;d.dirz=fd.z;
                d.r=0.4;d.g=0.03;d.b=0.03;d.a=0.5;d.type=1;d.birth=g_time;
                if(g_decals.size()<2600)g_decals.push_back(d);
                else{g_decals[g_decalHead]=d;g_decalHead=(g_decalHead+1)%2600;}}}
        cRollG=clampd(speed/12,0,1)*0.5;
    }
    else{ // ---------------- airborne
        cRollG=0;
        rider.airTime+=dt;
        rider.v.y-=GRAV*dt;
        rider.v*=std::exp(-0.02*dt);
        rider.heading+=steer*3.4*dt;
        rider.spinAcc+=steer*3.4*dt;
        if(rider.flipKind){
            double rate=(rider.flipKind==1||rider.flipKind==2||rider.flipKind==4)?9.0:7.0;
            rider.flipProg+=rate*dt;
            double total=(rider.flipKind==4)?4*M_PI:2*M_PI;
            if(rider.flipProg>=total){rider.flipKind=0;rider.flipProg=0;rider.flipDone++;}
        }
        if(pr('Z')&&!rider.flipKind){rider.flipKind=1;rider.flipProg=0;rider.flipName+="KICKFLIP";}
        if(pr('X')&&!rider.flipKind){rider.flipKind=2;rider.flipProg=0;rider.flipName+="HEELFLIP";}
        if(pr('C')&&!rider.flipKind){rider.flipKind=3;rider.flipProg=0;rider.flipName+="SHOVE-IT";}
        if(pr('V')&&!rider.flipKind){rider.flipKind=4;rider.flipProg=0;rider.flipName+="360 FLIP";}
        if(kd('G'))rider.grabTime+=dt;
        rider.p+=rider.v*dt;
        // grind catch
        for(size_t i=0;i<g_rails.size();i++){
            Rail&rl=g_rails[i];Vec3 ab=rl.b-rl.a;
            double t=clampd((rider.p-rl.a).dot(ab)/std::max(1e-9,ab.len2()),0,1);
            Vec3 c=rl.a+ab*t;Vec3 d=rider.p-c;
            if(d.len()<0.45&&fabs(rider.v.y)<3&&speed>2){
                Vec3 dir=ab.norm();
                if(fabs(dir.dot(Vec3(rider.v.x,0,rider.v.z).norm()))>0.5){
                    rider.grindRail=(int)i;rider.grindS=t*ab.len();
                    rider.grindBal=0;rider.grindVF=rider.v.dot(dir);
                    rider.grounded=false;rider.manual=false;
                    addFeed("GRIND");playSfx(S_CLACK,0.5);break;}}}
        if(rider.grindRail<0){
            Sur s=sampleSur(rider.p.x,rider.p.z,rider.p.y+0.4);
            if(rider.p.y<=s.h+0.15&&rider.v.y<=0.2){
                // landing evaluation
                Vec3 bf=rider.boardQ.rot(Vec3(1,0,0));bf.y=0;
                Vec3 vh=Vec3(rider.v.x,0,rider.v.z);
                bool ok=true;
                if(bf.len()>0.3&&vh.len()>0.3){
                    double ang=acos(clampd(bf.norm().dot(vh.norm()),-1,1));
                    if(ang>0.7)ok=false;}
                Vec3 bu=rider.boardQ.rot(Vec3(0,1,0));
                if(bu.dot(s.n)<0.55)ok=false;
                if(rider.flipKind){double m=fmod(rider.flipProg,2*M_PI);
                    if(m>0.7&&m<2*M_PI-0.7)ok=false;}
                if(ok){
                    rider.grounded=true;rider.p.y=s.h;
                    rider.v.y=0;rider.v-=s.n*rider.v.dot(s.n);
                    Vec3 vh2=Vec3(rider.v.x,0,rider.v.z);
                    if(vh2.len()>0.5)rider.heading=atan2(vh2.z,vh2.x)*0.5+rider.heading*0.5;
                    playSfx(S_LAND,0.7);
                    awardLanding();
                }else{
                    Vec3 lat=Vec3(-rider.v.z,0,rider.v.x).norm()*rnd(-3,3);
                    rider.v+=lat;
                    bail("SKETCHY LANDING",fabs(rider.v.y)+3);
                }
            }else{
                HitInfo hi;rider.v.y=rider.v.y;
                if(collideSphere(rider.p,rider.v,0.35,0.3,0.15,hi)){
                    if(hi.impact>6.5||(hi.n.y<0.5&&hi.impact>3.5)){
                        bail("SLAM",hi.impact);return;}
                    playSfx(S_CLACK,0.4);}
            }}
        // board quaternion in air
        Vec3 fwd(std::cos(rider.heading),0,std::sin(rider.heading));
        Quat base=quatFromBasis(fwd,Vec3(0,1,0),Vec3(fwd.z,0,-fwd.x));
        Quat extra(0,0,0,1);
        if(rider.flipKind==1)extra=Quat::mul(extra,Quat::axis(Vec3(1,0,0),rider.flipProg));
        if(rider.flipKind==2)extra=Quat::mul(extra,Quat::axis(Vec3(1,0,0),-rider.flipProg));
        if(rider.flipKind==3)extra=Quat::mul(extra,Quat::axis(Vec3(0,1,0),rider.flipProg));
        if(rider.flipKind==4){extra=Quat::mul(extra,Quat::axis(Vec3(1,0,0),rider.flipProg));
            extra=Quat::mul(extra,Quat::axis(Vec3(0,1,0),rider.flipProg));}
        rider.boardQ=Quat::mul(base,extra);
    }
    if(pr('B'))bail("RAGDOLL LAUNCH",8);
    // NPC plow
    if(speed>3.5)for(size_t i=0;i<g_worldBoxes.size();i++)(void)i;
}

// ------------------------------------------------------- npcs & traffic ----
struct NPC{Vec3 p;double heading,speed,phase;int state;Ragdoll rd;float cr,cg,cb;bool sit;Vec3 home;};
static std::vector<NPC> g_npcs;
static void npcHit(int idx,const Vec3& impulse){
    NPC&n=g_npcs[idx];if(n.state==2)return;
    n.state=2;n.rd.init(n.p,n.heading,impulse);
    n.rd.cr=n.cr;n.rd.cg=n.cg;n.rd.cb=n.cb;
    for(int j=0;j<10;j++)n.rd.stress[j]+=impulse.len()*0.4;
    g_pedCas++;g_carnage+=15;
    addFeed("PEDESTRIAN CAULK");
    addTrauma("CIVILIAN TRAUMA +15");
    playSfx(S_SPLAT,0.9);playSfx(S_THUD,0.7);}
struct Car{Vec3 p;double speed,dir,honkCd;bool truck;};
static std::vector<Car> g_cars;
static AABB carBox(const Car&c){
    double hl=c.truck?3.0:2.2,hw=c.truck?1.1:0.9,hh=c.truck?1.2:0.7;
    AABB b;b.mn=c.p-Vec3(hl,hh,hw);b.mx=c.p+Vec3(hl,hh,hw);return b;}
static void carStep(double dt){
    for(auto&c:g_cars){
        c.p.x+=c.dir*c.speed*dt;
        if(c.p.x>62)c.p.x=-62;if(c.p.x<-62)c.p.x=62;
        c.honkCd-=dt;
        double d=Vec3(c.p.x-rider.p.x,0,c.p.z-rider.p.z).len();
        if(d<9&&c.honkCd<=0&&rider.p.z>14&&rider.p.z<34){c.honkCd=2.5;playSfx(S_HORN,0.6);}
        AABB ab=carBox(c);
        // vs rider on board
        if(rider.alive){
            Vec3 cp=ab.closest(rider.p);Vec3 dd=rider.p-cp;
            if(dd.len()<1.0){
                Vec3 imp=Vec3(c.dir*c.speed,0,0)+Vec3(rnd(-2,2),rnd(3,6),rnd(-2,2));
                g_carnage+=30;addFeed("TRAFFIC KILL");
                addTrauma("MASSIVE BLUNT TRAUMA");
                playSfx(S_SMASH,1);
                bail("OBLITERATED",10);
                for(int j=0;j<10;j++)playerRag.stress[j]+=rnd(1,3);}}
        // vs ragdolls
        auto hitRag=[&](Ragdoll&rd){
            if(!rd.active)return;
            for(int i=0;i<11;i++){
                Vec3 cp=ab.closest(rd.pts[i].p);Vec3 dd=rd.pts[i].p-cp;
                if(dd.len()<0.2){
                    rd.pts[i].p=c+dd.norm()*0.25;
                    rd.pts[i].v=Vec3(c.dir*c.speed,0,0)*1.2+Vec3(0,rnd(2,5),0);
                    rd.stressPoint(i,c.speed*0.8);
                    if(rnd()<0.3){stampBlood(rd.pts[i].p,Vec3(0,1,0),0.3);playSfx(S_SPLAT,0.6);}}}};
        hitRag(playerRag);
        for(auto&n:g_npcs)if(n.state==2)hitRag(n.rd);
        // vs NPCs walking
        for(size_t i=0;i<g_npcs.size();i++){
            NPC&n=g_npcs[i];if(n.state==2)continue;
            Vec3 cp=ab.closest(n.p);
            if((n.p-cp).len()<1.0)npcHit((int)i,Vec3(c.dir*c.speed,rnd(3,6),rnd(-2,2)));}
    }
    // engine noise
    double nd=1e9;
    for(auto&c:g_cars){double d=Vec3(c.p.x-camPos.x,0,c.p.z-camPos.z).len();if(d<nd)nd=d;}
    cEngG=nd<18?(1-nd/18)*0.25:0;}
struct Pigeon{Vec3 p,v;bool fly;bool dead;double respawn;};
static std::vector<Pigeon> g_pigeons;
static void pigeonStep(double dt){
    for(auto&pg:g_pigeons){
        if(pg.dead){pg.respawn-=dt;
            if(pg.respawn<=0){pg.dead=false;pg.fly=false;pg.p=Vec3(rnd(-4,4),0.1,rnd(-24,-16));pg.v=Vec3();}
            continue;}
        double d=Vec3(pg.p.x-rider.p.x,0,pg.p.z-rider.p.z).len();
        if(!pg.fly&&d<3.5){pg.fly=true;
            Vec3 away=(pg.p-rider.p).norm();
            pg.v=away*4+Vec3(0,3.5,0);playSfx(S_CLACK,0.15);}
        if(pg.fly){
            pg.v.y-=GRAV*0.25*dt;
            pg.v.y+=sin(g_time*20+pg.p.x)*0.5*dt;
            pg.p+=pg.v*dt;
            if(pg.p.y<0.1){pg.p.y=0.1;pg.fly=false;pg.v=Vec3();}
            // hit by rider or board?
            Vec3 hb=rider.alive?rider.p:fb.p;
            if(rider.alive||fb.active){
                if((pg.p-hb).len()<0.7){
                    pg.dead=true;pg.respawn=8;
                    for(int i=0;i<12;i++)spawnPart(pg.p,Vec3(rnd(-2,2),rnd(1,3),rnd(-2,2)),3,3.0f);
                    for(int i=0;i<8;i++)spawnPart(pg.p,Vec3(rnd(-1,1),rnd(0.5,1.5),rnd(-1,1)),4,1.2f);
                    stampBlood(pg.p,Vec3(0,1,0),0.12);
                    g_carnage+=1;addFeed("PIGEON MIST");playSfx(S_SPLAT,0.3);}}}
        else pg.p.y=0.1;}}

// ----------------------------------------------------- free board physics --
static void freeBoardStep(double dt){
    if(!fb.active)return;
    fb.v.y-=GRAV*dt;fb.p+=fb.v*dt;
    Quat corr(fb.w.x*0.5*dt,fb.w.y*0.5*dt,fb.w.z*0.5*dt,1);
    fb.q=Quat::mul(corr,fb.q).normalized();
    Vec3 X=fb.q.rot(Vec3(1,0,0)),Y=fb.q.rot(Vec3(0,1,0)),Z=fb.q.rot(Vec3(0,0,1));
    for(int i=0;i<4;i++){
        Vec3 sx=(i&1)?0.41:-0.41,sz=(i&2)?0.12:-0.12;
        Vec3 corner=fb.p+X*sx+Y*0.02+Z*sz;
        Vec3 cv=fb.v+fb.w.cross(corner-fb.p);
        HitInfo hi;Vec3 cp=corner;
        if(collideSphere(cp,cv,0.05,0.35,0.25,hi)){
            Vec3 r=corner-fb.p;
            fb.v+=hi.n*hi.impact*0.35;fb.v*=0.9;
            fb.w+=r.cross(hi.n)*hi.impact*1.6;
            fb.p+=hi.n*0.03;
            if(hi.impact>2.5){playSfx(S_CLACK,0.4);
                for(int k=0;k<3;k++)spawnPart(corner,Vec3(rnd(-1,1),rnd(1,2),rnd(-1,1)),5,0.25f);}}
    }
    double wl=fb.w.len();if(wl>25)fb.w*=25/wl;
    fb.w*=std::exp(-0.4*dt);
    if(fb.p.y<0.05&&fb.v.len()<0.4&&fb.w.len()<0.5){fb.v*=0.8;fb.w*=0.8;}
    // board hitting NPCs
    if(g_npcs.size())for(size_t i=0;i<g_npcs.size();i++){
        NPC&n=g_npcs[i];if(n.state==2)continue;
        if((fb.p-n.p).len()<0.8&&fb.v.len()>3){
            npcHit((int)i,fb.v*0.8+Vec3(0,rnd(2,4),0));fb.v*=0.6;}}
    // board hitting player ragdoll
    if(playerRag.active)for(int i=0;i<11;i++){
        if((fb.p-playerRag.pts[i].p).len()<0.4){
            playerRag.pts[i].v+=fb.v*0.5;playerRag.stressPoint(i,fb.v.len()*0.4);fb.v*=0.7;}}}

// ------------------------------------------------------------- world build -
static void addBox(Vec3 mn,Vec3 mx,int tex,float r,float g,float b,bool stand){
    BoxObj bx;bx.b.mn=mn;bx.b.mx=mx;bx.tex=tex;bx.cr=r;bx.cg=g;bx.cb=b;bx.standable=stand;
    g_worldBoxes.push_back(bx);}
static void buildWorld(){
    g_worldBoxes.clear();g_rails.clear();g_qpipes.clear();g_banks.clear();
    // quarter pipe west
    QPipe qp;qp.xb=-40;qp.d=-1;qp.R=4;qp.z0=-18;qp.z1=2;g_qpipes.push_back(qp);
    // bank ramp east
    Bank bk;bk.x0=20;bk.z0=-10;bk.x1=26;bk.z1=-2;bk.ax=0.5;bk.az=0;g_banks.push_back(bk);
    // stairs
    for(int i=0;i<4;i++)
        addBox(Vec3(-8+i*1.5,0,-12),Vec3(-6.5+i*1.5,1.8-i*0.45,-8),TEX_CONCRETE,1,1,1,true);
    Rail rl;rl.a=Vec3(-8.3,2.65,-12.25);rl.b=Vec3(-1.7,0.85,-12.25);g_rails.push_back(rl);
    // ledge + rail
    addBox(Vec3(6,0,-6),Vec3(14,0.6,-4),TEX_CONCRETE,1,1,1,true);
    rl.a=Vec3(5.7,1.0,-5);rl.b=Vec3(14.3,1.0,-5);g_rails.push_back(rl);
    // subway + rail
    addBox(Vec3(26,0,-20),Vec3(32,1.2,-16),TEX_CONCRETE,0.7,0.7,0.75,true);
    rl.a=Vec3(25.7,2.05,-16.1);rl.b=Vec3(32.3,2.05,-16.1);g_rails.push_back(rl);
    // fountain
    addBox(Vec3(-2,0,-22),Vec3(2,0.7,-18),TEX_CONCRETE,0.8,0.8,0.85,true);
    addBox(Vec3(-0.15,0.7,-20.15),Vec3(0.15,1.6,-19.85),TEX_METAL,0.6,0.6,0.65,false);
    // benches
    addBox(Vec3(-7,0,10.2),Vec3(-5,0.5,10.8),TEX_METAL,0.5,0.45,0.4,true);
    addBox(Vec3(3,0,10.2),Vec3(5,0.5,10.8),TEX_METAL,0.5,0.45,0.4,true);
    // storefronts
    for(int i=-4;i<=4;i++){
        double x=i*8.5;double h=4+((i+5)*37%3);
        addBox(Vec3(x-4,0,-29),Vec3(x+4,h,-25),TEX_BRICK,1,1,1,false);}
    // trash bins
    addBox(Vec3(-20,0,-24),Vec3(-19.4,0.9,-23.4),TEX_METAL,0.4,0.4,0.45,false);
    addBox(Vec3(12,0,-24),Vec3(12.6,0.9,-23.4),TEX_METAL,0.4,0.4,0.45,false);
    // hydrant
    addBox(Vec3(16.85,0,12.85),Vec3(17.15,0.75,13.15),TEX_METAL,0.7,0.1,0.1,false);
    // NPCs
    g_npcs.clear();
    for(int i=0;i<10;i++){
        NPC n;n.p=Vec3(-20+i*4.5,0,16);n.heading=rnd()<0.5?0:M_PI;
        n.speed=rnd(1.1,1.8);n.phase=rnd(0,6);n.state=0;n.sit=false;
        n.home=n.p;n.cr=(float)rnd(0.2,0.7);n.cg=(float)rnd(0.2,0.6);n.cb=(float)rnd(0.3,0.7);
        g_npcs.push_back(n);}
    for(int i=0;i<4;i++){
        NPC n;n.p=Vec3(rnd(-15,15),0,31);n.heading=rnd()<0.5?0:M_PI;
        n.speed=rnd(1.0,1.6);n.phase=rnd(0,6);n.state=0;n.sit=false;
        n.home=n.p;n.cr=(float)rnd(0.2,0.7);n.cg=(float)rnd(0.2,0.6);n.cb=(float)rnd(0.3,0.7);
        g_npcs.push_back(n);}
    Vec3 seats[4]{{-6.5,0.5,10.5},{-5.5,0.5,10.5},{3.5,0.5,10.5},{4.5,0.5,10.5}};
    for(int i=0;i<4;i++){
        NPC n;n.p=seats[i];n.heading=M_PI;n.speed=0;n.phase=0;n.state=1;n.sit=true;
        n.home=n.p;n.cr=(float)rnd(0.2,0.7);n.cg=(float)rnd(0.2,0.6);n.cb=(float)rnd(0.3,0.7);
        g_npcs.push_back(n);}
    // cars
    g_cars.clear();
    Car c;c.p=Vec3(-30,0.7,20.5);c.speed=9;c.dir=1;c.honkCd=0;c.truck=false;g_cars.push_back(c);
    c.p=Vec3(20,0.7,25.5);c.speed=10;c.dir=-1;c.honkCd=0;c.truck=false;g_cars.push_back(c);
    c.p=Vec3(-10,1.1,20.5);c.speed=6;c.dir=1;c.honkCd=0;c.truck=true;g_cars.push_back(c);
    // pigeons
    g_pigeons.clear();
    for(int i=0;i<10;i++){
        Pigeon pg;pg.p=Vec3(rnd(-6,6),0.1,rnd(-25,-15));pg.v=Vec3();pg.fly=false;pg.dead=false;
        pg.respawn=0;g_pigeons.push_back(pg);}}

static void npcStep(double dt){
    for(auto&n:g_npcs){
        if(n.state==0){
            n.p.x+=cos(n.heading)*n.speed*dt;
            n.phase+=dt*6;
            if(fabs(n.p.x-n.home.x)>18)n.heading+=M_PI;
            if(n.p.x>60)n.p.x=-60;if(n.p.x<-60)n.p.x=60;
            // hit by rider?
            double sp=std::hypot(rider.v.x,rider.v.z);
            if(rider.alive&&sp>3.5&&(rider.p-n.p).len()<0.9){
                Vec3 imp=Vec3(rider.v.x,0,rider.v.z)*0.9+Vec3(rnd(-1,1),rnd(2,4),rnd(-1,1));
                size_t idx=&n-&g_npcs[0];npcHit((int)idx,imp);rider.v*=0.7;}
            if(fb.active&&fb.v.len()>3&&(fb.p-n.p).len()<0.8){
                size_t idx=&n-&g_npcs[0];npcHit((int)idx,fb.v*0.8);fb.v*=0.6;}}
        else if(n.state==2)n.rd.step(dt);}}

// --------------------------------------------------- particles & emitters --
static void emitterStep(double dt){
    for(auto it=g_emitters.begin();it!=g_emitters.end();){
        it->t-=dt;it->p+=it->vel*dt;
        it->acc+=dt*45;
        while(it->acc>1){it->acc--;
            spawnPart(it->p,it->dir*rnd(4,8)+it->vel+Vec3(rnd(-2,2),rnd(-1,2),rnd(-2,2)),0,(float)rnd(1.5,3));}
        if(it->t<=0)it=g_emitters.erase(it);else ++it;}
    // hydrant / fountain / steam
    for(int i=0;i<3;i++)
        spawnPart(g_hydrantPos,Vec3(rnd(-1.2,1.2),rnd(5,7),rnd(-1.2,1.2)),1,(float)rnd(1,2));
    for(int i=0;i<2;i++)
        spawnPart(g_fountainPos,Vec3(rnd(-0.8,0.8),rnd(3,4.5),rnd(-0.8,0.8)),1,(float)rnd(1,1.6));
    for(auto&mh:g_manholes)if(rnd()<dt*6)
        spawnPart(mh,Vec3(rnd(-0.2,0.2),rnd(0.6,1.2),rnd(-0.2,0.2)),2,(float)rnd(1.5,2.5));}
static void particleStep(double dt){
    for(auto it=g_parts.begin();it!=g_parts.end();){
        Part&q=*it;int t=q.type;
        if(t==0){q.v.y-=GRAV*dt;q.v*=std::exp(-0.05*dt);}
        else if(t==1){q.v.y-=GRAV*0.6*dt;}
        else if(t==2){q.v.y+=0.4*dt;q.v*=std::exp(-0.4*dt);}
        else if(t==3){q.v.y-=GRAV*0.08*dt;q.v.x+=sin(g_time*9+q.p.y)*0.4*dt;q.v.z+=cos(g_time*7)*0.4*dt;}
        else if(t==4){q.v.y-=GRAV*0.2*dt;q.v*=std::exp(-0.6*dt);}
        else if(t==5){q.v.y-=GRAV*0.8*dt;}
        else if(t==6){q.v.y-=GRAV*dt;}
        q.p+=q.v*dt;q.life-=dt;
        bool dead=q.life<=0;
        if(q.p.y<0.03){
            q.p.y=0.03;
            if(t==0){if(rnd()<0.6)stampBlood(q.p,Vec3(0,1,0),(float)(0.12+q.v.len()*0.01));dead=true;}
            else if(t==1)dead=true;
            else if(t==3){q.v=Vec3();q.life-=dt*3;}
            else if(t==6){
                if(q.v.len()>2){stampBlood(q.p,Vec3(0,1,0),0.2);playSfx(S_SPLAT,0.3);}
                q.v.y*=-0.3;q.v.x*=0.6;q.v.z*=0.6;}}
        for(const BoxObj&bx:g_worldBoxes){
            if(bx.b.inside(q.p)){
                if(t==0){stampBlood(q.p,Vec3(0,1,0),0.15);dead=true;}
                else if(t==6){Vec3 c=bx.b.closest(q.p);Vec3 d=q.p-c;
                    if(d.len()>1e-6)q.p=c+d.norm()*0.05;
                    q.v-=d.norm()*q.v.dot(d.norm());}
                else dead=true;}}
        if(dead)it=g_parts.erase(it);else ++it;}
    for(auto&pl:g_pools)if(pl.r<pl.maxr)pl.r+=dt*0.05;}

// ------------------------------------------------------------- stepSim -----
static void stepSim(double dt){
    g_time+=dt;
    if(g_comboT>0){g_comboT-=dt;if(g_comboT<=0)g_combo=0;}
    riderStep(dt);
    if(!rider.alive)playerRag.step(dt);
    freeBoardStep(dt);
    npcStep(dt);
    carStep(dt);
    pigeonStep(dt);
    emitterStep(dt);
    particleStep(dt);}

// --------------------------------------------------------------- replay ----
struct Snap{float pts[11][3];uint32_t broken;float bp[3];float bq[4];bool rag;bool board;};
static std::vector<Snap> g_replayBuf;static const size_t REPLAY_CAP=320;
static void recordSnap(){
    Snap s;
    for(int i=0;i<11;i++){s.pts[i][0]=playerRag.pts[i].p.x;s.pts[i][1]=playerRag.pts[i].p.y;
        s.pts[i][2]=playerRag.pts[i].z;}
    uint32_t m=0;for(int j=0;j<10;j++)if(playerRag.broken[j])m|=(1u<<j);
    s.broken=m;s.rag=playerRag.active;s.board=fb.active;
    s.bp[0]=fb.p.x;s.bp[1]=fb.p.y;s.bp[2]=fb.p.z;
    s.bq[0]=fb.q.x;s.bq[1]=fb.q.y;s.bq[2]=fb.q.z;s.bq[3]=fb.q.w;
    if(g_replayBuf.size()<REPLAY_CAP)g_replayBuf.push_back(s);
    else{g_replayBuf.erase(g_replayBuf.begin());g_replayBuf.push_back(s);}}

// ------------------------------------------------------------ rendering ----
static void unitCube(){
    glBegin(GL_QUADS);
    auto face=[&](double nx,double ny,double nz,double f,
                  double ax,double ay,double az,double bx2,double by2,double bz2,
                  double cx,double cy,double cz,double dx,double dy,double dz){
        glColor3f(F(f),F(f),F(f));
        glNormal3d(nx,ny,nz);
        glTexCoord2f(0,0);glVertex3d(ax,ay,az);
        glTexCoord2f(1,0);glVertex3d(bx2,by2,bz2);
        glTexCoord2f(1,1);glVertex3d(cx,cy,cz);
        glTexCoord2f(0,1);glVertex3d(dx,dy,dz);};
    face(0,0,1,0.9, -0.5,-0.5,0.5, 0.5,-0.5,0.5, 0.5,0.5,0.5, -0.5,0.5,0.5);
    face(0,0,-1,0.7, 0.5,-0.5,-0.5, -0.5,-0.5,-0.5, -0.5,0.5,-0.5, 0.5,0.5,-0.5);
    face(1,0,0,0.85, 0.5,-0.5,0.5, 0.5,-0.5,-0.5, 0.5,0.5,-0.5, 0.5,0.5,0.5);
    face(-1,0,0,0.75, -0.5,-0.5,-0.5, -0.5,-0.5,0.5, -0.5,0.5,0.5, -0.5,0.5,-0.5);
    face(0,1,0,1.0, -0.5,0.5,0.5, 0.5,0.5,0.5, 0.5,0.5,-0.5, -0.5,0.5,-0.5);
    face(0,-1,0,0.5, -0.5,-0.5,-0.5, 0.5,-0.5,-0.5, 0.5,-0.5,0.5, -0.5,-0.5,0.5);
    glEnd();}
static void drawBoxAABB(const AABB&b,int tex,float r,float g,float bl){
    Vec3 c=(b.mn+b.mx)*0.5,s=b.mx-b.mn;
    Mat4 m=frameMat(Vec3(s.x,0,0),Vec3(0,s.y,0),Vec3(0,0,s.z),c);
    glPushMatrix();glLoadMatrixd(m.m);
    if(tex){glEnable(GL_TEXTURE_2D);glBindTexture(GL_TEXTURE_2D,tex);}else glDisable(GL_TEXTURE_2D);
    glColor3f(r,g,bl);unitCube();glPopMatrix();}
static void drawLimb(const Vec3&a,const Vec3&b,float th,float r,float g,float bl,int tex=0){
    Vec3 Y=b-a;double len=Y.len();if(len<1e-5)return;Y=Y*(1/len);
    Vec3 X=Y.cross(Vec3(0,1,0));if(X.len2()<1e-6)X=Vec3(1,0,0);X=X.norm();
    Vec3 Z=X.cross(Y);
    Mat4 m=frameMat(X*th,Y*len,Z*th,a+Y*len*0.5);
    glPushMatrix();glLoadMatrixd(m.m);
    if(tex){glEnable(GL_TEXTURE_2D);glBindTexture(GL_TEXTURE_2D,tex);}else glDisable(GL_TEXTURE_2D);
    glColor3f(r,g,bl);unitCube();glPopMatrix();}
static void drawRagdoll(const Ragdoll&rd,float tr,float tg,float tb){
    for(int j=0;j<10;j++){
        if(rd.broken[j]&&(j==0))continue;
        Vec3 a=rd.pts[RJA[j]].p,b=rd.pts[RJB[j]].p;
        float r=tr,g=tg,bl=tb;
        if(j==1){r*=0.7;g*=0.3;bl*=0.3;}
        if(j==2||j==4){r*=0.8;g*=0.4;bl*=0.4;}
        if(j==3||j==5){r=0.75;g=0.55;bl=0.45;}
        if(rd.broken[j]){r=0.7;g=0.05;bl=0.05;}
        drawLimb(a,b,0.11f,r,g,bl);}
    // head
    Vec3 headDir=(rd.pts[0].p-rd.pts[1].p).norm();
    glColor3f(0.75f,0.55f,0.45f);
    Vec3 X=headDir.cross(Vec3(0,0,1));if(X.len2()<1e-6)X=Vec3(1,0,0);X=X.norm();
    Vec3 Z=X.cross(headDir);
    Mat4 m=frameMat(X*0.22,headDir*0.24,Z*0.22,rd.pts[0].p+headDir*0.1);
    glPushMatrix();glLoadMatrixd(m.m);glDisable(GL_TEXTURE_2D);unitCube();glPopMatrix();}
static void drawBoardAt(const Vec3&p,const Quat&q){
    Vec3 X=q.rot(Vec3(1,0,0)),Y=q.rot(Vec3(0,1,0)),Z=q.rot(Vec3(0,0,1));
    Mat4 m=frameMat(X,Y,Z,p+Y*0.06);
    glPushMatrix();glLoadMatrixd(m.m);
    glEnable(GL_TEXTURE_2D);glBindTexture(GL_TEXTURE_2D,TEX_GRIP);
    glColor3f(0.25f,0.18f,0.12f);
    glPushMatrix();glScaled(0.82,0.04,0.24);unitCube();glPopMatrix();
    glColor3f(0.7f,0.65f,0.55f);
    for(int i=0;i<4;i++){
        double sx=(i&1)?0.3:-0.3,sz=(i&2)?0.1:-0.1;
        glPushMatrix();glTranslated(sx,-0.05,sz);glScaled(0.06,0.06,0.04);unitCube();glPopMatrix();}
    glPopMatrix();}
static void glScaled(double x,double y,double z){glScalef(F(x),F(y),F(z));}
static void glTranslated(double x,double y,double z){glTranslated(F(x),F(y),F(z));}
static void drawSkater(){
    Vec3 up=rider.boardQ.rot(Vec3(0,1,0));
    Vec3 fwd=rider.boardQ.rot(Vec3(1,0,0));fwd.y=0;if(fwd.len()>1e-6)fwd=fwd.norm();
    Vec3 rt=Vec3(fwd.z,0,-fwd.x);
    double crouch=rider.manual?0.15:0.0;
    Vec3 pelvis=rider.p+up*(0.85-crouch)+fwd*(-0.02);
    Vec3 chest=pelvis+up*0.45-fwd*0.04;
    Vec3 head=chest+up*0.26;
    Vec3 footF=rider.p+fwd*0.28+up*0.05,footB=rider.p-fwd*0.26+up*0.05;
    if(rider.pushing){
        double k=sin(rider.pushPhase);
        footB=footB-fwd*(0.15+k*0.25)+up*std::max(0.0,k*0.15);}
    Vec3 kneeF=(footF+pelvis)*0.5+fwd*0.14+up*0.03;
    Vec3 kneeB=(footB+pelvis)*0.5-fwd*0.1+up*0.03;
    Vec3 shL=chest-rt*0.2,shR=chest+rt*0.2;
    double lean=rider.manual?0:0.1;
    Vec3 handL=shL-rt*0.35+up*0.05+fwd*lean,handR=shR+rt*0.35+up*0.05-fwd*lean;
    if(rider.grabTime>0)handR=pelvis+up*0.1;
    drawLimb(pelvis,chest,0.30f,0.55f,0.12f,0.12f);
    drawLimb(pelvis,kneeF,0.11f,0.15f,0.15f,0.35f);
    drawLimb(kneeF,footF,0.09f,0.15f,0.15f,0.35f);
    drawLimb(pelvis,kneeB,0.11f,0.15f,0.15f,0.35f);
    drawLimb(kneeB,footB,0.09f,0.15f,0.15f,0.35f);
    drawLimb(shL,handL,0.08f,0.55f,0.12f,0.12f);
    drawLimb(shR,handR,0.08f,0.55f,0.12f,0.12f);
    glColor3f(0.75f,0.55f,0.45f);
    glPushMatrix();
    Mat4 m=frameMat(rt,up,rt.cross(up),head);
    glLoadMatrixd(m.m);glDisable(GL_TEXTURE_2D);glScalef(0.2f,0.24f,0.2f);unitCube();
    glPopMatrix();}
static void renderWorld(){
    // ground
    glDisable(GL_TEXTURE_2D);
    glColor3f(1,1,1);
    glEnable(GL_TEXTURE_2D);glBindTexture(GL_TEXTURE_2D,TEX_ASPHALT);
    glBegin(GL_QUADS);
    glTexCoord2f(0,0);glVertex3d(-70,0,-35);glTexCoord2f(35,0);glVertex3d(70,0,-35);
    glTexCoord2f(35,18.75);glVertex3d(70,0,40);glTexCoord2f(0,18.75);glVertex3d(-70,0,40);
    glEnd();
    // lane lines
    glColor3f(0.5f,0.45f,0.2f);
    glBegin(GL_QUADS);
    for(int i=-60;i<60;i+=6){glVertex3d(i,0.012,22.9);glVertex3d(i+3,0.012,22.9);
        glVertex3d(i+3,0.012,23.1);glVertex3d(i,0.012,23.1);}
    glEnd();
    // river
    glEnable(GL_TEXTURE_2D);glBindTexture(GL_TEXTURE_2D,TEX_WATER);
    glColor3f(1,1,1);
    glBegin(GL_QUADS);
    double off=g_time*0.03;
    glTexCoord2f(0+off,0);glVertex3d(-80,-0.4,34);glTexCoord2f(20+off,0);glVertex3d(80,-0.4,34);
    glTexCoord2f(20+off,6);glVertex3d(80,-0.4,58);glTexCoord2f(0+off,6);glVertex3d(-80,-0.4,58);
    glEnd();
    // skyline
    glDisable(GL_LIGHTING);
    glEnable(GL_TEXTURE_2D);glBindTexture(GL_TEXTURE_2D,TEX_SKYLINE);
    for(int i=-3;i<=3;i++){
        glColor3f(1,1,1);
        glBegin(GL_QUADS);
        glTexCoord2f(0,0);glVertex3d(i*24-12,0,82);glTexCoord2f(1,0);glVertex3d(i*24+12,0,82);
        glTexCoord2f(1,1);glVertex3d(i*24+12,34,82);glTexCoord2f(0,1);glVertex3d(i*24-12,34,82);
        glEnd();}
    glEnable(GL_LIGHTING);
    // bridge
    drawBoxAABB({Vec3(-60,5.5,44),Vec3(60,6.0,50)},TEX_CONCRETE,0.6f,0.6f,0.65f);
    for(int i=-60;i<=60;i+=15)drawBoxAABB({Vec3(i-1,0,46),Vec3(i+1,5.5,48)},TEX_CONCRETE,0.5f,0.5f,0.55f);
    for(int i=0;i<8;i++){
        double x=fmod(g_time*(8+i)+i*17,124)-62;
        double z=(i%2)?45.5:48.5;
        drawBoxAABB({Vec3(x-2,6.1,z-0.9),Vec3(x+2,7.3,z+0.9)},0,(i%2)?0.7f:0.3f,(i%2)?0.6f:0.3f,0.1f);}
    // world boxes
    for(auto&bx:g_worldBoxes)drawBoxAABB(bx.b,bx.tex,bx.cr,bx.cg,bx.cb);
    // quarter pipes
    for(const QPipe&qp:g_qpipes){
        glEnable(GL_TEXTURE_2D);glBindTexture(GL_TEXTURE_2D,TEX_CONCRETE);
        glColor3f(0.8f,0.8f,0.85f);
        glBegin(GL_TRIANGLE_STRIP);
        int N=16;
        for(int i=0;i<=N;i++){
            double u=qp.R*i/N;double x=qp.xb+qp.d*u;
            double t=std::sqrt(std::max(1e-6,qp.R*qp.R-u*u));double y=qp.R-t;
            double sl=u/t;Vec3 n=Vec3(-qp.d*sl,1,0).norm();
            glNormal3d(F(n.x),F(n.y),F(n.z));
            glTexCoord2f(0,i*0.25);glVertex3d(F(x),F(y),F(qp.z0));
            glTexCoord2f(1,i*0.25);glVertex3d(F(x),F(y),F(qp.z1));}
        glEnd();
        drawBoxAABB({Vec3(qp.xb+qp.d*qp.R-0.2,0,qp.z0),Vec3(qp.xb+qp.d*qp.R+0.2,qp.R+1.5,qp.z1)},
                    TEX_CONCRETE,0.7f,0.7f,0.75f);}
    // banks
    for(const Bank&bk:g_banks){
        glEnable(GL_TEXTURE_2D);glBindTexture(GL_TEXTURE_2D,TEX_CONCRETE);
        glColor3f(0.8f,0.8f,0.82f);
        glBegin(GL_QUADS);
        Vec3 n=Vec3(-bk.ax,1,-bk.az).norm();
        glNormal3d(F(n.x),F(n.y),F(n.z));
        glTexCoord2f(0,0);glVertex3d(F(bk.x0),F(0),F(bk.z0));
        glTexCoord2f(1,0);glVertex3d(F(bk.x1),F(bk.ax*(bk.x1-bk.x0)),F(bk.z0));
        glTexCoord2f(1,1);glVertex3d(F(bk.x1),F(bk.ax*(bk.x1-bk.x0)+bk.az*(bk.z1-bk.z0)),F(bk.z1));
        glTexCoord2f(0,1);glVertex3d(F(bk.x0),F(bk.az*(bk.z1-bk.z0)),F(bk.z1));
        glEnd();}
    // rails
    for(auto&rl:g_rails)drawLimb(rl.a,rl.b,0.05f,0.6f,0.62f,0.68f,TEX_METAL);
    // fountain water
    glColor4f(0.2f,0.4f,0.6f,0.7f);
    glBegin(GL_QUADS);
    glVertex3d(-1.8,0.65,-21.8);glVertex3d(1.8,0.65,-21.8);
    glVertex3d(1.8,0.65,-18.2);glVertex3d(-1.8,0.65,-18.2);
    glEnd();
    // manholes
    glColor3f(0.1f,0.1f,0.11f);
    for(auto&mh:g_manholes){
        glBegin(GL_POLYGON);
        for(int i=0;i<10;i++){double a=i/10.0*2*M_PI;
            glVertex3d(F(mh.x+cos(a)*0.4),F(0.012),F(mh.z+sin(a)*0.4));}
        glEnd();}
    // court + fence
    glColor3f(0.2f,0.35f,0.3f);
    glBegin(GL_QUADS);
    glVertex3d(22,0.01,-10);glVertex3d(40,0.01,-10);glVertex3d(40,0.01,2);glVertex3d(22,0.01,2);
    glEnd();
    glColor4f(0.5f,0.5f,0.55f,0.25f);
    glBegin(GL_QUADS);
    glVertex3d(22,0,-10);glVertex3d(22,3,-10);glVertex3d(22,3,2);glVertex3d(22,0,2);
    glVertex3d(40,0,-10);glVertex3d(40,3,-10);glVertex3d(40,3,2);glVertex3d(40,0,2);
    glVertex3d(22,0,-10);glVertex3d(40,0,-10);glVertex3d(40,3,-10);glVertex3d(22,3,-10);
    glEnd();}
static void renderDecals(){
    glEnable2:;
    glEnable(GL_POLYGON_OFFSET_FILL);glPolygonOffset(1,1);
    glEnable(GL_BLEND);glBlendFunc(GL_SRC_ALPHA,GL_ONE_MINUS_SRC_ALPHA);
    glEnable(GL_TEXTURE_2D);glBindTexture(GL_TEXTURE_2D,TEX_BLOOD);
    int drawn=0;
    for(auto&d:g_decals){
        if(d.type!=0)continue;
        if(drawn++>900)break;
        Vec3 toCam=d.p-camPos;if(toCam.len()>60)continue;
        Vec3 t=d.n.cross(Vec3(0,0,1));if(t.len2()<1e-6)t=Vec3(1,0,0);t=t.norm();
        Vec3 b=d.n.cross(t);
        glBegin(GL_QUADS);
        glColor4f(d.r,d.g,d.b,d.a);
        glTexCoord2f(0,0);glVertex3d(F(d.p.x-t.x*d.size),F(d.p.y-t.y*d.size),F(d.p.z-t.z*d.size));
        glTexCoord2f(1,0);glVertex3d(F(d.p.x+t.x*d.size),F(d.p.y+t.y*d.size),F(d.p.z+t.z*d.size));
        glTexCoord2f(1,1);glVertex3d(F(d.p.x+t.x*d.size+b.x*d.size),F(d.p.y+t.y*d.size+b.y*d.size),F(d.p.z+t.z*d.size+b.z*d.size));
        glTexCoord2f(0,1);glVertex3d(F(d.p.x-t.x*d.size+b.x*d.size),F(d.p.y-t.y*d.size+b.y*d.size),F(d.p.z-t.z*d.size+b.z*d.size));
        glEnd();}
    // tracks
    for(auto&d:g_decals){
        if(d.type!=1)continue;
        double age=g_time-d.birth;if(age>20)continue;
        float a=d.a*(float)(1-age/20);
        Vec3 dir(d.dirx,0,d.dirz);double l=dir.len();if(l<1e-6)continue;dir=dir*(1/l);
        Vec3 perp(-dir.z,0,dir.x);
        glBegin(GL_QUADS);glColor4f(d.r,d.g,d.b,a);
        glVertex3d(F(d.p.x-dir.x*d.len),F(d.p.y),F(d.p.z-dir.z*d.len));
        glVertex3d(F(d.p.x+dir.x*d.len),F(d.p.y),F(d.p.z+dir.z*d.len));
        glVertex3d(F(d.p.x+dir.x*d.len+perp.x*0.05),F(d.p.y),F(d.p.z+dir.z*d.len+perp.z*0.05));
        glVertex3d(F(d.p.x-dir.x*d.len+perp.x*0.05),F(d.p.y),F(d.p.z-dir.z*d.len+perp.z*0.05));
        glEnd();}
    // pools
    glColor4f(0.3f,0.02f,0.03f,0.75f);
    for(auto&pl:g_pools){
        glBegin(GL_POLYGON);
        for(int i=0;i<12;i++){double a=i/12.0*2*M_PI;
            glVertex3d(F(pl.x+cos(a)*pl.r),F(0.015),F(pl.z+sin(a)*pl.r));}
        glEnd();}
    glDisable(GL_BLEND);glDisable(GL_POLYGON_OFFSET_FILL);}
static void renderParticles(){
    glDisable(GL_LIGHTING);
    glEnable(GL_BLEND);glBlendFunc(GL_SRC_ALPHA,GL_ONE_MINUS_SRC_ALPHA);
    glDisable(GL_TEXTURE_2D);
    struct Batch{int type;float r,g,b,a;float size;};
    Batch batches[]={{0,0.7f,0.05f,0.05f,0.9f,4},{1,0.6f,0.75f,0.9f,0.7f,2},
        {2,0.7f,0.7f,0.72f,0.35f,7},{3,0.85f,0.85f,0.85f,0.9f,2},
        {4,0.5f,0.05f,0.05f,0.5f,6},{5,1.0f,0.8f,0.3f,1.0f,2}};
    glBegin(GL_POINTS);
    for(auto&b:batches){
        glPointSize(b.size);glColor4f(b.r,b.g,b.b,b.a);
        for(auto&q:g_parts)if(q.type==b.type)glVertex3d(F(q.p.x),F(q.p.y),F(q.p.z));}
    glEnd();
    // gibs as boxes
    glEnable(GL_LIGHTING);
    for(auto&q:g_parts)if(q.type==6){
        glPushMatrix();glTranslated(F(q.p.x),F(q.p.y),F(q.p.z));
        glScalef(0.12f,0.08f,0.1f);glDisable(GL_TEXTURE_2D);
        glColor3f(0.6f,0.1f,0.1f);unitCube();glPopMatrix();}
    glDisable(GL_BLEND);}
static void renderNPCs(){
    for(auto&n:g_npcs){
        if(n.state==2){drawRagdoll(n.rd,n.cr,n.cg,n.cb);continue;}
        Vec3 base=n.p;Vec3 f(std::cos(n.heading),0,std::sin(n.heading));
        Vec3 rt=Vec3(f.z,0,-f.x);
        double ph=n.phase;
        Vec3 pelvis=base+Vec3(0,n.sit?0.55:0.9,0);
        Vec3 chest=pelvis+Vec3(0,0.42,0);
        Vec3 head=chest+Vec3(0,0.26,0);
        drawLimb(pelvis,chest,0.26f,n.cr,n.cg,n.cb);
        drawLimb(chest,head,0.1f,0.75f,0.55f,0.45f);
        if(n.sit){
            drawLimb(pelvis,pelvis+f*0.4,0.1f,0.15f,0.15f,0.3f);
            drawLimb(pelvis+f*0.4,base+Vec3(0,0.1,0),0.08f,0.15f,0.15f,0.3f);
            drawLimb(pelvis,pelvis+f*0.4-rt*0.2,0.1f,0.15f,0.15f,0.3f);
            drawLimb(pelvis+f*0.4-rt*0.2,base+Vec3(0,0.1,0)-rt*0.2,0.08f,0.15f,0.15f,0.3f);
        }else{
            double s1=sin(ph),s2=sin(ph+M_PI);
            drawLimb(pelvis,base+f*s1*0.25+Vec3(0,0.05,0),0.09f,0.15f,0.15f,0.3f);
            drawLimb(pelvis,base+f*s2*0.25+Vec3(0,0.05,0),0.09f,0.15f,0.15f,0.3f);
            drawLimb(chest-rt*0.22,chest-rt*0.22+f*s2*0.15,0.07f,n.cr*0.8,n.cg*0.8,n.cb*0.8);
            drawLimb(chest+rt*0.22,chest+rt*0.22+f*s1*0.15,0.07f,n.cr*0.8,n.cg*0.8,n.cb*0.8);}
        glColor3f(0.75f,0.55f,0.45f);
        glPushMatrix();Mat4 m=frameMat(rt,Vec3(0,1,0),f,head);
        glLoadMatrixd(m.m);glDisable(GL_TEXTURE_2D);glScalef(0.2f,0.22f,0.2f);unitCube();glPopMatrix();}
    // pigeons
    for(auto&pg:g_pigeons){
        if(pg.dead)continue;
        glPushMatrix();glTranslated(F(pg.p.x),F(pg.p.y),F(pg.p.z));
        glDisable(GL_TEXTURE_2D);glColor3f(0.6f,0.6f,0.65f);
        glScalef(0.18f,0.12f,0.12f);unitCube();glPopMatrix();}}
static void renderReplayGhost(){
    if(g_replayBuf.empty())return;
    size_t idx=(size_t)(g_replayT*60);
    if(idx>=g_replayBuf.size())idx=g_replayBuf.size()-1;
    const Snap&s=g_replayBuf[idx];
    if(s.rag){
        RagPoint tmp[11];
        for(int i=0;i<11;i++)tmp[i].p=Vec3(s.pts[i][0],s.pts[i][1],s.pts[i][2]);
        Ragdoll fake;fake.pts[0]=tmp[0]; // copy all
        for(int i=0;i<11;i++)fake.pts[i]=tmp[i];
        for(int j=0;j<10;j++)fake.broken[j]=(s.broken>>j)&1;
        drawRagdoll(fake,0.5f,0.1f,0.1f);}
    if(s.board){
        Quat q{s.bq[0],s.bq[1],s.bq[2],s.bq[3]};
        drawBoardAt(Vec3(s.bp[0],s.bp[1],s.bp[2]),q);}}
static void render(){
    glViewport(0,0,g_w,g_h);
    glClearColor(0.04f,0.05f,0.08f,1);
    glClear(GL_COLOR_BUFFER_BIT|GL_DEPTH_BUFFER_BIT);
    double aspect=g_w/(double)g_h;
    glMatrixMode(GL_PROJECTION);glLoadIdentity();
    glLoadMatrixd(persp(camFov*M_PI/180,aspect,0.1,300).m);
    glMatrixMode(GL_MODELVIEW);glLoadIdentity();
    glLoadMatrixd(lookAt(camPos,camTgt,camUp).m);
    glEnable(GL_DEPTH_TEST);
    glEnable(GL_LIGHTING);glEnable(GL_LIGHT0);
    GLfloat lp[4]={0.4,0.85,0.35,0};
    glLightfv(GL_LIGHT0,GL_POSITION,lp);
    GLfloat diff[4]={0.55,0.6,0.78,1};glLightfv(GL_LIGHT0,GL_DIFFUSE,diff);
    GLfloat amb[4]={0.22,0.22,0.3,1};glLightModelfv(GL_LIGHT_MODEL_AMBIENT,amb);
    glEnable(GL_COLOR_MATERIAL);glColorMaterial(GL_FRONT_AND_BACK,GL_AMBIENT_AND_DIFFUSE);
    glEnable(GL_FOG);glFogi(GL_FOG_MODE,GL_LINEAR);
    glFogf(GL_FOG_START,35);glFogf(GL_FOG_END,150);
    GLfloat fc[4]={0.04,0.05,0.08,1};glFogfv(GL_FOG_COLOR,fc);
    renderWorld();
    renderDecals();
    renderNPCs();
    if(!g_replay){
        if(rider.alive){drawBoardAt(rider.p,rider.boardQ);drawSkater();}
        if(fb.active)drawBoardAt(fb.p,fb.q);
        if(playerRag.active)drawRagdoll(playerRag,0.55f,0.12f,0.12f);
    }else renderReplayGhost();
    renderParticles();
    glDisable(GL_FOG);
    if(g_hud){
        glMatrixMode(GL_PROJECTION);glPushMatrix();glLoadIdentity();
        glOrtho(0,g_w,g_h,0,-100,100);
        glMatrixMode(GL_MODELVIEW);glPushMatrix();glLoadIdentity();
        glDisable(GL_LIGHTING);
        double speed=std::hypot(rider.v.x,rider.v.z);
        char buf[128];
        snprintf(buf,128,"SPEED %d KM/H", (int)(speed*3.6));
        drawText(14,12,2.2f,buf,0.8f,0.85f,0.9f);
        snprintf(buf,128,"SCORE %d", (int)g_score);
        drawText(14,34,2.2f,buf,0.9f,0.8f,0.3f);
        snprintf(buf,128,"COMBO X%d", (int)g_combo);
        drawText(14,56,2.2f,buf,g_combo>1?1:0.5f,0.3f,0.3f);
        snprintf(buf,128,"TRAUMA %d%%", (int)clampd(g_carnage,0,100));
        drawText(14,78,2.0f,buf,1,0.2f,0.2f);
        // trauma bar
        glBegin(GL_QUADS);
        glColor3f(0.3f,0.05f,0.05f);glVertex2f(14,100);glVertex2f(214,100);glVertex2f(214,108);glVertex2f(14,108);
        glColor3f(0.9f,0.1f,0.1f);glVertex2f(14,100);glVertex2f(14+200*clampd(g_carnage/100,0,1),100);
        glVertex2f(14+200*clampd(g_carnage/100,0,1),108);glVertex2f(14,108);
        glEnd();
        for(size_t i=0;i<g_feed.size();i++){
            double age=g_time-g_feedT[i];float a=(float)clampd(1-age/4,0,1);
            drawText(14,g_h-30-i*20,2.0f,g_feed[i],a,a*0.9,a*0.4);}
        for(size_t i=0;i<g_trauma.size();i++)
            drawText(g_w-230,12+i*16,1.6f,g_trauma[i],0.9f,0.25f,0.25f);
        snprintf(buf,128,"FPS %d  CAM %d  BONES %d SEVERS %d PEDS %d",g_fps,g_camMode,(int)g_bones,(int)g_severs,(int)g_pedCas);
        drawText(14,g_h-16,1.6f,buf,0.5f,0.55f,0.6f);
        drawText(14,120,1.5f,"WASD RIDE  SPACE OLLIE  Z/X/C/V TRICKS  G GRAB",0.4f,0.45f,0.5f);
        drawText(14,136,1.5f,"M MANUAL  B BAIL  R RESPAWN  K CLEAR DECALS",0.4f,0.45f,0.5f);
        drawText(14,152,1.5f,"P REPLAY  H HUD  1/2/3 CAMERA",0.4f,0.45f,0.5f);
        if(g_replay)drawText(g_w/2-60,20,3,"SLOW-MO REPLAY",1,0.3,0.3);
        glMatrixMode(GL_PROJECTION);glPopMatrix();
        glMatrixMode(GL_MODELVIEW);glPopMatrix();
        glEnable(GL_LIGHTING);}
    SwapBuffers(g_dc);}

// -------------------------------------------------------------- camera -----
static void updateCamera(double dt){
    Vec3 target=rider.alive?rider.p:(playerRag.active?playerRag.pts[2].p:rider.p);
    Vec3 vel=rider.alive?rider.v:(playerRag.active?(playerRag.pts[1].v-playerRag.pts[0].v):Vec3());
    Vec3 dir=vel.len()>1?vel.norm():Vec3(std::cos(rider.heading),0,std::sin(rider.heading));
    Vec3 eye;
    if(g_camMode==0){
        eye=target-dir*5.2+Vec3(0,2.4,0);
        camFov=62+clampd(std::hypot(rider.v.x,rider.v.z),0,10)*1.2;
    }else if(g_camMode==1){
        eye=target-dir*2.3+Vec3(0,0.35,0);
        camFov=100;
    }else{
        static double orb=0;orb+=dt*0.4;
        eye=target+Vec3(cos(orb)*6,3.2,sin(orb)*6);
        camFov=70;}
    if(g_replay){
        static double orb2=0;orb2+=dt*0.25;
        eye=target+Vec3(cos(orb2)*5,2.5,sin(orb2)*5);camFov=60;}
    eye.y=std::max(eye.y,0.3);
    Vec3 tgt=target+Vec3(0,1.1,0);
    double k=clampd(dt*8,0,1);
    camPos=camPos+(eye-camPos)*k;
    camTgt=camTgt+(tgt-camTgt)*k;}

// -------------------------------------------------------------- respawn ----
static void respawn(){
    rider.p=Vec3(-34,0,6);rider.v=Vec3();rider.heading=0;
    rider.alive=true;rider.grounded=true;rider.manual=false;rider.noseManual=false;
    rider.popCharge=0;rider.flipKind=0;rider.flipProg=0;rider.flipDone=0;rider.flipName.clear();
    rider.spinAcc=0;rider.grabTime=0;rider.airTime=0;rider.grindRail=-1;
    rider.boardQ=Quat();
    fb.active=false;playerRag.active=false;
    g_combo=0;g_comboT=0;
    camPos=rider.p+Vec3(-5,2.4,0);camTgt=rider.p;}

// --------------------------------------------------------------- input -----
static LRESULT CALLBACK WndProc(HWND h,UINT msg,WPARAM wp,LPARAM lp){
    switch(msg){
    case WM_DESTROY:PostQuitMessage(0);return 0;
    case WM_SIZE:{RECT r;GetClientRect(h,&r);g_w=r.right-r.bottom+0;g_w=r.right;g_h=r.bottom;return 0;}
    case WM_KEYDOWN:
        if(!(lp&0x40000000)){
            g_keys[wp]=true;g_pressed[wp]=true;
            if(wp=='H')g_hud=!g_hud;
            if(wp=='R'){respawn();g_replay=false;}
            if(wp=='K'){g_decals.clear();g_pools.clear();addFeed("PARK WIPED CLEAN");}
            if(wp=='P')g_replay=!g_replay,g_replayT=0;
            if(wp=='1')g_camMode=0;
            if(wp=='2')g_camMode=1;
            if(wp=='3')g_camMode=2;}
        return 0;
    case WM_KEYUP:g_keys[wp]=false;return 0;}
    return DefWindowProc(h,msg,wp,lp);}

// ----------------------------------------------------------------- main ----
int WINAPI WinMain(HINSTANCE hInst,HINSTANCE,LPSTR,int){
    g_hInst=hInst;
    WNDCLASS wc{};wc.lpfnWndProc=WndProc;wc.hInstance=hInst;
    wc.lpszClassName="SplatPark01";wc.hCursor=LoadCursor(nullptr,IDC_ARROW);
    RegisterClass(&wc);
    g_hwnd=CreateWindowEx(0,"SplatPark01","SPLAT PARK '01",
        WS_OVERLAPPEDWINDOW,100,100,g_w,g_h,nullptr,nullptr,hInst,nullptr);
    g_dc=GetDC(g_hwnd);
    PIXELFORMATDESCRIPTOR pfd{};pfd.nSize=sizeof(pfd);pfd.dwFlags=PFD_DRAW_TO_WINDOW|PFD_SUPPORT_OPENGL|PFD_DOUBLEBUFFER;
    pfd.iPixelType=PFD_TYPE_RGBA;pfd.cColorBits=24;pfd.cDepthBits=24;pfd.iLayerType=PFD_MAIN_PLANE;
    int pf=ChoosePixelFormat(g_dc,&pfd);SetPixelFormat(g_dc,pf,&pfd);
    g_gl=wglCreateContext(g_dc);wglMakeCurrent(g_dc,g_gl);
    glShadeModel(GL_FLAT);
    glHint(GL_PERSPECTIVE_CORRECTION_HINT,GL_NICEST);
    glEnable(GL_NORMALIZE);
    genTextures();
    buildWorld();
    respawn();
    addFeed("WELCOME TO THE BLOCK");
    audioInit();
    LARGE_INTEGER freq,now,last;QueryPerformanceFrequency(&freq);
    QueryPerformanceCounter(&last);
    double acc=0;bool running=true;
    while(running){
        MSG msg;
        while(PeekMessage(&msg,nullptr,0,0,PM_REMOVE)){
            if(msg.message==WM_QUIT){running=false;break;}
            TranslateMessage(&msg);DispatchMessage(&msg);}
        if(!running)break;
        QueryPerformanceCounter(&now);
        double dt=(double)(now.QuadPart-last.QuadPart)/(double)freq.QuadPart;
        last=now;if(dt>0.1)dt=0.1;g_frameDt=dt;
        g_fpsC++;g_fpsT+=dt;
        if(g_fpsT>=1){g_fps=g_fpsC;g_fpsC=0;g_fpsT=0;}
        if(!g_replay){
            acc+=dt;int steps=0;
            while(acc>=DT&&steps<10){stepSim(DT);acc-=DT;steps++;}
            if(acc>DT*10)acc=0;
        }else g_replayT+=dt*0.25;
        // continuous audio state
        double speed=std::hypot(rider.v.x,rider.v.z);
        if(!(rider.alive&&rider.grounded&&rider.grindRail<0))cRollG=0;
        double dh=Vec3(g_hydrantPos.x-camPos.x,0,g_hydrantPos.z-camPos.z).len();
        cWaterG=dh<12?(1-dh/12)*0.35:0;
        updateCamera(dt);
        recordSnap();
        audioPump();
        render();
        clearPressed();
        Sleep(1);}
    waveOutClose(g_wo);
    return 0;}