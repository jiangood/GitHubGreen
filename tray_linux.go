//go:build linux

package main

import (
	"bytes"
	"fmt"
	"image/png"
	"os"
	"sync"
	"time"

	"github.com/godbus/dbus/v5"
	"github.com/godbus/dbus/v5/prop"
)

// Minimal StatusNotifierItem + com.canonical.dbusmenu tray implementation.
// It speaks D-Bus directly (no GTK/Qt dependencies), so the Linux binary stays
// a single static executable. Desktop environments without a StatusNotifier
// host simply keep running without a tray icon.

const (
	sniIface     = "org.kde.StatusNotifierItem"
	menuIface    = "com.canonical.dbusmenu"
	sniPath      = dbus.ObjectPath("/StatusNotifierItem")
	watcherDest  = "org.kde.StatusNotifierWatcher"
	watcherPath  = dbus.ObjectPath("/StatusNotifierWatcher")
	watcherIface = "org.kde.StatusNotifierWatcher"
)

type dbusIconPixmap struct {
	Width  int32
	Height int32
	Data   []byte
}

type dbusToolTip struct {
	IconName    string
	IconPixmap  []dbusIconPixmap
	Title       string
	Description string
}

type dbusMenuItem struct {
	ID       int32
	Props    map[string]dbus.Variant
	Children []dbus.Variant
}

type dbusGroupProps struct {
	ID    int32
	Props map[string]dbus.Variant
}

type linuxSNI struct {
	cb trayCallbacks
}

func (s *linuxSNI) Activate(x, y int32) *dbus.Error {
	if s.cb.onOpen != nil {
		go s.cb.onOpen()
	}
	return nil
}

func (s *linuxSNI) ContextMenu(x, y int32) *dbus.Error { return nil }

func (s *linuxSNI) SecondaryActivate(x, y int32) *dbus.Error {
	if s.cb.onOpen != nil {
		go s.cb.onOpen()
	}
	return nil
}

func (s *linuxSNI) Scroll(delta int32, orientation string) *dbus.Error { return nil }

type linuxMenu struct {
	cb trayCallbacks

	mu        sync.Mutex
	revision  uint32
	lastState bool
	hasState  bool
}

func (m *linuxMenu) isRunning() bool {
	if m.cb.isRunning == nil {
		return false
	}
	return m.cb.isRunning()
}

func (m *linuxMenu) revisionLocked() uint32 {
	m.mu.Lock()
	defer m.mu.Unlock()
	if m.revision == 0 {
		m.revision = 1
	}
	return m.revision
}

func (m *linuxMenu) itemProps(id int32) map[string]dbus.Variant {
	visible := dbus.MakeVariant(true)
	enabled := dbus.MakeVariant(true)
	standard := dbus.MakeVariant("standard")
	switch id {
	case 1:
		return map[string]dbus.Variant{
			"label": dbus.MakeVariant("打开控制台"), "enabled": enabled, "visible": visible, "type": standard,
		}
	case 2:
		label := "启动加速"
		if m.isRunning() {
			label = "停止加速"
		}
		return map[string]dbus.Variant{
			"label": dbus.MakeVariant(label), "enabled": enabled, "visible": visible, "type": standard,
		}
	case 3:
		return map[string]dbus.Variant{
			"type": dbus.MakeVariant("separator"), "visible": visible,
		}
	case 4:
		return map[string]dbus.Variant{
			"label": dbus.MakeVariant("退出 GitHubGreen"), "enabled": enabled, "visible": visible, "type": standard,
		}
	default:
		return map[string]dbus.Variant{}
	}
}

func (m *linuxMenu) buildRoot() dbusMenuItem {
	var children []dbus.Variant
	for _, id := range []int32{1, 2, 3, 4} {
		children = append(children, dbus.MakeVariant(dbusMenuItem{
			ID:       id,
			Props:    m.itemProps(id),
			Children: []dbus.Variant{},
		}))
	}
	return dbusMenuItem{ID: 0, Props: map[string]dbus.Variant{}, Children: children}
}

func (m *linuxMenu) GetLayout(parentID int32, recursionDepth int32, propertyNames []string) (uint32, dbusMenuItem, *dbus.Error) {
	rev := m.revisionLocked()
	if parentID == 0 {
		return rev, m.buildRoot(), nil
	}
	for _, id := range []int32{1, 2, 3, 4} {
		if id == parentID {
			return rev, dbusMenuItem{ID: id, Props: m.itemProps(id), Children: []dbus.Variant{}}, nil
		}
	}
	return rev, dbusMenuItem{ID: parentID, Props: map[string]dbus.Variant{}, Children: []dbus.Variant{}}, nil
}

func (m *linuxMenu) GetGroupProperties(ids []int32, propertyNames []string) ([]dbusGroupProps, *dbus.Error) {
	out := make([]dbusGroupProps, 0, len(ids))
	for _, id := range ids {
		out = append(out, dbusGroupProps{ID: id, Props: m.itemProps(id)})
	}
	return out, nil
}

func (m *linuxMenu) GetProperty(id int32, name string) (dbus.Variant, *dbus.Error) {
	props := m.itemProps(id)
	if v, ok := props[name]; ok {
		return v, nil
	}
	return dbus.Variant{}, dbus.NewError("org.freedesktop.DBus.Error.InvalidArgs", []interface{}{"unknown property"})
}

func (m *linuxMenu) Event(id int32, eventID string, data dbus.Variant, timestamp uint32) *dbus.Error {
	if eventID != "clicked" {
		return nil
	}
	switch id {
	case 1:
		if m.cb.onOpen != nil {
			go m.cb.onOpen()
		}
	case 2:
		if m.cb.onToggle != nil {
			go m.cb.onToggle()
		}
	case 4:
		if m.cb.onQuit != nil {
			go m.cb.onQuit()
		}
	}
	return nil
}

func (m *linuxMenu) AboutToShow(id int32) (bool, *dbus.Error) { return false, nil }

func (m *linuxMenu) AboutToShowGroup(ids []int32) ([]int32, []int32, *dbus.Error) {
	return []int32{}, []int32{}, nil
}

type linuxTray struct {
	conn *dbus.Conn
	menu *linuxMenu
	quit chan struct{}
	done chan struct{}
}

func (t *linuxTray) Stop() {
	select {
	case <-t.quit:
	default:
		close(t.quit)
	}
	<-t.done
}

// trayIconPixmaps converts the embedded PNG to 32x32 ARGB32 pixmaps at runtime.
func trayIconPixmaps() []dbusIconPixmap {
	img, err := png.Decode(bytes.NewReader(trayIconPNG))
	if err != nil {
		return nil
	}
	b := img.Bounds()
	const size = 32
	data := make([]byte, size*size*4)
	for y := 0; y < size; y++ {
		for x := 0; x < size; x++ {
			sx := b.Min.X + (x*b.Dx())/size
			sy := b.Min.Y + (y*b.Dy())/size
			r, g, bl, a := img.At(sx, sy).RGBA()
			off := (y*size + x) * 4
			data[off] = byte(a >> 8)
			data[off+1] = byte(r >> 8)
			data[off+2] = byte(g >> 8)
			data[off+3] = byte(bl >> 8)
		}
	}
	return []dbusIconPixmap{{Width: size, Height: size, Data: data}}
}

func startTray(cb trayCallbacks) (trayHandle, error) {
	// Without a graphical session or session bus there is nowhere to put a tray.
	if os.Getenv("DBUS_SESSION_BUS_ADDRESS") == "" {
		return nil, errTrayUnavailable
	}
	if os.Getenv("DISPLAY") == "" && os.Getenv("WAYLAND_DISPLAY") == "" {
		return nil, errTrayUnavailable
	}
	conn, err := dbus.SessionBus()
	if err != nil {
		return nil, fmt.Errorf("%w: %v", errTrayUnavailable, err)
	}
	serviceName := fmt.Sprintf("org.kde.StatusNotifierItem-%d-1", os.Getpid())
	reply, err := conn.RequestName(serviceName, dbus.NameFlagDoNotQueue)
	if err != nil || reply != dbus.RequestNameReplyPrimaryOwner {
		_ = conn.Close()
		return nil, fmt.Errorf("%w: 无法注册托盘总线名称", errTrayUnavailable)
	}
	pixmaps := trayIconPixmaps()
	tooltip := dbusToolTip{
		IconName:    "githubgreen",
		IconPixmap:  pixmaps,
		Title:       "GitHubGreen",
		Description: "GitHub 访问加速器",
	}
	sni := &linuxSNI{cb: cb}
	menu := &linuxMenu{cb: cb}
	if err := conn.Export(sni, sniPath, sniIface); err != nil {
		_ = conn.Close()
		return nil, fmt.Errorf("%w: %v", errTrayUnavailable, err)
	}
	if err := conn.Export(menu, sniPath, menuIface); err != nil {
		_ = conn.Close()
		return nil, fmt.Errorf("%w: %v", errTrayUnavailable, err)
	}
	sniProps := prop.Map{
		sniIface: {
			"Category":      {Value: "ApplicationStatus"},
			"Id":            {Value: "githubgreen"},
			"Title":         {Value: "GitHubGreen"},
			"Status":        {Value: "Active"},
			"WindowId":      {Value: int32(0)},
			"IconName":      {Value: "githubgreen"},
			"IconThemePath": {Value: ""},
			"IconPixmap":    {Value: pixmaps},
			"ToolTip":       {Value: tooltip},
			"ItemIsMenu":    {Value: false},
			"Menu":          {Value: dbus.ObjectPath("/MenuBar")},
		},
		menuIface: {
			"Version":       {Value: uint32(3)},
			"TextDirection": {Value: "ltr"},
			"Status":        {Value: "normal"},
			"IconThemePath": {Value: []string{}},
		},
	}
	props, err := prop.Export(conn, sniPath, sniProps)
	if err != nil {
		_ = conn.Close()
		return nil, fmt.Errorf("%w: %v", errTrayUnavailable, err)
	}
	_ = props

	// Register with the StatusNotifierWatcher if one is running. Both the KDE
	// and freedesktop service names are tried for compatibility.
	registered := false
	for _, dest := range []string{watcherDest, "org.freedesktop.StatusNotifierWatcher"} {
		obj := conn.Object(dest, watcherPath)
		if call := obj.Call(watcherIface+".RegisterStatusNotifierItem", 0, serviceName); call.Err == nil {
			registered = true
			break
		}
	}
	if !registered {
		_ = conn.Close()
		return nil, fmt.Errorf("%w: 未找到系统托盘宿主 (StatusNotifierWatcher)", errTrayUnavailable)
	}

	t := &linuxTray{conn: conn, menu: menu, quit: make(chan struct{}), done: make(chan struct{})}
	go func() {
		defer close(t.done)
		ticker := time.NewTicker(1500 * time.Millisecond)
		defer ticker.Stop()
		for {
			select {
			case <-t.quit:
				_ = conn.Close()
				return
			case <-ticker.C:
				running := menu.isRunning()
				menu.mu.Lock()
				changed := !menu.hasState || menu.lastState != running
				if changed {
					menu.lastState = running
					menu.hasState = true
					menu.revision++
					if menu.revision == 0 {
						menu.revision = 1
					}
				}
				rev := menu.revision
				menu.mu.Unlock()
				if changed {
					_ = conn.Emit(sniPath, menuIface+".LayoutUpdated", rev, int32(0))
				}
			}
		}
	}()
	return t, nil
}
