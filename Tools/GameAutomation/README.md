# Game automation (no screenshots read by a model)

`drive-dgm.ps1` launches Disc Golf Masters through Steam and loads a
specific custom course directly through the loader's autostart gate.
Every decision comes from the game's own `LogOutput.log` or from an
offline pixel parser; no screenshot is ever shown to a model.

## The flow, as measured

1. The mouse is moved **once**, to the **top-left corner** of the
   screen, **before** launching (`set-mouse.ps1 -TopLeft`). It is
   never moved after launch.
2. `autostart.txt` names the course. The dialog is polled with
   captures every second: `dialog-detect.py` measures the dark
   panel (colour `(22, 24, 38)`) in the centred rectangle
   (0.96 when the modification dialog is up, ≤0.19 on menu pages).
   Escape is pressed whenever it is up, and navigation starts only
   after the first clear recheck.
3. `Up x5, Enter` opens the course list. Wait for the green
   surround of the selected card (`dialog-detect.py --green`: top
   band ~21k bright-green pixels, vs ~160 while loading) - that is
   the loading-finished moment, and navigating before it lands on a
   still-building list.
4. `Up x5, Down x5, Enter` binds the solo controller and the
   autostart gate starts the named course directly.
5. Poll the log for `Spawned player on hole`, print the evidence
   (including `debug-water-sheet` probe answers when `-Probes` is
   given), then close the game and restore the backed-up cfg and
   markers.

Key runs are batched into one `send-key.ps1 -Sequence` process
(100 ms between presses) because each separate invocation recompiles
`Add-Type` and made navigation painfully slow. `Tools/TestGameAutomation.ps1`
checks parsing, dry-run, and the parser against captured frames
offline; it never launches the game.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File Tools/GameAutomation/drive-dgm.ps1 `
  -CourseId knoch-knolls-park-disc-golf-course -Probes "200 330,260 390,120 250"
```
