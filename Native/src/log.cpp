#include "log.hpp"
#include <windows.h>
#include <cstdarg>
#include <cstdio>
#include <mutex>

namespace {
std::mutex g_logMutex;
FILE* g_logFile = nullptr;
}

namespace qr {

void InitLog(const std::wstring& path) {
    std::lock_guard lock(g_logMutex);
    if (g_logFile) {
        fclose(g_logFile);
        g_logFile = nullptr;
    }
    _wfopen_s(&g_logFile, path.c_str(), L"w, ccs=UTF-8");
    if (g_logFile) {
        setvbuf(g_logFile, nullptr, _IOLBF, 0);
    }
}

void Logf(const char* fmt, ...) {
    std::lock_guard lock(g_logMutex);
    if (!g_logFile) return;

    SYSTEMTIME st{};
    GetLocalTime(&st);
    std::fprintf(g_logFile, "[%02u:%02u:%02u.%03u] ",
        st.wHour, st.wMinute, st.wSecond, st.wMilliseconds);

    va_list args;
    va_start(args, fmt);
    std::vfprintf(g_logFile, fmt, args);
    va_end(args);

    std::fputc('\n', g_logFile);
    std::fflush(g_logFile);
}

void CloseLog() {
    std::lock_guard lock(g_logMutex);
    if (g_logFile) {
        std::fflush(g_logFile);
        fclose(g_logFile);
        g_logFile = nullptr;
    }
}

} // namespace qr
