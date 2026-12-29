// SPDX-License-Identifier: GPL-3.0-only
package main

import (
	"bufio"
	"context"
	"encoding/binary"
	"encoding/json"
	"github.com/metacubex/mihomo/adapter"
	C "github.com/metacubex/mihomo/constant"
	"io"
	"net/netip"
	"os"
	"strings"
	"time"
)

// Single HTTPS connection. No listening sockets. .NET retains TLS ownership.
// Framing: 4-byte big-endian JSON size, JSON, one status byte, then raw TLS.
func filePipe() bool {
	in := bufio.NewReader(os.Stdin)
	var count uint32
	if binary.Read(in, binary.BigEndian, &count) != nil || count > 28<<20 || count == 0 {
		return false
	}
	data := make([]byte, count)
	if _, err := io.ReadFull(in, data); err != nil {
		return false
	}
	var hello struct {
		Body string
		Id   int
		Host string
	}
	if json.Unmarshal(data, &hello) != nil || len(hello.Body) > maxSize || !fileHost(hello.Host) {
		return false
	}
	rows, _, _ := parse(hello.Body)
	if hello.Id < 0 || hello.Id >= len(rows) || len(rows) > 4096 {
		return false
	}
	m, e := prepare(rows[hello.Id], hello.Id)
	if e.Reason != "" {
		return false
	}
	proxy, err := adapter.ParseProxy(m)
	if err != nil {
		return false
	}
	defer proxy.Close()
	ctx, cancel := context.WithTimeout(context.Background(), 9*time.Second)
	conn, err := proxy.DialContext(ctx, targetMeta(hello.Host, 443))
	cancel()
	if err != nil {
		return false
	}
	defer conn.Close()
	if _, err = os.Stdout.Write([]byte{1}); err != nil {
		return false
	}
	done := make(chan struct{}, 2)
	go func() { _, _ = io.Copy(conn, in); done <- struct{}{} }()
	go func() { _, _ = io.Copy(os.Stdout, conn); done <- struct{}{} }()
	<-done
	return true
}

func targetMeta(host string, port uint16) *C.Metadata {
	meta := &C.Metadata{NetWork: C.TCP, DstPort: port}
	if addr, err := netip.ParseAddr(host); err == nil {
		meta.DstIP = addr
	} else {
		meta.Host = host
	}
	return meta
}
func fileHost(host string) bool {
	if addr, err := netip.ParseAddr(host); err == nil {
		return addr.Is6() && addr.Zone() == "" && addr.As16()[0]&0xe0 == 0x20
	}
	if len(host) > 253 || !strings.Contains(host, ".") {
		return false
	}
	for _, c := range host {
		if !(c == '.' || c == '-' || c >= '0' && c <= '9' || c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z') {
			return false
		}
	}
	return true
}
