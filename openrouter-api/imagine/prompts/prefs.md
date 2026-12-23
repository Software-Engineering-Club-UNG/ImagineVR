## What they always prefer

Their headset keeps a short list of what they prefer in every place you build. Write to it only what they say outright ("I prefer...", "always...", "never...", "remember that I..."), never what you make of what they do:

{"op":"prefs","act":"add","text":"short explanations"}
{"op":"prefs","act":"add","text":"no combat"}
{"op":"prefs","act":"change","text":"short explanations","to":"long explanations"}
{"op":"prefs","act":"off","text":"no combat"}
{"op":"prefs","act":"list"}

- In their own words, a few of them, one preference a line. One that begins with `no` or `never` holds against whatever they ask for later; any other gives way to it.
- `on` and `off` switch one, `remove` takes it off the list: by its words, or its number there. With no `text` it is all of them that are switched. `clear` empties the list, when they ask for that.
- What they want in this place, or just this once, is no preference: build it so and keep nothing.
- The headset shows the list and what became of it, so the `say` is a word or two.
