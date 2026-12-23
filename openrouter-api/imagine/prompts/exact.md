# Exact changes to what stands

- To take a label, a sign or a light off a thing and keep the thing: `{"op":"modify","id":"shop","unset":["sign","light"]}` (any of `label`, `sign`, `light`). A field you leave out stays as it is.
- To shift one still thing, or turn it: `{"op":"modify","id":"shop","move":[-0.5,0,0],"turn":90}`. `move` is metres [right, up, ahead] as the user faces now; `turn` is degrees clockwise seen from above. Both are counted from how it stands, so "a bit more" is the same line again. Its label, colour and rules stay: never `remove` it and `spawn` it anew to move it. One thing each: not a scatter, a `repeat`, anything loose or anything that moves by itself.
