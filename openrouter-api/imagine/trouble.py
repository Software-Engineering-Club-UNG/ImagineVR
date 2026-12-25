"""
What each kind of trouble is, in a sentence: for the page that the host reads without an AI, and for whoever is asked (#324).
A test holds it against what a trace can say, so that a new code comes with its sentence.
"""

# events that never make a group of trouble
QUIET = frozenset({"paired", "clock", "input", "committed", "applied", "asked", "dispatched", "first_placed", "spent", "health", "sparing"})

_REFUSED = {
    "aloft": "it was in the air", "given_up": "it had been given up", "held": "it was already held", "locked": "it was locked",
    "no_such": "the Mac's world had no such thing (not yet, or not any more)", "not_tracked": "the headset did not know where it was", "not_yours": "it belonged to somebody else", "too_far": "it was out of reach",
}
# what was tried, as the `do` of an action has it (the contract's `did`, and stop)
DOING = {
    "grab": "Picking something up", "release": "Letting something go", "use": "Using something", "colour": "Colouring something", "press": "Pressing a switch", "door": "Opening a door",
    "board": "Getting on a ride", "undo": "Undoing", "redo": "Doing again", "reset": "Starting over", "stop": "Stopping what was being built",
}
_WISH = {
    "key_rejected": "the AI provider did not accept the key", "out_of_credit": "the AI account had no credit left", "model_unavailable": "the chosen AI model could not be used",
    "refused": "the AI provider would not take the request", "busy": "the AI provider was busy", "provider_down": "the AI provider was not working", "no_network": "the Mac could not reach the AI",
    "too_slow": "the AI took too long to answer", "broke_off": "no answer came from the AI", "no_key": "there was no AI key", "spending_limit": "the spending limit was reached",
    "price_unknown": "the model's price was not known and a spending limit is set", "claude_off": "Claude was switched off", "claude_not_listening": "Claude was not waiting for wishes",
    "claude_busy": "Claude was still on something else", "claude_slow": "Claude took too long", "claude_gone": "Claude went away", "claude_gave_up": "Claude said that it could not build it",
}
_EFFECT = {"not_playing": "nobody was playing", "bad_effect": "there is no such thing to do", "bad_rover": "that is no place for the rover", "cooldown": "it came too soon after the last one", "too_many": "there were too many at once",
           "stale_grant": "the player's permission had ended"}

SENTENCES: dict[str, str] = {
    "turn_over": "A wish was not built", "turn_over:slow": "A wish took more than half a minute to be over",
    **{f"turn_over:{code}": f"A wish was not built: {why}" for code, why in _WISH.items()},
    "transcribed": "Speech was not turned into words", "transcribed:not_heard": "A request was spoken and no words were heard in it",
    "transcribed:slow": "Turning speech into words took long",
    "first_token": "The AI was slow to begin", "first_token:slow": "The AI took more than 5 seconds to begin its answer",
    "first_shown": "A wish was slow to be seen", "first_shown:slow": "More than 10 seconds passed before anything of a wish was seen",
    "usable": "A wish was slow to be usable", "usable:slow": "More than 30 seconds passed before what was wished for could be used",
    "usable:late": "Something could be seen for seconds before it could be used",
    "acted": "Something done by hand was refused", "confirmed": "Something done by hand was refused", "confirmed:slow": "The headset waited long for the answer to something done by hand",
    "acted:slow": "Something done by hand was slow",
    **{f"{event}:{code}": f"Something done by hand was refused: {why}" for event in ("acted", "confirmed") for code, why in _REFUSED.items()},
    "sample": "A second of play was slow", "sample:slow_frames": "The headset drew several pictures late within one second", "sample:late": "The Mac's world ran behind",
    "sample:waited": "What happened in the world waited before it was sent on",
    "saved": "Something went wrong with a save", "saved:failed": "A world could not be saved", "saved:slow": "Saving took more than 2 seconds",
    "link:gone": "The headset went and did not come back: it was switched off, left, or lost the network",
    "link": "The line between the headset and the Mac was lost", "link:closed": "The line between the headset and the Mac was lost",
    "room": "The headset was not in the world for a while", "room:closed": "The headset's connection to the Mac closed", "room:silent": "The Mac heard nothing from the headset",
    "effect": "Somebody at the Mac was refused when playing along", **{f"effect:{code}": f"Somebody at the Mac was refused when playing along: {why}" for code, why in _EFFECT.items()},
    "unclosed": "A program ended without closing: it crashed or was made to quit",
    "dropped": "Lines of the log were left out",
}


def sentence(kind: str, code: str, do: str | None = None) -> str:
    """
    `do`: what was tried, when all or most of them tried the same. Of one that nobody has words for yet: what it is called, and nothing made up.
    """
    if kind in ("acted", "confirmed") and do in DOING and (why := _REFUSED.get(code)):
        return f"{DOING[do]} was refused: {why}"
    return SENTENCES.get(f"{kind}:{code}") or (f"{kind}: {code}" if code else SENTENCES.get(kind, kind))
