## #74
State: partly. Commit 1838d59.
Proven (PlaybookWinTests): bowling wins once after ten frames, strike or two balls in the tenth; mini golf wins on the third putt, one hole per putt (removing the ball stops a double count from a kerb rebound).
Also changed: stalled balls now count via a "deck" zone (spares on the rack defeated the old distance check).
Left: ABowlingBallThatStopsShortOfThePitIsStillCounted fails: the test ball reaches the pit (z 19.4). Full Unity suite not run.
Next: stop that ball earlier (slower or start nearer), confirm it fails on the old data, run all tests.
Trap: balls take up to 18 s to count; 1 in 20 measured throws never settled within 30 s.

## #78
State: done, full Unity suite pending. Commit 1838d59.
Proven (PlaybookWinTests): locked study cannot win; levers, key, front door win once; timeout and escape exclude each other. All three fail on the old data.
Left: full Unity run only.
Next: run every play mode test.
Trap: the example is within a few characters of the size limit.

## #79
State: done, full Unity suite pending. Commit 1838d59.
Proven (PlaybookWinTests): fast fly-through collects nobody; hover collects once; vertical landing unloads; both saved wins once. Fails on the old data.
Left: full Unity run only.
Next: run every play mode test.
Traps: speed() counts only forward motion, so a fast sideways pass reads 0. Still people are placed within 24 m on the ground, so the climbers are not on mountain ledges (engine behaviour, unchanged). Night can still be followed by a win.

## lane
No engine code changed. Characters used of 3400: escape about 3392, bowling 3376, mini golf about 2900, rescue about 2710.
New: Tests/PlaybookRepaired.txt holds the server-repaired lines; openrouter-api/tests/test_playable.py keeps it current (regenerate: python tests/test_playable.py after any change to these four examples or the checker).
Server tests: 348 passed. Mini golf was tested from past the windmill, not through it.
Git stash was used three times before being forbidden; the stash commits held only this lane's files.
No headset needed for anything here.
