#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdlib.h>
#include <wchar.h>
#include <stdio.h>

#define OWNER L"Tickumo.WideClock.Owner"
#define SIZE_TAG L"Tickumo.WideClock.Size"
#define BRIDGE L"Windows.UI.Composition.DesktopWindowContentBridge"

static BOOL ownerMatches(HWND bridge, DWORD pid, ULONG_PTR packed) {
    return (ULONG_PTR)GetPropW(bridge, OWNER) == (ULONG_PTR)pid &&
           (ULONG_PTR)GetPropW(bridge, SIZE_TAG) == packed;
}

static int tryRestore(HWND tray, HWND bridge, DWORD pid, ULONG_PTR packed) {
    if (tray!=FindWindowW(L"Shell_TrayWnd", NULL) || bridge!=FindWindowExW(tray,NULL,BRIDGE,NULL)
        || !ownerMatches(bridge,pid,packed)) return 4;
    LONG shift = (LONG)(packed & 511);
    // A resize can be interrupted between updating the property and SetWindowPos.
    ULONG_PTR previous = (ULONG_PTR)GetPropW(bridge, L"Tickumo.WideClock.Previous");
    RECT t, b;
    if (!GetWindowRect(tray,&t) || !GetWindowRect(bridge,&b)) return 2;
    LONG w=t.right-t.left, h=t.bottom-t.top;
    if (shift<=0 || shift>320 || w<=shift || h<=0 || (ULONG_PTR)w!=(packed>>9)) return 3;
    // Explorer may already have restored the width. Only remove our tags in that case.
    if (!EqualRect(&b,&t)) {
        if (t.right-b.right!=shift && previous>0 && previous<=320) shift=(LONG)previous;
        if (w<=shift || t.left!=b.left || t.top!=b.top || t.bottom!=b.bottom || t.right-b.right!=shift) return 3;
        if (!ownerMatches(bridge,pid,packed)) return 4;
        if (!SetWindowPos(bridge,NULL,0,0,w,h,SWP_NOZORDER|SWP_NOMOVE|SWP_NOACTIVATE)) return 5;
        if (!GetWindowRect(bridge,&b) || !EqualRect(&b,&t)) return 6;
    }
    if (ownerMatches(bridge,pid,packed)) {
        RemovePropW(bridge,L"Tickumo.WideClock.Previous");
        RemovePropW(bridge,SIZE_TAG);
        RemovePropW(bridge,OWNER);
    }
    return 0;
}

static int recover(DWORD pid) {
    HWND tray = FindWindowW(L"Shell_TrayWnd", NULL);
    if (!tray) return 1;
    HWND bridge = FindWindowExW(tray, NULL, BRIDGE, NULL);
    if (!bridge) return 1;
    ULONG_PTR packed = (ULONG_PTR)GetPropW(bridge, SIZE_TAG);
    if (!ownerMatches(bridge, pid, packed)) return 0;
    // Explorer can ignore a resize while laying out the tray. Keep the original
    // handles and reservation throughout the retry window (600 ms of waits).
    for (DWORD delay = 40;; delay *= 2) {
        int rc = tryRestore(tray,bridge,pid,packed);
        if (!rc || rc==4 || delay>320) return rc;
        Sleep(delay);
    }
}

// Open both kernel handles before the app takes any space on the taskbar.
// user32 is delay-loaded only if the owner exits without signalling stop.
int WINAPI wWinMain(HINSTANCE inst, HINSTANCE prev, PWSTR cmd, int show) {
    (void)inst; (void)prev; (void)show;
    wchar_t *end;
    DWORD pid = wcstoul(cmd, &end, 10);
    if (!pid || pid == GetCurrentProcessId() || *end != L' ') return 10;
    const wchar_t *id = end + 1;
    if (wcsspn(id, L"0123456789abcdef") != 32 || id[32] != 0) return 10;

    wchar_t name[80];
    swprintf_s(name, 80, L"Local\\Tickumo.Stop.%ls", id);
    HANDLE handles[2];
    handles[0] = OpenEventW(SYNCHRONIZE, FALSE, name);
    handles[1] = OpenProcess(SYNCHRONIZE, FALSE, pid);
    if (!handles[0] || !handles[1]) return 11;
    swprintf_s(name, 80, L"Local\\Tickumo.Ready.%ls", id);
    HANDLE ready = OpenEventW(EVENT_MODIFY_STATE, FALSE, name);
    if (!ready || !SetEvent(ready)) return 12;
    CloseHandle(ready);
    DWORD rc = WaitForMultipleObjects(2, handles, FALSE, INFINITE);
    if (rc == WAIT_OBJECT_0) return 0;
    if (rc != WAIT_OBJECT_0 + 1) return 13;
    SetProcessDPIAware();
    return recover(pid);
}
