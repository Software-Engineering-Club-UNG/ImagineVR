"""Low storage and mid-write failure handling across speech install, settings, models, identity and exports (#304)."""

import errno
import json
from pathlib import Path

import pytest

from imagine import identity, offered, retention, settings, weights


def test_speech_install_rolls_back_previous_copy_and_distinguishes_no_space(tmp_path, monkeypatch):
    place = weights.own(tmp_path)
    place.mkdir(parents=True)
    (place / "model.bin").write_bytes(b"working-model")
    staging = weights._staging(tmp_path)
    staging.mkdir(parents=True)
    (staging / "model.bin").write_bytes(b"new-model")

    original_replace = Path.replace

    def fail_staging(self, target):
        if self == staging:
            raise OSError(errno.ENOSPC, "No space left on device")
        return original_replace(self, target)

    monkeypatch.setattr(Path, "replace", fail_staging)
    with pytest.raises(weights.NotFetched) as exc:
        weights.install(tmp_path)
    assert exc.value.code == "no_space"
    assert (place / "model.bin").read_bytes() == b"working-model"
    assert not (place.with_name(place.name + ".old")).exists()


def test_identity_settings_and_models_clean_temp_files_on_disk_full(tmp_path, monkeypatch):
    target = tmp_path / "host.pem"
    target.write_bytes(b"prior-pem")

    monkeypatch.setattr(identity.os, "fsync", lambda _fd: (_ for _ in ()).throw(OSError(errno.ENOSPC, "disk full")))
    with pytest.raises(OSError):
        identity.write(target, b"replacement")
    assert target.read_bytes() == b"prior-pem"
    assert not (tmp_path / "host.pem.new").exists()

    settings.keep_in(tmp_path)
    settings_path = tmp_path / settings.FILE
    settings_path.write_text(json.dumps({"revision": 1, "preset": "balanced"}), encoding="utf-8")
    monkeypatch.setattr(settings.os, "fsync", lambda _fd: (_ for _ in ()).throw(OSError(errno.ENOSPC, "disk full")))
    settings._saved = True
    assert settings._save() is False
    assert json.loads(settings_path.read_text(encoding="utf-8"))["preset"] == "balanced"
    assert not (tmp_path / (settings.FILE + ".new")).exists()

    offered.keep_in(tmp_path)
    models_path = tmp_path / offered.FILE
    models_path.write_text('{"fetched":1,"offers":[],"gone":[]}', encoding="utf-8")
    offered._list = offered.List(offers={}, fetched=2.0, gone={})
    monkeypatch.setattr(offered.os, "fsync", lambda _fd: (_ for _ in ()).throw(OSError(errno.ENOSPC, "disk full")))
    offered._keep()
    assert json.loads(models_path.read_text(encoding="utf-8"))["fetched"] == 1
    assert not (tmp_path / (offered.FILE + ".new")).exists()


def test_retention_reports_only_sessions_actually_removed(tmp_path, monkeypatch):
    old_sid, new_sid = f"{1:016x}", f"{2:016x}"
    old_file = tmp_path / "trace" / f"trace-{old_sid}-service-{'a' * 16}.ndjson"
    new_file = tmp_path / "trace" / f"trace-{new_sid}-service-{'a' * 16}.ndjson"
    old_file.parent.mkdir(parents=True)
    old_file.write_text("x" * 200, encoding="utf-8")
    new_file.write_text("y" * 10, encoding="utf-8")

    monkeypatch.setattr(retention.os, "unlink", lambda *_a, **_kw: (_ for _ in ()).throw(OSError(errno.EACCES, "denied")))
    removed = retention.prune(tmp_path, keep=new_sid, most_sessions=1, most_bytes=250_000_000, reserve=0)
    assert removed == []
    assert old_file.exists()
