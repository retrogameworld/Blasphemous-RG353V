// UA_CHEATS=<file> (a name without a / is beside ua_host): a cheats menu over the game, drawn by the host, that runs the game's own commands (a game's
// debug console, a static method, ...) through Mono. Nothing is drawn and no input is taken unless the file is given.
//
// The file (one setting or entry a line; # starts a comment):
//   title <text>                       the menu's title (default "Cheats")
//   open <path>                        (optional) the menu opens with SELECT while this game bool is true (e.g. the
//                                      game's pause screen is up); a small "SELECT: <title>" hint shows then
//   request <path>                     (optional) the menu opens when the game sets this static bool (e.g. a "Cheats"
//                                      entry a game patch adds to the game's own menu); the host sets it back
//   menu <path>                        the game's menu is up (a "go" entry waits for it to close; default: open's)
//   call <assembly>:<class>:<path>:<method>
//                                      the game's command runner: a method taking one string, on the object the
//                                      path leads to (Blasphemous: its ConsoleWidget.ProcessCommand)
//   close <assembly>:<class>:<path>:<method>
//                                      what closes the game's menu before a "go" entry runs (no arguments)
//   toggle <label> | <command> | <path>   an ON/OFF entry: runs the command; the path's bool shows the state
//   run <label> | <command>[; <command>...]   runs the commands (the menu stays open)
//   go <label> | <command>[; ...]      closes the menu and the game's menu, then runs the commands
//   list <label> | <path to a List<T>> | <id field> | <caption field> | <filter bool field or -> | <command with %s>
//                                      a submenu of the list's objects (by caption, else id); choosing one closes
//                                      the menus and runs the command with its id (e.g. teleport go %s)
// A <path> is <assembly>:<class>:<static field>[.<field>...] (instance fields after the first: e.g.
// Assembly-CSharp:Gameplay.UI.UIController:instance.pauseWidget.isActive).
//
// Pad while open: d-pad up/down (held: repeats), L1/R1 a page, A choose, B back (or close), SELECT/START close.
// The game sees a centred pad and no buttons while the menu is open.
//
// Threads: input on the UI thread (cheat_key / cheat_axes / cheat_tick), the game's side on UnityMain
// (cheat_frame: reads the flags, runs the commands), drawing on the render thread (cheat_draw, a framebuffer copy
// like fpsosd.c's; GLES 3 single-sampled windows only).
#include "glpresent.h"
#include "cheatmenu.h"
#include "osk_font.h"
#include "hitches.h"
#include "../loader/so_loader.h"
#include "../jni/unityplayer.h"

#include <dlfcn.h>
#include <pthread.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#include <unistd.h>

/* ---- configuration ------------------------------------------------------------------------------- */
enum { E_TOGGLE, E_RUN, E_GO, E_LIST };
#define MAX_ENTRIES 40
#define MAX_ITEMS 256
#define TXT 160
struct entry { int kind; char label[64], cmd[TXT], path[TXT], idf[48], capf[48], filt[48]; int state; };
static struct entry ents[MAX_ENTRIES];
static int nents;
static char title[48] = "Cheats", open_spec[TXT], call_spec[TXT], close_spec[TXT], request_spec[TXT], menu_spec[TXT];
static int enabled;

static double now_s(void) { struct timespec t; clock_gettime(CLOCK_MONOTONIC, &t); return t.tv_sec + t.tv_nsec / 1e9; }

static char *trim(char *s)
{
    while (*s == ' ' || *s == '\t') s++;
    char *e = s + strlen(s);
    while (e > s && (e[-1] == ' ' || e[-1] == '\t' || e[-1] == '\r' || e[-1] == '\n')) *--e = 0;
    return s;
}
static int split(char *s, char **f, int max)     /* fields separated by | */
{
    int n = 0;
    while (n < max) {
        char *b = strchr(s, '|');
        if (b) *b = 0;
        f[n++] = trim(s);
        if (!b) break;
        s = b + 1;
    }
    return n;
}

static void load(const char *file)
{
    FILE *f = fopen(file, "r");
    if (!f) { fprintf(stderr, "[cheats] %s: cannot read it: no cheats menu\n", file); return; }
    char line[512];
    while (fgets(line, sizeof line, f)) {
        char *s = trim(line), *f5[6];
        if (!*s || *s == '#') continue;
        char *sp = strpbrk(s, " \t");
        if (!sp) continue;
        *sp = 0;
        char *rest = trim(sp + 1);
        if (!strcmp(s, "title")) snprintf(title, sizeof title, "%s", rest);
        else if (!strcmp(s, "open")) snprintf(open_spec, sizeof open_spec, "%s", rest);
        else if (!strcmp(s, "call")) snprintf(call_spec, sizeof call_spec, "%s", rest);
        else if (!strcmp(s, "close")) snprintf(close_spec, sizeof close_spec, "%s", rest);
        else if (!strcmp(s, "request")) snprintf(request_spec, sizeof request_spec, "%s", rest);
        else if (!strcmp(s, "menu")) snprintf(menu_spec, sizeof menu_spec, "%s", rest);
        else if (nents < MAX_ENTRIES) {
            struct entry *e = &ents[nents];
            memset(e, 0, sizeof *e);
            int n = split(rest, f5, 6);
            if (!strcmp(s, "toggle") && n >= 3) { e->kind = E_TOGGLE; snprintf(e->cmd, TXT, "%s", f5[1]); snprintf(e->path, TXT, "%s", f5[2]); }
            else if ((!strcmp(s, "run") || !strcmp(s, "go")) && n >= 2) { e->kind = !strcmp(s, "go") ? E_GO : E_RUN; snprintf(e->cmd, TXT, "%s", f5[1]); }
            else if (!strcmp(s, "list") && n >= 6) {
                e->kind = E_LIST; snprintf(e->path, TXT, "%s", f5[1]); snprintf(e->idf, 48, "%s", f5[2]);
                snprintf(e->capf, 48, "%s", f5[3]); snprintf(e->filt, 48, "%s", strcmp(f5[4], "-") ? f5[4] : ""); snprintf(e->cmd, TXT, "%s", f5[5]);
            } else { fprintf(stderr, "[cheats] not understood: %s %s\n", s, rest); continue; }
            snprintf(e->label, sizeof e->label, "%s", f5[0]);
            e->state = -1;
            nents++;
        }
    }
    fclose(f);
    enabled = nents > 0 && *call_spec && (*open_spec || *request_spec);
    if (!*menu_spec) snprintf(menu_spec, sizeof menu_spec, "%s", open_spec);
    fprintf(stderr, "[cheats] %s: %d entries%s\n", file, nents, enabled ? "" : " (needs open or request, call and entries): off");
}

/* ---- the menu's state (UI thread writes, others read under mu) ------------------------------------ */
static pthread_mutex_t mu = PTHREAD_MUTEX_INITIALIZER;
static struct {
    int open, sub;                     /* open; sub = index of the list entry shown, -1 the main menu */
    int sel, top, sub_sel, sub_top;
    int dirty, gen;
    unsigned char owned[256];
    int dy[8], cur_dy, rep_dir;
    double next_rep;
} M = { .sub = -1 };
static volatile int g_hint;            /* the open flag (UnityMain writes) */
static char items_id[MAX_ITEMS][64], items_cap[MAX_ITEMS][64];
static int nitems = -1;                /* the open submenu's items (UnityMain fills them), -1: not read yet */

/* commands for UnityMain: a small queue */
#define QN 16
static struct { char cmd[TXT]; int go; } q[QN];
static int qh, qt;
static void enqueue(const char *cmd, int go)
{
    pthread_mutex_lock(&mu);
    if ((qt + 1) % QN != qh) { snprintf(q[qt].cmd, TXT, "%s", cmd); q[qt].go = go; qt = (qt + 1) % QN; }
    pthread_mutex_unlock(&mu);
}

void cheat_init(int width, int height);
static int win_w, win_h, scale;

void cheat_init(int width, int height)
{
    const char *f = getenv("UA_CHEATS");
    if (!f || !*f) return;
    win_w = width; win_h = height;
    scale = height / 240 > 0 ? height / 240 : 1;
    char p[512];
    if (f[0] != '/') {                 /* a relative name: beside ua_host (the port's folder) */
        ssize_t n = readlink("/proc/self/exe", p, sizeof p - 1);
        char *sl = n > 0 ? (p[n] = 0, strrchr(p, '/')) : NULL;
        if (sl && (size_t)(sl - p) + 2 + strlen(f) < sizeof p) { strcpy(sl + 1, f); f = p; }
    }
    load(f);
}

int cheat_active(void) { return enabled && M.open; }

/* ---- input (UI thread) -------------------------------------------------------------------------------- */
#define ROWS 9
static int count_now(void) { return M.sub >= 0 ? (nitems > 0 ? nitems : 0) : nents; }
static void move(int d)
{
    int n = count_now();
    if (n <= 0) return;
    int *sel = M.sub >= 0 ? &M.sub_sel : &M.sel, *top = M.sub >= 0 ? &M.sub_top : &M.top;
    *sel += d;
    if (*sel < 0) *sel = d < -1 ? 0 : n - 1;
    if (*sel >= n) *sel = d > 1 ? n - 1 : 0;
    if (*sel < *top) *top = *sel;
    if (*sel >= *top + ROWS) *top = *sel - ROWS + 1;
    M.dirty = 1;
}
static void close_menu(void) { M.open = 0; M.sub = -1; M.dirty = 1; }

static void choose(void)
{
    if (M.sub >= 0) {
        if (nitems <= 0 || M.sub_sel >= nitems) return;
        char c[TXT];
        snprintf(c, sizeof c, ents[M.sub].cmd, items_id[M.sub_sel]);
        enqueue(c, 1);
        close_menu();
        return;
    }
    if (M.sel >= nents) return;
    struct entry *e = &ents[M.sel];
    switch (e->kind) {
    case E_TOGGLE: case E_RUN: enqueue(e->cmd, 0); M.dirty = 1; break;
    case E_GO: enqueue(e->cmd, 1); close_menu(); break;
    case E_LIST: M.sub = M.sel; M.sub_sel = M.sub_top = 0; nitems = -1; M.dirty = 1; break;
    }
}

int cheat_key(int keycode, int down)
{
    if (!enabled || keycode <= 0 || keycode > 255) return 0;
    if (!down) {
        if (!M.owned[keycode]) return 0;
        M.owned[keycode] = 0;
        return 1;
    }
    if (!M.open) {
        if (keycode != UP_KEYCODE_BUTTON_SELECT || !g_hint || !*open_spec) return 0;
        M.owned[keycode] = 1;
        M.open = 1; M.sub = -1; M.dirty = 1;
        fprintf(stderr, "[cheats] opened\n");
        return 1;
    }
    M.owned[keycode] = 1;
    switch (keycode) {
    case UP_KEYCODE_BUTTON_A: case UP_KEYCODE_DPAD_CENTER: case UP_KEYCODE_ENTER: choose(); break;
    case UP_KEYCODE_BUTTON_B: case UP_KEYCODE_BACK:
        if (M.sub >= 0) { M.sub = -1; M.dirty = 1; } else close_menu();
        break;
    case UP_KEYCODE_BUTTON_SELECT: case UP_KEYCODE_BUTTON_START: close_menu(); break;
    case UP_KEYCODE_BUTTON_L1: move(-ROWS); break;
    case UP_KEYCODE_BUTTON_R1: move(ROWS); break;
    case UP_KEYCODE_DPAD_UP: move(-1); M.rep_dir = -1; M.next_rep = now_s() + 0.35; break;
    case UP_KEYCODE_DPAD_DOWN: move(1); M.rep_dir = 1; M.next_rep = now_s() + 0.35; break;
    default: break;
    }
    if (!M.open) fprintf(stderr, "[cheats] closed\n");
    return 1;
}

void cheat_axes(int slot, float *v)
{
    if (slot < 0 || slot >= 8) return;
    if (!enabled || !M.open) { M.dy[slot] = 0; return; }
    int dy = v[5] > 0.5f ? 1 : v[5] < -0.5f ? -1 : 0;
    if (!dy && (v[1] > 0.5f || v[1] < -0.5f)) dy = v[1] > 0 ? 1 : -1;
    int was = M.dy[slot];
    M.dy[slot] = dy;
    if (dy && dy != was) { move(dy); M.cur_dy = dy; M.next_rep = now_s() + 0.35; }
    if (!dy && M.cur_dy == was) M.cur_dy = 0;
    for (int i = 0; i < 8; i++) v[i] = 0;     /* the game sees a centred pad */
}

int cheat_tick(void)
{
    if (!enabled || !M.open) return 0;
    double t = now_s();
    int dir = M.cur_dy;
    if (dir && t >= M.next_rep) { move(dir); M.next_rep = t + 0.07; }
    return dir != 0;
}

/* ---- the game's side (UnityMain) ---------------------------------------------------------------------- */
static struct {
    void *(*img_loaded)(const char *);
    void *(*from_name)(void *, const char *, const char *);
    void *(*field)(void *, const char *);
    uint32_t (*offset)(void *);
    void *(*vtable)(void *, void *);
    void *(*sdata)(void *);
    void *(*root)(void);
    void *(*ftype)(void *);
    void *(*tclass)(void *);
    void *(*method)(void *, const char *, int);
    void *(*invoke)(void *, void *, void **, void **);
    void *(*str_new)(void *, const char *);
    char *(*to_utf8)(void *);
    void (*mfree)(void *);
    void *(*obj_class)(void *);
    char *(*addr)(void *, int, uintptr_t);
    uintptr_t (*alen)(void *);
} mn;
static int mono_ok;                    /* 0 not yet, 1 ok, -1 off */

static int resolve_mono(void)
{
    if (mono_ok) return mono_ok > 0;
    void *h = mono_runtime_lib();
    if (!h) return 0;
#define S(n, s) (*(void **)&mn.n = so_dlsym(h, s), mn.n != NULL)
    int ok = S(img_loaded, "mono_image_loaded") & S(from_name, "mono_class_from_name") & S(field, "mono_class_get_field_from_name") &
             S(offset, "mono_field_get_offset") & S(vtable, "mono_class_vtable") & S(sdata, "mono_vtable_get_static_field_data") &
             S(root, "mono_get_root_domain") & S(ftype, "mono_field_get_type") & S(tclass, "mono_class_from_mono_type") &
             S(method, "mono_class_get_method_from_name") & S(invoke, "mono_runtime_invoke") & S(str_new, "mono_string_new") &
             S(to_utf8, "mono_string_to_utf8") & S(obj_class, "mono_object_get_class") & S(addr, "mono_array_addr_with_size") &
             S(alen, "mono_array_length");
    S(mfree, "mono_free");
#undef S
    if (!ok) { fprintf(stderr, "[cheats] this Mono lacks calls the menu needs: off\n"); mono_ok = -1; enabled = 0; return 0; }
    mono_ok = 1;
    fprintf(stderr, "[cheats] ready (Mono's calls found)\n");
    return 1;
}

/* a path's last object and field: <assembly>:<class>:<static>[.<field>...]; *obj the object holding the last
   field (NULL: a static field, its data in *sdata), *fld that field; 0 if not there (yet) */
static int walk(const char *spec, void **obj, void **fld, void **sd)
{
    char a[96], c[128], p[160];
    if (sscanf(spec, "%95[^:]:%127[^:]:%159s", a, c, p) != 3) return 0;
    void *im = mn.img_loaded(a);
    if (!im || !mn.root()) return 0;
    char ns[128] = "", *dot = strrchr(c, '.'), *cn = c;
    if (dot) { *dot = 0; snprintf(ns, sizeof ns, "%s", c); cn = dot + 1; }
    void *k = mn.from_name(im, ns, cn);
    if (!k) return 0;
    char *save = NULL, *tok = strtok_r(p, ".", &save);
    void *f = tok ? mn.field(k, tok) : NULL;
    if (!f) return 0;
    void *vt = mn.vtable(mn.root(), k), *data = vt ? mn.sdata(vt) : NULL;
    if (!data) return 0;
    void *o = NULL;                     /* NULL: f is static */
    for (tok = strtok_r(NULL, ".", &save); tok; tok = strtok_r(NULL, ".", &save)) {
        void *next = o ? *(void **)((char *)o + mn.offset(f)) : *(void **)((char *)data + mn.offset(f));
        if (!next) return 0;
        void *nf = mn.field(mn.obj_class(next), tok);
        if (!nf) return 0;
        o = next; f = nf;
    }
    *obj = o; *fld = f; *sd = data;
    return 1;
}
static void *field_addr(void *o, void *f, void *sd) { return o ? (char *)o + mn.offset(f) : (char *)sd + mn.offset(f); }
static int write_false(const char *spec)
{
    void *o, *f, *sd;
    if (!walk(spec, &o, &f, &sd)) return 0;
    *(volatile unsigned char *)field_addr(o, f, sd) = 0;
    return 1;
}
static int read_bool(const char *spec, int *v)
{
    void *o, *f, *sd;
    if (!walk(spec, &o, &f, &sd)) return 0;
    *v = *(volatile unsigned char *)field_addr(o, f, sd) != 0;
    return 1;
}
/* <assembly>:<class>:<path>:<method>: the method on the path's object */
static int call_on(const char *spec, const char *arg)
{
    char s[TXT], *m = NULL;
    snprintf(s, sizeof s, "%s", spec);
    m = strrchr(s, ':');
    if (!m) return 0;
    *m++ = 0;
    void *o, *f, *sd;
    if (!walk(s, &o, &f, &sd)) { fprintf(stderr, "[cheats] %s: not there (yet)\n", s); return 0; }
    void *target = *(void **)field_addr(o, f, sd);
    if (!target) { fprintf(stderr, "[cheats] %s: null\n", s); return 0; }
    void *meth = mn.method(mn.obj_class(target), m, arg ? 1 : 0);
    if (!meth) { fprintf(stderr, "[cheats] %s: no method %s\n", s, m); return 0; }
    void *args[1] = { arg ? mn.str_new(mn.root(), arg) : NULL }, *exc = NULL;
    mn.invoke(meth, target, arg ? args : NULL, &exc);
    if (exc) { fprintf(stderr, "[cheats] %s(%s): the game threw an exception\n", m, arg ? arg : ""); return 0; }
    return 1;
}
static void run_commands(const char *cmds)
{
    char b[TXT];
    snprintf(b, sizeof b, "%s", cmds);
    char *save = NULL;
    for (char *c = strtok_r(b, ";", &save); c; c = strtok_r(NULL, ";", &save)) {
        c = trim(c);
        if (!*c) continue;
        int ok = call_on(call_spec, c);
        fprintf(stderr, "[cheats] %s: %s\n", c, ok ? "done" : "failed");
    }
}

static void read_items(int e)          /* the submenu's list, from the game's List<T> */
{
    struct entry *en = &ents[e];
    int n = 0;
    void *o, *f, *sd;
    if (walk(en->path, &o, &f, &sd)) {
        void *list = *(void **)field_addr(o, f, sd);
        void *lk = list ? mn.obj_class(list) : NULL;
        void *fi = lk ? mn.field(lk, "_items") : NULL, *fs = lk ? mn.field(lk, "_size") : NULL;
        void *arr = fi ? *(void **)((char *)list + mn.offset(fi)) : NULL;
        int size = fs ? *(int *)((char *)list + mn.offset(fs)) : 0;
        for (int i = 0; arr && i < size && n < MAX_ITEMS; i++) {
            void *it = *(void **)mn.addr(arr, sizeof(void *), (uintptr_t)i);
            if (!it) continue;
            void *k = mn.obj_class(it);
            if (en->filt[0]) {
                void *bf = mn.field(k, en->filt);
                if (bf && !*((unsigned char *)it + mn.offset(bf))) continue;
            }
            void *idf = mn.field(k, en->idf), *cf = en->capf[0] ? mn.field(k, en->capf) : NULL;
            void *ids = idf ? *(void **)((char *)it + mn.offset(idf)) : NULL;
            void *caps = cf ? *(void **)((char *)it + mn.offset(cf)) : NULL;
            if (!ids) continue;
            char *s1 = mn.to_utf8(ids), *s2 = caps ? mn.to_utf8(caps) : NULL;
            snprintf(items_id[n], 64, "%s", s1 ? s1 : "");
            snprintf(items_cap[n], 64, "%s", s2 && *s2 ? s2 : (s1 ? s1 : ""));
            if (mn.mfree) { if (s1) mn.mfree(s1); if (s2) mn.mfree(s2); }
            if (items_id[n][0]) n++;
        }
    }
    pthread_mutex_lock(&mu);
    nitems = n;
    M.dirty = 1;
    pthread_mutex_unlock(&mu);
    fprintf(stderr, "[cheats] %s: %d items\n", en->label, n);
}

/* UA_CHEATS_DEBUG=<path>[;<path>...]: every 2 s, the Selectables at those paths (a test aid: a menu row's navigation) */
static void debug_selectables(void)
{
    static int n;
    const char *e = getenv("UA_CHEATS_DEBUG");
    if (!e || ++n % 120) return;
    void *(*unbox)(void *) = so_dlsym(mono_runtime_lib(), "mono_object_unbox");
    char b[600];
    snprintf(b, sizeof b, "%s", e);
    char *save = NULL;
    for (char *spec = strtok_r(b, ";", &save); spec; spec = strtok_r(NULL, ";", &save)) {
        void *o, *f, *sd;
        if (!walk(spec, &o, &f, &sd)) { fprintf(stderr, "[cheats] debug %s: not there\n", spec); continue; }
        void *sel = *(void **)field_addr(o, f, sd);
        if (!sel) { fprintf(stderr, "[cheats] debug %s: null\n", spec); continue; }
        void *k = mn.obj_class(sel);
        void *fn = mn.field(k, "m_Navigation"), *fi = mn.field(k, "m_Interactable"), *fg = mn.field(k, "m_GroupsAllowInteraction");
        int mode = fn ? *(int *)((char *)sel + mn.offset(fn)) : -1;
        void **nav = fn ? (void **)((char *)sel + mn.offset(fn) + 8) : NULL;     /* mode (int, padded), up, down, left, right */
        void *(*parent)(void *) = so_dlsym(mono_runtime_lib(), "mono_class_get_parent");
        void *find(void *kk, const char *name) { for (; kk; kk = parent ? parent(kk) : NULL) { void *mm = mn.method(kk, name, 0); if (mm) return mm; } return NULL; }
        int get(void *obj, const char *name) {
            void *mm = find(mn.obj_class(obj), name), *ex = NULL;
            if (!mm || !unbox) return -1;
            void *r = mn.invoke(mm, obj, NULL, &ex);
            return r && !ex ? *(unsigned char *)unbox(r) : -2;
        }
        int act = get(sel, "get_isActiveAndEnabled"), en = get(sel, "get_enabled"), inh = -1;
        void *mg = find(k, "get_gameObject"), *ex2 = NULL, *go = mg ? mn.invoke(mg, sel, NULL, &ex2) : NULL;
        if (go && !ex2) inh = get(go, "get_activeInHierarchy");
        char nm[160] = "?";
        if (go && !ex2) {
            void *mn2 = find(mn.obj_class(go), "get_name"), *e3 = NULL, *str = mn2 ? mn.invoke(mn2, go, NULL, &e3) : NULL;
            char *u = str && !e3 ? mn.to_utf8(str) : NULL;
            void *mt = find(k, "get_transform"), *e4 = NULL, *tr = mt ? mn.invoke(mt, sel, NULL, &e4) : NULL;
            void *mp = tr ? find(mn.obj_class(tr), "get_parent") : NULL, *e5 = NULL, *pt = mp ? mn.invoke(mp, tr, NULL, &e5) : NULL;
            void *mpn = pt ? find(mn.obj_class(pt), "get_name") : NULL, *e6 = NULL, *ps = mpn ? mn.invoke(mpn, pt, NULL, &e6) : NULL;
            char *pu = ps && !e6 ? mn.to_utf8(ps) : NULL;
            snprintf(nm, sizeof nm, "GameObject %p \"%s\" (parent \"%s\")", go, u ? u : "?", pu ? pu : "?");
        }
        fprintf(stderr, "[cheats] debug   enabled %d activeInHierarchy %d %s\n", en, inh, nm);
        if (go && !ex2) {                  /* its GameObject's components, by class */
            void *(*cname)(void *) = so_dlsym(mono_runtime_lib(), "mono_class_get_name");
            void *(*cns)(void *) = so_dlsym(mono_runtime_lib(), "mono_class_get_namespace");
            void *mc = NULL;
            for (void *kk = mn.obj_class(go); kk && !mc; kk = parent ? parent(kk) : NULL) {
                void *it = NULL; (void)it;
                mc = mn.method(kk, "GetComponents", 1);
            }
            /* GetComponents(Type) needs a Type: use the generic-free GetComponentsInChildren? simpler: the Component class */
            void *im = mn.img_loaded("UnityEngine.CoreModule"); if (!im) im = mn.img_loaded("UnityEngine");
            void *ck = im ? mn.from_name(im, "UnityEngine", "Component") : NULL;
            void *(*type_get)(void *) = so_dlsym(mono_runtime_lib(), "mono_class_get_type");
            void *(*type_obj)(void *, void *) = so_dlsym(mono_runtime_lib(), "mono_type_get_object");
            if (mc && ck && type_get && type_obj) {
                void *tobj = type_obj(mn.root(), type_get(ck)), *e7 = NULL, *args[1] = { tobj };
                void *arr = mn.invoke(mc, go, args, &e7);
                if (arr && !e7) {
                    char line[600]; int l = 0; uintptr_t n2 = mn.alen(arr);
                    for (uintptr_t i = 0; i < n2 && l < 560; i++) {
                        void *c = *(void **)mn.addr(arr, sizeof(void *), i);
                        void *kc = c ? mn.obj_class(c) : NULL;
                        l += snprintf(line + l, sizeof line - l, " %s.%s", kc && cns ? (char *)cns(kc) : "", kc && cname ? (char *)cname(kc) : "null");
                    }
                    fprintf(stderr, "[cheats] debug   components:%s\n", l ? line : " (none)");
                } else fprintf(stderr, "[cheats] debug   components: the call threw\n");
            } else fprintf(stderr, "[cheats] debug   components: no GetComponents(Type) (%p %p)\n", mc, ck);
        }
        /* the persistent calls of its UnityEvents: EventsButton's m_onSelected / m_OnClick, MenuButton's OnSelectAction */
        if (go && !ex2) {
            void *(*cname)(void *) = so_dlsym(mono_runtime_lib(), "mono_class_get_name");
            void dump_event(void *owner, const char *fname, const char *label) {
                void *fe = mn.field(mn.obj_class(owner), fname); if (!fe) return;
                void *ev = *(void **)((char *)owner + mn.offset(fe)); if (!ev) { fprintf(stderr, "[cheats] debug   %s: null\n", label); return; }
                void *fpc = NULL; for (void *kk = mn.obj_class(ev); kk && !fpc; kk = parent ? parent(kk) : NULL) fpc = mn.field(kk, "m_PersistentCalls");
                void *pcg = fpc ? *(void **)((char *)ev + mn.offset(fpc)) : NULL;
                void *fcalls = pcg ? mn.field(mn.obj_class(pcg), "m_Calls") : NULL;
                void *lst = fcalls ? *(void **)((char *)pcg + mn.offset(fcalls)) : NULL;
                void *lk2 = lst ? mn.obj_class(lst) : NULL, *fi2 = lk2 ? mn.field(lk2, "_items") : NULL, *fs2 = lk2 ? mn.field(lk2, "_size") : NULL;
                int cnt = fs2 ? *(int *)((char *)lst + mn.offset(fs2)) : -1;
                void *ar = fi2 ? *(void **)((char *)lst + mn.offset(fi2)) : NULL;
                char line[500]; int l = snprintf(line, sizeof line, "%s: %d persistent", label, cnt);
                for (int i = 0; ar && i < cnt && l < 460; i++) {
                    void *pc = *(void **)mn.addr(ar, sizeof(void *), (uintptr_t)i); if (!pc) continue;
                    void *pk = mn.obj_class(pc), *ft = mn.field(pk, "m_Target"), *fm = mn.field(pk, "m_MethodName");
                    void *tg = ft ? *(void **)((char *)pc + mn.offset(ft)) : NULL, *ms = fm ? *(void **)((char *)pc + mn.offset(fm)) : NULL;
                    char *mu = ms ? mn.to_utf8(ms) : NULL;
                    l += snprintf(line + l, sizeof line - l, " [%s %p.%s]", tg && cname ? (char *)cname(mn.obj_class(tg)) : "null", tg, mu ? mu : "?");
                }
                fprintf(stderr, "[cheats] debug   %s\n", line);
            }
            dump_event(sel, "m_onSelected", "EventsButton.onSelected");
            dump_event(sel, "m_OnClick", "EventsButton.onClick");
            void *mgc = find(mn.obj_class(go), "GetComponent"), *e8 = NULL; (void)mgc; (void)e8;
        }
        fprintf(stderr, "[cheats] debug %s: %p mode %d up %p down %p interactable %d groups %d activeAndEnabled %d\n", spec, sel, mode,
                nav ? nav[0] : NULL, nav ? nav[1] : NULL, fi ? *((unsigned char *)sel + mn.offset(fi)) : -1,
                fg ? *((unsigned char *)sel + mn.offset(fg)) : -1, act);
    }
}

/* UA_CHEATS_DEBUG_SEL=1: the event system's selected GameObject, logged whenever it changes (with its parent's name) */
static void debug_selected(void)
{
    static void *es_class, *f_list, *f_cur, *last;
    static uint32_t off_list;
    void *h = mono_runtime_lib();
    void *(*unbox)(void *) = so_dlsym(h, "mono_object_unbox");
    (void)unbox;
    if (!es_class) {
        void *im = mn.img_loaded("UnityEngine.UI");
        es_class = im ? mn.from_name(im, "UnityEngine.EventSystems", "EventSystem") : NULL;
        if (!es_class) return;
        f_list = mn.field(es_class, "m_EventSystems"); f_cur = mn.field(es_class, "m_CurrentSelected");
        if (!f_list || !f_cur) { es_class = NULL; return; }
        off_list = mn.offset(f_list);
    }
    void *vt = mn.vtable(mn.root(), es_class), *sd = vt ? mn.sdata(vt) : NULL;
    void *list = sd ? *(void **)((char *)sd + off_list) : NULL;
    if (!list) return;
    void *lk = mn.obj_class(list), *fi = mn.field(lk, "_items"), *fs = mn.field(lk, "_size");
    if (!fi || !fs || *(int *)((char *)list + mn.offset(fs)) < 1) return;
    void *arr = *(void **)((char *)list + mn.offset(fi));
    void *es = arr ? *(void **)mn.addr(arr, sizeof(void *), 0) : NULL;
    void *go = es ? *(void **)((char *)es + mn.offset(f_cur)) : NULL;
    if (go == last) return;
    last = go;
    char name[200] = "(none)";
    if (go) {
        void *(*parent)(void *) = so_dlsym(h, "mono_class_get_parent");
        void *k = mn.obj_class(go), *m = NULL;
        for (void *kk = k; kk && !m; kk = parent ? parent(kk) : NULL) m = mn.method(kk, "get_name", 0);
        void *exc = NULL, *str = m ? mn.invoke(m, go, NULL, &exc) : NULL;
        char *u = str && !exc ? mn.to_utf8(str) : NULL;
        snprintf(name, sizeof name, "%p %s", go, u ? u : "?");
    }
    fprintf(stderr, "[cheats] debug selected: %s\n", name);
}

void cheat_frame(void)
{
    static int tries, wait_go;
    static char go_cmd[TXT];
    static double go_t;
    if (!enabled) return;
    if (!mono_ok) { if (++tries % 60) return; if (!resolve_mono()) return; }
    if (mono_ok < 0) return;
    if (getenv("UA_CHEATS_DEBUG")) debug_selectables();
    if (getenv("UA_CHEATS_DEBUG_SEL")) debug_selected();
    if (getenv("UA_CHEATS_DEBUG_FORCE") && !access("force.req", F_OK)) {   /* a test aid: select that button directly */
        unlink("force.req");
        void *o, *f, *sd;
        const char *spec = getenv("UA_CHEATS_DEBUG_FORCE");
        void *im = mn.img_loaded("UnityEngine.UI");
        void *esk = im ? mn.from_name(im, "UnityEngine.EventSystems", "EventSystem") : NULL;
        void *fl = esk ? mn.field(esk, "m_EventSystems") : NULL;
        void *vt = esk ? mn.vtable(mn.root(), esk) : NULL, *sdat = vt ? mn.sdata(vt) : NULL;
        void *list = fl && sdat ? *(void **)((char *)sdat + mn.offset(fl)) : NULL;
        void *lk = list ? mn.obj_class(list) : NULL, *fi = lk ? mn.field(lk, "_items") : NULL;
        void *arr = fi ? *(void **)((char *)list + mn.offset(fi)) : NULL;
        void *es = arr ? *(void **)mn.addr(arr, sizeof(void *), 0) : NULL;
        if (es && walk(spec, &o, &f, &sd)) {
            void *sel = *(void **)field_addr(o, f, sd);
            void *(*parent)(void *) = so_dlsym(mono_runtime_lib(), "mono_class_get_parent");
            void *mg = NULL, *ms = NULL;
            for (void *kk = mn.obj_class(sel); kk && !mg; kk = parent ? parent(kk) : NULL) mg = mn.method(kk, "get_gameObject", 0);
            ms = mn.method(esk, "SetSelectedGameObject", 1);
            void *ex = NULL, *go = mg ? mn.invoke(mg, sel, NULL, &ex) : NULL, *args[1] = { go };
            if (go && ms) { ex = NULL; mn.invoke(ms, es, args, &ex); }
            fprintf(stderr, "[cheats] debug force: selected %p directly (%s)\n", go, ex ? "threw" : "done");
        } else fprintf(stderr, "[cheats] debug force: not there\n");
    }
    int v = 0, h = *open_spec && read_bool(open_spec, &v) && v;
    if (h != g_hint) fprintf(stderr, "[cheats] the game's menu is %s\n", h ? "up: SELECT opens the cheats" : "closed");
    g_hint = h;
    int up = 0, mu_up = *menu_spec && read_bool(menu_spec, &up) && up;
    if (*request_spec && read_bool(request_spec, &v) && v) {   /* the game's own Cheats entry */
        write_false(request_spec);
        if (!M.open) { M.open = 1; M.sub = -1; M.dirty = 1; fprintf(stderr, "[cheats] opened (the game's menu entry)\n"); }
    }
    if (M.open) {                      /* the states shown */
        for (int i = 0; i < nents; i++)
            if (ents[i].kind == E_TOGGLE) {
                int s = 0, st = read_bool(ents[i].path, &s) ? s : -1;
                if (st != ents[i].state) { ents[i].state = st; M.dirty = 1; }
            }
        if (M.sub >= 0 && nitems < 0) read_items(M.sub);
    }
    /* a "go" command waits for the game's menu to close (closed by its close call, then a few frames) */
    if (wait_go) {
        if (!mu_up && now_s() >= go_t) { wait_go = 0; run_commands(go_cmd); }
        else if (now_s() > go_t + 5) { wait_go = 0; fprintf(stderr, "[cheats] the game's menu did not close: %s not run\n", go_cmd); }
        return;
    }
    char cmd[TXT];
    int go = 0, have = 0;
    pthread_mutex_lock(&mu);
    if (qh != qt) { snprintf(cmd, sizeof cmd, "%s", q[qh].cmd); go = q[qh].go; qh = (qh + 1) % QN; have = 1; }
    pthread_mutex_unlock(&mu);
    if (!have) return;
    if (go && *close_spec) {
        call_on(close_spec, NULL);
        snprintf(go_cmd, sizeof go_cmd, "%s", cmd);
        wait_go = 1; go_t = now_s() + 0.4;
        fprintf(stderr, "[cheats] closing the game's menu for: %s\n", cmd);
        return;
    }
    run_commands(cmd);
}

/* ---- drawing (render thread) -------------------------------------------------------------------------- */
#define GL_TEXTURE_2D 0x0DE1
#define GL_UNSIGNED_BYTE 0x1401
#define GL_RGBA 0x1908
#define GL_RGBA8 0x8058
#define GL_SRGB8_ALPHA8 0x8C43
#define GL_NEAREST 0x2600
#define GL_TEXTURE_MIN_FILTER 0x2801
#define GL_TEXTURE_MAG_FILTER 0x2800
#define GL_TEXTURE_BINDING_2D 0x8069
#define GL_UNPACK_ALIGNMENT 0x0CF5
#define GL_UNPACK_ROW_LENGTH 0x0CF2
#define GL_UNPACK_SKIP_ROWS 0x0CF3
#define GL_UNPACK_SKIP_PIXELS 0x0CF4
#define GL_PIXEL_UNPACK_BUFFER 0x88EC
#define GL_PIXEL_UNPACK_BUFFER_BINDING 0x88EF
#define GL_SCISSOR_TEST 0x0C11
#define GL_COLOR_WRITEMASK 0x0C23
#define GL_COLOR_BUFFER_BIT 0x4000
#define GL_READ_FRAMEBUFFER 0x8CA8
#define GL_DRAW_FRAMEBUFFER 0x8CA9
#define GL_READ_FRAMEBUFFER_BINDING 0x8CAA
#define GL_DRAW_FRAMEBUFFER_BINDING 0x8CA6
#define GL_COLOR_ATTACHMENT0 0x8CE0
#define GL_FRAMEBUFFER_COMPLETE 0x8CD5
#define GL_FRAMEBUFFER_ATTACHMENT_COLOR_ENCODING 0x8210
#define GL_SRGB 0x8C40
#define GL_BACK 0x0405
#define GL_SAMPLE_BUFFERS 0x80A8
#define GL_RASTERIZER_DISCARD 0x8C89
#define GL_VERSION 0x1F02
static struct {
    void (*GetIntegerv)(unsigned, int *);
    void (*GetBooleanv)(unsigned, unsigned char *);
    unsigned char (*IsEnabled)(unsigned);
    void (*Enable)(unsigned), (*Disable)(unsigned);
    void (*ColorMask)(unsigned char, unsigned char, unsigned char, unsigned char);
    void (*BindFramebuffer)(unsigned, unsigned);
    const unsigned char *(*GetString)(unsigned);
    void (*GenTextures)(int, unsigned *);
    void (*BindTexture)(unsigned, unsigned);
    void (*TexImage2D)(unsigned, int, int, int, int, int, unsigned, unsigned, const void *);
    void (*TexSubImage2D)(unsigned, int, int, int, int, int, unsigned, unsigned, const void *);
    void (*TexParameteri)(unsigned, unsigned, int);
    void (*PixelStorei)(unsigned, int);
    void (*BindBuffer)(unsigned, unsigned);
    void (*GenFramebuffers)(int, unsigned *);
    void (*FramebufferTexture2D)(unsigned, unsigned, unsigned, unsigned, int);
    unsigned (*CheckFramebufferStatus)(unsigned);
    void (*BlitFramebuffer)(int, int, int, int, int, int, int, int, unsigned, unsigned);
    void (*GetFramebufferAttachmentParameteriv)(unsigned, unsigned, unsigned, int *);
} gl;
static int dstate;                     /* 0 not set up, 1 ok, -1 cannot draw */
static unsigned tex, fbo;
static int img_w, img_h, hint_w, hint_h;
static unsigned char *img;             /* RGBA, GL row order (bottom first); the panel, then the hint below it */
static int drawn_gen = -1, drawn_hint = -1;

static const unsigned char C_BG[3] = { 0x12, 0x10, 0x14 }, C_EDGE[3] = { 0x8a, 0x6a, 0x3a }, C_TITLE[3] = { 0xe8, 0xc0, 0x70 },
    C_TEXT[3] = { 0xea, 0xe6, 0xe0 }, C_DIM[3] = { 0x8c, 0x88, 0x84 }, C_SELBG[3] = { 0x6a, 0x14, 0x14 },
    C_ON[3] = { 0x7c, 0xe0, 0x6a }, C_OFF[3] = { 0xa0, 0x9c, 0x98 };

static int iw, ih;                     /* the image being drawn into (w x h, rows from the top) */
static unsigned char *ib;
static void pxl(int x, int y, const unsigned char c[3])
{
    if (x < 0 || y < 0 || x >= iw || y >= ih) return;
    unsigned char *p = ib + ((size_t)(ih - 1 - y) * iw + x) * 4;
    p[0] = c[0]; p[1] = c[1]; p[2] = c[2]; p[3] = 255;
}
static void box(int x, int y, int w, int h, const unsigned char c[3])
{
    for (int j = 0; j < h; j++) for (int i = 0; i < w; i++) pxl(x + i, y + j, c);
}
static void text(int x, int y, const char *s, const unsigned char c[3], int sc, int maxch)
{
    for (int i = 0; s[i] && i < maxch; i++) {
        unsigned char ch = (unsigned char)s[i];
        int gi = ch >= 32 && ch <= 126 ? ch - 32 : '?' - 32;
        for (int r = 0; r < OSK_FONT_H; r++) {
            unsigned bits = osk_font[gi][r];
            for (int b = 0; b < OSK_FONT_W; b++)
                if (bits & (0x80 >> b))
                    for (int dy = 0; dy < sc; dy++)
                        for (int dx = 0; dx < sc; dx++) pxl(x + (i * OSK_FONT_W + b) * sc + dx, y + r * sc + dy, c);
        }
    }
}

static void render_panel(void)
{
    int cw = OSK_FONT_W * scale, rh = (OSK_FONT_H + 3) * scale, pad = 4 * scale;
    iw = img_w; ih = img_h; ib = img;
    box(0, 0, iw, ih, C_EDGE);
    box(scale, scale, iw - 2 * scale, ih - 2 * scale, C_BG);
    int sub = M.sub;
    char t[96];
    if (sub >= 0) snprintf(t, sizeof t, "%s - %s", title, ents[sub].label); else snprintf(t, sizeof t, "%s", title);
    int maxch = (iw - 2 * pad) / cw;
    text(pad, pad, t, C_TITLE, scale, maxch);
    box(pad, pad + rh, iw - 2 * pad, scale > 1 ? scale / 2 : 1, C_EDGE);
    int y0 = pad + rh + scale * 2;
    int n = sub >= 0 ? nitems : nents, sel = sub >= 0 ? M.sub_sel : M.sel, top = sub >= 0 ? M.sub_top : M.top;
    if (sub >= 0 && nitems < 0) text(pad, y0, "Reading...", C_DIM, scale, maxch);
    else if (n == 0) text(pad, y0, "Nothing here (yet).", C_DIM, scale, maxch);
    for (int r = 0; r < ROWS && top + r < n; r++) {
        int i = top + r, y = y0 + r * rh;
        if (i == sel) box(pad - scale, y - scale, iw - 2 * pad + 2 * scale, rh, C_SELBG);
        const char *label = sub >= 0 ? items_cap[i] : ents[i].label;
        int room = maxch;
        if (sub < 0 && ents[i].kind == E_TOGGLE) {
            const char *st = ents[i].state > 0 ? "ON" : ents[i].state == 0 ? "OFF" : "";
            room = maxch - 4;
            text(iw - pad - (int)strlen(st) * cw, y, st, ents[i].state > 0 ? C_ON : C_OFF, scale, 3);
        } else if (sub < 0 && ents[i].kind == E_LIST) {
            room = maxch - 2;
            text(iw - pad - cw, y, ">", C_DIM, scale, 1);
        }
        text(pad, y, label, C_TEXT, scale, room);
    }
    if (n > ROWS) {                    /* where in the list */
        char s[24];
        snprintf(s, sizeof s, "%d/%d", sel + 1, n);
        text(iw - pad - (int)strlen(s) * cw, pad, s, C_DIM, scale, 10);
    }
    const char *help = sub >= 0 ? "A: go   B: back   L1/R1: page" : "A: choose   B: close";
    text(pad, ih - pad - OSK_FONT_H * scale, help, C_DIM, scale, maxch);
}
static void render_hint(void)
{
    iw = hint_w; ih = hint_h; ib = img + (size_t)img_w * img_h * 4;
    box(0, 0, iw, ih, C_BG);
    char t[64];
    snprintf(t, sizeof t, "SELECT: %s", title);
    text(scale * 2, scale * 2, t, C_TITLE, scale, 40);
}

static int setup(void)
{
    void *h = dlopen("libGLESv2.so.2", RTLD_NOW | RTLD_GLOBAL);
    if (!h) h = dlopen("libGLESv2.so", RTLD_NOW | RTLD_GLOBAL);
#define G(n) (*(void **)&gl.n = h ? dlsym(h, "gl" #n) : NULL, gl.n != NULL)
    int ok = G(GetIntegerv) & G(GetBooleanv) & G(IsEnabled) & G(Enable) & G(Disable) & G(ColorMask) &
             G(BindFramebuffer) & G(GetString) & G(GenTextures) & G(BindTexture) & G(TexImage2D) & G(TexSubImage2D) &
             G(TexParameteri) & G(PixelStorei) & G(BindBuffer) & G(GenFramebuffers) & G(FramebufferTexture2D) &
             G(CheckFramebufferStatus) & G(BlitFramebuffer) & G(GetFramebufferAttachmentParameteriv);
#undef G
    if (!ok) { fprintf(stderr, "[cheats] no GLES 3 functions: no menu\n"); return -1; }
    const char *v = (const char *)gl.GetString(GL_VERSION);
    if (!v || strstr(v, "OpenGL ES 2")) { fprintf(stderr, "[cheats] a GLES 2 context: no menu\n"); return -1; }
    int samples = 0, enc = 0, prev_tex = 0, rfb = 0;
    gl.GetIntegerv(GL_SAMPLE_BUFFERS, &samples);
    if (samples) { fprintf(stderr, "[cheats] a multisampled window: no menu\n"); return -1; }
    gl.GetFramebufferAttachmentParameteriv(GL_DRAW_FRAMEBUFFER, GL_BACK, GL_FRAMEBUFFER_ATTACHMENT_COLOR_ENCODING, &enc);
    int cw = OSK_FONT_W * scale, rh = (OSK_FONT_H + 3) * scale, pad = 4 * scale;
    img_w = 46 * cw + 2 * pad;
    if (img_w > win_w - 4 * scale) img_w = win_w - 4 * scale;
    img_h = pad + rh + scale * 2 + ROWS * rh + scale * 2 + OSK_FONT_H * scale + pad;
    hint_w = (8 + (int)strlen(title)) * cw + 4 * scale;
    hint_h = OSK_FONT_H * scale + 4 * scale;
    img = calloc((size_t)img_w * img_h + (size_t)hint_w * hint_h, 4);
    if (!img) return -1;
    gl.GetIntegerv(GL_TEXTURE_BINDING_2D, &prev_tex);
    gl.GetIntegerv(GL_READ_FRAMEBUFFER_BINDING, &rfb);
    gl.GenTextures(1, &tex);
    gl.BindTexture(GL_TEXTURE_2D, tex);
    /* one texture: the panel (img_w x img_h) with the hint in the rows above it */
    gl.TexImage2D(GL_TEXTURE_2D, 0, enc == GL_SRGB ? GL_SRGB8_ALPHA8 : GL_RGBA8, img_w > hint_w ? img_w : hint_w, img_h + hint_h, 0, GL_RGBA, GL_UNSIGNED_BYTE, NULL);
    gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
    gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
    gl.BindTexture(GL_TEXTURE_2D, (unsigned)prev_tex);
    gl.GenFramebuffers(1, &fbo);
    gl.BindFramebuffer(GL_READ_FRAMEBUFFER, fbo);
    gl.FramebufferTexture2D(GL_READ_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, tex, 0);
    int complete = gl.CheckFramebufferStatus(GL_READ_FRAMEBUFFER) == GL_FRAMEBUFFER_COMPLETE;
    gl.BindFramebuffer(GL_READ_FRAMEBUFFER, (unsigned)rfb);
    if (!complete) { fprintf(stderr, "[cheats] its framebuffer is not complete: no menu\n"); return -1; }
    fprintf(stderr, "[cheats] menu %dx%d at scale %d\n", img_w, img_h, scale);
    return 1;
}

static void upload(int y, int w, int h, const unsigned char *data)
{
    int prev_tex = 0, pbo = 0, align = 4, rowlen = 0, skiprows = 0, skippix = 0;
    gl.GetIntegerv(GL_TEXTURE_BINDING_2D, &prev_tex);
    gl.GetIntegerv(GL_PIXEL_UNPACK_BUFFER_BINDING, &pbo);
    gl.GetIntegerv(GL_UNPACK_ALIGNMENT, &align);
    gl.GetIntegerv(GL_UNPACK_ROW_LENGTH, &rowlen);
    gl.GetIntegerv(GL_UNPACK_SKIP_ROWS, &skiprows);
    gl.GetIntegerv(GL_UNPACK_SKIP_PIXELS, &skippix);
    if (pbo) gl.BindBuffer(GL_PIXEL_UNPACK_BUFFER, 0);
    if (align != 4) gl.PixelStorei(GL_UNPACK_ALIGNMENT, 4);
    if (rowlen) gl.PixelStorei(GL_UNPACK_ROW_LENGTH, 0);
    if (skiprows) gl.PixelStorei(GL_UNPACK_SKIP_ROWS, 0);
    if (skippix) gl.PixelStorei(GL_UNPACK_SKIP_PIXELS, 0);
    gl.BindTexture(GL_TEXTURE_2D, tex);
    gl.TexSubImage2D(GL_TEXTURE_2D, 0, 0, y, w, h, GL_RGBA, GL_UNSIGNED_BYTE, data);
    gl.BindTexture(GL_TEXTURE_2D, (unsigned)prev_tex);
    if (skippix) gl.PixelStorei(GL_UNPACK_SKIP_PIXELS, skippix);
    if (skiprows) gl.PixelStorei(GL_UNPACK_SKIP_ROWS, skiprows);
    if (rowlen) gl.PixelStorei(GL_UNPACK_ROW_LENGTH, rowlen);
    if (align != 4) gl.PixelStorei(GL_UNPACK_ALIGNMENT, align);
    if (pbo) gl.BindBuffer(GL_PIXEL_UNPACK_BUFFER, (unsigned)pbo);
}

void cheat_draw(void)
{
    if (!enabled || dstate < 0) return;
    int open = M.open, hint = g_hint && !open;
    if (!open && !hint) return;
    if (!dstate) { dstate = setup(); if (dstate < 0) return; }
    pthread_mutex_lock(&mu);
    int dirty = M.dirty;
    M.dirty = 0;
    if (dirty) M.gen++;
    int gen = M.gen;
    if (open && gen != drawn_gen) render_panel();
    pthread_mutex_unlock(&mu);
    if (open && gen != drawn_gen) { upload(0, img_w, img_h, img); drawn_gen = gen; }
    if (hint && drawn_hint < 0) { render_hint(); upload(img_h, hint_w, hint_h, img + (size_t)img_w * img_h * 4); drawn_hint = 1; }
    int dfb = 0, rfb = 0;
    unsigned char mask[4];
    gl.GetIntegerv(GL_DRAW_FRAMEBUFFER_BINDING, &dfb);
    gl.GetIntegerv(GL_READ_FRAMEBUFFER_BINDING, &rfb);
    gl.GetBooleanv(GL_COLOR_WRITEMASK, mask);
    unsigned char sc = gl.IsEnabled(GL_SCISSOR_TEST), rd = gl.IsEnabled(GL_RASTERIZER_DISCARD);
    unsigned fb0 = glpresent_fb0();
    if (dfb != (int)fb0) gl.BindFramebuffer(GL_DRAW_FRAMEBUFFER, fb0);
    if (rd) gl.Disable(GL_RASTERIZER_DISCARD);
    if (sc) gl.Disable(GL_SCISSOR_TEST);
    gl.ColorMask(1, 1, 1, 1);
    gl.BindFramebuffer(GL_READ_FRAMEBUFFER, fbo);
    if (open) {
        int x0 = (win_w - img_w) / 2, y0 = (win_h - img_h) / 2;
        gl.BlitFramebuffer(0, 0, img_w, img_h, x0, y0, x0 + img_w, y0 + img_h, GL_COLOR_BUFFER_BIT, GL_NEAREST);
    } else {
        int m = scale * 2, x0 = m, y0 = win_h - hint_h - m;     /* top left */
        gl.BlitFramebuffer(0, img_h, hint_w, img_h + hint_h, x0, y0, x0 + hint_w, y0 + hint_h, GL_COLOR_BUFFER_BIT, GL_NEAREST);
    }
    gl.BindFramebuffer(GL_READ_FRAMEBUFFER, (unsigned)rfb);
    gl.ColorMask(mask[0], mask[1], mask[2], mask[3]);
    if (sc) gl.Enable(GL_SCISSOR_TEST);
    if (rd) gl.Enable(GL_RASTERIZER_DISCARD);
    if (dfb != (int)fb0) gl.BindFramebuffer(GL_DRAW_FRAMEBUFFER, (unsigned)dfb);
}
