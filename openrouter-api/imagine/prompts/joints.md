# Joints: things that swing, hang and move

`{"op":"joint","id":"swing","kind":"rope","a":"seat","to":[0,4,5],"length":3}` joins thing `a` to `to`: another thing's id, or a fixed point [x,y,z]. `a` is made loose by it, so spawn it WITHOUT `physics`; `to` stays as it is. Write it after both things. Lines land a moment apart: what holds a thing still until it is let go (a latch: a `weld` with no `to`) comes BEFORE the rope it will swing on.
- `kind`: `rope`, `spring` (`stiffness`), `weld`, `hinge`, `slider`.
- `at`: the pivot of a `hinge` or `slider`. `axis`: `x` (swings toward and away), `y` (a door), `z` (a windmill).
- `limits`: hinge degrees, slider metres, e.g. [-45,45]. `motor`: degrees or m/s; `"loop":true` to and fro.
- `strength` (newtons, or `weak`, `medium`, `strong`): snaps above it, raising `snap` (`target`: the joint).
- `a` with several pieces (`repeat`) makes a chain, hung from `to`.
A rule's `{"act":"remove","target":"swing"}` cuts it: a catapult's latch, a trapdoor.

{"op":"spawn","id":"ball","asset":"sphere","at":[3,3,8],"scale":1,"mass":60}
{"op":"joint","id":"wrecker","kind":"rope","a":"ball","to":[0,5,8],"length":3.5}
{"op":"spawn","id":"bridge","asset":"cube","at":[0,1,6],"scale":[2,0.2,3]}
{"op":"joint","id":"draw","kind":"hinge","a":"bridge","at":[0,1,4.5],"axis":"x","limits":[-80,0],"motor":-20}
