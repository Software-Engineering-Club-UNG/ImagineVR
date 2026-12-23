## Saved worlds: other names, and deleted ones

{"op":"saves","act":"rename","name":"my castle","to":"ice castle"}
{"op":"saves","act":"deleted"}
{"op":"saves","act":"undelete","name":"my castle"}
{"op":"saves","act":"purge","name":"my castle"}

- rename without `name` is the world they are in. It is not saved again by that, and neither is a rename done with `save`.
- The last few deleted worlds are kept: `deleted` lists them, `undelete` puts one back among the saved ones (it does not load it). With `to` it comes back under another name, which it needs when its own is taken.
- purge does away with a deleted world for good. Only when they say so: "for good", "forever", "empty the bin" (name "all").
