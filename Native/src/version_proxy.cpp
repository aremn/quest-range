#include "version_proxy.hpp"
#include <string>

extern "C" {
FARPROC g_orig_GetFileVersionInfoA = nullptr;
FARPROC g_orig_GetFileVersionInfoByHandle = nullptr;
FARPROC g_orig_GetFileVersionInfoExA = nullptr;
FARPROC g_orig_GetFileVersionInfoExW = nullptr;
FARPROC g_orig_GetFileVersionInfoSizeA = nullptr;
FARPROC g_orig_GetFileVersionInfoSizeExA = nullptr;
FARPROC g_orig_GetFileVersionInfoSizeExW = nullptr;
FARPROC g_orig_GetFileVersionInfoSizeW = nullptr;
FARPROC g_orig_GetFileVersionInfoW = nullptr;
FARPROC g_orig_VerFindFileA = nullptr;
FARPROC g_orig_VerFindFileW = nullptr;
FARPROC g_orig_VerInstallFileA = nullptr;
FARPROC g_orig_VerInstallFileW = nullptr;
FARPROC g_orig_VerLanguageNameA = nullptr;
FARPROC g_orig_VerLanguageNameW = nullptr;
FARPROC g_orig_VerQueryValueA = nullptr;
FARPROC g_orig_VerQueryValueW = nullptr;
}

namespace {
HMODULE g_realVersion = nullptr;
}

namespace qr {

bool InitVersionProxy() {
    if (g_realVersion) return true;
    wchar_t sysDir[MAX_PATH] = {};
    UINT len = GetSystemDirectoryW(sysDir, MAX_PATH);
    if (len == 0 || len >= MAX_PATH) return false;

    std::wstring path(sysDir, len);
    path += L"\\version.dll";
    g_realVersion = LoadLibraryW(path.c_str());
    if (!g_realVersion) return false;

#define BIND_PROC(name) g_orig_##name = GetProcAddress(g_realVersion, #name)
    BIND_PROC(GetFileVersionInfoA);
    BIND_PROC(GetFileVersionInfoByHandle);
    BIND_PROC(GetFileVersionInfoExA);
    BIND_PROC(GetFileVersionInfoExW);
    BIND_PROC(GetFileVersionInfoSizeA);
    BIND_PROC(GetFileVersionInfoSizeExA);
    BIND_PROC(GetFileVersionInfoSizeExW);
    BIND_PROC(GetFileVersionInfoSizeW);
    BIND_PROC(GetFileVersionInfoW);
    BIND_PROC(VerFindFileA);
    BIND_PROC(VerFindFileW);
    BIND_PROC(VerInstallFileA);
    BIND_PROC(VerInstallFileW);
    BIND_PROC(VerLanguageNameA);
    BIND_PROC(VerLanguageNameW);
    BIND_PROC(VerQueryValueA);
    BIND_PROC(VerQueryValueW);
#undef BIND_PROC

    return g_orig_GetFileVersionInfoW != nullptr && g_orig_VerQueryValueW != nullptr;
}

void ShutdownVersionProxy() {
    if (g_realVersion) {
        FreeLibrary(g_realVersion);
        g_realVersion = nullptr;
    }
}

} // namespace qr
