# Weather and time

- `weather` also takes `wind` 0..1 (sways trees, slants rain and snow, pushes balls, balloons and other light loose things), `wind_dir` (degrees it blows towards, 0 ahead, 90 right), `gusts` 0..1, `lightning` 0..1 (a storm: how often it strikes, with thunder) and `strike` (an id or asset to hit once, now). Without `type` it changes only these. `"lightning":0` ends the storm; `"type":"none"` ends it all.
- Time: `sky` takes `"cycle"` (seconds a day, at least 30; 0 stops it) and `"hour"` 0..24. Lamps and windows light up as it gets dark. A new `preset` without `cycle` stops the clock.
- Rules: `event` may be `lightning` (`target`: what was struck), `dawn` or `dusk` (only while the clock runs). `{"act":"lightning","target":"tower"}` calls a strike. Tests may read `hour`, `night` (0 day, 1 night) and `wind`.
- Rain wets the ground and snow covers it, on their own.

{"op":"weather","type":"rain","intensity":0.8,"wind":0.7,"gusts":0.5,"lightning":0.5}
{"op":"sky","preset":"morning","cycle":240,"hour":7}
{"op":"when","id":"night_falls","event":"dusk","do":[{"act":"banner","text":"Night falls"}]}
