package main

import (
	_ "embed"
	"errors"
)

//go:embed assets/icon.png
var trayIconPNG []byte

// trayCallbacks connects the native tray icon/menu to the application.
type trayCallbacks struct {
	onOpen    func()
	onToggle  func()
	onQuit    func()
	isRunning func() bool
}

type trayHandle interface {
	Stop()
}

var errTrayUnsupported = errors.New("当前平台不支持系统托盘")
var errTrayUnavailable = errors.New("系统托盘不可用")
