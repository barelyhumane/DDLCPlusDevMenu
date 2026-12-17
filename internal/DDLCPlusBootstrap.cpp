// Unity Mono bootstrap loaded by LoadLibraryInjector.cpp.
// It loads the managed DDLCPlusDevMenu.dll from the game's Managed folder and
// invokes DDLCPlusDevMenu.Mod.Start(). The exported Mono ABI is resolved at
// runtime because Unity versions ship different Mono library locations.

#include <windows.h>
#include <string>
#include <thread>
#include <fstream>

struct MonoDomain;
struct MonoAssembly;
struct MonoImage;
struct MonoClass;
struct MonoMethod;
struct MonoThread;
struct MonoObject;

using mono_get_root_domain_t = MonoDomain* (*)();
using mono_thread_attach_t = MonoThread* (*)(MonoDomain*);
using mono_domain_assembly_open_t = MonoAssembly* (*)(MonoDomain*, const char*);
using mono_assembly_get_image_t = MonoImage* (*)(MonoAssembly*);
using mono_class_from_name_t = MonoClass* (*)(MonoImage*, const char*, const char*);
using mono_class_get_method_from_name_t = MonoMethod* (*)(MonoClass*, const char*, int);
using mono_runtime_invoke_t = MonoObject* (*)(MonoMethod*, void*, void**, MonoObject**);

static HMODULE FindMono()
{
    const wchar_t* names[] = {
        L"mono-2.0-bdwgc.dll",
        L"mono-2.0-sgen.dll",
        L"mono.dll"
    };

    for (const wchar_t* name : names)
    {
        if (HMODULE module = GetModuleHandleW(name))
            return module;
    }
    return nullptr;
}

static std::string Utf8(const std::wstring& value)
{
    if (value.empty())
        return {};

    int bytes = WideCharToMultiByte(CP_UTF8, 0, value.data(), static_cast<int>(value.size()), nullptr, 0, nullptr, nullptr);
    std::string result(bytes, '\0');
    WideCharToMultiByte(CP_UTF8, 0, value.data(), static_cast<int>(value.size()), result.data(), bytes, nullptr, nullptr);
    return result;
}

static std::wstring ModuleDirectory()
{
    HMODULE self = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, reinterpret_cast<LPCWSTR>(&ModuleDirectory), &self);

    wchar_t path[MAX_PATH * 4]{};
    DWORD length = GetModuleFileNameW(self, path, static_cast<DWORD>(std::size(path)));
    std::wstring full(path, length);
    const std::size_t slash = full.find_last_of(L"\\/");
    return slash == std::wstring::npos ? L"." : full.substr(0, slash);
}

static void Log(const std::wstring& line)
{
    // Failures used to be silent (bare "return"), which made "nothing happens" undiagnosable.
    std::wofstream file(ModuleDirectory() + L"\\DDLCPlusBootstrap.log", std::ios::app);
    if (file)
        file << line << L"\n";
}

static void Bootstrap()
{
    MonoDomain* domain = nullptr;
    HMODULE mono = nullptr;

    for (int attempt = 0; attempt < 120 && !domain; ++attempt)
    {
        mono = FindMono();
        if (mono)
        {
            auto getRoot = reinterpret_cast<mono_get_root_domain_t>(GetProcAddress(mono, "mono_get_root_domain"));
            if (getRoot)
                domain = getRoot();
        }
        if (!domain)
            Sleep(500);
    }

    if (!mono || !domain)
    {
        Log(L"Mono runtime was not found within 60 seconds.");
        return;
    }

    auto attach = reinterpret_cast<mono_thread_attach_t>(GetProcAddress(mono, "mono_thread_attach"));
    auto openAssembly = reinterpret_cast<mono_domain_assembly_open_t>(GetProcAddress(mono, "mono_domain_assembly_open"));
    auto getImage = reinterpret_cast<mono_assembly_get_image_t>(GetProcAddress(mono, "mono_assembly_get_image"));
    auto fromName = reinterpret_cast<mono_class_from_name_t>(GetProcAddress(mono, "mono_class_from_name"));
    auto getMethod = reinterpret_cast<mono_class_get_method_from_name_t>(GetProcAddress(mono, "mono_class_get_method_from_name"));
    auto invoke = reinterpret_cast<mono_runtime_invoke_t>(GetProcAddress(mono, "mono_runtime_invoke"));

    if (!attach || !openAssembly || !getImage || !fromName || !getMethod || !invoke)
    {
        Log(L"One or more Mono exports could not be resolved.");
        return;
    }

    attach(domain);

    // The loader may attach while Unity is still in MonoManager
    // ReloadAssembly. Do not touch UnityEngine objects from the bootstrap
    // thread until the initial launcher boot has had time to finish.
    Sleep(4000);

    const std::wstring gameRoot = ModuleDirectory();
    const std::wstring managedPath = gameRoot + L"\\Doki Doki Literature Club Plus_Data\\Managed\\DDLCPlusDevMenu.dll";
    const std::string managedPathUtf8 = Utf8(managedPath);

    MonoAssembly* assembly = openAssembly(domain, managedPathUtf8.c_str());
    if (!assembly)
    {
        Log(L"Could not open " + managedPath);
        return;
    }

    MonoImage* image = getImage(assembly);
    MonoClass* entryClass = fromName(image, "DDLCPlusDevMenu", "Mod");
    MonoMethod* start = entryClass ? getMethod(entryClass, "Start", 0) : nullptr;
    if (!start)
    {
        Log(L"DDLCPlusDevMenu.Mod.Start() was not found in the managed DLL.");
        return;
    }

    // Pass an exception out-pointer: an unhandled managed exception here used to
    // take the whole game process down.
    MonoObject* exception = nullptr;
    invoke(start, nullptr, nullptr, &exception);
    Log(exception ? L"Mod.Start() threw a managed exception (see Player.log)." : L"Mod.Start() completed.");
}

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        DisableThreadLibraryCalls(module);
        std::thread(Bootstrap).detach();
    }
    return TRUE;
}
