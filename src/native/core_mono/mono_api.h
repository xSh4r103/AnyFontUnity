#pragma once

#include <windows.h>
#include <cstdint>
#include <initializer_list>
#include <string>
#include <vector>

namespace afu::mono {

struct MonoApi {
    using get_root_domain_t = void* (__cdecl*)();
    using domain_get_t = void* (__cdecl*)();
    using jit_init_t = void* (__cdecl*)(const char* file);
    using jit_init_version_t = void* (__cdecl*)(const char* root_domain_name, const char* runtime_version);
    using assembly_foreach_t = void (__cdecl*)(void (__cdecl* func)(void* assembly, void* user_data), void* user_data);
    using assembly_get_image_t = void* (__cdecl*)(void* assembly);
    using image_get_name_t = const char* (__cdecl*)(void* image);
    using class_from_name_t = void* (__cdecl*)(void* image, const char* name_space, const char* name);
    using class_get_name_t = const char* (__cdecl*)(void* klass);
    using class_get_namespace_t = const char* (__cdecl*)(void* klass);
    using class_get_parent_t = void* (__cdecl*)(void* klass);
    using class_is_subclass_of_t = int (__cdecl*)(void* klass, void* klassc, int check_interfaces);
    using class_get_field_from_name_t = void* (__cdecl*)(void* klass, const char* name);
    using field_get_value_t = void (__cdecl*)(void* obj, void* field, void* value);
    using field_set_value_t = void (__cdecl*)(void* obj, void* field, void* value);
    using class_get_method_from_name_t = void* (__cdecl*)(void* klass, const char* name, int param_count);
    using class_get_methods_t = void* (__cdecl*)(void* klass, void** iter);
    using method_get_name_t = const char* (__cdecl*)(void* method);
    using method_signature_t = void* (__cdecl*)(void* method);
    using signature_get_param_count_t = uint32_t (__cdecl*)(void* sig);
    using signature_get_params_t = void* (__cdecl*)(void* sig, void** iter);
    using signature_get_return_type_t = void* (__cdecl*)(void* sig);
    using class_from_mono_type_t = void* (__cdecl*)(void* type);
    using type_get_class_t = void* (__cdecl*)(void* type);
    using class_vtable_t = void* (__cdecl*)(void* domain, void* klass);
    using runtime_class_init_t = void (__cdecl*)(void* vtable);
    using runtime_object_init_t = void (__cdecl*)(void* obj);
    using compile_method_t = void* (__cdecl*)(void* method);
    using runtime_invoke_t = void* (__cdecl*)(void* method, void* obj, void** params, void** exc);
    using object_new_t = void* (__cdecl*)(void* domain, void* klass);
    using string_new_t = void* (__cdecl*)(void* domain, const char* text);
    using string_chars_t = const wchar_t* (__cdecl*)(void* str);
    using string_length_t = int32_t (__cdecl*)(void* str);
    using thread_attach_t = void* (__cdecl*)(void* domain);
    using thread_detach_t = void (__cdecl*)(void* thread);
    using object_get_class_t = void* (__cdecl*)(void* obj);
    using object_unbox_t = void* (__cdecl*)(void* obj);
    using object_to_string_t = void* (__cdecl*)(void* obj, void** exc);
    using gchandle_new_t = uint32_t (__cdecl*)(void* obj, int pinned);
    using value_box_t = void* (__cdecl*)(void* domain, void* klass, void* val);
    using lookup_internal_call_t = void* (__cdecl*)(void* method);
    using array_new_t = void* (__cdecl*)(void* domain, void* eclass, uintptr_t n);
    using array_addr_with_size_t = char* (__cdecl*)(void* array, int size, uintptr_t idx);
    using array_length_t = uintptr_t (__cdecl*)(void* array);
    using class_get_type_t = void* (__cdecl*)(void* klass);
    using type_get_object_t = void* (__cdecl*)(void* domain, void* type);

    HMODULE monoModule = nullptr;
    uintptr_t moduleBase = 0;
    uintptr_t moduleEnd = 0;
    std::string runtimeDllName;

    get_root_domain_t get_root_domain = nullptr;
    domain_get_t domain_get = nullptr;
    jit_init_t jit_init = nullptr;
    jit_init_version_t jit_init_version = nullptr;
    assembly_foreach_t assembly_foreach = nullptr;
    assembly_get_image_t assembly_get_image = nullptr;
    image_get_name_t image_get_name = nullptr;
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
    method_signature_t method_signature = nullptr;
    signature_get_param_count_t signature_get_param_count = nullptr;
    signature_get_params_t signature_get_params = nullptr;
    signature_get_return_type_t signature_get_return_type = nullptr;
    class_from_mono_type_t class_from_mono_type = nullptr;
    type_get_class_t type_get_class = nullptr;
    class_vtable_t class_vtable = nullptr;
    runtime_class_init_t runtime_class_init = nullptr;
    runtime_object_init_t runtime_object_init = nullptr;
    compile_method_t compile_method = nullptr;
    runtime_invoke_t runtime_invoke = nullptr;
    object_new_t object_new = nullptr;
    string_new_t string_new = nullptr;
    string_chars_t string_chars = nullptr;
    string_length_t string_length = nullptr;
    thread_attach_t thread_attach = nullptr;
    thread_detach_t thread_detach = nullptr;
    object_get_class_t object_get_class = nullptr;
    object_unbox_t object_unbox = nullptr;
    object_to_string_t object_to_string = nullptr;
    gchandle_new_t gchandle_new = nullptr;
    value_box_t value_box = nullptr;
    lookup_internal_call_t lookup_internal_call = nullptr;
    array_new_t array_new = nullptr;
    array_addr_with_size_t array_addr_with_size = nullptr;
    array_length_t array_length = nullptr;
    class_get_type_t class_get_type = nullptr;
    type_get_object_t type_get_object = nullptr;

    bool Resolve(HMODULE hMonoModule, std::string dllName, std::string& outMissingRequired);

    void* GetRootDomain() const;
    void* SafeThreadAttach(void* domain, uint32_t* outSehCode = nullptr) const;
    void SafeThreadDetach(void* thread) const;
    std::vector<void*> CollectLoadedImages() const;
    void* FindClass(const std::vector<const char*>& namespaces, const char* className) const;
    void* FindMethod(void* klass, const char* methodName, int argCount) const;
    void* FindMethodBySignature(void* klass, const char* methodName, int argCount, const char* firstParamClassName) const;
    void* FindMethodByParamTypes(void* klass, const char* methodName, std::initializer_list<const char*> paramClassNames) const;
    const char* GetParamClassName(void* method, uint32_t paramIndex) const;
    int GetMethodParamCount(void* method) const;
    void* GetMethodReturnClass(void* method) const;
    bool IsInstanceOf(void* obj, void* targetClass) const;
    void* SafeCompileMethod(void* method) const;

    void* SafeClassFromType(void* monoType) const;
    void* SafeObjectNew(void* domain, void* klass, bool runDefaultCtor = false) const;
    bool SafeInvokeIcall2(void* fnPtr, void* arg0, void* arg1) const;
    bool SafeRuntimeInvoke(void* method, void* instance, void** params, void*& outResult, void*& outExc) const;
    void* ReadObjectFieldPtr(void* obj, const char* fieldName) const;
    bool WriteObjectFieldPtr(void* obj, const char* fieldName, void* value) const;
    bool ReadObjectFieldFloat(void* obj, const char* fieldName, float& outVal) const;
    bool WriteObjectFieldValue(void* obj, const char* fieldName, const void* valuePtr) const;
    void* CreateManagedByteArray(void* domain, const uint8_t* data, size_t length) const;
    void* GetSystemTypeObject(void* domain, void* klass) const;
    bool ReadManagedObjectArray(void* arrObj, std::vector<void*>& outItems) const;
    void* NewStringUtf8(void* domain, const std::string& utf8) const;
    void PinObject(void* obj) const;
    std::string FormatException(void* exc) const;
    std::string ReadMonoStringUtf8(void* strObj) const;
    std::string GetObjectClassNamespace(void* obj) const;
    std::string GetObjectClassName(void* obj) const;
    bool ReadBoxedBool(void* boxedObj, bool& outVal) const;
    bool ReadBoxedInt32(void* boxedObj, int32_t& outVal) const;
    bool ReadBoxedNumberAsFloat(void* boxedObj, float& outVal) const;
};

} // namespace afu::mono
