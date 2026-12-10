#include "afu_common.h"
#include <nlohmann/json.hpp>

namespace afu {

const char* GetBuildVersion() {
    return "2.0.0-beta.3";
}

const char* GetArchName() {
#if defined(_M_X64) || defined(__x86_64__)
    return "x64";
#elif defined(_M_IX86) || defined(__i386__)
    return "x86";
#else
    return "unknown";
#endif
}

std::string BuildSelfCheckJson() {
    nlohmann::json j = {
        {"version", GetBuildVersion()},
        {"arch", GetArchName()},
        {"milestone", "M0.1"}
    };
    return j.dump();
}

} // namespace afu
