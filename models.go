package main

// Settings are user-editable options persisted in state.json.
type Settings struct {
	ProxyPort      int      `json:"proxyPort"`
	AutoAccelerate bool     `json:"autoAccelerate"`
	CustomMirrors  []string `json:"customMirrors"`
}

// DomainResult is the outcome of benchmarking one GitHub domain.
type DomainResult struct {
	Domain      string   `json:"domain"`
	IP          string   `json:"ip"`
	FallbackIPs []string `json:"fallbackIps,omitempty"`
	LatencyMs   int64    `json:"latencyMs"`
	Source      string   `json:"source"`
	OK          bool     `json:"ok"`
	TLSOnly     bool     `json:"tlsOnly,omitempty"`
	Attempts    int      `json:"attempts"`
	Error       string   `json:"error,omitempty"`
}

// SourceStatus describes whether an upstream source (GitHub520, DoH, ...) worked.
type SourceStatus struct {
	Name      string `json:"name"`
	Kind      string `json:"kind"`
	OK        bool   `json:"ok"`
	Count     int    `json:"count"`
	LatencyMs int64  `json:"latencyMs"`
	Error     string `json:"error,omitempty"`
}

// ScanResult is the latest route optimization result.
type ScanResult struct {
	At         int64          `json:"at"`
	DurationMs int64          `json:"durationMs"`
	Domains    []DomainResult `json:"domains"`
	Sources    []SourceStatus `json:"sources"`
}

// Mirror is a URL-prefix download mirror and its latest health check.
type Mirror struct {
	ID        string `json:"id"`
	Name      string `json:"name"`
	Template  string `json:"template"`
	Builtin   bool   `json:"builtin"`
	OK        bool   `json:"ok"`
	LatencyMs int64  `json:"latencyMs"`
	Error     string `json:"error,omitempty"`
	TestedAt  int64  `json:"testedAt"`
}

type BackupInfo struct {
	Name    string `json:"name"`
	Size    int64  `json:"size"`
	ModTime int64  `json:"modTime"`
}

type DownloadTask struct {
	ID           string `json:"id"`
	URL          string `json:"url"`
	MirrorChoice string `json:"mirrorChoice"`
	Filename     string `json:"filename"`
	Path         string `json:"path"`
	Source       string `json:"source"`
	SourceURL    string `json:"sourceUrl"`
	Status       string `json:"status"` // downloading | done | failed | canceled
	Total        int64  `json:"total"`
	Done         int64  `json:"done"`
	Speed        int64  `json:"speed"`
	Error        string `json:"error,omitempty"`
	CreatedAt    int64  `json:"createdAt"`
	FinishedAt   int64  `json:"finishedAt"`
}

type ProxyState struct {
	Running   bool   `json:"running"`
	Addr      string `json:"addr"`
	PACURL    string `json:"pacUrl"`
	Active    int64  `json:"active"`
	Total     int64  `json:"total"`
	Requests  int64  `json:"requests"`
	BytesUp   int64  `json:"bytesUp"`
	BytesDown int64  `json:"bytesDown"`
	Since     int64  `json:"since"`
}

type HostsState struct {
	Path           string       `json:"path"`
	Applied        bool         `json:"applied"`
	Entries        int          `json:"entries"`
	AppliedAt      int64        `json:"appliedAt"`
	Writable       bool         `json:"writable"`
	NeedsElevation bool         `json:"needsElevation"`
	Backups        []BackupInfo `json:"backups"`
}

type GitState struct {
	Installed bool     `json:"installed"`
	Managed   bool     `json:"managed"`
	BackedUp  bool     `json:"backedUp"`
	ProxyURL  string   `json:"proxyUrl"`
	Domains   []string `json:"domains"`
}

type PlatformInfo struct {
	OS           string `json:"os"`
	Arch         string `json:"arch"`
	DataDir      string `json:"dataDir"`
	DownloadsDir string `json:"downloadsDir"`
	Executable   string `json:"executable"`
	Portable     bool   `json:"portable"`
}

type BusyState struct {
	Scanning     bool `json:"scanning"`
	Accelerating bool `json:"accelerating"`
}

type StateResponse struct {
	Version   string          `json:"version"`
	Platform  PlatformInfo    `json:"platform"`
	Settings  Settings        `json:"settings"`
	Proxy     ProxyState      `json:"proxy"`
	Hosts     HostsState      `json:"hosts"`
	Git       GitState        `json:"git"`
	Scan      *ScanResult     `json:"scan"`
	Mirrors   []Mirror        `json:"mirrors"`
	Downloads []*DownloadTask `json:"downloads"`
	Busy      BusyState       `json:"busy"`
	Update    UpdateState     `json:"update"`
}

type ActionStep struct {
	Key     string `json:"key"`
	Label   string `json:"label"`
	OK      bool   `json:"ok"`
	Skipped bool   `json:"skipped,omitempty"`
	Detail  string `json:"detail"`
}

type AccelerateResponse struct {
	OK    bool           `json:"ok"`
	Steps []ActionStep   `json:"steps"`
	State *StateResponse `json:"state"`
}

type ConvertCandidate struct {
	MirrorID  string `json:"mirrorId"`
	Name      string `json:"name"`
	URL       string `json:"url"`
	Available bool   `json:"available"`
	LatencyMs int64  `json:"latencyMs"`
	Error     string `json:"error,omitempty"`
	Direct    bool   `json:"direct,omitempty"`
}

type ConvertResponse struct {
	Input       string             `json:"input"`
	TargetHost  string             `json:"targetHost"`
	IsGitHub    bool               `json:"isGitHub"`
	Candidates  []ConvertCandidate `json:"candidates"`
	Recommended int                `json:"recommended"` // index into Candidates, -1 when none
}

// persistedState is the on-disk representation in state.json.
type persistedState struct {
	Settings       Settings        `json:"settings"`
	Scan           *ScanResult     `json:"scan,omitempty"`
	Mirrors        []Mirror        `json:"mirrors,omitempty"`
	HostsAppliedAt int64           `json:"hostsAppliedAt,omitempty"`
	Downloads      []*DownloadTask `json:"downloads,omitempty"`
}

type gitBackup struct {
	ProxyURL string              `json:"proxyUrl"`
	Values   map[string][]string `json:"values"`
}
