#include <windows.h>
#include <shlobj.h>
#include <shlguid.h>
#include <exdisp.h>
#include <shldisp.h>
#include <wrl/client.h>

using Microsoft::WRL::ComPtr;

// Ask the desktop's own automation object to resolve shortcuts so Explorer
// owns the resulting application. The caller retains ShellExecute as fallback.
extern "C" __declspec(dllexport) HRESULT WINAPI LaunchFromDesktop(PCWSTR path) {
    ComPtr<IShellWindows> windows;
    HRESULT hr = CoCreateInstance(CLSID_ShellWindows, nullptr, CLSCTX_LOCAL_SERVER, IID_PPV_ARGS(&windows));
    if (FAILED(hr)) return hr;
    VARIANT empty{};
    long hwnd{};
    ComPtr<IDispatch> desktop;
    hr = windows->FindWindowSW(&empty, &empty, SWC_DESKTOP, &hwnd, SWFO_NEEDDISPATCH, &desktop);
    if (FAILED(hr) || !desktop) return E_FAIL;
    ComPtr<IServiceProvider> services;
    if (FAILED(hr = desktop.As(&services))) return hr;
    ComPtr<IShellBrowser> browser;
    if (FAILED(hr = services->QueryService(SID_STopLevelBrowser, IID_PPV_ARGS(&browser)))) return hr;
    ComPtr<IShellView> view;
    if (FAILED(hr = browser->QueryActiveShellView(&view))) return hr;
    ComPtr<IShellFolderViewDual> folder;
    ComPtr<IDispatch> background;
    if (FAILED(hr = view->GetItemObject(SVGIO_BACKGROUND, IID_PPV_ARGS(&background)))) return hr;
    if (FAILED(hr = background.As(&folder))) return hr;
    ComPtr<IDispatch> application;
    if (FAILED(hr = folder->get_Application(&application))) return hr;
    ComPtr<IShellDispatch2> shell;
    if (FAILED(hr = application.As(&shell))) return hr;
    BSTR target = SysAllocString(path);
    if (!target) return E_OUTOFMEMORY;
    hr = shell->ShellExecute(target, empty, empty, empty, empty);
    SysFreeString(target);
    return hr;
}
