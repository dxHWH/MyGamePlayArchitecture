# Object pool regression checks

Run with the .NET 9 SDK from the repository root:

```powershell
dotnet run --project Tests/Framework/ObjectPool.Regression.csproj
```

This standalone executable compiles the production pool source and requires no test packages or Unity editor. It covers copied and foreign leases, default leases, reentrant callbacks, failed callbacks and factories, explicit disposal of failed instances, atomic growth, capacity limits, and pool disposal. Unity Actor lifecycle and physics are checked separately in the Unity regression runner.
