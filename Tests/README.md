# Gameplay regression

Run the Unity suite from PowerShell with the matching installed Editor:

```powershell
./Tests/Run-UnityRegression.ps1 -Wait
./Tests/Run-UnityRegression.ps1 -EntryPoint GameplayStartupRegression.RunPlayMode -Wait
```

Use `-UnityPath 'C:/.../Editor/Unity.exe'` to select an Editor explicitly. Omitting `-Wait` launches the run and prints its process ID and artifact paths. A normal Unity license must be available to the process.

The runner copies `Assets`, `Packages`, and `ProjectSettings` into a new temporary project, then adds the test scripts there. It never opens or changes the original project's scene and does not stop an already running Editor. Test scripts live outside `Assets`, so they do not enter ordinary game builds. The temporary project and logs are retained for diagnosis.

The suite enters real Play Mode in `SoulDecayScene`. It invokes the World phase callbacks and advances actual Unity physics at a controlled 0.02-second step. Keyboard and mouse assertions use Unity's Input System; the UI check builds and renders a blocking canvas before testing the click. This provides deterministic coverage of:

- World phase masks, initialization, disable/reactivation, mutation during dispatch, and deferred-return boundaries.
- Actor lifecycle hooks, instance reuse, single `BeginPlay`, immediate retirement, and duplicate return requests.
- SoulDecay spawn clearance, movement in 100 paths, wall blocking/sliding, input release, pause, possession, faction changes, sleeping contacts, one-time death scoring, and match end.
- Pooled body and AI reset, timer cancellation, delayed corpse return, and scene cleanup.

`gameplay-regression-results.txt` records each assertion and a final pass/failure count. `unity-regression.log` includes import, compilation, and runtime output. The Editor exits nonzero on a failed assertion or harness exception. This automated suite does not replace a visual playthrough of rendering or camera behavior.

The second entry point is a native PlayerLoop smoke test. It lets Unity drive input, World phases, physics, and timers normally: it tests startup, keyboard movement, timer-driven AI spawning, ten possession and reuse cycles, delayed corpse returns, switching to Demo2 and possessing its prefab via the event system, then reloading SoulDecay. The isolated test ignores Editor/Game View focus for input, following Unity Input System's own test fixture; a headless Editor has no focused Game View. It also fails on Unity error/exception logs and writes `gameplay-startup-results.txt`.

The deterministic suite deliberately throws `EXPECTED_REGRESSION_BEGINPLAY_FAILURE` once to verify that failed initialization cannot enter dispatch or return as a usable pooled instance. That marked exception is expected; its replacement and subsequent dispatch are asserted by the suite.
