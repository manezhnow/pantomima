# Architecture rules: injected violations (run in the cloud container, 2026-12-09)

Each violation is applied alone to a clean copy; the check is what CI runs (R: cargo check + check-arch; N: dotnet build with BannedApiAnalyzers + ArchTests). Script: ci/arch-mutation.py.

| Stack | Violation | Result | rc, time | Last line |
|---|---|---|---|---|
| r | 0 baseline (no violation) | passes, as expected | rc=0 38s | check-arch: ok (/tmp/mut-r) |
| r | 1 engine→platform | CAUGHT | rc=1 1s | check-arch: 1 problem(s) |
| r | 2 clock in engine | CAUGHT | rc=1 1s | check-arch: 1 problem(s) |
| r | 3 aliased clock in engine | CAUGHT | rc=1 1s | check-arch: 1 problem(s) |
| r | 4 file I/O in model | CAUGHT | rc=1 1s | check-arch: 1 problem(s) |
| r | 5 unmarked sleep in adapter | CAUGHT | rc=1 0s | check-arch: 1 problem(s) |
| r | 6 unsafe/FFI in rpc | CAUGHT | rc=101 0s | error: could not compile `spike-rpc` (lib) due to 1 previous error |
| r | 7 rpc→platform | CAUGHT | rc=1 1s | check-arch: 1 problem(s) |
| n | 0 baseline (no violation) | passes, as expected | rc=0 43s | VSTEST_ARTIFACTS_DIRECTORY environment variable was not found, falling back to a user-private temporary directory. This is most likely caused by an outdated Microsoft.NET.Test.Sdk package reference in |
| n | 1 engine→platform | CAUGHT | rc=1 10s | VSTEST_ARTIFACTS_DIRECTORY environment variable was not found, falling back to a user-private temporary directory. This is most likely caused by an outdated Microsoft.NET.Test.Sdk package reference in |
| n | 2 clock in engine | CAUGHT | rc=1 5s | Time Elapsed 00:00:03.22 |
| n | 3 aliased clock in engine | CAUGHT | rc=1 5s | Time Elapsed 00:00:02.94 |
| n | 4 file I/O in model | CAUGHT | rc=1 4s | Time Elapsed 00:00:02.03 |
| n | 5 unmarked sleep in adapter | CAUGHT | rc=1 9s | VSTEST_ARTIFACTS_DIRECTORY environment variable was not found, falling back to a user-private temporary directory. This is most likely caused by an outdated Microsoft.NET.Test.Sdk package reference in |
| n | 6 unsafe/FFI in rpc | CAUGHT | rc=1 9s | VSTEST_ARTIFACTS_DIRECTORY environment variable was not found, falling back to a user-private temporary directory. This is most likely caused by an outdated Microsoft.NET.Test.Sdk package reference in |
| n | 7 rpc→platform | CAUGHT | rc=1 10s | VSTEST_ARTIFACTS_DIRECTORY environment variable was not found, falling back to a user-private temporary directory. This is most likely caused by an outdated Microsoft.NET.Test.Sdk package reference in |

Check code: R check-arch 331 lines of Rust plus #![forbid(unsafe_code)] in non-platform crates; N ArchTests 275 lines of C# plus BannedApiAnalyzers in the pure rings.
