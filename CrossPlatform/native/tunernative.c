/*
 * tunernative: the small native layer of the cross-platform mp3_tuner (Windows + macOS).
 *
 *   miniaudio  - read MP3/WAV/FLAC as float, list output devices, play sound
 *   LAME       - write MP3 (macOS can read MP3 but has no MP3 encoder)
 *
 * Rubber Band (pitch shifting) is compiled into the same library from its single-file source;
 * its own C API (rubberband_*) is exported as-is.
 *
 * Everything here is plain C with simple types, called from C# through P/Invoke.
 * Paths are UTF-8 on every platform.
 */

#define MINIAUDIO_IMPLEMENTATION
#define MA_NO_ENCODING
#define MA_NO_GENERATION
#define MA_NO_ENGINE
#define MA_NO_NODE_GRAPH
#define MA_NO_RESOURCE_MANAGER
#include "miniaudio/miniaudio.h"

#include <lame.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#define TN_API __declspec(dllexport)
#include <windows.h>
#else
#define TN_API __attribute__((visibility("default")))
#endif

/* ------------------------------------------------------------------ files (UTF-8 paths) */

#ifdef _WIN32
static wchar_t* tn_widen(const char* utf8)
{
    int n = MultiByteToWideChar(CP_UTF8, 0, utf8, -1, NULL, 0);
    wchar_t* w = (wchar_t*)malloc(sizeof(wchar_t) * (size_t)n);
    if (w) MultiByteToWideChar(CP_UTF8, 0, utf8, -1, w, n);
    return w;
}
#endif

static FILE* tn_fopen(const char* utf8, const char* mode)
{
#ifdef _WIN32
    wchar_t* p = tn_widen(utf8);
    wchar_t m[8];
    FILE* f = NULL;
    MultiByteToWideChar(CP_UTF8, 0, mode, -1, m, 8);
    if (p) { f = _wfopen(p, m); free(p); }
    return f;
#else
    return fopen(utf8, mode);
#endif
}

/* ------------------------------------------------------------------ decoding */

TN_API void* tn_decoder_open(const char* path, int* channels, int* sampleRate, long long* frames)
{
    ma_decoder_config cfg = ma_decoder_config_init(ma_format_f32, 0, 0);   /* keep the file's channels and rate */
    ma_decoder* d = (ma_decoder*)malloc(sizeof(ma_decoder));
    ma_result r;
    ma_uint64 length = 0;
    if (!d) return NULL;
#ifdef _WIN32
    {
        wchar_t* w = tn_widen(path);
        r = w ? ma_decoder_init_file_w(w, &cfg, d) : MA_OUT_OF_MEMORY;
        free(w);
    }
#else
    r = ma_decoder_init_file(path, &cfg, d);
#endif
    if (r != MA_SUCCESS) { free(d); return NULL; }
    if (ma_decoder_get_length_in_pcm_frames(d, &length) != MA_SUCCESS) length = 0;
    *channels = (int)d->outputChannels;
    *sampleRate = (int)d->outputSampleRate;
    *frames = (long long)length;
    return d;
}

/* Reads up to `frames` interleaved float frames. Returns frames read (0 = end). */
TN_API long long tn_decoder_read(void* d, float* out, long long frames)
{
    ma_uint64 got = 0;
    ma_result r = ma_decoder_read_pcm_frames((ma_decoder*)d, out, (ma_uint64)frames, &got);
    if (r != MA_SUCCESS && r != MA_AT_END) return 0;
    return (long long)got;
}

TN_API int tn_decoder_seek(void* d, long long frame)
{
    return ma_decoder_seek_to_pcm_frame((ma_decoder*)d, (ma_uint64)frame) == MA_SUCCESS ? 0 : -1;
}

TN_API void tn_decoder_close(void* d)
{
    if (!d) return;
    ma_decoder_uninit((ma_decoder*)d);
    free(d);
}

/* ------------------------------------------------------------------ MP3 encoding (LAME) */

typedef struct {
    lame_global_flags* lame;
    FILE* file;
    unsigned char* buf;
    int bufSize;
    int channels;
} tn_mp3;

TN_API const char* tn_lame_version(void) { return get_lame_version(); }

/* Constant bitrate (kbps). Writes a LAME "Info" header so players can trim the encoder delay. */
TN_API void* tn_mp3_open(const char* path, int sampleRate, int channels, int kbps)
{
    tn_mp3* e;
    if (channels < 1 || channels > 2) return NULL;
    e = (tn_mp3*)calloc(1, sizeof(tn_mp3));
    if (!e) return NULL;
    e->channels = channels;
    e->lame = lame_init();
    if (!e->lame) { free(e); return NULL; }
    lame_set_in_samplerate(e->lame, sampleRate);
    lame_set_out_samplerate(e->lame, sampleRate);
    lame_set_num_channels(e->lame, channels);
    lame_set_mode(e->lame, channels == 1 ? MONO : JOINT_STEREO);
    lame_set_VBR(e->lame, vbr_off);
    lame_set_brate(e->lame, kbps);
    lame_set_quality(e->lame, 2);                 /* high quality */
    lame_set_bWriteVbrTag(e->lame, 1);
    if (lame_init_params(e->lame) < 0) { lame_close(e->lame); free(e); return NULL; }
    e->file = tn_fopen(path, "wb");
    if (!e->file) { lame_close(e->lame); free(e); return NULL; }
    return e;
}

static int tn_mp3_grow(tn_mp3* e, int frames)
{
    int need = frames + frames / 4 + 7200;       /* LAME's documented worst case */
    if (need <= e->bufSize) return 0;
    free(e->buf);
    e->buf = (unsigned char*)malloc((size_t)need);
    e->bufSize = e->buf ? need : 0;
    return e->buf ? 0 : -1;
}

/* Interleaved floats, -1..1. Returns 0 on success. */
TN_API int tn_mp3_write(void* h, const float* pcm, int frames)
{
    tn_mp3* e = (tn_mp3*)h;
    int n;
    if (frames <= 0) return 0;
    if (tn_mp3_grow(e, frames) != 0) return -1;
    if (e->channels == 2)
        n = lame_encode_buffer_interleaved_ieee_float(e->lame, pcm, frames, e->buf, e->bufSize);
    else
        n = lame_encode_buffer_ieee_float(e->lame, pcm, pcm, frames, e->buf, e->bufSize);
    if (n < 0) return n;
    if (n > 0 && fwrite(e->buf, 1, (size_t)n, e->file) != (size_t)n) return -2;
    return 0;
}

/* Flushes, writes the Info header at the start, closes. Returns 0 on success. */
TN_API int tn_mp3_close(void* h)
{
    tn_mp3* e = (tn_mp3*)h;
    int result = 0, n;
    if (!e) return -1;
    if (tn_mp3_grow(e, 0) == 0) {
        n = lame_encode_flush(e->lame, e->buf, e->bufSize);
        if (n > 0 && fwrite(e->buf, 1, (size_t)n, e->file) != (size_t)n) result = -2;
        n = (int)lame_get_lametag_frame(e->lame, e->buf, (size_t)e->bufSize);
        if (n > 0 && fseek(e->file, 0, SEEK_SET) == 0 && fwrite(e->buf, 1, (size_t)n, e->file) != (size_t)n) result = -3;
    } else result = -1;
    if (fclose(e->file) != 0) result = -4;
    lame_close(e->lame);
    free(e->buf);
    free(e);
    return result;
}

/* ------------------------------------------------------------------ output devices */

static ma_context g_context;
static int g_contextReady = 0;
static ma_device_info* g_devices = NULL;
static ma_uint32 g_deviceCount = 0;

static int tn_context(void)
{
    if (!g_contextReady) {
        if (ma_context_init(NULL, 0, NULL, &g_context) != MA_SUCCESS) return -1;
        g_contextReady = 1;
    }
    return 0;
}

/* Refreshes the list of playback devices and returns how many there are (-1 = no audio system). */
TN_API int tn_device_count(void)
{
    ma_device_info* capture;
    ma_uint32 captureCount;
    if (tn_context() != 0) return -1;
    if (ma_context_get_devices(&g_context, &g_devices, &g_deviceCount, &capture, &captureCount) != MA_SUCCESS) {
        g_deviceCount = 0;
        return -1;
    }
    return (int)g_deviceCount;
}

/* Copies device `index`'s name (UTF-8) into buf. Returns 1 if it's the system default device. */
TN_API int tn_device_name(int index, char* buf, int bufLen)
{
    if (index < 0 || (ma_uint32)index >= g_deviceCount || bufLen <= 0) return -1;
    strncpy(buf, g_devices[index].name, (size_t)bufLen - 1);
    buf[bufLen - 1] = 0;
    return g_devices[index].isDefault ? 1 : 0;
}

/* ------------------------------------------------------------------ playback */

/* Called on the audio thread: fill `frames` interleaved float frames (write silence when done). */
typedef void (*tn_fill_fn)(float* out, unsigned int frames, void* user);

typedef struct {
    ma_device device;
    tn_fill_fn fill;
    void* user;
} tn_player;

static void tn_data_callback(ma_device* device, void* output, const void* input, ma_uint32 frames)
{
    tn_player* p = (tn_player*)device->pUserData;
    (void)input;
    p->fill((float*)output, frames, p->user);
}

/* deviceIndex -1 = the system default (follows the system when the default changes). */
TN_API void* tn_player_open(int deviceIndex, int sampleRate, int channels, tn_fill_fn fill, void* user)
{
    ma_device_config cfg;
    tn_player* p;
    if (tn_context() != 0) return NULL;
    p = (tn_player*)calloc(1, sizeof(tn_player));
    if (!p) return NULL;
    p->fill = fill;
    p->user = user;
    cfg = ma_device_config_init(ma_device_type_playback);
    cfg.playback.format = ma_format_f32;
    cfg.playback.channels = (ma_uint32)channels;
    cfg.sampleRate = (ma_uint32)sampleRate;
    cfg.dataCallback = tn_data_callback;
    cfg.pUserData = p;
    cfg.periodSizeInMilliseconds = 30;
    if (deviceIndex >= 0 && (ma_uint32)deviceIndex < g_deviceCount)
        cfg.playback.pDeviceID = &g_devices[deviceIndex].id;
    if (ma_device_init(&g_context, &cfg, &p->device) != MA_SUCCESS) { free(p); return NULL; }
    return p;
}

TN_API int tn_player_start(void* h) { return ma_device_start(&((tn_player*)h)->device) == MA_SUCCESS ? 0 : -1; }

/* Never call from inside the fill callback. */
TN_API void tn_player_close(void* h)
{
    tn_player* p = (tn_player*)h;
    if (!p) return;
    ma_device_uninit(&p->device);       /* stops and waits for the audio thread */
    free(p);
}
