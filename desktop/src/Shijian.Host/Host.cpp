#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <winrt/Windows.Data.Json.h>
#include <algorithm>
#include <fstream>
#include <string>

namespace {
constexpr UINT Ack = WM_APP + 1, Retire = WM_APP + 2, Bind = WM_APP + 3;
constexpr DWORD QuitAll = 42;
#if defined(SHIJIAN_SMOKE)
constexpr auto ActivateName = L"Shijian.Smoke.Activate";
constexpr auto MutexName = L"Shijian.Smoke.Singleton";
#elif defined(SHIJIAN_TEST)
constexpr auto ActivateName = L"Shijian.Test.Activate";
constexpr auto MutexName = L"Shijian.Test.Singleton";
#else
constexpr auto ActivateName = L"Shijian.Launcher.Activate";
constexpr auto MutexName = L"Shijian.Launcher.Singleton";
#endif
HWND window;
HANDLE child, writer;
DWORD childId;
unsigned pending;
bool retiring, reopen;
UINT registered, binding;
bool leftAlt, rightAlt, chord;
ULONGLONG pressed, lastTap;

std::wstring Environment(const wchar_t* key) {
    wchar_t path[32768];
    DWORD length = GetEnvironmentVariableW(key, path, ARRAYSIZE(path));
    return length && length < ARRAYSIZE(path) ? path : L"";
}

// Low byte = virtual key, high byte = MOD_* flags. Zero selects double Alt.
UINT ReadBinding() {
    try {
        auto path = Environment(L"APPDATA") + L"\\拾简\\settings.json";
        std::ifstream stream(path, std::ios::binary);
        if (!stream) return 0;
        std::string bytes((std::istreambuf_iterator<char>(stream)), {});
        auto config = winrt::Windows::Data::Json::JsonObject::Parse(winrt::to_hstring(bytes));
        std::wstring spec(config.GetNamedString(L"hotkey", L"DoubleAlt"));
        spec.erase(std::remove_if(spec.begin(), spec.end(), [](wchar_t c){return iswspace(c);}), spec.end());
        CharLowerBuffW(spec.data(), static_cast<DWORD>(spec.size()));
        if (spec == L"doublealt") return 0;
        UINT mod = 0;
        for (auto pos = spec.find('+'); pos != std::wstring::npos; pos = spec.find('+')) {
            auto token = spec.substr(0, pos);
            if (token == L"ctrl" || token == L"control") mod |= MOD_CONTROL;
            else if (token == L"alt") mod |= MOD_ALT;
            else if (token == L"shift") mod |= MOD_SHIFT;
            else if (token == L"win" || token == L"windows") mod |= MOD_WIN;
            else return 0;
            spec.erase(0, pos + 1);
        }
        if (spec.size() == 1 && iswalnum(spec[0]) && spec[0] < 128)
            return (mod << 8) | towupper(spec[0]);
        if (spec.size() >= 2 && spec.size() <= 3 && spec[0] == 'f') {
            wchar_t* end;
            long n = wcstol(spec.c_str()+1, &end, 10);
            if (!*end && n >= 1 && n <= 24) return (mod << 8) | (VK_F1+n-1);
        }
        static constexpr struct { const wchar_t* name; UINT key; } keys[] = {
            {L"space",VK_SPACE},{L"enter",VK_RETURN},{L"return",VK_RETURN},{L"tab",VK_TAB},
            {L"esc",VK_ESCAPE},{L"escape",VK_ESCAPE},{L"backspace",VK_BACK},
            {L"delete",VK_DELETE},{L"del",VK_DELETE},{L"insert",VK_INSERT},{L"home",VK_HOME},
            {L"end",VK_END},{L"pageup",VK_PRIOR},{L"pagedown",VK_NEXT},{L"left",VK_LEFT},
            {L"right",VK_RIGHT},{L"up",VK_UP},{L"down",VK_DOWN}
        };
        for (auto& k : keys) if (spec == k.name) return (mod << 8) | k.key;
    } catch (...) {}
    return 0;
}

bool Apply(UINT value) {
    if (value == binding && registered) return true;
    UINT next = registered == 1 ? 2 : 1;
    RAWINPUTDEVICE keyboard{1, 6, RIDEV_INPUTSINK, window};
    if (!value) {
        if (!RegisterRawInputDevices(&keyboard, 1, sizeof keyboard)) return false;
    } else {
        if (!RegisterHotKey(window, next, (value >> 8) | MOD_NOREPEAT, value & 255)) return false;
        if (registered && !binding) {
            keyboard.dwFlags = RIDEV_REMOVE;
            keyboard.hwndTarget = nullptr;
            RegisterRawInputDevices(&keyboard, 1, sizeof keyboard);
        }
    }
    if (registered && binding) UnregisterHotKey(window, registered);
    registered = next;
    binding = value;
    leftAlt = rightAlt = chord = false;
    pressed = lastTap = 0;
    return true;
}

// Open both ends locally. Only the UI inherits a reader; no accept thread or
// timer is needed in the resident process. Replies use the message-only HWND.
bool Launch() {
    wchar_t path[32768];
    DWORD size = GetModuleFileNameW(nullptr, path, ARRAYSIZE(path));
    if (!size || size == ARRAYSIZE(path)) return false;
    auto exe = std::wstring(path).substr(0, std::wstring(path).rfind('\\')+1) + L"Shijian.UI.exe";
    auto name = L"\\\\.\\pipe\\Shijian.Panel." + std::to_wstring(GetCurrentProcessId());
    writer = CreateNamedPipeW(name.c_str(), PIPE_ACCESS_OUTBOUND | FILE_FLAG_FIRST_PIPE_INSTANCE,
        PIPE_TYPE_BYTE | PIPE_REJECT_REMOTE_CLIENTS, 1, 4096, 4096, 0, nullptr);
    if (writer == INVALID_HANDLE_VALUE) return false;
    SECURITY_ATTRIBUTES attr{sizeof attr, nullptr, TRUE};
    HANDLE reader = CreateFileW(name.c_str(), GENERIC_READ, 0, &attr, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, nullptr);
    if (reader == INVALID_HANDLE_VALUE) { CloseHandle(writer); return false; }
    auto args = L"\"" + exe + L"\" --host " + std::to_wstring(UINT_PTR(window)) + L" " + std::to_wstring(UINT_PTR(reader));
    STARTUPINFOW startup{sizeof startup};
    PROCESS_INFORMATION process{};
    BOOL ok = CreateProcessW(exe.c_str(), args.data(), nullptr, nullptr, TRUE, 0, nullptr, nullptr, &startup, &process);
    CloseHandle(reader);
    if (!ok) { CloseHandle(writer); return false; }
    CloseHandle(process.hThread);
    child = process.hProcess;
    childId = process.dwProcessId;
    pending = 0;
    return true;
}

void Activate(bool toggle) {
    if (retiring) { reopen = true; return; }
    if (!child) {
        if (!Launch()) MessageBoxW(nullptr, L"无法打开 Shijian.UI.exe，请检查安装目录。", L"拾简", MB_ICONERROR);
        return;
    }
    if (pending >= 16) return;
    AllowSetForegroundWindow(childId);
    DWORD sent;
    if (WriteFile(writer, toggle ? "T" : "S", 1, &sent, nullptr)) ++pending;
    else reopen = true;
}

void Keyboard(HRAWINPUT input) {
    RAWINPUT data{};
    UINT bytes = sizeof data;
    if (GetRawInputData(input, RID_INPUT, &data, &bytes, sizeof(RAWINPUTHEADER)) == UINT(-1)
        || data.header.dwType != RIM_TYPEKEYBOARD) return;
    auto& k = data.data.keyboard;
    bool up = (k.Flags & RI_KEY_BREAK) != 0;
    if (k.VKey != VK_MENU && k.VKey != VK_LMENU && k.VKey != VK_RMENU) {
        if (!up) { chord = true; lastTap = 0; }
        return;
    }
    bool& down = (k.Flags & RI_KEY_E0) ? rightAlt : leftAlt;
    if (down == !up) return;
    bool held = leftAlt || rightAlt;
    down = !up;
    if (!up && !held) {
        pressed = GetTickCount64();
        chord = ((GetAsyncKeyState(VK_CONTROL) | GetAsyncKeyState(VK_SHIFT)
               | GetAsyncKeyState(VK_LWIN) | GetAsyncKeyState(VK_RWIN)) & 0x8000) != 0;
    } else if (up && !leftAlt && !rightAlt) {
        if (chord) lastTap = 0;
        else if (lastTap && pressed - lastTap <= std::clamp(GetDoubleClickTime(), 300u, 900u)) {
            lastTap = 0;
            Activate(true);
        } else lastTap = pressed;
    }
}

LRESULT CALLBACK WindowProc(HWND hwnd, UINT msg, WPARAM w, LPARAM l) {
    if (msg == WM_INPUT && !binding) Keyboard(reinterpret_cast<HRAWINPUT>(l));
    if (msg == WM_HOTKEY && binding && w == registered) Activate(true);
    if (child && w == childId) {
        if (msg == Ack && pending) --pending;
        if (msg == Retire) return retiring = pending == 0;
        if (msg == Bind) return Apply(static_cast<UINT>(l));
    }
    if (msg == WM_CLOSE) { PostQuitMessage(0); return 0; }
    return DefWindowProcW(hwnd, msg, w, l);
}
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, PWSTR args, int) {
    bool hidden = _wcsicmp(args, L"--hidden") == 0;
    auto legacy = CreateMutexW(nullptr, FALSE, MutexName);
    auto activation = CreateEventW(nullptr, FALSE, FALSE, ActivateName);
    if (!activation || !legacy) return 1;
    if (GetLastError() == ERROR_ALREADY_EXISTS) {
        if (!hidden) SetEvent(activation);
        return 0;
    }
    WNDCLASSW wc{};
    wc.hInstance = instance;
    wc.lpfnWndProc = WindowProc;
    wc.lpszClassName = L"Shijian.Resident";
    RegisterClassW(&wc);
    window = CreateWindowW(wc.lpszClassName, ActivateName, 0, 0,0,0,0, HWND_MESSAGE, nullptr, instance, nullptr);
    if (!window) return 1;
    winrt::init_apartment(winrt::apartment_type::single_threaded);
    if (!Apply(ReadBinding()) && !Apply(0)) hidden = false;
    if (!hidden) Activate(false);
    for (;;) {
        HANDLE handles[]{activation, child};
        DWORD wait = MsgWaitForMultipleObjectsEx(child ? 2 : 1, handles, INFINITE, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
        if (wait == WAIT_FAILED) return 1;
        if (wait == WAIT_OBJECT_0) Activate(false);
        else if (child && wait == WAIT_OBJECT_0 + 1) {
            DWORD code = 0;
            GetExitCodeProcess(child, &code);
            CloseHandle(child);
            CloseHandle(writer);
            child = nullptr;
            retiring = false;
            if (code == QuitAll) return 0;
            if (reopen || pending) { reopen = false; Activate(false); }
        } else {
            MSG msg;
            while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) {
                if (msg.message == WM_QUIT) return 0;
                DispatchMessageW(&msg);
            }
        }
    }
}
