"""Ports that the service listens on, and how one is opened and shut. Who may come in, and to what, is each door's own affair."""

from __future__ import annotations

import asyncio
import contextlib
import socket
import sys

import uvicorn


class Problem(Exception):
    """A request of the app that is not done."""

    def __init__(self, status: int, code: str, message: str, **more):
        super().__init__(code)
        self.status, self.told = status, {"code": code, "message": message, **more}


class Server(uvicorn.Server):
    """Several of them share a process, and none is the one to say what a signal means."""

    def capture_signals(self):
        return contextlib.nullcontext()


class Listener:
    """A socket that listens, and uvicorn behind it, in the loop that opens it."""

    def __init__(self, listener: socket.socket, app, server=Server, **how):
        self.port = listener.getsockname()[1]
        self._listener = listener
        self._server = server(uvicorn.Config(app, interface="asgi3", lifespan="off", log_config=None, access_log=False, server_header=False, timeout_graceful_shutdown=2, **how))
        self._task: asyncio.Task | None = None

    async def open(self) -> None:
        self._task = asyncio.create_task(self._server.serve(sockets=[self._listener]))
        while not self._server.started:
            if self._task.done():
                raise OSError("the listener ended")
            await asyncio.sleep(0.01)

    @property
    def broken(self) -> bool:
        return self._task is not None and self._task.done()

    async def shut(self) -> None:
        """What is under way has two seconds to be over."""
        self._server.should_exit = True
        if self._task is not None:
            await asyncio.gather(self._task, return_exceptions=True)
        self._listener.close()


def listen(address: str, port: int) -> socket.socket:
    """
    A listener, or an OSError. A port that has just been let go of can be had again at once, which on some systems means that one can
    be had, too, that another program has on one address of several: so whether anybody answers there is asked first.
    """
    if port:
        for host in {address if address != "0.0.0.0" else "127.0.0.1", "127.0.0.1"}:
            with contextlib.suppress(OSError), socket.create_connection((host, port), timeout=0.5):
                raise Problem(409, "port_in_use", f"Another program uses port {port}. Choose another port, or 0 for any that is free.")
    listener = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    try:
        if sys.platform != "win32":     # there it means something else
            listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        listener.bind((address, port))
        listener.listen(128)
        listener.setblocking(False)
        return listener
    except OSError:
        listener.close()
        raise
