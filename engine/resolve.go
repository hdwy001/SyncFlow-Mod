// SPDX-License-Identifier: GPL-3.0-only
package main

import (
	"context"
	"net"
	"net/netip"

	"github.com/metacubex/mihomo/component/resolver"
)

// Use the host lookup path (including local host mappings) in this helper
// process. A proxy's remote name resolution is still up to the proxy.
type hostLookup struct{ resolver.Resolver }

func (hostLookup) LookupIP(ctx context.Context, name string) ([]netip.Addr, error) {
	return net.DefaultResolver.LookupNetIP(ctx, "ip", name)
}
func (hostLookup) LookupIPv4(ctx context.Context, name string) ([]netip.Addr, error) {
	return net.DefaultResolver.LookupNetIP(ctx, "ip4", name)
}
func (hostLookup) LookupIPv6(ctx context.Context, name string) ([]netip.Addr, error) {
	return net.DefaultResolver.LookupNetIP(ctx, "ip6", name)
}
func init() {
	resolver.DisableIPv6 = false
	resolver.SystemResolver = hostLookup{resolver.SystemResolver}
}
