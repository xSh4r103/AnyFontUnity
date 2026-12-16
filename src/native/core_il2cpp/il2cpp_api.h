#pragma once

#include <windows.h>
#include <atomic>
#include <cstdint>
#include <initializer_list>
#include <string>
#include <vector>

namespace afu::il2cpp {

struct Il2CppApi {
    using init_t = int (*)(const char* domain_name);
    using init_utf16_t = int (*)(const wchar_t* domain_name);
    using domain_get_t = void* (*)();
    using domain_get_assemblies_t = void** (*)(void* domain, size_t* size);
    using assembly_get_image_t = void* (*)(void* assembly);
    using image_get_name_t = const char* (*)(void* image);
    using image_get_class_count_t = size_t (*)(void* image);
    using image_get_class_t = void* (*)(void* image, size_t index);
    using class_from_name_t = void* (*)(void* image, const char* namespaze, const char* name);
    using class_get_name_t = const char* (*)(void* klass);
    using class_get_namespace_t = const char* (*)(void* klass);
    using class_get_parent_t = void* (*)(void* klass);
    using class_is_subclass_of_t = bool (*)(void* klass, void* klassc, bool check_interfaces);
    using class_get_field_from_name_t = void* (*)(void* klass, const char* name);
    using field_get_value_t = void (*)(void* obj, void* field, void* value);
    using field_set_value_t = void (*)(void* obj, void* field, void* value);
    using class_get_method_from_name_t = void* (*)(void* klass, const char* name, int argsCount);
    using class_get_methods_t = void* (*)(void* klass, void** iter);
    using method_get_name_t = const char* (*)(void* method);
    using method_get_param_count_t = uint32_t (*)(void* method);
    using method_get_param_t = void* (*)(void* method, uint32_t index);
    using method_get_return_type_t = void* (*)(void* method);
    using class_from_type_t = void* (*)(void* type);
    using runtime_class_init_t = void (*)(void* klass);
    using type_get_class_or_element_class_t = void* (*)(void* type);
    using runtime_invoke_t = void* (*)(void* method, void* obj, void** params, void** exc);
    using object_new_t = void* (*)(void* klass);
    using string_new_t = void* (*)(const char* str);
    using string_chars_t = const wchar_t* (*)(void* str);
    using string_length_t = int32_t (*)(void* str);
    using thread_attach_t = void* (*)(void* domain);
    using thread_detach_t = void (*)(void* thread);
    using object_get_class_t = void* (*)(void* obj);
    using object_unbox_t = void* (*)(void* obj);
    using format_exception_t = void (*)(void* exc, char* message, int message_size);
    using gchandle_new_t = uint32_t (*)(void* obj, bool pinned);
    using resolve_icall_t = void* (*)(const char* name);
    using array_new_t = void* (*)(void* elementTypeInfo, size_t length);
    using array_length_t = uint32_t (*)(void* array);
    using class_get_type_t = const void* (*)(void* klass);
    using type_get_object_t = void* (*)(const void* type);

    HMODULE gameAssembly = nullptr;
    uintptr_t imageBase = 0;
    uintptr_t imageEnd = 0;

    init_t init = nullptr;
    init_utf16_t init_utf16 = nullptr;
    domain_get_t domain_get = nullptr;
    domain_get_assemblies_t domain_get_assemblies = nullptr;
    assembly_get_image_t assembly_get_image = nullptr;
    image_get_name_t image_get_name = nullptr;
    image_get_class_count_t image_get_class_count = nullptr;
    image_get_class_t image_get_class = nullptr;
    class_from_name_t class_from_name = nullptr;
    class_get_name_t class_get_name = nullptr;
    class_get_namespace_t class_get_namespace = nullptr;
    class_get_parent_t class_get_parent = nullptr;
    class_is_subclass_of_t class_is_subclass_of = nullptr;
    class_get_field_from_name_t class_get_field_from_name = nullptr;
    field_get_value_t field_get_value = nullptr;
    field_set_value_t field_set_value = nullptr;
    class_get_method_from_name_t class_get_method_from_name = nullptr;
    class_get_methods_t class_get_methods = nullptr;
    method_get_name_t method_get_name = nullptr;
    method_get_param_count_t method_get_param_count = nullptr;
    method_get_param_t method_get_param = nullptr;
    method_get_return_type_t method_get_return_type = nullptr;
    class_from_type_t class_from_type = nullptr;
    runtime_class_init_t runtime_class_init = nullptr;
    type_get_class_or_element_class_t type_get_class_or_element_class = nullptr;
    runtime_invoke_t runtime_invoke = nullptr;
    object_new_t object_new = nullptr;
    string_new_t string_new = nullptr;
    string_chars_t string_chars = nullptr;
    string_length_t string_length = nullptr;
    thread_attach_t thread_attach = nullptr;
    thread_detach_t thread_detach = nullptr;
    object_get_class_t object_get_class = nullptr;
    object_unbox_t object_unbox = nullptr;
    format_exception_t format_exception = nullptr;
    gchandle_new_t gchandle_new = nullptr;
    resolve_icall_t resolve_icall = nullptr;
    array_new_t array_new = nullptr;
    array_length_t array_length = nullptr;
    class_get_type_t class_get_type = nullptr;
    type_get_object_t type_get_object = nullptr;

    bool Resolve(HMODULE hGameAssembly, std::string& outMissingRequired);

    void* FindClass(void* domain, const std::vector<const char*>& namespaces, const char* className) const;
    void* FindMethod(void* klass, const char* methodName, int argCount) const;
    void* FindMethodBySignature(void* klass, const char* methodName, int argCount, const char* firstParamClassName) const;
    void* FindMethodByParamTypes(void* klass, const char* methodName, std::initializer_list<const char*> paramClassNames) const;
    const char* GetParamClassName(void* method, uint32_t paramIndex) const;
    void* GetMethodReturnClass(void* method) const;
    bool IsInstanceOf(void* obj, void* targetClass) const;
    void* ResolveExecutableMethodPointer(void* methodInfo) const;
    uintptr_t GetRva(void* ptr) const;

    void* SafeClassFromType(void* il2cppType) const;
    void* SafeObjectNew(void* klass) const;
    bool SafeInvokeIcall2(void* fnPtr, void* arg0, void* arg1) const;
    bool SafeRuntimeInvoke(void* method, void* instance, void** params, void*& outResult, void*& outExc) const;
    void* ReadObjectFieldPtr(void* obj, const char* fieldName) const;
    bool WriteObjectFieldPtr(void* obj, const char* fieldName, void* value) const;
    bool ReadObjectFieldFloat(void* obj, const char* fieldName, float& outVal) const;
    bool WriteObjectFieldValue(void* obj, const char* fieldName, const void* valuePtr) const;
    void* CreateManagedByteArray(void* domain, const uint8_t* data, size_t length) const;
    void* GetSystemTypeObject(void* domain, void* klass) const;
    bool ReadManagedObjectArray(void* domain, void* arrObj, std::vector<void*>& outItems) const;
    void* NewStringUtf8(const std::string& utf8) const;
    void PinObject(void* obj) const;
    std::string FormatException(void* exc) const;
    std::string ReadIl2CppStringUtf8(void* strObj) const;
    std::string GetObjectClassNamespace(void* obj) const;
    std::string GetObjectClassName(void* obj) const;
    bool ReadBoxedBool(void* boxedObj, bool& outVal) const;
    bool ReadBoxedInt32(void* boxedObj, int32_t& outVal) const;
    bool ReadBoxedNumberAsFloat(void* boxedObj, float& outVal) const;
};

} // namespace afu::il2cpp
