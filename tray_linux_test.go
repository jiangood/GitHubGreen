//go:build linux

package main

import (
	"os"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	"github.com/godbus/dbus/v5"
)

type mockWatcher struct {
	registered chan string
}

func (w *mockWatcher) RegisterStatusNotifierItem(service string) *dbus.Error {
	select {
	case w.registered <- service:
	default:
	}
	return nil
}

// TestLinuxTrayDBus exercises the StatusNotifierItem + dbusmenu objects on a
// real private session bus. Run with:
//
//	dbus-run-session -- go test -run TestLinuxTrayDBus -v
func TestLinuxTrayDBus(t *testing.T) {
	if os.Getenv("DBUS_SESSION_BUS_ADDRESS") == "" {
		t.Skip("no D-Bus session bus (run via dbus-run-session to enable)")
	}
	t.Setenv("DISPLAY", ":0")
	conn, err := dbus.SessionBus()
	if err != nil {
		t.Fatalf("session bus: %v", err)
	}
	watcher := &mockWatcher{registered: make(chan string, 1)}
	if err := conn.Export(watcher, watcherPath, watcherIface); err != nil {
		t.Fatalf("export watcher: %v", err)
	}
	reply, err := conn.RequestName(watcherDest, dbus.NameFlagDoNotQueue)
	if err != nil || reply != dbus.RequestNameReplyPrimaryOwner {
		t.Fatalf("request watcher name: reply=%v err=%v", reply, err)
	}

	openCh := make(chan struct{}, 1)
	toggleCh := make(chan struct{}, 1)
	quitCh := make(chan struct{}, 1)
	var running atomic.Bool
	handle, err := startTray(trayCallbacks{
		onOpen:    func() { openCh <- struct{}{} },
		onToggle:  func() { toggleCh <- struct{}{} },
		onQuit:    func() { quitCh <- struct{}{} },
		isRunning: func() bool { return running.Load() },
	})
	if err != nil {
		t.Fatalf("startTray(): %v", err)
	}
	defer handle.Stop()

	var service string
	select {
	case service = <-watcher.registered:
	case <-time.After(3 * time.Second):
		t.Fatalf("tray never registered with StatusNotifierWatcher")
	}
	if !strings.HasPrefix(service, "org.kde.StatusNotifierItem-") {
		t.Fatalf("unexpected service name %q", service)
	}

	// Check SNI properties.
	var title string
	call := conn.Object(service, sniPath).Call("org.freedesktop.DBus.Properties.Get", 0, sniIface, "Title")
	if call.Err != nil {
		t.Fatalf("SNI Properties.Get Title: %v", call.Err)
	}
	if err := call.Store(&title); err != nil || title != "GitHubGreen" {
		t.Fatalf("SNI Title = %q err=%v", title, err)
	}
	var menuPath dbus.ObjectPath
	call = conn.Object(service, sniPath).Call("org.freedesktop.DBus.Properties.Get", 0, sniIface, "Menu")
	if call.Err != nil {
		t.Fatalf("SNI Properties.Get Menu: %v", call.Err)
	}
	if err := call.Store(&menuPath); err != nil || menuPath != "/MenuBar" {
		t.Fatalf("SNI Menu = %v err=%v", menuPath, err)
	}

	// Check dbusmenu layout and dynamic toggle label.
	menuObj := conn.Object(service, sniPath)
	var rev uint32
	var root dbusMenuItem
	call = menuObj.Call(menuIface+".GetLayout", 0, int32(0), int32(-1), []string{})
	if call.Err != nil {
		t.Fatalf("GetLayout: %v", call.Err)
	}
	if err := call.Store(&rev, &root); err != nil {
		t.Fatalf("decode layout: %v", err)
	}
	if rev == 0 || root.ID != 0 || len(root.Children) != 4 {
		t.Fatalf("unexpected menu layout: rev=%d id=%d children=%d", rev, root.ID, len(root.Children))
	}
	getLabel := func(id int32) string {
		var label string
		c := menuObj.Call(menuIface+".GetProperty", 0, id, "label")
		if c.Err != nil {
			t.Fatalf("GetProperty(%d): %v", id, c.Err)
		}
		if err := c.Store(&label); err != nil {
			t.Fatalf("store label(%d): %v", id, err)
		}
		return label
	}
	if got := getLabel(1); got != "打开控制台" {
		t.Fatalf("open label = %q", got)
	}
	if got := getLabel(2); got != "启动加速" {
		t.Fatalf("toggle label while stopped = %q", got)
	}
	running.Store(true)
	// The tray polls isRunning() every 1.5s and advances the revision.
	deadline := time.Now().Add(4 * time.Second)
	for time.Now().Before(deadline) {
		if getLabel(2) == "停止加速" {
			break
		}
		time.Sleep(150 * time.Millisecond)
	}
	if got := getLabel(2); got != "停止加速" {
		t.Fatalf("toggle label while running = %q", got)
	}

	// Simulate menu clicks: open, toggle, quit.
	for _, ev := range []struct {
		id int32
		ch chan struct{}
	}{
		{1, openCh}, {2, toggleCh}, {4, quitCh},
	} {
		call := menuObj.Call(menuIface+".Event", 0, ev.id, "clicked", dbus.MakeVariant(""), uint32(0))
		if call.Err != nil {
			t.Fatalf("Event(%d): %v", ev.id, call.Err)
		}
		select {
		case <-ev.ch:
		case <-time.After(2 * time.Second):
			t.Fatalf("callback for menu item %d not invoked", ev.id)
		}
	}

	// SNI Activate should invoke onOpen as well.
	call = conn.Object(service, sniPath).Call(sniIface+".Activate", 0, int32(10), int32(10))
	if call.Err != nil {
		t.Fatalf("SNI Activate: %v", call.Err)
	}
	select {
	case <-openCh:
	case <-time.After(2 * time.Second):
		t.Fatalf("SNI Activate did not invoke onOpen")
	}
}
