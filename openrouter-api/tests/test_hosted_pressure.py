"""The same reproducible hosted pressure exercise runs in CI and from the command line."""

import pytest

from hosted_pressure import PROFILES, run


@pytest.mark.parametrize("profile", PROFILES)
def test_actions_and_presence_survive_a_dense_world(profile, tmp_path):
    result = run(tmp_path, profile)
    assert result["accepted_actions"] == [1, 2, 3, 4, 5, 6]
    assert (result["score"], result["ball_owner"], result["first_divergent_revision"]) == (1, None, None)
    assert (result["reconnect_ms"] is not None) == PROFILES[profile].disconnect
