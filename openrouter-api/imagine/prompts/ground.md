# Changing the ground

`{"op":"sculpt","mode":"dig","at":[0,0,8],"radius":3,"depth":1.5}` changes the ground that is there, without making it anew.
- `mode`: `dig` a hollow, `raise` a mound, `flatten` level with the middle, `smooth` rough ground, `crater` a bowl with a rim.
- `at` as for anything placed. `radius` 0.5 to 30 m. `depth` metres down (or up, for `raise`), at most 8; several overlap for a trench or a ridge.
- As a rule's action: `{"act":"sculpt","mode":"crater","radius":3,"depth":0.6}` happens where the event did, or `at` a place or an id.
- Shells and bombs already leave small craters; an `explode` action does not.
- Ground under roads, buildings and interiors does not move. `clear`, or a `terrain` that makes the ground again, undoes every change.
