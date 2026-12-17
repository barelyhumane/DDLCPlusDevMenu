// DDLC+ scoped LoadLibraryW launcher.
// Build as x64. It refuses to target a process unless the executable directory
// contains Doki Doki Literature Club Plus_Data.

#define UNICODE
#define _UNICODE
#include <windows.h>
#include <shellapi.h>
#include <tlhelp32.h>
#include <filesystem>
#include <iostream>
#include <string>
#include <vector>

namespace fs = std::filesystem;

static fs::path LoaderDirectory()
{
    wchar_t path[MAX_PATH * 4]{};
    HMODULE self = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, reinterpret_cast<LPCWSTR>(&LoaderDirectory), &self);
    DWORD length = GetModuleFileNameW(self, path, static_cast<DWORD>(std::size(path)));
    fs::path full(std::wstring(path, length));
    return full.parent_path();
}

static bool IsDdlcPlusRoot(const fs::path& exePath)
{
    const std::wstring exeName = exePath.filename().wstring();
    if (_wcsicmp(exeName.c_str(), L"Doki Doki Literature Club Plus.exe") != 0 &&
        _wcsicmp(exeName.c_str(), L"DDLC.exe") != 0)
        return false;

    return fs::is_directory(exePath.parent_path() / L"Doki Doki Literature Club Plus_Data");
}

static DWORD FindDdlcPlusProcess(fs::path& exePath)
{
    HANDLE snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snapshot == INVALID_HANDLE_VALUE)
        return 0;

    PROCESSENTRY32W entry{};
    entry.dwSize = sizeof(entry);
    DWORD result = 0;

    if (Process32FirstW(snapshot, &entry))
    {
        do
        {
            if (_wcsicmp(entry.szExeFile, L"Doki Doki Literature Club Plus.exe") != 0 &&
                _wcsicmp(entry.szExeFile, L"DDLC.exe") != 0)
                continue;

            HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, entry.th32ProcessID);
            if (!process)
                continue;

            wchar_t buffer[32768]{};
            DWORD length = static_cast<DWORD>(std::size(buffer));
            if (QueryFullProcessImageNameW(process, 0, buffer, &length))
            {
                fs::path candidate(std::wstring(buffer, length));
                if (IsDdlcPlusRoot(candidate))
                {
                    exePath = candidate;
                    result = entry.th32ProcessID;
                    CloseHandle(process);
                    break;
                }
            }
            CloseHandle(process);
        } while (Process32NextW(snapshot, &entry));
    }

    CloseHandle(snapshot);
    return result;
}

static bool LaunchDdlcPlus(const fs::path& gameExe)
{
    (void)gameExe;
    // Launch through Steam so DDLC+'s Steamworks.NET initialization succeeds.
    // Directly starting the EXE leaves SteamAPI_Init() unavailable and the
    // game's LauncherMain remains on a black LauncherScene.
    HINSTANCE result = ShellExecuteW(
        nullptr, L"open", L"steam://rungameid/1388880", nullptr, nullptr, SW_SHOWNORMAL);
    if (reinterpret_cast<INT_PTR>(result) <= 32)
    {
        std::wcerr << L"Could not start DDLC+ through Steam: " << reinterpret_cast<INT_PTR>(result) << L"\n";
        return false;
    }
    return true;
}

static bool InjectLoadLibraryW(DWORD pid, const fs::path& dllPath)
{
    HANDLE process = OpenProcess(
        PROCESS_CREATE_THREAD | PROCESS_QUERY_INFORMATION |
        PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ,
        FALSE, pid);
    if (!process)
    {
        std::wcerr << L"OpenProcess failed: " << GetLastError() << L"\n";
        return false;
    }

    const std::wstring absolute = fs::absolute(dllPath).wstring();
    const SIZE_T bytes = (absolute.size() + 1) * sizeof(wchar_t);
    void* remote = VirtualAllocEx(process, nullptr, bytes, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    if (!remote)
    {
        std::wcerr << L"VirtualAllocEx failed: " << GetLastError() << L"\n";
        CloseHandle(process);
        return false;
    }

    SIZE_T written = 0;
    const bool wrote = WriteProcessMemory(process, remote, absolute.c_str(), bytes, &written) && written == bytes;
    if (!wrote)
    {
        std::wcerr << L"WriteProcessMemory failed: " << GetLastError() << L"\n";
        VirtualFreeEx(process, remote, 0, MEM_RELEASE);
        CloseHandle(process);
        return false;
    }

    HMODULE kernel = GetModuleHandleW(L"kernel32.dll");
    auto loadLibrary = reinterpret_cast<LPTHREAD_START_ROUTINE>(GetProcAddress(kernel, "LoadLibraryW"));
    HANDLE thread = CreateRemoteThread(process, nullptr, 0, loadLibrary, remote, 0, nullptr);
    if (!thread)
    {
        std::wcerr << L"CreateRemoteThread failed: " << GetLastError() << L"\n";
        VirtualFreeEx(process, remote, 0, MEM_RELEASE);
        CloseHandle(process);
        return false;
    }

    // If the thread is still running after the timeout, freeing the path buffer under it
    // can crash the game, so leak the 1 KB instead.
    const DWORD waited = WaitForSingleObject(thread, 15000);
    if (waited != WAIT_OBJECT_0)
    {
        std::wcerr << L"LoadLibraryW did not finish within 15 seconds.\n";
        CloseHandle(thread);
        CloseHandle(process);
        return false;
    }
    DWORD exitCode = 0;
    GetExitCodeThread(thread, &exitCode);
    CloseHandle(thread);
    VirtualFreeEx(process, remote, 0, MEM_RELEASE);
    CloseHandle(process);

    if (exitCode == 0)
    {
        std::wcerr << L"LoadLibraryW returned null.\n";
        return false;
    }

    return true;
}

int wmain(int argc, wchar_t** argv)
{
    fs::path loaderDir = LoaderDirectory();
    fs::path dllPath = argc >= 2 ? fs::absolute(argv[1]) : loaderDir / L"DDLCPlusBootstrap.dll";
    if (!fs::is_regular_file(dllPath) || _wcsicmp(dllPath.extension().c_str(), L".dll") != 0)
    {
        std::wcerr << L"Bootstrap DLL not found: " << dllPath << L"\n";
        std::wcerr << L"Put DDLCPlusBootstrap.dll beside this loader, or pass its full path.\n";
        std::wcerr << L"Press Enter to close.\n";
        std::wstring ignored;
        std::getline(std::wcin, ignored);
        return 3;
    }

    fs::path gamePath;
    DWORD pid = FindDdlcPlusProcess(gamePath);
    if (pid == 0)
    {
        gamePath = loaderDir / L"Doki Doki Literature Club Plus.exe";
        if (!IsDdlcPlusRoot(gamePath))
        {
            std::wcerr << L"DDLC+ was not found beside this loader: " << gamePath << L"\n";
            std::wcerr << L"Place the loader in the DDLC+ game folder.\n";
            std::wcerr << L"Press Enter to close.\n";
            std::wstring ignored;
            std::getline(std::wcin, ignored);
            return 4;
        }

        std::wcout << L"Starting DDLC+...\n";
        if (!LaunchDdlcPlus(gamePath))
        {
            std::wcerr << L"Press Enter to close.\n";
            std::wstring ignored;
            std::getline(std::wcin, ignored);
            return 5;
        }

        for (int attempt = 0; attempt < 120 && pid == 0; ++attempt)
        {
            Sleep(500);
            pid = FindDdlcPlusProcess(gamePath);
        }
        if (pid == 0)
        {
            std::wcerr << L"DDLC+ did not become ready within 60 seconds.\n";
            std::wcerr << L"Press Enter to close.\n";
            std::wstring ignored;
            std::getline(std::wcin, ignored);
            return 6;
        }
    }

    // Raw path comparison failed on case/slash differences ("Program Files (x86)" vs
    // "program files (x86)"); compare the actual directories instead.
    std::error_code sameDirError;
    if (!fs::equivalent(dllPath.parent_path(), gamePath.parent_path(), sameDirError) || sameDirError)
    {
        std::wcerr << L"The bootstrap DLL must be next to the running DDLC+ executable.\n";
        std::wcerr << L"Press Enter to close.\n";
        std::wstring ignored;
        std::getline(std::wcin, ignored);
        return 7;
    }

    std::wcout << L"Target: " << gamePath << L" (PID " << pid << L")\n";
    if (!InjectLoadLibraryW(pid, dllPath))
    {
        std::wcerr << L"Injection failed. Press Enter to close.\n";
        std::wstring ignored;
        std::getline(std::wcin, ignored);
        return 8;
    }

    std::wcout << L"Developer menu loaded. Press F8 in DDLC+.\n";
    return 0;
}
