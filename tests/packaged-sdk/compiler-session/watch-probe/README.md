Run with the built or packaged update agent:

```sh
bash tests/packaged-sdk/compiler-session/watch-probe/run.sh /path/to/DotKt.UpdateAgent.dll
```

The probe uses the SDK's Roslyn to emit a small .NET app and real EnC deltas.
It launches the app with the startup hook and uses the same-user update pipe.
It deliberately discards an Apply reply and a Notify reply, then queries the
same app from a new connection after observing the effects. The tests also
distinguish a handler failure after successful application from a runtime
refusal with an unknown receipt. They require no prepared Kotlin build plan
or external package restore, and put artifacts under the worktree's build
directory.
