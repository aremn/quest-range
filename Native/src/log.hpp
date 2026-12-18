#pragma once
#include <string>

namespace qr {
void InitLog(const std::wstring& path);
void Logf(const char* fmt, ...);
void CloseLog();
}
