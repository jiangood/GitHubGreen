package main

import (
	"embed"
	"encoding/json"
	"errors"
	"io"
	"io/fs"
	"log"
	"net"
	"net/http"
	"strings"
	"time"
)

//go:embed web
var embeddedWeb embed.FS

type Server struct {
	app *App
}

func NewServer(app *App) http.Handler {
	s := &Server{app: app}
	sub, err := fs.Sub(embeddedWeb, "web")
	if err != nil {
		panic(err)
	}
	fileServer := http.FileServer(http.FS(sub))

	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		defer func() {
			if rec := recover(); rec != nil {
				log.Printf("panic serving %s %s: %v", r.Method, r.URL.Path, rec)
				writeJSONError(w, http.StatusInternalServerError, "服务器内部错误")
			}
		}()

		if !validLocalHost(r.Host) {
			http.Error(w, "forbidden host", http.StatusForbidden)
			return
		}
		w.Header().Set("X-Content-Type-Options", "nosniff")
		w.Header().Set("X-Frame-Options", "DENY")
		w.Header().Set("Referrer-Policy", "no-referrer")
		w.Header().Set("Content-Security-Policy", "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; font-src 'self'; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'")

		path := r.URL.Path
		if strings.HasPrefix(path, "/api/") {
			w.Header().Set("Cache-Control", "no-store")
			s.handleAPI(w, r)
			return
		}
		if r.Method != http.MethodGet && r.Method != http.MethodHead {
			http.Error(w, "method not allowed", http.StatusMethodNotAllowed)
			return
		}
		if path == "/" || path == "/index.html" {
			w.Header().Set("Cache-Control", "no-cache")
		} else {
			w.Header().Set("Cache-Control", "no-cache")
		}
		fileServer.ServeHTTP(w, r)
	})
}

func validLocalHost(hostHeader string) bool {
	host := hostHeader
	if h, _, err := net.SplitHostPort(hostHeader); err == nil {
		host = h
	}
	host = strings.Trim(strings.ToLower(host), "[]")
	return host == "127.0.0.1" || host == "localhost" || host == "::1"
}

func writeJSON(w http.ResponseWriter, status int, v any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.WriteHeader(status)
	enc := json.NewEncoder(w)
	enc.SetEscapeHTML(false)
	_ = enc.Encode(v)
}

func writeJSONError(w http.ResponseWriter, status int, msg string) {
	writeJSON(w, status, map[string]string{"error": msg})
}

func decodeJSON(r *http.Request, dst any) error {
	if r.Body == nil {
		return nil
	}
	dec := json.NewDecoder(io.LimitReader(r.Body, 1<<20))
	err := dec.Decode(dst)
	if errors.Is(err, io.EOF) {
		return nil
	}
	if err != nil {
		return errors.New("请求内容不是有效的 JSON")
	}
	return nil
}

func (s *Server) handleAPI(w http.ResponseWriter, r *http.Request) {
	path := r.URL.Path
	if path == "/api/health" {
		if r.Method != http.MethodGet {
			writeJSONError(w, http.StatusMethodNotAllowed, "method not allowed")
			return
		}
		writeJSON(w, http.StatusOK, map[string]string{"name": "GitHubGreen", "version": s.app.version})
		return
	}
	if path == "/api/state" {
		if r.Method != http.MethodGet {
			writeJSONError(w, http.StatusMethodNotAllowed, "method not allowed")
			return
		}
		writeJSON(w, http.StatusOK, s.app.State())
		return
	}
	if r.Method != http.MethodPost {
		writeJSONError(w, http.StatusMethodNotAllowed, "method not allowed")
		return
	}
	// Custom header forces a CORS preflight for cross-site requests; the server
	// never answers preflights, protecting local state-changing APIs from CSRF.
	if r.Header.Get("X-GitHubGreen") != "1" {
		writeJSONError(w, http.StatusForbidden, "缺少请求标识")
		return
	}

	start := time.Now()
	var status = http.StatusOK
	defer func() {
		log.Printf("%s %s -> %d (%s)", r.Method, path, status, time.Since(start).Round(time.Millisecond))
	}()
	fail := func(code int, msg string) {
		status = code
		writeJSONError(w, code, msg)
	}
	respondState := func() {
		writeJSON(w, http.StatusOK, s.app.State())
	}

	switch path {
	case "/api/scan":
		state, err := s.app.ScanNow()
		if err != nil {
			if strings.Contains(err.Error(), "正在") {
				fail(http.StatusConflict, err.Error())
			} else {
				fail(http.StatusInternalServerError, err.Error())
			}
			return
		}
		writeJSON(w, http.StatusOK, state)

	case "/api/accelerate":
		resp, err := s.app.Accelerate()
		if err != nil {
			fail(http.StatusConflict, err.Error())
			return
		}
		writeJSON(w, http.StatusOK, resp)

	case "/api/accelerate/stop":
		resp, err := s.app.StopAccelerate()
		if err != nil {
			fail(http.StatusInternalServerError, err.Error())
			return
		}
		writeJSON(w, http.StatusOK, resp)

	case "/api/proxy/start":
		if err := s.app.ProxyStart(); err != nil {
			fail(http.StatusConflict, err.Error())
			return
		}
		respondState()

	case "/api/proxy/stop":
		s.app.ProxyStop()
		respondState()

	case "/api/git/apply":
		if err := s.app.GitApply(); err != nil {
			fail(http.StatusConflict, err.Error())
			return
		}
		respondState()

	case "/api/git/revert":
		if err := s.app.GitRevert(); err != nil {
			fail(http.StatusInternalServerError, err.Error())
			return
		}
		respondState()

	case "/api/hosts/apply":
		if err := s.app.HostsApply(); err != nil {
			fail(http.StatusConflict, err.Error())
			return
		}
		respondState()

	case "/api/hosts/remove":
		if err := s.app.HostsRemove(); err != nil {
			fail(http.StatusConflict, err.Error())
			return
		}
		respondState()

	case "/api/hosts/restore":
		var body struct {
			Name string `json:"name"`
		}
		if err := decodeJSON(r, &body); err != nil {
			fail(http.StatusBadRequest, err.Error())
			return
		}
		if err := s.app.HostsRestore(body.Name); err != nil {
			fail(http.StatusConflict, err.Error())
			return
		}
		respondState()

	case "/api/hosts/backup/delete":
		var body struct {
			Name string `json:"name"`
		}
		if err := decodeJSON(r, &body); err != nil {
			fail(http.StatusBadRequest, err.Error())
			return
		}
		if err := s.app.HostsDeleteBackup(body.Name); err != nil {
			fail(http.StatusConflict, err.Error())
			return
		}
		respondState()

	case "/api/convert":
		var body struct {
			URL string `json:"url"`
		}
		if err := decodeJSON(r, &body); err != nil {
			fail(http.StatusBadRequest, err.Error())
			return
		}
		resp, err := s.app.Convert(body.URL)
		if err != nil {
			fail(http.StatusBadRequest, err.Error())
			return
		}
		writeJSON(w, http.StatusOK, resp)

	case "/api/download":
		var body struct {
			URL    string `json:"url"`
			Mirror string `json:"mirror"`
		}
		if err := decodeJSON(r, &body); err != nil {
			fail(http.StatusBadRequest, err.Error())
			return
		}
		task, err := s.app.DownloadStart(body.URL, body.Mirror)
		if err != nil {
			fail(http.StatusBadRequest, err.Error())
			return
		}
		writeJSON(w, http.StatusOK, map[string]any{"task": task})

	case "/api/download/cancel", "/api/download/remove":
		var body struct {
			ID string `json:"id"`
		}
		if err := decodeJSON(r, &body); err != nil {
			fail(http.StatusBadRequest, err.Error())
			return
		}
		var err error
		if path == "/api/download/cancel" {
			err = s.app.downloads.Cancel(body.ID)
		} else {
			err = s.app.downloads.Remove(body.ID)
		}
		if err != nil {
			fail(http.StatusBadRequest, err.Error())
			return
		}
		writeJSON(w, http.StatusOK, map[string]any{"ok": true})

	case "/api/download/retry":
		var body struct {
			ID string `json:"id"`
		}
		if err := decodeJSON(r, &body); err != nil {
			fail(http.StatusBadRequest, err.Error())
			return
		}
		task, err := s.app.downloads.Retry(body.ID)
		if err != nil {
			fail(http.StatusConflict, err.Error())
			return
		}
		writeJSON(w, http.StatusOK, map[string]any{"task": task})

	case "/api/settings":
		var in Settings
		if err := decodeJSON(r, &in); err != nil {
			fail(http.StatusBadRequest, err.Error())
			return
		}
		_, warning, err := s.app.UpdateSettings(in)
		if err != nil {
			fail(http.StatusConflict, err.Error())
			return
		}
		writeJSON(w, http.StatusOK, map[string]any{"state": s.app.State(), "warning": warning})

	case "/api/update/check":
		if err := s.app.CheckUpdate(); err != nil {
			fail(http.StatusBadGateway, err.Error())
			return
		}
		respondState()

	case "/api/update/apply":
		if err := s.app.ApplyUpdate(); err != nil {
			fail(http.StatusConflict, err.Error())
			return
		}
		respondState()

	case "/api/update/restart":
		if err := s.app.ScheduleRestart(); err != nil {
			fail(http.StatusInternalServerError, err.Error())
			return
		}
		writeJSON(w, http.StatusOK, map[string]any{"ok": true})

	case "/api/quit":
		writeJSON(w, http.StatusOK, map[string]any{"ok": true})
		s.app.RequestQuit()

	case "/api/open":
		var body struct {
			Target string `json:"target"`
		}
		if err := decodeJSON(r, &body); err != nil {
			fail(http.StatusBadRequest, err.Error())
			return
		}
		if err := s.app.OpenFolder(body.Target); err != nil {
			fail(http.StatusInternalServerError, "无法打开目录: "+err.Error())
			return
		}
		writeJSON(w, http.StatusOK, map[string]any{"ok": true})

	default:
		fail(http.StatusNotFound, "接口不存在")
	}
}
