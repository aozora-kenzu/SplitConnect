# SplitConnect v1.1.2

Release Date: 2026-12-21

Exclusive proxy port binding & serialized start/stop lifecycle.

### Added
- Added 4 regression xUnit tests in `LocalProxyServerTests` covering duplicate listener port conflict (`SocketError.AddressAlreadyInUse`), rejection of externally occupied loopback ports, concurrent `StartRuleAsync` port-sharing races, and same-rule restart on the same port (57 tests total).

### Fixed
- Removed `SocketOptionName.ReuseAddress` and enabled `ExclusiveAddressUse` on Windows in `LocalProxyServer.Start()` so two listeners (internal or external processes) cannot silently share the same loopback port, with clean listener/CTS disposal on bind failure.
- Serialized `StartRuleAsync`, `StopRuleAsync`, and `StopAllAsync` in `ProxyManagerService` using a `SemaphoreSlim` (invoking `RuleRunningStateChanged` outside the lock and guarding `DisposeAsync` against double-disposal) to eliminate concurrent-start port race conditions.
