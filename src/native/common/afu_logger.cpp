#include "afu_logger.h"
#include "afu_utf8.h"

#include <windows.h>
#include <cctype>
#include <cstdio>

namespace afu {

namespace {

std::string ToLowerAscii(const std::string& input) {
    std::string out = input;
    for (char& ch : out) {
        ch = static_cast<char>(std::tolower(static_cast<unsigned char>(ch)));
    }
    return out;
}

const char* LevelToString(LogLevel level) {
    switch (level) {
        case LogLevel::Debug: return "DEBUG";
        case LogLevel::Info:  return "INFO";
        case LogLevel::Warn:  return "WARN";
        case LogLevel::Error: return "ERROR";
        default:              return "INFO";
    }
}

} // namespace

LogLevel ParseLogLevel(const std::string& levelStr) {
    std::string lower = ToLowerAscii(levelStr);
    if (lower == "debug") return LogLevel::Debug;
    if (lower == "warn" || lower == "warning") return LogLevel::Warn;
    if (lower == "error") return LogLevel::Error;
    return LogLevel::Info;
}

void Logger::Init(const std::wstring& logFilePath, LogLevel minLevel, bool enabled, bool truncate) {
    std::lock_guard<std::mutex> lock(mutex_);
    filePath_ = logFilePath;
    minLevel_ = minLevel;
    enabled_ = enabled;
    initialized_ = !filePath_.empty();

    if (!initialized_ || !enabled_) {
        return;
    }

    std::wstring parent = GetParentDirectory(filePath_);
    EnsureDirectoryTree(parent);

    if (truncate) {
        HANDLE hFile = CreateFileW(
            filePath_.c_str(),
            GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            nullptr,
            CREATE_ALWAYS,
            FILE_ATTRIBUTE_NORMAL,
            nullptr);
        if (hFile != INVALID_HANDLE_VALUE) {
            CloseHandle(hFile);
        }
    }
}

void Logger::SetLevel(LogLevel minLevel) {
    std::lock_guard<std::mutex> lock(mutex_);
    minLevel_ = minLevel;
}

void Logger::SetEnabled(bool enabled) {
    std::lock_guard<std::mutex> lock(mutex_);
    enabled_ = enabled;
}

void Logger::Log(LogLevel level, const char* tag, const std::string& message) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (!initialized_ || !enabled_ || static_cast<int>(level) < static_cast<int>(minLevel_)) {
        return;
    }

    SYSTEMTIME st{};
    GetSystemTime(&st);

    char header[96]{};
    std::snprintf(
        header,
        sizeof(header),
        "[%04u-%02u-%02u %02u:%02u:%02u.%03u UTC][%s][%s] ",
        st.wYear,
        st.wMonth,
        st.wDay,
        st.wHour,
        st.wMinute,
        st.wSecond,
        st.wMilliseconds,
        LevelToString(level),
        (tag != nullptr && tag[0] != '\0') ? tag : "AFU");

    std::string line = std::string(header) + message + "\r\n";

    std::wstring parent = GetParentDirectory(filePath_);
    EnsureDirectoryTree(parent);

    HANDLE hFile = CreateFileW(
        filePath_.c_str(),
        GENERIC_WRITE,
        FILE_SHARE_READ | FILE_SHARE_WRITE,
        nullptr,
        OPEN_ALWAYS,
        FILE_ATTRIBUTE_NORMAL,
        nullptr);
    if (hFile == INVALID_HANDLE_VALUE) {
        return;
    }

    LARGE_INTEGER zero{};
    SetFilePointerEx(hFile, zero, nullptr, FILE_END);
    DWORD written = 0;
    WriteFile(hFile, line.data(), static_cast<DWORD>(line.size()), &written, nullptr);
    CloseHandle(hFile);
}

void Logger::Debug(const char* tag, const std::string& message) {
    Log(LogLevel::Debug, tag, message);
}

void Logger::Info(const char* tag, const std::string& message) {
    Log(LogLevel::Info, tag, message);
}

void Logger::Warn(const char* tag, const std::string& message) {
    Log(LogLevel::Warn, tag, message);
}

void Logger::Error(const char* tag, const std::string& message) {
    Log(LogLevel::Error, tag, message);
}

} // namespace afu
