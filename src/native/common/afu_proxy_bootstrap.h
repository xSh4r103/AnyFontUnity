#pragma once

#include <windows.h>

namespace afu {

void StartProxyBootstrap(HMODULE selfModule, const char* proxyName);

} // namespace afu
