#pragma once

#include <mutex>
#include <string>

namespace afu {

enum class LogLevel {
    Debug = 0,
    Info = 1,
    Warn = 2,
    Error = 3
};

LogLevel ParseLogLevel(const std::string& levelStr);

class Logger {
public:
    void Init(const std::wstring& logFilePath, LogLevel minLevel, bool enabled, bool truncate = false);
    void SetLevel(LogLevel minLevel);
    void SetEnabled(bool enabled);

    void Log(LogLevel level, const char* tag, const std::string& message);
    void Debug(const char* tag, const std::string& message);
    void Info(const char* tag, const std::string& message);
    void Warn(const char* tag, const std::string& message);
    void Error(const char* tag, const std::string& message);

private:
    std::mutex mutex_;
    std::wstring filePath_;
    LogLevel minLevel_ = LogLevel::Info;
    bool enabled_ = true;
    bool initialized_ = false;
};

} // namespace afu
