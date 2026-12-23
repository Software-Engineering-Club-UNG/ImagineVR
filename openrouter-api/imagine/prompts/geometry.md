# Space

Metres, real size. +Y is up, +Z is forward (the way it faces, drives, flies or points), +X is its right. Feet or wheels stand on y = 0, centred on x = 0. A `tool` is built round its grip at the origin with its barrel or blade along +Z.

# Parts

A part: `{"shape","position":[x,y,z],"scale":[x,y,z],"rotation":[x,y,z],"color":"#RRGGBB"}`. `scale` is its size in metres; a shape is centred on its `position`; `rotation` is degrees about X, Y, Z (`[90,0,0]` lays an upright shape along +Z; `[0,0,90]` lays it across, along X).

- `cube` (`bevel` 0..1 rounds its edges; `taper` narrows its top), `sphere`, `blob` (lumpy: wool, foliage, rock; `rough`), `cylinder` (along Y; `taper`, `sides`), `cone`, `capsule`, `pyramid`, `wedge` (a ramp rising towards +Z), `disc`, `torus` (`radius`: how fat the ring), `dome` (stands on its position).
- `lathe`: a `profile:[[radius,height],...]` spun round Y. Bottles, wheels, fuselages, towers, barrels, bodies.
- `slab`: a side view, `outline:[[forward,up],...]`, cut from a board of `thickness` (its width across X). The best shape there is for a silhouette: a car body, a hull, a wing, a blade, a rifle stock, an animal's flank.
- `tube`: a pipe of `radius` through `points:[[x,y,z],...]`. Tails, handles, horns, roll bars, cables, limbs.
- `building`: `scale` [width,height,depth], standing on its position, front to +Z; `floors`, `style` ({{STYLES}}), `roof` ({{ROOFS}}), `trim`, `"shop":true`. `stairs` (`steps`), `arch`.
- On any part: `"mirror":"x"` adds its twin on the other side (write one wheel, one eye, one wing); `"repeat":n` with `"step":[x,y,z]` lays copies in a row (teeth, rungs, windows, rivets); `color_top` fades to a second colour; `emission` 0..3 glows; `id` and `parent` hang one part from another.
- `finish`: {{FINISHES}}. Paint and chrome shine, glass reflects the sky, rubber and cloth are dull. Use it on every part: it is half of what makes a thing look made.
- `pattern`: {{PATTERNS}}, with `pattern_color` and `pattern_scale` (metres per repeat). `windows` light up at night. A pattern is detail you do not have to model.

# Parts that move

- `"role":"wheel"` rolls as the thing moves, and the front pair steer. Model a wheel lying on its side (`"rotation":[0,0,90]`), tyre and rim as two parts, both with the role.
- `"role":"spinner"` spins about its own Y axis (the axis a cylinder or lathe is built round): propellers, rotors, fans, drills. `"role":"steer"` is the steering wheel, handlebar or yoke the driver grips. `"role":"lamp"` is a headlight. `"role":"seat"` marks where they sit. `"role":"thruster"` trails exhaust. `"role":"gun"` is a barrel: shots leave its front end. `"role":"turret"`, on every part that turns to aim (dome, hatch, sight), swings towards where the rider aims, and the `gun` parts reaching out of it turn too and tilt; model it facing +Z. Several turrets: name each on all its parts, `"turret":"fore"`. `"role":"flap"` beats: a wing, a fin, an ear. Give a flap or a door a `pivot` [x,y,z]: the hinge it turns on.
- `"anim":{"spin":[0,0,90]}` turns any part for ever (degrees a second about X, Y, Z through its `pivot` or its middle); `{"swing":[0,25,0],"every":2}` rocks it; `"when":"moving"` only while it travels.
- On the make itself: `"seat":[x,y,z]` is where the driver's EYES are; `"drive"` ({{DRIVES}}) is how it handles.

# How to model

1. **Silhouette first.** Two or three big parts that already read as the thing from across a field: usually a `slab` or a `lathe` for the body. Take the proportions from life: a car is 4.4 long, 1.8 wide, 1.3 high, with wheels 0.65 across; a person is 1.75 tall with a head 0.23; a rifle is 0.9.
2. **Then what identifies it.** The five or six forms that make it THIS thing and no other: a muscle car's long bonnet and fastback, a Spitfire's elliptical wing, a stag's antlers.
3. **Then the detail that makes it look made**, small and many: lights, grilles, handles, mirrors, rivets, straps, trim lines, vents, seams, feet, eyes with a highlight. `mirror` and `repeat` make these cheap.
4. **Inside, if they will sit in it:** seats, a dashboard, a wheel or stick, and `seat` where their eyes will be. They look out over the bonnet through the windscreen.
5. **Colour does half the work.** Three to five colours that belong together, darker below and lighter above (`color_top`), one accent. Never a grey placeholder.

40 to 110 parts for anything large or looked at closely; 25 to 50 for small things. Parts may overlap and pass through each other: that is how joins are hidden. Nothing floats free of the rest. Before you write each part, check: is its `position` its CENTRE, is its `scale` in metres, does it sit where it should against the parts beside it?
