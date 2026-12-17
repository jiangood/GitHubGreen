//go:build !linux && !windows

package main

func startTray(cb trayCallbacks) (trayHandle, error) {
	return nil, errTrayUnsupported
}
