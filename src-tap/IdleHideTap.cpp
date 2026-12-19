// IdleHideTap.dll - runs inside explorer.exe and sets the opacity of the Windows 11
// taskbar's background and icons, as told by IdleHide.exe.
//
// Loaded through the XAML diagnostics API (InitializeXamlDiagnosticsEx). It only ever
// touches UIElement.Opacity, and puts everything back to 1.0 when IdleHide goes away.
// It is also the last safety net: if IdleHide and its guard are both ended while the taskbar or the
// desktop icons are hidden, it shows them again and has IdleHideGuard.exe undo the rest.
//
// Shared with IdleHide.cs (keep in sync): CLSID, SharedState, and the Local\ names below.
// Explorer never unloads this DLL. To replace it without restarting explorer, bump the version
// here (TAP_NAME), in IdleHide.cs (TapVersion) and in build.cmd (VER): the new DLL then loads
// alongside the old one, which has already put the taskbar back and stays idle.
// Build: see build.cmd. /DPROBE gives a build that only logs the XAML tree to %TEMP%.

#include <windows.h>
#undef GetCurrentTime
#include <ocidl.h>
#include <xamlOM.h>
#include <atomic>
#include <map>
#include <mutex>
#include <string>
#include <string_view>
#include <vector>
#include <cstdio>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.UI.Core.h>
#include <winrt/Windows.UI.Xaml.h>

#define TAP_NAME(x) L"Local\\IdleHide_v3_" x

namespace wux = winrt::Windows::UI::Xaml;
namespace wuc = winrt::Windows::UI::Core;

// {7B0E6C0A-52C4-4C7E-9A53-1D1E1D6A11DE}
static const CLSID CLSID_Tap = { 0x7b0e6c0a, 0x52c4, 0x4c7e, { 0x9a, 0x53, 0x1d, 0x1e, 0x1d, 0x6a, 0x11, 0xde } };

struct SharedState
{
    LONG ownerPid;              // IdleHide.exe; when it exits we restore the taskbar
    LONG backgroundTransparency; // 0 = normal, 100 = invisible
    LONG iconTransparency;
    LONG hidden;                // what IdleHide has hidden right now: 1 = taskbars, 2 = desktop icons
};

enum class Part { Background, Icons };

static std::atomic<int> g_bg{ 0 }, g_icons{ 0 };

// One entry per XAML UI thread. Elements are only touched on their own thread.
struct Tracked { winrt::weak_ref<wux::UIElement> element; Part part; };
static thread_local std::vector<Tracked>* t_tracked = nullptr;   // leaked on purpose
static std::mutex g_lock;
static std::map<DWORD, wuc::CoreDispatcher>* g_dispatchers = new std::map<DWORD, wuc::CoreDispatcher>();

static void SetPart(wux::UIElement const& e, Part part)
{
    int t = part == Part::Background ? g_bg : g_icons;
    e.Opacity(1.0 - t / 100.0);
}

static void ApplyThisThread() noexcept
{
    if (!t_tracked) return;
    for (size_t i = 0; i < t_tracked->size();)
    {
        try
        {
            if (auto e = (*t_tracked)[i].element.get()) { SetPart(e, (*t_tracked)[i].part); i++; continue; }
        }
        catch (...) { i++; continue; }
        t_tracked->erase(t_tracked->begin() + i);
    }
}

static void ApplyAll() noexcept
{
    std::vector<wuc::CoreDispatcher> ds;
    { std::lock_guard l(g_lock); for (auto& p : *g_dispatchers) ds.push_back(p.second); }
    for (auto& d : ds)
    {
        try { d.RunAsync(wuc::CoreDispatcherPriority::Normal, [] { ApplyThisThread(); }); }
        catch (...) {}
    }
}

static void ShowAgain(HWND h) { if (h && !IsWindowVisible(h)) ShowWindowAsync(h, SW_SHOWNA); }

// IdleHide is gone. If it left things hidden, show them.
static void Rescue(LONG hidden)
{
    for (int i = 0; i < 4; i++)
    {
        if (hidden & 1)
        {
            ShowAgain(FindWindowW(L"Shell_TrayWnd", nullptr));
            for (HWND w = nullptr; (w = FindWindowExW(nullptr, w, L"Shell_SecondaryTrayWnd", nullptr)) != nullptr;) ShowAgain(w);
        }
        if (hidden & 2)
        {
            HWND icons = FindWindowExW(FindWindowW(L"Progman", nullptr), nullptr, L"SHELLDLL_DefView", nullptr);
            for (HWND w = nullptr; !icons && (w = FindWindowExW(nullptr, w, L"WorkerW", nullptr)) != nullptr;)
                icons = FindWindowExW(w, nullptr, L"SHELLDLL_DefView", nullptr);
            ShowAgain(icons);
        }
        Sleep(400);
    }
    // By now the guard would have cleared this file. If it is still there, the guard is gone too.
    wchar_t file[MAX_PATH], exe[MAX_PATH + 40] = L"\"";
    if (!ExpandEnvironmentStringsW(L"%APPDATA%\\IdleHide\\hidden", file, MAX_PATH) || GetFileAttributesW(file) == INVALID_FILE_ATTRIBUTES) return;
    HMODULE me = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCWSTR)&Rescue, &me);
    DWORD n = GetModuleFileNameW(me, exe + 1, MAX_PATH);
    if (!n || n >= MAX_PATH) return;
    wchar_t* name = wcsrchr(exe, L'\\');
    if (!name) return;
    name[1] = 0;
    if (wcscat_s(exe, L"IdleHideGuard.exe\" --recover")) return;
    STARTUPINFOW si{ sizeof si };
    PROCESS_INFORMATION pi{};
    if (CreateProcessW(nullptr, exe, nullptr, nullptr, FALSE, 0, nullptr, nullptr, &si, &pi)) { CloseHandle(pi.hThread); CloseHandle(pi.hProcess); }
}

static int Clamp(LONG v) { return v < 0 ? 0 : v > 100 ? 100 : (int)v; }

// Follows IdleHide's settings, and restores the taskbar if IdleHide exits or crashes.
static DWORD WINAPI Worker(void*)
{
    HANDLE map = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, sizeof(SharedState), TAP_NAME(L"TaskbarState"));
    HANDLE changed = CreateEventW(nullptr, FALSE, FALSE, TAP_NAME(L"TaskbarChanged"));
    auto state = map ? (volatile SharedState*)MapViewOfFile(map, FILE_MAP_READ, 0, 0, sizeof(SharedState)) : nullptr;
    if (!state || !changed) return 1;

    HANDLE owner = nullptr; DWORD ownerPid = 0;
    for (;;)
    {
        DWORD pid = (DWORD)state->ownerPid;
        if (pid != ownerPid)
        {
            if (owner) CloseHandle(owner);
            owner = pid ? OpenProcess(SYNCHRONIZE, FALSE, pid) : nullptr;
            ownerPid = pid;
        }
        g_bg = owner ? Clamp(state->backgroundTransparency) : 0;
        g_icons = owner ? Clamp(state->iconTransparency) : 0;
        ApplyAll();

        HANDLE waits[2] = { changed, owner };
        if (WaitForMultipleObjects(owner ? 2 : 1, waits, FALSE, INFINITE) == WAIT_OBJECT_0 + 1)
        {
            g_bg = 0; g_icons = 0;
            ApplyAll();
            CloseHandle(owner); owner = nullptr;
            if ((DWORD)state->ownerPid == ownerPid) Rescue(state->hidden);   // else a new IdleHide is already there
            WaitForSingleObject(changed, INFINITE);   // only a live IdleHide signals this
            ownerPid = 0;
        }
    }
}

struct TreeWatcher : winrt::implements<TreeWatcher, IVisualTreeServiceCallback2, winrt::non_agile>
{
    winrt::com_ptr<IXamlDiagnostics> diag;
#ifdef PROBE
    FILE* log = nullptr;
#endif

    HRESULT STDMETHODCALLTYPE OnVisualTreeChange(ParentChildRelation rel, VisualElement el, VisualMutationType mut) override
    {
        try
        {
            if (mut != Add) return S_OK;
            std::wstring_view type = el.Type ? el.Type : L"", name = el.Name ? el.Name : L"";
#ifdef PROBE
            if (log) { fwprintf(log, L"%lu\t%llx\t%llx\t%u\t%s\t%s\n", GetCurrentThreadId(), el.Handle, rel.Parent, rel.ChildIndex, el.Type ? el.Type : L"", el.Name ? el.Name : L""); fflush(log); }
#else
            Part part;
            if (type == L"Taskbar.TaskbarBackground") part = Part::Background;
            // Holds the app buttons and, nested in its last item, the system tray and clock.
            else if (name == L"TaskbarFrameRepeater") part = Part::Icons;
            else return S_OK;

            winrt::Windows::Foundation::IInspectable obj{ nullptr };
            if (FAILED(diag->GetIInspectableFromHandle(el.Handle, reinterpret_cast<::IInspectable**>(winrt::put_abi(obj))))) return S_OK;
            auto e = obj.try_as<wux::UIElement>();
            if (!e) return S_OK;

            if (!t_tracked) t_tracked = new std::vector<Tracked>();
            t_tracked->push_back({ winrt::make_weak(e), part });
            { std::lock_guard l(g_lock); g_dispatchers->insert_or_assign(GetCurrentThreadId(), e.Dispatcher()); }
            SetPart(e, part);
#endif
        }
        catch (...) {}
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE OnElementStateChanged(InstanceHandle, VisualElementState, LPCWSTR) noexcept override { return S_OK; }
};

static std::atomic<bool> g_started{ false };

struct Tap : winrt::implements<Tap, IObjectWithSite, winrt::non_agile>
{
    winrt::com_ptr<IUnknown> site;

    HRESULT STDMETHODCALLTYPE SetSite(IUnknown* s) noexcept override
    {
        site.copy_from(s);
        if (!s || g_started.exchange(true)) return S_OK;
        auto diag = site.try_as<IXamlDiagnostics>();
        if (!diag) { g_started = false; return E_NOINTERFACE; }

        auto watcher = winrt::make_self<TreeWatcher>();
        watcher->diag = diag;
#ifdef PROBE
        wchar_t path[MAX_PATH]; GetTempPathW(MAX_PATH, path); wcscat_s(path, L"idlehide-probe.txt");
        _wfopen_s(&watcher->log, path, L"w, ccs=UTF-8");
#else
        CloseHandle(CreateThread(nullptr, 0, Worker, nullptr, 0, nullptr));
#endif
        // Advising from this thread can deadlock against the UI thread, so use another one.
        CloseHandle(CreateThread(nullptr, 0, [](void* p) -> DWORD
        {
            winrt::com_ptr<TreeWatcher> w; w.attach(static_cast<TreeWatcher*>(p));
            auto svc = w->diag.try_as<IVisualTreeService3>();
            HRESULT hr = svc ? svc->AdviseVisualTreeChange(w.get()) : E_NOINTERFACE;
#ifdef PROBE
            if (w->log) { fwprintf(w->log, L"# advise %08lx\n", hr); fflush(w->log); }
            Sleep(3000);
            if (svc) svc->UnadviseVisualTreeChange(w.get());
            if (w->log) { fclose(w->log); w->log = nullptr; }
#else
            if (SUCCEEDED(hr))
            {
                // Tells IdleHide that this explorer process is already being handled.
                wchar_t n[64]; swprintf_s(n, TAP_NAME(L"TapReady_%lu"), GetCurrentProcessId());
                CreateEventW(nullptr, TRUE, TRUE, n);  // held for the life of explorer
            }
#endif
            w.detach();   // stays alive for the life of explorer
            return 0;
        }, watcher.detach(), 0, nullptr));
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetSite(REFIID iid, void** out) noexcept override
    {
        if (!site) { *out = nullptr; return E_FAIL; }
        return site.as(iid, out);
    }
};

struct Factory : winrt::implements<Factory, IClassFactory, winrt::non_agile>
{
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID iid, void** out) noexcept override
    {
        *out = nullptr;
        if (outer) return CLASS_E_NOAGGREGATION;
        try { return winrt::make<Tap>().as(iid, out); } catch (...) { return winrt::to_hresult(); }
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL) noexcept override { return S_OK; }
};

STDAPI DllGetClassObject(REFCLSID clsid, REFIID iid, void** out)
{
    *out = nullptr;
    if (clsid != CLSID_Tap) return CLASS_E_CLASSNOTAVAILABLE;
    try { return winrt::make<Factory>().as(iid, out); } catch (...) { return winrt::to_hresult(); }
}

STDAPI DllCanUnloadNow() { return S_FALSE; }

BOOL APIENTRY DllMain(HMODULE mod, DWORD reason, void*)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        // Our threads and callbacks live as long as explorer does: never unload.
        HMODULE pinned;
        GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_PIN | GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, (LPCWSTR)mod, &pinned);
    }
    return TRUE;
}
