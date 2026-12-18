; Thin x64 MASM jump thunks for System32\version.dll (zero stack frame mutation).
EXTERN g_orig_GetFileVersionInfoA:QWORD
EXTERN g_orig_GetFileVersionInfoByHandle:QWORD
EXTERN g_orig_GetFileVersionInfoExA:QWORD
EXTERN g_orig_GetFileVersionInfoExW:QWORD
EXTERN g_orig_GetFileVersionInfoSizeA:QWORD
EXTERN g_orig_GetFileVersionInfoSizeExA:QWORD
EXTERN g_orig_GetFileVersionInfoSizeExW:QWORD
EXTERN g_orig_GetFileVersionInfoSizeW:QWORD
EXTERN g_orig_GetFileVersionInfoW:QWORD
EXTERN g_orig_VerFindFileA:QWORD
EXTERN g_orig_VerFindFileW:QWORD
EXTERN g_orig_VerInstallFileA:QWORD
EXTERN g_orig_VerInstallFileW:QWORD
EXTERN g_orig_VerLanguageNameA:QWORD
EXTERN g_orig_VerLanguageNameW:QWORD
EXTERN g_orig_VerQueryValueA:QWORD
EXTERN g_orig_VerQueryValueW:QWORD

.code

qr_proxy_GetFileVersionInfoA PROC
    jmp qword ptr [g_orig_GetFileVersionInfoA]
qr_proxy_GetFileVersionInfoA ENDP

qr_proxy_GetFileVersionInfoByHandle PROC
    jmp qword ptr [g_orig_GetFileVersionInfoByHandle]
qr_proxy_GetFileVersionInfoByHandle ENDP

qr_proxy_GetFileVersionInfoExA PROC
    jmp qword ptr [g_orig_GetFileVersionInfoExA]
qr_proxy_GetFileVersionInfoExA ENDP

qr_proxy_GetFileVersionInfoExW PROC
    jmp qword ptr [g_orig_GetFileVersionInfoExW]
qr_proxy_GetFileVersionInfoExW ENDP

qr_proxy_GetFileVersionInfoSizeA PROC
    jmp qword ptr [g_orig_GetFileVersionInfoSizeA]
qr_proxy_GetFileVersionInfoSizeA ENDP

qr_proxy_GetFileVersionInfoSizeExA PROC
    jmp qword ptr [g_orig_GetFileVersionInfoSizeExA]
qr_proxy_GetFileVersionInfoSizeExA ENDP

qr_proxy_GetFileVersionInfoSizeExW PROC
    jmp qword ptr [g_orig_GetFileVersionInfoSizeExW]
qr_proxy_GetFileVersionInfoSizeExW ENDP

qr_proxy_GetFileVersionInfoSizeW PROC
    jmp qword ptr [g_orig_GetFileVersionInfoSizeW]
qr_proxy_GetFileVersionInfoSizeW ENDP

qr_proxy_GetFileVersionInfoW PROC
    jmp qword ptr [g_orig_GetFileVersionInfoW]
qr_proxy_GetFileVersionInfoW ENDP

qr_proxy_VerFindFileA PROC
    jmp qword ptr [g_orig_VerFindFileA]
qr_proxy_VerFindFileA ENDP

qr_proxy_VerFindFileW PROC
    jmp qword ptr [g_orig_VerFindFileW]
qr_proxy_VerFindFileW ENDP

qr_proxy_VerInstallFileA PROC
    jmp qword ptr [g_orig_VerInstallFileA]
qr_proxy_VerInstallFileA ENDP

qr_proxy_VerInstallFileW PROC
    jmp qword ptr [g_orig_VerInstallFileW]
qr_proxy_VerInstallFileW ENDP

qr_proxy_VerLanguageNameA PROC
    jmp qword ptr [g_orig_VerLanguageNameA]
qr_proxy_VerLanguageNameA ENDP

qr_proxy_VerLanguageNameW PROC
    jmp qword ptr [g_orig_VerLanguageNameW]
qr_proxy_VerLanguageNameW ENDP

qr_proxy_VerQueryValueA PROC
    jmp qword ptr [g_orig_VerQueryValueA]
qr_proxy_VerQueryValueA ENDP

qr_proxy_VerQueryValueW PROC
    jmp qword ptr [g_orig_VerQueryValueW]
qr_proxy_VerQueryValueW ENDP

END
