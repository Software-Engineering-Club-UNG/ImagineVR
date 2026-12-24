"""The thread that hosts, what the app asks of it, and that a headset can find this Mac (#278). The responder here is made up: none of this reaches the system's."""

import asyncio
import json
import re
import socket
import threading
import time

import pytest

from headset import HELLO, Disk, Knocks, Wearer, carrier, of_qr, says
from hosting import CATALOG, LANGUAGE, SECRET, Moved, settles
from imagine import doors, hosted, keeping, nearby, room
from imagine.doors import Problem
from imagine.host import Host
from imagine.nearby import Name, Nearby, Shown
from macworld import App, World


class Responder:
    """As much of the system's as `Nearby` asks for. `answers` are the errors that it says back, one after the other: first of the address, then of the service."""

    def __init__(self, *answers, refuses=0, name=None):
        self.answers, self.refuses, self.name = list(answers), refuses, name
        self.shown: list[dict] = []             # what it was asked to show, all in all
        self.open: dict[int, tuple] = {}        # by number: the two ends of a wire, and what to do when it is read
        self._last = 0

    def __call__(self):
        return self

    def _begins(self, ref, back=None):
        self._last += 1
        ref._obj.value = self._last
        self.open[self._last] = [*socket.socketpair(), back]

    def _says(self, number, *more):
        error = self.answers.pop(0) if self.answers else 0
        if error is not None:                   # None: it never answers
            self.open[number][2] = lambda: more[0](error)
            self.open[number][1].send(b"x")

    def DNSServiceCreateConnection(self, ref):
        self._begins(ref)
        return 0

    def DNSServiceRegisterRecord(self, connection, _record, flags, index, host, kind, family, many, address, _ttl, back, _context):
        assert (flags, kind, family, many) == (0x20, 1, 1, 4)
        self.shown.append({"host": host.decode(), "address": socket.inet_ntoa(address), "index": index})
        self._says(connection.value, lambda error: back(None, None, 0, error, None))
        return 0

    def DNSServiceRegister(self, ref, flags, index, name, service, domain, host, port, length, text, back, _context):
        assert (flags, service, domain, text[:length]) == (0, b"_imaginevr._tcp", None, b"\x03v=1") and index == self.shown[-1]["index"] and host.decode() == self.shown[-1]["host"]
        if self.refuses:
            return self.refuses
        self._begins(ref)
        self.shown[-1] |= {"name": name.decode(), "port": socket.ntohs(port)}
        self._says(ref._obj.value, lambda error: back(None, 0, error, (self.name or name.decode()).encode(), service, b"local.", None))
        return 0

    def DNSServiceRefSockFD(self, ref):
        return self.open[ref.value][0].fileno()

    def DNSServiceProcessResult(self, ref):
        ours, _theirs, back = self.open[ref.value]
        if not ours.recv(1):
            return -65569
        back()
        return 0

    def DNSServiceRefDeallocate(self, ref):
        for each in self.open.pop(ref.value)[:2]:
            each.close()


SHOWN = Shown("ImagineVR K7Q2", "imaginevr-k7q2", "192.168.1.20", 7, 53792)


def shows(responder, then=lambda it: None, wants="on", **how):
    async def run():
        it = Nearby(responder, **how)
        it.show(SHOWN)
        assert it.state != "on"                 # not before the system has said so
        await settles(lambda: it.state == wants)
        then(it)
        await settles(lambda: True)
        it.hide()
        assert it.state == "off" and not responder.open and it.name is None
    asyncio.run(run())


# ---------------------------------------------------------------------------- being found

def test_what_the_network_is_told():
    responder = Responder()
    shows(responder, lambda it: None)
    assert responder.shown == [{"host": "imaginevr-k7q2.local.", "address": "192.168.1.20", "index": 7, "name": "ImagineVR K7Q2", "port": 53792}]


def test_the_name_that_the_system_gives_it_is_its_name():
    def then(it):
        assert it.name == "ImagineVR K7Q2 (2)"
    shows(Responder(name="ImagineVR K7Q2 (2)"), then)


@pytest.mark.parametrize("responder, state", [(Responder(-65570), "denied"), (Responder(0, -65570), "denied"), (Responder(refuses=-65570), "denied"), (Responder(0, -65537), "failed"), (lambda: None, "failed")],
                         ids=["the address", "the service", "at once", "for another reason", "no library"])
def test_when_the_system_says_no(responder, state):
    async def run():
        it = Nearby(responder)
        it.show(SHOWN)
        await settles(lambda: it.state == state)
        assert not getattr(responder, "open", None)
    asyncio.run(run())


@pytest.mark.parametrize("answers", [(0, None), (None, 0)], ids=["the service", "the address"])
def test_it_can_be_found_only_when_all_of_it_is_there(answers):
    """While the user is still being asked, for one."""
    async def run():
        it, responder = Nearby(responder := Responder(*answers)), responder
        it.show(SHOWN)
        await settles(lambda: it._yes)
        await asyncio.sleep(0.05)
        assert it.state == "off"
        it.hide()
    asyncio.run(run())


def test_when_the_responder_goes_away():
    responder = Responder()

    async def run():
        it = Nearby(responder)
        it.show(SHOWN)
        await settles(lambda: it.state == "on")
        for each in responder.open.values():
            each[1].shutdown(socket.SHUT_WR)
        await settles(lambda: it.state == "failed")
        assert not responder.open
    asyncio.run(run())


def test_a_name_that_does_not_say_whose_mac_it_is(tmp_path):
    name = Name(tmp_path)
    assert re.fullmatch(r"ImagineVR [2-9A-Z]{4}", name.alias) and name.host == "imaginevr-" + name.alias[-4:].lower()
    computer = socket.gethostname().split(".")[0].lower()
    assert computer not in (name.alias.lower(), name.host)
    assert (Name(tmp_path).alias, Name(tmp_path).host) == (name.alias, name.host)
    for good in ("Sala", "Wohnzimmer 2", "José-Räume", "居間"):
        assert name.call(good) and Name(tmp_path).alias == good and Name(tmp_path).host == name.host
    for bad in ("", " ", "a" * 25, "a.local", "a/b", "<b>", " x", "x\n", "--", "\u202eevil", "居" * 22):
        assert not name.call(bad) and name.alias == "居間"
    (tmp_path / "hosted" / "name.json").write_text('{"alias": "x", "host": "their-macbook"}')
    assert Name(tmp_path).host.startswith("imaginevr-")


def test_the_addresses_by_which_a_headset_can_come(monkeypatch):
    there = nearby.addresses()                  # of this very computer, whatever it has: nothing is opened or sent
    assert all(nearby.private(address) for address, _ in there) and "127.0.0.1" not in dict(there)
    monkeypatch.setattr(nearby, "_all", lambda: [("169.254.3.4", "en5"), ("8.8.4.4", "en1"), ("100.64.0.3", "en9"), ("192.168.64.1", "bridge100"), ("10.0.0.7", "en0"), ("192.168.1.20", "en1")])
    monkeypatch.setattr(nearby, "_preferred", lambda: "192.168.1.20")
    assert [address for address, _ in nearby.addresses()] == ["192.168.1.20", "10.0.0.7", "192.168.64.1", "169.254.3.4"]


# ---------------------------------------------------------------------------- the thread, and what is asked of it

class Hosts:
    """A `Host` whose computer is on made-up networks. Whatever address is listened on, it is the loopback one."""

    def __init__(self, tmp_path, monkeypatch, responder=None, clock=None):
        self.there, self.responder, self.listened = [("192.168.1.20", "en0")], responder or Responder(), []
        listens = doors.listen

        def listen(address, port):
            self.listened.append(address)
            return listens("127.0.0.1", port)
        monkeypatch.setattr(doors, "listen", listen)
        self.host = Host(SECRET, "1" * 16, tmp_path, "1.0.0-test", CATALOG, LANGUAGE, clock, lambda: list(self.there), self.responder)

    async def __aenter__(self):
        self.world = await asyncio.to_thread(self.host.start)
        return self

    async def __aexit__(self, *_):
        await self.host.stop()
        assert self.host.broken                 # the thread is over

    async def ask(self, name, *more):
        return await self.host.ask(getattr(self.host, name)(*more))

    async def refuses(self, name, *more):
        with pytest.raises(Problem) as exc:
            await self.ask(name, *more)
        assert exc.value.told["message"]
        return exc.value.status, exc.value.told["code"]

    async def becomes(self, **state):
        end = asyncio.get_running_loop().time() + 5
        while not (now := await self.ask("told")).items() >= state.items():
            assert asyncio.get_running_loop().time() < end, now
            await asyncio.sleep(0.01)
        return now


def test_a_mac_that_can_be_found_and_has_a_code_that_says_where(tmp_path, monkeypatch):
    async def test():
        async with Hosts(tmp_path, monkeypatch) as it:
            assert await it.refuses("pair") == (409, "closed") and await it.refuses("pairing") == (409, "not_pairing")
            await it.ask("open")
            now = await it.becomes(advertised="on")
            assert (now["state"], now["address"], now["addresses"]) == ("waiting", "192.168.1.20", [{"address": "192.168.1.20", "interface": "en0"}])
            assert it.responder.shown[-1].items() >= {"address": "192.168.1.20", "port": now["port"], "name": now["alias"]}.items() and it.listened[-1] == "192.168.1.20"
            shown = await it.ask("pair")
            text = it.host._pairing.text("192.168.1.20", now["port"])
            assert of_qr(text)[:3] == ("192.168.1.20", now["port"], it.host.hosting.identity.pin) and len(shown["qr"]) == 37
            assert (await it.ask("pairing"))["code"] == shown["code"]
            assert (await it.ask("pair"))["qr"] != shown["qr"]
            assert (await it.ask("pair_no_more"))["state"] == "waiting" and await it.refuses("pairing") == (409, "not_pairing")
            assert (await it.ask("close"))["advertised"] == "off" and not it.responder.open
            it.there = []
            assert await it.refuses("open") == (409, "no_network")
    asyncio.run(test())


def test_another_address_moves_the_door_and_nobody_loses_the_seat(tmp_path, monkeypatch):
    monkeypatch.setattr("imagine.host.NETWORK", 0.02)

    async def test():
        async with Hosts(tmp_path, monkeypatch) as it:
            port = (await it.ask("open"))["port"]
            await it.ask("pair")
            at_the_door = Knocks(await carrier(port))
            await at_the_door.hello()
            admitted = await at_the_door.asks("qr", proof=it.host._pairing.invitation.proof)
            it.there = []                       # the Wi-Fi is gone for a moment
            await it.becomes(advertised="off", state="connected")
            it.there = [("192.168.1.20", "en0")]
            await it.becomes(advertised="on", address="192.168.1.20", port=port)
            assert not at_the_door.line.close_code
            it.there = [("10.0.0.3", "en7")]    # another network, by another interface: that is for the user to say
            await it.becomes(advertised="off", address="192.168.1.20")
            it.there = [("10.0.0.3", "en7"), ("192.168.1.77", "en0")]
            now = await it.becomes(advertised="on", address="192.168.1.77", state="suspended")
            assert now["port"] == port and it.listened[-1] == "192.168.1.77" and it.responder.shown[-1]["address"] == "192.168.1.77"
            back = Knocks(await carrier(port))
            await back.hello()
            again = await back.asks("device", device=admitted["device"], secret=admitted["secret"])
            assert again["participant"] == admitted["participant"] and (await it.ask("told"))["state"] == "connected"
    asyncio.run(test())


def test_another_mac_with_the_same_host_name(tmp_path, monkeypatch):
    async def test():
        async with Hosts(tmp_path, monkeypatch, Responder(-65548)) as it:
            before = Name(tmp_path)
            await it.ask("open")
            await it.becomes(advertised="on", alias=before.alias)
            assert it.responder.shown[0]["host"] == before.host + ".local." != it.responder.shown[1]["host"] == Name(tmp_path).host + ".local."
    asyncio.run(test())


def test_macs_that_always_clash_are_not_for_ever(tmp_path, monkeypatch):
    async def test():
        async with Hosts(tmp_path, monkeypatch, Responder(*[-65548, 0] * 9)) as it:
            await it.ask("open")
            await settles(lambda: len(it.responder.shown) == 4)
            await it.becomes(advertised="failed")
            assert len(it.responder.shown) == 4
    asyncio.run(test())


def test_what_was_not_allowed_is_tried_again_with_the_panel(tmp_path, monkeypatch):
    async def test():
        async with Hosts(tmp_path, monkeypatch, Responder(0, -65570)) as it:
            await it.ask("open")
            await it.becomes(advertised="denied")
            assert len((await it.ask("pair"))["qr"]) == 37          # and that works all the same
            await it.becomes(advertised="on")
    asyncio.run(test())


def test_another_name(tmp_path, monkeypatch):
    async def test():
        async with Hosts(tmp_path, monkeypatch) as it:
            assert await it.refuses("call", "a.b") == await it.refuses("call", None) == (422, "bad_alias")
            assert (await it.ask("call", "Sala"))["alias"] == "Sala" and not it.responder.shown
            port = (await it.ask("open"))["port"]
            await it.becomes(advertised="on")
            it.responder.name = "Küche (2)"
            await it.ask("call", "Küche")
            await it.becomes(advertised="on", alias="Küche (2)")
            assert it.responder.shown[-1]["name"] == "Küche" and (await Knocks(await carrier(port)).hello())["alias"] == "Küche (2)"
            monkeypatch.setattr("imagine.nearby.write", _full)
            assert await it.refuses("call", "Bad") == (500, "not_saved")
            monkeypatch.setattr("imagine.devices.write", _full)
            assert await it.ask("forget", "0" * 16) == []           # there is none, so nothing had to be written
    asyncio.run(test())


def _full(*_):
    raise OSError(28, "No space left on device")


def test_whoever_waits_or_plays_is_told_when_it_is_over(tmp_path, monkeypatch):
    async def test():
        async with Hosts(tmp_path, monkeypatch) as it:
            port = (await it.ask("open"))["port"]
            waits = Knocks(await carrier(port))
            await waits.hello()
            assert (await it.ask("close"))["port"] is None
            assert (await says(waits.line))["code"] == "ended"
            await it.ask("open", "192.168.1.20", port)
            waits = Knocks(await carrier(port))
            await waits.hello()
        assert (await says(waits.line))["code"] == "stopping"
    asyncio.run(test())


async def playing(it):
    """Somebody is in the world, and something in it has changed that is not saved."""
    port = (await it.ask("open"))["port"]
    await it.ask("pair")
    app = await App(World(1, 5, {1007: {}}), it.world, SECRET).open()
    at_the_door = Knocks(await carrier(port))
    await at_the_door.hello(caps=[*HELLO["caps"], keeping.CAPABILITY])
    wearer, disk = Wearer(at_the_door.line, await at_the_door.asks("qr", proof=it.host._pairing.invitation.proof)), Disk()
    disk.seated(wearer, port)
    await asyncio.gather(app.stands(), wearer.enters())
    disk.back()
    while app.state != "active":
        await app.hears("room")
    app.world.goal()
    await app.send_commits()
    app.has = app.world.rev
    await it.becomes(state="active", save={"state": "unsaved", "g": None, "rev": None, "ago_ms": None, "code": None})
    return port, app, disk


async def puts_down(app) -> bytes:
    return await app.puts_down((await app.hears("save"))["id"])


def test_the_door_is_shut_when_the_last_save_has_gone_through_it(tmp_path, monkeypatch):
    async def test():
        async with Hosts(tmp_path, monkeypatch) as it:
            port, app, disk = await playing(it)
            now = await it.ask("close")
            assert (now["state"], now["port"], now["advertised"], now["save"]["state"]) == ("ending", port, "off", "pending")
            assert await it.refuses("open") == (409, "already_open")
            last = await puts_down(app)
            assert (await disk.hears("bye")).items() >= {"code": "ended", "safe": {"g": 1, "rev": 6}, "unsaved": False}.items() and disk.read("back") == last
            assert (await it.becomes(state="closed", port=None))["save"]["state"] == "none"
            with pytest.raises(OSError):
                await carrier(port)
            assert (await it.ask("open"))["state"] == "waiting"
    asyncio.run(test())


@pytest.mark.parametrize("there", [True, False], ids=["and the last save goes over", "and nobody does anything more"])
def test_a_service_that_stops_waits_for_a_moment(tmp_path, monkeypatch, there):
    monkeypatch.setitem(room.LAST, "stopping", 2.0 if there else 0.3)

    async def test():
        async with Hosts(tmp_path, monkeypatch) as it:
            _, app, disk = await playing(it)
            begun = time.monotonic()
            stops = asyncio.create_task(it.host.stop())
            last = await puts_down(app) if there else None
            bye = await disk.hears("bye")
            assert bye.items() >= {"code": "stopping", "unsaved": not there}.items() and disk.shelf.files.keys() == ({"back"} if there else set())
            await stops
            assert last == (disk.read("back") if there else None) and (time.monotonic() - begun < 1.5 if there else time.monotonic() - begun >= 0.3)
    asyncio.run(test())


def test_what_hosts_is_not_in_the_thread_that_builds(tmp_path, monkeypatch):
    """Whatever the other loop does meanwhile. A lease waits 250 ms at most."""
    async def test():
        async with Hosts(tmp_path, monkeypatch, clock=Moved()) as it:
            seen = []
            monkeypatch.setattr(it.host.hosting, "look", lambda: seen.append(threading.current_thread().name))
            await settles(lambda: seen)
            assert set(seen) == {"hosting"} and threading.current_thread().name != "hosting"
            many = len(seen)
            time.sleep(0.4)                     # this loop is stuck
            assert len(seen) - many >= 2
    asyncio.run(test())


def test_when_it_breaks_the_service_can_see_that(tmp_path, monkeypatch):
    async def test():
        it = Hosts(tmp_path, monkeypatch)
        await asyncio.to_thread(it.host.start)
        assert not it.host.broken

        def breaks():
            raise RuntimeError("a marker that is in no log")
        monkeypatch.setattr(it.host.hosting, "look", breaks)
        await settles(lambda: it.host.broken)
        await it.host.stop()
    asyncio.run(test())


def test_a_mac_that_has_no_folder_to_write_to(tmp_path):
    (tmp_path / "hosted").write_text("a file stands in its place")
    with pytest.raises(OSError):
        Host(SECRET, "1" * 16, tmp_path, "1.0.0", CATALOG, LANGUAGE)


def test_what_is_kept(tmp_path):
    Host(SECRET, "1" * 16, tmp_path, "1.0.0", CATALOG, LANGUAGE)
    assert sorted(each.name for each in (tmp_path / "hosted").iterdir()) == ["host.pem", "name.json"]
    assert set(json.loads((tmp_path / "hosted" / "name.json").read_text())) == {"alias", "host"} and hosted.LOOKS == 0.1
