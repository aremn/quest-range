#include "safety.hpp"
#include <windows.h>
#include <shellapi.h>
#include <algorithm>
#include <cwctype>
#include <filesystem>

namespace {

std::wstring ToLower(std::wstring s) {
    std::transform(s.begin(), s.end(), s.begin(), [](wchar_t c) { return static_cast<wchar_t>(std::towlower(c)); });
    return s;
}

bool HasFlagToken(const std::wstring& commandLine, const wchar_t* flag) {
    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(commandLine.c_str(), &argc);
    if (!argv) return false;
    bool found = false;
    std::wstring target = ToLower(flag);
    for (int i = 0; i < argc; ++i) {
        if (ToLower(argv[i]) == target) {
            found = true;
            break;
        }
    }
    LocalFree(argv);
    return found;
}

} // namespace

namespace qr {

SafetyResult EvaluateSafety(
    const std::wstring& exePath,
    const std::wstring& commandLine,
    bool markerFileExists) {
    SafetyResult res{};
    if (exePath.empty()) {
        res.reason = "empty executable path";
        return res;
    }

    std::wstring lower = ToLower(exePath);
    std::replace(lower.begin(), lower.end(), L'/', L'\\');

    // Rule 1: Never activate inside steamapps.
    if (lower.find(L"\\steamapps\\") != std::wstring::npos ||
        lower.find(L"steamapps") != std::wstring::npos) {
        res.reason = "refusing to activate inside steamapps";
        return res;
    }

    // Must be dota2.exe inside game\bin\win64\.
    const std::wstring expectedTail = L"\\game\\bin\\win64\\dota2.exe";
    if (lower.size() <= expectedTail.size() ||
        lower.compare(lower.size() - expectedTail.size(), expectedTail.size(), expectedTail) != 0) {
        res.reason = "process is not dota2.exe under game\\bin\\win64";
        return res;
    }

    res.copyRoot = exePath.substr(0, exePath.size() - expectedTail.size());

    // Require explicit isolation marker file at copy root.
    if (!markerFileExists) {
        res.reason = "missing .qr_isolated_copy marker in copy root";
        return res;
    }

    // Rule 2: Require -insecure as an explicit standalone command-line token.
    if (!HasFlagToken(commandLine, L"-insecure")) {
        res.reason = "missing required -insecure launch flag";
        return res;
    }

    res.hasDx11 = HasFlagToken(commandLine, L"-dx11");
    res.allowed = true;
    res.reason = "ok";
    return res;
}

SafetyResult CheckProcessSafety() {
    wchar_t buf[MAX_PATH * 4] = {};
    DWORD len = GetModuleFileNameW(nullptr, buf, static_cast<DWORD>(std::size(buf)));
    std::wstring exePath(buf, len);
    std::wstring cmdLine = GetCommandLineW() ? GetCommandLineW() : L"";

    // Probe marker at <copyRoot>\.qr_isolated_copy.
    bool markerExists = false;
    std::filesystem::path p(exePath);
    // exePath = <copyRoot>\game\bin\win64\dota2.exe -> parent^4 = <copyRoot>
    std::filesystem::path root = p.parent_path().parent_path().parent_path().parent_path();
    std::error_code ec;
    if (!root.empty()) {
        markerExists = std::filesystem::is_regular_file(root / L".qr_isolated_copy", ec);
    }

    return EvaluateSafety(exePath, cmdLine, markerExists);
}

} // namespace qr
