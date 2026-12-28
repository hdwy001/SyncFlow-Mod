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
	"net"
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
	if json.Unmarshal(data, &hello) != nil || len(hello.Body) > maxSize || len(hello.Host) > 253 || !strings.Contains(hello.Host, ".") || net.ParseIP(hello.Host) != nil {
		return false
	}
	for _, c := range hello.Host {
		if !(c == '.' || c == '-' || c >= '0' && c <= '9' || c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z') {
			return false
		}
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
	conn, err := proxy.DialContext(ctx, &C.Metadata{NetWork: C.TCP, Host: hello.Host, DstPort: 443})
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
