# Taskbar UI Automation termination investigation

## Observation

On one Windows 11 24H2 machine (build 26100.9445, x64, .NET Desktop Runtime 10.0.16), a .NET apphost querying descendants of the primary taskbar can exit with code 0 before the query returns. The same probe launched as `dotnet TaskbarUiaProbe.dll` returned normally. Both console and Windows GUI apphosts reproduced the exit. Renaming the apphost to `dotnet.exe` did not change the result. The original shared `TaskbarButtons.Read` reproduced it on both MTA and STA threads.

The same managed-root exit and native-query success were also observed using the machine's installed .NET 10.0.15 Desktop Runtime.

Code 0 alone does not distinguish normal completion from termination. The affected probes did not print their post-query marker or managed `ProcessExit` marker. A debugger observed process exit with code 0; breakpoints set on the target's `ntdll!RtlExitUserProcess` and `ntdll!NtTerminateProcess` were not observed to hit. This does not prove which component or process caused the termination, and cannot rule out other termination paths. The process had Trend Micro modules loaded, but no causal attribution has been established.

## Narrowing the query

On the affected machine, the primary taskbar exposed an input-site child and a separate `ReBarWindow32` child. Querying descendants of the input site completed and found the taskbar buttons. Asking for the ReBar child's children caused the apphost probe to exit; the same query under `dotnet.exe` completed. Querying the ReBar's band count directly with `SendMessageTimeout` returned successfully, so that single message is not sufficient to reproduce the observed failure. This does not identify the failing API inside the UI Automation query.

The .NET [client-side provider registration](https://source.dot.net/UIAutomationClientSideProviders/MS/Internal/AutomationProxies/Main.cs.html) maps `ReBarWindow32` to a ReBar proxy. That is a useful investigation lead, not evidence that the proxy or any security product is the cause.

An additional debugger run captured the target entering `VirtualAllocEx` and then `WriteProcessMemory` while the managed ReBar query was in progress. The stacks included `WindowsRebar.RebarBandItem.get_HwndBand` and `XSendMessage.XSend` in `UIAutomationClientSideProviders`; the former also included `RemoteMemoryBlock..ctor`. In a further run the debugger attempted to step out from `WriteProcessMemory`; the next reported event was process exit, code 0, without an observed return. The query did not print its completion marker. Debugging may affect timing, and these observations do not identify which component requested termination. These cross-process operations are part of the [.NET proxy implementation](https://source.dot.net/UIAutomationClientSideProviders/MS/Internal/AutomationProxies/CommonXSendMessage.cs.html); their presence is not evidence of malicious behavior.

In another debugger run, the process handle passed to `WriteProcessMemory` identified the same `explorer.exe` process that owned the queried ReBar window. That narrows the observed operation to the expected legacy-control proxy path; it still does not attribute the subsequent termination.

An independent .NET apphost using the native `IUIAutomation` COM interface completed the same full-tree button query with a cache 20 consecutive times on this machine. A later probe put both API choices in the same executable: five native queries completed, while five managed root and five managed ReBar queries exited before returning. In one comparison per taskbar, the native and managed clients returned identical automation IDs and bounding rectangles for all 37 primary and 31 secondary buttons. The managed comparison was hosted by `dotnet.exe`, because the unmodified managed apphost exits on the primary taskbar. This is evidence for investigating differences between the client paths, not proof of which component is responsible or of compatibility on other machines.

With the same two user-mode API breakpoints and the same executable under the debugger, one managed ReBar query hit both breakpoints and exited without returning; one native full-tree query hit neither breakpoint in the client process and completed normally. This comparison does not rule out other APIs, activity in other processes, or a timing effect from debugging.

## Reproduction

The standalone probe prints no button names or automation IDs. It requires a Windows desktop session with a primary taskbar and the .NET 10 Desktop SDK. Build once, then run each query in a separate process:

```powershell
dotnet build tools/TaskbarUiaProbe/TaskbarUiaProbe.csproj -c Release
$probe = 'tools/TaskbarUiaProbe/bin/Release/net10.0-windows10.0.19041.0/TaskbarUiaProbe.exe'
$dll = 'tools/TaskbarUiaProbe/bin/Release/net10.0-windows10.0.19041.0/TaskbarUiaProbe.dll'
& $probe children; "exit=$LASTEXITCODE"
& $probe root; "exit=$LASTEXITCODE"
& $probe site; "exit=$LASTEXITCODE"
& $probe rebar; "exit=$LASTEXITCODE"
& $probe native; "exit=$LASTEXITCODE"
dotnet $dll root; "exit=$LASTEXITCODE"
```

On the affected machine, apphost `children`, `site` and `native` printed `COMPLETED` and `PROCESS_EXIT`; apphost `root` and `rebar` stopped after `BEGIN`, with exit code 0. The `dotnet` host's `root` query completed. `SCOPE_NOT_FOUND` means that the selected child does not exist on that system; it is not a passing query. A process that hangs needs to be terminated by the person running the experiment. Results may depend on the desktop, installed software, taskbar implementation and versions.

## Candidate and validation so far

The current experimental candidate uses the native UIA COM client for full reads, point lookups and group-filtered searches. It keeps the original search scopes and group matching, without depending on the input site's class name. A separate experimental branch retains the alternative of narrowing the primary Windows 11 taskbar search. Neither candidate is process isolation: neither can guarantee containment of a native or external process termination.

- The actual shared methods returned the pinned group on the primary and secondary taskbars; on each, five comparisons with the original code running under `dotnet.exe` returned identical group rectangles.
- With the installed .NET 10.0.15 runtime, point and group lookups each completed three times on both taskbars, with the expected group found.
- An instrumented, isolated test build of the Background program completed prewarming on both taskbars, remained alive through three pipe-driven click/show/hide cycles, and completed a cache-miss group lookup. Its pipe and window names and the process-name filter used to close other flyouts were changed for the experiment so it did not reuse or terminate the installed flyout. Both framework-dependent and self-contained builds were exercised.
- With the installed .NET 10.0.15 runtime, prewarming and group lookup completed, but an initial check at a fixed 400 ms did not observe the window on screen. A subsequent three-cycle run that polled for up to two seconds did observe it each time. This does not establish a display-latency bound.
- In a further isolated run, a posted Escape key message parked the warm window without ending its process, and two later requests showed it again. Instrumentation reported eight items in the displayed `ItemsControl`, matching the eight shortcut entries in that test group's configuration. This checks the count, not the correctness of each item, and is not a physical-key test.
- On the installed .NET 10.0.15 runtime, a subsequent isolated run completed 30 pipe-driven show/park cycles and 30 cache-miss group lookups in the same warm process; all 30 showings reported the expected item count. These were not physical clicks.
- A direct cold launch of the isolated Background build showed an on-screen window, loaded the expected eight items and completed the group lookup; a posted Escape message then closed the process. This used a direct executable launch and a posted message, not a pinned-shortcut click or physical key.
- An isolated watcher build, given a simulated cursor position, found the button and requested a warm show. This was not a physical hover test.
- A separate interactive desktop test creates a temporary WPF window and checks full reads, point lookups, the group-filtered query and its fallback. In forced Windows 10 mode it also exercises menu and split-button control types and name matching using a test-owned hidden task-list window. It can be run with `dotnet test tests/TaskbarGroups.UIAutomation.Tests/TaskbarGroups.UIAutomation.Tests.csproj -c Release`.
- The solution built, 114 existing core tests passed, and two new interactive desktop tests passed. The new tests also passed with `TBGF_AS_WINDOWS10=1` on Windows 11; this exercises a code path, not an actual Windows 10 taskbar. These tests do not cover the native termination, real physical input or the complete compatibility matrix.
- A 500-iteration native read on the affected desktop completed without missing the pinned group; sampled handle count remained 408 after forced collections. This single short run is not a general leak or performance guarantee.
- A manually assembled unsigned MSIX was packed from the self-contained staging output with the Windows SDK; inspection confirmed that the manifest, both executables and the interop DLL were present. It was not signed, registered or run, and this was not the complete Store release script.
- A manual dispatch of the existing installer workflow in the fork returned HTTP 404, and the fork's Actions API listed no registered workflows. The local publish checks are not an Inno installer build or a CI result.

A separate persistent-helper prototype detected a simulated child exit and killed a deliberately hung child after a timeout. Its first native query took 449 ms and subsequent queries took 88–271 ms in one run. Another prototype assigned a child to a Windows job configured to close its processes with the job; the child exited after its parent was killed in three runs. These small experiments do not establish reliable containment across packaging, job restrictions or all failure modes. A production helper would need careful startup, timeout, lifecycle, IPC and packaging design. The current candidate does not include either prototype.

`CUIAutomation8` is supported from Windows 8, earlier than this application's Windows 10 1809 minimum. Microsoft notes that its proxy behavior can differ from the older COM client, so actual Windows 10 and third-party taskbar testing remains necessary. The native client also exposes provider [connection](https://learn.microsoft.com/en-us/windows/win32/api/uiautomationclient/nf-uiautomationclient-iuiautomation2-get_connectiontimeout) and [transaction](https://learn.microsoft.com/en-us/windows/win32/api/uiautomationclient/nf-uiautomationclient-iuiautomation2-get_transactiontimeout) timeouts; these are not a process-termination boundary, and the candidate leaves their defaults unchanged.

Still needed before recommending the candidate upstream: physical click and hover tests, cold and warm paths, rapid movement, multiple monitors and scaling, Windows 10 and multiple Windows 11 builds, replacement taskbars, packaged and installed releases, and Explorer restart. Further native diagnostics or an independent environment is needed to identify the termination mechanism. Do not disable or alter endpoint protection to perform these tests; involve the system administrator or vendor if their diagnostics are needed.
