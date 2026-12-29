package main

import (
	"context"
	"github.com/metacubex/mihomo/component/resolver"
	"testing"
)

func TestIPv6(t *testing.T) {
	ips, err := resolver.LookupIPv6(context.Background(), "localhost")
	if err != nil || len(ips) == 0 {
		t.Fatal(err)
	}
	t.Log(ips)
}
func TestFileHosts(t *testing.T) {
	for _, host := range []string{"::1", "ff01::1", "::", "fd00::1", "fe80::1", "::ffff:127.0.0.1", "2001:db8::1%lo", "127.0.0.1", "bad.host/"} {
		if fileHost(host) {
			t.Fatal(host)
		}
	}
	if !fileHost("2001:db8::12") || !fileHost("cdn.syncflow.test") {
		t.Fatal("download address")
	}
	if !targetMeta("2001:db8::12", 443).DstIP.Is6() {
		t.Fatal("expected IPv6")
	}
}
