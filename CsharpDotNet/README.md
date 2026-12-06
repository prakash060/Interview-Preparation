# C# / .NET interview preparation

These are runnable, production-style implementations of the concepts in
[CSharpDotnetConceptsList.txt](CSharpDotnetConceptsList.txt). Every class starts with a comment block
giving the **real-world scenario** it solves and the **interview talking points**.

- **Target framework:** `net10.0`. `global.json` pins the .NET 10 SDK and allows roll-forward to newer feature bands.
- **Solution:** `InterviewPrep.slnx`

```powershell
dotnet build InterviewPrep.slnx
```

## Projects and concepts

| # | Concept (from the list) | Project | Folder |
|---|---|---|---|
| 1 | struct, class, interface, const, readonly, static, ref, out | `CSharpConcepts.LanguageAndRuntime` | `01_Fundamentals/StructClassInterfaceRefOut`, `ConstReadonlyStatic` |
| 1 | Abstract class vs interface | `CSharpConcepts.LanguageAndRuntime` | `01_Fundamentals/AbstractClassVsInterface` |
| 1 | Access modifiers | `CSharpConcepts.LanguageAndRuntime` | `01_Fundamentals/AccessModifiers` |
| 1 | async/await and concurrency | `CSharpConcepts.LanguageAndRuntime` | `01_Fundamentals/AsyncAwaitConcurrency` |
| 1 | Modern C# features (C# 9 to 14) | `CSharpConcepts.LanguageAndRuntime` | `01_Fundamentals/ModernCSharpFeatures` |
| 2 | Authentication: Basic, JWT bearer, own token issuer, OIDC cookie login, B2B/B2C | `CSharpConcepts.WebApi` | `02_Authentication/*` |
| 3 | SOLID principles | `CSharpConcepts.LanguageAndRuntime` | `03_SolidPrinciples` |
| 4 | Stack and heap | `CSharpConcepts.LanguageAndRuntime` | `04_StackAndHeap` |
| 5 | Garbage collector end to end | `CSharpConcepts.LanguageAndRuntime` | `05_GarbageCollection` |
| 6 | Custom middleware | `CSharpConcepts.WebApi` | `06_CustomMiddleware` |
| 7 | Exception handling best practices | `CSharpConcepts.WebApi` | `07_ExceptionHandling` |
| 8 | DLL Hell and assembly versioning | `CSharpConcepts.LanguageAndRuntime` | `08_DllHellAndAssemblyVersioning` |
| 9 | System design: URL shortener | `SystemDesign.UrlShortener` | `DESIGN.md` + code |
| 9 | System design: e-commerce order system | `SystemDesign.ECommerceOrders` | `DESIGN.md` + code |
| 10 | Minimal APIs, controllers, API versioning | `CSharpConcepts.WebApi` | `10_ApiStylesAndVersioning` |
| 11 | Caching techniques | `CSharpConcepts.WebApi` | `11_CachingTechniques` |
| 12 | Resilience (Polly) | `CSharpConcepts.WebApi` | `12_ResiliencePolly` |
| 13 | Logging, telemetry, health checks | `CSharpConcepts.WebApi` | `13_LoggingTelemetryHealthChecks` |
| 14 | Performance tuning | `LanguageAndRuntime` (BenchmarkDotNet) and `WebApi` (API level) | `14_PerformanceTuning` |
| 15 | API design: rate limiting | `CSharpConcepts.WebApi` | `15_RateLimiting` |
| 15 | API design: gRPC, SignalR | `CSharpConcepts.RealTime.GrpcAndSignalR` | `Grpc/`, `SignalR/` |
| 16 | Security essentials | `CSharpConcepts.WebApi` | `16_SecurityEssentials` |

## Running each project

### Language and runtime demos (console menu)
```powershell
dotnet run --project src/CSharpConcepts.LanguageAndRuntime
```
```powershell
dotnet run --project src/CSharpConcepts.LanguageAndRuntime -- all
```
```powershell
dotnet run --project src/CSharpConcepts.LanguageAndRuntime -c Release -- bench
```

### Web API: http://localhost:5122
```powershell
dotnet run --project src/CSharpConcepts.WebApi --launch-profile http
```
Send the requests in `src/CSharpConcepts.WebApi/CSharpConcepts.WebApi.http` from Visual Studio, Rider or VS Code (REST Client).
The demo users and partner credentials are in `appsettings.Development.json`. They are development-only test values.
OIDC and B2B/B2C are fully wired, but they need your own Entra ID / External ID app registrations.
Put those values in `appsettings.json` or user-secrets.

### gRPC + SignalR: page on http://localhost:5075, gRPC on :5076
```powershell
dotnet run --project src/CSharpConcepts.RealTime.GrpcAndSignalR
```
Open http://localhost:5075 for live order tracking. `GET /demo/grpc-client/LAP-1001` exercises unary, client-streaming and server-streaming gRPC calls.

### System design: URL shortener on http://localhost:5180
```powershell
dotnet run --project src/SystemDesign.UrlShortener --launch-profile http
```

### System design: e-commerce orders on http://localhost:5190
```powershell
dotnet run --project src/SystemDesign.ECommerceOrders --launch-profile http
```
