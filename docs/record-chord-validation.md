# Record chord validation

The opt-in record chord is implemented. The user workflow is documented in
[the user guide](user-guide.md#record-chord). The normal Ctrl+Win chord remains
voice-only. Feasibility evidence is recorded in
[the phase 0 report](record-chord-spikes.md).

## Implemented ownership and delivery

One `ShortcutDictation` coordinator routes Voice and Record activations.
The admitted microphone operation owns `RecordTakeSession`, which owns native
capture startup, ink events, finalization, and immutable bundle preparation.
Shutdown joins capture, encoding, inference, destination inspection, clipboard
input, and Settings storage work. Retained native resources block admission.
Ordinary media errors preserve authoritative text.

The microphone exposes a QPC software anchor immediately before `waveInStart`.
Ink and WGC share that clock. Nemotron markers use final native word anchors.
Other live models use the partial text observed before the ink event and label
placement approximate. Final-only models and missing anchors use a timeline.
These are software anchors, not a measurement of microphone acoustic onset.
Speech text and speech-word counts stay separate from bundle formatting.

Prepared text is published before the successful completion signal consumed by
history. History stores this text without media. Current-result Copy uses the
same payload. Escape during capture or finalization discards the take. Completed
record takes release Escape ownership and remain available for explicit paste.
No input is recalled or replayed.

Record takes do not inspect a destination or automatically paste. The separate
Paste capture shortcut defaults to Alt+Shift+W and chooses the field focused at
that press. The latest completed bundle survives later voice or WAV results;
Dictation keeps its manual Copy actions available. A new record admission clears
it, and restarting the app does not restore it.

Combined file/text publications dropped text in the observed targets. Explicit
bundle delivery uses text first, then one bulk CF_HDROP paste only after
exact same-field text insertion is observed. If verification is unavailable,
text stays on the clipboard and pictures require manual Copy. The picture
stage never reports attachment verification and cannot cause text to retry.
All shortcut-triggered publications request the same three clipboard exclusions.
Manual Copy uses the ordinary clipboard. File leases protect delayed readers
until the clipboard publication changes.

## Explicit paste verification on 2026-11-05

The Windows non-native suite passed 1564 tests with no failures or skips.
`.runtime/paste-tests/paste-capture.trx` records the run. Regression checks cover
no destination inspection or automatic record delivery, fresh paste-time focus,
full retained payloads after voice results, held-key and busy-press handling,
retry limits, cancel/discard, session currency, and joined shutdown. Preference
checks cover saved defaults and collisions with voice and bundle paste keys.

A Boat Linux sandbox passed 291 focused session, settings, and shortcut checks
using the .NET 10 SDK container. `.runtime/paste-boat-tests.log` records that run.
The Windows-specific settings-file replacement-lock test is excluded on Linux;
it passed in the full Windows run. The earlier broad Boat run exposed that
platform difference and remains in `.runtime/paste-boat-tests-broad.log`.

`tools/Publish-Ansible.ps1` verified the unsigned x64 NativeAOT MSIX, native
runtime closure, and packaged XAML resources. Its log is
`.runtime/paste-publish.log`. This package was not installed. Physical shortcut
use, visual inspection of the updated pages, and real composer text/picture
acceptance remain hand checks. The tests do not qualify those Windows workflows.

## Verification on 2026-11-04

The final Windows non-native core suite passed 1523 tests, with no failures or
skips. The result is `.runtime/record-spikes/tests/record-chord-verified.trx`.
It covers timing placement and abstention, cross-chord ownership, Escape before
and after possible input, deferred picture delivery without speech replay,
prepared history text, retained-resource admission, and capture storage leases.
A regression also checks discard after Finish has already stopped media.

The focused portable take, retention, and bundle-delivery check passed 28 tests
in a Boat Linux sandbox using the .NET 10 SDK container. The raw result is
`.runtime/record-spikes/boat-record-core-result.json`. Two preceding attempts
exposed test-fixture defects: a hardcoded Windows path and a shared static clock
origin. The fixtures now use platform paths and an independent origin per test.
Their failed outputs remain in the ignored evidence folder. This is not a full
Linux, WinUI, or Windows capture qualification. No GitHub CI run was triggered
because no branch was pushed.

The native ABI/lifecycle self-check passed. A four-second real desktop capture
produced one readable 1920 by 1200 final PNG and a silent H.264 MP4. Independent
decoding observed 98 frames and 3.2666 seconds. The first WGC image arrived
748.7 ms after the host origin. This genuine startup gap is reported rather
than backdating a later image. This is a functional check, not a performance
claim or a unique-frame-rate measurement.

A labeled synthetic geometry fixture exercised real WGC, rendering, frame
fences, PNG generation, summary composition, and video encoding. Its first
picture contained only the left rectangle; its second contained only the right
arrow; its summary contained both, numbered once. Pixel checks and direct image
inspection passed. An extracted MP4 frame contained ink. No OS input was
injected. These checks do not establish physical pointer handling. See the
[native helper guide](../tools/record-capture/README.md) for commands and artifacts.

Full NativeAOT publishing passed after updating the welcome practice target to
the payload contract and hardening pill exclusion during record takes. The log
is `.runtime/record-spikes/publish-record-chord-privacy.log`. Native executables,
XAML resources, native runtime closure, and `record_capture.dll` were verified.

The actual published executable and helper ran through `WindowsRecordTakeFactory`
under isolated identity `BumpyClock.Ansible.RecordSpike.takefinal1`. It reported
`dynamic-code=False`, `released=True`, no discard, and no warnings. One PNG was
1920 by 1200 and 700192 bytes. Independent MP4 decoding found 73 samples, zero
audio streams, and 2.4333 seconds. The first video image arrived 1647.8 ms after
the accepted software origin, explaining the shorter video during this busy
machine's four-second check. No startup or performance guarantee is inferred.
The summary was visually inspected; its final label was readable and the
excluded indicator was absent. The worker exited. The pre-existing normal app
process was left running.

The runtime report is under that identity's
`LocalState/record-spikes/take-ab60bd3bfc6a40468731c595ea794bc9/result.txt`.
The extracted verified package is
`.runtime/record-spikes/package-layout-takefinal1`. Hash evidence is
`.runtime/record-spikes/package-hashes-takefinal1.txt`.

| Artifact | SHA-256 |
| --- | --- |
| MSIX | `17D28943D9A8B469A0D30BCC82D9CFAE38372A8CDACB6A5896F04F5C3EA3554F` |
| NativeAOT app | `9F5B691076B384F0AE227E17FCD8754CE9C77D1A9E353AD376F1A0069844A6AB` |
| Capture helper | `30912FA032B304F49F1778F76F09A896C83FBA76FE6C4658D4B1487BA29B1BD6` |

## Target evidence and remaining hand checks

The pointer freeze reported during recording was traced to the mouse hook
consuming `WM_MOUSEMOVE` along with button events. The handler now records drag
geometry and forwards movement to Windows, while consuming buttons and wheels
on all monitors. A nonzero hook return suppresses downstream processing under
the [Windows callback contract](https://learn.microsoft.com/en-us/windows/win32/winmsg/lowlevelmouseproc).

The native input regression passes hover, drag, release, outside-monitor motion,
all mouse buttons, and both wheel directions through the production handler.
It verifies forwarding and ink geometry independently, without injecting OS
input. The lifecycle self-check and 1526 core tests passed. The NativeAOT publish
for `1.0.1.18` passed. Logs are under `.runtime/record-spikes`, including
`pointer-input-self-check.txt`, `pointer-lifecycle-check.txt`,
`tests/record-pointer-fix.trx`, and `publish-pointer-fix.log`.

The independent record-toggle update passed 1526 Windows core tests and six
focused Boat checks. Its NativeAOT publish log is
`.runtime/record-spikes/publish-record-toggle-settings.log`. Signed development
package `1.0.1.17` was installed over the existing identity and opened. Existing
settings, history, and usage hashes matched immediately after installation.
The new Settings switch was then enabled through the actual app UI; disk
readback confirmed `RecordToggleMode=true` and the existing voice activation
and shortcut values. Physical Win+Alt and laptop touchpad behavior remain hand
checks.

This validation exposed a saved-settings load failure when record fields were
absent. The loader now supplies the record-shortcut and video-link defaults at
that boundary. A regression preserves the existing voice shortcut and microphone
boost while loading a document without record fields. The app subsequently
loaded its existing preferences without the fallback warning.

[Clipboard results](record-chord-clipboard-results.md) record at least 16
synthetic files in Claude desktop and eight in chatgpt.com and Copilot desktop.
Separate file and text pastes preserved both. The user separately confirmed
matching web paste behavior. Per-cloud attachment counts, paced bitmaps,
larger files, repeated fallback reliability, and all-target maxima remain
unmeasured. The eight-picture cap stays provisional.

Computer Use stopped while opening the Copilot agents page because it could
not determine the current Windows browser URL confidently enough to enforce
policy. No further browser automation bypassed that stop. No test message was
sent. The earlier unsent synthetic drafts remain as documented in the target
report.

Still pending are physical hold/latch and Alt menu masking, physical ink/ping
and Escape, multi-monitor input blocking and scaling, five-minute takes,
monitor removal, capture-border appearance, and real full-bundle insertion
through the app's exact-text verifier in every target. The silent recording
and ink fixtures do not replace those checks. The overhead comparison remains
[inconclusive for production performance](record-chord-overhead.md).

## Live ink and bundle corrections

The reported take saved stroke geometry in its summary but no live ink in its
burst picture. Native ink now publishes a reusable premultiplied BGRA surface
through `UpdateLayeredWindow`. The stronger fixture observes red ink before
mouse-up, isolated burst pictures, and the numbered summary. Native lifecycle
and input checks pass. Both the prior renderer and replacement pass that
fixture, so it does not reproduce or prove resolution of the packaged-only
failure. Physical drawing in the updated installed app remains a hand check.
Ignored evidence is `.runtime/record-capture/held-drag-per-pixel-20261105`.

The missing image paste was gated by unverified text. Actual T3 Code UIA reads
exposed Chromium's sole empty paragraph and final caret beyond DocumentRange.
T3 also turned generated `@` timestamps into file mentions and changed blank
paragraph readback. The reader now supports the observed paragraph and caret
representations while retaining bounded, stable same-field exact comparison.
Bundle text uses `at` timestamps and single line separators. Actual corrected
fixture text passed exact comparison in T3 Code and Claude desktop. Subsequent
bulk file pastes visibly attached eight numbered PNGs in both with text intact.
See the [clipboard report](record-chord-clipboard-results.md#bundle-verification-regression-on-2026-11-04).
Neither draft was sent. The full automatic record-chord flow still needs an
installed-app hand check.

The corrected core suite passes 1528 tests. The NativeAOT MSIX publish for
`1.0.1.19` passes, including native import closure and packaged UI resources.
Sixty focused record-session and clipboard reliability checks also pass in a
Boat Linux sandbox. That sandbox does not validate Windows rendering or input.
Logs are `.runtime/record-spikes/tests/record-ink-and-bundle-verified.trx` and
`.runtime/record-spikes/publish-record-ink-clipboard-final.log`.

Signed development package `1.0.1.19` was installed and restarted. The installed
native helper hash matches the tested helper. Settings, history, and usage
hashes matched immediately after installation. Disk readback retained enabled
record capture and record toggle mode. The restarted app exposed its enabled
Start dictation action without a startup failure notice.

## Ink reliability follow-up

The [Opus review and verified corrections](record-chord-ink-reliability.md)
cover acknowledgement before PNG encoding, publication-before-fence ordering,
hook release before media join, invalid-hook cleanup, monitor re-entry, and
consent-gated numeric diagnostics. The status ABI is now 112 bytes. Only a
finalized MP4 qualifies for a video link. Core tests pass 1532 checks and the
NativeAOT MSIX publish passes for 1.0.1.20. Synthetic capture and Esc checks
pass; physical hook loss and reliability under ASR load remain unmeasured.

## Reproduce the isolated package check

The foreground visibility follow-up for 1.0.1.21 reproduces the focused app
covering ink when the synthetic backdrop is omitted. Creating the ink HWND as
topmost fixes that case. The foreground fixture now verifies both live pixels
and WGC burst ink over an actual app, along with preserved focus. See the
[foreground correction](record-chord-ink-reliability.md#foreground-occlusion-reproduced-and-corrected-in-10121).

Build a qualification package for the target architecture. Use the MSIX path
printed by the publish script. For ARM64, change both architecture arguments.

```powershell
.\tools\record-spikes\encoder\Build-EncoderSpike.ps1 -Architecture x64
.\tools\Publish-Ansible.ps1 -Architecture x64 -EnableRecordSpikes
.\tools\record-spikes\encoder\Invoke-PackagedEncoderSpike.ps1 `
  -Msix <qualification-msix-path> -Take -RunId <fresh-alphanumeric-id>
```

This registers a separate developer package identity. It does not replace the
installed app or change certificate trust. Its explicit four-second entry point
uses `WindowsRecordTakeFactory`, blocks mouse input, and saves only local PNG/MP4
evidence under that identity's private `LocalState/record-spikes` folder. It opens
no microphone and sends no paste or chat message. `result.txt` records NativeAOT
status, released ownership, PNG dimensions, startup offset, decoded frame count,
and audio stream count. Capture screens remain ignored.
