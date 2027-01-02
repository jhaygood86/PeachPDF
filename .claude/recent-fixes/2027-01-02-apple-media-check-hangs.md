# The Apple media check hung until the macOS job's 45 minute limit

`apple.yml`'s "Check the media provider on macOS" printed `OK canPlayType` and nothing more, from 2026-12-18 on.

What the job logs show: it passed on 2026-12-17 and hung on 2026-12-18 on the same runner image. The difference found was the
`dotnet workload install` result: workload set 11.0.101.1 (`net10.0-macos` on the 26.0 SDK pack) passed, 11.0.101.2 (which adds a
27.3 pack for `net10.0-macos`) hung. The workload is not pinned, so this arrives without a commit.

The likely mechanism, **not confirmed on a Mac**: the example waited for its checks on the main thread with no run loop, and the second
check opens an `AVURLAsset` and reads it synchronously. `Program.cs` now runs `NSApplication` on the main thread and the checks beside
it, gives each check 90 s, prints `/usr/bin/sample`'s stacks for one that does not finish, and writes the report after every line. The
workflow step has its own 10 minute limit. If a check still hangs, the sample in the job log says where; fix from that, not from the
theory above. `PeachBrackets.Media.Apple` itself is unchanged.
