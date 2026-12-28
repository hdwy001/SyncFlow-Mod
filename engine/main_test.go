package main

import (
	"bytes"
	"encoding/base64"
	"encoding/json"
	"github.com/metacubex/mihomo/adapter"
	"testing"
)

const mixed = `proxies:
 - {name: 港A, type: ss, server: example.org, port: 443, cipher: aes-128-gcm, password: fake-password}
 - {name: JP, type: vless, server: example.org, port: 443, uuid: 3e5362bd-e53c-4a0d-b3b6-8814aec7d0cf, tls: true, network: ws, ws-opts: {path: /test, headers: {Host: example.org}}}
 - {name: Test, type: tuic, server: example.org, port: 443, uuid: 3e5362bd-e53c-4a0d-b3b6-8814aec7d0cf, password: fake-password}
 - {name: Test2, type: trojan, server: example.org, port: 443, password: fake-password}
 - {name: Test3, type: vmess, server: example.org, port: 443, uuid: 3e5362bd-e53c-4a0d-b3b6-8814aec7d0cf, alterId: 0, cipher: auto}
 - {name: Test4, type: hysteria2, server: example.org, port: 443, password: fake-password}
 - {name: Test5, type: anytls, server: example.org, port: 443, password: fake-password}
proxy-groups:
 - {name: GLOBAL, type: select, proxies: [JP]}
rules: [MATCH,DIRECT]
`

func TestFormats(t *testing.T) {
	for _, s := range []string{mixed, base64.RawStdEncoding.EncodeToString([]byte(mixed))} {
		rows, _, _ := parse(s)
		if len(rows) != 7 {
			t.Fatal(len(rows))
		}
		for i, m := range rows {
			opt, e := prepare(m, i)
			if e.Reason != "" {
				t.Fatal(e)
			}
			p, err := adapter.ParseProxy(opt)
			if err != nil {
				t.Fatal(e.Kind, err)
			}
			p.Close()
			t.Log("adapter", e.Kind)
		}
		reply := execute(request{Body: s})
		raw, _ := json.Marshal(reply)
		if bytes.Contains(raw, []byte("fake-password")) || bytes.Contains(raw, []byte("example.org")) {
			t.Fatal("unexpected metadata")
		}
	}
}
func TestLines(t *testing.T) {
	plain := "trojan://fake-password@example.org:443#Tokyo\nvless://3e5362bd-e53c-4a0d-b3b6-8814aec7d0cf@example.org:443?security=tls&type=ws&path=%2Fws#A\nss://" + base64.RawStdEncoding.EncodeToString([]byte("aes-128-gcm:fake-password")) + "@example.org:443#HK\nsocks5://u:p%40ss@example.org:1234#t\nhttp://proxy.test:1234\nnot-a-node"
	for _, s := range []string{plain, base64.StdEncoding.EncodeToString([]byte(plain)), base64.RawURLEncoding.EncodeToString([]byte(plain))} {
		got := execute(request{Body: s})
		if len(got.Entries) != 5 || got.Rejected != 1 {
			t.Fatal(got)
		}
		rows, _, _ := parse(s)
		if rows[3]["password"] != "p@ss" {
			t.Fatal("unescape")
		}
		for i, m := range rows {
			v, e := prepare(m, i)
			if e.Reason != "" {
				t.Fatal(e)
			}
			p, err := adapter.ParseProxy(v)
			if err != nil {
				t.Fatal(err)
			}
			p.Close()
		}
	}
}
func TestValidation(t *testing.T) {
	for _, s := range []string{"", "<html>login</html>", "proxy-providers:\n  external: {type: http, url: 'https://example.org/'}"} {
		if execute(request{Body: s}).Error == "" {
			t.Fatal("unexpected success")
		}
	}
	if execute(request{Body: mixed, Target: "https://example.org/", Ids: []int{0, 0}}).Error == "" {
		t.Fatal("duplicate")
	}
	if execute(request{Body: mixed, Target: "http://example.org/", Ids: []int{0}}).Error == "" {
		t.Fatal("plaintext")
	}
	m, e := prepare(config{"type": "ss", "server": "proxy.test", "port": "443", "plugin-opts": config{"private-key": "foo", "skip-cert-verify": true}, "interface-name": "lan", "skip-cert-verify": true}, 1)
	if e.Reason != "" || m["skip-cert-verify"] != false || m["interface-name"] != nil || len(m["plugin-opts"].(config)) > 0 {
		t.Fatal("unexpected configuration")
	}
}
