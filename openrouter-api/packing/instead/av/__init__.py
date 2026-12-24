"""
In place of PyAV in the packed service. faster-whisper imports it to open sound files, and we only ever give it samples (stt.py): what
would come along is 45 MB of FFmpeg, with two encoders in it that are under the GPL. If anybody opens a file after all, this says so.
"""


def __getattr__(name: str):
    if name.startswith("__"):
        raise AttributeError(name)
    raise RuntimeError("av is not packed with the service: it takes samples, and no files of sound")
