# SplitConnect v1.1.3

Release Date: 2027-01-02

Rule edit restarts, duplicate port guard & OpenVPN driver/state fixes.

### Added
- Added regression xUnit tests in `AppLauncherAndStorageTests`, `LocalProxyServerTests`, and `OpenVpnServiceTests` covering `AppRouteRule.EvaluateEditImpact`, `ProxyManagerService.FindDuplicatePortRule`, OpenVPN `UseWintun = false` driver selection, and early OpenVPN startup failure state transitions (60 tests total).

### Fixed
- Centralized active rule edit impact evaluation (`AppRouteRule.EvaluateEditImpact`) so editing `ExecutablePath`, `ProfileFolderName`, `ExtraArguments`, `UseBoundDns` (browser mode), `LocalPort`, `UseIsolatedProfile`, or `LaunchMode` reliably restarts affected running apps (and cleans up the previous Firefox Main Profile when profile/executable changes) without restarting the proxy when proxy settings are unchanged.
- Added duplicate local port validation (`ProxyManagerService.FindDuplicatePortRule`) in `RuleEditorDialog` and `MainWindowViewModel` so two rules cannot be saved with the same loopback port.
- Updated `OpenVpnService.ResolveEffectiveWindowsDriver` to honor `profile.UseWintun` when `TAP-Windows6` is unavailable instead of unconditionally falling back to Wintun.
- Fixed OpenVPN early startup failure handling (`OpenVpnService` & `MainWindowViewModel`) so failed launches immediately transition status to `Error` (preventing stale `Disconnect` button states), log TAP retry failures, reset orphaned active states on disconnect, and avoid duplicate error toasts.
