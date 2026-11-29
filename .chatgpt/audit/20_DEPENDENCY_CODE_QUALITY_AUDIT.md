# Dependency and code-quality audit

Central package management is used. Compilation/test output reports NU1902 for test-only AngleSharp 1.3.0 and NU1903 for shipped `Microsoft.AspNetCore.Components.WebAssembly.Server` 10.0.13. The latter is HPOS-002. Production projects set warnings as errors but explicitly exempt NuGet security advisories, allowing this condition through builds.

Android compiler/analyzer warnings are tracked as HPOS-004. No full lint, duplication scan, benchmark or coverage-percentage run was performed.
