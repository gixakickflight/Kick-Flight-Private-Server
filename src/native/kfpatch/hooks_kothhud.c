// KotH phase 5 step 3 (docs/re-notes/koth-5-sprites.md): can libkfpatch load and show ONE custom Sprite in battle?
// Test A: AssetBundle bytes embedded in this library (kothhud_bundle.S) -> LoadFromMemory -> LoadAsset(name, Sprite) -> Unload(false)
// -> strong GC handle -> new GameObject + Image under TimeView. If LoadFromMemory yields nothing, the bytes are written to the app files
// directory and loaded with LoadFromFileAsync, polled on later ticks.
// Driven by the existing TimeView.SetTime hook (hooks_pinghud.c, slot 26): Unity main thread, ~1 Hz. One attempt per TimeView (= per
// match); any failure is logged and disables the icon until the next match. KotH only (kf_koth_active()).
#include <stdbool.h>
#include <stdio.h>
#include <string.h>
#include "kfpatch.h"
#include "koth_api.h"

extern uintptr_t g_base;
uint32_t kf_gc_new(void* o);            // hooks_pinghud.c
void* kf_gc_get(uint32_t h);
void kf_gc_free(uint32_t h);
void* kf_il2cpp_str(const char* s);

extern const unsigned char kf_kothhud_bundle[], kf_kothhud_bundle_end[];   // kothhud_bundle.S

#define HLOG(...) __android_log_print(ANDROID_LOG_INFO, "KFHUD", __VA_ARGS__)
#define FN(ret, rva, ...) ((ret (*)(__VA_ARGS__))(g_base + (rva)))

typedef struct { float x, y, z; } v3_t;
typedef struct { float x, y; } v2f_t;

#define ASSET_NAME "assets/colorful/assetbundleresources/ui/koth/koth_icon_zone_bold.png"
#define OBJ_NAME "KFKothIcon"
#define ICON_SIZE 56.0f
#ifndef KF_KOTHHUD_X
#define KF_KOTHHUD_X 0.0f               // local position relative to the TimeView (GameTime) pivot
#endif
#ifndef KF_KOTHHUD_Y
#define KF_KOTHHUD_Y -80.0f
#endif
#define FILE_PATH "/data/data/world.global.fenix/files/kf_kothhud.bundle"
#define FILE_WAIT_TICKS 10

// .rodata icall names used by the AssetBundle wrappers (preflight: il2cpp_resolve_icall must know them)
#define LIT_LOAD_MEMORY 0x32E182Eu
#define LIT_LOAD_FILE 0x32E177Cu
#define LIT_LOAD_ASSET 0x32E18E7u
#define LIT_UNLOAD 0x32E197Au

enum { ST_IDLE, ST_WAIT_FILE, ST_DONE, ST_FAILED };
static int st, waited;
static uint32_t h_view, h_sprite, h_request, h_go;

static int alive(void* o) {
    return o && *(void* volatile*)((char*)o + 0x10) != NULL && FN(int, 0x23E1338u, void*, void*)(o, NULL) != 0;
}
static void* klass_of(void* o) { return *(void* volatile*)o; }
static void* type_of_class(void* klass) {   // il2cpp_type_get_object(il2cpp_class_get_type(klass))
    return FN(void*, 0x120A318u, void*)(FN(void*, 0x1208D10u, void*)(klass));
}
static void fail(const char* step) {
    st = ST_FAILED;
    HLOG("FAIL at %s: icon disabled for this match", step);
}

static int icall_known(uint32_t lit, const char* what) {
    const char* name = (const char*)(g_base + lit);
    void* p = FN(void*, 0x1208C54u, const char*)(name);
    HLOG("icall %s \"%.96s\" -> %p", what, name, p);
    return p != NULL;
}

static void* sprite_from_bundle(void* ab, void* spriteKlass) {
    void* type = type_of_class(spriteKlass);
    if (!type) return NULL;
    void* spr = FN(void*, 0x319BDA0u, void*, void*, void*, void*)(ab, kf_il2cpp_str(ASSET_NAME), type, NULL);
    HLOG("LoadAsset(%s, Sprite) -> %p", ASSET_NAME, spr);
    FN(void, 0x319C500u, void*, int, void*)(ab, 0, NULL);   // Unload(false): keep the loaded sprite
    HLOG("Unload(false) done");
    if (!spr || klass_of(spr) != spriteKlass || !alive(spr)) return NULL;
    return spr;
}

static void make_icon(void* view, void* bgImg, void* sprite) {
    void* viewGo = FN(void*, 0x29ADEF0u, void*, void*)(view, NULL);
    void* viewTr = FN(void*, 0x29ADE84u, void*, void*)(view, NULL);
    if (!viewGo || !viewTr) { fail("TimeView gameObject/transform"); return; }
    void* go = FN(void*, 0x1223ED8u, void*)(klass_of(viewGo));   // object_new(GameObject)
    if (!go) { fail("new GameObject"); return; }
    FN(void, 0x23DE48Cu, void*, void*, void*)(go, kf_il2cpp_str(OBJ_NAME), NULL);
    void* img = FN(void*, 0x23DE6D4u, void*, void*, void*)(go, type_of_class(klass_of(bgImg)), NULL);   // AddComponent(Image)
    if (!img) { fail("AddComponent(Image)"); return; }
    FN(void, 0x23DED00u, void*, int, void*)(go, FN(int, 0x23DEC94u, void*, void*)(viewGo, NULL), NULL);   // layer
    FN(void, 0x2491DB8u, void*, void*, void*)(img, sprite, NULL);   // Image.sprite
    FN(void, 0x248A860u, void*, int, void*)(img, 0, NULL);          // raycastTarget = false
    void* tr = FN(void*, 0x29ADE84u, void*, void*)(img, NULL);
    if (!tr) { fail("icon transform"); return; }
    FN(void, 0x278A224u, void*, void*, int, void*)(tr, viewTr, 0, NULL);   // SetParent(worldPositionStays: false)
    v2f_t size = {ICON_SIZE, ICON_SIZE};
    FN(void, 0x2777DB4u, void*, v2f_t, void*)(tr, size, NULL);
    v3_t one = {1.0f, 1.0f, 1.0f}, pos = {KF_KOTHHUD_X, KF_KOTHHUD_Y, 0.0f};
    FN(void, 0x278A05Cu, void*, v3_t, void*)(tr, one, NULL);
    FN(void, 0x2789768u, void*, v3_t, void*)(tr, pos, NULL);
    FN(void, 0x278B1F4u, void*, void*)(tr, NULL);
    kf_gc_free(h_go);
    h_go = kf_gc_new(go);
    st = ST_DONE;

    int n = FN(int, 0x278B11Cu, void*, void*)(viewTr, NULL), icons = 0;   // evidence: exactly one icon under this TimeView
    for (int i = 0; i < n && i < 64; i++) {
        void* child = FN(void*, 0x278B6C0u, void*, int, void*)(viewTr, i, NULL);
        void* nm = child ? FN(void*, 0x23EB894u, void*, void*)(child, NULL) : NULL;   // Object.get_name
        if (!nm || *(int*)((char*)nm + 0x10) != (int)strlen(OBJ_NAME)) continue;
        const uint16_t* c = (const uint16_t*)((char*)nm + 0x14);
        size_t k = 0;
        while (k < strlen(OBJ_NAME) && c[k] == (uint16_t)OBJ_NAME[k]) k++;
        if (k == strlen(OBJ_NAME)) icons++;
    }
    HLOG("icon shown: go=%p img=%p sprite=%p view=%p icons_under_view=%d", go, img, sprite, view, icons);
}

static void finish_with_bundle(void* view, void* bgImg, void* spriteKlass, void* ab) {
    void* spr = sprite_from_bundle(ab, spriteKlass);
    if (!spr) { fail("LoadAsset sprite"); return; }
    kf_gc_free(h_sprite);
    h_sprite = kf_gc_new(spr);
    make_icon(view, bgImg, spr);
}

static void start_file_fallback(void) {
    size_t n = (size_t)(kf_kothhud_bundle_end - kf_kothhud_bundle);
    FILE* f = fopen(FILE_PATH, "wb");
    if (!f) { fail("fallback fopen"); return; }
    size_t w = fwrite(kf_kothhud_bundle, 1, n, f);
    if (fclose(f) != 0 || w != n) { fail("fallback write"); return; }
    if (!icall_known(LIT_LOAD_FILE, "LoadFromFileAsync")) { fail("LoadFromFileAsync icall"); return; }
    void* req = FN(void*, 0x319BBBCu, void*, void*)(kf_il2cpp_str(FILE_PATH), NULL);
    HLOG("LoadFromFileAsync(%s) -> request %p", FILE_PATH, req);
    if (!req) { fail("LoadFromFileAsync"); return; }
    kf_gc_free(h_request);
    h_request = kf_gc_new(req);
    st = ST_WAIT_FILE;
    waited = 0;
}

static void start_embedded(void* view, void* bgImg, void* spriteKlass) {
    size_t n = (size_t)(kf_kothhud_bundle_end - kf_kothhud_bundle);
    if (!icall_known(LIT_LOAD_ASSET, "LoadAsset") || !icall_known(LIT_UNLOAD, "Unload")) { fail("AssetBundle icalls"); return; }
    void* corlib = FN(void*, 0x1208C4Cu, void)();
    void* byteKlass = corlib ? FN(void*, 0x1208CACu, void*, const char*, const char*)(corlib, "System", "Byte") : NULL;
    if (!byteKlass) { fail("System.Byte class"); return; }
    void* arr = FN(void*, 0x1208C6Cu, void*, size_t)(byteKlass, n);
    if (!arr || *(size_t*)((char*)arr + 0x18) != n) { fail("il2cpp_array_new"); return; }
    memcpy((char*)arr + 0x20, kf_kothhud_bundle, n);
    uint32_t h_arr = kf_gc_new(arr);
    void* ab = NULL;
    if (icall_known(LIT_LOAD_MEMORY, "LoadFromMemory")) {
        ab = FN(void*, 0x319BCB8u, void*, void*)(arr, NULL);
        HLOG("LoadFromMemory(%zu bytes) -> %p", n, ab);
    }
    kf_gc_free(h_arr);
    if (ab) finish_with_bundle(view, bgImg, spriteKlass, ab);
    else start_file_fallback();
}

void kf_kothhud_tick(void* view) {
#ifdef KF_KOTHHUD_OFF
    (void)view;
#else
    if (view != kf_gc_get(h_view)) {   // new match: forget the previous one (its objects die with its scene)
        kf_gc_free(h_view); kf_gc_free(h_request); kf_gc_free(h_go);
        h_request = h_go = 0;
        h_view = kf_gc_new(view);
        st = ST_IDLE;
        HLOG("new TimeView %p koth=%d", view, kf_koth_active() ? 1 : 0);
    }
    if (st == ST_DONE || st == ST_FAILED || !kf_koth_active()) return;

    void* bgImg = *(void* volatile*)((char*)view + 0x60);   // TimeView._bg (Image): template for the Image and Sprite classes
    if (!alive(bgImg)) { fail("TimeView._bg"); return; }
    void* bgSprite = FN(void*, 0x2491DB0u, void*, void*)(bgImg, NULL);
    if (!bgSprite) { fail("TimeView._bg.sprite"); return; }
    void* spriteKlass = klass_of(bgSprite);

    if (st == ST_IDLE) {
        void* spr = kf_gc_get(h_sprite);
        if (alive(spr)) { HLOG("sprite %p still loaded, reusing", spr); make_icon(view, bgImg, spr); }
        else start_embedded(view, bgImg, spriteKlass);
        return;
    }
    void* req = kf_gc_get(h_request);
    if (!req) { fail("fallback request handle"); return; }
    if (!FN(int, 0x29A7024u, void*, void*)(req, NULL)) {
        if (++waited > FILE_WAIT_TICKS) fail("fallback isDone timeout");
        return;
    }
    void* ab = FN(void*, 0x319C654u, void*, void*)(req, NULL);
    HLOG("request done after %d ticks, assetBundle=%p", waited, ab);
    if (!ab) { fail("fallback assetBundle"); return; }
    finish_with_bundle(view, bgImg, spriteKlass, ab);
#endif
}
