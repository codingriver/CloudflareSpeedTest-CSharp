# Deterministic regression checks

Run with the .NET 8 SDK:

```sh
dotnet run --project Tests/CloudflareST.RegressionTests.csproj
```

The console harness exits nonzero on failure. It only starts local loopback HTTP/TLS fixtures and uses temporary output files. It does not need network access, external test packages, proxy configuration, or changes to certificate trust stores. Its self-signed TLS server intentionally checks that certificate validation fails; successful body/filtering checks use HTTP fixtures.

The 21 checks cover IP pinning and Host/SNI preservation, fresh connections, response status and body length, timeouts, resets, TLS rejection, cancellation, bounded scheduling, and download filtering. Runner checks exercise the default opt-out path, HTTPing with `-dd -stability` on separate endpoints, duplicate and capped candidates, mixed pass and budget-incomplete results, JSON progress, and preservation of existing outputs when cancellation occurs during a request.
