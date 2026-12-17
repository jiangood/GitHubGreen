//go:build windows

package main

import (
	"fmt"
	"runtime"
	"syscall"
	"unsafe"
)

// Pure-Go Win32 tray implementation using Shell_NotifyIconW and a hidden
// message-only-style top-level window. No CGO or external modules are needed,
// so cross-compiling from Linux stays simple.

const (
	wmDestroy        = 0x0002
	wmClose          = 0x0010
	wmCommand        = 0x0111
	wmNull           = 0x0000
	wmContextMenu    = 0x007B
	wmLButtonUp      = 0x0202
	wmLButtonDblClk  = 0x0203
	wmRButtonUp      = 0x0205
	wmApp            = 0x8000
	wmTrayIcon       = wmApp + 1
	nimAdd           = 0x00000000
	nimDelete        = 0x00000002
	nifMessage       = 0x00000001
	nifIcon          = 0x00000002
	nifTip           = 0x00000004
	mfString         = 0x00000000
	mfSeparator      = 0x00000800
	tpmRightButton   = 0x0002
	tpmReturnCmd     = 0x0100
	idiApplication   = 32512
	menuOpen         = 1
	menuToggle       = 2
	menuQuit         = 4
	winTrayClassName = "GitHubGreenTrayWindow"
)

var (
	user32                    = syscall.NewLazyDLL("user32.dll")
	shell32                   = syscall.NewLazyDLL("shell32.dll")
	kernel32                  = syscall.NewLazyDLL("kernel32.dll")
	procRegisterClassExW      = user32.NewProc("RegisterClassExW")
	procCreateWindowExW       = user32.NewProc("CreateWindowExW")
	procDefWindowProcW        = user32.NewProc("DefWindowProcW")
	procGetMessageW           = user32.NewProc("GetMessageW")
	procTranslateMessage      = user32.NewProc("TranslateMessage")
	procDispatchMessageW      = user32.NewProc("DispatchMessageW")
	procPostQuitMessage       = user32.NewProc("PostQuitMessage")
	procPostMessageW          = user32.NewProc("PostMessageW")
	procDestroyWindow         = user32.NewProc("DestroyWindow")
	procLoadIconW             = user32.NewProc("LoadIconW")
	procGetCursorPos          = user32.NewProc("GetCursorPos")
	procCreatePopupMenu       = user32.NewProc("CreatePopupMenu")
	procAppendMenuW           = user32.NewProc("AppendMenuW")
	procTrackPopupMenu        = user32.NewProc("TrackPopupMenu")
	procDestroyMenu           = user32.NewProc("DestroyMenu")
	procSetForegroundWindow   = user32.NewProc("SetForegroundWindow")
	procRegisterWindowMessage = user32.NewProc("RegisterWindowMessageW")
	procShellNotifyIconW      = shell32.NewProc("Shell_NotifyIconW")
	procGetModuleHandleW      = kernel32.NewProc("GetModuleHandleW")
	taskbarCreatedMsg         uint32
)

type wndClassExW struct {
	CbSize        uint32
	Style         uint32
	LpfnWndProc   uintptr
	CbClsExtra    int32
	CbWndExtra    int32
	HInstance     uintptr
	HIcon         uintptr
	HCursor       uintptr
	HbrBackground uintptr
	LpszMenuName  *uint16
	LpszClassName *uint16
	HIconSm       uintptr
}

type winMSG struct {
	HWnd     uintptr
	Message  uint32
	WParam   uintptr
	LParam   uintptr
	Time     uint32
	PtX      int32
	PtY      int32
	LPrivate uint32
}

type notifyIconDataW struct {
	CbSize           uint32
	HWnd             uintptr
	UID              uint32
	UFlags           uint32
	UCallbackMessage uint32
	HIcon            uintptr
	SzTip            [128]uint16
	DwState          uint32
	DwStateMask      uint32
	SzInfo           [256]uint16
	UVersion         uint32
	SzInfoTitle      [64]uint16
	DwInfoFlags      uint32
	GuidItem         [16]byte
	HBalloonIcon     uintptr
}

type winPoint struct {
	X int32
	Y int32
}

type winTray struct {
	cb    trayCallbacks
	hwnd  uintptr
	hicon uintptr
	quit  chan struct{}
	done  chan struct{}
}

var activeWinTray *winTray
var winTrayProc = syscall.NewCallback(winTrayWindowProc)

func winTrayWindowProc(hwnd uintptr, msg uint32, wparam, lparam uintptr) uintptr {
	t := activeWinTray
	switch msg {
	case wmDestroy:
		_, _, _ = procPostQuitMessage.Call(0)
		return 0
	case wmClose:
		_, _, _ = procDestroyWindow.Call(hwnd)
		return 0
	case wmCommand:
		if t != nil {
			t.handleCommand(int(uint32(wparam) & 0xFFFF))
		}
		return 0
	case wmTrayIcon:
		if t == nil {
			return 0
		}
		event := uint32(lparam) & 0xFFFF
		switch event {
		case wmLButtonUp, wmLButtonDblClk:
			if t.cb.onOpen != nil {
				go t.cb.onOpen()
			}
		case wmRButtonUp, wmContextMenu:
			t.showMenu()
		}
		return 0
	}
	if taskbarCreatedMsg != 0 && msg == taskbarCreatedMsg && t != nil {
		t.addIcon()
		return 0
	}
	ret, _, _ := procDefWindowProcW.Call(hwnd, uintptr(msg), wparam, lparam)
	return ret
}

func (t *winTray) handleCommand(cmd int) {
	switch cmd {
	case menuOpen:
		if t.cb.onOpen != nil {
			go t.cb.onOpen()
		}
	case menuToggle:
		if t.cb.onToggle != nil {
			go t.cb.onToggle()
		}
	case menuQuit:
		if t.cb.onQuit != nil {
			go t.cb.onQuit()
		}
	}
}

func (t *winTray) addIcon() {
	nid := notifyIconDataW{
		HWnd:             t.hwnd,
		UID:              1,
		UFlags:           nifMessage | nifIcon | nifTip,
		UCallbackMessage: wmTrayIcon,
		HIcon:            t.hicon,
	}
	nid.CbSize = uint32(unsafe.Sizeof(nid))
	tip, err := syscall.UTF16FromString("GitHubGreen - GitHub 加速器")
	if err == nil {
		copy(nid.SzTip[:], tip)
	}
	_, _, _ = procShellNotifyIconW.Call(nimAdd, uintptr(unsafe.Pointer(&nid)))
}

func (t *winTray) showMenu() {
	if t.hwnd == 0 {
		return
	}
	runtime.LockOSThread()
	defer runtime.UnlockOSThread()
	_, _, _ = procSetForegroundWindow.Call(t.hwnd)
	var pt winPoint
	_, _, _ = procGetCursorPos.Call(uintptr(unsafe.Pointer(&pt)))

	hmenu, _, _ := procCreatePopupMenu.Call()
	if hmenu == 0 {
		return
	}
	appendItem := func(id uintptr, label string) {
		if label == "" {
			_, _, _ = procAppendMenuW.Call(hmenu, mfSeparator, 0, 0)
			return
		}
		ptr, err := syscall.UTF16PtrFromString(label)
		if err != nil {
			return
		}
		_, _, _ = procAppendMenuW.Call(hmenu, mfString, id, uintptr(unsafe.Pointer(ptr)))
		runtime.KeepAlive(ptr)
	}
	appendItem(menuOpen, "打开控制台")
	toggleLabel := "启动加速"
	if t.cb.isRunning != nil && t.cb.isRunning() {
		toggleLabel = "停止加速"
	}
	appendItem(menuToggle, toggleLabel)
	appendItem(0, "")
	appendItem(menuQuit, "退出 GitHubGreen")

	cmd, _, _ := procTrackPopupMenu.Call(hmenu, tpmRightButton|tpmReturnCmd, uintptr(pt.X), uintptr(pt.Y), 0, t.hwnd, 0)
	_, _, _ = procDestroyMenu.Call(hmenu)
	_, _, _ = procPostMessageW.Call(t.hwnd, wmNull, 0, 0)
	if int32(cmd) > 0 {
		t.handleCommand(int(int32(cmd)))
	}
}

func (t *winTray) run(ready chan<- error) {
	runtime.LockOSThread()
	defer runtime.UnlockOSThread()
	warn := func(what string, err error) {
		select {
		case ready <- fmt.Errorf("系统托盘初始化失败（%s）: %v", what, err):
		default:
		}
	}

	hinst, _, _ := procGetModuleHandleW.Call(0)
	icon, _, _ := procLoadIconW.Call(hinst, 1)
	if icon == 0 {
		icon, _, _ = procLoadIconW.Call(0, idiApplication)
	}
	t.hicon = icon

	classPtr, _ := syscall.UTF16PtrFromString(winTrayClassName)
	wc := wndClassExW{
		LpfnWndProc:   winTrayProc,
		HInstance:     hinst,
		HIcon:         icon,
		LpszClassName: classPtr,
	}
	wc.CbSize = uint32(unsafe.Sizeof(wc))
	atom, _, regErr := procRegisterClassExW.Call(uintptr(unsafe.Pointer(&wc)))
	runtime.KeepAlive(classPtr)
	if atom == 0 {
		close(t.done)
		warn("RegisterClassExW", regErr)
		return
	}
	titlePtr, _ := syscall.UTF16PtrFromString("GitHubGreen")
	hwnd, _, createErr := procCreateWindowExW.Call(
		0, uintptr(unsafe.Pointer(classPtr)), uintptr(unsafe.Pointer(titlePtr)),
		0, 0, 0, 0, 0, 0, 0, hinst, 0,
	)
	runtime.KeepAlive(titlePtr)
	if hwnd == 0 {
		close(t.done)
		warn("CreateWindowExW", createErr)
		return
	}
	t.hwnd = hwnd
	if msg, err := syscall.UTF16PtrFromString("TaskbarCreated"); err == nil {
		id, _, _ := procRegisterWindowMessage.Call(uintptr(unsafe.Pointer(msg)))
		taskbarCreatedMsg = uint32(id)
		runtime.KeepAlive(msg)
	}
	t.addIcon()
	select {
	case ready <- nil:
	default:
	}

	var msg winMSG
	for {
		ret, _, _ := procGetMessageW.Call(uintptr(unsafe.Pointer(&msg)), 0, 0, 0)
		if int32(ret) <= 0 {
			break
		}
		_, _, _ = procTranslateMessage.Call(uintptr(unsafe.Pointer(&msg)))
		_, _, _ = procDispatchMessageW.Call(uintptr(unsafe.Pointer(&msg)))
	}
	nid := notifyIconDataW{HWnd: t.hwnd, UID: 1}
	nid.CbSize = uint32(unsafe.Sizeof(nid))
	_, _, _ = procShellNotifyIconW.Call(nimDelete, uintptr(unsafe.Pointer(&nid)))
	t.hwnd = 0
	close(t.done)
}

func startTray(cb trayCallbacks) (trayHandle, error) {
	t := &winTray{
		cb:   cb,
		quit: make(chan struct{}),
		done: make(chan struct{}),
	}
	activeWinTray = t
	ready := make(chan error, 1)
	go t.run(ready)
	if err := <-ready; err != nil {
		return nil, err
	}
	return t, nil
}

func (t *winTray) Stop() {
	if t.hwnd == 0 {
		return
	}
	// Posting WM_CLOSE is safe from any thread and ends the message loop.
	_, _, _ = procPostMessageW.Call(t.hwnd, wmClose, 0, 0)
	<-t.done
}
