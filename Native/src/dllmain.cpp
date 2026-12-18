#include "hooks_observe.hpp"
#include "log.hpp"
#include "safety.hpp"

#include <windows.h>
#include <filesystem>

namespace {

HANDLE g_initThread = nullptr;

DWORD WINAPI InitWorker(LPVOID) {
    wchar_t exeBuf[MAX_PATH * 4] = {};
    DWORD len = GetModuleFileNameW(nullptr, exeBuf, static_cast<DWORD>(std::size(exeBuf)));
    std::filesystem::path exePath(std::wstring(exeBuf, len));
    std::filesystem::path logPath = exePath.parent_path() / L"qr_stereo.log";

    qr::InitLog(logPath.wstring());
    qr::Logf("================================================================");
    qr::Logf("Quest Range Native Stereo · Stage 1 (Observation Only via amd_ags_x64 proxy)");
    qr::Logf("PID=%lu", static_cast<unsigned long>(GetCurrentProcessId()));

    qr::SafetyResult safety = qr::CheckProcessSafety();
    if (!safety.allowed) {
        qr::Logf("[SAFETY] PASSIVE MODE: %s -> zero hooks installed.", safety.reason.c_str());
        return 0;
    }

    qr::Logf("[SAFETY] PASSED: isolated copy verified + -insecure present (dx11=%d)", safety.hasDx11 ? 1 : 0);
    if (!safety.hasDx11) {
        qr::Logf("[SAFETY] Warning: -dx11 flag not explicitly on command line; will abort if rendersystemdx11.dll does not load.");
    }

    qr::InstallObservationHooks();
    return 0;
}

} // namespace

BOOL WINAPI DllMain(HINSTANCE hinst, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(hinst);
        g_initThread = CreateThread(nullptr, 0, InitWorker, nullptr, 0, nullptr);
    } else if (reason == DLL_PROCESS_DETACH) {
        if (g_initThread) {
            WaitForSingleObject(g_initThread, 500);
            CloseHandle(g_initThread);
            g_initThread = nullptr;
        }
        qr::RemoveObservationHooks();
        qr::CloseLog();
    }
    return TRUE;
}
