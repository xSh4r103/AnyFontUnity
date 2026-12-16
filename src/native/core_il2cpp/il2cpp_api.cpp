#include "il2cpp_api.h"
#include "afu_utf8.h"

#include <cstring>

namespace afu::il2cpp {

namespace {

bool IsExecutableProtection(DWORD protect) {
    DWORD baseProt = protect & 0xFF;
    return baseProt == PAGE_EXECUTE ||
           baseProt == PAGE_EXECUTE_READ ||
           baseProt == PAGE_EXECUTE_READWRITE ||
           baseProt == PAGE_EXECUTE_WRITECOPY;
}

bool SafeInvokeRaw(
    Il2CppApi::runtime_invoke_t invokeFn,
    void* method,
    void* instance,
    void** params,
    void** outResult,
    void** outExc,
    bool* outSehFault) {
    *outResult = nullptr;
    *outExc = nullptr;
    *outSehFault = false;

    __try {
        *outResult = invokeFn(method, instance, params, outExc);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outSehFault = true;
        return false;
    }
}

bool SafeReadMethodSlot(void* methodInfo, int slotIndex, void** outPtr) {
    *outPtr = nullptr;
    __try {
        void** slots = reinterpret_cast<void**>(methodInfo);
        *outPtr = slots[slotIndex];
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

bool SafeFieldGetValueRaw(Il2CppApi::field_get_value_t fn, void* obj, void* field, void** outPtr) {
    *outPtr = nullptr;
    __try {
        fn(obj, field, outPtr);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outPtr = nullptr;
        return false;
    }
}

bool SafeFieldSetValueRaw(Il2CppApi::field_set_value_t fn, void* obj, void* field, void* val) {
    __try {
        fn(obj, field, val);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

bool SafeClassFromTypeRaw(Il2CppApi::class_from_type_t fn, void* type, void** outClass) {
    *outClass = nullptr;
    __try {
        *outClass = fn(type);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outClass = nullptr;
        return false;
    }
}

bool SafeObjectNewRaw(
    Il2CppApi::runtime_class_init_t initFn,
    Il2CppApi::object_new_t newFn,
    void* klass,
    void** outObj) {
    *outObj = nullptr;
    __try {
        if (initFn) {
            initFn(klass);
        }
        *outObj = newFn(klass);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outObj = nullptr;
        return false;
    }
}

bool SafeInvokeIcall2Raw(void* fnPtr, void* a0, void* a1) {
    using Icall2_t = void (*)(void*, void*);
    auto fn = reinterpret_cast<Icall2_t>(fnPtr);
    __try {
        fn(a0, a1);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

bool SafeIsInstanceOfRaw(
    Il2CppApi::object_get_class_t getClassFn,
    Il2CppApi::class_is_subclass_of_t isSubFn,
    Il2CppApi::class_get_parent_t getParentFn,
    void* obj,
    void* targetClass) {
    if (reinterpret_cast<uintptr_t>(obj) < 0x10000u || !targetClass || !getClassFn) {
        return false;
    }
    __try {
        void* objClass = getClassFn(obj);
        if (!objClass) {
            return false;
        }
        if (objClass == targetClass) {
            return true;
        }
        if (isSubFn) {
            return isSubFn(objClass, targetClass, false);
        }
        if (getParentFn) {
            void* cur = getParentFn(objClass);
            while (cur) {
                if (cur == targetClass) return true;
                cur = getParentFn(cur);
            }
        }
        return false;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

bool SafeCopyManagedBytesRaw(void* dstArr, const uint8_t* data, size_t length) {
    if (!dstArr || (!data && length > 0)) {
        return false;
    }
    __try {
        if (length > 0) {
            constexpr size_t kArrayHeaderBytes = sizeof(void*) * 4;
            std::memcpy(reinterpret_cast<char*>(dstArr) + kArrayHeaderBytes, data, length);
        }
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

bool SafeFieldGetFloatRaw(Il2CppApi::field_get_value_t fn, void* obj, void* field, float* outVal) {
    *outVal = 0.0f;
    __try {
        fn(obj, field, outVal);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outVal = 0.0f;
        return false;
    }
}

bool SafeGetIl2CppSystemTypeRaw(
    Il2CppApi::class_get_type_t getTypeFn,
    Il2CppApi::type_get_object_t getObjFn,
    void* klass,
    void** outTypeObj) {
    *outTypeObj = nullptr;
    if (!getTypeFn || !getObjFn || !klass) {
        return false;
    }
    __try {
        const void* il2cppType = getTypeFn(klass);
        if (!il2cppType) {
            return false;
        }
        *outTypeObj = getObjFn(il2cppType);
        return *outTypeObj != nullptr;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outTypeObj = nullptr;
        return false;
    }
}

bool SafeReadIl2CppArrayLengthRaw(Il2CppApi::array_length_t lenFn, void* arrObj, uint32_t* outLen) {
    *outLen = 0;
    if (!lenFn || !arrObj) {
        return false;
    }
    __try {
        *outLen = lenFn(arrObj);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outLen = 0;
        return false;
    }
}

bool SafeReadIl2CppArrayElementRaw(void* arrObj, size_t index, void** outElem) {
    *outElem = nullptr;
    __try {
        constexpr size_t kArrayHeaderBytes = sizeof(void*) * 4;
        *outElem = *reinterpret_cast<void**>(reinterpret_cast<char*>(arrObj) + kArrayHeaderBytes + index * sizeof(void*));
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outElem = nullptr;
        return false;
    }
}

} // namespace

bool Il2CppApi::Resolve(HMODULE hGameAssembly, std::string& outMissingRequired) {
    outMissingRequired.clear();
    if (!hGameAssembly) {
        outMissingRequired = "GameAssembly.dll handle is null";
        return false;
    }

    gameAssembly = hGameAssembly;
    imageBase = reinterpret_cast<uintptr_t>(hGameAssembly);
    imageEnd = imageBase;

    auto* dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(imageBase);
    if (dos->e_magic == IMAGE_DOS_SIGNATURE) {
        auto* nt = reinterpret_cast<const IMAGE_NT_HEADERS*>(imageBase + static_cast<uintptr_t>(dos->e_lfanew));
        if (nt->Signature == IMAGE_NT_SIGNATURE) {
            imageEnd = imageBase + static_cast<uintptr_t>(nt->OptionalHeader.SizeOfImage);
        }
    }

    auto load = [hGameAssembly](const char* name) -> void* {
        return reinterpret_cast<void*>(GetProcAddress(hGameAssembly, name));
    };

    init = reinterpret_cast<init_t>(load("il2cpp_init"));
    init_utf16 = reinterpret_cast<init_utf16_t>(load("il2cpp_init_utf16"));
    domain_get = reinterpret_cast<domain_get_t>(load("il2cpp_domain_get"));
    domain_get_assemblies = reinterpret_cast<domain_get_assemblies_t>(load("il2cpp_domain_get_assemblies"));
    assembly_get_image = reinterpret_cast<assembly_get_image_t>(load("il2cpp_assembly_get_image"));
    image_get_name = reinterpret_cast<image_get_name_t>(load("il2cpp_image_get_name"));
    image_get_class_count = reinterpret_cast<image_get_class_count_t>(load("il2cpp_image_get_class_count"));
    image_get_class = reinterpret_cast<image_get_class_t>(load("il2cpp_image_get_class"));
    class_from_name = reinterpret_cast<class_from_name_t>(load("il2cpp_class_from_name"));
    class_get_name = reinterpret_cast<class_get_name_t>(load("il2cpp_class_get_name"));
    class_get_namespace = reinterpret_cast<class_get_namespace_t>(load("il2cpp_class_get_namespace"));
    class_get_parent = reinterpret_cast<class_get_parent_t>(load("il2cpp_class_get_parent"));
    class_is_subclass_of = reinterpret_cast<class_is_subclass_of_t>(load("il2cpp_class_is_subclass_of"));
    class_get_field_from_name = reinterpret_cast<class_get_field_from_name_t>(load("il2cpp_class_get_field_from_name"));
    field_get_value = reinterpret_cast<field_get_value_t>(load("il2cpp_field_get_value"));
    field_set_value = reinterpret_cast<field_set_value_t>(load("il2cpp_field_set_value"));
    class_get_method_from_name = reinterpret_cast<class_get_method_from_name_t>(load("il2cpp_class_get_method_from_name"));
    class_get_methods = reinterpret_cast<class_get_methods_t>(load("il2cpp_class_get_methods"));
    method_get_name = reinterpret_cast<method_get_name_t>(load("il2cpp_method_get_name"));
    method_get_param_count = reinterpret_cast<method_get_param_count_t>(load("il2cpp_method_get_param_count"));
    method_get_param = reinterpret_cast<method_get_param_t>(load("il2cpp_method_get_param"));
    method_get_return_type = reinterpret_cast<method_get_return_type_t>(load("il2cpp_method_get_return_type"));
    class_from_type = reinterpret_cast<class_from_type_t>(load("il2cpp_class_from_type"));
    if (!class_from_type) {
        class_from_type = reinterpret_cast<class_from_type_t>(load("il2cpp_class_from_il2cpp_type"));
    }
    runtime_class_init = reinterpret_cast<runtime_class_init_t>(load("il2cpp_runtime_class_init"));
    type_get_class_or_element_class = reinterpret_cast<type_get_class_or_element_class_t>(load("il2cpp_type_get_class_or_element_class"));
    runtime_invoke = reinterpret_cast<runtime_invoke_t>(load("il2cpp_runtime_invoke"));
    object_new = reinterpret_cast<object_new_t>(load("il2cpp_object_new"));
    string_new = reinterpret_cast<string_new_t>(load("il2cpp_string_new"));
    string_chars = reinterpret_cast<string_chars_t>(load("il2cpp_string_chars"));
    string_length = reinterpret_cast<string_length_t>(load("il2cpp_string_length"));
    thread_attach = reinterpret_cast<thread_attach_t>(load("il2cpp_thread_attach"));
    thread_detach = reinterpret_cast<thread_detach_t>(load("il2cpp_thread_detach"));
    object_get_class = reinterpret_cast<object_get_class_t>(load("il2cpp_object_get_class"));
    object_unbox = reinterpret_cast<object_unbox_t>(load("il2cpp_object_unbox"));
    format_exception = reinterpret_cast<format_exception_t>(load("il2cpp_format_exception"));
    gchandle_new = reinterpret_cast<gchandle_new_t>(load("il2cpp_gchandle_new"));
    resolve_icall = reinterpret_cast<resolve_icall_t>(load("il2cpp_resolve_icall"));
    array_new = reinterpret_cast<array_new_t>(load("il2cpp_array_new"));
    array_length = reinterpret_cast<array_length_t>(load("il2cpp_array_length"));
    class_get_type = reinterpret_cast<class_get_type_t>(load("il2cpp_class_get_type"));
    type_get_object = reinterpret_cast<type_get_object_t>(load("il2cpp_type_get_object"));

    auto checkReq = [&outMissingRequired](const void* fn, const char* name) {
        if (!fn) {
            if (!outMissingRequired.empty()) outMissingRequired += ", ";
            outMissingRequired += name;
        }
    };

    checkReq(reinterpret_cast<const void*>(domain_get), "il2cpp_domain_get");
    checkReq(reinterpret_cast<const void*>(domain_get_assemblies), "il2cpp_domain_get_assemblies");
    checkReq(reinterpret_cast<const void*>(assembly_get_image), "il2cpp_assembly_get_image");
    checkReq(reinterpret_cast<const void*>(class_from_name), "il2cpp_class_from_name");
    checkReq(reinterpret_cast<const void*>(class_get_method_from_name), "il2cpp_class_get_method_from_name");
    checkReq(reinterpret_cast<const void*>(runtime_invoke), "il2cpp_runtime_invoke");
    checkReq(reinterpret_cast<const void*>(thread_attach), "il2cpp_thread_attach");

    return outMissingRequired.empty();
}

void* Il2CppApi::FindClass(void* domain, const std::vector<const char*>& namespaces, const char* className) const {
    if (!domain || !domain_get_assemblies || !assembly_get_image || !class_from_name || !className) {
        return nullptr;
    }

    size_t asmCount = 0;
    void** assemblies = domain_get_assemblies(domain, &asmCount);
    if (!assemblies || asmCount == 0) {
        return nullptr;
    }

    // Fast pass: direct lookup via il2cpp_class_from_name
    for (const char* ns : namespaces) {
        for (size_t i = 0; i < asmCount; ++i) {
            if (!assemblies[i]) continue;
            void* img = assembly_get_image(assemblies[i]);
            if (!img) continue;
            void* klass = class_from_name(img, ns, className);
            if (klass) {
                return klass;
            }
        }
    }

    // Fallback pass: class iteration across images (handles edge cases where class_from_name cache differs)
    if (image_get_class_count && image_get_class && class_get_name) {
        for (size_t i = 0; i < asmCount; ++i) {
            if (!assemblies[i]) continue;
            void* img = assembly_get_image(assemblies[i]);
            if (!img) continue;
            size_t count = image_get_class_count(img);
            for (size_t c = 0; c < count; ++c) {
                void* klass = image_get_class(img, c);
                if (!klass) continue;
                const char* kName = class_get_name(klass);
                if (!kName || std::strcmp(kName, className) != 0) continue;

                if (class_get_namespace) {
                    const char* kNs = class_get_namespace(klass);
                    for (const char* ns : namespaces) {
                        if (kNs && std::strcmp(kNs, ns) == 0) {
                            return klass;
                        }
                    }
                } else {
                    return klass;
                }
            }
        }
    }

    return nullptr;
}

void* Il2CppApi::FindMethod(void* klass, const char* methodName, int argCount) const {
    if (!klass || !class_get_method_from_name || !methodName) {
        return nullptr;
    }
    return class_get_method_from_name(klass, methodName, argCount);
}

const char* Il2CppApi::GetParamClassName(void* method, uint32_t paramIndex) const {
    if (!method || !method_get_param || !class_get_name) {
        return nullptr;
    }
    void* pType = method_get_param(method, paramIndex);
    if (!pType) return nullptr;
    void* pClass = SafeClassFromType(pType);
    if (!pClass) return nullptr;
    return class_get_name(pClass);
}

void* Il2CppApi::GetMethodReturnClass(void* method) const {
    if (!method || !method_get_return_type) {
        return nullptr;
    }
    void* rType = method_get_return_type(method);
    if (!rType) return nullptr;
    return SafeClassFromType(rType);
}

void* Il2CppApi::FindMethodBySignature(void* klass, const char* methodName, int argCount, const char* firstParamClassName) const {
    if (!klass || !methodName) {
        return nullptr;
    }
    if (!class_get_methods || !method_get_name || !method_get_param_count) {
        return FindMethod(klass, methodName, argCount);
    }

    void* cur = klass;
    while (cur) {
        void* iter = nullptr;
        void* method = nullptr;
        while ((method = class_get_methods(cur, &iter)) != nullptr) {
            const char* mName = method_get_name(method);
            if (!mName || std::strcmp(mName, methodName) != 0) {
                continue;
            }
            if (static_cast<int>(method_get_param_count(method)) != argCount) {
                continue;
            }
            if (firstParamClassName && argCount > 0) {
                const char* pName = GetParamClassName(method, 0);
                if (!pName || std::strcmp(pName, firstParamClassName) != 0) {
                    continue;
                }
            }
            return method;
        }
        cur = class_get_parent ? class_get_parent(cur) : nullptr;
    }
    return nullptr;
}

void* Il2CppApi::FindMethodByParamTypes(void* klass, const char* methodName, std::initializer_list<const char*> paramClassNames) const {
    int expectedCount = static_cast<int>(paramClassNames.size());
    if (!klass || !methodName) {
        return nullptr;
    }
    if (!class_get_methods || !method_get_name || !method_get_param_count || !method_get_param || !class_get_name) {
        return nullptr;
    }

    void* cur = klass;
    while (cur) {
        void* iter = nullptr;
        void* method = nullptr;
        while ((method = class_get_methods(cur, &iter)) != nullptr) {
            const char* mName = method_get_name(method);
            if (!mName || std::strcmp(mName, methodName) != 0) {
                continue;
            }
            if (static_cast<int>(method_get_param_count(method)) != expectedCount) {
                continue;
            }
            bool allMatch = true;
            uint32_t idx = 0;
            for (const char* expectedParam : paramClassNames) {
                if (expectedParam) {
                    const char* actualParam = GetParamClassName(method, idx);
                    if (!actualParam || std::strcmp(actualParam, expectedParam) != 0) {
                        allMatch = false;
                        break;
                    }
                }
                ++idx;
            }
            if (allMatch) {
                return method;
            }
        }
        cur = class_get_parent ? class_get_parent(cur) : nullptr;
    }
    return nullptr;
}

bool Il2CppApi::IsInstanceOf(void* obj, void* targetClass) const {
    return SafeIsInstanceOfRaw(object_get_class, class_is_subclass_of, class_get_parent, obj, targetClass);
}

void* Il2CppApi::ResolveExecutableMethodPointer(void* methodInfo) const {
    if (!methodInfo || imageBase == 0 || imageEnd <= imageBase) {
        return nullptr;
    }

    for (int slot = 0; slot <= 2; ++slot) {
        void* candidate = nullptr;
        if (!SafeReadMethodSlot(methodInfo, slot, &candidate) || !candidate) {
            continue;
        }
        auto addr = reinterpret_cast<uintptr_t>(candidate);
        if (addr < imageBase || addr >= imageEnd) {
            continue;
        }
        MEMORY_BASIC_INFORMATION mbi{};
        if (VirtualQuery(candidate, &mbi, sizeof(mbi)) == sizeof(mbi)) {
            if (mbi.State == MEM_COMMIT && IsExecutableProtection(mbi.Protect)) {
                return candidate;
            }
        }
    }

    return nullptr;
}

uintptr_t Il2CppApi::GetRva(void* ptr) const {
    auto addr = reinterpret_cast<uintptr_t>(ptr);
    if (addr >= imageBase && addr < imageEnd) {
        return addr - imageBase;
    }
    return 0;
}

void* Il2CppApi::SafeClassFromType(void* il2cppType) const {
    if (!il2cppType) {
        return nullptr;
    }
    void* result = nullptr;
    if (class_from_type) {
        if (SafeClassFromTypeRaw(class_from_type, il2cppType, &result) && result) {
            return result;
        }
    }
    if (type_get_class_or_element_class) {
        if (SafeClassFromTypeRaw(reinterpret_cast<class_from_type_t>(type_get_class_or_element_class), il2cppType, &result) && result) {
            return result;
        }
    }
    return nullptr;
}

void* Il2CppApi::SafeObjectNew(void* klass) const {
    if (!klass || !object_new) {
        return nullptr;
    }
    void* obj = nullptr;
    if (SafeObjectNewRaw(runtime_class_init, object_new, klass, &obj)) {
        return obj;
    }
    return nullptr;
}

bool Il2CppApi::SafeInvokeIcall2(void* fnPtr, void* arg0, void* arg1) const {
    if (!fnPtr) {
        return false;
    }
    return SafeInvokeIcall2Raw(fnPtr, arg0, arg1);
}

bool Il2CppApi::SafeRuntimeInvoke(void* method, void* instance, void** params, void*& outResult, void*& outExc) const {
    outResult = nullptr;
    outExc = nullptr;
    if (!runtime_invoke || !method) {
        return false;
    }
    bool sehFault = false;
    bool ok = SafeInvokeRaw(runtime_invoke, method, instance, params, &outResult, &outExc, &sehFault);
    return ok && !sehFault;
}

void* Il2CppApi::ReadObjectFieldPtr(void* obj, const char* fieldName) const {
    if (!obj || !fieldName || !object_get_class || !class_get_field_from_name || !field_get_value) {
        return nullptr;
    }
    void* klass = object_get_class(obj);
    while (klass) {
        void* field = class_get_field_from_name(klass, fieldName);
        if (field) {
            void* val = nullptr;
            if (SafeFieldGetValueRaw(field_get_value, obj, field, &val)) {
                return val;
            }
            return nullptr;
        }
        klass = class_get_parent ? class_get_parent(klass) : nullptr;
    }
    return nullptr;
}

bool Il2CppApi::WriteObjectFieldPtr(void* obj, const char* fieldName, void* value) const {
    if (!obj || !fieldName || !object_get_class || !class_get_field_from_name || !field_set_value) {
        return false;
    }
    void* klass = object_get_class(obj);
    while (klass) {
        void* field = class_get_field_from_name(klass, fieldName);
        if (field) {
            return SafeFieldSetValueRaw(field_set_value, obj, field, value);
        }
        klass = class_get_parent ? class_get_parent(klass) : nullptr;
    }
    return false;
}

void* Il2CppApi::NewStringUtf8(const std::string& utf8) const {
    if (!string_new) {
        return nullptr;
    }
    return string_new(utf8.c_str());
}

void Il2CppApi::PinObject(void* obj) const {
    if (obj && gchandle_new) {
        (void)gchandle_new(obj, false);
    }
}

std::string Il2CppApi::FormatException(void* exc) const {
    if (!exc) {
        return {};
    }
    if (format_exception) {
        char buf[1024]{};
        format_exception(exc, buf, sizeof(buf));
        return std::string(buf);
    }
    return "Il2CppException";
}

std::string Il2CppApi::ReadIl2CppStringUtf8(void* strObj) const {
    if (!strObj) {
        return {};
    }

    const wchar_t* chars = nullptr;
    int32_t len = 0;

    if (string_chars && string_length) {
        len = string_length(strObj);
        chars = string_chars(strObj);
    } else {
        // Fallback only if exports were stripped
        constexpr size_t kLenOffset = sizeof(void*) * 2;
        constexpr size_t kCharsOffset = kLenOffset + 4;
        len = *reinterpret_cast<const int32_t*>(reinterpret_cast<const char*>(strObj) + kLenOffset);
        chars = reinterpret_cast<const wchar_t*>(reinterpret_cast<const char*>(strObj) + kCharsOffset);
    }

    if (!chars || len <= 0 || len > 16384) {
        return {};
    }

    return afu::WideToUtf8(std::wstring(chars, static_cast<size_t>(len)));
}

std::string Il2CppApi::GetObjectClassNamespace(void* obj) const {
    if (!obj || !object_get_class || !class_get_namespace) {
        return {};
    }
    void* klass = object_get_class(obj);
    if (!klass) return {};
    const char* ns = class_get_namespace(klass);
    return ns ? std::string(ns) : std::string();
}

std::string Il2CppApi::GetObjectClassName(void* obj) const {
    if (!obj || !object_get_class || !class_get_name) {
        return {};
    }
    void* klass = object_get_class(obj);
    if (!klass) return {};
    const char* name = class_get_name(klass);
    return name ? std::string(name) : std::string();
}

bool Il2CppApi::ReadBoxedBool(void* boxedObj, bool& outVal) const {
    outVal = false;
    if (!boxedObj || !object_unbox) {
        return false;
    }
    void* raw = object_unbox(boxedObj);
    if (!raw) {
        return false;
    }
    outVal = (*reinterpret_cast<const uint8_t*>(raw) != 0);
    return true;
}

bool Il2CppApi::ReadBoxedInt32(void* boxedObj, int32_t& outVal) const {
    outVal = 0;
    if (!boxedObj || !object_unbox) {
        return false;
    }
    void* raw = object_unbox(boxedObj);
    if (!raw) {
        return false;
    }
    outVal = *reinterpret_cast<const int32_t*>(raw);
    return true;
}

bool Il2CppApi::ReadBoxedNumberAsFloat(void* boxedObj, float& outVal) const {
    outVal = 0.0f;
    if (!boxedObj || !object_unbox) {
        return false;
    }
    void* raw = object_unbox(boxedObj);
    if (!raw) {
        return false;
    }

    std::string typeName = GetObjectClassName(boxedObj);
    if (typeName == "Single") {
        outVal = *reinterpret_cast<const float*>(raw);
        return true;
    }
    if (typeName == "Double") {
        outVal = static_cast<float>(*reinterpret_cast<const double*>(raw));
        return true;
    }
    if (typeName == "Int32") {
        outVal = static_cast<float>(*reinterpret_cast<const int32_t*>(raw));
        return true;
    }
    if (typeName == "UInt32") {
        outVal = static_cast<float>(*reinterpret_cast<const uint32_t*>(raw));
        return true;
    }
    if (typeName == "Int64") {
        outVal = static_cast<float>(*reinterpret_cast<const int64_t*>(raw));
        return true;
    }

    // Enum or unknown 32-bit value fallback
    outVal = *reinterpret_cast<const float*>(raw);
    return true;
}

bool Il2CppApi::ReadObjectFieldFloat(void* obj, const char* fieldName, float& outVal) const {
    outVal = 0.0f;
    if (!obj || !fieldName || !object_get_class || !class_get_field_from_name || !field_get_value) {
        return false;
    }
    void* klass = object_get_class(obj);
    while (klass) {
        if (void* field = class_get_field_from_name(klass, fieldName)) {
            return SafeFieldGetFloatRaw(field_get_value, obj, field, &outVal);
        }
        klass = class_get_parent ? class_get_parent(klass) : nullptr;
    }
    return false;
}

bool Il2CppApi::WriteObjectFieldValue(void* obj, const char* fieldName, const void* valuePtr) const {
    if (!obj || !fieldName || !valuePtr || !object_get_class || !class_get_field_from_name || !field_set_value) {
        return false;
    }
    void* klass = object_get_class(obj);
    while (klass) {
        if (void* field = class_get_field_from_name(klass, fieldName)) {
            return SafeFieldSetValueRaw(field_set_value, obj, field, const_cast<void*>(valuePtr));
        }
        klass = class_get_parent ? class_get_parent(klass) : nullptr;
    }
    return false;
}

void* Il2CppApi::CreateManagedByteArray(void* domain, const uint8_t* data, size_t length) const {
    if (!array_new || (!data && length > 0)) {
        return nullptr;
    }
    void* byteClass = FindClass(domain, {"System"}, "Byte");
    if (!byteClass) {
        return nullptr;
    }
    void* arr = array_new(byteClass, length);
    if (!arr) {
        return nullptr;
    }
    if (!SafeCopyManagedBytesRaw(arr, data, length)) {
        return nullptr;
    }
    return arr;
}

void* Il2CppApi::GetSystemTypeObject(void* domain, void* klass) const {
    if (!klass) {
        return nullptr;
    }

    void* typeObj = nullptr;
    if (SafeGetIl2CppSystemTypeRaw(class_get_type, type_get_object, klass, &typeObj) && typeObj) {
        return typeObj;
    }

    if (domain && class_get_name && class_get_namespace) {
        const char* ns = class_get_namespace(klass);
        const char* name = class_get_name(klass);
        if (name && name[0]) {
            void* sysTypeClass = FindClass(domain, {"System"}, "Type");
            void* mGetType = sysTypeClass ? FindMethodBySignature(sysTypeClass, "GetType", 1, "String") : nullptr;
            if (mGetType) {
                std::string fullName = (ns && ns[0]) ? (std::string(ns) + "." + name) : std::string(name);
                const char* candidates[3] = {"", "UnityEngine.CoreModule", "UnityEngine"};
                for (const char* asmName : candidates) {
                    std::string qName = (asmName[0]) ? (fullName + ", " + asmName) : fullName;
                    void* strArg = NewStringUtf8(qName);
                    if (!strArg) continue;
                    void* args[1] = {strArg};
                    void* res = nullptr;
                    void* exc = nullptr;
                    if (SafeRuntimeInvoke(mGetType, nullptr, args, res, exc) && !exc && res) {
                        return res;
                    }
                }
            }
        }
    }
    return nullptr;
}

bool Il2CppApi::ReadManagedObjectArray(void* domain, void* arrObj, std::vector<void*>& outItems) const {
    outItems.clear();
    if (reinterpret_cast<uintptr_t>(arrObj) < 0x10000u) {
        return false;
    }

    constexpr uint32_t kMaxArrayItems = 65536;
    uint32_t len = 0;
    bool gotLen = SafeReadIl2CppArrayLengthRaw(array_length, arrObj, &len);

    void* mGetValue = nullptr;
    if (!gotLen) {
        if (!domain) {
            return false;
        }
        void* sysArrayClass = FindClass(domain, {"System"}, "Array");
        if (!sysArrayClass) {
            return false;
        }
        void* mGetLength = FindMethod(sysArrayClass, "get_Length", 0);
        mGetValue = FindMethodBySignature(sysArrayClass, "GetValue", 1, "Int32");
        if (!mGetLength || !mGetValue) {
            return false;
        }
        void* lenRes = nullptr;
        void* lenExc = nullptr;
        int32_t lenI32 = 0;
        if (!SafeRuntimeInvoke(mGetLength, arrObj, nullptr, lenRes, lenExc) || lenExc || !lenRes || !ReadBoxedInt32(lenRes, lenI32) || lenI32 < 0) {
            return false;
        }
        len = static_cast<uint32_t>(lenI32);
    }

    if (len > kMaxArrayItems) {
        len = kMaxArrayItems;
    }
    outItems.reserve(len);

    if (gotLen) {
        for (uint32_t i = 0; i < len; ++i) {
            void* elem = nullptr;
            if (!SafeReadIl2CppArrayElementRaw(arrObj, i, &elem)) {
                return false;
            }
            outItems.push_back(elem);
        }
        return true;
    }

    for (uint32_t i = 0; i < len; ++i) {
        int32_t idx = static_cast<int32_t>(i);
        void* args[1] = {&idx};
        void* res = nullptr;
        void* exc = nullptr;
        if (!SafeRuntimeInvoke(mGetValue, arrObj, args, res, exc) || exc) {
            return false;
        }
        outItems.push_back(res);
    }
    return true;
}

} // namespace afu::il2cpp
