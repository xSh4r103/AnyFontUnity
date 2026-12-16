#include "mono_api.h"
#include "afu_utf8.h"

#include <cstring>

namespace afu::mono {

namespace {

constexpr size_t kMaxCollectedAssemblies = 1024;

struct AssemblyCollector {
    void* items[kMaxCollectedAssemblies]{};
    size_t count = 0;
};

void __cdecl OnAssemblyCallback(void* assembly, void* userData) {
    auto* col = reinterpret_cast<AssemblyCollector*>(userData);
    if (col && assembly && col->count < kMaxCollectedAssemblies) {
        col->items[col->count++] = assembly;
    }
}

bool IsExecutableProtection(DWORD protect) {
    DWORD baseProt = protect & 0xFF;
    return baseProt == PAGE_EXECUTE ||
           baseProt == PAGE_EXECUTE_READ ||
           baseProt == PAGE_EXECUTE_READWRITE ||
           baseProt == PAGE_EXECUTE_WRITECOPY;
}

bool SafeGetRootDomainRaw(MonoApi::get_root_domain_t fn, void** outDomain) {
    *outDomain = nullptr;
    if (!fn) {
        return false;
    }
    __try {
        *outDomain = fn();
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outDomain = nullptr;
        return false;
    }
}

bool SafeDomainGetRaw(MonoApi::domain_get_t fn, void** outDomain) {
    *outDomain = nullptr;
    if (!fn) {
        return false;
    }
    __try {
        *outDomain = fn();
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outDomain = nullptr;
        return false;
    }
}

bool SafeThreadAttachRaw(MonoApi::thread_attach_t fn, void* domain, void** outThread, uint32_t* outSehCode) {
    *outThread = nullptr;
    if (outSehCode) {
        *outSehCode = 0;
    }
    if (!fn || !domain) {
        return false;
    }
    __try {
        *outThread = fn(domain);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outThread = nullptr;
        if (outSehCode) {
            *outSehCode = GetExceptionCode();
        }
        return false;
    }
}

bool SafeThreadDetachRaw(MonoApi::thread_detach_t fn, void* thread) {
    if (!fn || !thread) {
        return false;
    }
    __try {
        fn(thread);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

bool SafeAssemblyForEachRaw(MonoApi::assembly_foreach_t fn, AssemblyCollector* outCol) {
    if (!fn || !outCol) {
        return false;
    }
    outCol->count = 0;
    __try {
        fn(&OnAssemblyCallback, outCol);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        outCol->count = 0;
        return false;
    }
}

bool SafeClassFromNameRaw(
    MonoApi::class_from_name_t fn,
    void* image,
    const char* ns,
    const char* name,
    void** outClass) {
    *outClass = nullptr;
    __try {
        *outClass = fn(image, ns, name);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outClass = nullptr;
        return false;
    }
}

bool SafeCompileMethodRaw(MonoApi::compile_method_t fn, void* method, void** outPtr) {
    *outPtr = nullptr;
    __try {
        *outPtr = fn(method);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outPtr = nullptr;
        return false;
    }
}

bool SafeInvokeRaw(
    MonoApi::runtime_invoke_t invokeFn,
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
        *outResult = nullptr;
        *outExc = nullptr;
        *outSehFault = true;
        return false;
    }
}

bool SafeFieldGetValueRaw(MonoApi::field_get_value_t fn, void* obj, void* field, void** outPtr) {
    *outPtr = nullptr;
    __try {
        fn(obj, field, outPtr);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outPtr = nullptr;
        return false;
    }
}

bool SafeFieldSetValueRaw(MonoApi::field_set_value_t fn, void* obj, void* field, void* val) {
    __try {
        fn(obj, field, val);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

bool SafeClassFromTypeRaw(MonoApi::class_from_mono_type_t fn, void* type, void** outClass) {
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
    MonoApi::class_vtable_t vtableFn,
    MonoApi::runtime_class_init_t initFn,
    MonoApi::object_new_t newFn,
    MonoApi::runtime_object_init_t objInitFn,
    void* domain,
    void* klass,
    bool runDefaultCtor,
    void** outObj) {
    *outObj = nullptr;
    __try {
        if (vtableFn && initFn) {
            if (void* vt = vtableFn(domain, klass)) {
                initFn(vt);
            }
        }
        *outObj = newFn(domain, klass);
        if (*outObj && runDefaultCtor && objInitFn) {
            objInitFn(*outObj);
        }
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outObj = nullptr;
        return false;
    }
}

bool SafeInvokeIcall2Raw(void* fnPtr, void* a0, void* a1) {
    using Icall2_t = void (__cdecl*)(void*, void*);
    auto fn = reinterpret_cast<Icall2_t>(fnPtr);
    __try {
        fn(a0, a1);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

bool SafeIsInstanceOfRaw(
    MonoApi::object_get_class_t getClassFn,
    MonoApi::class_is_subclass_of_t isSubFn,
    MonoApi::class_get_parent_t getParentFn,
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
            return isSubFn(objClass, targetClass, 0) != 0;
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

bool SafeObjectToStringRaw(
    MonoApi::object_to_string_t fn,
    void* obj,
    void** outStrObj) {
    *outStrObj = nullptr;
    __try {
        void* innerExc = nullptr;
        *outStrObj = fn(obj, &innerExc);
        return !innerExc && (*outStrObj != nullptr);
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outStrObj = nullptr;
        return false;
    }
}

bool SafeReadStringCharsRaw(
    MonoApi::string_length_t lenFn,
    MonoApi::string_chars_t charsFn,
    void* strObj,
    int32_t* outLen,
    const wchar_t** outChars) {
    *outLen = 0;
    *outChars = nullptr;
    __try {
        if (lenFn && charsFn) {
            *outLen = lenFn(strObj);
            *outChars = charsFn(strObj);
            return true;
        }
        constexpr size_t kLenOffset = sizeof(void*) * 2;
        constexpr size_t kCharsOffset = kLenOffset + 4;
        *outLen = *reinterpret_cast<const int32_t*>(reinterpret_cast<const char*>(strObj) + kLenOffset);
        *outChars = reinterpret_cast<const wchar_t*>(reinterpret_cast<const char*>(strObj) + kCharsOffset);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outLen = 0;
        *outChars = nullptr;
        return false;
    }
}

bool SafeUnboxInt32Raw(MonoApi::object_unbox_t unboxFn, void* boxedObj, int32_t* outVal) {
    *outVal = 0;
    __try {
        void* raw = unboxFn(boxedObj);
        if (!raw) return false;
        *outVal = *reinterpret_cast<const int32_t*>(raw);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outVal = 0;
        return false;
    }
}

bool SafeUnboxBoolRaw(MonoApi::object_unbox_t unboxFn, void* boxedObj, bool* outVal) {
    *outVal = false;
    __try {
        void* raw = unboxFn(boxedObj);
        if (!raw) return false;
        *outVal = (*reinterpret_cast<const uint8_t*>(raw) != 0);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outVal = false;
        return false;
    }
}

bool SafeUnboxBytesRaw(MonoApi::object_unbox_t unboxFn, void* boxedObj, void* dstBuf, size_t byteCount) {
    __try {
        void* raw = unboxFn(boxedObj);
        if (!raw) return false;
        std::memcpy(dstBuf, raw, byteCount);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

bool SafeFieldGetFloatRaw(MonoApi::field_get_value_t fn, void* obj, void* field, float* outVal) {
    *outVal = 0.0f;
    __try {
        fn(obj, field, outVal);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outVal = 0.0f;
        return false;
    }
}

bool SafeCopyMonoArrayBytesRaw(
    MonoApi::array_addr_with_size_t addrFn,
    void* arr,
    const uint8_t* data,
    size_t length) {
    __try {
        char* dst = addrFn
                        ? addrFn(arr, 1, 0)
                        : (reinterpret_cast<char*>(arr) + sizeof(void*) * 4);
        if (!dst) {
            return false;
        }
        std::memcpy(dst, data, length);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

bool SafeGetSystemTypeRaw(
    MonoApi::class_get_type_t getTypeFn,
    MonoApi::type_get_object_t getObjFn,
    void* domain,
    void* klass,
    void** outTypeObj) {
    *outTypeObj = nullptr;
    if (!getTypeFn || !getObjFn || !domain || !klass) {
        return false;
    }
    __try {
        void* monoType = getTypeFn(klass);
        if (!monoType) {
            return false;
        }
        *outTypeObj = getObjFn(domain, monoType);
        return *outTypeObj != nullptr;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outTypeObj = nullptr;
        return false;
    }
}

bool SafeReadMonoArrayElementRaw(
    MonoApi::array_addr_with_size_t addrFn,
    void* arrObj,
    size_t index,
    void** outElem) {
    *outElem = nullptr;
    __try {
        char* elemPtr = addrFn
                            ? addrFn(arrObj, static_cast<int>(sizeof(void*)), index)
                            : (reinterpret_cast<char*>(arrObj) + sizeof(void*) * 4 + index * sizeof(void*));
        if (!elemPtr) {
            return false;
        }
        *outElem = *reinterpret_cast<void**>(elemPtr);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outElem = nullptr;
        return false;
    }
}

bool SafeReadMonoArrayLengthRaw(MonoApi::array_length_t lenFn, void* arrObj, size_t* outLen) {
    *outLen = 0;
    if (!lenFn || !arrObj) {
        return false;
    }
    __try {
        *outLen = static_cast<size_t>(lenFn(arrObj));
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outLen = 0;
        return false;
    }
}

} // namespace

bool MonoApi::Resolve(HMODULE hMonoModule, std::string dllName, std::string& outMissingRequired) {
    outMissingRequired.clear();
    if (!hMonoModule) {
        outMissingRequired = "Mono module handle is null";
        return false;
    }

    monoModule = hMonoModule;
    runtimeDllName = std::move(dllName);
    moduleBase = reinterpret_cast<uintptr_t>(hMonoModule);
    moduleEnd = moduleBase;

    auto* dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(moduleBase);
    if (dos->e_magic == IMAGE_DOS_SIGNATURE) {
        auto* nt = reinterpret_cast<const IMAGE_NT_HEADERS*>(moduleBase + static_cast<uintptr_t>(dos->e_lfanew));
        if (nt->Signature == IMAGE_NT_SIGNATURE) {
            moduleEnd = moduleBase + static_cast<uintptr_t>(nt->OptionalHeader.SizeOfImage);
        }
    }

    auto load = [hMonoModule](const char* name) -> void* {
        return reinterpret_cast<void*>(GetProcAddress(hMonoModule, name));
    };

    get_root_domain = reinterpret_cast<get_root_domain_t>(load("mono_get_root_domain"));
    domain_get = reinterpret_cast<domain_get_t>(load("mono_domain_get"));
    jit_init = reinterpret_cast<jit_init_t>(load("mono_jit_init"));
    jit_init_version = reinterpret_cast<jit_init_version_t>(load("mono_jit_init_version"));
    assembly_foreach = reinterpret_cast<assembly_foreach_t>(load("mono_assembly_foreach"));
    assembly_get_image = reinterpret_cast<assembly_get_image_t>(load("mono_assembly_get_image"));
    image_get_name = reinterpret_cast<image_get_name_t>(load("mono_image_get_name"));
    class_from_name = reinterpret_cast<class_from_name_t>(load("mono_class_from_name"));
    class_get_name = reinterpret_cast<class_get_name_t>(load("mono_class_get_name"));
    class_get_namespace = reinterpret_cast<class_get_namespace_t>(load("mono_class_get_namespace"));
    class_get_parent = reinterpret_cast<class_get_parent_t>(load("mono_class_get_parent"));
    class_is_subclass_of = reinterpret_cast<class_is_subclass_of_t>(load("mono_class_is_subclass_of"));
    class_get_field_from_name = reinterpret_cast<class_get_field_from_name_t>(load("mono_class_get_field_from_name"));
    field_get_value = reinterpret_cast<field_get_value_t>(load("mono_field_get_value"));
    field_set_value = reinterpret_cast<field_set_value_t>(load("mono_field_set_value"));
    class_get_method_from_name = reinterpret_cast<class_get_method_from_name_t>(load("mono_class_get_method_from_name"));
    class_get_methods = reinterpret_cast<class_get_methods_t>(load("mono_class_get_methods"));
    method_get_name = reinterpret_cast<method_get_name_t>(load("mono_method_get_name"));
    method_signature = reinterpret_cast<method_signature_t>(load("mono_method_signature"));
    signature_get_param_count = reinterpret_cast<signature_get_param_count_t>(load("mono_signature_get_param_count"));
    signature_get_params = reinterpret_cast<signature_get_params_t>(load("mono_signature_get_params"));
    signature_get_return_type = reinterpret_cast<signature_get_return_type_t>(load("mono_signature_get_return_type"));
    class_from_mono_type = reinterpret_cast<class_from_mono_type_t>(load("mono_class_from_mono_type"));
    type_get_class = reinterpret_cast<type_get_class_t>(load("mono_type_get_class"));
    class_vtable = reinterpret_cast<class_vtable_t>(load("mono_class_vtable"));
    runtime_class_init = reinterpret_cast<runtime_class_init_t>(load("mono_runtime_class_init"));
    runtime_object_init = reinterpret_cast<runtime_object_init_t>(load("mono_runtime_object_init"));
    compile_method = reinterpret_cast<compile_method_t>(load("mono_compile_method"));
    runtime_invoke = reinterpret_cast<runtime_invoke_t>(load("mono_runtime_invoke"));
    object_new = reinterpret_cast<object_new_t>(load("mono_object_new"));
    string_new = reinterpret_cast<string_new_t>(load("mono_string_new"));
    string_chars = reinterpret_cast<string_chars_t>(load("mono_string_chars"));
    string_length = reinterpret_cast<string_length_t>(load("mono_string_length"));
    thread_attach = reinterpret_cast<thread_attach_t>(load("mono_thread_attach"));
    thread_detach = reinterpret_cast<thread_detach_t>(load("mono_thread_detach"));
    object_get_class = reinterpret_cast<object_get_class_t>(load("mono_object_get_class"));
    object_unbox = reinterpret_cast<object_unbox_t>(load("mono_object_unbox"));
    object_to_string = reinterpret_cast<object_to_string_t>(load("mono_object_to_string"));
    gchandle_new = reinterpret_cast<gchandle_new_t>(load("mono_gchandle_new"));
    value_box = reinterpret_cast<value_box_t>(load("mono_value_box"));
    lookup_internal_call = reinterpret_cast<lookup_internal_call_t>(load("mono_lookup_internal_call"));
    array_new = reinterpret_cast<array_new_t>(load("mono_array_new"));
    array_addr_with_size = reinterpret_cast<array_addr_with_size_t>(load("mono_array_addr_with_size"));
    array_length = reinterpret_cast<array_length_t>(load("mono_array_length"));
    class_get_type = reinterpret_cast<class_get_type_t>(load("mono_class_get_type"));
    type_get_object = reinterpret_cast<type_get_object_t>(load("mono_type_get_object"));

    auto checkReq = [&outMissingRequired](const void* fn, const char* name) {
        if (!fn) {
            if (!outMissingRequired.empty()) outMissingRequired += ", ";
            outMissingRequired += name;
        }
    };

    if (!get_root_domain && !domain_get) {
        checkReq(nullptr, "mono_get_root_domain/mono_domain_get");
    }
    checkReq(reinterpret_cast<const void*>(assembly_foreach), "mono_assembly_foreach");
    checkReq(reinterpret_cast<const void*>(assembly_get_image), "mono_assembly_get_image");
    checkReq(reinterpret_cast<const void*>(class_from_name), "mono_class_from_name");
    checkReq(reinterpret_cast<const void*>(class_get_method_from_name), "mono_class_get_method_from_name");
    checkReq(reinterpret_cast<const void*>(compile_method), "mono_compile_method");
    checkReq(reinterpret_cast<const void*>(runtime_invoke), "mono_runtime_invoke");
    checkReq(reinterpret_cast<const void*>(thread_attach), "mono_thread_attach");

    return outMissingRequired.empty();
}

void* MonoApi::GetRootDomain() const {
    if (get_root_domain) {
        void* dom = nullptr;
        if (SafeGetRootDomainRaw(get_root_domain, &dom) && dom) {
            return dom;
        }
        return nullptr;
    }
    if (domain_get) {
        void* dom = nullptr;
        if (SafeDomainGetRaw(domain_get, &dom) && dom) {
            return dom;
        }
    }
    return nullptr;
}

void* MonoApi::SafeThreadAttach(void* domain, uint32_t* outSehCode) const {
    void* thread = nullptr;
    if (SafeThreadAttachRaw(thread_attach, domain, &thread, outSehCode)) {
        return thread;
    }
    return nullptr;
}

void MonoApi::SafeThreadDetach(void* thread) const {
    (void)SafeThreadDetachRaw(thread_detach, thread);
}

std::vector<void*> MonoApi::CollectLoadedImages() const {
    std::vector<void*> images;
    if (!assembly_foreach || !assembly_get_image) {
        return images;
    }

    AssemblyCollector col;
    if (!SafeAssemblyForEachRaw(assembly_foreach, &col) || col.count == 0) {
        return images;
    }

    images.reserve(col.count);
    for (size_t i = 0; i < col.count; ++i) {
        void* img = assembly_get_image(col.items[i]);
        if (img) {
            images.push_back(img);
        }
    }
    return images;
}

void* MonoApi::FindClass(const std::vector<const char*>& namespaces, const char* className) const {
    if (!class_from_name || !className) {
        return nullptr;
    }

    std::vector<void*> images = CollectLoadedImages();
    if (images.empty()) {
        return nullptr;
    }

    for (const char* ns : namespaces) {
        if (!ns) continue;
        for (void* img : images) {
            void* klass = nullptr;
            if (SafeClassFromNameRaw(class_from_name, img, ns, className, &klass) && klass) {
                return klass;
            }
        }
    }
    return nullptr;
}

void* MonoApi::FindMethod(void* klass, const char* methodName, int argCount) const {
    if (!klass || !class_get_method_from_name || !methodName) {
        return nullptr;
    }

    // Walk parent hierarchy explicitly because Mono's mono_class_get_method_from_name
    // only searches the exact class in some versions.
    void* cur = klass;
    while (cur) {
        if (void* m = class_get_method_from_name(cur, methodName, argCount)) {
            return m;
        }
        cur = class_get_parent ? class_get_parent(cur) : nullptr;
    }
    return nullptr;
}

const char* MonoApi::GetParamClassName(void* method, uint32_t paramIndex) const {
    if (!method || !method_signature || !signature_get_params || !class_get_name) {
        return nullptr;
    }

    void* sig = method_signature(method);
    if (!sig) {
        return nullptr;
    }
    if (signature_get_param_count && paramIndex >= signature_get_param_count(sig)) {
        return nullptr;
    }

    void* iter = nullptr;
    void* paramType = nullptr;
    uint32_t idx = 0;
    while ((paramType = signature_get_params(sig, &iter)) != nullptr) {
        if (idx == paramIndex) {
            void* pClass = SafeClassFromType(paramType);
            return pClass ? class_get_name(pClass) : nullptr;
        }
        ++idx;
    }
    return nullptr;
}

int MonoApi::GetMethodParamCount(void* method) const {
    if (!method || !method_signature || !signature_get_param_count) {
        return -1;
    }
    void* sig = method_signature(method);
    if (!sig) {
        return -1;
    }
    return static_cast<int>(signature_get_param_count(sig));
}

void* MonoApi::GetMethodReturnClass(void* method) const {
    if (!method || !method_signature || !signature_get_return_type) {
        return nullptr;
    }
    void* sig = method_signature(method);
    if (!sig) {
        return nullptr;
    }
    void* rType = signature_get_return_type(sig);
    return rType ? SafeClassFromType(rType) : nullptr;
}

void* MonoApi::FindMethodBySignature(void* klass, const char* methodName, int argCount, const char* firstParamClassName) const {
    if (!klass || !methodName) {
        return nullptr;
    }
    if (!class_get_methods || !method_get_name || !method_signature || !signature_get_param_count) {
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
            void* sig = method_signature(method);
            if (!sig) {
                continue;
            }
            if (static_cast<int>(signature_get_param_count(sig)) != argCount) {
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

void* MonoApi::FindMethodByParamTypes(void* klass, const char* methodName, std::initializer_list<const char*> paramClassNames) const {
    int expectedCount = static_cast<int>(paramClassNames.size());
    if (!klass || !methodName) {
        return nullptr;
    }
    if (!class_get_methods || !method_get_name || !method_signature || !signature_get_param_count ||
        !signature_get_params || !class_get_name) {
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
            void* sig = method_signature(method);
            if (!sig || static_cast<int>(signature_get_param_count(sig)) != expectedCount) {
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

bool MonoApi::IsInstanceOf(void* obj, void* targetClass) const {
    return SafeIsInstanceOfRaw(object_get_class, class_is_subclass_of, class_get_parent, obj, targetClass);
}

void* MonoApi::SafeCompileMethod(void* method) const {
    if (!method || !compile_method) {
        return nullptr;
    }
    void* codePtr = nullptr;
    if (!SafeCompileMethodRaw(compile_method, method, &codePtr) || !codePtr) {
        return nullptr;
    }

    MEMORY_BASIC_INFORMATION mbi{};
    if (VirtualQuery(codePtr, &mbi, sizeof(mbi)) == sizeof(mbi)) {
        if (mbi.State == MEM_COMMIT && IsExecutableProtection(mbi.Protect)) {
            return codePtr;
        }
    }
    return nullptr;
}

void* MonoApi::SafeClassFromType(void* monoType) const {
    if (!monoType) {
        return nullptr;
    }
    void* result = nullptr;
    if (class_from_mono_type) {
        if (SafeClassFromTypeRaw(class_from_mono_type, monoType, &result) && result) {
            return result;
        }
    }
    if (type_get_class) {
        if (SafeClassFromTypeRaw(type_get_class, monoType, &result) && result) {
            return result;
        }
    }
    return nullptr;
}

void* MonoApi::SafeObjectNew(void* domain, void* klass, bool runDefaultCtor) const {
    if (!domain || !klass || !object_new) {
        return nullptr;
    }
    void* obj = nullptr;
    if (SafeObjectNewRaw(class_vtable, runtime_class_init, object_new, runtime_object_init, domain, klass, runDefaultCtor, &obj)) {
        return obj;
    }
    return nullptr;
}

bool MonoApi::SafeInvokeIcall2(void* fnPtr, void* arg0, void* arg1) const {
    if (!fnPtr) {
        return false;
    }
    return SafeInvokeIcall2Raw(fnPtr, arg0, arg1);
}

bool MonoApi::SafeRuntimeInvoke(void* method, void* instance, void** params, void*& outResult, void*& outExc) const {
    outResult = nullptr;
    outExc = nullptr;
    if (!runtime_invoke || !method) {
        return false;
    }
    bool sehFault = false;
    bool ok = SafeInvokeRaw(runtime_invoke, method, instance, params, &outResult, &outExc, &sehFault);
    return ok && !sehFault;
}

void* MonoApi::ReadObjectFieldPtr(void* obj, const char* fieldName) const {
    if (reinterpret_cast<uintptr_t>(obj) < 0x10000u || !fieldName || !object_get_class || !class_get_field_from_name || !field_get_value) {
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

bool MonoApi::WriteObjectFieldPtr(void* obj, const char* fieldName, void* value) const {
    if (reinterpret_cast<uintptr_t>(obj) < 0x10000u || !fieldName || !object_get_class || !class_get_field_from_name || !field_set_value) {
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

void* MonoApi::NewStringUtf8(void* domain, const std::string& utf8) const {
    if (!string_new) {
        return nullptr;
    }
    void* targetDomain = domain ? domain : GetRootDomain();
    if (!targetDomain) {
        return nullptr;
    }
    return string_new(targetDomain, utf8.c_str());
}

void MonoApi::PinObject(void* obj) const {
    if (obj && gchandle_new) {
        (void)gchandle_new(obj, 0);
    }
}

std::string MonoApi::FormatException(void* exc) const {
    if (!exc) {
        return {};
    }
    if (object_to_string) {
        void* strObj = nullptr;
        if (SafeObjectToStringRaw(object_to_string, exc, &strObj) && strObj) {
            std::string s = ReadMonoStringUtf8(strObj);
            if (!s.empty()) {
                return s;
            }
        }
    }
    std::string clsName = GetObjectClassName(exc);
    return clsName.empty() ? "MonoException" : clsName;
}

std::string MonoApi::ReadMonoStringUtf8(void* strObj) const {
    if (reinterpret_cast<uintptr_t>(strObj) < 0x10000u) {
        return {};
    }

    int32_t len = 0;
    const wchar_t* chars = nullptr;
    if (!SafeReadStringCharsRaw(string_length, string_chars, strObj, &len, &chars)) {
        return {};
    }
    if (!chars || len <= 0 || len > 16384) {
        return {};
    }

    return afu::WideToUtf8(std::wstring(chars, static_cast<size_t>(len)));
}

std::string MonoApi::GetObjectClassNamespace(void* obj) const {
    if (reinterpret_cast<uintptr_t>(obj) < 0x10000u || !object_get_class || !class_get_namespace) {
        return {};
    }
    void* klass = object_get_class(obj);
    if (!klass) return {};
    const char* ns = class_get_namespace(klass);
    return ns ? std::string(ns) : std::string();
}

std::string MonoApi::GetObjectClassName(void* obj) const {
    if (reinterpret_cast<uintptr_t>(obj) < 0x10000u || !object_get_class || !class_get_name) {
        return {};
    }
    void* klass = object_get_class(obj);
    if (!klass) return {};
    const char* name = class_get_name(klass);
    return name ? std::string(name) : std::string();
}

bool MonoApi::ReadBoxedBool(void* boxedObj, bool& outVal) const {
    outVal = false;
    if (reinterpret_cast<uintptr_t>(boxedObj) < 0x10000u || !object_unbox) {
        return false;
    }
    return SafeUnboxBoolRaw(object_unbox, boxedObj, &outVal);
}

bool MonoApi::ReadBoxedInt32(void* boxedObj, int32_t& outVal) const {
    outVal = 0;
    if (reinterpret_cast<uintptr_t>(boxedObj) < 0x10000u || !object_unbox) {
        return false;
    }
    return SafeUnboxInt32Raw(object_unbox, boxedObj, &outVal);
}

bool MonoApi::ReadBoxedNumberAsFloat(void* boxedObj, float& outVal) const {
    outVal = 0.0f;
    if (reinterpret_cast<uintptr_t>(boxedObj) < 0x10000u || !object_unbox) {
        return false;
    }

    std::string typeName = GetObjectClassName(boxedObj);
    if (typeName == "Single") {
        float v = 0.0f;
        if (!SafeUnboxBytesRaw(object_unbox, boxedObj, &v, sizeof(v))) return false;
        outVal = v;
        return true;
    }
    if (typeName == "Double") {
        double v = 0.0;
        if (!SafeUnboxBytesRaw(object_unbox, boxedObj, &v, sizeof(v))) return false;
        outVal = static_cast<float>(v);
        return true;
    }
    if (typeName == "Int32") {
        int32_t v = 0;
        if (!SafeUnboxBytesRaw(object_unbox, boxedObj, &v, sizeof(v))) return false;
        outVal = static_cast<float>(v);
        return true;
    }
    if (typeName == "UInt32") {
        uint32_t v = 0;
        if (!SafeUnboxBytesRaw(object_unbox, boxedObj, &v, sizeof(v))) return false;
        outVal = static_cast<float>(v);
        return true;
    }
    if (typeName == "Int64") {
        int64_t v = 0;
        if (!SafeUnboxBytesRaw(object_unbox, boxedObj, &v, sizeof(v))) return false;
        outVal = static_cast<float>(v);
        return true;
    }

    float fallbackVal = 0.0f;
    if (!SafeUnboxBytesRaw(object_unbox, boxedObj, &fallbackVal, sizeof(fallbackVal))) {
        return false;
    }
    outVal = fallbackVal;
    return true;
}

bool MonoApi::ReadObjectFieldFloat(void* obj, const char* fieldName, float& outVal) const {
    outVal = 0.0f;
    if (reinterpret_cast<uintptr_t>(obj) < 0x10000u || !fieldName || !object_get_class || !class_get_field_from_name || !field_get_value) {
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

bool MonoApi::WriteObjectFieldValue(void* obj, const char* fieldName, const void* valuePtr) const {
    if (reinterpret_cast<uintptr_t>(obj) < 0x10000u || !fieldName || !valuePtr || !object_get_class || !class_get_field_from_name || !field_set_value) {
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

void* MonoApi::CreateManagedByteArray(void* domain, const uint8_t* data, size_t length) const {
    if (!array_new || (!data && length > 0)) {
        return nullptr;
    }
    void* targetDomain = domain ? domain : GetRootDomain();
    if (!targetDomain) {
        return nullptr;
    }
    void* byteClass = FindClass({"System"}, "Byte");
    if (!byteClass) {
        return nullptr;
    }
    void* arr = array_new(targetDomain, byteClass, static_cast<uintptr_t>(length));
    if (!arr) {
        return nullptr;
    }
    if (length > 0) {
        bool copied = false;
        if (length <= 0x7FFFFFFFu) {
            if (void* marshalClass = FindClass({"System.Runtime.InteropServices"}, "Marshal")) {
                if (void* mCopy = FindMethodByParamTypes(marshalClass, "Copy", {"IntPtr", "Byte[]", "Int32", "Int32"})) {
                    void* srcPtr = const_cast<uint8_t*>(data);
                    int32_t startIdx = 0;
                    int32_t lenI32 = static_cast<int32_t>(length);
                    void* args[4] = {&srcPtr, arr, &startIdx, &lenI32};
                    void* res = nullptr;
                    void* exc = nullptr;
                    if (SafeRuntimeInvoke(mCopy, nullptr, args, res, exc) && !exc) {
                        copied = true;
                    }
                }
            }
        }
        if (!copied && !SafeCopyMonoArrayBytesRaw(array_addr_with_size, arr, data, length)) {
            return nullptr;
        }
    }
    return arr;
}

void* MonoApi::GetSystemTypeObject(void* domain, void* klass) const {
    if (!klass) {
        return nullptr;
    }
    void* targetDomain = domain ? domain : GetRootDomain();
    if (!targetDomain) {
        return nullptr;
    }

    void* typeObj = nullptr;
    if (SafeGetSystemTypeRaw(class_get_type, type_get_object, targetDomain, klass, &typeObj) && typeObj) {
        return typeObj;
    }

    if (class_get_name && class_get_namespace) {
        const char* ns = class_get_namespace(klass);
        const char* name = class_get_name(klass);
        if (name && name[0]) {
            void* sysTypeClass = FindClass({"System"}, "Type");
            void* mGetType = sysTypeClass ? FindMethodBySignature(sysTypeClass, "GetType", 1, "String") : nullptr;
            if (mGetType) {
                std::string fullName = (ns && ns[0]) ? (std::string(ns) + "." + name) : std::string(name);
                const char* candidates[3] = {"", "UnityEngine.CoreModule", "UnityEngine"};
                for (const char* asmName : candidates) {
                    std::string qName = (asmName[0]) ? (fullName + ", " + asmName) : fullName;
                    void* strArg = NewStringUtf8(targetDomain, qName);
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

bool MonoApi::ReadManagedObjectArray(void* arrObj, std::vector<void*>& outItems) const {
    outItems.clear();
    if (reinterpret_cast<uintptr_t>(arrObj) < 0x10000u) {
        return false;
    }

    constexpr size_t kMaxArrayItems = 65536;
    size_t len = 0;
    bool gotLen = SafeReadMonoArrayLengthRaw(array_length, arrObj, &len);

    void* mGetValue = nullptr;
    if (!gotLen) {
        void* sysArrayClass = FindClass({"System"}, "Array");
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
        len = static_cast<size_t>(lenI32);
    }

    if (len > kMaxArrayItems) {
        len = kMaxArrayItems;
    }
    outItems.reserve(len);

    if (gotLen) {
        for (size_t i = 0; i < len; ++i) {
            void* elem = nullptr;
            if (!SafeReadMonoArrayElementRaw(array_addr_with_size, arrObj, i, &elem)) {
                return false;
            }
            outItems.push_back(elem);
        }
        return true;
    }

    for (size_t i = 0; i < len; ++i) {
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

} // namespace afu::mono
