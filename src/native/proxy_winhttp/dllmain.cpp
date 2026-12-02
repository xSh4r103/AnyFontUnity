#include <windows.h>
#include "afu_proxy_bootstrap.h"

BOOL APIENTRY DllMain(HMODULE hModule, DWORD ul_reason_for_call, LPVOID /*lpReserved*/) {
    if (ul_reason_for_call == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(hModule);
        afu::StartProxyBootstrap(hModule, "winhttp.dll");
    }
    return TRUE;
}
