// SPDX-License-Identifier: GPL-3.0-only
// Single-request checker. It has no listener, config loader, background mode or update mechanism.
package main

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"github.com/metacubex/mihomo/adapter"
	"github.com/metacubex/mihomo/common/convert"
	"github.com/metacubex/mihomo/log"
	"go.yaml.in/yaml/v3"
	"io"
	"net"
	"net/http"
	"net/netip"
	"net/url"
	"os"
	"runtime/debug"
	"strconv"
	"strings"
	"sync"
	"time"
	"unicode"
)

type request struct {
	Body   string
	Target string
	Ids    []int
}
type entry struct {
	Id                 int
	Name, Kind, Reason string
}
type sample struct {
	Id            int
	Bytes, Millis int64
	Status        string
}
type response struct {
	Error, Format string
	Entries       []entry
	Samples       []sample
	Rejected      int
}
type config = map[string]any

const maxSize = 4 << 20

func clean(s string) string {
	r := []rune(strings.Map(func(c rune) rune {
		if unicode.IsControl(c) || unicode.Is(unicode.Cf, c) || c == '#' || c == '%' {
			return ' '
		}
		return c
	}, s))
	if len(r) > 80 {
		r = r[:80]
	}
	return strings.TrimSpace(string(r))
}
func field(m config, k string) string {
	if m[k] == nil {
		return ""
	}
	return fmt.Sprint(m[k])
}
func parse(s string) ([]config, string, int) {
	s = strings.TrimSpace(strings.TrimPrefix(s, "\ufeff"))
	form := "URI"
	if decoded, e := convert.TryDecodeBase64(strings.Join(strings.Fields(s), "")); e == nil && len(decoded) > 0 {
		s = strings.TrimSpace(strings.TrimPrefix(string(decoded), "\ufeff"))
		form = "Base64"
	}
	var doc struct {
		Proxies   []config       `yaml:"proxies"`
		Providers map[string]any `yaml:"proxy-providers"`
	}
	if yaml.Unmarshal([]byte(s), &doc) == nil {
		if len(doc.Proxies) > 0 {
			return doc.Proxies, "Clash / Mihomo", 0
		}
		if len(doc.Providers) > 0 {
			return nil, "providers", 0
		}
	}
	var lines []config
	rejected := 0
	for _, line := range strings.Split(s, "\n") {
		line = strings.TrimSpace(line)
		if line == "" || strings.HasPrefix(line, "#") {
			continue
		}
		if len(lines)+rejected >= 4096 {
			return nil, "limit", 0
		}
		if !strings.Contains(line, "://") {
			rejected++
			continue
		}
		got := oneURI(line)
		if got != nil {
			lines = append(lines, got)
		} else {
			rejected++
		}
	}
	return lines, form, rejected
}
func oneURI(s string) (result config) {
	defer func() {
		if recover() != nil {
			result = nil
		}
	}()
	u, err := url.Parse(s)
	if err == nil && (u.Scheme == "http" || u.Scheme == "https" || u.Scheme == "socks5" || u.Scheme == "socks5h" || u.Scheme == "socks") {
		if u.Port() == "" || u.Hostname() == "" || u.RawQuery != "" || (u.Path != "" && u.Path != "/") {
			return nil
		}
		kind := "socks5"
		if strings.HasPrefix(u.Scheme, "http") {
			kind = "http"
		}
		username := u.User.Username()
		password, has := u.User.Password()
		if !has && username != "" {
			if b, e := convert.TryDecodeBase64(username); e == nil && bytes.Contains(b, []byte(":")) {
				username, password, _ = strings.Cut(string(b), ":")
			}
		}
		return config{"type": kind, "server": u.Hostname(), "port": u.Port(), "username": username, "password": password, "name": u.Fragment, "tls": u.Scheme == "https"}
	}
	got, err := convert.ConvertsV2Ray([]byte(s))
	if err != nil || len(got) != 1 {
		return nil
	}
	return got[0]
}

// Accept only data for outbound transports. Never pass paths, scripts, resolver,
// dialer, system options, subscriptions, provider rules or local certificates through.
var allowed = strings.Fields("type server port ip-version username password cipher uuid alterId alter-id tls sni servername alpn client-fingerprint network flow udp ws-opts http-opts h2-opts grpc-opts reality-opts plugin plugin-opts packet-encoding encryption obfs obfs-password auth-str up down token congestion-controller udp-relay-mode reduce-rtt heartbeat-interval disable-sni")

func copyOptions(v any, depth int) any {
	if depth > 5 {
		return nil
	}
	switch x := v.(type) {
	case map[string]any:
		out := config{}
		for k, val := range x {
			low := strings.ToLower(strings.ReplaceAll(k, "_", "-"))
			if strings.Contains(low, "cert") || strings.Contains(low, "private") || strings.Contains(low, "file") || strings.Contains(low, "dialer") || strings.Contains(low, "proxy") || strings.Contains(low, "insecure") || strings.Contains(low, "download") || strings.Contains(low, "upload-settings") {
				continue
			}
			out[k] = copyOptions(val, depth+1)
		}
		return out
	case []any:
		out := make([]any, 0, len(x))
		for _, el := range x {
			out = append(out, copyOptions(el, depth+1))
		}
		return out
	case string, bool, int, uint64, float64, []string, map[string]string:
		return x
	}
	return nil
}
func prepare(m config, id int) (config, entry) {
	name := clean(field(m, "name"))
	kind := strings.ToLower(field(m, "type"))
	if name == "" {
		name = fmt.Sprintf("节点 %d", id+1)
	}
	e := entry{Id: id, Name: name, Kind: clean(kind)}
	switch kind {
	case "http", "socks5", "ss", "ssr", "trojan", "vless", "vmess", "tuic", "hysteria2", "hysteria", "anytls":
	default:
		e.Reason = "未支持的类型"
		return nil, e
	}
	port, err := strconv.Atoi(field(m, "port"))
	host := field(m, "server")
	if err != nil || port < 1 || port > 65535 || len(host) == 0 || len(host) > 253 || strings.ContainsAny(host, " /?#@\r\n\t") {
		e.Reason = "地址或端口无效"
		return nil, e
	}
	if field(m, "dialer-proxy") != "" || field(m, "private-key") != "" || field(m, "certificate") != "" || field(m, "ports") != "" || field(m, "realm-opts") != "" {
		e.Reason = "需要额外配置"
		return nil, e
	}
	if plugin := field(m, "plugin"); plugin != "" && plugin != "obfs" && plugin != "v2ray-plugin" {
		e.Reason = "外部扩展不支持"
		return nil, e
	}
	out := config{}
	for _, k := range allowed {
		if v, ok := m[k]; ok {
			if val := copyOptions(v, 0); val != nil {
				out[k] = val
			}
		}
	}
	out["name"] = fmt.Sprintf("node-%d", id)
	out["type"] = kind
	out["port"] = port
	if strings.ContainsAny(host, "[]:%") {
		if strings.HasPrefix(host, "[") && strings.HasSuffix(host, "]") {
			host = host[1 : len(host)-1]
		}
		addr, err := netip.ParseAddr(host)
		if err != nil || !addr.Is6() || addr.Zone() != "" {
			e.Reason = "IPv6 地址无效"
			return nil, e
		}
		out["server"] = addr.String()
	}
	out["skip-cert-verify"] = false
	return out, e
}
func measure(m config, id int, u *url.URL) (res sample) {
	start := time.Now()
	res = sample{Id: id, Status: "配置不兼容"}
	defer func() {
		res.Millis = time.Since(start).Milliseconds()
		if recover() != nil {
			res.Status = "节点配置错误"
		}
	}()
	proxy, err := adapter.ParseProxy(m)
	if err != nil {
		return
	}
	defer proxy.Close()
	ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
	defer cancel()
	tr := &http.Transport{DisableCompression: true, DisableKeepAlives: true, TLSHandshakeTimeout: 8 * time.Second,
		DialContext: func(c context.Context, network, address string) (net.Conn, error) {
			port := 443
			if u.Port() != "" {
				port, _ = strconv.Atoi(u.Port())
			}
			return proxy.DialContext(c, targetMeta(u.Hostname(), uint16(port)))
		}}
	defer tr.CloseIdleConnections()
	client := &http.Client{Transport: tr, CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }}
	req, err := http.NewRequestWithContext(ctx, "GET", u.String(), nil)
	if err != nil {
		return
	}
	req.Header.Set("Range", "bytes=0-1048575")
	res.Status = "连接失败"
	resp, err := client.Do(req)
	if err != nil {
		if ctx.Err() != nil {
			res.Status = "超时"
		}
		return
	}
	defer resp.Body.Close()
	if resp.StatusCode != 200 && resp.StatusCode != 206 {
		res.Status = fmt.Sprintf("HTTP %d", resp.StatusCode)
		return
	}
	res.Bytes, err = io.Copy(io.Discard, io.LimitReader(resp.Body, 1<<20))
	if err != nil || res.Bytes == 0 {
		res.Status = "读取失败"
		return
	}
	res.Status = "成功"
	return
}
func execute(req request) (r response) {
	defer func() {
		if recover() != nil {
			r = response{Error: "节点格式异常"}
		}
	}()
	if len(req.Body) == 0 || len(req.Body) > maxSize {
		r.Error = "订阅为空或超过 4 MiB"
		return
	}
	rows, format, bad := parse(req.Body)
	r.Format = format
	r.Rejected = bad
	if format == "providers" {
		r.Error = "只含远程代理集合，请改用包含 proxies 的节点订阅"
		return
	}
	if len(rows) > 4096 || format == "limit" {
		r.Error = "订阅超过 4096 项"
		return
	}
	if len(rows) == 0 {
		r.Error = "未发现节点，请检查订阅是否过期或换用 Clash 格式"
		return
	}
	configs := make([]config, len(rows))
	for i, m := range rows {
		v, e := prepare(m, i)
		configs[i] = v
		r.Entries = append(r.Entries, e)
	}
	if len(req.Ids) == 0 {
		return
	}
	u, err := url.Parse(req.Target)
	if err != nil || u.Scheme != "https" || u.User != nil || u.Hostname() == "" || (u.RawQuery != "" && req.Target != "https://speed.cloudflare.com/__down?bytes=1048576") || u.Fragment != "" || (u.Port() != "" && u.Port() != "443") || len(req.Ids) > 5 {
		r.Error = "测试参数无效"
		return
	}
	seen := map[int]bool{}
	for _, id := range req.Ids {
		if id < 0 || id >= len(rows) || configs[id] == nil || seen[id] {
			r.Error = "选中的节点不可用"
			return
		}
		seen[id] = true
	}
	var wg sync.WaitGroup
	r.Samples = make([]sample, len(req.Ids))
	for i, id := range req.Ids {
		wg.Add(1)
		go func(i, id int) { defer wg.Done(); r.Samples[i] = measure(configs[id], id, u) }(i, id)
	}
	wg.Wait()
	r.Entries = nil
	return
}

func main() {
	debug.SetMemoryLimit(192 << 20)
	log.SetLevel(log.SILENT)
	if len(os.Args) == 2 && os.Args[1] == "file-pipe" {
		if !filePipe() {
			os.Exit(3)
		}
		return
	}
	var req request
	if json.NewDecoder(io.LimitReader(os.Stdin, 28<<20)).Decode(&req) != nil {
		os.Exit(2)
	}
	json.NewEncoder(os.Stdout).Encode(execute(req))
}
