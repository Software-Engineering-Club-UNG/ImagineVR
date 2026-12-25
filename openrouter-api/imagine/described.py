"""What the operations and fields of ImagineScript mean, in a few words each, for the guide (guide.py).

Only what the checker cannot be asked: which fields there are, what they take and how much of it is found out (fields.py), so
none of that is written here. A field is looked up by its whole path (`make.parts.scale`, `do.launch.force`), then by less and
less of it, and last by its name alone. test_guide.py fails for a field without words, and for words without a field.
"""

from __future__ import annotations

SPACES = {
    "player": "Metres, from where the player stands and as they face at that moment: [right, up, ahead], so +X is their right, +Y up and +Z ahead. "
              "Up is counted from the ground at that spot, and a position is the middle of a thing's underside. [0,0,6] is on the ground six metres ahead.",
    "room": "With `room`: metres from the middle of that room's floor, [east, up, north]. North is ahead of whoever comes in by the entrance.",
    "asset": "Metres in the thing's own space: +Y is up and +Z is forward, the way it faces, drives or points. Feet and wheels stand on y = 0, centred on x = 0; "
             "a tool is built round its grip at the origin with its barrel or blade along +Z. A part's position is its middle and its scale is its size.",
}
TURNS = "Degrees. `rot_y`, `turn` and `face` are clockwise seen from above; 0 is as the player faces (a thing's front is +Z). [x,y,z] rotations are about those axes."

# operation: which space its positions are in (- for none), and what it does
OPERATIONS = """
say         -       One short sentence to the player: shown in their terminal, and spoken when the server has a voice.
think       -       A line of planning, shown dimly. It changes nothing.
sky         -       The sky and the light of day. With no preset it changes only what it names.
fog         -       How thick the air is.
light       -       The sun, over what the sky gave it.
terrain     player  The ground. With the type it has already, or none, it changes only what it names.
sculpt      player  Changes the ground that is there: a hollow, a mound, a level place.
weather     -       What falls or drifts, the wind and the storm.
ambience    -       The sound of the place, in a loop.
physics     -       How hard everything falls.
player      player  The player themselves: their size, what they can do, whether they can be hurt.
clear       -       Takes the place away, for another.
style       -       The colours and finishes everything built here from now on keeps to. It repaints nothing.
make        asset   Defines a new asset out of parts. After it the name works as an asset everywhere, so it comes before the line that uses it.
structure   player  Rooms to walk through, with floors, walls, windows and doors. One at a time: a new one takes the place of the last.
door        -       Works a door of the structure.
spawn       player  Puts one thing (or a run or ring of it) in the world. An id that is there already is replaced.
scatter     player  Puts many copies of one thing in the world, clear of each other.
give        -       Floats a thing within reach, to take and hold.
ride        player  Puts the player in or on a thing, and it drives as what it is. The asset `none` lets them off.
modify      player  Changes a thing that is there, and leaves what it does not name. The id `ride` is what they drive.
arrange     -       Stands things that are there in a line with even gaps, between the first and the last, which stay.
remove      -       Takes away what goes by that id: things, a rule, a zone, a joint, a structure.
road        player  A road, with its traffic, people and buildings.
fx          player  Something that keeps going: smoke, fire, sparks.
sfx         -       Defines a sound by layers. After it the name works as a sound everywhere.
music       -       What plays under it all.
joint       player  Holds a thing to another thing, or to a point.
zone        player  An unseen volume that rules can wait at, and that can work on what is inside.
var         -       A counter that the headset keeps.
hud         player  What is shown to the player: the aim, a banner, a scoreboard in the world.
stage       player  A round, wave or chapter: its aim, what happens as it begins, and what comes after.
when        player  A rule: when something happens, do these actions. Positions in its actions are the player's as the rule was written.
story       -       What the story is, once, when one begins.
speak       -       A character says a line now, over their head and in their voice.
narrate     -       The storyteller says a line now.
saves       -       Keeps the place in the headset, or brings a kept one back.
prefs       -       What the player always prefers, kept in the headset.
"""

# field: its unit (- for none), and what it is
FIELDS = """
a                   -       the id of the thing that is held; it is made loose
accel               -       a factor on how fast it gathers speed
accent              -       the colour for a few small things
act                 -       what to do with it
add                 -       points to add to the score
along               m       the line they stand along, as points
altitude            m       how high above the ground it begins
ambient             -       the colour of the light in the shade
ammo                -       shots before it has to be reloaded
amount              -       how much
anchor              -       whether its position is its top or its underside, and not its middle
anim                -       how the part moves by itself
area                -       which way from the player they stand
arrange             -       in rows and lanes; in a room also along the walls or loose
as                  -       how it is shown
asset               -       what it is a copy of
make.parts.asset    -       another asset, as a part of this one
take.asset          -       what is taken from their hands; everything when left out
assets              -       which kinds, each with an equal chance
at                  m       where it is
player.at           m       where the player is put
terrain.regions.at  m       the middle of the patch, [x, z]
structure.at        m       where the entrance is, [x, 0, z]; it is moved to fit the ground
scatter.at          m       with a room: how far the whole arrangement is moved
zone.at             m       the middle of the volume, and not its underside
joint.at            m       the pivot
hud.at              -       the id of the thing or zone that the objective is about: it is marked
stage.at            -       the id of the thing or zone that `goal` is about: it is marked
do.objective.at     -       the id of the thing or zone that `text` is about: it is marked
hud.board.at        m       the middle of the board
do.at               m       where it happens, or an id; where the event did when left out
attack              s       how long it takes to swell
aurora              -       northern lights
auto                -       whether it goes on firing while the trigger is held
axis                -       what it turns about or runs along, as the player faces: x right, y up, z ahead
banked              -       whether its bends lean inward
banner              -       a line in front of the player for a moment
barriers            -       rails along both sides
behavior            -       how a living thing acts
bevel               -       how rounded the edges are
blast               m       how far round it a shot bursts
blend               m       how soft the edge of the patch is
block               m       the size of one block of a grid, [across, along]
blocks              -       how many blocks in a grid, [across, along]
board               -       a scoreboard standing in the world
bob                 m       how far it goes up and down
boost               -       a factor on the speed of what is inside
bottom              -       the colour below the horizon
bounce              -       how much of its speed it keeps when it bounces
breaks              -       that it shatters, and as what
brightness          -       how light it is inside, from pitch dark to daylight
buildings           -       what lines the road, or true for the usual
by                  -       how much to add; it may be a sum
scale.by            -       a factor on its size
ceiling             -       an arched roof over the rooms; it is flat when left out
checkpoints         -       on a closed road: how many there are to a lap
chords              -       the chords it goes through
climb               -       whether it can be gripped and climbed
player.climb        -       whether they can climb anything solid
cloud_color         -       the colour of the clouds
clouds              -       how much cloud
clusters            -       how many groups they stand in
color               -       its colour
color_top           -       a second colour, that the first fades to at the top
cooldown            s       how long before it can happen again
count               -       how many
cycle               s       how long a whole day takes; 0 stops the clock
damage              -       health taken by a hit
zone.effect.damage  -       health taken in a second
decay               s       how long it takes to die away
delay               s       how long after the event
sfx.layers.delay    s       how long after the start of the sound
density             -       how thick it is
road.buildings.density  -   how much of the roadside is built on
depth               m       how deep, or how high for a mound
sfx.layers.depth    -       how far the vibrato swings
distance            m       how far off, with a place
do                  -       the actions, in order
door                -       false leaves an open doorway
drive               -       how it handles; it is chosen from the asset when left out
sfx.layers.drive    -       how rough it sounds
dur                 s       how long it sounds
echo                -       how much of it comes back
effect              -       what it does to whatever is inside
emission            -       how brightly it glows
energy              -       how driven it is
enter               -       whether to put the player inside; or the id of the room to put them in
stage.enter         -       the actions done as it begins
entry               -       the id of the room the entrance leads into
event               -       what it waits for
every               s       the time between shots
make.parts.anim.every  s    how long one swing takes
everything          -       a full reset: what was made and every setting too
except              -       what keeps colours of its own
exit                -       false leaves no door to the outside
face                deg     which way the player looks
scatter.face        -       in a room: the side that all of them face
fail                -       the stage that follows when the time runs out
features            -       what lies in the ground
finish              -       what its surface is like
finishes            -       the finishes that go with those colours
fires               -       that it shoots, and how; true for the usual
first               -       that this is where it all begins
floor               -       the colour of the floor
floors              -       how many storeys
fly                 -       whether the player can fly
fog                 -       how thick the air is
fog_color           -       the colour of the haze
force               -       how hard
joint.force         N       the most its motor can push
do.launch.force     m/s     how fast it goes up
freq                Hz      its pitch
friction            -       how much it grips what it slides on
gap                 m       the space between neighbours
glow                -       the colour of what gives light
do.go               -       the id of the stage to go to, or `next`
stage.go            -       goes to that stage now; nothing else is said with it
goal                -       what the player is to do, shown to them
gravity             g       1 as on earth, 0 to float, below 0 to rise
grid                -       how plainly lines are drawn over it
grid_color          -       the colour of those lines
grip                -       how it holds the road: 0 slides, 1 holds
make.grip           m       where the hand takes it
gusts               -       how uneven the wind is
halls               -       false joins the rooms wall to wall
heal                -       health given in a second
health              -       the hits' worth of damage it takes
player.health       -       turns being hurt on, with this much to lose
height              m       how far above the ground
terrain.height      -       how dramatic the ground is
terrain.regions.height  m   how far the patch is raised, or dug
structure.height    m       how high the rooms are
structure.rooms.height  m   how high this room is
scatter.height      m       how far above the ground, [least, most]
hide                -       takes it all from view
highpass            Hz      nothing below this is heard
hitscan             -       that a shot arrives at once
horizon             -       the colour at the horizon
hour                h       the time of day
id                  -       a short name, to change or remove it by later; using one again replaces what had it
speak.id            -       who says it
door.id             -       the door, as the structure's `doors` lists it
modify.id           -       what is changed: an id, or `ride`
remove.id           -       what is taken away
do.spawn.id         -       a name for what appears
make.parts.id       -       a name for the part, for others to hang from
ids                 -       the things, in the order they are to stand
if                  -       only while this holds
image               -       what is in the picture that is painted for it
sky.image           -       the far view that is painted behind everything
instruments         -       what plays
intensity           -       how much of it
jump                -       whether the player can jump
keep                -       what stays
key                 -       the key it is in
kill                -       that it ends whatever comes in
kind                -       which kind it is
label               -       words that float above it
var.label           -       the name it is shown under; not shown without one
lamps               -       lamps along it
lanes               -       how many
layers              -       what sounds together
layout              -       rooms in a line, or round one in the middle
length              m       how long it is
level               -       that the patch is flat
light               -       that it lights what is round it: true, a colour, or how
structure.light     -       the colour of the light inside
structure.rooms.light  -    the colour of the light in this room
lightning           -       how often it strikes
limits              -       how far it goes, [least, most]: degrees for a hinge, metres for a slider
lit                 -       how many of its windows are lit
loft                deg     how steeply what is struck goes up
look                -       the style in a few words
loop                -       whether it goes round and round
ambience.loop       -       which sound
joint.loop          -       that the motor goes to and fro
lowpass             Hz      nothing above this is heard
main                -       the colour for most of it
markings            -       lines painted on it
mass                kg      how heavy it is
material            -       what it is covered with
max                 -       the most it goes to
do.spawn.max        -       no more than this many of them at once
min                 -       the least it goes to
mirror              -       adds the same part on the other side
mode                -       what is done to the ground
mood                -       how it feels
moon                -       how plain the moon is
motion              -       how a thing that is not alive moves
motor               -       that it drives itself: degrees a second for a hinge, metres a second for a slider
move                m       how far to shift it from where it is, [right, up, ahead]
muzzle              m       where the shots leave
name                -       what it is called
make.name           -       the name of the asset; one that the library has is taken
sfx.name            -       the name of the sound
var.name            -       the name of the counter
do.sound.name       -       which sound
near                -       appears round the player, `radius` away, and not where it happened
nebula              -       how much of one there is
next                -       the stage that follows
note                -       what has just happened, for the story to go on from
objective           -       what the player is to do
offset              m       how far from the middle of what it is on
on                  -       the id of what it is on, and moves with
spawn.on            -       the id of a still thing to stand it on; then there is no `at`
once                -       that it happens once and no more
outline             m       the side view it is cut to, [ahead, up] by point
palette             -       the colours, by what they are for
parent              -       the id of the part it hangs from
parts               -       the shapes it is made of
patches             -       a second material, in blotches
path                m       the way it goes, by points
pattern             -       what is drawn on it
pattern_color       -       the colour of that
pattern_scale       m       how large one repeat of it is
pellets             -       how many go with one shot
persona             -       who they are, for the server to answer as when they are spoken to
physics             -       whether it is loose, to push, grab and throw
pivot               m       the point it turns about
place               -       where from the player it stands, when there is no `at`
points              m       what it runs through
position            m       the middle of the part
power               -       a factor on how hard it strikes
premise             -       what it is about
preset              -       a whole sky by name
profile             m       what is spun round its axis, [radius, height] by point
push                m/s2    which way and how hard it pushes loose things and the player
radius              m       how far it reaches
make.parts.radius   m       how thick the tube or ring is
scatter.radius      m       how far off they stand, [least, most]
range               m       how far its light reaches
rate                -       how much of it there is
var.rate            1/s     what is added to it every second
recoil              -       how much it kicks
refine              -       what it is, in words, for the server's modeller to make a detailed one of; this is then shown until that comes
regions             -       patches of the ground with a height or a material of their own
reload              s       how long that takes
repeat              -       how many in a run, with `step` (or `ring`)
ring                m       the radius of a circle for them to stand in instead
role                -       what the part does when the thing is driven or fired
roof                -       what kind of roof
room                -       the id of the room it is in; positions are then the room's
rooms               -       the rooms, in order
rot                 deg     how it is turned about x, y and z
rot_y               deg     which way it faces
rotation            deg     how the part is turned about x, y and z
rough               -       how lumpy it is
roughness           -       how uneven the ground is
rule                -       the id of the rule
says                -       lines they call out by themselves
scale               -       a factor on its size, one for all or [w, h, d]; for a plain shape it is the size in metres
player.scale        -       their size: 1 as they are, 0.1 tiny
make.parts.scale    m       the size of the part, [w, h, d]
scatter.scale       -       a factor on their size, [least, most]
road.buildings.scale  -     a factor on their size, [least, most]
do.slowmo.scale     -       a factor on how fast time goes
seat                m       where the rider's eyes are, in the thing's own space
second              -       the colour for much of the rest
seconds             s       how long it lasts
when.seconds        s       the time between, for `every`
seed                -       another number gives another arrangement
setback             m       how far from the road they stand
shape               -       which shape it is
shoots              -       what it shoots, in place of a shot
shop                -       a shop on the ground floor
show                -       how it is marked for the player to see
hud.show            -       the counters that are shown
hud.board.show      -       the counters that are on it
sides               -       how many sides it has round
sidewalks           -       a pavement on both sides
sight               m       how far it sees
sign                -       words written on its front
size                m       how large it is
terrain.size        -       how far the ground goes
make.fires.size     -       a factor on the size of a shot
structure.rooms.size  m     [width, depth] of its floor
do.fx.size          -       a factor on its size
fx.size             -       a factor on its size
slow                -       a factor on the speed of what is inside
solid               -       whether it can be walked into and stood on
sound               -       which sound goes with it
speed               m/s     how fast it goes
player.speed        -       a factor on how fast they walk
ride.speed          -       a factor on its top speed
modify.speed        -       metres a second; for `ride` a factor on its top speed
spin                deg/s   how fast it turns about x, y and z
spread              deg     how far the shots stray
scatter.spread      m       how wide a cluster is
stage               -       the stage during which it holds; always when left out
stars               -       how many
state               -       what is done to the door
step                m       from each one to the next, [right, up, ahead]
make.parts.step     m       from each one to the next
steps               -       how many
stiffness           -       a factor on how stiff it is
stop                -       ends the music
strength            N       how much it holds before it snaps, or weak, medium or strong; it never does when left out
strike              -       that it is swung at balls, and how it sends them
weather.strike      -       the id of what lightning is to hit now, or `any`
style               -       what it is built of
sun_azimuth         deg     which way the sun stands
sun_color           -       the colour of the sun
sun_elevation       deg     how high the sun stands
sun_size            -       how large the sun is
surface             -       how things slide and roll on it
swing               deg     how far it rocks about x, y and z
t                   s       how long the change takes
taper               -       how wide its top is, against its foot; one for both ways or [x, z]
target              -       an id or the name of an asset; for a rule `any` too; for an action, what the event was about when left out
team                -       whose side it is on; the player's is `player`
tempo               1/min   beats a minute
test                -       it happens as this comes to hold
text                -       the words
do.text             -       the words; {score} is shown as what that counter is at
var.text            -       words to hold, in place of a number
theme               -       what the walls look like
thickness           m       how thick the board is
timeout             s       how long it lasts at most
times               -       how often it can happen in all
tint                -       a colour laid over its own
title               -       its name
sfx.layers.to       Hz      the pitch it slides to
joint.to            -       the id of what it is held to, or a point; the world when left out
saves.to            -       the new name
prefs.to            -       what it is to say from now on
do.set.to           -       what the counter becomes; it may be a sum
do.teleport.to      -       a point, or an id
top                 -       the colour overhead
traffic             -       what drives on it, or true for the usual
trim                -       the colour of its edges
turn                deg     how far to turn it from how it stands
turret              -       which turret the part is of, when there are several
type                -       which type it is
unset               -       what is taken off it
value               -       what it begins at
var                 -       the name of the counter
vibrato             Hz      how fast its pitch wavers
voice               -       whose voice says it
vol                 -       how loud this layer is
volume              -       how loud it is
walkers             -       who walks beside it, or true for the usual
wall                -       the colour of the walls
water               -       that it is swum in and floated on
water_color         -       the colour of the water
wave                -       what the sound is made of
when                -       when it moves
where               -       which kind of ground they keep to
which               -       the last place, the last whole one, or the one called that
who                 -       `player`, or an id
width               m       how wide it is
wind                -       how hard it blows
wind_dir            deg     which way it blows towards: 0 ahead, 90 right
windows             -       true for every outside wall, or which sides
with                -       the other thing, for `collide`
zone                -       the id of the zone, for `enter` and `exit`
"""


def _table(text: str) -> dict[str, tuple[str | None, str]]:
    rows = (line.split(None, 2) for line in text.strip().splitlines())
    return {name: (None if second == "-" else second, words) for name, second, words in rows}


OPERATIONS, FIELDS = _table(OPERATIONS), _table(FIELDS)


def key_of(path: str) -> str | None:
    """The row for a field: its whole path, what any action's field of that name is, then the end of the path, ever shorter."""
    first, *rest = path.split(".")
    ends = [".".join(rest[i:]) for i in range(len(rest))]
    return next((name for name in (path, f"{first}.{rest[-1]}", *ends) if name in FIELDS), None)
