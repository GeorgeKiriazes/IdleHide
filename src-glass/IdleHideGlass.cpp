// IdleHideGlass.exe - draws "liquid glass" under the Windows 11 taskbar for IdleHide.
//
// It captures the desktop window (wallpaper, live wallpaper and desktop icons), refracts it with
// a shader, and shows the result in a click-through window kept directly beneath each taskbar.
// IdleHide.exe starts it, makes the taskbar's own background invisible, and passes the options
// through shared memory. It exits when the glass is turned off or IdleHide goes away.
//
// The shader is a Direct3D port of the one in liquidGL (https://github.com/naughtyduk/liquidGL),
// adapted to a wide, thin bar at the screen edge:
//
//   MIT License. Copyright (c) NaughtyDuk. See liquidGL-LICENSE.txt in this folder.
//
// The State struct and the Local\ names must match GlassLook in IdleHide.cs.

#include <windows.h>
#undef GetCurrentTime
#include <d3d11_4.h>
#include <d3dcompiler.h>
#include <dcomp.h>
#include <dxgi1_3.h>
#include <algorithm>
#include <cmath>
#include <memory>
#include <vector>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>

using namespace winrt;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;

struct State    // all values 0-100 unless noted
{
    LONG ownerPid, enabled;
    LONG refraction, bevelDepth, bevelWidth, frost, fringe, tint, tintColor /* 0xRRGGBB */, rounding, gap;
    LONG shine, ripple; // 0 or 1
};

static const char* Shader = R"(
cbuffer C : register(b0)
{
    float2 barPos, barSize;         // the glass window, in screen pixels
    float2 texOrigin, texSize;      // the captured desktop
    float2 monMin, monMax;
    float4 tint;
    float2 pointer, push;           // ripple: where, and how far, in window pixels
    float refraction, bevelDepth, bevelWidth, frost;    // pixels
    float fringe, radius, gap, time;
    float shine, rippleReach, pad0, pad1;
};
Texture2D desktop : register(t0);
SamplerState smp : register(s0);

float4 vs(uint id : SV_VertexID) : SV_Position { return float4(id == 2 ? 3 : -1, id == 1 ? 3 : -1, 0, 1); }

float sdBox(float2 p, float2 b, float r)
{
    float2 q = abs(p) - b + r;
    return length(max(q, 0)) + min(max(q.x, q.y), 0) - r;
}

// Off-screen positions are mirrored back in, as there is nothing to see beyond the edge.
float3 src(float2 s)
{
    s = monMin + abs(s - monMin);
    s = monMax - abs(monMax - s);
    s = clamp(s, monMin + 0.5, monMax - 0.5);
    return desktop.SampleLevel(smp, (s - texOrigin) / texSize, 0).rgb;
}

float3 srcFringed(float2 s, float2 chroma)
{
    if (fringe <= 0) return src(s);
    return float3(src(s - chroma).r, src(s).g, src(s + chroma).b);
}

float4 ps(float4 pos : SV_Position) : SV_Target
{
    float2 b = barSize * 0.5 - gap, p = pos.xy - barSize * 0.5;
    float r = min(radius, min(b.x, b.y));
    float d = sdBox(p, b, r);
    // A full-size bar with square corners has no visible outline to smooth.
    float inShape = gap + r > 0 ? 1 - smoothstep(-0.5, 0.5, d) : 1;
    if (inShape <= 0) return float4(0, 0, 0, saturate(0.3 * exp(-d * 0.6)));

    float2 ripple = 0;
    if (rippleReach > 0) ripple = push * (1 - smoothstep(0, rippleReach, length(pos.xy - pointer)));
    float2 e = p - ripple * 0.5;
    d = min(sdBox(e, b, r), 0);

    // liquidGL: a bend across the bevel plus a much stronger one right at the rim.
    float edge = 1 - smoothstep(0, max(bevelWidth, 0.001), -d);
    float amount = edge * refraction + pow(edge, 10) * bevelDepth;
    float2 n = float2(sdBox(e + float2(0.5, 0), b, r) - sdBox(e - float2(0.5, 0), b, r),
                      sdBox(e + float2(0, 0.5), b, r) - sdBox(e - float2(0, 0.5), b, r));
    n /= max(length(n), 0.0001);
    float2 offset = n * amount, at = barPos + pos.xy + offset - ripple;
    float2 chroma = (offset + ripple * 0.5) * fringe;

    float3 c = 0;
    if (frost > 0)
    {
        // Sunflower-pattern blur, turned by a different angle at each pixel.
        const int N = 32;
        float turn = 6.2831853 * frac(52.9829189 * frac(dot(floor(pos.xy), float2(0.06711056, 0.00583715))));
        for (int i = 0; i < N; i++)
        {
            float a = i * 2.3999632 + turn, l = sqrt((i + 0.5) / N) * frost;
            c += srcFringed(at + float2(cos(a), sin(a)) * l, chroma);
        }
        c /= N;
    }
    else c = srcFringed(at, chroma);

    c = lerp(c, c * tint.rgb + tint.rgb * 0.15, tint.a);

    if (shine > 0)
    {
        // liquidGL's two drifting highlights, sized by the bar's height so they stay small.
        float2 uv = pos.xy / barSize;
        float2 l1 = float2(sin(time * 0.2), cos(time * 0.3)) * 0.6 + 0.5;
        float2 l2 = float2(sin(time * -0.4 + 1.5), cos(time * 0.25 - 0.5)) * 0.6 + 0.5;
        c += smoothstep(0.4, 0, distance(uv, l1)) * 0.10 + smoothstep(0.5, 0, distance(uv, l2)) * 0.08;
        // A soft sheen, so the glass still reads as glass over a dark wallpaper.
        c += 0.035 + 0.075 * pow(saturate(1 - pos.y / barSize.y), 2);
        // A thin lit rim, brightest on top.
        float rim = smoothstep(-1.8, -0.4, sdBox(p, b, r));
        c += rim * (0.16 + 0.22 * saturate(-n.y));
    }
    return float4(saturate(c) * inShape, inShape);
}
)";

struct Constants
{
    float barPos[2], barSize[2], texOrigin[2], texSize[2], monMin[2], monMax[2], tint[4], pointer[2], push[2];
    float refraction, bevelDepth, bevelWidth, frost, fringe, radius, gap, time, shine, rippleReach, pad[2];
};
static_assert(sizeof(Constants) % 16 == 0);

static com_ptr<ID3D11Device> dev;
static com_ptr<ID3D11DeviceContext> ctx;
static com_ptr<IDCompositionDevice> dcomp;
static com_ptr<ID3D11Buffer> cbuf;
static com_ptr<ID3D11VertexShader> vs;
static com_ptr<ID3D11PixelShader> ps;
static com_ptr<ID3D11SamplerState> sampler;

static double Now()
{
    static LARGE_INTEGER f = [] { LARGE_INTEGER x; QueryPerformanceFrequency(&x); return x; }();
    LARGE_INTEGER t; QueryPerformanceCounter(&t);
    return (double)t.QuadPart / f.QuadPart;
}

// ---------------------------------------------------------------- one glass strip per taskbar
struct Bar
{
    HWND taskbar, wnd = nullptr;
    RECT rc{};
    RECT monitor{};
    bool active = false;                // visible and worth drawing
    com_ptr<IDXGISwapChain1> chain;
    com_ptr<ID3D11RenderTargetView> target;
    com_ptr<IDCompositionTarget> dtarget;
    com_ptr<IDCompositionVisual> visual;
    float pushX = 0, pushY = 0, ptX = 0, ptY = 0;
    POINT lastCursor{};

    explicit Bar(HWND t) : taskbar(t)
    {
        wnd = CreateWindowExW(WS_EX_NOREDIRECTIONBITMAP | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST,
            L"IdleHideGlass", L"", WS_POPUP, 0, 0, 1, 1, nullptr, nullptr, GetModuleHandleW(nullptr), nullptr);
        check_bool(wnd != nullptr);
        GetCursorPos(&lastCursor);
    }
    ~Bar() { if (wnd) DestroyWindow(wnd); }

    void Size(UINT w, UINT h)
    {
        if (!chain)
        {
            DXGI_SWAP_CHAIN_DESC1 d{};
            d.Width = w; d.Height = h; d.Format = DXGI_FORMAT_B8G8R8A8_UNORM; d.SampleDesc.Count = 1;
            d.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT; d.BufferCount = 2;
            d.SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL; d.AlphaMode = DXGI_ALPHA_MODE_PREMULTIPLIED;
            com_ptr<IDXGIAdapter> ad; check_hresult(dev.as<IDXGIDevice>()->GetAdapter(ad.put()));
            com_ptr<IDXGIFactory2> f; check_hresult(ad->GetParent(__uuidof(IDXGIFactory2), f.put_void()));
            check_hresult(f->CreateSwapChainForComposition(dev.get(), &d, nullptr, chain.put()));
            check_hresult(dcomp->CreateTargetForHwnd(wnd, TRUE, dtarget.put()));
            check_hresult(dcomp->CreateVisual(visual.put()));
            check_hresult(visual->SetContent(chain.get()));
            check_hresult(dtarget->SetRoot(visual.get()));
            check_hresult(dcomp->Commit());
        }
        else
        {
            target = nullptr;
            ctx->ClearState();
            check_hresult(chain->ResizeBuffers(0, w, h, DXGI_FORMAT_UNKNOWN, 0));
        }
        com_ptr<ID3D11Texture2D> back; check_hresult(chain->GetBuffer(0, __uuidof(ID3D11Texture2D), back.put_void()));
        target = nullptr;
        check_hresult(dev->CreateRenderTargetView(back.get(), nullptr, target.put()));
    }

    static bool CoveredByFullscreen(RECT const& mon)
    {
        HWND fg = GetForegroundWindow();
        wchar_t cls[64] = L"";
        if (!fg || !GetClassNameW(fg, cls, 64) || !wcscmp(cls, L"Progman") || !wcscmp(cls, L"WorkerW")) return false;
        if (wcsstr(cls, L"TrayWnd") || !wcscmp(cls, L"Windows.UI.Core.CoreWindow") || !wcscmp(cls, L"XamlExplorerHostIslandWindow")) return false;
        RECT r;
        return GetWindowRect(fg, &r) && r.left <= mon.left && r.top <= mon.top && r.right >= mon.right && r.bottom >= mon.bottom;
    }

    // Keeps the strip exactly under its taskbar: same place, and next below it in the window order.
    void Follow()
    {
        MONITORINFO mi{ sizeof(mi) };
        RECT r;
        bool show = IsWindowVisible(taskbar) && GetWindowRect(taskbar, &r) && r.right > r.left && r.bottom > r.top
            && GetMonitorInfoW(MonitorFromWindow(taskbar, MONITOR_DEFAULTTONEAREST), &mi);
        if (!show) { if (active || IsWindowVisible(wnd)) ShowWindow(wnd, SW_HIDE); active = false; return; }
        monitor = mi.rcMonitor;
        active = !CoveredByFullscreen(monitor);

        bool moved = !EqualRect(&r, &rc), sized = !chain || r.right - r.left != rc.right - rc.left || r.bottom - r.top != rc.bottom - rc.top;
        rc = r;
        if (sized) Size(rc.right - rc.left, rc.bottom - rc.top);
        bool barTop = GetWindowLongW(taskbar, GWL_EXSTYLE) & WS_EX_TOPMOST, weTop = GetWindowLongW(wnd, GWL_EXSTYLE) & WS_EX_TOPMOST;
        if (barTop && !weTop) SetWindowPos(wnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        if (moved || !IsWindowVisible(wnd) || GetWindow(taskbar, GW_HWNDNEXT) != wnd)
            SetWindowPos(wnd, taskbar, rc.left, rc.top, rc.right - rc.left, rc.bottom - rc.top, SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_NOOWNERZORDER);
    }

    // The glass is dragged along by the mouse and springs back.
    void Ripple(double dt)
    {
        POINT c; if (!GetCursorPos(&c)) return;
        float k = (float)std::exp(-dt * 5.0);
        pushX *= k; pushY *= k;
        if (PtInRect(&rc, c))
        {
            ptX = (float)(c.x - rc.left); ptY = (float)(c.y - rc.top);
            pushX = std::clamp(pushX + (c.x - lastCursor.x) * 0.35f, -28.f, 28.f);
            pushY = std::clamp(pushY + (c.y - lastCursor.y) * 0.35f, -14.f, 14.f);
        }
        lastCursor = c;
    }

    void Draw(ID3D11ShaderResourceView* srv, RECT const& desk, State const& s, double dt)
    {
        float w = (float)(rc.right - rc.left), h = (float)(rc.bottom - rc.top), mh = (float)(monitor.bottom - monitor.top);
        float dpi = h / 48.f;   // everything in pixels scales with the taskbar
        if (s.ripple) Ripple(dt); else pushX = pushY = 0;
        Constants c{};
        c.barPos[0] = (float)rc.left; c.barPos[1] = (float)rc.top; c.barSize[0] = w; c.barSize[1] = h;
        c.texOrigin[0] = (float)desk.left; c.texOrigin[1] = (float)desk.top;
        c.texSize[0] = (float)(desk.right - desk.left); c.texSize[1] = (float)(desk.bottom - desk.top);
        c.monMin[0] = (float)monitor.left; c.monMin[1] = (float)monitor.top; c.monMax[0] = (float)monitor.right; c.monMax[1] = (float)monitor.bottom;
        c.tint[0] = ((s.tintColor >> 16) & 255) / 255.f; c.tint[1] = ((s.tintColor >> 8) & 255) / 255.f; c.tint[2] = (s.tintColor & 255) / 255.f; c.tint[3] = s.tint / 100.f;
        c.pointer[0] = ptX; c.pointer[1] = ptY; c.push[0] = pushX * dpi; c.push[1] = pushY * dpi;
        // Same ranges as liquidGL: refraction up to 0.1 and bevel depth up to 0.2 of the picture's height.
        c.refraction = s.refraction / 100.f * 0.1f * mh; c.bevelDepth = s.bevelDepth / 100.f * 0.2f * mh;
        c.bevelWidth = s.bevelWidth / 100.f * 0.5f * (std::min)(w, h);
        c.frost = s.frost / 100.f * 32.f * dpi; c.fringe = s.fringe / 100.f * 0.5f;
        c.gap = s.gap / 100.f * 10.f * dpi; c.radius = s.rounding / 100.f * ((std::min)(w, h) / 2 - c.gap);
        c.time = (float)std::fmod(Now(), 6283.1853); c.shine = (float)s.shine; c.rippleReach = s.ripple ? 110.f * dpi : 0;
        ctx->UpdateSubresource(cbuf.get(), 0, nullptr, &c, 0, 0);

        D3D11_VIEWPORT vp{ 0, 0, w, h, 0, 1 };
        ID3D11RenderTargetView* rt = target.get(); ID3D11Buffer* cb = cbuf.get(); ID3D11SamplerState* sm = sampler.get();
        ctx->OMSetRenderTargets(1, &rt, nullptr);
        ctx->RSSetViewports(1, &vp);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->VSSetShader(vs.get(), nullptr, 0);
        ctx->PSSetShader(ps.get(), nullptr, 0);
        ctx->PSSetConstantBuffers(0, 1, &cb);
        ctx->PSSetSamplers(0, 1, &sm);
        ctx->PSSetShaderResources(0, 1, &srv);
        ctx->Draw(3, 0);
        check_hresult(chain->Present(0, 0));
    }
};

// ---------------------------------------------------------------- live picture of the desktop window
struct Desktop
{
    HWND wnd = nullptr;
    RECT rc{};
    Direct3D11::IDirect3DDevice rt{ nullptr };
    GraphicsCaptureItem item{ nullptr };
    Direct3D11CaptureFramePool pool{ nullptr };
    GraphicsCaptureSession session{ nullptr };
    Direct3D11CaptureFrame frame{ nullptr };    // held while we draw from its texture
    com_ptr<ID3D11ShaderResourceView> srv;
    HANDLE arrived = CreateEventW(nullptr, FALSE, FALSE, nullptr);

    void Stop()
    {
        srv = nullptr;
        if (frame) { frame.Close(); frame = nullptr; }
        if (session) { session.Close(); session = nullptr; }
        if (pool) { pool.Close(); pool = nullptr; }
        item = nullptr; wnd = nullptr;
    }

    // (Re)starts after explorer restarts or the monitors change.
    void Check()
    {
        HWND h = FindWindowW(L"Progman", nullptr);
        RECT r{};
        if (h) GetWindowRect(h, &r);
        if (h == wnd && EqualRect(&r, &rc)) return;
        Stop();
        if (!h || IsRectEmpty(&r)) return;

        auto interop = get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        if (FAILED(interop->CreateForWindow(h, guid_of<GraphicsCaptureItem>(), put_abi(item)))) return;
        pool = Direct3D11CaptureFramePool::CreateFreeThreaded(rt, DirectXPixelFormat::B8G8R8A8UIntNormalized, 3, item.Size());
        HANDLE ev = arrived;
        pool.FrameArrived([ev](auto&&, auto&&) { SetEvent(ev); });
        session = pool.CreateCaptureSession(item);
        try { session.IsCursorCaptureEnabled(false); } catch (...) {}
        try { session.IsBorderRequired(false); } catch (...) {}
        try { session.MinUpdateInterval(std::chrono::milliseconds(15)); } catch (...) {}
        session.StartCapture();
        wnd = h; rc = r;
    }

    void Update()
    {
        if (!pool) return;
        Direct3D11CaptureFrame next{ nullptr };
        while (auto f = pool.TryGetNextFrame()) { if (next) next.Close(); next = f; }
        if (!next) return;
        com_ptr<ID3D11Texture2D> tex;
        check_hresult(next.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>()->GetInterface(__uuidof(ID3D11Texture2D), tex.put_void()));
        srv = nullptr;
        check_hresult(dev->CreateShaderResourceView(tex.get(), nullptr, srv.put()));
        if (frame) frame.Close();
        frame = next;
    }
};

static void InitGraphics(Desktop& desk)
{
    check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION, dev.put(), nullptr, ctx.put()));
    if (auto mt = dev.try_as<ID3D11Multithread>()) mt->SetMultithreadProtected(TRUE);
    auto dxgi = dev.as<IDXGIDevice>();
    check_hresult(DCompositionCreateDevice(dxgi.get(), __uuidof(IDCompositionDevice), dcomp.put_void()));
    com_ptr<::IInspectable> insp;
    check_hresult(CreateDirect3D11DeviceFromDXGIDevice(dxgi.get(), insp.put()));
    desk.rt = insp.as<Direct3D11::IDirect3DDevice>();

    auto compile = [](const char* entry, const char* model)
    {
        com_ptr<ID3DBlob> code, err;
        HRESULT hr = D3DCompile(Shader, strlen(Shader), nullptr, nullptr, nullptr, entry, model, D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, code.put(), err.put());
        if (FAILED(hr) && err) OutputDebugStringA((char*)err->GetBufferPointer());
        check_hresult(hr);
        return code;
    };
    auto v = compile("vs", "vs_5_0"), p = compile("ps", "ps_5_0");
    check_hresult(dev->CreateVertexShader(v->GetBufferPointer(), v->GetBufferSize(), nullptr, vs.put()));
    check_hresult(dev->CreatePixelShader(p->GetBufferPointer(), p->GetBufferSize(), nullptr, ps.put()));
    CD3D11_BUFFER_DESC bd(sizeof(Constants), D3D11_BIND_CONSTANT_BUFFER);
    check_hresult(dev->CreateBuffer(&bd, nullptr, cbuf.put()));
    CD3D11_SAMPLER_DESC sd(D3D11_DEFAULT);
    check_hresult(dev->CreateSamplerState(&sd, sampler.put()));
}

static std::vector<HWND> Taskbars()
{
    std::vector<HWND> v;
    if (HWND h = FindWindowW(L"Shell_TrayWnd", nullptr)) v.push_back(h);
    for (HWND h = nullptr; (h = FindWindowExW(nullptr, h, L"Shell_SecondaryTrayWnd", nullptr));) v.push_back(h);
    return v;
}

static int Run()
{
    HANDLE map = OpenFileMappingW(FILE_MAP_READ, FALSE, L"Local\\IdleHide_GlassState");
    HANDLE changed = OpenEventW(SYNCHRONIZE, FALSE, L"Local\\IdleHide_GlassChanged");
    auto shared = map ? (const volatile State*)MapViewOfFile(map, FILE_MAP_READ, 0, 0, sizeof(State)) : nullptr;
    if (!shared || !changed) return 2;   // only IdleHide can start us
    HANDLE owner = OpenProcess(SYNCHRONIZE, FALSE, (DWORD)shared->ownerPid);
    if (!owner) return 2;

    WNDCLASSW wc{};
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.lpszClassName = L"IdleHideGlass";
    wc.lpfnWndProc = [](HWND h, UINT m, WPARAM w, LPARAM l) -> LRESULT { return m == WM_NCHITTEST ? HTTRANSPARENT : DefWindowProcW(h, m, w, l); };
    RegisterClassW(&wc);

    Desktop desk;
    InitGraphics(desk);
    std::vector<std::unique_ptr<Bar>> bars;
    double lastCheck = 0, lastDraw = Now();

    for (;;)
    {
        bool anyActive = std::any_of(bars.begin(), bars.end(), [](auto& b) { return b->active; });
        State s = { shared->ownerPid, shared->enabled, shared->refraction, shared->bevelDepth, shared->bevelWidth, shared->frost, shared->fringe,
            shared->tint, shared->tintColor, shared->rounding, shared->gap, shared->shine, shared->ripple };
        if (!s.enabled) return 0;

        // New wallpaper frames wake us; shine and ripple also move on their own. While nothing
        // is visible the frames are left unread, which pauses the capture too.
        HANDLE waits[] = { owner, changed, desk.arrived };
        DWORD w = MsgWaitForMultipleObjects(anyActive ? 3 : 2, waits, FALSE, anyActive ? (s.shine || s.ripple ? 16 : 50) : 50, QS_ALLINPUT);
        if (w == WAIT_OBJECT_0) return 0;
        for (MSG m; PeekMessageW(&m, nullptr, 0, 0, PM_REMOVE);) DispatchMessageW(&m);

        double now = Now();
        if (now - lastCheck > 0.05)
        {
            lastCheck = now;
            auto found = Taskbars();
            std::erase_if(bars, [&](auto& b) { return std::find(found.begin(), found.end(), b->taskbar) == found.end(); });
            for (HWND h : found)
                if (std::none_of(bars.begin(), bars.end(), [&](auto& b) { return b->taskbar == h; })) bars.push_back(std::make_unique<Bar>(h));
            desk.Check();
            for (auto& b : bars) b->Follow();
        }
        if (std::none_of(bars.begin(), bars.end(), [](auto& b) { return b->active; })) continue;
        desk.Update();
        if (!desk.srv) continue;
        for (auto& b : bars) if (b->active) b->Draw(desk.srv.get(), desk.rc, s, now - lastDraw);
        lastDraw = now;
    }
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int)
{
    HANDLE once = CreateMutexW(nullptr, TRUE, L"Local\\IdleHide_GlassInstance");
    if (!once || (GetLastError() == ERROR_ALREADY_EXISTS && WaitForSingleObject(once, 3000) == WAIT_TIMEOUT)) return 3;
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    init_apartment();
    int code;
    // Any graphics failure (driver reset, for example) ends the process; IdleHide starts a new one.
    try { code = Run(); } catch (...) { code = (int)to_hresult(); }
    TerminateProcess(GetCurrentProcess(), (UINT)code);
    return code;
}
